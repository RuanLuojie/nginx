using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>wei 用到的位置：外掛資料夾（程式、規則、模型、給 Claude 的字）、資料資料夾（這台電腦跑起來的紀錄）、資料檔（PLAN 和知識）</summary>
internal sealed class Place
{
    readonly Lazy<JsonNode?> texts, running;

    /// <param name="plugin">外掛資料夾</param>
    /// <param name="data">Claude Code 給這個外掛的資料資料夾（CLAUDE_PLUGIN_DATA）</param>
    public Place(string plugin, string data)
    {
        Plugin = plugin;
        Data = data;
        texts = new(() => Disk.Json(Path.Combine(plugin, "text", "wei.json")));
        running = new(() => Disk.Json(Path.Combine(plugin, "text", "running.json")));
    }

    public string Plugin { get; }

    public string Data { get; }

    /// <summary>給 Claude 的字和資料夾名字（text/wei.json）</summary>
    public JsonNode? Texts => texts.Value;

    /// <summary>同市集的外掛互相看有沒有啟動、要告訴使用者的字（text/running.json）</summary>
    public JsonNode? Running => running.Value;

    /// <summary>text/wei.json 裡的一段字</summary>
    public string Say(string name) => Json.Text(Texts, name);

    /// <summary>資料資料夾裡的一格，名字寫在 text/wei.json</summary>
    public string In(string name) => Path.Combine(Data, Say(name));

    /// <summary>Claude Code 的設定資料夾（資料資料夾是它底下的 plugins/data/&lt;外掛&gt;-&lt;市集&gt;）</summary>
    public string Config => Path.GetFullPath(Path.Combine(Data, "..", "..", ".."));

    /// <summary>放資料檔的資料夾：在外掛的資料資料夾外面，一般移除外掛時 Claude Code 不會刪它</summary>
    public string Home => Path.Combine(Config, "wei");

    /// <summary>資料檔：每個專案的 PLAN 和知識都在這一個檔</summary>
    public string Book => Path.Combine(Home, "data.json");

    /// <summary>改資料檔時拿的鎖，用完就不見</summary>
    public string Lock => Path.Combine(Home, "data.lock");

    /// <summary>改對話紀錄（talks/）時拿的鎖：同時有好幾支 hook 在跑（例：一次讀好幾個檔）時，一支做完下一支才讀、才寫</summary>
    public string TalksLock => Path.Combine(Data, "talks.lock");

    public string Talks => Path.Combine(Data, "talks");
    public string Jobs => Path.Combine(Data, "jobs");
    public string Log => Path.Combine(Data, "wei.log");
    public string Model => Path.Combine(Plugin, "model");
    public string Text => Path.Combine(Plugin, "text");

    /// <summary>
    /// 外掛已經移除了：Claude Code 在程式資料夾放了 .orphaned_at，裝著的外掛裡也沒有它（換版時舊版也有 .orphaned_at，但外掛還裝著）。
    /// 移除前就開著的對話還會叫 hook、背景可能還在整理，這時什麼都不寫，免得把刪掉的資料資料夾又建回來
    /// </summary>
    public bool Removed => File.Exists(Path.Combine(Plugin, ".orphaned_at")) & !new Siblings(this).Installed();

    /// <summary>
    /// 從環境變數找位置：資料資料夾是 CLAUDE_PLUGIN_DATA；外掛資料夾是 CLAUDE_PLUGIN_ROOT，沒有就從程式所在的位置往上找有 model/vocab.txt 的那一層。
    /// 少一樣就是 null
    /// </summary>
    public static Place? FromEnvironment() => At(Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_DATA") + "");

    /// <summary>資料資料夾由參數給的位置（使用者移除外掛時跑的指令拿不到環境變數）</summary>
    public static Place? At(string data)
    {
        var plugin = new[] { Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_ROOT") + "" }
            .Concat(Folder.Up(AppContext.BaseDirectory))
            .FirstOrDefault(folder => (folder.Length > 0) & File.Exists(Path.Combine(folder, "model", "vocab.txt")), "");
        return Rule.Pick((data.Trim().Length > 0) & (plugin.Length > 0), () => new Place(plugin, data), () => (Place?)null);
    }

    /// <summary>寫一行紀錄（超過 1 MB 先把舊的換成 wei.log.old）；寫不了就算了</summary>
    public void Write(string what) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Data);
        Rule.Pick(Edge.Guard(() => new FileInfo(Log).Length, 0L) > 1_000_000, () => File.Move(Log, Log + ".old", true), Rule.Nothing);
        File.AppendAllText(Log, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {what}\n", Encoding.UTF8);
    });
}

/// <summary>資料夾路徑的比較：Windows 不分大小寫；結尾的斜線不算</summary>
internal static class Folder
{
    static readonly Dictionary<bool, StringComparison> Comparison = new() { [true] = StringComparison.OrdinalIgnoreCase, [false] = StringComparison.Ordinal };

    public static string Trimmed(string path) => path.TrimEnd('\\', '/');

    public static bool Same(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), Comparison[OperatingSystem.IsWindows()]);

    /// <summary>路徑的每一段（\ 和 / 都算分隔，空的不算）</summary>
    public static string[] Parts(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>path 在 folder 底下（folder 是空的就不算）</summary>
    public static bool Under(string path, string folder) =>
        (Trimmed(folder).Length > 0) & Parts(path).Take(Parts(folder).Length).SequenceEqual(Parts(folder), StringComparer.FromComparison(Comparison[OperatingSystem.IsWindows()]));

    /// <summary>路徑最後一段（\ 和 / 都算分隔）</summary>
    public static string Name(string path)
    {
        var trimmed = Trimmed(path);
        return trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    /// <summary>比對用的寫法：正斜線、小寫</summary>
    public static string Key(string path) => path.Replace('\\', '/').ToLowerInvariant();

    /// <summary>folder 自己和往上的每一層，近的在前</summary>
    public static IEnumerable<string> Up(string folder)
    {
        for (var at = Edge.Guard(() => new DirectoryInfo(folder), (DirectoryInfo?)null); at != null; at = at.Parent)
            yield return Trimmed(at.FullName) + new Dictionary<bool, string> { [true] = Path.DirectorySeparatorChar + "", [false] = "" }[at.Parent == null];
    }
}

/// <summary>檔案的讀寫：讀不到就是空的，寫不進去就算了（交回有沒有寫成）</summary>
internal static class Disk
{
    static readonly UTF8Encoding Plain = new(false);

    public static string Read(string path) => Edge.Guard(() => File.ReadAllText(path, Encoding.UTF8), "");

    public static JsonNode? Json(string path) => Wei.Json.Parse(Read(path));

    public static bool Write(string path, string text) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Plain);
    });

    public static bool Delete(string path) => Edge.Guard(() => File.Delete(path));

    public static void DeleteFolder(string path) => Edge.Guard(() => Directory.Delete(path, true));

    /// <summary>資料夾裡符合的檔，照名字排；沒有這個資料夾就是空的</summary>
    public static string[] Files(string folder, string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern).Order(StringComparer.Ordinal).ToArray(), []);

    /// <summary>資料夾裡的每一個資料夾，照名字排</summary>
    public static string[] Folders(string folder) => Edge.Guard(() => Directory.GetDirectories(folder).Order(StringComparer.Ordinal).ToArray(), []);

    /// <summary>最後改的時間；沒有這個檔是很久以前（1601 年）</summary>
    public static DateTime Changed(string path) => Edge.Guard(() => File.GetLastWriteTimeUtc(path), DateTime.MinValue);

    /// <summary>早於 limit 的檔刪掉</summary>
    public static void Sweep(string folder, string pattern, DateTime limit)
    {
        foreach (var file in Files(folder, pattern).Where(file => Changed(file) < limit))
            Delete(file);
    }
}
