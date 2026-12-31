using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace Wei.Service.Logic;

/// <summary>裝在這台電腦的 wei：開機就開、只留用得到的那一版、移除之後不留東西</summary>
public sealed class InstallLogic(string root, string data)
{
    private const string Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly Installed installed = new(data);

    private bool gone;

    /// <summary>使用者移除了 wei：看過一次就算，之後又裝回來的由新的那一版接手</summary>
    public bool Removed => gone = gone || installed.Removed;

    /// <summary>換版：裝著的那一版換掉不是裝著的，舊版的對話不會把它換回去；沒開成的（沒有版本）換掉，新開的對話就再開一次</summary>
    public bool Replaces(string other)
    {
        if (other.Length == 0)
        {
            return true;
        }

        var (mine, versions) = (Path.GetFileName(root), installed.Versions);
        return versions.Contains(mine) == versions.Contains(other) ? Version.TryParse(mine, out var one) && Version.TryParse(other, out var two) && one > two : versions.Contains(mine);
    }

    /// <summary>開好之後整理：這一版是裝著的，開機就由外掛裡的程式開它（交給 Windows 寫，桌面版的 Claude 自己寫的只有它看得到）、別的版本的檔刪掉；不是裝著的（例：試用的）不動</summary>
    public void Settle()
    {
        if (!installed.Versions.Contains(Path.GetFileName(root)))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            var name = installed.Address;
            var command = $"\"{installed.Program(Path.Combine(installed.Programs, Path.GetFileName(root)))}\" open \"{data}\"";
            using var written = Registry.CurrentUser.OpenSubKey(Startup);
            if (written?.GetValue(name) as string != command)
            {
                dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
                var registry = locator.ConnectServer(".", @"root\cimv2").Get("StdRegProv");
                foreach (var what in new[] { "CreateKey", "SetStringValue" })
                {
                    var input = registry.Methods_.Item(what).InParameters.SpawnInstance_();
                    input.Properties_.Item("hDefKey").Value = unchecked((int)2147483651);
                    input.Properties_.Item("sSubKeyName").Value = WindowsIdentity.GetCurrent().User + @"\" + Startup;
                    if (what == "SetStringValue")
                    {
                        input.Properties_.Item("sValueName").Value = name;
                        input.Properties_.Item("sValue").Value = command;
                    }

                    registry.ExecMethod_(what, input);
                }
            }
        }

        using var unpacking = new Turn(installed.Address + "-unpack");
        foreach (var other in Directory.GetDirectories(Path.Combine(root, "..")).Where(other => Path.GetFileName(other) != Path.GetFileName(root)))
        {
            Removal.Within(other).ForEach(running => running.WaitForExit());
            Directory.Delete(other, true);
        }
    }

    /// <summary>等使用者移除、換版：這一版不是裝著的了就關掉服務，下一個要查的開新的那一版</summary>
    public FileSystemWatcher Watch(Action close, Action replaced)
    {
        var opened = installed.Versions;
        return installed.Watch(() =>
        {
            if (Removed)
            {
                close();
            }
            else if (installed.Versions is { Count: > 0 } versions && !versions.SetEquals(opened) && !versions.Contains(Path.GetFileName(root)))
            {
                replaced();
            }
        });
    }

    /// <summary>移除：開機啟動、程式檔、資料都刪掉；使用者移除時選了留資料的，資料留著</summary>
    public void Clean() => Removal.Clean(installed, data, Earlier.Of(data), Environment.ProcessPath!, Environment.ProcessId);
}
