using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>hook 回給 Claude Code 的幾種 JSON，和把值填進給 Claude 的字</summary>
internal static partial class Reply
{
    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Slot();

    /// <summary>把範本裡的 {{名稱}} 一次換成值；只掃一遍，值裡面剛好有 {{名稱}}（例：使用者打的字）也不會再被換</summary>
    public static string Fill(string template, params (string Name, string Value)[] values) =>
        Slot().Replace(template, found => values.Where(value => value.Name == found.Groups[1].Value).Select(value => value.Value).FirstOrDefault(found.Value));

    /// <summary>一樣一行「- 」；沒有就寫 empty</summary>
    public static string Bullets(IEnumerable<string> items, string empty) => Rule.First(string.Join("\n", items.Select(item => "- " + item)), empty);

    /// <summary>好幾段字接起來，空的不算</summary>
    public static string Joined(params string[] texts) => string.Join("\n\n", texts.Where(text => text.Length > 0));

    /// <summary>交給 Claude 的字；沒有字就什麼都不回</summary>
    public static JsonObject? Told(string eventName, string text) => Rule.Pick(text.Length > 0,
        () => new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = eventName, ["additionalContext"] = text } },
        () => (JsonObject?)null);

    /// <summary>原本要回的，再加上一段交給 Claude 的字；沒有字就照原本的</summary>
    public static JsonObject? With(JsonObject? answer, string eventName, string text) => Rule.Pick(text.Length > 0, () =>
    {
        var whole = Rule.Or(answer, new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = eventName } });
        var inside = Json.Field(whole, "hookSpecificOutput")!;
        inside["additionalContext"] = Joined(text, Json.Text(inside, "additionalContext"));
        return whole;
    }, () => answer);

    public static JsonObject Deny(string reason) => new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "deny", ["permissionDecisionReason"] = reason } };

    /// <summary>直接放行，不跳權限詢問</summary>
    public static JsonObject Allow() => new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = "allow" } };

    public static JsonObject Block(string reason) => new() { ["decision"] = "block", ["reason"] = reason };
}

/// <summary>一個 hook 事件裡會用到的東西</summary>
internal sealed class Happening(JsonObject payload)
{
    static readonly HashSet<string> Writers = ["Write", "Edit", "MultiEdit", "NotebookEdit"];
    static readonly HashSet<string> Shells = ["Bash", "PowerShell"];

    public JsonObject Payload => payload;

    public string Name => Json.Text(payload, "hook_event_name");

    /// <summary>拿來當檔名的對話編號</summary>
    public string Id => Talk.SafeName(Json.Text(payload, "session_id"));

    public string Cwd => Json.Text(payload, "cwd");

    /// <summary>對話開在哪個資料夾</summary>
    public string Opened => Projects.Opened(Cwd);

    /// <summary>在子 AI 裡</summary>
    public bool Inside => payload.ContainsKey("agent_id");

    public string Tool => Json.Text(payload, "tool_name");

    public JsonNode? Input => Json.Field(payload, "tool_input");

    /// <summary>這個工具讀、寫的檔</summary>
    public string Target => Rule.First(Json.Text(Input, "file_path"), Json.Text(Input, "notebook_path"));

    /// <summary>要跑的指令</summary>
    public string Command => Json.Text(Input, "command");

    /// <summary>寫檔的工具</summary>
    public bool Writes => Writers.Contains(Tool);

    /// <summary>跑指令的工具</summary>
    public bool Runs => Shells.Contains(Tool);

    /// <summary>跳選項問使用者的工具</summary>
    public bool Asks => Tool == "AskUserQuestion";

    /// <summary>wei 自己的工具（mcp__plugin_wei_wei__plan_list 這種）最後那一段名字；別的工具是空的</summary>
    public string Own => new[] { Tool }.Where(tool => tool.StartsWith("mcp__", StringComparison.Ordinal) & tool.Contains("wei__", StringComparison.Ordinal)).Select(tool => tool.Split("__")[^1]).FirstOrDefault("");

    /// <summary>送進來的整段字</summary>
    public string Prompt => Json.Text(payload, "prompt");

    /// <summary>使用者自己打的字；系統送進來的通知、別的對話傳來的話是空的</summary>
    public string Typed => Words.OwnWords(Prompt);

    /// <summary>這一輪的編號：做到一半又送進來的訊息，跟這一輪同一個編號；舊版的 Claude Code 沒有，是空的</summary>
    public string Turn => Json.Text(payload, "prompt_id");

    /// <summary>別的對話傳來的話</summary>
    public bool Relayed => Prompt.Contains("<cross-session-message", StringComparison.Ordinal);
}
