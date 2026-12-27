using System.Text;
using System.Text.Json.Nodes;
using static Wei.Tests.Desk;

namespace Wei.Tests;

/// <summary>知識：切字、向量、挑選、整理；和程式的寫法。對向量的那幾項要外掛資料夾裡有 model/model.safetensors</summary>
internal static class Knowledge
{
    public static readonly bool HasModel = File.Exists(Path.Combine(Plugin, "model", "model.safetensors"));
    static readonly Lazy<Bert> Model = new(() => new Bert(Path.Combine(Plugin, "model")));
    static readonly Tuning Settings = Tuning.Load(Path.Combine(Plugin, "model", "tuning.json"));

    static JsonNode Reference => JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "tests", "reference.json"), Encoding.UTF8))!;

    /// <summary>
    /// 使用者的規則：程式裡不用 if、三元、switch、try、and／or（&&、||、模式的 and、or），一個判斷寫成一張表；
    /// 外部依賴的例外只在邊界（Edge.cs）接。先拿掉註解和字串再找
    /// </summary>
    public static void NoBranches()
    {
        var code = new System.Text.RegularExpressions.Regex(@"//[^\n]*|/\*.*?\*/|@?\$*""""""[\s\S]*?""""""|@""(?:[^""]|"""")*""|\$*""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)+'", System.Text.RegularExpressions.RegexOptions.Singleline);
        var forbidden = new System.Text.RegularExpressions.Regex(@"\b(?:if|else|switch|try|catch|finally|when|and|or)\b|&&|\|\||\?\?|\?\.| \? ");
        var allowed = new Dictionary<string, HashSet<string>> { ["Edge.cs"] = ["try", "catch"] };
        var found = Directory.GetFiles(Path.Combine(Plugin, "src", "Wei"), "*.cs")
            .SelectMany(path => code.Replace(File.ReadAllText(path, Encoding.UTF8), match => new string(match.Value.Where(c => c == '\n').ToArray()))
                .Split('\n')
                .SelectMany((line, at) => forbidden.Matches(line).Select(match => (File: Path.GetFileName(path), Line: at + 1, Word: match.Value.Trim()))))
            .Where(hit => !allowed.GetValueOrDefault(hit.File, []).Contains(hit.Word))
            .Select(hit => $"{hit.File}:{hit.Line} {hit.Word}")
            .ToList();
        Same("", string.Join("、", found), "不該出現的寫法");
    }

    public static void TokensMatch()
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

    public static void VectorsMatch()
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

    public static void Grams()
    {
        Same("pos,的清,清機,機要,要怎,怎麼,麼做", string.Join(",", Words.Grams("POS 的清機要怎麼做")), "中英混合");
        Same("好", string.Join(",", Words.Grams("好")), "一個中文字");
        Same("v1.5,bge-small", string.Join(",", Words.Grams("a v1.5. BGE-small")), "英文數字一段、一個字母不算");
    }

    public static void OwnWords()
    {
        var said = "幫我看這個\n<pasted_content id=\"1\">貼上的一大段</pasted_content>\n> 引用的一行\n<!-- 附上的終端機 -->\n就這樣";
        Same("幫我看這個\n\n\n\n就這樣", Words.OwnWords(said), "拿掉貼上的、引用的、註解");
    }

    static Item Fake(int id, string name, string answer, string project = "app") =>
        new() { Id = id, Project = project, Name = name, Answer = answer, Updated = "t" + id, Vector = new float[512] };

    static string Ids(IEnumerable<Item> items) => string.Join(",", items.Select(item => item.Id));

    public static void KeywordScore()
    {
        var tuning = new Tuning { VectorShare = 0, Sentences = 10, Chat = new() { ["我們"] = 9 }, Lift = 2 };
        var items = new List<Item> { Fake(1, "清機核對：補送什麼", "交易"), Fake(2, "登入：用什麼帳號", "公司信箱"), Fake(3, "我們的備份：多久一次", "每天") };
        var keywords = Search.Of(items, tuning);
        var ranked = Search.Rank(items, keywords, items, "清機", new float[512], tuning);
        Same(1, ranked[0].Item.Id, "有對到「清機」的排第一");
        Same(1.0, ranked[0].Keyword, "這句話的詞全部都在那一格裡是 1");
        Check(Search.Rank(items, keywords, items, "清機、登入、備份", new float[512], tuning).All(scored => scored.Keyword < 0.5), "只對到一部分的，第一名也不會是滿分");
        Check(Search.Rank(items, keywords, items, "我們", new float[512], tuning).All(scored => scored.Keyword == 0), "「我們」平常講話太常用，是口頭語，不算分");
        Check(!Search.HasTopic(keywords, "清機", tuning) & Search.HasTopic(keywords, "清機核對的交易", tuning), "有意義的詞不到兩個就不找");
    }

    static Organizer Organizer(Place place, Func<string, Answer> ask) => new(place, Settings, () => Model.Value, ask);

    static JsonArray Cells(string json) => JsonNode.Parse(json)!.AsArray();

    /// <summary>第 1 句是早講的，第 2 句是晚講的</summary>
    static readonly Said[] Sentences = [new(1, "早講的", "", "shop", "2026-01-01T00:00:00.000Z"), new(2, "晚講的", "", "shop", "2026-01-02T00:00:00.000Z")];

    static readonly string[] Named = ["shop", "drive", "pos"];

    static List<(JsonNode Cell, string Why)> Put(Organizer organizer, int said, int near, string relation, string project, string name, string answer) =>
        organizer.Apply([new JsonObject { ["said"] = said, ["near"] = near, ["is"] = relation, ["project"] = project, ["name"] = name, ["answer"] = answer }], Sentences, Named);

    static string All(Place place) => string.Join("|", Store.Read(place)!.Items.Select(item => item.Render()));

    public static void PutCells()
    {
        var place = new Desk().Place;
        var organizer = Organizer(place, _ => throw new Exception("不該問"));
        Same(0, Put(organizer, 1, 0, "beside", "shop", "寄包裹：用哪一家", "郵局，\n因為離公司近").Count, "開一格");
        var item = Store.Read(place)!.Items.Single();
        Same("#1（shop）寄包裹：用哪一家：郵局， 因為離公司近", item.Render(), "一格一行");
        Check((item.Vector.Length == 512) & (item.Created == item.Updated) & (DateTimeOffset.Parse(item.Updated) == DateTimeOffset.Parse(Sentences[0].At)), "有向量；時間是使用者講的時候");

        Same(0, Put(organizer, 1, 1, "same", "shop", "", "").Count, "一樣的不動");
        Same(1, Store.Read(place)!.Items.Count, "還是一格");
        Put(organizer, 2, 1, "instead", "shop", "寄包裹：用哪一家", "黑貓");
        Same("#1（shop）寄包裹：用哪一家：黑貓", All(place), "改口：換掉舊的");
        Put(organizer, 1, 1, "instead", "shop", "寄包裹：用哪一家", "郵局");
        Same("#1（shop）寄包裹：用哪一家：黑貓", All(place), "早講的比較晚整理：不蓋掉後來定的");

        Put(organizer, 2, 1, "instead", "drive", "寄包裹：用哪一家", "順豐");
        Same("#1（shop）寄包裹：用哪一家：黑貓|#2（drive）寄包裹：用哪一家：順豐", All(place), "別的專案有自己的答案");
        Put(organizer, 2, 1, "instead", "drive", "寄包裹：用哪一家", "黑貓。");
        Same(1, Store.Read(place)!.Items.Count, "兩個專案的答案一樣了：合成一格");
        Same("", Store.Read(place)!.Items.Single().Project, "每個專案都照它");
        var shared = Store.Read(place)!.Items.Single().Id;
        Put(organizer, 2, shared, "instead", "pos", "寄包裹：用哪一家", "郵局");
        Same($"#{shared} 寄包裹：用哪一家：郵局", All(place), "共用的改了，每個專案一起變");

        Put(organizer, 2, 0, "beside", "shop", "回覆：用什麼語言", "繁體中文");
        var reply = Store.Read(place)!.Items.Single(found => found.Name.StartsWith("回覆")).Id;
        Put(organizer, 2, reply, "same", "", "", "");
        Same("", Store.Read(place)!.Items.Single(found => found.Id == reply).Project, "原本只有一個專案的，變成每個專案都要照做");
        Same(0, Put(organizer, 2, reply, "instead", "", "", "").Count, "不用再管");
        Same(1, Store.Read(place)!.Items.Count, "拿掉那一格");
    }

    public static void RejectCells()
    {
        var desk = new Desk();
        var organizer = Organizer(desk.Place, _ => throw new Exception("不該問"));
        Put(organizer, 1, 0, "beside", "shop", "每日備份：幾點做", "凌晨三點");
        var before = All(desk.Place);
        void Blocked(string part, List<(JsonNode Cell, string Why)> rejected, string about) => Check(rejected.Count == 1 && rejected[0].Why.Contains(part), about + "：" + string.Concat(rejected.Select(entry => entry.Why)));
        Blocked("1 到 2", Put(organizer, 9, 0, "beside", "shop", "發票：開給誰", "公司"), "沒有那一句");
        Blocked("same、instead、beside", Put(organizer, 1, 0, "new", "shop", "發票：開給誰", "公司"), "關係不對");
        Blocked("#9", Put(organizer, 1, 9, "instead", "shop", "發票：開給誰", "公司"), "沒有那一格");
        Blocked("project", Put(organizer, 1, 0, "beside", "house", "發票：開給誰", "公司"), "沒有那個專案");
        Blocked("shop", Put(organizer, 1, 0, "beside", "shop", "shop 的發票：開給誰", "公司"), "名稱寫了專案");
        Blocked("120", Put(organizer, 1, 0, "beside", "shop", "發票：開給誰", new string('長', 120)), "太長");
        Blocked("同名的 #1", Put(organizer, 1, 0, "beside", "shop", "每日備份： 幾點做", "中午"), "同名");
        Blocked("#1 很像", Put(organizer, 1, 0, "beside", "shop", "每日的備份：幾點做", "凌晨三點"), "很像的要先比對");
        Same(before, All(desk.Place), "知識庫沒有被改");
        Same(0, Put(organizer, 1, 1, "beside", "shop", "每日的備份：幾點做", "凌晨三點").Count, "比對過、確定是不同的事就收");
        Same(0, Put(organizer, 1, 0, "beside", "drive", "每日備份：幾點做", "中午").Count, "別的專案可以有同名的");

        Store.Change(desk.Place, book =>
        {
            book.Plans.Add(new Plan { Project = "D:\\work\\shop", Name = "匯出訂單", Purpose = "給店長對帳", Lines = ["- 檔名：訂單_開始日期_結束日期，日期格式 20261206"] });
            return new Change(true, "");
        });
        var count = Store.Read(desk.Place)!.Items.Count;
        Same(0, Put(organizer, 1, 0, "beside", "shop", "匯出訂單：檔名", "訂單_開始日期_結束日期，日期格式 20261206").Count, "PLAN 已經寫了的不收，也不重問");
        Same(count, Store.Read(desk.Place)!.Items.Count, "沒有多一格");
    }

    static string Row(string type, string text, string extra = "") =>
        "{\"type\":\"" + type + "\"" + extra + ",\"message\":{\"role\":\"" + type + "\",\"content\":[{\"type\":\"text\",\"text\":" + Json.Line(JsonValue.Create(text)!) + "}]}}";

    /// <summary>一段在 app 這個資料夾做的對話；每一行裡的 @app 換成那個資料夾真的位置，因為每種系統的路徑寫法不一樣</summary>
    static (Place Place, string Transcript) Conversation(params string[] rows)
    {
        var desk = new Desk();
        var (place, app) = (desk.Place, Path.Combine(desk.Work, "app"));
        var transcript = Path.Combine(place.Data, "..", "t.jsonl");
        File.WriteAllText(transcript, string.Join("\n", rows).Replace("@app", app.Replace("\\", "\\\\")) + "\n", new UTF8Encoding(false));
        new Job { Transcript = transcript, Project = app }.Write(place, "s1");
        return (place, transcript);
    }

    public static void OrganizeTranscript()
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
            return new Answer(questions.Count > 1 ? [] : Cells("""[{"said":1,"near":0,"is":"beside","project":"app","name":"每日備份：幾點做","answer":"凌晨三點"}]"""), false, "");
        });
        organizer.Run("s1");
        Same(1, questions.Count, "問一次");
        Check(questions[0].Contains("使用者（第 1 句，在做 app）：\n備份每天凌晨三點做") && questions[0].Contains("好，我照這樣設定") && questions[0].Contains("（還沒有）"), "給了對話、在做哪個專案、現有的格：" + questions[0]);
        Check(!questions[0].Contains("工具的結果") && !questions[0].Contains("壓縮摘要") && !questions[0].Contains("背景通知") && !questions[0].Contains("子 AI"), "工具結果、摘要、通知、子 AI 不給");
        Same("#1（app）每日備份：幾點做：凌晨三點", All(place), "收了一格");
        Same(new FileInfo(transcript).Length, Job.Read(place, "s1")!.Offset, "記住整理到檔尾");

        organizer.Run("s1");
        Same(1, questions.Count, "沒有新的對話就不問");
        File.AppendAllText(transcript, Row("user", "備份改成中午") + "\n");
        organizer.Run("s1");
        Same(2, questions.Count, "有新的對話再問");
        Check(questions[1].Contains("備份改成中午") && !questions[1].Contains("備份每天凌晨三點做") && questions[1].Contains("#1（app）每日備份"), "只給新的那段、附上現有的格");
    }

    public static void OrganizeNearby()
    {
        var (place, _) = Conversation(
            Row("assistant", "要不要改成寄到公司信箱？"),
            Row("user", "可以"),
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","name":"Read","input":{"file_path":"@app/shop/Mail.cs"}}]}}""");
        var organizer = Organizer(place, _ => throw new Exception("不該問"));
        organizer.Apply(Cells("""
            [{"said":1,"near":0,"is":"beside","project":"shop","name":"通知信：寄到哪個信箱","answer":"個人信箱"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"招牌：什麼顏色","answer":"紅色"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"咖啡豆：跟誰買","answer":"巷口那一家"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"地板：多久拖一次","answer":"每天打烊後"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"音樂：放什麼","answer":"爵士"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"杯子：用哪一種","answer":"玻璃杯"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"排班：幾天前公布","answer":"七天"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"冷氣：開幾度","answer":"26 度"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"垃圾：誰倒","answer":"最後走的人"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"雨傘：放哪裡","answer":"門口的桶子"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"電燈：幾點開","answer":"下午五點"},
             {"said":1,"near":0,"is":"beside","project":"shop","name":"鑰匙：交給誰","answer":"隔天早班的人"}]
            """), Sentences, Named);
        var asked = "";
        Organizer(place, question =>
        {
            asked = question;
            return new Answer([], false, "");
        }).Run("s1");
        var shown = asked.Split('\n').Count(line => line.StartsWith('#') & line.Contains("（shop）"));
        Check(asked.Contains("在做 shop") & asked.Contains("通知信：寄到哪個信箱") & (shown is > 0 and <= 10), $"只回「可以」時，照 Claude 前一句找相近的格，不是整個知識庫（{shown} 格）；專案照那一輪動的檔：" + asked);
    }

    public static void OrganizeFailures()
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

    public static void OrganizeAfterRemoved()
    {
        var (place, _) = Conversation(Row("user", "備份每天凌晨三點做，留七份"));
        Organizer(place, question =>
        {
            Directory.Delete(place.Data, true);
            return new Answer(Cells("""[{"said":1,"near":0,"is":"beside","project":"app","name":"每日備份：幾點做","answer":"凌晨三點"}]"""), false, "");
        }).Run("s1");
        Check(!Directory.Exists(place.Data), "資料資料夾沒有被建回來");
    }

    public static void WriterOutput()
    {
        Same(1, Writer.Read("""{"type":"result","is_error":false,"structured_output":{"cells":[{"said":1}]}}""").Cells!.Count, "成功");
        Check(Writer.Read("""{"type":"result","is_error":true,"stop_reason":"refusal","result":"blocked"}""").TooLong, "被擋要切小");
        Check(Writer.Read("""{"type":"result","is_error":true,"result":"Prompt is too long"}""").TooLong, "太長要切小");
        var failed = Writer.Read("not json");
        Check(failed.Cells == null && !failed.TooLong, "不是 JSON 是失敗");
    }

    public static void GiveBeforeFile()
    {
        var desk = new Desk();
        var organizer = Organizer(desk.Place, _ => new Answer([], false, ""));
        organizer.Apply(Cells("""
            [{"said":1,"near":0,"is":"beside","project":"app","name":"清機核對：補送哪些交易","answer":"今天沒送成功的會員交易"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"清機核對：幾點做","answer":"打烊後"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"交易補送：失敗幾次就停","answer":"三次"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"收據：印幾張","answer":"兩張"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"會員：生日送什麼","answer":"小蛋糕"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"招牌：什麼顏色","answer":"紅色"},
             {"said":1,"near":0,"is":"beside","project":"app","name":"冷氣：開幾度","answer":"26 度"},
             {"said":1,"near":0,"is":"beside","project":"drive","name":"清機交易：沒送成功要不要補送","answer":"不補"},
             {"said":1,"near":0,"is":"beside","project":"","name":"回覆：用什麼語言","answer":"繁體中文"}]
            """), Sentences, ["app", "drive"]);
        var project = desk.Project("app");
        var chat = new Chat(desk, project);
        chat.Say("清機的時候沒送成功的會員交易要補送嗎");
        string Read() => Chat.Told(chat.Send("PreToolUse", "tool", ("tool_name", "Read"), ("tool_input", new JsonObject { ["file_path"] = Path.Combine(project, "Close.cs") })));
        var given = Read();
        var lines = given.Split('\n').Where(line => line.StartsWith('#')).ToList();
        Same(5, lines.Count, "給最像的 5 格，一格一行：" + given);
        Check(lines[0].StartsWith("#1（app）清機核對：補送哪些交易：今天沒送成功的會員交易"), "最像的在最前面：" + given);
        Check(!given.Contains("（drive）"), "別的專案的不給");
        Check(given.StartsWith("<wei-knowledge>") && given.Contains("不多加要做的事") && given.Contains("照使用者和現在的檔"), "附上怎麼用");
        Same("", Read(), "給過、沒改過不再給");
        organizer.Apply(Cells("""[{"said":2,"near":1,"is":"instead","project":"app","name":"","answer":"最近三天沒送成功的會員交易"}]"""), Sentences, ["app"]);
        var again = Read();
        Check(again.Contains("最近三天") && again.Split('\n').Count(line => line.StartsWith('#')) == 1, "改過的那一格再給，其他的不重給：" + again);
        chat.Send("SessionStart", "0", ("source", "compact"));
        Same(5, Read().Split('\n').Count(line => line.StartsWith('#')), "對話被壓縮後重新給");
        chat.Say("好");
        Same("", Read(), "沒有重點的話不給");
        chat.Say("Drvie 那邊的清機交易，沒送成功要補送嗎");
        Check(Read().Contains("（drive）清機交易"), "別的專案名稱打錯一個字，也認得");
        var found = Chat.Call(desk, "knowledge_get", new() { ["ids"] = new JsonArray(4, 99), ["names"] = new JsonArray("回覆：用什麼語言", "不存在") });
        Check(found.Contains("#4（app）收據：印幾張：兩張") && found.Contains("#9 回覆：") && found.Contains("#99：沒有這一條") && found.Contains("「不存在」：沒有這一條"), "用編號、名稱查：" + found);
        organizer.Apply(Cells("""[{"said":2,"near":1,"is":"instead","project":"app","name":"","answer":""}]"""), Sentences, ["app"]);
        Check(!Chat.Call(desk, "knowledge_get", new() { ["ids"] = new JsonArray(1) }).Contains("清機核對"), "拿掉的查不到");
    }

    public static void ByProject()
    {
        var tuning = new Tuning { Sentences = 1000, Chat = new() { ["wrote"] = 300 }, Common = 20 };
        var items = new List<Item> { Fake(1, "清機：核對", "a", "shop"), Fake(2, "清機：時間", "b", "pos"), Fake(3, "回覆：語言", "c", ""), Fake(4, "寫法：縮排", "d", "Kunlun"), Fake(5, "授權：期限", "e", "Harbor-app"), Fake(6, "授權：費用", "f", "Harbor-api"), Fake(7, "信：開頭", "g", "write") };
        var names = Search.Names(items);
        var place = new Desk().Place;
        Same("shop", Search.ProjectOf(place, "/work/shop/src/Close.cs", "/work", names), "檔在專案的資料夾裡");
        Same("", Search.ProjectOf(place, "/home/me/.claude/cache/shop/a.md", "/work", names), "不在對話開的資料夾底下不算");
        Same("work", Search.ProjectOf(place, "/work/tools/a.cs", "/work", names), "沒有認得的專案名稱：是對話開的資料夾");
        string Compared(string project, string sentence) => Ids(Search.Candidates(items, project, sentence, tuning));
        Same("1,3", Compared("shop", "清機要補送嗎"), "只比這個專案的、每個專案都要照做的");
        Same("1,2,3", Compared("shop", "POS 那邊的清機呢"), "講到別的專案名稱也比");
        Same("1,3,4", Compared("shop", "Kulnun 的縮排"), "名稱打錯：兩個字母對調");
        Same("1,3,4", Compared("shop", "kunlum 的縮排"), "名稱打錯：錯一個字母");
        Same("1,3", Compared("shop", "harbor-apx 的授權"), "打錯的字像兩個專案，不算");
        Same("1,3", Compared("shop", "那段 wrote 錯了"), "平常講話用的詞不當成打錯的名稱");
        Same("1,3", Compared("shop", "position 和 wwwroot 底下要授權嗎"), "名字只是別的詞的一部分不算");
        Same("1,2,3,4,5,6,7", Compared("", "清機"), "還不知道是哪個專案就每一格都比");
    }
}
