using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Wei;

/// <summary>開一支跟這次 hook、Claude Code 都脫鉤的程式（微服務）：hook 不等它，Claude Code 關掉它也照樣做完</summary>
internal static partial class Spawn
{
    const uint DetachedProcess = 0x00000008, NewProcessGroup = 0x00000200, NoWindow = 0x08000000, BreakawayFromJob = 0x01000000, UnicodeEnvironment = 0x00000400, ExtendedStartup = 0x00080000;

    /// <summary>開背景程式：讓工作不拖住 hook；Windows 上它的錯誤輸出接到 errors，其他的都不交給它，因為 Claude Code 的輸出被它拿著就關不掉</summary>
    public static int Detached(string program, string[] arguments, string folder, SafeHandle errors) => Edge.Guard(() =>
    {
        if (OperatingSystem.IsWindows())
        {
            var line = string.Join(" ", new[] { program }.Concat(arguments).Select(argument => "\"" + argument.Replace("\"", "\\\"") + "\""));
            return new[] { DetachedProcess | NewProcessGroup | NoWindow | BreakawayFromJob, DetachedProcess | NewProcessGroup | NoWindow }
                .Select(flags => Start(line, folder, flags, errors.DangerousGetHandle())).FirstOrDefault(started => started > 0);
        }

        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = folder };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return Process.Start(start)!.Id;
    }, 0);

    /// <summary>執行程式取輸出：拿外部工具的結果，開不起來當沒有</summary>
    public static string Output(string program, string folder, string[] arguments) => Edge.Guard(() =>
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, WorkingDirectory = folder })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        errors.Wait();
        return output;
    }, "");

    /// <summary>啟動行程：取得編號後放掉控制代碼</summary>
    static unsafe int Start(string line, string folder, uint flags, nint errors)
    {
        const int useHandles = 0x100;
        const nuint inherited = 0x00020002;
        nuint size = 0;
        _ = InitializeAttributes(null, 1, 0, ref size);
        var attributes = stackalloc byte[(int)size];
        if (!InitializeAttributes(attributes, 1, 0, ref size) || !UpdateAttribute(attributes, 0, inherited, &errors, (nuint)sizeof(nint), 0, 0))
        {
            return 0;
        }

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = useHandles, Error = errors, Attributes = (nint)attributes };
        var buffer = (line + "\0").ToCharArray();
        var started = CreateProcess(null, buffer, IntPtr.Zero, IntPtr.Zero, true, flags | UnicodeEnvironment | ExtendedStartup, IntPtr.Zero, folder, ref startup, out var information);
        CloseHandle(information.Process);
        CloseHandle(information.Thread);
        return started ? information.ProcessId : 0;
    }

    /// <summary>啟動參數結構：呼叫 Windows 開程式要用</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, CountX, CountY, Fill, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error, Attributes;
    }

    /// <summary>行程資訊結構：接收新行程的控制代碼和編號</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    /// <summary>呼叫 Windows 建立行程：才能控制繼承和脫離工作群組</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string? application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation information);

    /// <summary>準備啟動屬性：放只交哪幾個控制代碼</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "InitializeProcThreadAttributeList")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool InitializeAttributes(byte* attributes, int count, int flags, ref nuint size);

    /// <summary>寫進啟動屬性：新行程只拿得到指定的控制代碼</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "UpdateProcThreadAttribute")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateAttribute(byte* attributes, int flags, nuint which, void* value, nuint size, nint before, nint written);

    /// <summary>放掉控制代碼：不佔住系統資源</summary>
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

}
