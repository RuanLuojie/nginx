using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Capped;

/// <summary>有上限地跑（Windows）：它和它開出來的每一支程式合起來，記憶體、支數都有上限；它一結束，開出來的全部一起關</summary>
internal static partial class Program
{
    private const uint ActiveProcess = 0x8, JobMemory = 0x200, KillOnClose = 0x2000;
    private const int ExtendedLimits = 9;

    /// <summary>程式入口：用法 capped &lt;最多幾 MB> &lt;最多幾支> &lt;最多幾秒> &lt;程式> &lt;參數…>；交回那支程式的結束碼，超過時間是 124</summary>
    public static int Main(string[] args)
    {
        var limits = new Limits { Flags = ActiveProcess | JobMemory | KillOnClose, Processes = uint.Parse(args[1]), Memory = nuint.Parse(args[0]) * 1024 * 1024 };
        var job = CreateJobObject(0, null);
        if (job == 0 || !SetInformationJobObject(job, ExtendedLimits, ref limits, Marshal.SizeOf<Limits>()) || !AssignProcessToJobObject(job, GetCurrentProcess()))
        {
            throw new Win32Exception();
        }

        using var process = Process.Start(new ProcessStartInfo(args[3], args[4..]) { UseShellExecute = false })!;
        return process.WaitForExit(TimeSpan.FromSeconds(int.Parse(args[2]))) ? process.ExitCode : 124;
    }

    /// <summary>上限：Windows 的 JOBOBJECT_EXTENDED_LIMIT_INFORMATION</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint Smallest, Largest;
        public uint Processes;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint OneMemory, Memory, PeakOne, PeakAll;
    }

    /// <summary>建立一組：裡面的程式一起算上限、一起關</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObject(nint attributes, string? name);

    /// <summary>設定上限：這一組最多用多少</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int kind, ref Limits limits, int size);

    /// <summary>放進一組：之後它開出來的都在裡面</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    /// <summary>自己：這一支程式的控制代碼</summary>
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();
}
