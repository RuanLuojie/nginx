using System.Text.Json.Nodes;

namespace Shared;

/// <summary>追蹤沒做完的檢查：被停掉時下一句話能告訴使用者</summary>
internal sealed class Undone(string folder, JsonNode? settings, Owed owed)
{
    /// <summary>Windows 要寫「允許刪除」，檔開著時才刪得掉；Linux 只有「不分享」才是獨占的鎖</summary>
    static FileShare Share => OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None;

    /// <summary>做一件事，做的時候留著紀錄；沒有名字的事件（例：對話結束）不留。做到一半出錯的，紀錄也會留下來</summary>
    public void Watch(string session, string eventName, Action work)
    {
        var name = Json.Text(Json.Field(settings, "undone_names"), eventName);
        var mark = Path.Combine(folder, $"{session}.{DateTime.UtcNow.Ticks}-{Environment.ProcessId}");
        using var held = session.Length > 0 && name.Length > 0 ? Edge.Guard(() => Open(mark, name), (FileStream?)null) : null;
        work();
        Edge.Guard(() => File.Delete(mark));
    }

    /// <summary>開記號檔並握住：程式還活著時別人看得出來</summary>
    static FileStream Open(string mark, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
        var held = new FileStream(mark, FileMode.CreateNew, FileAccess.Write, Share);
        held.Write(System.Text.Encoding.UTF8.GetBytes(name));
        held.Flush();
        return held;
    }

    /// <summary>列出記號檔：資料夾還沒建時當作沒有</summary>
    string[] Marks(string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern), []);

    /// <summary>告知沒做完的檢查：讓使用者知道，正在做的不算，每件只講一次</summary>
    public string Tell(string session)
    {
        var taken = new List<string>();
        foreach (var mark in Marks(session + ".*"))
        {
            var name = Edge.Guard<string?>(() =>
            {
                using var reader = new StreamReader(new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.None));
                return reader.ReadToEnd();
            }, null);
            if (name is not null)
            {
                Edge.Guard(() => File.Delete(mark));
                taken.Add(name);
            }
        }
        var names = taken.Where(name => name.Length > 0).Distinct().ToList();
        return names.Count > 0 ? owed.Ask(session, "undone", Json.Text(settings, "undone").Replace("{{names}}", string.Join("、", names))) : "";
    }

    /// <summary>對話關掉：這段對話的紀錄拿掉</summary>
    public void Forget(string session)
    {
        foreach (var mark in Marks(session + ".*"))
            Edge.Guard(() => File.Delete(mark));
    }

    /// <summary>沒正常關掉的對話留下的紀錄：limit 之前的清掉</summary>
    public void Sweep(DateTime limit) => Disk.Sweep(folder, "*", limit);
}
