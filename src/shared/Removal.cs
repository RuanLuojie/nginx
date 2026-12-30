using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Shared;

/// <summary>移除之後的清理：使用者移除外掛之後，程式檔、開機啟動、資料都不留；每個外掛的 hook 和微服務都用這一份</summary>
internal static class Removal
{
    private static readonly string[] Changing = ["uninstall", "remove", "rm", "install", "i", "update", "marketplace"];

    /// <summary>資料還留著的記號：Claude 刪資料時一起刪掉，使用者選了留資料就還在；內容是接過來的那一份舊資料的指紋，沒有舊資料的是空的</summary>
    public static string Mark(string data) => Path.Combine(data, ".installed");

    /// <summary>寫記號：正在寫的那一刻 Claude 要刪，也刪得掉；換指紋時記號已經被刪了，不再放回去</summary>
    public static void Remember(string data, string print, FileMode mode)
    {
        using var writer = new StreamWriter(new FileStream(Mark(data), mode, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
        writer.Write(print);
    }

    /// <summary>放好記號：外掛還裝著、還沒有記號就放；放的時候剛好被移除就拿掉</summary>
    public static void Keep(Installed installed, string data, string print)
    {
        if (installed.Removed || File.Exists(Mark(data)))
        {
            return;
        }

        Directory.CreateDirectory(data);
        Remember(data, print, FileMode.Create);
        if (installed.Removed)
        {
            File.Delete(Mark(data));
        }
    }

    /// <summary>舊版資料的指紋：跟記號裡的一樣，才確定每一筆都接進資料庫了</summary>
    public static string Print(string old) => Convert.ToHexString(SHA256.HashData(!Directory.Exists(old) ? [] :
        [.. Directory.GetFiles(old, "*.json").Order(StringComparer.Ordinal).SelectMany(file => SHA256.HashData(File.ReadAllBytes(file)))]));

    /// <summary>開始清理：交給一支獨立的程式做，關掉對話、關掉服務都不會停在一半；Claude 正在刪資料，這裡不碰資料資料夾；正在關的服務先等它關好；old 是舊版的資料放在哪裡，沒有的是空的</summary>
    public static void Clean(Installed installed, string data, string old, string tool, int closing = 0)
    {
        var (programs, name) = (installed.Programs, installed.Address);
        static string Quoted(string text) => $"'{text.Replace("'", "''")}'";
        var script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            $programs, $data, $old = {{Quoted(programs)}}, {{Quoted(data)}}, {{Quoted(old)}}
            $only = New-Object Threading.Mutex $false, {{Quoted(@"Global\" + name + "-unpack")}}
            try { [void]$only.WaitOne() } catch { }
            if ({{closing}}) { Wait-Process -Id {{closing}} }
            while ($changing = Get-CimInstance Win32_Process | Where-Object CommandLine -Match '^("[^"]*"|\S+)(\s+("[^"]*\.js"|\S+\.js))?\s+plugins?\s+({{string.Join('|', Changing)}})\b') { Wait-Process -Id $changing.ProcessId }
            $file = {{Quoted(Path.GetFullPath(Path.Combine(data, "..", "..", "installed_plugins.json")))}}
            while (($text = Get-Content -Raw -LiteralPath $file -ErrorVariable busy) -eq $null -and $busy -and (Test-Path -LiteralPath $file)) { Start-Sleep -Milliseconds 50 }
            $list = $text | ConvertFrom-Json
            $back = $list.plugins.{{Quoted(Path.GetFileName(programs) + "@" + Path.GetFileName(Path.GetDirectoryName(programs)))}}
            $kept = Test-Path -LiteralPath {{Quoted(Mark(data))}}
            if (-not $list.plugins -or ($back -and $kept)) { $only.ReleaseMutex(); exit }
            while ($running = Get-CimInstance Win32_Process | Where-Object { $path = "$($_.ExecutablePath)", "$($_.CommandLine)".TrimStart('"').Replace('/', '\') | Where-Object { $_ } | Select-Object -First 1; $path -and ((-not $back -and $path.StartsWith($programs + '\', 'OrdinalIgnoreCase')) -or $path.StartsWith($data + '\', 'OrdinalIgnoreCase')) }) { Stop-Process -Force -Id $running.ProcessId; Wait-Process -Id $running.ProcessId }
            function Clear-Folder($folder) { while (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force; if (Test-Path -LiteralPath $folder) { Start-Sleep -Milliseconds 200 } } }
            if ($back) { Clear-Folder $data; $only.ReleaseMutex(); exit }
            $folders = $programs, (Join-Path $data 'service')
            foreach ($folder in $folders) { Clear-Folder ($folder + '.removed'); while (Test-Path -LiteralPath $folder) { try { [IO.Directory]::Move($folder, $folder + '.removed') } catch { Start-Sleep -Milliseconds 200 } } }
            $user = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            Invoke-CimMethod -Namespace root/cimv2 -ClassName StdRegProv -MethodName DeleteValue -Arguments @{ hDefKey = [uint32]2147483651; sSubKeyName = "$user\Software\Microsoft\Windows\CurrentVersion\Run"; sValueName = {{Quoted(name)}} } | Out-Null
            foreach ($folder in $folders) { Clear-Folder ($folder + '.removed') }
            if ($kept) {
                if ((Get-Content -Raw -LiteralPath {{Quoted(Mark(data))}}) -eq {{Quoted(Print(old))}}) { Get-ChildItem -LiteralPath $old -File -Force | Remove-Item -Force }
            }
            else {
                foreach ($folder in $data, $old | Where-Object { $_ }) { Clear-Folder $folder }
            }
            $market = Split-Path -LiteralPath $programs
            if (-not (Get-ChildItem -LiteralPath $market -Force)) { Remove-Item -LiteralPath $market -Force }
            $only.ReleaseMutex()
            """;
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script]) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetTempPath() }
            : new ProcessStartInfo(tool, ["remove", data, closing.ToString()]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetTempPath() };
        try
        {
            Process.Start(start)?.Dispose();
        }
        catch (Win32Exception)
        {
        }
    }

    /// <summary>清理（Linux）：等 Claude 的移除指令做完、確定真的移除了，才把程式、服務、資料刪掉；使用者移除時選了留資料的，資料留著；馬上又裝回來的，只把刪到一半的資料刪完</summary>
    public static void Finish(Installed installed, string data, string old, int closing)
    {
        _ = StartSession();
        var (programs, name) = (installed.Programs, installed.Address);
        var (trash, market) = (programs + ".removed", Path.GetDirectoryName(programs)!);
        using var only = new Turn(name + "-unpack");
        static void Ended(int process)
        {
            const int opening = 434;
            using var handle = new SafeFileHandle(OpenProcess(opening, process, 0), true);
            var watched = new Watched { File = (int)handle.DangerousGetHandle(), Events = 1 };
            if (!handle.IsInvalid)
            {
                _ = Poll(ref watched, 1, Timeout.Infinite);
            }
        }

        Ended(closing);
        static void Delete(string folder)
        {
            var before = "";
            while (Directory.Exists(folder))
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                    var left = Edge.Guard(() => string.Join('\n', Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories)), "\n");
                    if (left == before)
                    {
                        return;
                    }

                    before = left;
                }
            }
        }

        while (Directory.GetDirectories("/proc").FirstOrDefault(process =>
        {
            try
            {
                var said = File.ReadAllText(Path.Combine(process, "cmdline")).Split('\0').Skip(1).SkipWhile(one => one.EndsWith(".js", StringComparison.Ordinal)).Take(2).ToList();
                return said is ["plugin" or "plugins", _] && Changing.Contains(said[1]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }) is { } changing)
        {
            Ended(int.Parse(Path.GetFileName(changing)));
        }

        var kept = File.Exists(Mark(data));
        if (installed.Removed)
        {
            while (Within(programs).Concat(Within(data)).ToList() is { Count: > 0 } running)
            {
                running.ForEach(process => process.Kill());
                running.ForEach(process => Ended(process.Id));
            }

            Delete(trash);
            foreach (var (folder, kind) in new[] { (programs, "programs"), (Path.Combine(data, "service"), "service") })
            {
                if (Directory.Exists(folder))
                {
                    Directory.CreateDirectory(trash);
                    Directory.Move(folder, Path.Combine(trash, kind));
                }
            }

            Delete(trash);
            if (kept)
            {
                if (File.ReadAllText(Mark(data)) == Print(old))
                {
                    Array.ForEach(Directory.GetFiles(old), File.Delete);
                }
            }
            else
            {
                Delete(data);
                Delete(old);
            }

            if (Directory.Exists(market) && !Directory.EnumerateFileSystemEntries(market).Any())
            {
                Delete(market);
            }

            File.Delete(name);
            File.Delete(name + "-talks.lock");
        }
        else if (!kept)
        {
            Within(data).ForEach(process => process.Kill());
            Delete(data);
        }
    }

    /// <summary>從這個資料夾開起來的程式：別的使用者的看不到，不算</summary>
    public static List<Process> Within(string folder) => [.. Process.GetProcesses().Where(process =>
    {
        try
        {
            return process.Id != Environment.ProcessId && process.MainModule?.FileName.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    })];

    /// <summary>自己開一個工作階段：不跟著開它的那段對話、服務結束</summary>
    [DllImport("libc", EntryPoint = "setsid")]
    private static extern int StartSession();

    /// <summary>拿到另一支程式的把手：它結束時系統會通知</summary>
    [DllImport("libc", EntryPoint = "syscall")]
    private static extern int OpenProcess(long call, int process, uint flags);

    /// <summary>等通知：把手有動靜才往下做，不用一直查</summary>
    [DllImport("libc", EntryPoint = "poll")]
    private static extern int Poll(ref Watched watched, ulong count, int wait);

    /// <summary>等待的對象：交給系統看哪一個把手、哪一種通知</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Watched
    {
        public int File;
        public short Events;
        public short Got;
    }
}
