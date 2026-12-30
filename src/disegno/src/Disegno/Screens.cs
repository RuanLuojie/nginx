using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Disegno;

/// <summary>畫面檔：只擋真的會寫到畫面檔的動作，讀的、寫在暫存資料夾的、刪掉的放行</summary>
internal sealed partial class Screens(JsonNode? text)
{
    static readonly HashSet<string> WriteTools = ["Write", "Edit", "MultiEdit", "NotebookEdit"];
    static readonly HashSet<string> Inline = new(StringComparer.OrdinalIgnoreCase) { "-e", "-c", "-p", "-pe", "--eval", "--print", "-command", "/c", "-lc" };
    /// <summary>抓網頁下來存成檔：不是專案的畫面</summary>
    static readonly HashSet<string> Downloads = new(StringComparer.OrdinalIgnoreCase) { "curl", "wget" };

    readonly string extensions = string.Join("|", Json.List(text, "screen_extensions").Select(item => Json.Value(item, "")));
    readonly Regex script = new(@"\.(" + string.Join("|", Json.List(text, "script_extensions").Select(item => Json.Value(item, ""))) + ")$", RegexOptions.IgnoreCase);
    readonly Regex temporary = new(string.Join("|", Json.List(text, "temp_path_patterns").Select(item => Json.Value(item, ""))), RegexOptions.IgnoreCase);

    /// <summary>指令檔：認出裡面是一串指令的檔</summary>
    [GeneratedRegex(@"\.(sh|bat|cmd|ps1)$", RegexOptions.IgnoreCase)]
    private static partial Regex ShellScript();

    /// <summary>程式裡的字串和註解：先遮起來，剩下的才是動作</summary>
    [GeneratedRegex(@"""""""[\s\S]*?""""""|'''[\s\S]*?'''|@""(?:[^""]|"""")*""|""(?:[^""\\\n]|\\[\s\S])*""|'(?:[^'\\\n]|\\[\s\S])*'|`(?:[^`\\]|\\[\s\S])*`|//[^\n]*|/\*[\s\S]*?\*/|(?m:^\s*#[^\n]*)")]
    private static partial Regex Literal();

    /// <summary>遮起來的字串：找回原本的字</summary>
    [GeneratedRegex(@"\u0001(\d+)\u0002")]
    private static partial Regex Masked();

    /// <summary>變數：知道一個名字代表哪個檔</summary>
    [GeneratedRegex(@"\$?\b(\w+)\s*=\s*(?![=>])([^;\n,]+)")]
    private static partial Regex Assigned();

    /// <summary>寫檔的動作：找出程式會寫檔的地方</summary>
    [GeneratedRegex(@"\b(writeFile(?:Sync)?|appendFile(?:Sync)?|createWriteStream|WriteAll\w+|AppendAll\w+|outputFile(?:Sync)?|copyFile(?:Sync)?|cpSync|rename(?:Sync)?|copy2?|copyfile|move|replace|open|write_text|write_bytes)\s*\(")]
    private static partial Regex Call();

    /// <summary>只讀的動作：讀畫面檔不算改</summary>
    [GeneratedRegex(@"\b(?:readFile(?:Sync)?|ReadAll\w+|require|import|existsSync|statSync|readdirSync|loadFile|goto)\s*\($")]
    private static partial Regex Reads();

    /// <summary>結尾的副檔名：前面的路徑看不出來，也知道寫的是哪一種檔</summary>
    [GeneratedRegex(@"(^|[\\/])[^\\/$]*\.\w+$")]
    private static partial Regex Ending();

    /// <summary>改畫面：會寫到畫面檔的動作才要先讀完規則</summary>
    public bool Written(string tool, JsonNode? input, string folder)
    {
        var target = Rule.First(Json.Text(input, "file_path"), Json.Text(input, "notebook_path"));
        if (tool == "Bash" || tool == "PowerShell")
            return Command(Json.Text(input, "command"), folder, tool == "PowerShell");
        if (!WriteTools.Contains(tool))
            return false;
        if (IsScreen(target) || !script.IsMatch(target))
            return IsScreen(target);
        var whole = Json.Text(input, "content");
        if (whole.Length == 0)
        {
            whole = Edge.Guard(() => File.ReadAllText(target), "");
            foreach (var edit in Json.List(input, "edits").Append(input))
            {
                var (old, fresh) = (Json.Text(edit, "old_string"), Json.Text(edit, "new_string"));
                whole = old.Length > 0 && whole.Contains(old) ? whole.Replace(old, fresh) : whole + "\n" + fresh;
            }
        }
        return Runs(target, whole, folder);
    }

    /// <summary>畫面檔的路徑：照副檔名認</summary>
    bool IsScreen(string path) => Regex.IsMatch(path.Trim(), @"\.(" + extensions + ")$", RegexOptions.IgnoreCase);

    /// <summary>跑腳本：用腳本改畫面也擋得到</summary>
    bool Runs(string file, string content, string folder) =>
        ShellScript().IsMatch(file) ? Command(content, folder, file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) : Code(content, folder, false);

    /// <summary>下指令：用指令改畫面也擋得到</summary>
    bool Command(string command, string folder, bool power)
    {
        if (!Regex.IsMatch(command, @"\.(" + extensions + @")\b", RegexOptions.IgnoreCase))
        {
            return false;
        }

        var made = new Dictionary<string, string>();
        foreach (var step in Shell.Steps(command, folder, power))
        {
            string Full(string path) => Path.IsPathRooted(path) || path is ['$' or '~' or '%', ..] ? path : step.Folder + "/" + path;
            bool Changes(string path) => IsScreen(path) && !temporary.IsMatch(Full(path));
            bool Unclear(string path) => path == "{}" || (path.Contains('$') && !Ending().IsMatch(path) && !temporary.IsMatch(path));
            foreach (var file in step.Into.Where(file => step.Fed.Count > 0 && script.IsMatch(file)))
            {
                made[file] = string.Join("\n", step.Fed);
                if (Runs(file, made[file], step.Folder))
                {
                    return true;
                }
            }

            if ((step.Into.Exists(Changes) && !Downloads.Contains(step.Verb))
                || step.Written.Exists(Changes)
                || (step.Edits && step.Written.Count == 0 && Mentions(command))
                || (step.From.Count == 0 && step.Written.Exists(Unclear) && Mentions(command))
                || (step.From.Exists(IsScreen) && step.Written.Exists(target => !temporary.IsMatch(Full(target)) && !Path.HasExtension(target)))
                || (step.Verb is "powershell" or "pwsh" && Code(string.Join(" ", step.Rest), step.Folder, false)))
            {
                return true;
            }

            if (!Shell.Interpreters.Contains(step.Verb))
            {
                continue;
            }

            var inline = step.Rest.FindIndex(Inline.Contains);
            var program = inline < 0 ? step.Rest.FirstOrDefault(word => !word.StartsWith('-'), "") : "";
            var named = step.Rest.Where(word => word != program).Any(word => word.Split(' ').Any(Changes));
            var code = inline >= 0 ? string.Join("\n", step.Rest.Skip(inline + 1).Take(1)) : program.Length == 0 ? string.Join("\n", step.Fed) : "";
            if (code.Length > 0 && Code(code, step.Folder, named))
            {
                return true;
            }

            if (program.Length > 0 && named)
            {
                var source = made.GetValueOrDefault(program, "") + Edge.Guard(() => File.ReadAllText(Full(program)), "");
                if (source.Length == 0 || Code(source, step.Folder, true))
                {
                    return true;
                }
            }
        }

        return power && Code(command, folder, false);
    }

    /// <summary>提到畫面檔：看不出寫到哪個檔時，照提到的判斷</summary>
    bool Mentions(string words) =>
        Regex.Matches(words, @"[^\s""'=,;()]*[\w*\]\}]\.(" + extensions + @")(?![\w(.])", RegexOptions.IgnoreCase).Any(found => !temporary.IsMatch(found.Value));

    /// <summary>跑程式：用一段程式改畫面也擋得到</summary>
    bool Code(string code, string folder, bool named)
    {
        var strings = new List<string>();
        var masked = Literal().Replace(code, match =>
        {
            if (match.Value[0] is '/' or '#' || match.Value.TrimStart().StartsWith('#'))
                return " ";
            strings.Add(match.Value.TrimStart('@').Trim(match.Value.TrimStart('@')[0]));
            return $"\u0001{strings.Count - 1}\u0002";
        });
        var known = new Dictionary<string, string>();
        string Open(string text, int deep = 0)
        {
            var opened = Regex.Replace(Masked().Replace(text, match => strings[int.Parse(match.Groups[1].Value)]), @"\$?\{?\b([A-Za-z_]\w*)\b\}?", match => known.GetValueOrDefault(match.Groups[1].Value, match.Value));
            return deep < 3 && opened != text ? Open(opened, deep + 1) : opened;
        }
        foreach (Match match in Assigned().Matches(masked))
            known.TryAdd(match.Groups[1].Value, match.Groups[2].Value.Length < 400 && !match.Groups[2].Value.Contains("=>") ? match.Groups[2].Value.Trim() : match.Groups[1].Value);
        bool Path(string literal) => !Regex.IsMatch(literal, @"[\s<>""'`;]") && IsScreen(literal);
        bool Names(string text) => Masked().Matches(text).Any(match => Path(strings[int.Parse(match.Groups[1].Value)]));
        string Deep(string text, int left = 3) => left == 0 ? text : text + " " + string.Concat(Regex.Matches(text, @"\b[A-Za-z_]\w*\b").Select(match => match.Value).Distinct().Where(known.ContainsKey).Select(name => known[name]).Where(value => !text.Contains(value)).Select(value => Deep(value, left - 1)));
        var unsure = false;
        foreach (Match match in Call().Matches(masked))
        {
            var name = match.Groups[1].Value;
            var given = new List<string>();
            for (var (at, deep, start) = (match.Index + match.Length, 0, match.Index + match.Length); at < masked.Length && deep >= 0; at++)
            {
                if (masked[at] is '(' or '[' or '{')
                    deep++;
                if ((masked[at] is ')' or ']' or '}' && --deep < 0) || (masked[at] == ',' && deep == 0))
                {
                    if (masked[start..at].Trim().Length > 0)
                        given.Add(masked[start..at]);
                    start = at + 1;
                }
            }
            if (name.StartsWith("write_", StringComparison.Ordinal))
                given = [masked[(masked.LastIndexOfAny(['\n', ';'], match.Index) + 1)..match.Index]];
            else if (name == "open" && !(given.Count > 1 && Regex.IsMatch(Open(given[1]), @"^\s*(mode\s*=\s*)?[rbt]*[wax+]")))
                continue;
            else if (name is "copy" or "copy2" or "copyfile" or "move" or "copyFile" or "copyFileSync" or "cpSync" or "rename" or "renameSync")
                given = given.Skip(1).ToList();
            else if (name == "replace")
                continue;
            if (given.Count == 0)
                continue;
            var target = Deep(given[0]);
            if (temporary.IsMatch(Open(target)))
                continue;
            if (Names(target))
                return !temporary.IsMatch(folder + "/") || Masked().Matches(target).Any(found => System.IO.Path.IsPathRooted(strings[int.Parse(found.Groups[1].Value)]));
            var last = Regex.Match(given[0], @"\u0001(\d+)\u0002[\s).]*$");
            unsure |= Regex.IsMatch(Masked().Replace(given[0], ""), @"[A-Za-z_]") && !(last.Success && Ending().IsMatch(strings[int.Parse(last.Groups[1].Value)]));
        }
        if (!unsure || temporary.IsMatch(folder + "/"))
            return false;
        return named || Masked().Matches(masked).Any(match => Path(strings[int.Parse(match.Groups[1].Value)]) && !temporary.IsMatch(Open(Before(masked, match.Index) + match.Value)) && !Reads().IsMatch(Before(masked, match.Index).TrimEnd()));
    }

    /// <summary>前後文：看得出一個檔名是拿來讀還是寫</summary>
    static string Before(string code, int at)
    {
        var from = Math.Max(at - 60, code.LastIndexOfAny(['\n', ';', ','], Math.Max(at - 1, 0)) + 1);
        return code[Math.Min(from, at)..at];
    }
}
