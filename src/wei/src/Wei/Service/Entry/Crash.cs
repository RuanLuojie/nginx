using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Wei.Service.Entry;

/// <summary>當掉就結束：錯誤回報服務關著的 Windows 會讓當掉的程式停在那裡不結束，連到它、等它的別支就一直等</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class Crash
{
    /// <summary>接手看自己的錯誤輸出：.NET 當掉前一定先往那裡寫字，一寫就由 Windows 直接結束這一支；不經過 .NET，因為那時它已經壞了；接手之前由開它的那一支看著，全部接好才換過來，中間沒有空檔</summary>
    public static void Ends()
    {
        const uint incoming = 1, overlapped = 0x40000000, first = 0x00080000, onlyLocal = 8, forever = uint.MaxValue, once = 8;
        const int errors = 2, standardError = -12;
        const nint self = -1;
        var name = "wei-crash-" + Guid.NewGuid().ToString("N");
        var pipe = CreatePipe(@"\\.\pipe\" + name, incoming | overlapped | first, onlyLocal, 1, 0, 4096, 0, 0);
        if (pipe == -1)
        {
            throw new Win32Exception();
        }

        var writer = new NamedPipeClientStream(".", name, PipeDirection.Out);
        writer.Connect();
        var written = CreateEvent(0, 1, 0, 0);
        var reading = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        reading->EventHandle = written;
        ReadFile(pipe, NativeMemory.Alloc(1), 1, 0, reading);
        if (RegisterWait(out _, written, NativeLibrary.GetExport(NativeLibrary.Load("kernel32.dll"), "TerminateProcess"), self, forever, once) == 0)
        {
            throw new Win32Exception();
        }

        var file = OpenFile(writer.SafePipeHandle.DangerousGetHandle(), 0);
        GC.SuppressFinalize(writer.SafePipeHandle);
        SetStandard(standardError, 0);
        if (file < 0 || Replace(file, errors) != 0)
        {
            throw new InvalidOperationException("接不到自己的錯誤輸出");
        }
    }

    /// <summary>建管道：錯誤輸出寫進來的那一頭</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreatePipe(string name, uint open, uint mode, uint most, uint outgoing, uint incoming, uint wait, nint security);

    /// <summary>建一個通知：有字寫進來時系統把它打開</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true)]
    private static partial nint CreateEvent(nint security, int manual, int set, nint name);

    /// <summary>等著讀：不停下來等，讀到時由通知告訴</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ReadFile(nint file, void* into, uint length, nint got, NativeOverlapped* reading);

    /// <summary>通知一打開就由 Windows 的執行緒呼叫指定的函式：交給它的兩個值剛好是 TerminateProcess 要的</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "RegisterWaitForSingleObject", SetLastError = true)]
    private static partial int RegisterWait(out nint wait, nint signal, nint call, nint given, uint milliseconds, uint flags);

    /// <summary>放掉 Windows 的那一個標準輸出入：之後開的別支不會拿到</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "SetStdHandle")]
    private static partial int SetStandard(int which, nint handle);

    /// <summary>換成檔案編號：C 執行階段認編號，不認 Windows 的控制代碼</summary>
    [LibraryImport("ucrtbase.dll", EntryPoint = "_open_osfhandle")]
    private static partial int OpenFile(nint handle, int flags);

    /// <summary>換接標準輸出入：接到另一個檔案編號，.NET 當掉時寫字用的是 C 執行階段的這一個</summary>
    [LibraryImport("ucrtbase.dll", EntryPoint = "_dup2")]
    private static partial int Replace(int file, int which);
}
