using System.Text.Json.Nodes;
using static Wei.Tests.Desk;

namespace Wei.Tests;

/// <summary>規則、草稿、風格、要告訴使用者的事、同市集的外掛、移除之後</summary>
internal static class Living
{
    static readonly JsonNode Declared = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "hooks", "hooks.json")))!["hooks"]!;
    static string[] Modes(string name) => Declared[name]![0]!["hooks"]!.AsArray().Select(hook => hook!["args"]![1]!.GetValue<string>()).ToArray();
    static readonly int Parts = Modes("SessionStart").Length;
    static string Ask(string sentence, string key) => Notice("tell_ask").Replace("{{sentence}}", sentence).Replace("{{do}}", Notice(key));

    static List<string> Given(Chat chat, string name = "SessionStart", string source = "startup") =>
        Enumerable.Range(0, Parts).Select(part => Chat.Told(chat.Send(name, part.ToString(), ("source", source), ("prompt", "你好")))).ToList();

    // ---- 規則 ----

    public static void EveryRuleOnce()
    {
        var desk = new Desk();
        var chat = new Chat(desk, desk.Work);
        var given = Given(chat);
        var rules = Directory.GetFiles(Path.Combine(Plugin, "rules"), "*.md").Select(file => File.ReadAllText(file).Trim()).ToList();
        foreach (var rule in rules)
            Same(1, given.Count(part => part.Contains(rule)), "每一條規則整條交、只交一次：" + rule[..20]);
        Check(given.All(part => part.Length < 10000), "一份不超過 Claude Code 的上限");
        Same("", Chat.Told(chat.Send("SessionStart", Parts.ToString())), "hooks.json 開的份數夠裝");
        Check(given[0].StartsWith("wei：") && given.Skip(1).Where(part => part.Length > 0).All(part => part.StartsWith(Say("part_head"))), "開頭");
        Check(!string.Concat(given).Contains("{{"), "沒有沒填的格子");
        foreach (var place in new[] { Path.Combine(desk.Data, "drafts", "s1.md"), Path.Combine(desk.Data, "roles.jsonl"), Path.Combine(desk.Data, "style") })
            Check(given[0].Contains(place), "第一份有位置：" + place);
        Same(string.Concat(given), string.Concat(Given(chat, source: "compact")), "壓縮後照樣整份再交");
    }

    public static void LoadedIntoAnOpenTalk()
    {
        var desk = new Desk();
        var expected = Given(new Chat(desk, desk.Work, "s2")).Select(part => part.Replace("s2.md", "s1.md")).ToList();
        var chat = new Chat(desk, desk.Work);
        Same(string.Concat(expected), string.Concat(Given(chat, "UserPromptSubmit")), "開著的對話換上這一版：下一句話交規則");
        Same("", string.Concat(Given(chat, "UserPromptSubmit")), "交過就不再交");
        foreach (var part in Enumerable.Range(0, Parts))
            File.WriteAllText(Path.Combine(desk.Data, "running", part == 0 ? "s1" : "s1." + part), "0.0.1");
        Same(string.Concat(expected), string.Concat(Given(chat, "UserPromptSubmit")), "又換一版：再交一次");
        chat.Send("SessionEnd", "talk");
        Same(0, Directory.GetFiles(Path.Combine(desk.Data, "running"), "s1*").Length, "對話關掉就拿掉紀錄");
    }

    public static void CleansOldVersions()
    {
        var desk = new Desk();
        string Beside(string name) => Path.Combine(desk.Config, "plugins", "data", name);
        foreach (var name in new[] { "stress-nginx", "stress-other", "ssot-nginx" })
        {
            Directory.CreateDirectory(Beside(name));
            File.WriteAllText(Path.Combine(Beside(name), "keep.txt"), "x");
        }
        var old = Json.Texts(Desk.Texts, "old_dirs");
        foreach (var name in old)
            Directory.CreateDirectory(Path.Combine(desk.Data, name));
        Directory.CreateDirectory(Path.Combine(desk.Data, "style", "小說"));
        new Chat(desk, desk.Work).Send("SessionStart", "0");
        Check(!Directory.Exists(Beside("stress-nginx")), "wei 的舊名留下的刪掉");
        Check(Directory.Exists(Beside("stress-other")) & File.Exists(Path.Combine(Beside("ssot-nginx"), "keep.txt")), "別的外掛、舊的知識不碰");
        Check(old.Count > 0 & !old.Any(name => Directory.Exists(Path.Combine(desk.Data, name))), "舊版 wei 用不到的刪掉");
        Check(Directory.Exists(Path.Combine(desk.Data, "style", "小說")), "風格照樣留著");
    }

    // ---- 草稿 ----

    public static void DraftFirst()
    {
        var desk = new Desk();
        var project = desk.Project();
        var chat = new Chat(desk, project);
        Same("", chat.Stop("隨便"), "沒記到使用者的話：不擋");
        chat.Say("第一句 {{prompt}}");
        var draft = new Draft(desk.Place).PathOf("s1");
        foreach (var _ in new int[3])
            Same(Say("stop_draft").Replace("{{draft}}", draft), chat.Stop("改好了", true), "還沒存草稿：每次都擋");
        chat.List(project);
        chat.Save(project, "登入", "讓會員進站台", "- 欄位：帳號");
        chat.Write(Path.Combine(project, "research", "a.cs"));
        var told = chat.Write(draft, "登入：讓會員進站台\n- 欄位：帳號").Told;
        var material = Path.Combine(desk.Data, "materials", "s1.md");
        Same(Say("draft_done").Replace("{{material}}", material), told, "存好草稿：交材料的位置");
        Check(!File.Exists(draft), "草稿刪掉");
        var text = File.ReadAllText(material);
        foreach (var part in new[] { "- 欄位：帳號", "第一句 {{prompt}}", "- 登入：讓會員進站台", "- " + Path.Combine(project, "research", "a.cs"), Path.Combine(desk.Data, "roles.jsonl"), Say("no_style") }.Concat(Directory.GetFiles(Path.Combine(Plugin, "rules"), "*.md")))
            Check(text.Contains(part), "材料裡有：" + part);
        Check(!text.Replace("{{prompt}}", "").Contains("{{"), "沒有沒填的格子");
        Same("", chat.Stop("改好的定稿\n登入：讓會員進站台\n- 欄位：帳號", true), "定稿不用再撞");
        chat.Send("UserPromptSubmit", "said", ("prompt", "<task-notification>\n做完了\n</task-notification>"));
        Same("", chat.Stop("好"), "通知不算新的一句話");
        chat.Say("第二句");
        Check(chat.Stop("好").Contains(draft), "下一句話重新算");
        Directory.CreateDirectory(Path.GetDirectoryName(draft)!);
        File.WriteAllText(draft, "晚到的草稿");
        var late = chat.Stop("好", true);
        Check(late.StartsWith(Say("stop_late")) & late.Contains(material) & File.ReadAllText(material).Contains("晚到的草稿") & !File.Exists(draft), "存了、檢查沒做完：結束時補做：" + late);
        Same("", chat.Stop("好", true), "補做過就放行");
        File.WriteAllText(draft, "上一句的");
        File.SetLastWriteTimeUtc(draft, new DateTime(2020, 1, 1));
        chat.Say("第三句");
        Same(Say("stop_draft").Replace("{{draft}}", draft), chat.Stop("好"), "上一句留下的草稿不算");
        chat.Send("SessionEnd", "talk");
        Check(!File.Exists(material) & !File.Exists(draft) & (Directory.GetFiles(Path.Combine(desk.Data, "heard")).Length == 0), "對話關掉：暫存都清掉");
    }

    public static void ListensToTheWholeTalk()
    {
        var desk = new Desk();
        var project = desk.Project();
        var chat = new Chat(desk, project);
        string Row(string type, JsonNode content, string stamp = "2000-01-01T00:00:00", string flag = "x") =>
            new JsonObject { ["type"] = type, ["timestamp"] = stamp, [flag] = true, ["message"] = new JsonObject { ["content"] = content } }.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        JsonNode Used(string tool, string file) => new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = new JsonObject { ["file_path"] = file } });
        File.WriteAllLines(chat.Transcript, [
            Row("user", "第一句\u2028後半"), Row("user", "擋下的訊息", flag: "isMeta"), Row("user", "對話摘要", flag: "isCompactSummary"),
            Row("user", new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = "工具結果" })),
            Row("user", "<task-notification>通知</task-notification>"), Row("assistant", Used("Write", "之前改的.md")),
            Row("assistant", Used("Edit", "首頁.md"), "2999-01-01T00:00:00"), Row("assistant", Used("Write", "首頁.md"), "2999-01-01T00:00:01"), Row("assistant", Used("Read", "只讀的.md"), "2999-01-01T00:00:02")]);
        chat.Say("第二句");
        File.AppendAllText(chat.Transcript, "{\"type\": \"user\", \"message\": {\"content\": \"寫到一半");
        var draft = new Draft(desk.Place).PathOf("s1");
        Put(draft, "草稿");
        chat.Send("PostToolUse", "tool", ("tool_name", "Write"), ("tool_input", new JsonObject { ["file_path"] = draft }));
        string Material() => File.ReadAllText(Path.Combine(desk.Data, "materials", "s1.md"));
        var text = Material();
        Check(text.Contains(Say("sentence_sep") + "第二句") & text.Contains("後半" + Say("sentence_sep")), "使用者打的每一句：" + text[..Math.Min(500, text.Length)]);
        foreach (var other in new[] { "擋下的訊息", "對話摘要", "工具結果", "之前改的.md", "只讀的.md", "寫到一半" })
            Check(!text.Contains(other), "不該有：" + other);
        Same(2, text.Split("首頁.md").Length, "同一個檔只列一次");
        var kept = JsonNode.Parse(File.ReadAllText(Path.Combine(desk.Data, "heard", "s1.json")))!["size"]!.GetValue<long>();
        Check((kept > 0) & (kept < new FileInfo(chat.Transcript).Length), "記下讀到哪裡，沒寫完的那一行下次再讀");
        File.WriteAllLines(chat.Transcript, [Row("user", "換了一份")]);
        chat.Say("第三句");
        chat.Write(new Draft(desk.Place).PathOf("s1"), "草稿");
        text = Material();
        Check(text.Contains("換了一份" + Say("sentence_sep") + "第三句") & !text.Contains("第一句"), "對話檔換了一份：從頭讀");
    }

    public static void OwnFilesNeedNoAsking()
    {
        var desk = new Desk();
        var chat = new Chat(desk, desk.Project());
        chat.Say("問題");
        JsonNode Before(string tool, string file, params (string, JsonNode?)[] more) => chat.Send("PreToolUse", "tool", [("tool_name", tool), ("tool_input", new JsonObject { ["file_path"] = file }), .. more]);
        foreach (var file in new[] { "drafts/s1.md", "roles.jsonl" })
            Check(Chat.Allowed(Before("Write", Path.Combine(desk.Data, file))), "寫 " + file);
        foreach (var file in new[] { "materials/s1.md", "style/styles.html" })
            Check(Chat.Allowed(Before("Read", Path.Combine(desk.Data, file))), "讀 " + file);
        Check(!Chat.Allowed(Before("Read", Path.Combine(desk.Work, "a.md"))), "別的檔照 Claude Code 的規矩");
        Check(!Chat.Allowed(Before("Write", Path.Combine(desk.Data, "drafts", "s1.md"), ("agent_id", "a1"))), "子 AI 不放行");
        foreach (var tool in new[] { "plan_list", "plan_get", "knowledge_get" })
            Check(Chat.Allowed(chat.Send("PreToolUse", "tool", ("tool_name", "mcp__plugin_wei_wei__" + tool), ("tool_input", new JsonObject()))), tool);
        foreach (var input in new[] { "", "not json", "[1, 2]", "{}" })
            Same(0, desk.Run(input, "hook", "talk").Code, "輸入不對也不出錯");
        Same("", Json.Text(chat.Send("Stop", "talk", ("agent_id", "a1"), ("last_assistant_message", "x")), "reason"), "子 AI 結束不擋");
    }

    // ---- 風格 ----

    public static void Styles()
    {
        var desk = new Desk();
        var chat = new Chat(desk, desk.Project());
        var home = Path.Combine(desk.Data, "style");
        var target = Path.Combine(home, "公司回信", "20261203-153000-01.md");
        Check(Given(chat)[0].Contains("現有的風格：" + Say("style_list_empty")), "還沒有風格");
        Check(File.ReadAllText(Path.Combine(home, "styles.html")).Contains("還沒有任何風格"), "一覽頁");
        chat.Say("幫我回這封信");
        Check(chat.Write(target).Denied.Length > 0, "沒打 /wei:style：擋下");
        foreach (var command in new[] { $"rm -rf \"{home.Replace('\\', '/')}\"", "rm -rf ~/.claude/plugins/data/wei-nginx/style/小說" })
            Check(chat.Shell(command).Length > 0, command);
        chat.Say("/wei:style\n您好，感謝來信。");
        Same("", chat.Write(target, "較新的一份").Denied, "打了就放行");
        Check(chat.Write(target, agent: "a1").Denied.Length > 0, "子 AI 照樣擋");
        chat.Say("存進公司回信");
        File.WriteAllText(Path.Combine(home, "公司回信", Say("style_conversation_mark")), "");
        Same("", chat.Write(Path.Combine(home, "公司回信", "20261201-090000-01.md"), "您好，<謝謝> & 再會").Denied, "下一句也放行");
        chat.Say("好");
        Check(chat.Write(target).Denied.Length > 0, "再下一句就不放行");
        Check(new Chat(desk, desk.Work, "s2").Write(target).Denied.Length > 0, "別段對話不受影響");
        var page = File.ReadAllText(Path.Combine(home, "styles.html"));
        foreach (var part in new[] { "公司回信", "2 份", "2026-12-03 15:30", "&lt;謝謝&gt; &amp; 再會", Say("style_page_mark") })
            Check(page.Contains(part), "一覽頁有：" + part);
        Check(page.IndexOf("較新的一份") < page.IndexOf("您好") & !page.Contains("{{"), "新的在上面");
        Check(Given(chat)[0].Contains("現有的風格：公司回信（對話用）"), "開對話時寫出現有的風格");
    }

    static void Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    // ---- 要告訴使用者的事 ----

    public static void StoppedCheck()
    {
        var desk = new Desk();
        var chat = new Chat(desk, desk.Project());
        chat.Say("一");
        var marks = Path.Combine(desk.Data, Notice("undone_dir"));
        Same(0, Directory.GetFiles(marks).Length, "正常做完的不留紀錄");
        var name = Notices["undone_names"]!["PreToolUse"]!.GetValue<string>();
        File.WriteAllText(Path.Combine(marks, "s1.1-1"), name);
        var sentence = Notice("undone").Replace("{{names}}", name);
        Same(Ask(sentence, "undone_do"), chat.Say("二"), "沒做完就停了：下一句話交給 Claude");
        chat.Reply("改好了");
        Check(chat.Stop("改好了", true).Contains(sentence), "沒講到就擋下");
        Same("", chat.Stop("改好了。**" + sentence + "**", true), "講了就放行，排版不同也算");
        Check(chat.Stop("改好了", true).Contains(sentence), "同一輪重打時拿掉了：照樣擋");
        Same("", chat.Stop(null, true), "Claude Code 沒交來回覆的字：不擋");
        Same("", chat.Stop("改好了。" + sentence, true), "講了");
        Same("", chat.Say("三"), "只講一次");
        Same("SessionStart,UserPromptSubmit,PreToolUse,PostToolUse,PostToolUseFailure,PreCompact,Stop", string.Join(",", Json.Pairs(Notices["undone_names"]).Select(pair => pair.Key)), "每一種檢查都有名字");
    }

    /// <summary>像真的一樣裝著 wei 和 disegno 的電腦；程式資料夾另外放一份</summary>
    static Desk Installed()
    {
        var desk = new Desk();
        desk.Root = Path.Combine(desk.Config, "plugins", "cache", "nginx", "wei", "1");
        foreach (var name in new[] { "text", "rules", ".claude-plugin" })
        {
            Directory.CreateDirectory(Path.Combine(desk.Root, name));
            foreach (var file in Directory.GetFiles(Path.Combine(Plugin, name)))
                File.Copy(file, Path.Combine(desk.Root, name, Path.GetFileName(file)));
        }
        Directory.CreateDirectory(Path.Combine(desk.Root, "model"));
        foreach (var file in new[] { "vocab.txt", "tuning.json" })
            File.Copy(Path.Combine(Plugin, "model", file), Path.Combine(desk.Root, "model", file));
        var other = Path.Combine(desk.Config, "plugins", "cache", "nginx", "disegno", "1", "text");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "running.json"), "{\"dir\": \"running\"}");
        Enable(desk, true);
        Install(desk, "wei", "disegno");
        return desk;
    }

    static void Enable(Desk desk, bool disegno) => File.WriteAllText(Path.Combine(desk.Config, "settings.json"), new JsonObject { ["enabledPlugins"] = new JsonObject { ["wei@nginx"] = true, ["disegno@nginx"] = disegno, ["other@else"] = true } }.ToJsonString());

    static void Install(Desk desk, params string[] names) => File.WriteAllText(Path.Combine(desk.Config, "plugins", "installed_plugins.json"), new JsonObject
    {
        ["plugins"] = new JsonObject(names.Select(name => KeyValuePair.Create(name + "@nginx", (JsonNode?)new JsonArray(new JsonObject { ["installPath"] = Path.Combine(desk.Config, "plugins", "cache", "nginx", name, "1") })))),
    }.ToJsonString());

    public static void SilentSibling()
    {
        var desk = Installed();
        var chat = new Chat(desk, desk.Project());
        Given(chat);
        var told = Given(chat, "UserPromptSubmit");
        Same(Ask(Notice("silent").Replace("{{names}}", "disegno"), "silent_do"), told[0], "disegno 沒啟動：告訴使用者");
        Same("", string.Concat(told.Skip(1)) + string.Concat(Given(chat, "UserPromptSubmit")), "只有一個 hook 說、只說一次");
        var mark = Path.Combine(desk.Config, "plugins", "data", "disegno-nginx", "running");
        Directory.CreateDirectory(mark);
        File.WriteAllText(Path.Combine(mark, "s2"), "");
        string Second(string id)
        {
            Given(new Chat(desk, desk.Work, id));
            return string.Concat(Given(new Chat(desk, desk.Work, id), "UserPromptSubmit"));
        }
        Same("", Second("s2"), "有啟動就不說");
        Enable(desk, false);
        Same("", Second("s3"), "關掉的不說");
        Enable(desk, true);
        File.Delete(Path.Combine(desk.Config, "plugins", "cache", "nginx", "disegno", "1", "text", "running.json"));
        Same("", Second("s4"), "還不會記的舊版不說");
    }

    public static void QuietAfterRemoval()
    {
        var desk = Installed();
        var chat = new Chat(desk, desk.Split());
        File.WriteAllText(Path.Combine(desk.Root, ".orphaned_at"), "");
        Check(Given(chat)[0].Length > 0, "換版後的舊版照樣能用");
        Directory.Delete(desk.Data, true);
        Install(desk, "disegno");
        foreach (var (name, mode) in new[] { ("SessionStart", "0"), ("UserPromptSubmit", "0"), ("UserPromptSubmit", "said"), ("PreToolUse", "tool"), ("PostToolUse", "tool"), ("PreCompact", "talk"), ("Stop", "talk"), ("SessionEnd", "talk") })
            Same("{}", chat.Send(name, mode, ("prompt", "x"), ("last_assistant_message", "x")).ToJsonString(), name);
        Check(!Directory.Exists(desk.Data), "資料資料夾沒有被建回來");
    }

    // ---- 整理知識的時機 ----

    public static void OrganizesInTheBackground()
    {
        var desk = new Desk();
        // 假的 claude：把收到的參數記下來，不真的問
        var fake = Path.Combine(desk.Config, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        var asked = Path.Combine(desk.Config, "asked.txt");
        File.WriteAllText(fake, OperatingSystem.IsWindows() ? $"@echo %2 %3>>\"{asked}\"\r\n" : $"#!/bin/sh\necho \"$2 $3\" >> '{asked}'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        desk.More["WEI_CLAUDE"] = fake;
        var chat = new Chat(desk, desk.Project());
        chat.Say("備份每天凌晨三點做，留七份");
        chat.Send("PreCompact", "talk");
        Check(Wait(() => Disk.Read(asked).Contains("claude-sonnet-5-5")), "壓縮前在背景用 Sonnet 5.5 整理：" + Disk.Read(asked) + Disk.Read(desk.Place.Log));
        Check(Wait(() => (Job.Read(desk.Place, "s1")?.Failures ?? 0) > 0), "沒整理成的記下來，下次再來");
        File.Delete(asked);
        new Chat(desk, desk.Work, "s2").Send("SessionStart", "0");
        Check(Wait(() => File.Exists(asked)), "下次開對話時補整理");
        Check(Wait(() => (Job.Read(desk.Place, "s1")?.Failures ?? 0) > 1), "補整理做完");
    }

    // ---- 宣告 ----

    public static void Declarations()
    {
        Same("SessionStart,UserPromptSubmit,PreToolUse,PostToolUse,PostToolUseFailure,PreCompact,Stop,SessionEnd", string.Join(",", Json.Pairs(Declared).Select(pair => pair.Key)), "掛的時間點");
        Same(string.Join(",", Modes("SessionStart").Append("said")), string.Join(",", Modes("UserPromptSubmit")), "送進訊息時：每一份規則一個 hook，另一個做其他事");
        Check(Json.Pairs(Declared).SelectMany(pair => pair.Value!.AsArray()).SelectMany(group => group!["hooks"]!.AsArray()).All(hook => Json.Text(hook, "command") == "${CLAUDE_PLUGIN_ROOT}/bin/wei"), "都跑同一支程式");
        Check(Declared["UserPromptSubmit"]![0]!["hooks"]!.AsArray().All(hook => hook!["timeout"]!.GetValue<int>() == 5), "送出一句話不等太久");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, ".claude-plugin", "plugin.json")))!;
        Check((Json.Text(manifest, "name") == "wei") & (manifest["userConfig"] == null) & !manifest.ToJsonString().Contains('@'), "不用填設定、沒有信箱");
        Same("remove,style", string.Join(",", Directory.GetDirectories(Path.Combine(Plugin, "skills")).Select(Path.GetFileName).Order()), "技能只有兩個");
        Check(!File.ReadAllText(Path.Combine(Plugin, "bin", "wei")).Contains('\r'), "Linux 的啟動檔是 LF");
        foreach (var file in Directory.GetFiles(Path.Combine(Plugin, "rules")))
        {
            Check(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"^[a-z]+(-[a-z]+)*\.md$"), "規則的檔名：" + file);
            Check(System.Text.RegularExpressions.Regex.IsMatch(File.ReadLines(file).First(), @"^[^*\s][^：]*：.+"), "第一行是「名稱：目的」：" + file);
            Check((Say("part_head") + Say("rule_sep") + File.ReadAllText(file).Trim()).Length <= Desk.Texts["part_limit"]!.GetValue<int>(), "一條裝得進一份：" + file);
        }
        // 「先不寫答案」這種寫法會被 Sonnet 5.5 的安全機制當成套取推理，擋下整個回覆
        foreach (var file in new[] { "rules", "text", "skills", "hooks" }.SelectMany(name => Directory.GetFiles(Path.Combine(Plugin, name), "*", SearchOption.AllDirectories)))
            Check(!new[] { "先不寫答案", "金魚", "大象" }.Any(File.ReadAllText(file).Contains), "不該有的說法：" + file);
        // 程式要的每一段字都在
        var wanted = Directory.GetFiles(Path.Combine(Plugin, "src", "Wei"), "*.cs").SelectMany(file => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"(?:\bSay|\bplace\.In|\bTexts, )\(?""(\w+)""").Select(match => match.Groups[1].Value)).Distinct();
        Same("", string.Join(",", wanted.Where(key => Desk.Texts[key] == null)), "text/wei.json 少了");
    }
}
