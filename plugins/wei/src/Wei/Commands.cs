using System.Text.RegularExpressions;

namespace Wei;

/// <summary>一個指令（Bash、PowerShell）會改到哪些檔：看得出來的才算，寫到看不出值的變數裡的不算</summary>
internal static partial class Commands
{
    /// <summary>heredoc 的內文：是要寫進檔的字，不是指令</summary>
    [GeneratedRegex(@"<<-?\s*['""]?(\w+)['""]?([^\n]*)\n(?:[\s\S]*?\n)??\s*\1(?=\s|$)")]
    private static partial Regex Heredoc();

    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""|'([^']*)'")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\u0001(\d+)\u0002")]
    private static partial Regex Masked();

    [GeneratedRegex(@"[;|&\n]")]
    private static partial Regex Breaks();

    /// <summary>寫進檔的轉向；2&gt; 這種錯誤訊息的不算</summary>
    [GeneratedRegex(@"(?<![0-9=\-])>{1,2}\s*([^\s>]+)")]
    private static partial Regex Redirect();

    [GeneratedRegex(@"^\$?(\w+)=(.*)$")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\$\{?(\w+)\}?")]
    private static partial Regex Variable();

    /// <summary>指令裡夾的一小段程式在寫檔：看得出檔名的那幾種寫法，後面那一個是看不出檔名的</summary>
    [GeneratedRegex(@"(?:writeFile(?:Sync)?|appendFile(?:Sync)?)\(\s*['""`]([^'""`]+)|open\(\s*r?['""]([^'""]+)['""]\s*,\s*['""][wa]|Path\(\s*r?['""]([^'""]+)['""]\s*\)\s*\.write_(?:text|bytes)|(?:writeFile(?:Sync)?|appendFile(?:Sync)?)\(|\.write_(?:text|bytes)\(")]
    private static partial Regex Scripted();

    /// <summary>Git Bash 的寫法：/d/work、/tmp、~</summary>
    [GeneratedRegex(@"^/([A-Za-z])(?=/|$)")]
    private static partial Regex Drive();

    static readonly HashSet<string> Nowhere = new(StringComparer.OrdinalIgnoreCase) { "/dev/null", "$null", "NUL", "/dev/stdout", "/dev/stderr", "" };
    static readonly HashSet<string> PathOptions = new(StringComparer.OrdinalIgnoreCase) { "-path", "-literalpath", "-filepath", "-destination" };
    static readonly HashSet<string> GitWrites = ["apply", "restore", "mv", "rm"];

    static IEnumerable<string> Plain(IEnumerable<string> words) => words.Where(word => !word.StartsWith('-'));

    /// <summary>PowerShell：-Path、-Destination 這種後面的那一個；沒寫就用 otherwise</summary>
    static IEnumerable<string> Named(List<string> words, Func<List<string>, IEnumerable<string>> otherwise)
    {
        var named = words.Zip(words.Skip(1)).Where(pair => PathOptions.Contains(pair.First)).Select(pair => pair.Second).ToList();
        return Rule.Pick(named.Count > 0, () => named.TakeLast(1), () => otherwise(words));
    }

    static IEnumerable<string> All(List<string> words) => Plain(words);

    static IEnumerable<string> Last(List<string> words) => Plain(words).TakeLast(1);

    static IEnumerable<string> First(List<string> words) => Plain(words).Take(1);

    /// <summary>會改檔的指令 → 改到的是哪幾個參數</summary>
    static readonly Dictionary<string, Func<List<string>, IEnumerable<string>>> Verbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rm"] = All, ["mv"] = All, ["touch"] = All, ["tee"] = All, ["cp"] = Last,
        ["sed"] = words => Last(words).Where(_ => words.Any(word => word.StartsWith("-i", StringComparison.Ordinal) | Regex.IsMatch(word, "^-[A-Za-z]*i$"))),
        ["git"] = words => new[] { "." }.Where(_ => Plain(words).Take(1).Any(GitWrites.Contains) | (words.Contains("checkout") & words.Contains("--"))),
        ["Remove-Item"] = words => Named(words, All), ["Move-Item"] = words => Named(words, All), ["Copy-Item"] = words => Named(words, Last),
        ["Set-Content"] = words => Named(words, First), ["Add-Content"] = words => Named(words, First), ["Out-File"] = words => Named(words, First), ["New-Item"] = words => Named(words, First),
    };

    static readonly HashSet<string> Moves = new(StringComparer.OrdinalIgnoreCase) { "cd", "pushd", "Set-Location" };

    /// <summary>這個指令改到的檔，寫成完整路徑</summary>
    /// <param name="command">指令</param>
    /// <param name="folder">在哪個資料夾跑</param>
    public static List<string> Targets(string command, string folder)
    {
        var quotes = new List<string>();
        var known = new Dictionary<string, string>();
        var found = new List<string>();
        var text = Quoted().Replace(Heredoc().Replace(command, "$2"), match =>
        {
            quotes.Add(match.Groups[1].Value + match.Groups[2].Value);
            return $"\u0001{quotes.Count - 1}\u0002";
        });
        string Open(string word) => Variable().Replace(Masked().Replace(word, match => quotes[int.Parse(match.Groups[1].Value)]), match => known.GetValueOrDefault(match.Groups[1].Value, match.Value)).Trim('(', ')', '`');
        foreach (var piece in Breaks().Split(text))
        {
            var words = Redirect().Replace(piece, " ").Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(Open).ToList();
            foreach (var match in words.TakeWhile(word => Assignment().IsMatch(word)).Select(word => Assignment().Match(word)))
                known[match.Groups[1].Value] = match.Groups[2].Value;
            var run = words.SkipWhile(word => Assignment().IsMatch(word)).ToList();
            var verb = run.FirstOrDefault("");
            var here = folder;
            found.AddRange(Redirect().Matches(piece).Select(match => Open(match.Groups[1].Value)).Concat(Verbs.GetValueOrDefault(verb, _ => [])(run.Skip(1).ToList()))
                .Where(file => !Nowhere.Contains(file)).Select(file => Full(file, here)));
            folder = run.Skip(1).Where(_ => Moves.Contains(verb)).Take(1).Select(to => Full(to, here)).Where(to => to.Length > 0).FirstOrDefault(folder);
        }
        found.AddRange(Scripted().Matches(command).Select(match => Full(Rule.First(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, "."), folder)));
        return found.Where(file => file.Length > 0).Distinct().ToList();
    }

    /// <summary>完整路徑；看不出值的變數、寫壞的路徑是空的</summary>
    public static string Full(string file, string folder) => Rule.Pick(file.Contains('$'), () => "", () => Edge.Guard(() => Path.GetFullPath(Path.Combine(Rule.First(folder, "."), Native(file))), ""));

    static string Native(string file)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var opened = Rule.Pick((file == "~") | file.StartsWith("~/", StringComparison.Ordinal), () => home + file[1..], () => file);
        return Rule.Pick(OperatingSystem.IsWindows(), () => Drive().Replace(Rule.Pick(Folder.Under(opened, "/tmp") & opened.StartsWith('/'), () => Path.GetTempPath() + opened[4..].TrimStart('/'), () => opened), found => found.Groups[1].Value + ":/"), () => opened);
    }
}
