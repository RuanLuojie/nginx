using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Disegno;

/// <summary>disegno 的程式：讀標準輸入的一個 hook 事件，印出要交給 Claude Code 的 JSON；出錯不擋住 Claude Code</summary>
internal static class Program
{
    static int Main() => Edge.Outermost(Run, _ => { }, 0);

    static int Run()
    {
        var payload = Json.Parse(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd()) as JsonObject;
        Rule.Pick(payload != null, () => new Hook().Answer(payload!, Print), () => Print(new JsonObject()));
        return 0;
    }

    static void Print(JsonObject output)
    {
        var stdout = Console.OpenStandardOutput();
        stdout.Write(Encoding.UTF8.GetBytes(Json.Line(output)));
        stdout.Flush();
    }
}

/// <summary>
/// disegno 的 hook：開對話時（含對話壓縮後重開）交給 Claude 一段短短的指路：做畫面、修畫面之前先讀哪幾份規則和範本，路徑寫絕對路徑；
/// 不交規則原文，所以規則加多少條都不會超過 Claude Code 一次 10,000 字的上限。
/// Claude 用 Read 讀規則、範本：直接放行、不跳權限詢問，讀成功才記下讀過；要改畫面檔時還沒讀完就擋下，列出還沒讀的那幾份。父 AI 和每個子 AI 各記各的
/// </summary>
internal sealed class Hook
{
    static readonly HashSet<string> WriteTools = ["Write", "Edit", "MultiEdit", "NotebookEdit"];
    static readonly HashSet<string> ShellTools = ["Bash", "PowerShell"];

    /// <summary>外掛資料夾：CLAUDE_PLUGIN_ROOT，沒有就從程式所在的位置往上找有 text/disegno.json 的那一層</summary>
    readonly string root = new[] { Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_ROOT") + "" }
        .Concat(Ancestors(new DirectoryInfo(AppContext.BaseDirectory)))
        .FirstOrDefault(folder => (folder.Length > 0) & File.Exists(Path.Combine(folder, "text", "disegno.json")), "");

    /// <summary>讀過的紀錄放在 Claude Code 給外掛放資料的資料夾：外掛更新、換版都不會動到</summary>
    readonly string data = Rule.First(Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_DATA") + "",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "plugins", "data", "disegno-nginx")).TrimEnd('\\', '/');

    readonly JsonNode? text;
    /// <summary>
    /// 同一個市集的外掛各自在自己的資料資料夾記「這段對話有啟動」；同名外掛蓋掉其中一個時，它的 hook 不會跑、沒有這個紀錄，其他外掛就看得出來。
    /// 別的外掛有沒有這樣記、記在哪個資料夾，看它自己的 text/running.json；沒有這個檔的是還不會記的舊版，不判斷
    /// </summary>
    readonly JsonNode? run;
    readonly Regex screen, script, shellWrites, tempPaths;
    /// <summary>每個事件的處理；表上沒有的一律什麼都不給</summary>
    readonly Dictionary<string, Func<JsonObject, JsonObject>> events;

    public Hook()
    {
        text = Read(Path.Combine(root, "text", "disegno.json"));
        run = Read(Path.Combine(root, "text", "running.json"));
        // 畫面檔的檔名：前面是檔名會有的字（或萬用字元），後面不再接字；所以 jQuery 的 .html(、.css( 不算
        screen = new Regex(@"[\w*\]\}]\.(" + Joined("screen_extensions") + @")(?![\w(])", RegexOptions.IgnoreCase);
        script = new Regex(@"\.(" + Joined("script_extensions") + ")$", RegexOptions.IgnoreCase);
        shellWrites = new Regex(Joined("shell_write_patterns"), RegexOptions.IgnoreCase);
        // 指令裡指到暫存資料夾的路徑（例：把抓下來的網頁存成暫存的 .html 來驗）：不是專案的畫面檔
        tempPaths = new Regex(@"[^\s""']*(" + Joined("temp_path_patterns") + @")[^\s""']*", RegexOptions.IgnoreCase);
        events = new()
        {
            ["SessionStart"] = SessionStart,
            ["UserPromptSubmit"] = Sentence,
            ["PreToolUse"] = Guard,
            ["PostToolUse"] = AfterTool,
            ["Stop"] = payload => Owed.Settle(SessionName(payload), payload),
            ["SessionEnd"] = SessionEnd,
        };
    }

    /// <summary>處理一個事件，把要交的東西印出去；做的時候留著紀錄，沒做完下一句話會講。外掛已經移除了就什麼都不做</summary>
    public void Answer(JsonObject payload, Action<JsonObject> print)
    {
        var name = Json.Text(payload, "hook_event_name");
        Rule.Pick(Removed(), () => print(new JsonObject()),
            () => Undone.Watch(SessionName(payload), name, () => print(events.GetValueOrDefault(name, _ => new JsonObject())(payload))));
    }

    Undone Undone => new(Path.Combine(data, Json.Text(run, "undone_dir")), run, Owed);

    Owed Owed => new(Path.Combine(data, Json.Text(run, "tell_dir")), run);

    // ---- 位置 ----

    static IEnumerable<string> Ancestors(DirectoryInfo? folder)
    {
        for (; folder != null; folder = folder.Parent)
            yield return folder.FullName;
    }

    static JsonNode? Read(string path) => Json.Parse(Edge.Guard(() => File.ReadAllText(path, Encoding.UTF8), ""));

    string Text(string name) => Json.Text(text, name);

    string Joined(string name) => string.Join("|", Json.List(text, name).Select(item => Json.Value(item, "")));

    string ReadFolder => Path.Combine(data, Text("read_dir"));
    string Running => Path.Combine(data, Json.Text(run, "dir"));
    string Checked => Path.Combine(data, Json.Text(run, "checked"));
    string Own => Path.GetFileName(data);
    /// <summary>資料資料夾叫「外掛-市集」</summary>
    string Mine => Own.Split('-')[0];
    string Market => string.Join("-", Own.Split('-').Skip(1));
    /// <summary>Claude Code 放外掛的資料夾（設定資料夾底下的 plugins）</summary>
    string Plugins => Path.GetFullPath(Path.Combine(data, "..", ".."));

    // ---- 要給的東西 ----

    /// <summary>外掛裡 rules/ 底下每一份規則的絕對路徑，照檔名排，每次交出去的都一樣；多放一個檔就會一起給，不用改程式</summary>
    List<string> RulePaths() =>
        Edge.Guard(() => Directory.GetFiles(Path.Combine(root, Text("rules_dir")), "*.md"), []).OrderBy(path => path, StringComparer.Ordinal).ToList();

    string Library => Path.Combine(root, Text("library"));

    /// <summary>改畫面檔之前要讀完的每一份：每一份規則，加上範本</summary>
    List<string> Required() => RulePaths().Append(Library).ToList();

    /// <summary>指路：要讀的規則一行一份，最後是範本的位置</summary>
    string Pointer() => Text("pointer").Replace("{{rules}}", string.Join("\n", RulePaths().Select(path => "* " + path))).Replace("{{library}}", Library);

    static JsonObject Told(string eventName, string context) =>
        new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = eventName, ["additionalContext"] = context } };

    static JsonObject Decide(string decision, string reason) =>
        new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = decision, ["permissionDecisionReason"] = reason } };

    // ---- 這段對話拿到這一版的指路沒、有沒有被移除 ----

    /// <summary>拿來當檔名的對話編號</summary>
    static string SessionName(JsonObject payload) => Regex.Replace(Json.Text(payload, "session_id"), "[^A-Za-z0-9_-]", "_");

    /// <summary>Claude Code 記的、裝著的外掛：{名稱@市集: [每一處裝在哪]}</summary>
    JsonNode? Installed() => Json.Field(Read(Path.Combine(Plugins, "installed_plugins.json")), "plugins");

    /// <summary>
    /// 這個外掛已經移除了：Claude Code 在程式資料夾放了 .orphaned_at，裝著的外掛裡也沒有它（換版時舊版也有 .orphaned_at，但外掛還裝著）。
    /// 移除前就開著的對話還會叫 hook，這時什麼都不做，免得把刪掉的資料資料夾又建回來
    /// </summary>
    bool Removed() => File.Exists(Path.Combine(root, ".orphaned_at")) & !Json.Pairs(Installed()).Any(pair => pair.Key == Mine + "@" + Market);

    static void Touch(string path) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
    });

    static string[] Entries(string folder) => Edge.Guard(() => Directory.GetFileSystemEntries(folder), []);

    static DateTime Changed(string path) => Edge.Guard(() => File.GetLastWriteTimeUtc(path), DateTime.MinValue);

    /// <summary>這一版：外掛宣告檔寫的版本</summary>
    string Version => Json.Text(Read(Path.Combine(root, ".claude-plugin", "plugin.json")), "version");

    /// <summary>指路交給這段對話的紀錄，裡面寫交的是哪一版；別的外掛看這個檔在不在，就知道 disegno 在這段對話有沒有啟動</summary>
    string GivenMark(JsonObject payload) => Path.Combine(Running, SessionName(payload));

    /// <summary>這段對話拿到這一版的指路沒</summary>
    bool Given(JsonObject payload) => Edge.Guard<string?>(() => File.ReadAllText(GivenMark(payload)), null) == Version;

    /// <summary>
    /// Claude 手上沒有這一版的指路時（開對話、對話壓縮後重開、開著的對話換上這一版）：清掉放太久的紀錄，交指路，記下這一版交過了；
    /// 沒正常關掉的對話留下的紀錄，過了 keep_days 天清掉
    /// </summary>
    JsonObject Give(JsonObject payload)
    {
        Sweep();
        var limit = DateTime.UtcNow.AddDays(-Json.Number(run, "keep_days", 30));
        foreach (var old in Entries(Running).Concat(Entries(Checked)).Where(path => Changed(path) < limit))
            Edge.Guard(() => File.Delete(old));
        Undone.Sweep(limit);
        Owed.Sweep(limit);
        var mark = GivenMark(payload);
        Edge.Guard(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
            File.WriteAllText(mark, Version);
        });
        return Told(Json.Text(payload, "hook_event_name"), Pointer());
    }

    void UnmarkRunning(JsonObject payload)
    {
        foreach (var folder in new[] { Running, Checked })
            Edge.Guard(() => File.Delete(Path.Combine(folder, SessionName(payload))));
    }

    /// <summary>同一個市集裡，設定開著、這段對話卻沒啟動的外掛；有啟動的外掛好幾個時，只由名稱排最前面的那一個說，其他的交回空的</summary>
    List<string> Silent(JsonObject payload)
    {
        var project = Path.Combine(Json.Text(payload, "cwd"), ".claude");
        var enabled = new Dictionary<string, bool>();
        foreach (var file in new[] { Path.Combine(Plugins, "..", "settings.json"), Path.Combine(project, "settings.json"), Path.Combine(project, "settings.local.json") })
            foreach (var pair in Json.Pairs(Json.Field(Read(file), "enabledPlugins")))
                enabled[pair.Key] = Json.Value(pair.Value, false);
        var places = Installed();
        var suffix = "@" + Market;
        var siblings = enabled.Where(pair => pair.Value & pair.Key.EndsWith(suffix, StringComparison.Ordinal))
            .Select(pair => pair.Key[..^suffix.Length])
            .Where(name => name != Mine)
            .Select(name => (Name: name, Marks: Json.List(places, name + suffix)
                .Select(where => Json.Text(Read(Path.Combine(Json.Text(where, "installPath"), "text", "running.json")), "dir"))
                .Where(folder => folder.Length > 0)
                .Select(folder => Path.Combine(Plugins, "data", name + "-" + Market, folder, SessionName(payload)))
                .ToList()))
            .Where(plugin => plugin.Marks.Count > 0)
            .ToLookup(plugin => plugin.Marks.Any(File.Exists), plugin => plugin.Name);
        var speaks = siblings[true].All(name => string.CompareOrdinal(name, Mine) > 0);
        return siblings[false].Where(_ => speaks).ToList();
    }

    /// <summary>一段對話只看一次，在 disegno 自己交完指路之後的第一句話看（同一批載入的外掛這時都記好了）：有沒啟動的，交給 Claude，由它在回覆裡告訴使用者</summary>
    JsonObject WarnSilent(JsonObject payload)
    {
        var seen = Path.Combine(Checked, SessionName(payload));
        var names = Rule.Pick(File.Exists(seen), () => [], () => Silent(payload));
        Touch(seen);
        var message = Json.Text(run, "silent").Replace("{{names}}", string.Join("、", names));
        return Rule.Pick(names.Count > 0, () => Told("UserPromptSubmit", Owed.Owe(SessionName(payload), "silent", message)), () => new JsonObject());
    }

    // ---- 讀過的紀錄 ----

    /// <summary>拿來當資料夾名的字：只留英數、底線、連字號</summary>
    static string Safe(string value) => "s-" + Regex.Replace(value, "[^A-Za-z0-9_-]", "_");

    /// <summary>一段對話一個資料夾</summary>
    string SessionFolder(JsonObject payload) => Path.Combine(ReadFolder, Safe(Json.Text(payload, "session_id")));

    /// <summary>父 AI 和每個子 AI 各一格：子 AI 的事件帶 agent_id</summary>
    string ReaderFolder(JsonObject payload) => Path.Combine(SessionFolder(payload), Safe(Rule.First(Json.Text(payload, "agent_id"), "main")));

    /// <summary>比路徑：斜線方向、大小寫都不管</summary>
    static string KeyOf(string path) => path.Replace('\\', '/').ToLowerInvariant();

    /// <summary>這個工具讀、寫的檔</summary>
    static string TargetOf(JsonObject payload)
    {
        var input = Json.Field(payload, "tool_input");
        return Rule.First(Json.Text(input, "file_path"), Json.Text(input, "notebook_path"));
    }

    /// <summary>這個工具是用 Read 讀規則或範本的話，讀的那一份的檔名；不是就沒有</summary>
    List<string> ReadNames(JsonObject payload)
    {
        var target = KeyOf(TargetOf(payload));
        return Required().Where(path => (Json.Text(payload, "tool_name") == "Read") & (KeyOf(path) == target)).Select(path => Path.GetFileName(path)).ToList();
    }

    /// <summary>這個 AI 還沒讀的每一份</summary>
    List<string> Missing(JsonObject payload)
    {
        var seen = Entries(ReaderFolder(payload)).Select(path => Path.GetFileName(path)).ToHashSet();
        return Required().Where(path => !seen.Contains(Path.GetFileName(path))).ToList();
    }

    static void Forget(string folder) => Edge.Guard(() => Directory.Delete(folder, true));

    /// <summary>對話沒正常關掉時留下的紀錄：超過 read_keep_days 天沒動的清掉</summary>
    void Sweep()
    {
        var limit = DateTime.UtcNow.AddDays(-Json.Number(text, "read_keep_days", 30));
        foreach (var folder in Entries(ReadFolder).Where(path => Edge.Guard(() => Directory.GetLastWriteTimeUtc(path), DateTime.MinValue) < limit))
            Forget(folder);
    }

    // ---- 要改畫面檔嗎 ----

    /// <summary>
    /// 這個工具會改到的東西，拿來看裡面有沒有畫面檔的那段字：
    /// 用 Write、Edit 寫一支腳本 → 腳本的檔名和內容（腳本提到畫面檔，跑起來多半就是去改它）；寫別的檔 → 檔名；
    /// 用 Bash、PowerShell 跑會寫檔的指令 → 整段指令，拿掉指到暫存資料夾的路徑；其他（只讀、只搜尋）→ 沒有
    /// </summary>
    string Touched(JsonObject payload)
    {
        var tool = Json.Text(payload, "tool_name");
        var input = Json.Field(payload, "tool_input");
        var target = TargetOf(payload);
        var command = Json.Text(input, "command");
        var rows = new (bool When, Func<string> Text)[]
        {
            (WriteTools.Contains(tool) & script.IsMatch(target), () => Json.Line(Rule.Or(input, new JsonObject()))),
            (WriteTools.Contains(tool), () => target),
            (ShellTools.Contains(tool) & shellWrites.IsMatch(command), () => tempPaths.Replace(command, "")),
            (true, () => ""),
        };
        return rows.First(row => row.When).Text();
    }

    // ---- 每種事件 ----

    /// <summary>開對話：交指路；對話壓縮後重開的，之前讀過的內容已經不在 Claude 手上，紀錄清掉、改畫面檔前重讀</summary>
    JsonObject SessionStart(JsonObject payload)
    {
        Rule.Pick(Json.Text(payload, "source") == "compact", () => Forget(SessionFolder(payload)), Rule.Nothing);
        return Give(payload);
    }

    /// <summary>送進來一句話：這段對話還沒拿到這一版的指路就先交；拿到了的，看別的外掛有沒有啟動；之前有檢查沒做完的，一起講</summary>
    JsonObject Sentence(JsonObject payload) => Undone.Tell(SessionName(payload), Rule.Pick(Given(payload), () => WarnSilent(payload), () => Give(payload)));

    /// <summary>
    /// 工具要跑之前：讀規則、範本的直接放行，不跳權限詢問（規則放在專案外，不放行的話每一份都要使用者按同意）；
    /// 要改畫面檔而這個 AI 還沒讀完的，擋下，列出還沒讀的
    /// </summary>
    JsonObject Guard(JsonObject payload)
    {
        JsonObject Checked()
        {
            var left = Missing(payload);
            var reason = Text("denied").Replace("{{missing}}", string.Join("\n", left.Select(path => "* " + path)));
            return Rule.Pick(left.Count > 0, () => Decide("deny", reason), () => new JsonObject());
        }
        var rows = new (bool When, Func<JsonObject> Answer)[]
        {
            (ReadNames(payload).Count > 0, () => new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "allow" } }),
            (screen.IsMatch(Touched(payload)), Checked),
            (true, () => new JsonObject()),
        };
        return rows.First(row => row.When).Answer();
    }

    /// <summary>工具做完：用 Read 讀完一份規則或範本，記下這個 AI 讀過這一份（被擋下、沒讀成的不會到這裡）</summary>
    JsonObject AfterTool(JsonObject payload)
    {
        foreach (var name in ReadNames(payload))
            Touch(Path.Combine(ReaderFolder(payload), name));
        return new JsonObject();
    }

    /// <summary>對話關掉：這段對話的紀錄清掉</summary>
    JsonObject SessionEnd(JsonObject payload)
    {
        Forget(SessionFolder(payload));
        UnmarkRunning(payload);
        Undone.Forget(SessionName(payload));
        Owed.Forget(SessionName(payload));
        return new JsonObject();
    }
}
