using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Shared;

/// <summary>排隊：好幾支程式要動同一份東西時一次只有一支在做；做到一半就結束的，系統自己讓下一支接著做；Linux 用檔案鎖，因為 .NET 的 Mutex 在編成原生的程式裡擋不到別支，放鎖的位置也會照 .NET 的版本和 HOME 變</summary>
internal sealed class Turn : IDisposable
{
    private readonly string path = "";
    private readonly Mutex? mutex;
    private readonly SafeFileHandle? file;

    /// <summary>輪到自己了：不等的時候，別支拿著就是 false</summary>
    public bool Held { get; } = true;

    /// <summary>等到輪到自己：name 是 Installed.Address 加上在排什麼；waits 寫 false 是不等，拿不到就算了；前一支做完會把鎖的檔刪掉，等到的是刪掉的那一個就重新排</summary>
    public Turn(string name, bool waits = true)
    {
        if (OperatingSystem.IsWindows())
        {
            mutex = new Mutex(false, @"Global\" + name);
            try
            {
                Held = mutex.WaitOne(waits ? Timeout.Infinite : 0);
            }
            catch (AbandonedMutexException)
            {
            }

            return;
        }

        const int create = 0x40, closeOnExecute = 0x80000, onlyOwner = 0b110_000_000, exclusive = 2, atOnce = 4, interrupted = 4, taken = 11;
        path = name + ".lock";
        do
        {
            file?.Dispose();
            file = new SafeFileHandle(Open(path, create | closeOnExecute, onlyOwner), true);
            while (file.IsInvalid || Lock(file, waits ? exclusive : exclusive | atOnce) != 0)
            {
                if (!file.IsInvalid && Marshal.GetLastPInvokeError() == taken)
                {
                    Held = false;
                    return;
                }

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
        if (Held)
        {
            mutex?.ReleaseMutex();
            if (file is not null)
            {
                File.Delete(path);
            }
        }

        mutex?.Dispose();
        file?.Dispose();
    }

    /// <summary>開檔（Linux）：直接問系統，因為 .NET 開檔時自己會先試著鎖，別支拿著時就開不了</summary>
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    /// <summary>鎖檔（Linux）：別支拿著時停著等，放開時系統叫醒</summary>
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Lock(SafeFileHandle file, int how);
}
