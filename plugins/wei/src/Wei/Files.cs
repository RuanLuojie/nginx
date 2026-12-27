using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>專案裡的檔：找出要看的檔、記下它們的樣子；一個檔看路徑、設定、畫面拆成一筆一筆</summary>
internal static partial class Files
{
    /// <summary>不看的資料夾：套件、電腦產生的、試做用的</summary>
    static readonly HashSet<string> Skipped = ["node_modules", "bin", "obj", "out", ".git", ".project-backup", ".claude", "run", "data", "research", "lib", "packages"];
    static readonly HashSet<string> Watched = [".cs", ".sql", ".cshtml", ".json", ".js", ".md", ".yml", ".yaml", ".sh", ".ps1", ".bat", ".csproj", ".props", ".config", ".env", ".txt", ".pem", ".key"];
    /// <summary>要跟別的檔一起看的：整份內容都記下來；其他的只記大小和時間，看得出變過沒有</summary>
    static readonly HashSet<string> Whole = [".cs", ".sql", ".cshtml"];
    static readonly HashSet<string> Declared = ["deploy", "plugins", "keys"];
    const long Largest = 2_000_000;

    [GeneratedRegex("^public/(.+)$")]
    private static partial Regex Open();

    [GeneratedRegex(@"^\.|^out/")]
    private static partial Regex Outside();

    [GeneratedRegex(@"^(src|tools)/")]
    private static partial Regex Program();

    [GeneratedRegex(@"(^|/)tests?/|Tests?\.cs$|\.test\.[jt]s$", RegexOptions.IgnoreCase)]
    private static partial Regex Test();

    [GeneratedRegex(@"[\u4e00-\u9fff]")]
    private static partial Regex Chinese();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----\s*[A-Za-z0-9+/=]{20,}")]
    private static partial Regex Key();

    [GeneratedRegex("(^|/)tools/")]
    private static partial Regex Tool();

    [GeneratedRegex(@"(^|/)appsettings[^/]*\.json$")]
    private static partial Regex Settings();

    [GeneratedRegex(@"^@model\s+(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex Model();

    [GeneratedRegex(@"^[\w.]*(?:List|IReadOnlyList|IEnumerable|Found)<(.+)>\??$")]
    private static partial Regex Many();

    [GeneratedRegex("^(vw_.*|int|string|bool|long|decimal|DateTime)$")]
    private static partial Regex Allowed();

    /// <summary>專案裡要看的每一個檔：裡面又是別的專案的（自己有 git repo）不進去，專案自己的兩格除外</summary>
    static IEnumerable<FileInfo> Walk(Place place, DirectoryInfo folder, bool top)
    {
        var cells = new[] { place.Say("public_dir"), place.Say("private_dir") };
        bool Other(DirectoryInfo inner) => Path.Exists(Path.Combine(inner.FullName, ".git")) | Path.Exists(Path.Combine(inner.FullName, cells[0], ".git"));
        var inside = Edge.Guard(() => folder.GetDirectories(), []).Where(inner => !Skipped.Contains(inner.Name) & (inner.LinkTarget == null)).Where(inner => (top & cells.Contains(inner.Name)) | !Other(inner));
        return Edge.Guard(() => folder.GetFiles(), []).Where(file => Watched.Contains(file.Extension) & (file.Length < Largest)).Concat(inside.SelectMany(inner => Walk(place, inner, false)));
    }

    static string Text(string path) => Disk.Read(path).ReplaceLineEndings("\n");

    /// <summary>現在的樣子：檔名（從專案資料夾算起、用 / 隔開）→ 內容，或大小和時間</summary>
    public static Dictionary<string, string> Seen(Place place, string project) => Walk(place, new DirectoryInfo(project), true).AsParallel()
        .ToDictionary(file => Path.GetRelativePath(project, file.FullName).Replace('\\', '/'),
            file => Rule.Pick(Whole.Contains(file.Extension), () => Text(file.FullName), () => $"{file.Length} {file.LastWriteTimeUtc.Ticks}"));

    /// <summary>要看的那幾個檔拆成一筆一筆；整個專案的內容一起看，才知道一支有幾個地方在叫</summary>
    /// <param name="project">專案資料夾；看動手之前的樣子時是空的：只記大小和時間的檔，那時的內容已經看不到，當成沒寫</param>
    /// <param name="files">每一個檔的樣子</param>
    /// <param name="only">要看哪幾個</param>
    public static List<Fact> Facts(string project, Dictionary<string, string> files, IReadOnlyCollection<string> only)
    {
        Dictionary<string, string> Of(string end) => files.Where(file => file.Key.EndsWith(end, StringComparison.Ordinal)).ToDictionary();
        var wanted = only.Where(files.ContainsKey).ToLookup(file => Path.GetExtension(file));
        var code = Of(".cs");
        var sql = wanted[".sql"].Take(1).Select(_ => new Schemas(Of(".sql"), code.Values.SelectMany(Called).ToHashSet())).ToList();
        var sources = wanted[".cs"].Take(1).Select(_ => new Sources(code, Of(".cshtml"))).ToList();
        return [
            .. sql.SelectMany(all => wanted[".sql"].SelectMany(all.Facts)),
            .. sources.SelectMany(all => wanted[".cs"].SelectMany(all.Facts)),
            .. wanted.SelectMany(group => group).SelectMany(file => Facts(file, Rule.Pick(Whole.Contains(Path.GetExtension(file)), () => files[file], () => Text(Rule.First(Fact.Yes(project.Length > 0, Path.Combine(project, file)), "\0"))))),
        ];
    }

    [GeneratedRegex(@"\b[a-z_]\w*\.[a-z_]\w*(?=\s*\()")]
    private static partial Regex Function();

    /// <summary>程式裡提到的「主題.名字(」：程式也在叫的資料庫函式</summary>
    static IEnumerable<string> Called(string text) => Function().Matches(text).Select(found => found.Value);

    /// <summary>看路徑、設定檔、畫面檔就知道的</summary>
    static List<Fact> Facts(string file, string text)
    {
        var facts = new List<Fact>();
        var name = Folder.Name(file);
        void Put(bool holds, string kind, string look, string value, string at = "") => facts.AddRange(new[] { new Fact("寫檔", file, kind, file, look, value, at) }.Where(_ => holds));

        var inner = Open().Match(file).Groups[1].Value;
        Put(inner.Contains('/') & !Outside().IsMatch(inner), "public 的檔", "在哪一格", inner);
        Put((inner.Length > 0) & !inner.Contains('/') & !inner.StartsWith('.'), "public 根目錄的檔", "檔名", inner);
        Put(Program().IsMatch(inner) & Test().IsMatch(inner), "檔", "測試放在程式裡", "是");
        Put(true, "檔", "名字有中文", Fact.Yes(Chinese().IsMatch(file)));
        Put(true, "檔", "有私鑰", Fact.Yes(Key().IsMatch(text)));
        Put(true, "開了新的檔", "哪一支", file);

        IEnumerable<string> Fields() => Json.Pairs(Edge.Guard(() => JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }), null)).Select(pair => pair.Key);
        Put(name == "product.json", "product.json", "多的欄位", string.Join("、", Fields().Where(field => !Declared.Contains(field))));
        Put(Settings().IsMatch(file) & !Tool().IsMatch(file), "設定檔", "連線以外的項目", string.Join("、", Fields().Where(field => !field.StartsWith("ConnectionString", StringComparison.Ordinal))));

        var page = file.EndsWith(".cshtml", StringComparison.Ordinal);
        Put(page, "寫了畫面", "哪一支", file, text);
        foreach (var model in Model().Matches(text).Where(_ => page).Take(1))
        {
            var type = Many().Replace(model.Groups[1].Value, "$1").TrimEnd('?').Split('.')[^1];
            Put(true, "畫面", "@model", Fact.Yes(!Allowed().IsMatch(type), type), model.Value);
        }
        return facts;
    }

    // ---- git ----

    /// <summary>這幾個檔裡，內容是 git 換的、不是這一輪寫的：有收進 git、現在跟最後一次提交一樣、又不在 since 之後的提交裡（例：切到別的分支、拉別人的）</summary>
    public static HashSet<string> Brought(Place place, string project, IReadOnlyCollection<string> changed, DateTime since)
    {
        var git = new[] { changed }.Where(files => files.Count > 0).Select(_ => Programs.Find("git")).FirstOrDefault("");
        var cells = new[] { "", place.Say("public_dir") + "/", place.Say("private_dir") + "/" }.Where(cell => (git.Length > 0) & Path.Exists(Path.Combine(project, cell, ".git")));
        return cells.SelectMany(cell =>
        {
            var from = "--since=" + since.AddSeconds(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
            var asked = new string[][] { ["ls-files", "-z"], ["diff", "--name-only", "-z", "--relative", "HEAD"], ["log", from, "--format=", "--name-only", "-z", "--relative"] }
                .AsParallel().AsOrdered().Select(arguments => Spawn.Output(git, Path.Combine(project, cell), ["--no-optional-locks", .. arguments]).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(file => cell + file.Trim('\n')).ToHashSet()).ToList();
            return changed.Where(file => asked[0].Contains(file) & !asked[1].Contains(file) & !asked[2].Contains(file));
        }).ToHashSet();
    }
}
