using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Shared;

/// <summary>排隊：好幾支程式要動同一份東西時一次只有一支在做；做到一半就結束的，系統自己讓下一支接著做；Linux 用檔案鎖，因為 .NET 的 Mutex 在編成原生的程式裡擋不到別支</summary>
internal sealed class Turn : IDisposable
{
    private readonly string path = "";
    private readonly Mutex? mutex;
    private readonly SafeFileHandle? file;

    /// <summary>等到輪到自己：name 是 Installed.Address 加上在排什麼；前一支做完會把鎖的檔刪掉，等到的是刪掉的那一個就重新排</summary>
    public Turn(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            mutex = new Mutex(false, @"Global\" + name);
            try
            {
                mutex.WaitOne();
            }
            catch (AbandonedMutexException)
            {
            }

            return;
        }

        const int create = 0x40, closeOnExecute = 0x80000, onlyOwner = 0b110_000_000, exclusive = 2, interrupted = 4;
        path = name + ".lock";
        do
        {
            file?.Dispose();
            file = new SafeFileHandle(Open(path, create | closeOnExecute, onlyOwner), true);
            while (file.IsInvalid || Lock(file, exclusive) != 0)
            {
                if (file.IsInvalid || Marshal.GetLastPInvokeError() != interrupted)
                {
                    throw new IOException($"{path}：{Marshal.GetLastPInvokeErrorMessage()}");
                }
            }
        }
        while (new FileInfo($"/proc/self/fd/{file.DangerousGetHandle()}").LinkTarget?.EndsWith(" (deleted)", StringComparison.Ordinal) == true);
    }

    /// <summary>做完了：換下一支，鎖的檔不留著</summary>
    public void Dispose()
    {
        if (mutex is not null)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            return;
        }

        File.Delete(path);
        file!.Dispose();
    }

    /// <summary>開檔（Linux）：直接問系統，因為 .NET 開檔時自己會先試著鎖，別支拿著時就開不了</summary>
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    /// <summary>鎖檔（Linux）：別支拿著時停著等，放開時系統叫醒</summary>
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Lock(SafeFileHandle file, int how);
}
