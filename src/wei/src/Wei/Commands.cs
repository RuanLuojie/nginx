using System.Text.RegularExpressions;

namespace Wei;

/// <summary>一個指令（Bash、PowerShell）會改到哪些檔：看得出來的才算，寫到看不出值的變數裡的不算</summary>
internal static partial class Commands
{
    /// <summary>指令裡夾的一小段程式在寫檔：看得出檔名的那幾種寫法，後面那一個是看不出檔名的</summary>
    [GeneratedRegex(@"(?:writeFile(?:Sync)?|appendFile(?:Sync)?)\(\s*['""`]([^'""`]+)|open\(\s*r?['""]([^'""]+)['""]\s*,\s*['""][wa]|Path\(\s*r?['""]([^'""]+)['""]\s*\)\s*\.write_(?:text|bytes)|(?:writeFile(?:Sync)?|appendFile(?:Sync)?)\(|\.write_(?:text|bytes)\(")]
    private static partial Regex Scripted();

    /// <summary>Git Bash 的寫法：/d/work、/tmp、~</summary>
    [GeneratedRegex(@"^/([A-Za-z])(?=/|$)")]
    private static partial Regex Drive();

    private static readonly HashSet<string> Nowhere = new(StringComparer.OrdinalIgnoreCase) { "/dev/null", "$null", "NUL", "/dev/stdout", "/dev/stderr", "" };

    /// <summary>指令改到的檔：動到哪個專案、哪個檔看得出來</summary>
    public static List<string> Targets(string command, string folder, bool power)
    {
        var here = folder;
        var found = new List<string>();
        foreach (var step in Shell.Steps(command, folder, power).Where(step => !step.Away))
        {
            here = Rule.First(Full(step.Folder, folder), folder);
            found.AddRange(step.Into.Concat(step.Written).Concat(step.Gone).Where(file => !Nowhere.Contains(file)).Select(file => Full(file, here)));
        }

        found.AddRange(Scripted().Matches(command).Select(match => Full(Rule.First(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, "."), here)));
        return found.Where(file => file.Length > 0).Distinct().ToList();
    }

    /// <summary>轉成完整路徑：看不出值或寫壞的路徑當作沒有</summary>
    public static string Full(string file, string folder) => file.Contains('$') ? "" : Edge.Guard(() =>
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var opened = file == "~" || file.StartsWith("~/", StringComparison.Ordinal) ? home + file[1..] : file;
        if (!OperatingSystem.IsWindows())
        {
            return Path.GetFullPath(Path.Combine(Rule.First(folder, "."), opened));
        }

        var placed = Folder.Under(opened, "/tmp") && opened.StartsWith('/') ? Path.GetTempPath() + opened[4..].TrimStart('/') : opened;
        return Path.GetFullPath(Path.Combine(Rule.First(folder, "."), Drive().Replace(placed, found => found.Groups[1].Value + ":/")));
    }, "");
}
