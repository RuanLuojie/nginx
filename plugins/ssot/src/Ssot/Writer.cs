using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ssot;

/// <summary>背景 AI 回的結果：成功時是要改的清單；失敗時分「太長，切小再問」和「其他」</summary>
internal sealed record Answer(JsonArray? Ops, bool TooLong, string Why);

/// <summary>
/// 整理知識的背景 AI：用使用者電腦上的 claude（Sonnet 5.5）跑一次 claude -p，不帶工具、不讀設定（不會再觸發外掛），
/// 照 text/organize.md 的說明和 text/organize.schema.json 的格式回答
/// </summary>
internal sealed partial class Writer(Place place)
{
    const string Model = "claude-sonnet-5-5";
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);
    /// <summary>這幾種停下來的原因代表這一塊太長或被安全機制擋下，切小再問可能就過</summary>
    static readonly HashSet<string> SplitStops = ["max_tokens", "model_context_window_exceeded", "refusal"];
    /// <summary>npm 裝的 claude 在 Windows 是 claude.cmd，要經過 cmd 才跑得起來；其他直接跑</summary>
    static readonly Dictionary<string, Func<string, string[]>> Launch = new()
    {
        [".cmd"] = claude => [Environment.GetEnvironmentVariable("ComSpec") + "", "/d", "/s", "/c", claude],
        [".bat"] = claude => [Environment.GetEnvironmentVariable("ComSpec") + "", "/d", "/s", "/c", claude],
    };
    static readonly Dictionary<bool, string[]> Extensions = new() { [true] = [".exe", ".cmd", ".bat"], [false] = [""] };

    // 交給背景 claude 的環境變數：拿掉 Claude Code 自己的（不把主對話的設定帶過去），留登入和雲端供應商的；加上 SSOT_INTERNAL=1，它自己的對話不觸發 ssot
    [GeneratedRegex("^(?:CLAUDE_CODE_OAUTH_TOKEN|CLAUDE_CODE_GIT_BASH_PATH|CLAUDE_CODE_TMPDIR|CLAUDE_CODE_USE_BEDROCK|CLAUDE_CODE_USE_VERTEX|CLAUDE_CODE_USE_FOUNDRY|CLAUDE_CODE_SKIP_BEDROCK_AUTH|CLAUDE_CODE_SKIP_VERTEX_AUTH|CLAUDE_CODE_SKIP_FOUNDRY_AUTH|CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC)$")]
    private static partial Regex KeptClaudeVariable();

    [GeneratedRegex("^(?:CLAUDECODE|CLAUDE_CODE_.*|CLAUDECODE_.*|MCP_SESSION_ID|CLAUDE_PROJECT_DIR|CLAUDE_PLUGIN_.*)$")]
    private static partial Regex DroppedVariable();

    /// <summary>問一次：question 是知識和對話，回背景 AI 交來的清單；找不到 claude 就是失敗</summary>
    public Answer Ask(string question)
    {
        var claude = FindClaude();
        return Rule.Pick(claude.Length > 0, () => Run(claude, question), () => new Answer(null, false, "找不到 claude 程式"));
    }

    Answer Run(string claude, string question)
    {
        var system = File.ReadAllText(Path.Combine(place.Text, "organize.md"), Encoding.UTF8);
        var schema = Json.Line(Json.Parse(File.ReadAllText(Path.Combine(place.Text, "organize.schema.json"), Encoding.UTF8))!);
        Directory.CreateDirectory(place.Work);
        var command = Launch.GetValueOrDefault(Path.GetExtension(claude).ToLowerInvariant(), program => [program])(claude);
        var start = new ProcessStartInfo
        {
            FileName = command[0],
            WorkingDirectory = place.Work,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var part in command.Skip(1).Concat([
                     "-p", "--model", Model, "--output-format", "json", "--json-schema", schema, "--tools", "", "--strict-mcp-config",
                     "--setting-sources", "", "--no-session-persistence", "--permission-mode", "dontAsk", "--system-prompt", system]))
            start.ArgumentList.Add(part);
        start.Environment.Clear();
        foreach (var entry in Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                     .Where(entry => KeptClaudeVariable().IsMatch((string)entry.Key) | !DroppedVariable().IsMatch((string)entry.Key)))
            start.Environment[(string)entry.Key] = (string?)entry.Value;
        start.Environment["SSOT_INTERNAL"] = "1";

        var output = Edge.Guard(() =>
        {
            using var process = Process.Start(start)!;
            var reading = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(question);
            process.StandardInput.Close();
            var finished = process.WaitForExit(Limit);
            Rule.Pick(finished, Rule.Nothing, () => process.Kill(true));
            _ = errors.Result;
            return Rule.Pick(finished, () => reading.Result, () => "背景 AI 超過時間沒有回");
        }, "claude 跑不起來");
        return Read(output);
    }

    /// <summary>看 claude -p 的輸出：有 structured_output.ops、沒有出錯就是成功；太長（讀不下、寫不完、被安全機制擋下）要切小；其他是失敗</summary>
    public static Answer Read(string output)
    {
        var result = Json.Parse(output);
        var ops = Json.Field(Json.Field(result, "structured_output"), "ops") as JsonArray;
        var stop = Json.Text(result, "stop_reason");
        var text = Json.Text(result, "result");
        var tooLong = SplitStops.Contains(stop) | text.StartsWith("Prompt is too long", StringComparison.Ordinal);
        return Rule.Pick((ops != null) & !Json.Flag(result, "is_error"),
            () => new Answer(ops, false, ""),
            () => new Answer(null, tooLong, $"背景 AI 沒有交出結果（stop_reason={stop}）：{Rule.First(text, output)[..Math.Min(200, Rule.First(text, output).Length)]}"));
    }

    /// <summary>找 claude 程式：SSOT_CLAUDE、Claude Code 交來的 CLAUDE_CODE_EXECPATH、PATH 裡的 claude、常見的安裝位置；都沒有是空字串</summary>
    static string FindClaude()
    {
        var given = new[] { "SSOT_CLAUDE", "CLAUDE_CODE_EXECPATH" }.Select(name => Environment.GetEnvironmentVariable(name) + "");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = (Environment.GetEnvironmentVariable("PATH") + "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(home, ".local", "bin"))
            .Append(Path.Combine(home, ".claude", "local"));
        var found = folders.SelectMany(folder => Extensions[OperatingSystem.IsWindows()].Select(extension => Path.Combine(folder.Trim('"'), "claude" + extension)));
        return given.Concat(found).FirstOrDefault(path => (path.Length > 0) & File.Exists(path), "");
    }
}
