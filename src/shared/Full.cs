namespace Shared;

/// <summary>監看檔案的數量用完了（Linux）：每個使用者能同時監看幾個由電腦的設定決定，被別的程式占滿時講清楚是哪一個、怎麼調</summary>
internal sealed class Full(string setting) : IOException(
    $"wei 的 PLAN 服務開不起來：這台電腦能同時監看檔案的數量被用完了（設定 fs.inotify.{setting}，現在是 {Edge.Guard(() => File.ReadAllText("/proc/sys/fs/inotify/" + setting).Trim(), "?")}）。"
    + $"這段對話查不到 PLAN、存不進去，也不擋改檔。把數字調大，例如 sudo sysctl fs.inotify.{setting}=1048576，再開新的對話；要重開機後也算數，把 fs.inotify.{setting}=1048576 寫進 /etc/sysctl.d/wei.conf。")
{
    /// <summary>開始監看：數量用完時停在這裡，不會以為有在看</summary>
    public static void Start(FileSystemWatcher watcher)
    {
        const int instances = 24, watches = 28;
        Exception? failed = null;
        void Failed(object _, ErrorEventArgs error) => failed = error.GetException();
        watcher.Error += Failed;
        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch (IOException error)
        {
            failed = error;
        }

        watcher.Error -= Failed;
        if (failed is not null)
        {
            watcher.Dispose();
            throw OperatingSystem.IsWindows() ? failed : failed.HResult switch { instances => new Full("max_user_instances"), watches => new Full("max_user_watches"), _ => failed };
        }
    }
}
