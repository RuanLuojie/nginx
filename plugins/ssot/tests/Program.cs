using System.Text;
using System.Text.Json.Nodes;

namespace Ssot.Tests;

/// <summary>
/// ssot 的測試：一項一個方法，全部跑完印出結果，有一項不過結束碼就是 1。
/// 對向量的那幾項要外掛資料夾裡有 model/model.safetensors（發布時才放進去；本機、CI 先放好再跑），沒有就跳過
/// </summary>
internal static class Program
{
    static readonly string Plugin = FindPlugin();
    /// <summary>這一次測試用的暫存資料夾：每個測試在裡面各開一格，全部跑完整個刪掉，不留在電腦上</summary>
    static readonly string Scratch = Path.Combine(Path.GetTempPath(), "ssot-tests-" + Guid.NewGuid().ToString("N"));
    static readonly bool HasModel = File.Exists(Path.Combine(Plugin, "model", "model.safetensors"));
    static readonly Lazy<Bert> Model = new(() => new Bert(Path.Combine(Plugin, "model")));
    static readonly Tuning Settings = Tuning.Load(Path.Combine(Plugin, "model", "tuning.json"));

    static int Main()
    {
        var tests = new (string Name, bool NeedsModel, Action Run)[]
        {
            ("切字跟 Hugging Face 一樣", true, TokensMatch),
            ("向量跟 Hugging Face 一樣", true, VectorsMatch),
            ("關鍵字：兩個字一組、英文數字一段", false, Grams),
            ("使用者自己打的字：拿掉標籤、註解、引用", false, OwnWords),
            ("給不給：門檻和落差", false, PickRule),
            ("關鍵字分：口頭語不算、除以最高分", false, KeywordScore),
            ("整理：新增、改行、刪行、刪整條", true, ApplyOps),
            ("整理：格式不對、找不到那一行、同名都擋下", true, RejectOps),
            ("整理：讀對話、切塊、記住整理到哪", true, OrganizeTranscript),
            ("整理：失敗下次再來、三次就跳過、太長就切小", true, OrganizeFailures),
            ("整理：外掛在整理途中被移除就什麼都不寫", true, OrganizeAfterRemoved),
            ("背景 AI 的輸出", false, WriterOutput),
            ("hook：開對話清掉舊版的資料", false, StartRemovesFormer),
            ("hook：讀檔前給知識、給過不再給、改過再給", true, GiveBeforeFile),
            ("專案：從讀改的檔判斷，只比這個專案的、共用的、講到名字的", false, ByProject),
            ("hook：同時好幾支一起跑不出錯", false, ManyAtOnce),
            ("hook：壓縮前、結束時在背景整理", false, OrganizeOnCompact),
            ("同市集的外掛沒啟動：第一句話告訴使用者一次", false, SilentSibling),
            ("檢查沒做完就停了：下一句話告訴使用者一次", false, StoppedCheck),
            ("開著的對話換上這一版：第一句話做碰到時要做的事，下一句話才看別的外掛", false, LoadedIntoAnOpenConversation),
            ("hook：外掛移除後，還開著的對話不留東西", false, QuietAfterRemoval),
            ("查某一條：編號、名稱、找不到", false, McpTool),
            ("程式裡沒有 if、三元、switch、try、and／or", false, NoBranches),
        };
        var failed = 0;
        foreach (var (name, needsModel, run) in tests)
        {
            if (needsModel && !HasModel)
            {
                Console.WriteLine($"跳過 {name}（沒有 model/model.safetensors）");
                continue;
            }
            try
            {
                run();
                Console.WriteLine($"過   {name}");
            }
            catch (Exception error)
            {
                failed++;
                Console.WriteLine($"沒過 {name}：{error.Message}\n{error.StackTrace}");
            }
        }
        try { Directory.Delete(Scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Console.WriteLine(failed == 0 ? "全部通過" : $"{failed} 項沒過");
        return failed == 0 ? 0 : 1;
    }

    static string FindPlugin()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "model", "vocab.txt")))
                return folder.FullName;
        throw new InvalidOperationException("找不到 ssot 外掛資料夾");
    }

    static void Check(bool ok, string what)
    {
        if (!ok)
            throw new Exception(what);
    }

    static void Same<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new Exception($"{what}：應該是 {expected}，實際是 {actual}");
    }

    // ---- 寫法 ----

    /// <summary>
    /// 使用者的規則：程式裡不用 if、三元、switch、try、and／or（&&、||、模式的 and、or），一個判斷寫成一張表；
    /// 外部依賴的例外只在邊界（Edge.cs）接。先拿掉註解和字串再找
    /// </summary>
    static void NoBranches()
    {
        var code = new System.Text.RegularExpressions.Regex(@"//[^\n]*|/\*.*?\*/|@?\$*""""""[\s\S]*?""""""|@""(?:[^""]|"""")*""|\$*""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)+'", System.Text.RegularExpressions.RegexOptions.Singleline);
        var forbidden = new System.Text.RegularExpressions.Regex(@"\b(?:if|else|switch|try|catch|finally|when|and|or)\b|&&|\|\||\?\?|\?\.| \? ");
        var allowed = new Dictionary<string, HashSet<string>> { ["Edge.cs"] = ["try", "catch"] };
        var found = Directory.GetFiles(Path.Combine(Plugin, "src", "Ssot"), "*.cs")
            .SelectMany(path => code.Replace(File.ReadAllText(path, Encoding.UTF8), match => new string(match.Value.Where(c => c == '\n').ToArray()))
                .Split('\n')
                .SelectMany((line, at) => forbidden.Matches(line).Select(match => (File: Path.GetFileName(path), Line: at + 1, Word: match.Value.Trim()))))
            .Where(hit => !allowed.GetValueOrDefault(hit.File, []).Contains(hit.Word))
            .Select(hit => $"{hit.File}:{hit.Line} {hit.Word}")
            .ToList();
        Same("", string.Join("、", found), "不該出現的寫法");
    }

    // ---- 向量 ----

    static JsonNode Reference => JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "tests", "reference.json"), Encoding.UTF8))!;

    static void TokensMatch()
    {
        var reference = Reference;
        foreach (var (set, length) in new[] { ("docs", 512), ("queries", 128) })
        {
            var texts = reference[set]!["texts"]!.AsArray();
            var ids = reference[set]!["ids"]!.AsArray();
            for (var i = 0; i < texts.Count; i++)
            {
                var expected = string.Join(",", ids[i]!.AsArray().Select(id => id!.GetValue<int>()));
                var actual = string.Join(",", Model.Value.Tokenize(texts[i]!.GetValue<string>(), length));
                Check(expected == actual, $"{set} 第 {i} 段切字不一樣：{texts[i]!.GetValue<string>()[..Math.Min(40, texts[i]!.GetValue<string>().Length)]}\n應該 {expected}\n實際 {actual}");
            }
        }
    }

    static void VectorsMatch()
    {
        var reference = Reference;
        foreach (var (set, length) in new[] { ("docs", 512), ("queries", 128) })
        {
            var texts = reference[set]!["texts"]!.AsArray();
            var vectors = reference[set]!["vecs"]!.AsArray();
            var rows = reference["vectorRows"]![set]!.AsArray().Select(row => row!.GetValue<int>()).ToList();
            for (var n = 0; n < rows.Count; n++)
            {
                var expected = vectors[n]!.AsArray().Select(value => value!.GetValue<float>()).ToArray();
                var actual = Model.Value.Embed(texts[rows[n]]!.GetValue<string>(), length);
                var cosine = Bert.Dot(expected, actual);
                var largest = expected.Zip(actual).Max(pair => Math.Abs(pair.First - pair.Second));
                Check(cosine > 0.99999 && largest < 2e-4, $"{set} 第 {rows[n]} 段向量差太多：相似度 {cosine}，最大差 {largest}");
            }
        }
    }

    // ---- 字 ----

    static void Grams()
    {
        Same("pos,的清,清機,機要,要怎,怎麼,麼做", string.Join(",", Words.Grams("POS 的清機要怎麼做")), "中英混合");
        Same("好", string.Join(",", Words.Grams("好")), "一個中文字");
        Same("v1.5,bge-small", string.Join(",", Words.Grams("a v1.5. BGE-small")), "英文數字一段、一個字母不算");
    }

    static void OwnWords()
    {
        var said = "幫我看這個\n<pasted_content id=\"1\">貼上的一大段</pasted_content>\n> 引用的一行\n<!-- 附上的終端機 -->\n就這樣";
        Same("幫我看這個\n\n\n\n就這樣", Words.OwnWords(said), "拿掉貼上的、引用的、註解");
    }

    // ---- 查知識 ----

    static Item Fake(int id, string name, string project = "D:\\work\\app", params string[] lines) =>
        new() { Id = id, Project = project, Name = name, Purpose = name + "的目的", Lines = lines.Length > 0 ? [.. lines] : [$"{name}：內容"], Updated = "t" + id };

    static List<Scored> Ranked(params double[] scores) => scores.Select((score, n) => new Scored(Fake(n + 1, "n" + n), score, 0, 0)).ToList();

    static void PickRule()
    {
        var tuning = new Tuning { Top = 0.7, Gap = 0.1, Group = 3 };
        Same(1, Search.Pick(Ranked(0.9, 0.7, 0.6), tuning).Count, "第一名明顯贏第二名：給一條");
        Same(2, Search.Pick(Ranked(0.9, 0.88, 0.6), tuning).Count, "前兩名擠在一起、跟第三名差很多：給兩條");
        Same(0, Search.Pick(Ranked(0.9, 0.85, 0.8, 0.75), tuning).Count, "前三名都擠在一起：不給");
        Same(0, Search.Pick(Ranked(0.65, 0.1), tuning).Count, "第一名沒過門檻：不給");
        Same(1, Search.Pick(Ranked(0.75), tuning).Count, "只有一條、過門檻：給");
        Same(0, Search.Pick([], tuning).Count, "沒有知識：不給");
    }

    static void KeywordScore()
    {
        var tuning = new Tuning { VectorShare = 0, Sentences = 10, Chat = new() { ["我們"] = 9 }, Lift = 2 };
        var items = new List<Item> { Fake(1, "清機核對", lines: "清機：補送交易"), Fake(2, "登入", lines: "帳號：公司信箱"), Fake(3, "我們的備份", lines: "我們：每天備份") };
        var ranked = Search.Rank(items, "清機要怎麼做", new float[512], tuning);
        Same(1, ranked[0].Item.Id, "有對到「清機」的排第一");
        Same(1.0, ranked[0].Keyword, "第一名除以最高分是 1");
        var filler = Search.Rank(items, "我們", new float[512], tuning);
        Check(filler.All(scored => scored.Keyword == 0), "「我們」平常講話太常用，是口頭語，不算分");
    }

    // ---- 整理 ----

    static Place TempPlace(string name = "ssot-test")
    {
        var data = Path.Combine(Scratch, Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(data);
        return new Place(Plugin, data);
    }

    static Organizer Organizer(Place place, Func<string, Answer> ask) => new(place, Settings, () => Model.Value, ask);

    static JsonArray Ops(string json) => JsonNode.Parse(json)!.AsArray();

    static void ApplyOps()
    {
        var place = TempPlace();
        var organizer = Organizer(place, _ => throw new Exception("不該問"));
        var rejected = organizer.Apply(Ops("""[{"op":"new","project":"app","name":"登入","purpose":"讓人員用公司信箱登入","lines":["- 帳號：公司信箱","密碼：8–64 個字"]}]"""));
        Same(0, rejected.Count, "新增一條");
        var item = Store.Read(place).Items.Single();
        Same("帳號：公司信箱,密碼：8–64 個字", string.Join(",", item.Lines), "開頭的「- 」拿掉");
        Same("app", item.Project, "記下專案");
        Check(item.Vector?.Length == 512 && item.Created.Length > 0 && item.Created == item.Updated, "有向量、創建時間、更新時間");

        Thread.Sleep(1100);
        rejected = organizer.Apply(Ops("""[{"op":"edit","id":1,"add":["鎖定：連錯三次鎖十分鐘"],"change":[{"from":"密碼：8–64 個字","to":"密碼：12–64 個字"}],"delete":["帳號：公司信箱"]}]"""));
        Same(0, rejected.Count, "改一條");
        item = Store.Read(place).Items.Single();
        Same("密碼：12–64 個字,鎖定：連錯三次鎖十分鐘", string.Join(",", item.Lines), "刪行、改行、加行");
        Check(item.Updated != item.Created, "更新時間變了");

        Same(0, organizer.Apply(Ops("""[{"op":"new","project":"other","name":"登入","purpose":"另一個專案的登入","lines":["帳號：手機號碼"]}]""")).Count, "別的專案可以有同名的");
        Same(0, organizer.Apply(Ops("""[{"op":"edit","id":2,"project":"shop"}]""")).Count, "只改專案");
        Same("shop", Store.Read(place).Items.Single(found => found.Id == 2).Project, "專案改了");
        Same(0, organizer.Apply(Ops("""[{"op":"edit","id":2,"project":"","add":["驗證：簡訊"]}]""")).Count, "專案改成空的");
        Same("", Store.Read(place).Items.Single(found => found.Id == 2).Project, "跟每個專案都有關的沒有專案");
        Same(1, organizer.Apply(Ops("""[{"op":"remove","id":9}]""")).Count, "沒有的那一條刪不了");
        Same(0, organizer.Apply(Ops("""[{"op":"remove","id":1}]""")).Count, "刪整條");
        Same(1, Store.Read(place).Items.Count, "剩另一條");
        Check(File.Exists(Path.Combine(place.Backups, $"knowledge-{DateTimeOffset.Now:yyyy-MM-dd}.json")), "改之前備份了今天的");
    }

    static void RejectOps()
    {
        var place = TempPlace();
        var organizer = Organizer(place, _ => throw new Exception("不該問"));
        organizer.Apply(Ops("""[{"op":"new","name":"每日備份","purpose":"資料庫壞掉時還原得回來","lines":["時間：每天凌晨三點","保留：最近 7 份"]}]"""));
        var rejected = organizer.Apply(Ops("""
            [{"op":"new","name":"網址","purpose":"站台的網址","lines":["沒有冒號的一行"]},
             {"op":"edit","id":1,"delete":["保留：最近 14 份"]},
             {"op":"edit","id":9,"add":["時間：中午"]},
             {"op":"new","name":"每日備份","purpose":"資料庫壞掉時還原得回來","lines":["地點：NAS"]},
             {"op":"edit","id":1,"delete":["時間：每天凌晨三點","保留：最近 7 份"]},
             {"op":"rename","id":1}]
            """));
        Same(6, rejected.Count, "六項都擋下");
        Check(rejected[0].Why.Contains("項目：內容"), "格式不對：" + rejected[0].Why);
        Check(rejected[1].Why.Contains("沒有「保留：最近 14 份」"), "找不到那一行：" + rejected[1].Why);
        Check(rejected[2].Why.Contains("#9"), "沒有這條：" + rejected[2].Why);
        Check(rejected[3].Why.Contains("#1") && rejected[3].Why.Contains("distinct"), "同名要先比對：" + rejected[3].Why);
        Check(rejected[4].Why.Contains("remove"), "刪光要用 remove：" + rejected[4].Why);
        Same(1, Store.Read(place).Items.Count, "知識庫沒有被改");
        Same(0, organizer.Apply(Ops("""[{"op":"new","name":"每日備份","purpose":"另一種備份","lines":["地點：NAS"],"distinct":[1]}]""")).Count, "確定是不同的事就收");
    }

    static string Row(string type, string text, string extra = "") =>
        "{\"type\":\"" + type + "\"" + extra + ",\"message\":{\"role\":\"" + type + "\",\"content\":[{\"type\":\"text\",\"text\":" + Json.Line(JsonValue.Create(text)!) + "}]}}";

    static (Place Place, string Transcript) Conversation(params string[] rows)
    {
        var place = TempPlace();
        var transcript = Path.Combine(place.Data, "..", "t.jsonl");
        File.WriteAllText(transcript, string.Join("\n", rows) + "\n", new UTF8Encoding(false));
        new Job { Transcript = transcript, Project = "D:\\work\\app" }.Write(place, "s1");
        return (place, transcript);
    }

    static void OrganizeTranscript()
    {
        var (place, transcript) = Conversation(
            Row("user", "備份每天凌晨三點做，留七份"),
            Row("assistant", "好，我照這樣設定。"),
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"工具的結果"}]}}""",
            Row("user", "壓縮摘要", ",\"isCompactSummary\":true"),
            Row("user", "<task-notification>背景通知</task-notification>"),
            Row("user", "子 AI 說的", ",\"isSidechain\":true"));
        var questions = new List<string>();
        var organizer = Organizer(place, question =>
        {
            questions.Add(question);
            return questions.Count > 1 ? new Answer([], false, "") : new Answer(Ops("""[{"op":"new","name":"每日備份","purpose":"資料庫壞掉時還原得回來","lines":["時間：每天凌晨三點","保留：最近 7 份"]}]"""), false, "");
        });
        organizer.Run("s1");
        Same(1, questions.Count, "問一次");
        Check(questions[0].Contains("備份每天凌晨三點做") && questions[0].Contains("好，我照這樣設定") && questions[0].Contains("（還沒有）") && questions[0].Contains("D:\\work\\app"), "給了對話、現有的知識、對話開在哪個資料夾");
        Check(!questions[0].Contains("工具的結果") && !questions[0].Contains("壓縮摘要") && !questions[0].Contains("背景通知") && !questions[0].Contains("子 AI"), "工具結果、摘要、通知、子 AI 不給");
        Same(1, Store.Read(place).Items.Count, "收了一條");
        Same(new FileInfo(transcript).Length, Job.Read(place, "s1")!.Offset, "記住整理到檔尾");

        organizer.Run("s1");
        Same(1, questions.Count, "沒有新的對話就不問");
        File.AppendAllText(transcript, Row("user", "保留改成十四份") + "\n");
        organizer.Run("s1");
        Same(2, questions.Count, "有新的對話再問");
        Check(questions[1].Contains("保留改成十四份") && !questions[1].Contains("備份每天凌晨三點做") && questions[1].Contains("#1 每日備份"), "只給新的那段、附上現有的知識");
    }

    static void OrganizeFailures()
    {
        var (place, transcript) = Conversation(Row("user", "第一件事：資料庫用 Postgres"), Row("user", "第二件事：時間用台北時間"));
        var calls = 0;
        var organizer = Organizer(place, _ => { calls++; return new Answer(null, false, "跑不起來"); });
        organizer.Run("s1");
        Same(0L, Job.Read(place, "s1")!.Offset, "失敗不往前");
        Same(1, Job.Read(place, "s1")!.Failures, "記下失敗一次");
        organizer.Run("s1");
        organizer.Run("s1");
        Same(new FileInfo(transcript).Length, Job.Read(place, "s1")!.Offset, "第三次失敗就跳過");

        (place, _) = Conversation(Row("user", "第一件事：資料庫用 Postgres"), Row("user", "第二件事：時間用台北時間"));
        var seen = new List<string>();
        Organizer(place, question =>
        {
            seen.Add(question);
            return question.Contains("第一件事") && question.Contains("第二件事") ? new Answer(null, true, "太長") : new Answer([], false, "");
        }).Run("s1");
        Same(3, seen.Count, "太長就從中間切成兩塊再問");
    }

    static void OrganizeAfterRemoved()
    {
        var (place, _) = Conversation(Row("user", "備份每天凌晨三點做，留七份"));
        Organizer(place, question =>
        {
            Directory.Delete(place.Data, true);
            return new Answer(Ops("""[{"op":"new","name":"每日備份","purpose":"資料庫壞掉時還原得回來","lines":["時間：每天凌晨三點"]}]"""), false, "");
        }).Run("s1");
        Check(!Directory.Exists(place.Data), "資料資料夾沒有被建回來");
    }

    static void WriterOutput()
    {
        Same(1, Writer.Read("""{"type":"result","is_error":false,"structured_output":{"ops":[{"op":"remove","id":1}]}}""").Ops!.Count, "成功");
        Check(Writer.Read("""{"type":"result","is_error":true,"stop_reason":"refusal","result":"blocked"}""").TooLong, "被擋要切小");
        Check(Writer.Read("""{"type":"result","is_error":true,"result":"Prompt is too long"}""").TooLong, "太長要切小");
        var failed = Writer.Read("not json");
        Check(failed.Ops == null && !failed.TooLong, "不是 JSON 是失敗");
    }

    // ---- hook ----

    static Hooks Hooks(Place place, List<string[]>? spawned = null) => new(place, () => Settings, () => Model.Value, arguments => spawned?.Add(arguments));

    static JsonObject Event(string name, string extra = "") => JsonNode.Parse($$"""{"hook_event_name":"{{name}}","session_id":"s1","cwd":"D:\\work\\app"{{extra}}}""")!.AsObject();

    static void StartRemovesFormer()
    {
        var place = TempPlace("ssot-nginx");
        File.WriteAllText(Path.Combine(place.Data, "knowledge.db"), "舊版");
        Directory.CreateDirectory(Path.Combine(place.Data, "backup"));
        Directory.CreateDirectory(place.Kb);
        File.WriteAllText(place.Knowledge, new Book().ToJsonText());
        var former = Path.Combine(Path.GetDirectoryName(place.Data)!, "memory-hardskill");
        Directory.CreateDirectory(former);
        Hooks(place).Handle(Event("SessionStart", ",\"source\":\"startup\""));
        Check(!File.Exists(Path.Combine(place.Data, "knowledge.db")) && !Directory.Exists(Path.Combine(place.Data, "backup")), "舊版的資料刪掉");
        Check(!Directory.Exists(former), "更早的版本的資料夾刪掉");
        Check(File.Exists(place.Knowledge), "這一版的知識庫留著");
        Same("D:\\work\\app", Session.Read(place, "s1").Project, "記下開在哪個資料夾");

        var other = TempPlace("something-else");
        File.WriteAllText(Path.Combine(other.Data, "keep.txt"), "x");
        Hooks(other).Handle(Event("SessionStart"));
        Check(File.Exists(Path.Combine(other.Data, "keep.txt")), "不是 ssot 的資料夾不動");
    }

    static void GiveBeforeFile()
    {
        var place = TempPlace();
        var organizer = Organizer(place, _ => new Answer([], false, ""));
        // 知識是別的專案（pos、drive）的，對話開在 D:\\work\\app：照樣找得到
        organizer.Apply(Ops("""
            [{"op":"new","project":"pos","name":"清機核對","purpose":"清機時補送沒送成功的交易","lines":["時機：每天清機時","補送：今天沒送成功的會員交易"]},
             {"op":"new","project":"drive","name":"員工登入","purpose":"讓人員用自己的帳號進雲端硬碟","lines":["帳號：公司信箱"]},
             {"op":"new","name":"回覆","purpose":"回覆照使用者的習慣寫","lines":["語言：繁體中文"]}]
            """));
        var hooks = Hooks(place);
        hooks.Handle(Event("SessionStart"));
        hooks.Handle(Event("UserPromptSubmit", ",\"prompt\":\"清機的時候沒送成功的交易要補送嗎\""));
        var read = Event("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"D:\\\\work\\\\app\\\\src\\\\Close.cs\"}");
        var given = hooks.Handle(read);
        Check(given != null && given.Contains("#1（pos）清機核對") && !given.Contains("員工登入") && !given.Contains("#3"), "在別的資料夾開的對話也拿得到相關的那一條，附專案：" + given);
        Check(given!.Contains("以現在的為準"), "附註以現在的為準");
        Same(null, hooks.Handle(read), "給過、沒改過不再給");
        Thread.Sleep(1100);
        organizer.Apply(Ops("""[{"op":"edit","id":1,"add":["失敗：留到明天再補"]}]"""));
        Check(hooks.Handle(read)?.Contains("失敗：留到明天再補") == true, "改過再給");
        Same(null, hooks.Handle(Event("PreToolUse", ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}")), "不是讀改檔不給");
        hooks.Handle(Event("UserPromptSubmit", ",\"prompt\":\"好\""));
        Same(null, hooks.Handle(Event("PreToolUse", ",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"D:\\\\work\\\\app\\\\a.txt\"}")), "沒有重點的話不給");
    }

    static void ByProject()
    {
        var items = new List<Item> { Fake(1, "清機核對", "shop"), Fake(2, "清機", "pos"), Fake(3, "回覆", ""), Fake(4, "wei", "other"), Fake(5, "授權", "lic") };
        Same("shop", Search.ProjectOf(@"D:\work\shop\src\Close.cs", @"D:\work", items), "檔在專案的資料夾裡");
        Same("shop", Search.ProjectOf(@"D:\work\SHOP\a.cs", @"D:\work", items), "不分大小寫");
        Same("", Search.ProjectOf(@"C:\Users\me\.claude\cache\shop\a.md", @"D:\work", items), "不在對話開的資料夾底下不算");
        Same("", Search.ProjectOf(@"D:\work\tools\a.cs", @"D:\work", items), "路徑裡沒有專案名稱");
        Same("1,3", string.Join(",", Search.Candidates(items, "shop", "清機要補送嗎").Select(item => item.Id)), "只比這個專案的、共用的");
        Same("1,2,3", string.Join(",", Search.Candidates(items, "shop", "POS 那邊的清機呢").Select(item => item.Id)), "講到別的專案名稱也比");
        Same("1,3,4", string.Join(",", Search.Candidates(items, "shop", "wei 的寫法").Select(item => item.Id)), "講到三個字以上的知識名稱也比");
        Same("1,3", string.Join(",", Search.Candidates(items, "shop", "weird 的 wwwroot 底下要授權嗎").Select(item => item.Id)), "名字只是別的詞的一部分、兩個字的名字不算");
        Same("1,2,3,4,5", string.Join(",", Search.Candidates(items, "", "清機").Select(item => item.Id)), "還不知道是哪個專案就每一條都比");

        var place = TempPlace();
        Directory.CreateDirectory(place.Kb);
        File.WriteAllText(place.Knowledge, new Book { Items = items }.ToJsonText());
        var hooks = Hooks(place);
        var work = ",\"cwd\":\"D:\\\\work\"";
        hooks.Handle(JsonNode.Parse("{\"hook_event_name\":\"UserPromptSubmit\",\"session_id\":\"p1\",\"prompt\":\"好\"" + work + "}")!.AsObject());
        hooks.Handle(JsonNode.Parse("{\"hook_event_name\":\"PreToolUse\",\"session_id\":\"p1\",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"D:\\\\work\\\\shop\\\\a.cs\"}" + work + "}")!.AsObject());
        Same("shop", Session.Read(place, "p1").Working, "記下讀的檔在哪個專案");
        hooks.Handle(JsonNode.Parse("{\"hook_event_name\":\"PreToolUse\",\"session_id\":\"p1\",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"C:\\\\temp\\\\draft.md\"}" + work + "}")!.AsObject());
        Same("shop", Session.Read(place, "p1").Working, "讀專案外的檔沿用上一次的專案");
    }

    static void ManyAtOnce()
    {
        var place = TempPlace();
        Directory.CreateDirectory(place.Kb);
        File.WriteAllText(place.Knowledge, new Book().ToJsonText());
        Parallel.For(0, 16, at =>
        {
            Hooks(place).Handle(Event("UserPromptSubmit", $",\"prompt\":\"第 {at} 句\""));
            Hooks(place).Handle(Event("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"D:\\\\work\\\\app\\\\a.cs\"}"));
        });
        Check(Session.Read(place, "s1").Prompt.StartsWith("第 "), "對話紀錄沒壞");
    }

    /// <summary>像真的一樣的 plugins 資料夾：ssot、wei 都裝著、開著，wei 會記有啟動</summary>
    static (Place Place, string Plugins) Installed()
    {
        var plugins = Path.Combine(Scratch, Guid.NewGuid().ToString("N"), "plugins");
        string Root(string name) => Path.Combine(plugins, "cache", "nginx", name, "1");
        foreach (var name in new[] { "ssot", "wei" })
        {
            Directory.CreateDirectory(Path.Combine(Root(name), "text"));
            File.Copy(Path.Combine(Plugin, "text", "running.json"), Path.Combine(Root(name), "text", "running.json"));
        }
        Directory.CreateDirectory(Path.Combine(Root("ssot"), ".claude-plugin"));
        File.Copy(Path.Combine(Plugin, ".claude-plugin", "plugin.json"), Path.Combine(Root("ssot"), ".claude-plugin", "plugin.json"));
        File.WriteAllText(Path.Combine(plugins, "..", "settings.json"), """{"enabledPlugins":{"ssot@nginx":true,"wei@nginx":true}}""");
        File.WriteAllText(Path.Combine(plugins, "installed_plugins.json"), new JsonObject
        {
            ["plugins"] = new JsonObject(new[] { "ssot", "wei" }.Select(name => KeyValuePair.Create(name + "@nginx", (JsonNode?)new JsonArray(new JsonObject { ["installPath"] = Root(name) })))),
        }.ToJsonString());
        return (new Place(Root("ssot"), Path.Combine(plugins, "data", "ssot-nginx")), plugins);
    }

    static void SilentSibling()
    {
        var (place, plugins) = Installed();
        Hooks(place).Handle(Event("SessionStart"));
        var mark = Path.Combine(place.Data, "running", "s1");
        Check(File.Exists(mark), "記下有啟動");
        var told = Hooks(place).Handle(Event("UserPromptSubmit", ",\"prompt\":\"你好\"")) + "";
        Check(JsonNode.Parse(told)!["hookSpecificOutput"]!["additionalContext"]!.GetValue<string>().Contains("外掛 wei 在"), "交給 Claude：wei 沒啟動");
        Same(null, Hooks(place).Handle(Event("UserPromptSubmit", ",\"prompt\":\"再一句\"")), "只說一次");
        Hooks(place).Handle(Event("SessionEnd"));
        Check(!File.Exists(mark), "對話關掉就拿掉紀錄");

        Directory.CreateDirectory(Path.Combine(plugins, "data", "wei-nginx", "running"));
        File.WriteAllText(Path.Combine(plugins, "data", "wei-nginx", "running", "s1"), "");
        Hooks(place).Handle(Event("SessionStart"));
        Same(null, Hooks(place).Handle(Event("UserPromptSubmit", ",\"prompt\":\"你好\"")), "有啟動就不說");
        File.Delete(Path.Combine(plugins, "data", "wei-nginx", "running", "s1"));
        File.Delete(Path.Combine(plugins, "cache", "nginx", "wei", "1", "text", "running.json"));
        Hooks(place).Handle(Event("SessionEnd"));
        Hooks(place).Handle(Event("SessionStart"));
        Same(null, Hooks(place).Handle(Event("UserPromptSubmit", ",\"prompt\":\"你好\"")), "還不會記的舊版不說");
    }

    static void StoppedCheck()
    {
        var (place, plugins) = Installed();
        Directory.CreateDirectory(Path.Combine(plugins, "data", "wei-nginx", "running"));
        File.WriteAllText(Path.Combine(plugins, "data", "wei-nginx", "running", "s1"), "");
        var words = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "text", "running.json")))!;
        var name = words["undone_names"]!["PreToolUse"]!.GetValue<string>();
        var marks = Path.Combine(place.Kb, words["undone_dir"]!.GetValue<string>());
        string? Say() => Hooks(place).Handle(Event("UserPromptSubmit", ",\"prompt\":\"你好\""));
        var during = 0;
        Hooks(place).Answer(Event("SessionStart"), _ => during = Directory.GetFiles(marks).Length);
        Check(during == 1, "做的時候留著紀錄");
        Check(Directory.GetFiles(marks).Length == 0, "做完拿掉");
        Hooks(place).Answer(Event("PreToolUse"), _ => Same(null, Say(), "還在做的不講"));

        File.WriteAllText(Path.Combine(marks, "s1.1-1"), name);
        var told = JsonNode.Parse(Say() + "")!;
        var message = words["undone"]!.GetValue<string>().Replace("{{names}}", name);
        Check(told["systemMessage"] == null, "只由 Claude 講，掛鉤不另外顯示");
        var given = words["tell_ask"]!.GetValue<string>().Replace("{{sentence}}", message).Replace("{{do}}", words["undone_do"]!.GetValue<string>());
        Same(given, told["hookSpecificOutput"]!["additionalContext"]!.GetValue<string>(), "交給 Claude");
        Same(null, Say(), "一次只講一次");
        string? Reply(string text, bool again = false) => Hooks(place).Handle(Event("Stop", ",\"last_assistant_message\":\"" + text + "\",\"stop_hook_active\":" + (again ? "true" : "false")));
        var held = JsonNode.Parse(Reply("改好了") + "")!;
        Same("block", held["decision"]!.GetValue<string>(), "沒講到就擋下");
        Same(words["tell_left"]!.GetValue<string>() + given, held["reason"]!.GetValue<string>(), "交回要講的事");
        Same(null, Reply("改好了。" + message, true), "講了就放行");
        Check(Reply("改好了。沒有檢查沒做完", true) != null, "同一輪重打時拿掉了，照樣擋");
        Same(null, Reply("改好了。**" + message + "**", true), "換了排版也算");
        Same(null, Reply("再改好了"), "講過的不再管");
        File.WriteAllText(Path.Combine(marks, "s1.2-1"), name);
        Hooks(place).Handle(Event("SessionEnd"));
        Check(Directory.GetFiles(marks).Length == 0, "對話關掉就拿掉");
    }

    /// <summary>開著的對話換上這一版：沒有開對話的事件，第一個事件就是送出一句話</summary>
    static void LoadedIntoAnOpenConversation()
    {
        var (place, plugins) = Installed();
        var version = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, ".claude-plugin", "plugin.json")))!["version"]!.GetValue<string>();
        var mark = Path.Combine(place.Data, "running", "s1");
        var wei = Path.Combine(plugins, "data", "wei-nginx", "running", "s1");
        string? Say(string words) => Hooks(place).Handle(Event("UserPromptSubmit", $",\"prompt\":\"{words}\""));

        // 舊版留下的資料：第一次碰到這一版就清掉，跟開對話時一樣
        Directory.CreateDirectory(place.Data);
        File.WriteAllText(Path.Combine(place.Data, "knowledge.db"), "舊版的");
        Same(null, Say("第一句"), "第一句話不說別的外掛沒啟動（一起載入的外掛還在記）");
        Same(version, File.ReadAllText(mark), "第一句話記下碰過這一版");
        Check(!File.Exists(Path.Combine(place.Data, "knowledge.db")), "第一句話清掉舊版留下的資料");
        Same("第一句", Session.Read(place, "s1").Prompt, "第一句話照樣記下來");

        Directory.CreateDirectory(Path.GetDirectoryName(wei)!);
        File.WriteAllText(wei, "");
        Same(null, Say("第二句"), "一起載入的外掛記好了：不說");
        Hooks(place).Handle(Event("SessionEnd"));

        File.Delete(wei);
        Same(null, Say("第一句"), "真的沒啟動的：第一句話也不說");
        Check((Say("第二句") + "").Contains("外掛 wei 在"), "真的沒啟動的：下一句話說");
        Same(null, Say("第三句"), "只說一次");

        // 紀錄是別的版本留下的（0.8.0 記的是空的檔）：當成還沒碰過這一版
        foreach (var old in new[] { "", "0.0.1" })
        {
            File.WriteAllText(mark, old);
            File.WriteAllText(Path.Combine(place.Data, "knowledge.db"), "舊版的");
            Same(null, Say("換版後的第一句"), "換了版本的第一句話不說");
            Same(version, File.ReadAllText(mark), "換了版本的第一句話重新記");
            Check(!File.Exists(Path.Combine(place.Data, "knowledge.db")), "換了版本的第一句話清掉舊版留下的資料");
        }
    }

    static void QuietAfterRemoval()
    {
        var (place, plugins) = Installed();
        File.WriteAllText(Path.Combine(place.Plugin, ".orphaned_at"), "");
        Check(!place.Removed, "換版後的舊版照樣能用");
        File.WriteAllText(Path.Combine(plugins, "installed_plugins.json"), """{"version":2,"plugins":{}}""");
        foreach (var name in new[] { "SessionStart", "UserPromptSubmit", "PreToolUse", "PreCompact", "SessionEnd" })
            Same(null, Hooks(place).Handle(Event(name, ",\"transcript_path\":\"t.jsonl\"")), name);
        Check(!Directory.Exists(place.Data), "資料資料夾沒有被建回來");
    }

    static void OrganizeOnCompact()
    {
        var place = TempPlace();
        var spawned = new List<string[]>();
        var hooks = Hooks(place, spawned);
        hooks.Handle(Event("SessionStart"));
        hooks.Handle(Event("PreCompact", ",\"transcript_path\":\"D:\\\\x\\\\s1.jsonl\""));
        var job = Job.Read(place, "s1")!;
        Same("D:\\x\\s1.jsonl", job.Transcript, "記下對話檔");
        Same("D:\\work\\app", job.Project, "記下對話開在哪個資料夾");
        Same("organize s1", string.Join(" ", spawned.Single()), "開背景整理");
        hooks.Handle(Event("SessionEnd", ",\"transcript_path\":\"D:\\\\x\\\\s1.jsonl\""));
        Same(2, spawned.Count, "結束時也整理");
    }

    static void McpTool()
    {
        var book = new Book { Items = [Fake(3, "登入", "app", "帳號：公司信箱"), Fake(4, "備份", "other"), Fake(5, "登入", "", "帳號：手機號碼")] };
        var mcp = new Mcp(() => book);
        Check(mcp.Handle("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""")!.Contains("ssot-knowledge"), "初始化");
        Check(mcp.Handle("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")!.Contains("knowledge_get"), "列出工具");
        Same(null, mcp.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), "通知不回");
        var found = mcp.Handle("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"knowledge_get","arguments":{"ids":[4,9],"names":["登入","不存在"]}}}""")!;
        Check(found.Contains("#4（other）備份：備份的目的"), "用編號找到整條，附專案：" + found);
        Check(found.Contains("#3（app）登入：登入的目的") && found.Contains("帳號：公司信箱") && found.Contains("#5 登入：登入的目的") && found.Contains("帳號：手機號碼"), "同名的每一條都交回；沒有專案的只有編號：" + found);
        Check(found.Contains("#9：沒有這一條") && found.Contains("「不存在」：沒有這一條"), "不存在的回沒有這一條：" + found);
    }
}
