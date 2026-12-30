namespace Wei;

/// <summary>交過規則的紀錄：每段對話拿到的都是現在這一版的規則；沒做完的檢查、欠使用者的話也記在旁邊</summary>
internal sealed class Handed(Place place)
{
    /// <summary>讀執行設定：名稱集中放在設定檔</summary>
    string Setting(string name) => Json.Text(place.Running, name);

    string Running => Path.Combine(place.Data, Setting("dir"));

    /// <summary>沒做完的檢查</summary>
    public Undone Undone => new(Path.Combine(place.Data, Setting("undone_dir")), place.Running, Owed);

    /// <summary>要 Claude 告訴使用者的事</summary>
    public Owed Owed => new(Path.Combine(place.Data, Setting("tell_dir")), place.Running);

    /// <summary>交付記號路徑：每段對話每份規則各記一個</summary>
    string MarkOf(string session, int part) => Path.Combine(Running, session + (part == 0 ? "" : "." + part));

    /// <summary>查規則是否已交：同一版不重複交給同一段對話</summary>
    public bool Met(string session, int part) => Disk.Read(MarkOf(session, part)) == place.Version;

    /// <summary>記下規則已交：下次不重複塞給 Claude</summary>
    public void Mark(string session, int part) => Disk.Write(MarkOf(session, part), place.Version);

    /// <summary>沒正常關掉的對話留下的紀錄，過了 keep_days 天清掉</summary>
    public DateTime Limit => DateTime.UtcNow.AddDays(-(int)place.Running!["keep_days"]!);

    /// <summary>清掉舊紀錄：資料夾不無限長大</summary>
    public void Sweep()
    {
        Disk.Sweep(Running, "*", Limit);
        Undone.Sweep(Limit);
        Owed.Sweep(Limit);
    }

    /// <summary>對話關掉：拿掉紀錄</summary>
    public void Unmark(string session)
    {
        foreach (var file in Disk.Files(Running, session + ".*").Append(Path.Combine(Running, session)))
            Disk.Delete(file);
        Undone.Forget(session);
    }
}
