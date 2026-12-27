using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Wei;

/// <summary>開一支跟這次 hook、Claude Code 都脫鉤的程式（背景整理知識、替 private 留版本）：hook 不等它，Claude Code 關掉它也照樣做完</summary>
internal static partial class Spawn
{
    const uint DetachedProcess = 0x00000008, NewProcessGroup = 0x00000200, NoWindow = 0x08000000, BreakawayFromJob = 0x01000000, UnicodeEnvironment = 0x00000400;

    /// <summary>每種系統怎麼開：Windows 用 CreateProcess；Linux 用 Process</summary>
    static readonly Dictionary<bool, Func<string, string[], string, bool>> Starters = new() { [true] = OnWindows, [false] = OnUnix };

    /// <summary>每種系統怎麼離開 hook 的工作階段：Linux 開新的工作階段；Windows 開的時候已經脫鉤，不用做</summary>
    static readonly Dictionary<bool, Action> Leavers = new() { [true] = Rule.Nothing, [false] = () => Edge.Guard(() => SetSid()) };

    /// <summary>用同一支程式開背景工作；交回開成了沒</summary>
    /// <param name="arguments">參數</param>
    /// <param name="folder">工作資料夾</param>
    public static bool Detached(string[] arguments, string folder) =>
        Edge.Guard(() => Starters[OperatingSystem.IsWindows()](Environment.ProcessPath!, arguments, folder), false);

    /// <summary>跑一支程式，交回它印出來的字；開不起來就是空的</summary>
    public static string Output(string program, string folder, string[] arguments) => Edge.Guard(() =>
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, WorkingDirectory = folder })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        errors.Wait();
        return output;
    }, "");

    /// <summary>背景工作一開始呼叫：Linux 開新的工作階段，不跟著 hook 被關</summary>
    public static void LeaveSession() => Leavers[OperatingSystem.IsWindows()]();

    /// <summary>
    /// Windows：不繼承 hook 的輸出入（Claude Code 才不會等它）；脫離 Claude Code 的工作群組（關掉 Claude Code 不會連它一起關），
    /// 不允許脫離就不脫離
    /// </summary>
    static bool OnWindows(string program, string[] arguments, string folder)
    {
        var line = string.Join(" ", new[] { program }.Concat(arguments).Select(Quote));
        return new[] { DetachedProcess | NewProcessGroup | NoWindow | BreakawayFromJob, DetachedProcess | NewProcessGroup | NoWindow }
            .Any(flags => Start(line, folder, flags));
    }

    /// <summary>Linux：輸出入接到新的管線，不佔住 hook 的；背景工作一開始自己開新的工作階段（LeaveSession）</summary>
    static bool OnUnix(string program, string[] arguments, string folder)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = folder };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return Process.Start(start) != null;
    }

    static string Quote(string argument) => "\"" + argument.Replace("\"", "\\\"") + "\"";

    /// <summary>開一支程式；交回有沒有開成（開成就放掉拿到的控制代碼）</summary>
    static bool Start(string line, string folder, uint flags)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var buffer = (line + "\0").ToCharArray();
        var started = CreateProcess(null, buffer, IntPtr.Zero, IntPtr.Zero, false, flags | UnicodeEnvironment, IntPtr.Zero, folder, ref startup, out var information);
        CloseHandle(information.Process);
        CloseHandle(information.Thread);
        return started;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, CountX, CountY, Fill, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string? application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation information);

    /// <summary>放掉控制代碼；沒開成時是 0，放掉 0 不會怎樣</summary>
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("libc", EntryPoint = "setsid")]
    private static partial int SetSid();
}
