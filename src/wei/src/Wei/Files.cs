using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>檔裡的一樣東西：哪個檔、哪一種、叫什麼、看什麼、值；Text 是它自己的原文，看得出這一輪有沒有動到它</summary>
internal sealed record Fact(string File, string Kind, string Name, string Look, string Value, string Text = "")
{
    /// <summary>有就是這個字：條件成立才寫上去的值</summary>
    public static string Yes(bool holds, string word = "是") => holds ? word : "";
}

/// <summary>專案裡的檔：找出要看的檔、記下它們的樣子；一個檔看路徑、設定、畫面拆成一筆一筆</summary>
internal static partial class Files
{
    /// <summary>不看的資料夾：套件、電腦產生的、試做用的</summary>
    static readonly HashSet<string> Skipped = ["node_modules", "bin", "obj", "out", ".git", ".project-backup", ".claude", "run", "data", "research", "lib", "packages"];
    static readonly HashSet<string> Watched = [".cs", ".sql", ".cshtml", ".json", ".js", ".md", ".yml", ".yaml", ".sh", ".ps1", ".bat", ".csproj", ".props", ".config", ".env", ".txt", ".pem", ".key", ".html", ".css", ".xaml"];
    /// <summary>要跟別的檔一起看的：整份內容都記下來；其他的只記大小和時間，看得出變過沒有</summary>
    static readonly HashSet<string> Whole = [".cs", ".sql", ".cshtml"];
    /// <summary>不建置、不是畫面的：裡面的網址不是拿來下載的</summary>
    static readonly HashSet<string> Quiet = [".cs", ".sql", ".md"];
    static readonly HashSet<string> Declared = ["deploy", "plugins", "keys"];
    const long Largest = 2_000_000;

    /// <summary>比對公開資料夾路徑：分兩格的專案照公開那格認層次</summary>
    [GeneratedRegex("^public/(.+)$")]
    private static partial Regex Open();

    /// <summary>比對不看的路徑：略過隱藏和產出的檔</summary>
    [GeneratedRegex(@"^\.|^out/")]
    private static partial Regex Outside();

    /// <summary>比對程式路徑：分辨是不是程式碼</summary>
    [GeneratedRegex(@"^(src|tools)/")]
    private static partial Regex Program();

    /// <summary>比對測試檔：測試程式另外看待</summary>
    [GeneratedRegex(@"(^|/)tests?/|Tests?\.cs$|\.test\.[jt]s$", RegexOptions.IgnoreCase)]
    private static partial Regex Test();

    /// <summary>比對中文字：找出含中文的內容</summary>
    [GeneratedRegex(@"[\u4e00-\u9fff]")]
    private static partial Regex Chinese();

    /// <summary>比對私鑰內容：擋下把私鑰寫進專案</summary>
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----\s*[A-Za-z0-9+/=]{20,}")]
    private static partial Regex Key();

    /// <summary>比對連到網路拿的東西：套件、字型、圖要放在專案裡</summary>
    [GeneratedRegex("""<(?:script|img|source)\b[^>]*\bsrc\s*=\s*["'](?:https?:)?//[^"'\s>]+|<link\b(?=[^>]*\brel\s*=\s*["'][^"']*(?:stylesheet|icon|preload))[^>]*\bhref\s*=\s*["'](?:https?:)?//[^"'\s>]+|@@?import\s+(?:url\()?["']?(?:https?:)?//[^"'\s)]+|\burl\(\s*["']?(?:https?:)?//[^"'\s)]+|\bcurl\b[^\n|]*\s(?:-[a-zA-Z]*[oO]\b|--output)[^\n]*https?://\S+|\bcurl\b[^\n]*https?://\S+[^\n|]*\s(?:-[a-zA-Z]*[oO]\b|--output)|\bwget\b[^\n]*https?://\S+|\b(?:Invoke-WebRequest|iwr)\b[^\n]*-OutFile\b""", RegexOptions.IgnoreCase)]
    private static partial Regex Online();

    /// <summary>比對還沒做好的字：畫面上的每一樣都要能用</summary>
    [GeneratedRegex("coming soon|開發中", RegexOptions.IgnoreCase)]
    private static partial Regex Unmade();

    /// <summary>比對畫面檔：分辨使用者看不看得到裡面的字</summary>
    [GeneratedRegex(@"\.(cshtml|html|xaml)$")]
    private static partial Regex Screen();

    /// <summary>比對工具資料夾：工具腳本另外看待</summary>
    [GeneratedRegex("(^|/)tools/")]
    private static partial Regex Tool();

    /// <summary>比對設定檔：找出 appsettings 做檢查</summary>
    [GeneratedRegex(@"(^|/)appsettings[^/]*\.json$")]
    private static partial Regex Settings();

    /// <summary>比對畫面的 model 宣告：查畫面吃哪個型別</summary>
    [GeneratedRegex(@"^@model\s+(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex Model();

    /// <summary>比對清單型別：剝出裡面的元素型別</summary>
    [GeneratedRegex(@"^[\w.]*(?:List|IReadOnlyList|IEnumerable|Found)<(.+)>\??$")]
    private static partial Regex Many();

    /// <summary>比對可直接用的型別：畫面用這些不算違規</summary>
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

    /// <summary>讀檔並統一換行：比對不受系統換行影響</summary>
    static string Text(string path) => Disk.Read(path).Replace("\0", "").ReplaceLineEndings("\n");

    /// <summary>現在的樣子：檔名（從專案資料夾算起、用 / 隔開）→ 內容，或大小和時間</summary>
    public static Dictionary<string, string> Seen(Place place, string project) => Walk(place, new DirectoryInfo(project), true).AsParallel()
        .ToDictionary(file => Path.GetRelativePath(project, file.FullName).Replace('\\', '/'),
            file => Whole.Contains(file.Extension) ? Text(file.FullName) : $"{file.Length} {file.LastWriteTimeUtc.Ticks}");

    /// <summary>拆出要比對的事實：整個專案一起看，才知道一支被幾處呼叫</summary>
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
            .. wanted.SelectMany(group => group).SelectMany(file => Facts(file, Whole.Contains(Path.GetExtension(file)) ? files[file] : project.Length > 0 ? Text(Path.Combine(project, file)) : "")),
        ];
    }

    /// <summary>比對資料庫函式呼叫：找出程式也在用的函式</summary>
    [GeneratedRegex(@"\b[a-z_]\w*\.[a-z_]\w*(?=\s*\()")]
    private static partial Regex Function();

    /// <summary>程式裡提到的「主題.名字(」：程式也在叫的資料庫函式</summary>
    static IEnumerable<string> Called(string text) => Function().Matches(text).Select(found => found.Value);

    /// <summary>拆出要比對的事實：整個專案一起看，才知道一支被幾處呼叫</summary>
    static List<Fact> Facts(string file, string text)
    {
        var facts = new List<Fact>();
        var name = Folder.Name(file);
        void Put(bool holds, string kind, string look, string value, string at = "")
        {
            if (holds)
            {
                facts.Add(new Fact(file, kind, file, look, value, at));
            }
        }

        var inner = Open().Match(file).Groups[1].Value;
        Put(inner.Contains('/') & !Outside().IsMatch(inner), "public 的檔", "在哪一格", inner);
        Put((inner.Length > 0) & !inner.Contains('/') & !inner.StartsWith('.'), "public 根目錄的檔", "檔名", inner);
        Put(Program().IsMatch(inner) & Test().IsMatch(inner), "檔", "測試放在程式裡", "是");
        Put(true, "檔", "名字有中文", Fact.Yes(Chinese().IsMatch(file)));
        Put(true, "檔", "有私鑰", Fact.Yes(Key().IsMatch(text)));
        Put(!Quiet.Contains(Path.GetExtension(file)), "檔", "連到網路拿", Online().Match(text).Value);
        Put(Screen().IsMatch(file), "畫面", "寫著還沒做好", Unmade().Match(text).Value);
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
