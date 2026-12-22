using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>
/// Claude Code 的 hook：開對話時清掉舊版的資料、補整理上次沒整理完的；使用者送出一句話時記下這句話；
/// Claude 讀檔、改檔之前交出相關的知識；對話快被壓縮、對話結束時在背景整理這段對話
/// </summary>
internal sealed class Hooks
{
    static readonly HashSet<string> FileTools = ["Read", "Edit", "Write", "MultiEdit", "NotebookEdit"];
    static readonly string[] FormerFolders = ["ssot-hardskill", "knowledge-hardskill", "memory-hardskill"];
    /// <summary>被壓縮、清空後重新開始：之前給過的知識已經不在 Claude 眼前，要重新給</summary>
    static readonly HashSet<string> Restarts = ["compact", "clear"];
    static readonly TimeSpan SessionsKept = TimeSpan.FromDays(30);

    readonly Place place;
    readonly Func<Tuning> tuning;
    readonly Func<Bert> bert;
    readonly Action<string[]> spawn;
    /// <summary>每個事件的處理；表裡沒有的事件不處理</summary>
    readonly Dictionary<string, Func<JsonObject, string, string?>> events;

    /// <summary>建立 hook 的處理</summary>
    /// <param name="place">位置</param>
    /// <param name="tuning">查知識的參數（用到才讀）</param>
    /// <param name="bert">算向量的模型（用到才載入）</param>
    /// <param name="spawn">開背景工作的方法</param>
    public Hooks(Place place, Func<Tuning> tuning, Func<Bert> bert, Action<string[]> spawn)
    {
        this.place = place;
        this.tuning = tuning;
        this.bert = bert;
        this.spawn = spawn;
        events = new()
        {
            ["SessionStart"] = Start,
            ["UserPromptSubmit"] = Said,
            ["PreToolUse"] = BeforeFile,
            ["PreCompact"] = Organize,
            ["Stop"] = Replied,
            ["SessionEnd"] = End,
        };
    }

    /// <summary>處理一個 hook 事件，把要交的東西印出去；做的時候留著紀錄，沒做完下一句話會講</summary>
    /// <param name="payload">Claude Code 交來的事件</param>
    /// <param name="print">印出去的方法</param>
    public void Answer(JsonObject payload, Action<string?> print)
    {
        var id = Session.SafeName(Json.Text(payload, "session_id"));
        var name = Rule.Pick(Handled(id), () => Json.Text(payload, "hook_event_name"), () => "");
        new Siblings(place).Undone.Watch(id, name, () => print(Handle(payload)));
    }

    /// <summary>這個事件要不要處理</summary>
    bool Handled(string id) => (Environment.GetEnvironmentVariable("SSOT_INTERNAL") != "1") & (id.Length > 0) & !place.Removed;

    /// <summary>
    /// 處理一個 hook 事件；回要印給 Claude Code 的 JSON（沒有要交的是 null）；背景整理用的 claude 自己的對話（SSOT_INTERNAL=1）、沒有對話編號的、外掛已經移除的不處理；
    /// 拿著對話紀錄的鎖做，同時有好幾支 hook（例：一次讀好幾個檔）時一支做完下一支才讀、才寫，最多等 5 秒
    /// </summary>
    /// <param name="payload">Claude Code 交來的事件</param>
    public string? Handle(JsonObject payload)
    {
        var id = Json.Text(payload, "session_id");
        var name = Rule.Pick(Handled(Session.SafeName(id)), () => Json.Text(payload, "hook_event_name"), () => "");
        var handle = events.GetValueOrDefault(name, (_, _) => null);
        return Rule.Pick(events.ContainsKey(name), () => Store.Held(place, place.SessionsLock, 100, 50, () => handle(payload, id)), () => null);
    }

    /// <summary>開對話：記下這段對話開在哪個資料夾（被壓縮、清空後重新開始時，之前給過的知識要重新給）</summary>
    string? Start(JsonObject payload, string id)
    {
        Meet(id);
        var session = Session.Read(place, id);
        session.Project = Rule.First(session.Project, Json.Text(payload, "cwd"));
        Rule.Pick(Restarts.Contains(Json.Text(payload, "source")), session.Given.Clear, Rule.Nothing);
        session.Write(place, id);
        return null;
    }

    /// <summary>這段對話碰到這一版的 ssot 時先做的事（開對話，或開著的對話換上這一版）：清掉舊版留下的資料，記下碰過了，補整理之前沒整理完的對話</summary>
    void Meet(string id)
    {
        RemoveFormer();
        new Siblings(place).Mark(id);
        foreach (var file in Files(place.Jobs))
        {
            var job = Session.SafeName(Path.GetFileNameWithoutExtension(file));
            var state = Rule.Or(Job.Read(place, job), new Job());
            var length = Edge.Guard(() => new FileInfo(state.Transcript).Length, -1L);
            // 對話檔還在、比上次整理到的長：補整理；對話檔不在了：進度檔刪掉
            Rule.Pick(length > state.Offset, () => spawn(["organize", job]), Rule.Nothing);
            Rule.Pick(length < 0, () => Delete(file), Rule.Nothing);
        }
        foreach (var file in Files(place.Sessions).Where(file => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > SessionsKept))
            Delete(file);
    }

    static string[] Files(string folder) => Edge.Guard(() => Directory.GetFiles(folder, "*.json"), []);

    /// <summary>
    /// 清掉舊版的知識和資料：資料資料夾（名字是 ssot- 開頭的才算）裡除了這一版的 kb/ 和「有啟動」的紀錄都刪，再刪掉更早的版本用過的資料夾；
    /// 刪不掉的（被別的程式開著）下次開對話再刪
    /// </summary>
    void RemoveFormer()
    {
        var ours = Folder.Name(place.Data).StartsWith("ssot-", StringComparison.Ordinal);
        var parent = Path.GetDirectoryName(Folder.Trimmed(place.Data)) + "";
        var entries = Edge.Guard(() => Directory.GetFileSystemEntries(place.Data), [])
            .Concat(FormerFolders.Where(_ => parent.Length > 0).Select(name => Path.Combine(parent, name)))
            .Where(entry => ours & !Folder.Same(entry, place.Kb) & !Folder.Same(entry, new Siblings(place).Marks) & !Folder.Same(entry, place.Data));
        foreach (var entry in entries.Append(place.FormerWork))
            Delete(entry);
    }

    /// <summary>
    /// 使用者送出一句話：記下他自己打的字（貼上的、引用的不算），讀改檔時拿來查知識；
    /// 這段對話還沒碰過這一版（開著的對話換上這一版）就先做碰到時要做的事；碰過了的，同一個市集有外掛沒啟動就告訴使用者；
    /// 之前有檢查沒做完的，一起講
    /// </summary>
    string? Said(JsonObject payload, string id)
    {
        var siblings = new Siblings(place);
        var met = siblings.Met(id);
        Rule.Pick(met, Rule.Nothing, () => Meet(id));
        var session = Session.Read(place, id);
        session.Prompt = Words.OwnWords(Json.Text(payload, "prompt"));
        session.Project = Rule.First(session.Project, Json.Text(payload, "cwd"));
        session.Write(place, id);
        var warned = Rule.Pick(met, () => siblings.Warn(id, Json.Text(payload, "cwd")), () => null);
        var told = siblings.Undone.Tell(Session.SafeName(id), Rule.Or(Json.Parse(warned + "") as JsonObject, new JsonObject()));
        return Rule.Pick<string?>(told.Count > 0, () => Json.Line(told), () => null);
    }

    /// <summary>要結束回覆：該告訴使用者的事還沒講就擋下</summary>
    string? Replied(JsonObject payload, string id)
    {
        var answer = new Siblings(place).Owed.Settle(Session.SafeName(id), payload);
        return Rule.Pick<string?>(answer.Count > 0, () => Json.Line(answer), () => null);
    }

    /// <summary>
    /// Claude 讀檔、改檔之前：記下這個檔在哪個專案（不在專案裡的沿用上一次的）；使用者最後一句話有講到事情，
    /// 就用這句話和這個檔名查這個專案的、共用的、這句話講到名字的知識，照規則挑出要給的；這段對話給過、之後沒改過的不再給
    /// </summary>
    string? BeforeFile(JsonObject payload, string id)
    {
        var input = Json.Field(payload, "tool_input");
        var file = Rule.First(Json.Text(input, "file_path"), Json.Text(input, "notebook_path"));
        var session = Session.Read(place, id);
        var book = Store.ReadOrEmpty(place);
        session.Working = Rule.First(Search.ProjectOf(file, session.Project, book.Items), session.Working);
        session.Write(place, id);
        var asked = FileTools.Contains(Json.Text(payload, "tool_name")) & Search.HasTopic(book.Items, session.Prompt, tuning());
        return Rule.Pick(asked, () => Give(book, file, session, id), () => null);
    }

    string? Give(Book book, string file, Session session, string id)
    {
        var settings = tuning();
        var model = bert();
        var query = (session.Prompt + "\n" + Folder.Name(file)).Trim();
        var candidates = Search.Candidates(book.Items, session.Working, session.Prompt);
        foreach (var item in candidates.Where(item => item.Vector.Length == 0))
            item.Vector = model.Embed(item.Searchable, settings.ItemLength);
        var vector = model.Embed(settings.Prefix + query, settings.QueryLength);
        var picked = Search.Pick(Search.Rank(candidates, query, vector, settings), settings)
            .Select(scored => scored.Item)
            .Where(item => session.Given.GetValueOrDefault(item.Id) != item.Updated)
            .ToList();
        foreach (var item in picked)
            session.Given[item.Id] = item.Updated;
        session.Write(place, id);
        return Rule.Pick<string?>(picked.Count > 0, () => Json.Line(new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["additionalContext"] = Render(picked) },
        }), () => null);
    }

    /// <summary>交給 Claude 的知識：每條整條（編號、專案、知識名稱、知識目的、內容），附註以現在的為準</summary>
    public static string Render(IEnumerable<Item> items) =>
        "<ssot-knowledge>\nssot 知識庫裡跟這一步有關的知識（從之前的對話整理出來；跟現在的程式或使用者剛說的不一致時，以現在的為準）：\n\n" +
        string.Join("\n\n", items.Select(item => item.Render())) + "\n</ssot-knowledge>";

    /// <summary>對話快被壓縮、對話結束：記下對話檔在哪，在背景整理（hook 不等它）；沒給對話檔就不整理</summary>
    string? Organize(JsonObject payload, string id)
    {
        var transcript = Json.Text(payload, "transcript_path");
        Rule.Pick(transcript.Length > 0, () =>
        {
            var job = Rule.Or(Job.Read(place, id), new Job());
            job.Transcript = transcript;
            job.Project = Rule.First(job.Project, Session.Read(place, id).Project, Json.Text(payload, "cwd"));
            job.Write(place, id);
            spawn(["organize", id]);
        }, Rule.Nothing);
        return null;
    }

    /// <summary>對話結束：拿掉「有啟動」的紀錄，在背景整理</summary>
    string? End(JsonObject payload, string id)
    {
        new Siblings(place).Unmark(id);
        return Organize(payload, id);
    }

    /// <summary>刪一個檔或資料夾；不存在、刪不掉就算了</summary>
    static void Delete(string path)
    {
        Edge.Guard(() => Directory.Delete(path, true));
        Edge.Guard(() => File.Delete(path));
    }
}
