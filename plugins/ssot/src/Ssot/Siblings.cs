using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>
/// 同一個市集的外掛互相看有沒有啟動：各自在自己的資料資料夾記「這段對話有啟動」；同名外掛蓋掉其中一個時，它的 hook 不會跑、沒有這個紀錄，
/// 其他外掛就看得出來。別的外掛有沒有這樣記、記在哪，看它自己的 text/running.json；沒有這個檔的是還不會記的舊版，不判斷
/// </summary>
internal sealed class Siblings(Place place)
{
    readonly string own = Folder.Name(Folder.Trimmed(place.Data));
    readonly string plugins = Path.GetFullPath(Path.Combine(place.Data, "..", ".."));

    /// <summary>市集名稱：資料資料夾叫「外掛-市集」</summary>
    string Market => string.Join("-", own.Split('-').Skip(1));

    static JsonNode? Read(string path) => Json.Parse(Edge.Guard(() => File.ReadAllText(path, Encoding.UTF8), ""));

    JsonNode? Places => Json.Field(Read(Path.Combine(plugins, "installed_plugins.json")), "plugins");

    JsonNode? Settings => Read(Path.Combine(place.Text, "running.json"));

    string Running => Path.Combine(place.Data, Json.Text(Settings, "dir"));

    string Checked => Path.Combine(place.Kb, Json.Text(Settings, "checked"));

    /// <summary>記「有啟動」的資料夾；清舊版的資料時留著</summary>
    public string Marks => Running;

    /// <summary>沒做完的檢查</summary>
    public Undone Undone => new(Path.Combine(place.Kb, Json.Text(Settings, "undone_dir")), Settings, Owed);

    /// <summary>要 Claude 告訴使用者的事</summary>
    public Owed Owed => new(Path.Combine(place.Kb, Json.Text(Settings, "tell_dir")), Settings);

    /// <summary>這一版：外掛宣告檔寫的版本</summary>
    string Version => Json.Text(Read(Path.Combine(place.Plugin, ".claude-plugin", "plugin.json")), "version");

    /// <summary>這段對話碰過這一版沒：紀錄裡寫的是這一版</summary>
    public bool Met(string id) => Edge.Guard<string?>(() => File.ReadAllText(Path.Combine(Running, Session.SafeName(id))), null) == Version;

    /// <summary>Claude Code 記的、裝著的外掛裡有沒有這一個</summary>
    public bool Installed() => Json.Pairs(Places).Any(pair => pair.Key == own.Split('-')[0] + "@" + Market);

    /// <summary>記下這段對話碰過這一版，別的外掛看這個檔在不在，就知道 ssot 在這段對話有沒有啟動；沒正常關掉的對話留下的紀錄，過了 keep_days 天清掉</summary>
    public void Mark(string id)
    {
        var limit = DateTime.UtcNow.AddDays(-Json.Number(Settings, "keep_days", 30));
        foreach (var old in new[] { Running, Checked }.SelectMany(folder => Edge.Guard(() => Directory.GetFiles(folder), [])).Where(file => File.GetLastWriteTimeUtc(file) < limit))
            Edge.Guard(() => File.Delete(old));
        Undone.Sweep(limit);
        Owed.Sweep(limit);
        var mark = Path.Combine(Running, Session.SafeName(id));
        Edge.Guard(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
            File.WriteAllText(mark, Version);
        });
    }

    /// <summary>對話關掉：拿掉紀錄</summary>
    public void Unmark(string id)
    {
        foreach (var folder in new[] { Running, Checked })
            Edge.Guard(() => File.Delete(Path.Combine(folder, Session.SafeName(id))));
        Undone.Forget(Session.SafeName(id));
        Owed.Forget(Session.SafeName(id));
    }

    /// <summary>一段對話只看一次，在 ssot 自己記好之後的第一句話看（同一批載入的外掛這時都記好了）：有沒啟動的，交給 Claude，由它在回覆裡告訴使用者；都有啟動是 null</summary>
    public string? Warn(string id, string folder)
    {
        var seen = Path.Combine(Checked, Session.SafeName(id));
        var names = Rule.Pick(File.Exists(seen), () => [], () => Silent(id, folder));
        Touch(seen);
        var text = Json.Text(Settings, "silent").Replace("{{names}}", string.Join("、", names));
        return Rule.Pick<string?>(names.Count > 0, () => Json.Line(new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "UserPromptSubmit", ["additionalContext"] = Owed.Owe(Session.SafeName(id), "silent", text) },
        }), () => null);
    }

    /// <summary>同一個市集裡，設定開著、這段對話卻沒啟動的外掛；有啟動的外掛好幾個時，只由名稱排最前面的那一個說，其他的交回空的</summary>
    List<string> Silent(string id, string folder)
    {
        var enabled = new Dictionary<string, bool>();
        foreach (var file in new[] { Path.Combine(plugins, "..", "settings.json"), Path.Combine(folder, ".claude", "settings.json"), Path.Combine(folder, ".claude", "settings.local.json") })
            foreach (var pair in Json.Pairs(Json.Field(Read(file), "enabledPlugins")))
                enabled[pair.Key] = Json.Value(pair.Value, false);
        var places = Places;
        var siblings = enabled.Where(pair => pair.Value & pair.Key.EndsWith("@" + Market, StringComparison.Ordinal))
            .Select(pair => (Id: pair.Key, Name: pair.Key.Split('@')[0]))
            .Where(plugin => plugin.Name + "-" + Market != own)
            .Select(plugin => (plugin.Name, Marks: Json.List(places, plugin.Id)
                .Select(where => Json.Text(Read(Path.Combine(Json.Text(where, "installPath"), "text", "running.json")), "dir"))
                .Where(marks => marks.Length > 0)
                .Select(marks => Path.Combine(plugins, "data", plugin.Name + "-" + Market, marks, Session.SafeName(id)))
                .ToList()))
            .Where(plugin => plugin.Marks.Count > 0)
            .ToLookup(plugin => plugin.Marks.Any(File.Exists), plugin => plugin.Name);
        var speaks = siblings[true].All(name => string.CompareOrdinal(name, own) > 0);
        return siblings[false].Where(_ => speaks).ToList();
    }

    static void Touch(string path) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    });
}
