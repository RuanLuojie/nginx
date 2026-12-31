using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Disegno;

/// <summary>disegno 的入口：hook 的事件從標準輸入進來，印出要交給 Claude Code 的 JSON；disegno remove 是移除之後的清理（Linux）</summary>
internal static class Program
{
    /// <summary>程式入口：出錯也不擋住 Claude Code</summary>
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["remove", var data, var closing])
            {
                Removal.Finish(new Installed(data), data, "", int.Parse(closing));
                return 0;
            }

            var plain = new UTF8Encoding(false);
            using var output = Console.OpenStandardOutput();
            var input = new StreamReader(Console.OpenStandardInput(), plain).ReadToEnd();
            var hook = new Hook();
            var newer = hook.Installed.Newer(hook.Root);
            if (newer.Length > 0)
            {
                output.Write(plain.GetBytes(hook.Installed.Passed(newer, args, input) ?? ""));
            }
            else if (Json.Parse(input) is JsonObject payload)
            {
                hook.Answer(payload, answer => output.Write(plain.GetBytes(Json.Line(answer))));
            }
            else
            {
                output.Write("{}"u8);
            }
        }
        catch (Exception)
        {
            return 0;
        }

        return 0;
    }
}

/// <summary>交規則：做畫面、修畫面時 Claude 拿得到規則和範本，沒讀完改不了畫面檔，平常不佔對話的份量</summary>
internal sealed class Hook
{
    /// <summary>讀過的紀錄放在 Claude Code 給外掛放資料的資料夾：外掛更新、換版都不會動到</summary>
    private readonly string data = Folder.Trimmed(Rule.First(Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_DATA") + "",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "plugins", "data", "disegno-nginx")));

    private readonly JsonNode? text;
    private readonly JsonNode? run;
    private readonly Undone undone;
    private readonly Owed owed;

    /// <summary>外掛資料夾：CLAUDE_PLUGIN_ROOT，沒有就從程式所在的位置往上找有 text/disegno.json 的那一層</summary>
    public string Root { get; } = new[] { Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_ROOT") + "" }
        .Concat(Folder.Up(AppContext.BaseDirectory))
        .FirstOrDefault(folder => folder.Length > 0 && File.Exists(Path.Combine(folder, "text", "disegno.json")), "");

    /// <summary>Claude Code 記的：這個外掛還在不在、裝著哪一版</summary>
    public Installed Installed { get; }

    public Hook()
    {
        Installed = new(data);
        text = Disk.Json(Path.Combine(Root, "text", "disegno.json"));
        run = Disk.Json(Path.Combine(Root, "text", "running.json"));
        owed = new(Path.Combine(data, Json.Text(run, "tell_dir")), run);
        undone = new(Path.Combine(data, Json.Text(run, "undone_dir")), run);
    }

    private string Library => Path.Combine(Root, Json.Text(text, "library"));

    private string Running => Path.Combine(data, Json.Text(run, "dir"));

    private string ReadFolder => Path.Combine(data, Json.Text(text, "read_dir"));

    /// <summary>規則的位置：rules/ 底下每一份都交得到，多放一個檔不用改程式</summary>
    private string[] RulePaths => Disk.Files(Path.Combine(Root, Json.Text(text, "rules_dir")), "*.md");

    /// <summary>對話編號：拿來當檔名，不會跑到別的資料夾</summary>
    private static string Safe(string value) => Regex.Replace(value, "[^A-Za-z0-9_-]", "_");

    /// <summary>這段對話讀過的紀錄放哪裡：關掉時一次清掉</summary>
    private string SessionFolder(JsonObject payload) => Path.Combine(ReadFolder, "s-" + Safe(Json.Text(payload, "session_id")));

    /// <summary>誰讀的：主對話和每個子 AI 各一格，子 AI 的事件帶 agent_id</summary>
    private string ReaderFolder(JsonObject payload) => Path.Combine(SessionFolder(payload), "s-" + Safe(Rule.First(Json.Text(payload, "agent_id"), "main")));

    /// <summary>讀的是哪一份：規則、範本才有名稱，其他是空的</summary>
    private string Reads(JsonObject payload)
    {
        var target = Folder.Key(Json.Text(Json.Field(payload, "tool_input"), "file_path"));
        return Json.Text(payload, "tool_name") == "Read" ? Folder.Name(RulePaths.Append(Library).FirstOrDefault(path => Folder.Key(path) == target, "")) : "";
    }

    /// <summary>處理一個事件：該交的東西交給 Claude Code，沒做完的下一句話會講；使用者移除了 disegno 就把留下的刪掉</summary>
    public void Answer(JsonObject payload, Action<JsonObject> print)
    {
        if (Installed.Removed)
        {
            print([]);
            Edge.Guard(() => Removal.Clean(Installed, data, "", Environment.ProcessPath!, Environment.ProcessId));
            return;
        }

        var name = Json.Text(payload, "hook_event_name");
        var session = Safe(Json.Text(payload, "session_id"));
        var given = Path.Combine(Running, session);
        undone.Watch(session, name, () =>
        {
            JsonObject answer = [];
            switch (name)
            {
                case "SessionStart":
                case "UserPromptSubmit":
                {
                    var untold = name == "UserPromptSubmit" ? owed.Untold(session) : "";
                    var pointer = "";
                    if (name == "SessionStart" || Disk.Read(given) != Installed.VersionOf(Root))
                    {
                        if (Json.Text(payload, "source") == "compact")
                        {
                            Disk.DeleteFolder(SessionFolder(payload));
                        }

                        Edge.Guard(() => Removal.Keep(Installed, data));
                        var limit = DateTime.UtcNow.AddDays(-(int)run!["keep_days"]!);
                        Disk.Sweep(Running, "*", limit);
                        undone.Sweep(limit);
                        owed.Sweep(limit);
                        foreach (var folder in Disk.Folders(ReadFolder).Where(folder => Disk.Changed(folder) < DateTime.UtcNow.AddDays(-(int)text!["read_keep_days"]!)))
                        {
                            Disk.DeleteFolder(folder);
                        }

                        Disk.Write(given, Installed.VersionOf(Root));
                        pointer = Json.Text(text, "pointer").Replace("{{rules}}", string.Join("\n", RulePaths.Select(path => "* " + path))).Replace("{{library}}", Library);
                    }

                    var left = name == "UserPromptSubmit" ? undone.Left(session) : "";
                    var told = string.Join("\n\n", new[] { untold, pointer, left.Length > 0 ? owed.Ask(session, "undone", left) : "" }.Where(one => one.Length > 0));
                    if (told.Length > 0)
                    {
                        answer["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = name, ["additionalContext"] = told };
                    }

                    break;
                }

                case "PreToolUse":
                {
                    var reads = Reads(payload).Length > 0;
                    var seen = Disk.Files(ReaderFolder(payload), "*").Select(Folder.Name).ToHashSet();
                    var left = !reads && new Screens(text).Written(Json.Text(payload, "tool_name"), Json.Field(payload, "tool_input"), Json.Text(payload, "cwd"))
                        ? RulePaths.Append(Library).Where(path => !seen.Contains(Folder.Name(path))).ToList()
                        : [];
                    if (reads)
                    {
                        answer["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = name, ["permissionDecision"] = "allow" };
                    }
                    else if (left.Count > 0)
                    {
                        answer["hookSpecificOutput"] = new JsonObject
                        {
                            ["hookEventName"] = name,
                            ["permissionDecision"] = "deny",
                            ["permissionDecisionReason"] = Json.Text(text, "denied").Replace("{{missing}}", string.Join("\n", left.Select(path => "* " + path))),
                        };
                    }

                    break;
                }

                case "PostToolUse" when Reads(payload) is { Length: > 0 } read:
                    Disk.Write(Path.Combine(ReaderFolder(payload), read), "");
                    break;

                case "Stop" when payload.ContainsKey("last_assistant_message"):
                    owed.Settle(session, Owed.Bare(Json.Text(payload, "last_assistant_message")));
                    break;

                case "SessionEnd":
                    Disk.DeleteFolder(SessionFolder(payload));
                    Disk.Delete(given);
                    undone.Forget(session);
                    break;
            }

            print(answer);
        });
    }
}
