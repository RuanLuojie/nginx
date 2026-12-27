using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// 同一個市集的外掛互相看有沒有啟動：各自在自己的資料資料夾記「這段對話有啟動」；同名外掛蓋掉其中一個時，它的 hook 不會跑、沒有這個紀錄，
/// 其他外掛就看得出來。別的外掛有沒有這樣記、記在哪，看它自己的 text/running.json；沒有這個檔的是還不會記的舊版，不判斷。
/// 紀錄裡寫的是交過規則的版本：第 0 份規則的檔名就是對話編號，其他份後面加 .1、.2…
/// </summary>
internal sealed class Siblings(Place place)
{
    readonly string own = Folder.Name(Folder.Trimmed(place.Data));
    readonly string plugins = Path.GetFullPath(Path.Combine(place.Data, "..", ".."));

    /// <summary>市集名稱：資料資料夾叫「外掛-市集」</summary>
    string Market => string.Join("-", own.Split('-').Skip(1));

    JsonNode? Places => Json.Field(Disk.Json(Path.Combine(plugins, "installed_plugins.json")), "plugins");

    string Setting(string name) => Json.Text(place.Running, name);

    string Running => Path.Combine(place.Data, Setting("dir"));

    string Checked => Path.Combine(place.Data, Setting("checked"));

    /// <summary>沒做完的檢查</summary>
    public Undone Undone => new(Path.Combine(place.Data, Setting("undone_dir")), place.Running, Owed);

    /// <summary>要 Claude 告訴使用者的事</summary>
    public Owed Owed => new(Path.Combine(place.Data, Setting("tell_dir")), place.Running);

    /// <summary>這一版：外掛宣告檔寫的版本</summary>
    string Version => Json.Text(Disk.Json(Path.Combine(place.Plugin, ".claude-plugin", "plugin.json")), "version");

    static readonly Dictionary<bool, Func<int, string>> Suffix = new() { [true] = _ => "", [false] = part => "." + part };

    string MarkOf(string session, int part) => Path.Combine(Running, session + Suffix[part == 0](part));

    /// <summary>這段對話拿到這一版的這一份規則沒</summary>
    public bool Met(string session, int part) => Disk.Read(MarkOf(session, part)) == Version;

    /// <summary>記下這一版的這一份規則交過了</summary>
    public void Mark(string session, int part) => Disk.Write(MarkOf(session, part), Version);

    /// <summary>Claude Code 記的、裝著的外掛裡有沒有這一個</summary>
    public bool Installed() => Json.Pairs(Places).Any(pair => pair.Key == own.Split('-')[0] + "@" + Market);

    /// <summary>沒正常關掉的對話留下的紀錄，過了 keep_days 天清掉</summary>
    public DateTime Limit => DateTime.UtcNow.AddDays(-Json.Number(place.Running, "keep_days", 30));

    public void Sweep()
    {
        foreach (var folder in new[] { Running, Checked })
            Disk.Sweep(folder, "*", Limit);
        Undone.Sweep(Limit);
        Owed.Sweep(Limit);
    }

    /// <summary>對話關掉：拿掉紀錄</summary>
    public void Unmark(string session)
    {
        foreach (var file in Disk.Files(Running, session + ".*").Append(Path.Combine(Running, session)).Append(Path.Combine(Checked, session)))
            Disk.Delete(file);
        Undone.Forget(session);
        Owed.Forget(session);
    }

    /// <summary>一段對話只看一次，在 wei 交完規則之後的第一句話看（同一批載入的外掛這時都記好了）：有沒啟動的，交給 Claude 的字；都有啟動是空的</summary>
    public string Warn(string session, string folder)
    {
        var seen = Path.Combine(Checked, session);
        var names = Rule.Pick(File.Exists(seen), () => [], () => Silent(session, folder));
        Disk.Write(seen, "");
        return Rule.Pick(names.Count > 0, () => Owed.Owe(session, "silent", Setting("silent").Replace("{{names}}", string.Join("、", names))), () => "");
    }

    /// <summary>同一個市集裡，設定開著、這段對話卻沒啟動的外掛；有啟動的外掛好幾個時，只由名稱排最前面的那一個說，其他的交回空的</summary>
    List<string> Silent(string session, string folder)
    {
        var enabled = new Dictionary<string, bool>();
        foreach (var file in new[] { Path.Combine(plugins, "..", "settings.json"), Path.Combine(folder, ".claude", "settings.json"), Path.Combine(folder, ".claude", "settings.local.json") })
            foreach (var pair in Json.Pairs(Json.Field(Disk.Json(file), "enabledPlugins")))
                enabled[pair.Key] = Json.Value(pair.Value, false);
        var places = Places;
        var siblings = enabled.Where(pair => pair.Value & pair.Key.EndsWith("@" + Market, StringComparison.Ordinal))
            .Select(pair => (Id: pair.Key, Name: pair.Key.Split('@')[0]))
            .Where(plugin => plugin.Name + "-" + Market != own)
            .Select(plugin => (plugin.Name, Marks: Json.List(places, plugin.Id)
                .Select(where => Json.Text(Disk.Json(Path.Combine(Json.Text(where, "installPath"), "text", "running.json")), "dir"))
                .Where(marks => marks.Length > 0)
                .Select(marks => Path.Combine(plugins, "data", plugin.Name + "-" + Market, marks, session))
                .ToList()))
            .Where(plugin => plugin.Marks.Count > 0)
            .ToLookup(plugin => plugin.Marks.Any(File.Exists), plugin => plugin.Name);
        var speaks = siblings[true].All(name => string.CompareOrdinal(name, own) > 0);
        return siblings[false].Where(_ => speaks).ToList();
    }
}
