using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Wei.Tests;

/// <summary>一台假的電腦：自己的 Claude Code 設定資料夾、專案資料夾，跑的是編好的那一支程式（bin/）</summary>
internal sealed class Desk
{
    public static readonly string Plugin = FindPlugin();
    /// <summary>這一次測試用的暫存資料夾：全部跑完整個刪掉，不留在電腦上</summary>
    public static readonly string Scratch = Path.Combine(Path.GetTempPath(), "wei-tests-" + Guid.NewGuid().ToString("N"));
    static readonly string Exe = FindExe();
    public static readonly JsonNode Texts = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "text", "wei.json")))!;
    public static readonly JsonNode Notices = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, "text", "running.json")))!;
    public static readonly string Version = JsonNode.Parse(File.ReadAllText(Path.Combine(Plugin, ".claude-plugin", "plugin.json")))!["version"]!.GetValue<string>();

    public string Config { get; } = Path.Combine(Scratch, Guid.NewGuid().ToString("N"));
    /// <summary>程式資料夾；測移除、換版的才另外放一份</summary>
    public string Root { get; set; } = Plugin;
    public Dictionary<string, string> More { get; } = new() { ["GIT_CONFIG_GLOBAL"] = Path.Combine(Scratch, "no-such-config"), ["GIT_CONFIG_NOSYSTEM"] = "1" };

    public Desk()
    {
        Directory.CreateDirectory(Path.Combine(Config, "plugins", "data"));
        Work = Folder("work");
    }

    public string Data => Path.Combine(Config, "plugins", "data", "wei-nginx");
    public string Work { get; }
    public Place Place => new(Root, Data);
    public Book Book => Store.ReadOrEmpty(Place);

    public string Folder(string name)
    {
        var folder = Path.Combine(Config, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>一個 git repo 的專案</summary>
    public string Project(string name = "shop")
    {
        Directory.CreateDirectory(Path.Combine(Work, name, ".git"));
        return Path.Combine(Work, name);
    }

    /// <summary>分兩格的專案</summary>
    public string Split(string name = "split")
    {
        Directory.CreateDirectory(Path.Combine(Work, name, "public", ".git"));
        Directory.CreateDirectory(Path.Combine(Work, name, "private"));
        return Path.Combine(Work, name);
    }

    public static string Say(string name) => Texts[name]!.GetValue<string>();

    public static string Notice(string name) => Notices[name]!.GetValue<string>();

    static string FindPlugin()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "model", "vocab.txt")))
                return folder.FullName;
        throw new InvalidOperationException("找不到 wei 外掛資料夾");
    }

    static string FindExe()
    {
        var given = Environment.GetEnvironmentVariable("WEI_EXE");
        var built = OperatingSystem.IsWindows() ? Path.Combine(Plugin, "bin", "wei.exe") : Path.Combine(Plugin, "bin", "wei");
        return string.IsNullOrEmpty(given) ? built : given;
    }

    public Process Start(string input, string[] arguments, string? folder = null)
    {
        var start = new ProcessStartInfo(Exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = folder ?? Work };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var name in new[] { "CLAUDE_PROJECT_DIR", "WEI_INTERNAL", "WEI_CLAUDE", "CLAUDE_CODE_EXECPATH" })
            start.Environment.Remove(name);
        start.Environment["CLAUDE_PLUGIN_ROOT"] = Root;
        start.Environment["CLAUDE_PLUGIN_DATA"] = Data;
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = Config;
        foreach (var (name, value) in More)
            start.Environment[name] = value;
        var process = Process.Start(start)!;
        // 另外一條線寫：輸入很大時，程式要一邊讀一邊回，兩邊都等對方就卡住
        Task.Run(() =>
        {
            try
            {
                process.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(input));
                process.StandardInput.Close();
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        });
        return process;
    }

    public (int Code, string Output) Run(string input, params string[] arguments)
    {
        using var process = Start(input, arguments);
        using var reader = new StreamReader(process.StandardOutput.BaseStream, new UTF8Encoding(false));
        var errors = process.StandardError.ReadToEndAsync();
        var output = reader.ReadToEnd();
        process.WaitForExit();
        errors.Wait();
        return (process.ExitCode, output);
    }

    public static void Check(bool ok, string what)
    {
        if (!ok)
            throw new Exception(what);
    }

    public static void Same<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new Exception($"{what}：應該是「{expected}」，實際是「{actual}」");
    }

    /// <summary>等一件背景做的事做好，最多 30 秒</summary>
    public static bool Wait(Func<bool> done)
    {
        for (var at = 0; at < 600; at++)
        {
            if (done())
                return true;
            Thread.Sleep(50);
        }
        return false;
    }
}

/// <summary>一段對話：照 Claude Code 的順序送事件；工具被擋下就不做</summary>
internal sealed class Chat(Desk desk, string cwd, string id = "s1")
{
    public string Id => id;
    public string Transcript { get; } = Path.Combine(desk.Config, id + ".jsonl");
    public Talk Talk => Talk.Of(desk.Place, id);

    public JsonNode Send(string name, string mode, params (string Name, JsonNode? Value)[] more)
    {
        var payload = new JsonObject { ["hook_event_name"] = name, ["session_id"] = id, ["cwd"] = cwd, ["transcript_path"] = Transcript };
        foreach (var (key, value) in more)
            payload[key] = value?.DeepClone();
        var (code, output) = desk.Run(payload.ToJsonString(), "hook", mode);
        Desk.Same(0, code, name + " 的結束碼");
        return output.Length == 0 ? new JsonObject() : JsonNode.Parse(output)!;
    }

    public static string Told(JsonNode answer) => Json.Text(Json.Field(answer, "hookSpecificOutput"), "additionalContext");
    /// <summary>交給 Claude 的字，拿掉每一句話、每一份草稿都會交的那幾句規則（那幾句由「動作照規則檢查」那幾項測）</summary>
    static string Rest(string told) => System.Text.RegularExpressions.Regex.Replace(told, @"\n*wei：現在用得到的規則：(\n- [^\n]*)+", "");

    public static string Denied(JsonNode answer) => Json.Text(Json.Field(answer, "hookSpecificOutput"), "permissionDecision") == "deny" ? Json.Text(Json.Field(answer, "hookSpecificOutput"), "permissionDecisionReason") : "";
    public static bool Allowed(JsonNode answer) => Json.Text(Json.Field(answer, "hookSpecificOutput"), "permissionDecision") == "allow";

    void Record(string type, JsonNode content, JsonObject? more = null) => File.AppendAllText(Transcript,
        new JsonObject((more ?? []).DeepClone().AsObject().ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone())) { ["type"] = type, ["timestamp"] = DateTime.UtcNow.AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), ["message"] = new JsonObject { ["role"] = type, ["content"] = content } }.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");

    /// <summary>使用者打一句話</summary>
    public string Say(string words, bool during = false)
    {
        var told = Submit(words, during: during);
        return told + First();
    }

    /// <summary>排程、/loop 到時間送進來的一句話：送進來那一刻跟使用者打的看起來一樣，對話檔那一列才寫得出來</summary>
    public string Scheduled(string words) => Submit(words, "scheduled") + First();

    /// <summary>送進來一句話，Claude 還沒做任何事；對話檔那一列在 hook 做完之後才寫</summary>
    public string Submit(string words, string origin = "human", bool during = false)
    {
        var told = Arrive(words, during);
        Record("user", words, new() { ["promptId"] = $"{id}-{turn}", ["turnOrigin"] = origin, ["promptSource"] = origin == "human" ? "sdk" : "system", ["isMeta"] = origin != "human" });
        return told;
    }

    /// <summary>這一輪的第一個工具</summary>
    string First() => Told(Send("PreToolUse", "tool", ("tool_name", "Bash"), ("tool_input", new JsonObject { ["command"] = "ls" })));

    int turn;

    /// <summary>送進來一則訊息：開始新的一輪，或插進做到一半的這一輪（編號一樣）</summary>
    string Arrive(string words, bool during)
    {
        turn += during ? 0 : 1;
        return Rest(Told(Send("UserPromptSubmit", "said", ("prompt", words), ("prompt_id", $"{id}-{turn}"))));
    }

    /// <summary>別的對話傳來的話</summary>
    public string Peer(string words, bool during = false) => Arrive($"<cross-session-message from=\"local_1\">\n{words}\n</cross-session-message>", during);

    /// <summary>背景做完的通知</summary>
    public string Notice(bool during = false) => Arrive("<task-notification>\n做完了\n</task-notification>", during);

    /// <summary>用一個工具：擋下的交回 (原因, "")；沒擋的做完，交回 ("", 做完之後交給 Claude 的字)</summary>
    public (string Denied, string Told) Use(string tool, JsonObject input, Action? work = null, string? agent = null)
    {
        (string, JsonNode?)[] more = agent == null ? [] : [("agent_id", agent)];
        var denied = Denied(Send("PreToolUse", "tool", [("tool_name", tool), ("tool_input", input.DeepClone()), .. more]));
        if (denied.Length > 0)
            return (denied, "");
        work?.Invoke();
        Record("assistant", new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = input.DeepClone() }));
        return ("", Rest(Told(Send("PostToolUse", "tool", [("tool_name", tool), ("tool_input", input.DeepClone()), .. more]))));
    }

    public (string Denied, string Told) Write(string file, string text = "x", string? agent = null) => Use("Write", new() { ["file_path"] = file, ["content"] = text }, () =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }, agent);

    public string Shell(string command, string tool = "Bash") => Denied(Send("PreToolUse", "tool", ("tool_name", tool), ("tool_input", new JsonObject { ["command"] = command })));

    /// <summary>用 wei 的工具：交回（擋下的原因, 工具回的字, 做完之後交給 Claude 的字）</summary>
    public (string Denied, string Text, string Told) Plan(string tool, JsonObject input)
    {
        var text = "";
        var (denied, told) = Use("mcp__plugin_wei_wei__" + tool, input, () => text = Call(desk, tool, input));
        return (denied, text, told);
    }

    public static string Call(Desk desk, string tool, JsonObject input)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = input.DeepClone() } };
        return JsonNode.Parse(desk.Run(message.ToJsonString() + "\n", "mcp").Output)!["result"]!["content"]![0]!["text"]!.GetValue<string>();
    }

    public string List(string project) => Plan("plan_list", new() { ["project"] = project }).Text;

    public (string Denied, string Text, string Told) Get(string project, params string[] names) => Plan("plan_get", new() { ["project"] = project, ["names"] = Json.Array(names) });

    public (string Denied, string Text, string Told) Save(string project, string name, string purpose, params string[] lines) =>
        Plan("plan_save", new() { ["project"] = project, ["name"] = name, ["purpose"] = purpose, ["lines"] = Json.Array(lines) });

    /// <summary>記下使用者同意了</summary>
    public (string Denied, string Text, string Told) Agree(string project, params string[] names) => Plan("plan_agree", new() { ["project"] = project, ["names"] = Json.Array(names) });

    public (string Denied, string Text, string Told) Edit(string project, string name, JsonObject more)
    {
        var input = new JsonObject { ["project"] = project, ["name"] = name };
        foreach (var (key, value) in more)
            input[key] = value?.DeepClone();
        return Plan("plan_edit", input);
    }

    /// <summary>打出回覆、結束這一輪：先存草稿；交回擋下的原因（沒擋是空的）</summary>
    public string Reply(string words)
    {
        if (!Talk.Collided && Talk.Time > 0)
            Write(new Draft(desk.Place).PathOf(id), words);
        return Stop(words);
    }

    public string Stop(string? words, bool again = false) => Json.Text(words == null
        ? Send("Stop", "talk", ("stop_hook_active", again))
        : Send("Stop", "talk", ("last_assistant_message", words), ("stop_hook_active", again)), "reason");
}
