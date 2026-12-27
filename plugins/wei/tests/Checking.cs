using System.Diagnostics;
using System.Text.Json.Nodes;
using static Wei.Tests.Desk;

namespace Wei.Tests;

/// <summary>「動作照規則檢查」：照規則寫的小專案放在 checks.json 的 shop，每一種寫錯的在 wrong，每一種指令在 commands</summary>
internal static class Checking
{
    static readonly JsonNode Data = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "tests", "checks.json")))!;
    static readonly Dictionary<string, string> Shop = Data["shop"]!.AsObject().ToDictionary(file => file.Key, file => file.Value!.GetValue<string>());
    const string Logic = "public/src/Shop/Logic/ItemLogic.cs", Service = "public/src/Shop/Service/ItemService.cs", Note = "/// <summary>";

    static string[] Texts(JsonNode? list) => list!.AsArray().Select(one => one!.GetValue<string>()).ToArray();

    static void Put(string project, string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(project, file))!);
        File.WriteAllText(Path.Combine(project, file), text);
    }

    /// <summary>照規則寫的小專案，開始一段對話、一輪</summary>
    static (Desk Desk, string Project, Chat Chat) New()
    {
        var desk = new Desk();
        var project = desk.Split("shop");
        foreach (var (file, text) in Shop)
            Put(project, file, text);
        Store.Change(desk.Place, book => Plans.Add(book, project, "商品", "讓店長上架商品", ["- 名稱：50 個字"]));
        Store.Change(desk.Place, book => Plans.Confirm(book, project, "商品", book.Plans[0].Updated));
        return (desk, project, Open(desk, project, project, "s1"));
    }

    /// <summary>在一個資料夾開對話，查過 PLAN，可以動工</summary>
    static Chat Open(Desk desk, string cwd, string project, string id)
    {
        var chat = new Chat(desk, cwd, id);
        chat.Say("改商品");
        chat.List(project);
        chat.Get(project, "商品");
        return chat;
    }

    static string Rounds(Desk desk) => Path.Combine(desk.Data, "rounds");

    public static void EveryRowMeetsOneSentence()
    {
        var checks = new Checks(new Place(Plugin, Plugin));
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "text", "checks.json")))!["rows"]!.AsArray().Select(row => string.Join("｜", Texts(row))).ToList();
        Same(rows.Count, checks.Says.Count, "每一筆都連得到");
        Same("", string.Join("\n", checks.Says.Where(row => row.Count() != 1).Select(row => row.Key.Find + "：" + row.Count() + " 句")), "剛好連到一句");
        Same("", string.Join("\n", checks.Says.Where(row => Checks.Mark(row.First()) != row.Key.Mark).Select(row => row.Key.Find + "：" + Checks.Mark(row.First()))), "那一句改過，這一筆要重看，看過再換指紋");
    }

    public static void EveryWrongIsCaught()
    {
        var checks = new Checks(new Place(Plugin, Plugin));
        var desk = new Desk();
        // 每一筆規則資料都要有東西拆出來跟它比：檔裡看得到的在這裡驗，直接寫檔的當下就擋（在 WrongGoesBack 那一類驗），acts 是指令、回覆、提問、使用者的話、PLAN 才看得到的
        var looked = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        string[] acts = ["收不回來的改動", "刪掉整個庫、整個主題", "私鑰", "提問", "回覆", "這一輪", "功能"];
        // 直接寫檔、只交句子的（哪一支）不在這裡
        List<string> Hits(Dictionary<string, string> files)
        {
            var project = desk.Folder(Guid.NewGuid().ToString("N"));
            foreach (var (file, text) in files)
                Put(project, file, text);
            var seen = Files.Seen(desk.Place, project);
            var facts = Files.Facts(project, seen, seen.Keys);
            foreach (var fact in facts)
                looked[fact.Kind + "｜" + fact.Look] = true;
            return checks.Compare(facts).Where(hit => hit.Row.Moment != "直接寫檔" && hit.Row.Look != "哪一支").Select(hit => hit.Key).ToList();
        }
        var before = Hits(Shop).ToHashSet();
        Same("", string.Join("、", before.Where(key => !key.StartsWith("政策｜"))), "照規則寫的不抓");
        var missed = Data["wrong"]!.AsArray().Select(Texts).AsParallel().Where(one =>
        {
            var files = new Dictionary<string, string>(Shop);
            var file = one[1].StartsWith('@') ? one[1][1..] : files.Keys.Single(name => name.EndsWith("/" + one[1]));
            Check(one[1].StartsWith('@') || files[file].Contains(one[2]), "換得到：" + one[0]);
            files[file] = one[1].StartsWith('@') ? one[3] : files[file].Replace(one[2], one[3]);
            if (one.Length > 4)
                files["public/database/Postgres/databases/shop/schemas/item/" + one[4]] = one[5];
            return !Hits(files).Any(key => !before.Contains(key) & key.StartsWith(one[0] + "｜"));
        }).Select(one => one[0]);
        Same("", string.Join("、", missed), "寫錯的都抓到");
        Hits(new(Shop) { ["public/src/Shop/Views/Item/Index.cshtml"] = "@model vw_item" });
        Same("", string.Join("、", checks.Says.Select(row => row.Key).Where(row => row.Moment != "直接寫檔" && !acts.Contains(row.Kind) && !looked.ContainsKey(row.Kind + "｜" + row.Look)).Select(row => row.Kind + "｜" + row.Look).Distinct()), "沒有東西會跟它比的規則資料");
    }

    public static void CommandsAskOnce()
    {
        Parallel.ForEach(Data["commands"]!.AsArray(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, one =>
        {
            var name = one!["名稱"]!.GetValue<string>();
            var chat = New().Chat;
            var denied = "";
            foreach (var step in Texts(one["做"]))
            {
                var (what, text) = (step[..step.IndexOf('：')], step[(step.IndexOf('：') + 1)..]);
                var input = new JsonObject { ["command"] = text };
                if (what == "下一輪")
                    chat.Say("好");
                if (what == "回覆")
                    chat.Reply(text);
                if (what == "失敗")
                    chat.Send("PostToolUseFailure", "tool", ("tool_name", "Bash"), ("tool_input", input));
                if (what != "指令")
                    continue;
                denied += chat.Use("Bash", input).Denied;
                if (denied.Length > 0)
                    Same("", chat.Use("Bash", input).Denied, name + "：再跑一次就放行");
            }
            Check((denied.Length > 0) == (one["抓到"]!.GetValue<string>().Length > 0), name + "：" + denied);
        });
    }

    public static void WrongGoesBack()
    {
        var (desk, project, chat) = New();
        var file = Path.Combine(project, Logic);
        chat.Write(file, Shop[Logic].Replace(Note, "// "));
        var back = chat.Reply("做好了");
        Check(back.Contains("改好再結束") & back.Contains(Logic) & back.Contains("註解：沒有寫") & back.Contains("上面只寫一行「功能名稱：功能目的」"), "退回：哪一句、哪個檔、現在是什麼：" + back);
        // 用指令改的也算；子 AI 改的也算
        File.WriteAllText(file, Shop[Logic]);
        Same("", chat.Stop("做好了", true), "改好就放行");
        chat.Say("再改");
        chat.Shell("node change.js");
        File.WriteAllText(file, Shop[Logic].Replace(Note, "// "));
        Check(chat.Reply("做好了").Contains("改好再結束"), "指令改的也抓得到");
        File.WriteAllText(file, Shop[Logic]);
        Same("", chat.Stop("做好了", true), "改好就放行");
        chat.Say("子 AI 改");
        chat.Write(file, Shop[Logic].Replace(Note, "// "), agent: "a1");
        Check(chat.Reply("做好了").Contains("改好再結束"), "子 AI 改的也抓得到");
        File.WriteAllText(file, Shop[Logic]);
        Same("", chat.Stop("做好了", true), "改好就放行");
        Put(project, "public/src/Shop/Models/Shop/Item.cs", "// <auto-generated />\nclass Item { }");
        chat.Say("改產生的檔");
        Check(chat.Write(Path.Combine(project, "public/src/Shop/Models/Shop/Item.cs")).Denied.Contains("換一個做法"), "電腦產生的檔不直接寫");
        chat.Send("SessionEnd", "talk");
        Same(0, Directory.GetFiles(Rounds(desk)).Length, "對話關掉：紀錄清掉");
    }

    public static void LeftOverIsTold()
    {
        var (desk, project, chat) = New();
        chat.Write(Path.Combine(project, Logic), Shop[Logic].Replace(Note, "// "));
        for (var at = 0; at < 5; at++)
            Check(chat.Reply("做好了").Contains("改好再結束"), $"第 {at + 1} 次退回");
        chat.Peer("別的對話插進來", true);
        var tell = chat.Stop("做好了", true);
        var line = Say("check_line").Split("{{")[0];
        var left = tell.Split('\n').Where(one => one.StartsWith("- " + line)).ToList();
        Check(!tell.Contains("改好再結束") & (left.Count > 0) & left[0].Contains("ItemLogic.cs"), "滿了：叫它在回覆裡講是哪一個、在哪個檔：" + tell);
        Same("", chat.Stop("做好了。\n" + string.Join("\n", left).Replace("- ", "**") + "**", true), "講了就放行，排版不同也算");
        Check(Directory.GetFiles(Rounds(desk), "*.seen").Length == 0, "檢查過了，動手之前的樣子刪掉");
        chat.Say("下一件事");
        Check(chat.Reply("好").Contains("改好再結束"), "還沒改好的，下一輪再退回一次");
        Same("", chat.Stop("好", true), "只退一次，講過了不重講");
    }

    public static void OnlyWhatItWrote()
    {
        var (desk, project, chat) = New();
        var repo = Path.Combine(project, "public");
        void Git(params string[] more)
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "core.autocrlf=false", .. more]) { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, Environment = { ["GIT_COMMITTER_DATE"] = "2020-01-01T00:00:00Z" } })!;
            var (output, errors) = (git.StandardOutput.ReadToEndAsync(), git.StandardError.ReadToEndAsync());
            git.WaitForExit();
            Same(0, git.ExitCode, "git " + more[0] + output.Result + errors.Result);
        }
        var file = Path.Combine(project, Logic);
        Directory.Delete(Path.Combine(repo, ".git"));
        Git("init", "-q", "-b", "main");
        Git("add", "-A");
        Git("commit", "-qm", "a");
        Git("checkout", "-qb", "other");
        File.WriteAllText(file, Shop[Logic].Replace(Note, "// "));
        Git("commit", "-qam", "b");
        Git("checkout", "-q", "main");
        chat.Shell("git checkout other");
        Git("checkout", "-q", "other");
        Same("", chat.Reply("換好了"), "切到別的分支換進來的，不是它寫的");
        chat.Say("搬檔");
        chat.Shell("mv");
        Directory.CreateDirectory(Path.Combine(repo, "src/Shop/Logic/Member"));
        File.Move(file, Path.Combine(repo, "src/Shop/Logic/Member/ItemLogic.cs"));
        Check(!chat.Reply("搬好了").Contains("改好再結束"), "搬家、內容沒改：舊的問題不算");
        // 從上一層開的對話，不去讀每一個專案；看得出來改到哪個專案才算那一個
        var outer = Open(desk, desk.Work, project, "s2");
        outer.Shell("ls");
        Same(0, Directory.GetFiles(Rounds(desk), "s2.*.seen").Length, "沒有改到專案：不記");
        outer.Write(Path.Combine(project, Service), Shop[Service].Replace(Note, "// "));
        Check(outer.Reply("好").Contains("改好再結束"), "改到的那個專案：查");
    }

    public static void SentencesAtTheMoment()
    {
        var (_, project, chat) = New();
        string Told(string name, params (string, JsonNode?)[] more) => Chat.Told(chat.Send(name, "tool", more));
        var said = Chat.Told(chat.Send("UserPromptSubmit", "said", ("prompt", "不對"), ("prompt_id", "p")));
        Check(said.Contains("用得到的規則") & said.Contains("那就是根本"), "使用者說話：" + said);
        (string, JsonNode?)[] failed = [("tool_name", "Bash"), ("tool_input", new JsonObject { ["command"] = "x" }), ("prompt_id", "p")];
        Check(Told("PostToolUseFailure", failed).Contains("用得到的規則"), "第一次沒做成");
        Same("", Told("PostToolUseFailure", failed), "同一輪只交一次");
        (string, JsonNode?)[] ask = [("tool_name", "AskUserQuestion"), ("tool_input", new JsonObject()), ("prompt_id", "p")];
        Check(Chat.Denied(chat.Send("PreToolUse", "tool", ask)).Contains("再做一次就會放行"), "要跳選項問使用者：先對一次");
        Same("", Chat.Denied(chat.Send("PreToolUse", "tool", ask)), "再問就放行");
        var given = chat.Write(Path.Combine(project, Service), Shop[Service].Replace("=>", "=> ").Replace("return", "return ")).Denied;
        Same("", given, "改檔不擋");
        var why = chat.Stop("好");
        Check(why.Contains("自己對一次") & !why.Contains("改好再結束"), "程式看不出對不對的：交那幾句給它對：" + why);
    }
}
