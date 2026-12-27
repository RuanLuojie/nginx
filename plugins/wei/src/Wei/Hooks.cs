using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// Claude Code 的 hook。每個事件跑一次，帶一個參數：數字是交第幾份規則（開對話、送進訊息時開好幾個 hook，各交一份）；
/// said 是送進訊息時的其他事（記下這句話、講過還沒確定的功能叫 Claude 看他是不是同意）
/// </summary>
internal sealed class Hooks
{
    static readonly HashSet<string> FileTools = ["Read", "Edit", "Write", "MultiEdit", "NotebookEdit"];
    static readonly HashSet<string> Lookups = ["plan_list", "plan_get", "knowledge_get"];
    /// <summary>被壓縮、清空後重新開始：之前給過的知識、拿過的 PLAN 已經不在 Claude 眼前，要重新給、重新查</summary>
    static readonly HashSet<string> Restarts = ["compact", "clear"];

    readonly Place place;
    readonly Func<Tuning> tuning;
    readonly Func<Bert> bert;
    readonly Func<string[], bool> spawn;
    readonly Siblings siblings;
    readonly Style style;
    readonly Draft draft;
    readonly Gate gate;
    readonly Rounds rounds;
    /// <summary>交第幾份規則；不是交規則的那個 hook 是 -1</summary>
    readonly int part;
    /// <summary>每個事件的處理；表裡沒有的事件不處理</summary>
    readonly Dictionary<string, Func<Happening, JsonObject?>> events;

    /// <param name="place">位置</param>
    /// <param name="mode">hook 帶的參數</param>
    /// <param name="tuning">查知識的參數（用到才讀）</param>
    /// <param name="bert">算向量的模型（用到才載入）</param>
    /// <param name="spawn">開背景工作的方法，交回開成了沒</param>
    public Hooks(Place place, string mode, Func<Tuning> tuning, Func<Bert> bert, Func<string[], bool> spawn)
    {
        (this.place, this.tuning, this.bert, this.spawn) = (place, tuning, bert, spawn);
        var checks = new Checks(place);
        (siblings, style, draft, gate, rounds) = (new(place), new(place), new(place), new(place, checks), new(place, checks));
        part = Edge.Guard(() => int.Parse(mode), -1);
        events = new()
        {
            ["SessionStart"] = Give,
            ["UserPromptSubmit"] = Rule.Pick<Func<Happening, JsonObject?>>(part < 0, () => Said, () => Rules),
            ["PreToolUse"] = Before,
            ["PostToolUse"] = After,
            ["PostToolUseFailure"] = Failed,
            ["PreCompact"] = Organize,
            ["Stop"] = Stop,
            ["SessionEnd"] = End,
        };
    }

    /// <summary>處理一個 hook 事件，把要交的東西印出去；做的時候留著紀錄，沒做完下一句話會講</summary>
    public void Answer(JsonObject payload, Action<string> print)
    {
        var happening = new Happening(payload);
        var name = Rule.Pick(Handled(happening), () => happening.Name, () => "");
        siblings.Undone.Watch(happening.Id, name, () => print(Handle(payload)));
    }

    /// <summary>
    /// 這個事件要不要處理：背景整理用的 claude 自己的對話（WEI_INTERNAL=1）、沒有對話編號的、外掛已經移除的不處理；
    /// 子 AI 裡的只處理用工具前後（門禁對子 AI 也要擋），其他是給主對話的
    /// </summary>
    bool Handled(Happening happening) => (Environment.GetEnvironmentVariable("WEI_INTERNAL") != "1") & (happening.Id.Length > 0) & events.ContainsKey(happening.Name)
        & (!happening.Inside | happening.Name.Contains("ToolUse", StringComparison.Ordinal)) & !place.Removed;

    /// <summary>
    /// 處理一個 hook 事件；回要印給 Claude Code 的 JSON（沒有要交的是空的物件）；
    /// 拿著對話紀錄的鎖做，同時有好幾支 hook（例：一次讀好幾個檔）時一支做完下一支才讀、才寫，最多等 5 秒
    /// </summary>
    public string Handle(JsonObject payload)
    {
        var happening = new Happening(payload);
        return Json.Line(Rule.Or(Rule.Pick(Handled(happening), () => Store.Held(place.TalksLock, 100, 50, () => events[happening.Name](happening)), () => null), new JsonObject()));
    }

    // ---- 規則 ----

    /// <summary>這段對話碰到這一版的 wei 時先做的事：清過期的紀錄、重新產生風格一覽頁、補整理之前沒整理完的對話；只由第 0 份的 hook 做</summary>
    void Meet()
    {
        CleanOld();
        siblings.Sweep();
        Disk.Sweep(place.Talks, "*.json", siblings.Limit);
        Disk.Sweep(place.In("heard_dir"), "*.json", siblings.Limit);
        rounds.Sweep(siblings.Limit);
        style.Refresh();
        foreach (var file in Disk.Files(place.Jobs, "*.json"))
        {
            var job = Path.GetFileNameWithoutExtension(file);
            var state = Rule.Or(Job.Read(place, job), new Job());
            var length = Edge.Guard(() => new FileInfo(state.Transcript).Length, -1L);
            // 對話檔還在、比上次整理到的長：補整理；對話檔不在了：進度檔刪掉
            Rule.Pick(length > state.Offset, () => spawn(["organize", job]), () => false);
            Rule.Pick(length < 0, () => Disk.Delete(file), () => false);
        }
    }

    /// <summary>清掉舊版留下、現在用不到的：只清列出來的這幾個名字，別的外掛的資料不碰</summary>
    void CleanOld()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = Json.Texts(place.Texts, "old_homes").Select(name => Path.Combine(home, name))
            .Concat(Json.Texts(place.Texts, "old_data").Select(name => Path.Combine(place.Data, "..", name)))
            .Concat(Json.Texts(place.Texts, "old_dirs").Select(name => Path.Combine(place.Data, name)));
        foreach (var folder in folders.Where(Directory.Exists))
            Disk.DeleteFolder(folder);
        foreach (var name in Json.Texts(place.Texts, "old_files"))
            Disk.Delete(Path.Combine(place.Data, name));
    }

    /// <summary>Claude 手上沒有這一版的規則時（開對話、對話被壓縮之後、開著的對話換上這一版）：交自己那一份，記下這一版交過了</summary>
    JsonObject? Give(Happening happening)
    {
        Rule.Pick(part == 0, () => Begin(happening), Rule.Nothing);
        siblings.Mark(happening.Id, part);
        return Reply.Told(happening.Name, new Rules(place).Parts(happening.Id).ElementAtOrDefault(part) + "");
    }

    void Begin(Happening happening)
    {
        Meet();
        var talk = Talk.Of(place, happening.Id);
        talk.Project = Rule.First(talk.Project, happening.Opened);
        Rule.Pick(Restarts.Contains(Json.Text(happening.Payload, "source")), () =>
        {
            talk.Given.Clear();
            talk.Sought.Clear();
            talk.Looked.Clear();
            talk.Got.Clear();
        }, Rule.Nothing);
        talk.Write(place, happening.Id);
    }

    /// <summary>送進來一則訊息：這段對話還沒拿到這一版的規則就先交；拿到了的，由第 0 份的 hook 看別的外掛有沒有啟動</summary>
    JsonObject? Rules(Happening happening) => Change.Table<Func<JsonObject?>>(
        (!siblings.Met(happening.Id, part), () => () => Give(happening)),
        (part == 0, () => () => Reply.Told(happening.Name, siblings.Warn(happening.Id, happening.Opened))),
        (true, () => () => null))();

    // ---- 一則訊息、結束回覆 ----

    /// <summary>
    /// 送進來一則訊息。開始新的一輪、看起來是使用者打的：這時 Claude Code 沒說是誰送的，先記著，等這一輪的下一個事件再認；
    /// 做到一半打進來的就是使用者打的。之前有檢查沒做完的，交給 Claude 告訴使用者
    /// </summary>
    JsonObject? Said(Happening happening)
    {
        var (talk, told) = Open(happening);
        talk.Project = Rule.First(talk.Project, happening.Opened);
        talk.Started = true;
        var begins = (happening.Turn.Length == 0) | (happening.Turn != talk.Turn);
        talk.Turn = happening.Turn;
        var now = Change.Table<Func<string>>(
            (happening.Typed.Length == 0, () => () => gate.Others(talk, happening.Relayed, begins)),
            (begins & (happening.Turn.Length > 0), () => () =>
            {
                talk.Arrival = Stamp(happening, talk);
                return "";
            }),
            (true, () => () => Heard(talk, Stamp(happening, talk))))();
        talk.Write(place, happening.Id);
        var moment = rounds.Moment(happening, talk, new Fact("說話", "", "這一輪", "", "使用者送出一句話", happening.Typed));
        return Reply.Told(happening.Name, Reply.Joined(told, now, siblings.Undone.Tell(happening.Id), moment));
    }

    /// <summary>這段對話的紀錄。開始這一輪的那句話還沒認出是誰送的，先認：使用者打的就記下來，交回要 Claude 怎麼看這句話；程式自己送的不算他講的</summary>
    (Talk Talk, string Told) Open(Happening happening)
    {
        var talk = Talk.Of(place, happening.Id);
        var arrival = talk.Arrival;
        talk.Arrival = Arrival.None;
        // 有還沒認的那句話才讀對話檔：對話檔可能有好幾 GB，每個事件都讀會慢到被停掉
        return (talk, Rule.Pick(arrival.Prompt.Length == 0, () => "", () =>
            Rule.Pick(Transcript.Automatic(Json.Text(happening.Payload, "transcript_path"), arrival.From, talk.Turn), () => gate.Others(talk, false, true), () => Heard(talk, arrival))));
    }

    /// <summary>這句話是使用者打的：記下這句話和時間，講給他看過、還沒確定的功能，叫 Claude 看這句話是不是同意</summary>
    string Heard(Talk talk, Arrival arrival)
    {
        talk.Styles = talk.Styles.Append(style.Asked(arrival.Prompt)).TakeLast(2).ToList();
        (talk.Prompt, talk.Collided, talk.Iso, talk.Time) = (Words.OwnWords(arrival.Prompt), false, arrival.Iso, arrival.Time);
        return gate.Typed(talk);
    }

    /// <summary>這句話送進來的那一刻</summary>
    Arrival Stamp(Happening happening, Talk talk)
    {
        var length = Edge.Guard(() => new FileInfo(Json.Text(happening.Payload, "transcript_path")).Length, 0L);
        // 記下的時間用這個檔剛寫好的修改時間：之後拿來比的是別的檔的修改時間，作業系統記檔案時間的時鐘比較粗，直接用現在的時間比，剛改的檔可能被當成比這句話舊
        talk.Write(place, happening.Id);
        var time = new[] { Disk.Changed(Talk.PathOf(place, happening.Id)).Ticks }.Where(written => written > DateTime.UtcNow.AddMinutes(-1).Ticks).FirstOrDefault(DateTime.UtcNow.Ticks);
        return new Arrival(happening.Prompt, time, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss"), length);
    }

    /// <summary>
    /// 要結束回覆：這一輪動過的檔不合規則、這一句話還沒存過草稿、存進 PLAN 的還沒講給使用者看、該告訴使用者的事還沒講，就擋下。
    /// 還沒存草稿的先擋那一個：那一則還不是給使用者看的定稿
    /// </summary>
    JsonObject? Stop(Happening happening)
    {
        var (talk, told) = Open(happening);
        var undrafted = draft.Missing(happening, talk);
        var why = Reply.Joined(rounds.Done(happening, talk),
            Rule.Pick(undrafted.Length > 0, () => undrafted, () => Reply.Joined(gate.Replied(happening, talk), Json.Text(siblings.Owed.Settle(happening.Id, happening.Payload), "reason"))));
        talk.Write(place, happening.Id);
        return Rule.Pick(why.Length > 0, () => Reply.Block(Reply.Joined(told, why)), () => (JsonObject?)null);
    }

    // ---- 用工具前後 ----

    /// <summary>
    /// 用工具之前，照順序第一個成立的：碰到風格資料夾、又不是使用者打 /wei:style 的，擋下；wei 自己的工具、wei 要 Claude 讀寫的檔，放行不跳詢問；
    /// 還不能動工的，擋下；收不回來的指令、要問使用者的話，先交一次管它的規則；其他的交出相關的知識
    /// </summary>
    JsonObject? Before(Happening happening)
    {
        var (talk, told) = Open(happening);
        var why = Change.Table<Func<string>>(
            (style.Touched(happening) & (happening.Inside | !talk.Styles.Any(asked => asked)), () => () => place.Say("style_denied")),
            (happening.Own.Length > 0, () => () => gate.BeforePlan(happening, talk)),
            (true, () => () => Rule.Pick(draft.Own(happening), () => "", () => Unfit(happening, talk))))();
        talk.Write(place, happening.Id);
        return Reply.With(Change.Table<Func<JsonObject?>>(
            (why.Length > 0, () => () => Reply.Deny(why)),
            ((happening.Own.StartsWith("plan_", StringComparison.Ordinal) | Lookups.Contains(happening.Own)) | draft.Own(happening), () => Reply.Allow),
            (FileTools.Contains(happening.Tool), () => () => Know(happening, talk)),
            (true, () => () => null))(), happening.Name, told);
    }

    /// <summary>還不能做的原因：先看能不能動工，再看這個動作合不合規則；不擋是空的</summary>
    string Unfit(Happening happening, Talk talk)
    {
        var why = gate.BeforeFile(happening, talk);
        return Rule.Pick((why.Length > 0) | !talk.Started, () => why, () => rounds.Before(happening, talk, gate.Touching(happening)));
    }

    /// <summary>工具沒做成：這一輪第一次沒做成時，交出找原因的那幾句</summary>
    JsonObject? Failed(Happening happening)
    {
        var (talk, told) = Open(happening);
        talk.Write(place, happening.Id);
        return Reply.Told(happening.Name, Reply.Joined(told, rounds.Moment(happening, talk, new Fact("指令", "", "這一輪", "", "第一次失敗", "是"))));
    }

    /// <summary>工具做完：碰到風格資料夾就重新產生一覽頁；寫好草稿就寫材料、提醒自己撞；改了 PLAN 就交回要不要等使用者；改了檔就記下這一輪動過工</summary>
    JsonObject? After(Happening happening)
    {
        var (talk, answered) = Open(happening);
        Rule.Pick(style.Touched(happening), style.Refresh, Rule.Nothing);
        var told = Change.Table<Func<string>>(
            (draft.Written(happening) & !happening.Inside, () => () => Written(happening, talk)),
            (happening.Own.Length > 0, () => () => gate.AfterPlan(happening, talk)),
            (true, () => () =>
            {
                gate.AfterFile(happening, talk);
                rounds.After(happening, talk);
                return "";
            }))();
        talk.Write(place, happening.Id);
        return Reply.Told(happening.Name, Reply.Joined(answered, told));
    }

    /// <summary>存好草稿：寫材料、提醒自己撞；這一輪動過的檔不合規則的，趁打出定稿之前改</summary>
    string Written(Happening happening, Talk talk)
    {
        var text = Disk.Read(happening.Target);
        return Reply.Joined(draft.Collide(happening, talk, happening.Target), rounds.Drafted(happening, talk, text));
    }

    // ---- 知識 ----

    /// <summary>
    /// Claude 讀檔、改檔之前：記下這個檔在哪個專案（不在專案裡的沿用上一次的）；使用者最後一句話有講到事情，
    /// 就用這句話查這個專案的、每個專案都要照做的、這句話講到名字的專案的，給最像的幾格；這段對話給過、之後沒改過的不再給。
    /// 同一句話在同一個資料夾找過就不再找：答案一樣，知識多時每讀一個檔都找一次會慢
    /// </summary>
    JsonObject? Know(Happening happening, Talk talk)
    {
        var folder = Folder.Key(Path.GetDirectoryName(happening.Target) + "");
        var seeking = $"{talk.Time}|{talk.Prompt}|{File.GetLastWriteTimeUtc(place.Book).Ticks}";
        Rule.Pick(talk.Seeking == seeking, Rule.Nothing, talk.Sought.Clear);
        talk.Seeking = seeking;
        return Rule.Pick(talk.Sought.ContainsKey(folder), () =>
        {
            talk.Working = Rule.First(talk.Sought[folder], talk.Working);
            talk.Write(place, happening.Id);
            return null;
        }, () => Seek(happening, talk, folder));
    }

    JsonObject? Seek(Happening happening, Talk talk, string folder)
    {
        var book = Store.ReadOrEmpty(place);
        talk.Sought[folder] = Search.ProjectOf(place, happening.Target, talk.Project, Search.Names(book.Items));
        talk.Working = Rule.First(talk.Sought[folder], talk.Working);
        talk.Write(place, happening.Id);
        var keywords = Search.Of(book.Items, tuning());
        return Rule.Pick(Search.HasTopic(keywords, talk.Prompt, tuning()), () => Pick(book, keywords, happening, talk), () => null);
    }

    JsonObject? Pick(Book book, Keywords keywords, Happening happening, Talk talk)
    {
        var settings = tuning();
        var candidates = Search.Candidates(book.Items, talk.Working, talk.Prompt, settings);
        var vector = bert().Embed(settings.Prefix + talk.Prompt, settings.QueryLength);
        var picked = Search.Rank(book.Items, keywords, candidates, talk.Prompt, vector, settings).Take(settings.Give)
            .Select(scored => scored.Item)
            .Where(item => talk.Given.GetValueOrDefault(item.Id) != item.Updated)
            .ToList();
        foreach (var item in picked)
            talk.Given[item.Id] = item.Updated;
        talk.Write(place, happening.Id);
        return Rule.Pick(picked.Count > 0, () => Reply.Told("PreToolUse", Render(picked)), () => (JsonObject?)null);
    }

    /// <summary>交給 Claude 的知識：開頭說明怎麼用，一格一行（編號、專案、名稱、答案）</summary>
    string Render(IEnumerable<Item> items) =>
        "<wei-knowledge>\n" + place.Say("knowledge") + "\n" + string.Join("\n", items.Select(item => item.Render())) + "\n</wei-knowledge>";

    /// <summary>對話快被壓縮、對話結束：記下對話檔在哪，在背景整理（hook 不等它）；沒給對話檔就不整理</summary>
    JsonObject? Organize(Happening happening)
    {
        var transcript = Json.Text(happening.Payload, "transcript_path");
        Rule.Pick(transcript.Length > 0, () =>
        {
            var job = Rule.Or(Job.Read(place, happening.Id), new Job());
            job.Transcript = transcript;
            job.Project = Rule.First(job.Project, Talk.Of(place, happening.Id).Project, happening.Opened);
            job.Write(place, happening.Id);
            return spawn(["organize", happening.Id]);
        }, () => false);
        return null;
    }

    /// <summary>
    /// 對話結束：在背景整理知識；清掉這段對話的暫存。這段對話的紀錄留著，過期才清：
    /// 接著開同一段對話時，還沒定的功能、講過的功能要接得下去
    /// </summary>
    JsonObject? End(Happening happening)
    {
        draft.Forget(happening.Id);
        rounds.Forget(happening.Id);
        siblings.Unmark(happening.Id);
        return Organize(happening);
    }
}
