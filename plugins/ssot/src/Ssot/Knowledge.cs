using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>ssot 用到的位置：外掛資料夾（程式、模型、提示字）和資料資料夾（知識庫、備份、對話的紀錄）</summary>
internal sealed class Place(string plugin, string data)
{
    /// <summary>外掛資料夾</summary>
    public string Plugin { get; } = plugin;

    /// <summary>Claude Code 給這個外掛的資料資料夾（CLAUDE_PLUGIN_DATA）</summary>
    public string Data { get; } = data;

    /// <summary>這一版的東西都放在資料資料夾的 kb/ 底下；資料資料夾裡其他的都是舊版留下的</summary>
    public string Kb => Path.Combine(Data, "kb");

    /// <summary>
    /// 外掛已經移除了：Claude Code 在程式資料夾放了 .orphaned_at，裝著的外掛裡也沒有它（換版時舊版也有 .orphaned_at，但外掛還裝著）。
    /// 移除前就開著的對話還會叫 hook、背景可能還在整理，這時什麼都不寫，免得把刪掉的資料資料夾又建回來
    /// </summary>
    public bool Removed => File.Exists(Path.Combine(Plugin, ".orphaned_at")) & !new Siblings(this).Installed();

    public string Knowledge => Path.Combine(Kb, "knowledge.json");
    public string Lock => Path.Combine(Kb, "knowledge.lock");
    /// <summary>改對話紀錄（kb/sessions/）時拿的鎖：同時有好幾支 hook 在跑（例：一次讀好幾個檔）時，一支做完下一支才讀、才寫</summary>
    public string SessionsLock => Path.Combine(Kb, "sessions.lock");
    public string Backups => Path.Combine(Kb, "backup");
    public string Sessions => Path.Combine(Kb, "sessions");
    public string Jobs => Path.Combine(Kb, "jobs");
    /// <summary>舊版背景整理時的工作資料夾，現在用不到</summary>
    public string FormerWork => Path.Combine(Kb, "work");
    public string Log => Path.Combine(Kb, "ssot.log");
    public string Model => Path.Combine(Plugin, "model");
    public string Text => Path.Combine(Plugin, "text");

    /// <summary>
    /// 從環境變數找位置：資料資料夾是 CLAUDE_PLUGIN_DATA；外掛資料夾是 CLAUDE_PLUGIN_ROOT，沒有就從程式所在的位置往上找有 model/vocab.txt 的那一層。
    /// 少一樣就是 null
    /// </summary>
    public static Place? FromEnvironment()
    {
        var data = Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_DATA") + "";
        var plugin = new[] { Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_ROOT") + "" }
            .Concat(Ancestors(new DirectoryInfo(AppContext.BaseDirectory)))
            .FirstOrDefault(folder => (folder.Length > 0) & File.Exists(Path.Combine(folder, "model", "vocab.txt")), "");
        return Rule.Pick((data.Trim().Length > 0) & (plugin.Length > 0), () => new Place(plugin, data), () => (Place?)null);
    }

    static IEnumerable<string> Ancestors(DirectoryInfo? folder)
    {
        for (; folder != null; folder = folder.Parent)
            yield return folder.FullName;
    }

    /// <summary>寫一行紀錄到 kb/ssot.log（超過 1 MB 先把舊的換成 ssot.log.old）；寫不了就算了</summary>
    public void Write(string what) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Kb);
        Rule.Pick(Edge.Guard(() => new FileInfo(Log).Length, 0L) > 1_000_000, () => File.Move(Log, Log + ".old", true), Rule.Nothing);
        File.AppendAllText(Log, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {what}\n", Encoding.UTF8);
    });
}

/// <summary>
/// 一條知識：編號、專案（這條知識在講的那個專案的名稱；跟每個專案都有關的是空的）、知識名稱、知識目的、內容（每行一條「項目：內容」）、
/// 創建時間、更新時間，和算好的向量（還沒算是空的）
/// </summary>
internal sealed class Item
{
    public int Id { get; set; }
    public string Project { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public List<string> Lines { get; set; } = [];
    public string Created { get; set; } = "";
    public string Updated { get; set; } = "";
    public float[] Vector { get; set; } = [];

    /// <summary>專案的名稱（存的是資料夾路徑時取最後一段）</summary>
    public string ProjectName => Folder.Name(Project);

    /// <summary>知識本身：第一行「知識名稱：知識目的」，下面每行一條內容</summary>
    public string Body => $"{Name}：{Purpose}" + string.Concat(Lines.Select(line => "\n- " + line));

    /// <summary>算向量、算關鍵字用的字：專案名稱加上整條知識</summary>
    public string Searchable => ProjectName + "\n" + Body;

    /// <summary>交給 Claude 和背景 AI 看的完整一條：前面加編號和專案（例：#3（shop）登入：…）；沒有專案的只有編號</summary>
    public string Render() => $"#{Id}{Rule.First(string.Concat(new[] { ProjectName }.Where(name => name.Length > 0).Select(name => $"（{name}）")), " ")}{Body}";

    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["project"] = Project,
        ["name"] = Name,
        ["purpose"] = Purpose,
        ["lines"] = new JsonArray(Lines.Select(line => (JsonNode)line).ToArray()),
        ["created"] = Created,
        ["updated"] = Updated,
        ["vector"] = Convert.ToBase64String(MemoryMarshal.AsBytes(Vector.AsSpan())),
    };

    public static Item FromJson(JsonNode? node) => new()
    {
        Id = Json.Number(node, "id", 0),
        Project = Json.Text(node, "project"),
        Name = Json.Text(node, "name"),
        Purpose = Json.Text(node, "purpose"),
        Lines = Json.List(node, "lines").Select(line => Json.Value(line, "")).ToList(),
        Created = Json.Text(node, "created"),
        Updated = Json.Text(node, "updated"),
        Vector = MemoryMarshal.Cast<byte, float>(Edge.Guard(() => Convert.FromBase64String(Json.Text(node, "vector")), [])).ToArray(),
    };
}

/// <summary>整個知識庫：每個專案的知識都在一起，和下一條要用的編號</summary>
internal sealed class Book
{
    public int Next { get; set; } = 1;
    public List<Item> Items { get; set; } = [];

    public string ToJsonText() => Json.Pretty(new JsonObject
    {
        ["next"] = Next,
        ["items"] = new JsonArray(Items.Select(item => (JsonNode)item.ToJson()).ToArray()),
    });

    /// <summary>解開知識庫的字；不是 JSON 是 null</summary>
    public static Book? FromJsonText(string text) => new[] { Json.Parse(text) }.Where(node => node is JsonObject)
        .Select(node => new Book { Next = Json.Number(node, "next", 1), Items = Json.List(node, "items").Select(Item.FromJson).ToList() })
        .FirstOrDefault();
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
}

/// <summary>知識庫檔案的讀寫：讀的時候不鎖；寫的時候拿到鎖、先備份、寫到暫存檔再換上去，讀的人只會讀到舊的或新的一整份</summary>
internal static class Store
{
    const int BackupsKept = 7;

    /// <summary>讀整個知識庫：還沒有是空的；檔案壞了（不是 JSON）、一直讀不到是 null</summary>
    public static Book? Read(Place place) => Rule.Pick(File.Exists(place.Knowledge),
        () => new[] { Edge.Until(() => Edge.Guard(() => File.ReadAllText(place.Knowledge, Encoding.UTF8), (string?)null), 40, 50) }
            .Where(text => text != null).Select(text => Book.FromJsonText(text!)).FirstOrDefault(),
        () => new Book());

    /// <summary>讀整個知識庫，讀不到就當成空的（只用來查，不拿來寫回去）</summary>
    public static Book ReadOrEmpty(Place place) => new[] { Read(place) }.Where(book => book != null).Select(book => book!).FirstOrDefault(new Book());

    /// <summary>拿著知識庫的鎖做一件事（同時只有一支程式在改知識庫）；拿不到就等，最多等兩分鐘，還拿不到就照樣做</summary>
    public static T Locked<T>(Place place, Func<T> work) => Held(place, place.Lock, 1200, 100, work);

    /// <summary>
    /// 鎖檔怎麼開：同時只有一支拿得到，而且鎖著的時候資料夾刪得掉（移除外掛時 Claude Code 要刪資料資料夾）。
    /// Windows 要寫「允許刪除」才刪得掉，而且照樣只有一支開得起來；Linux 鎖著的檔本來就刪得掉，
    /// 而且那邊只有「不分享」才是獨占的鎖，寫成別的會變成大家都拿得到
    /// </summary>
    public static FileShare LockShare => new Dictionary<bool, FileShare> { [true] = FileShare.Delete, [false] = FileShare.None }[OperatingSystem.IsWindows()];

    /// <summary>拿著一個鎖檔做一件事；拿不到就等，最多試 times 次、每次等 pause 毫秒，還拿不到就照樣做</summary>
    public static T Held<T>(Place place, string lockFile, int times, int pause, Func<T> work)
    {
        Directory.CreateDirectory(place.Kb);
        using var held = Edge.Until(() => Edge.Guard(() => new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, LockShare), (FileStream?)null), times, pause);
        return work();
    }

    /// <summary>寫回整個知識庫（要在 Locked 裡呼叫）：今天還沒備份就先備份，只留最近 7 天</summary>
    public static void Write(Place place, Book book)
    {
        Directory.CreateDirectory(place.Backups);
        var today = Path.Combine(place.Backups, $"knowledge-{DateTimeOffset.Now:yyyy-MM-dd}.json");
        Rule.Pick(File.Exists(place.Knowledge) & !File.Exists(today), () => File.Copy(place.Knowledge, today), Rule.Nothing);
        foreach (var old in Directory.GetFiles(place.Backups, "knowledge-*.json").OrderDescending().Skip(BackupsKept))
            File.Delete(old);
        var temporary = place.Knowledge + ".tmp";
        File.WriteAllText(temporary, book.ToJsonText(), new UTF8Encoding(false));
        // Windows 上有人正在讀的檔換不掉：等一下再換
        Edge.Until(() => Edge.Guard(() => File.Move(temporary, place.Knowledge, true)), 100, 50);
    }

    /// <summary>現在的時間，寫進創建時間、更新時間的格式</summary>
    public static string Now() => DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
}

/// <summary>一段對話的紀錄（kb/sessions/&lt;對話編號&gt;.json）：開在哪個資料夾、上一次碰到的專案、使用者最後一句話、給過哪幾條知識（編號 → 給的時候的更新時間）</summary>
internal sealed class Session
{
    public string Project { get; set; } = "";
    /// <summary>這段對話上一次讀改的檔在哪個專案（還不知道是空的）</summary>
    public string Working { get; set; } = "";
    public string Prompt { get; set; } = "";
    public Dictionary<int, string> Given { get; set; } = [];

    public static string PathOf(Place place, string id) => Path.Combine(place.Sessions, SafeName(id) + ".json");

    /// <summary>讀一段對話的紀錄；沒有、讀不到就是新的</summary>
    public static Session Read(Place place, string id)
    {
        var node = Json.Parse(Edge.Guard(() => File.ReadAllText(PathOf(place, id), Encoding.UTF8), ""));
        return new Session
        {
            Project = Json.Text(node, "project"),
            Working = Json.Text(node, "working"),
            Prompt = Json.Text(node, "prompt"),
            Given = Json.Pairs(Json.Field(node, "given")).ToDictionary(pair => Edge.Guard(() => int.Parse(pair.Key), 0), pair => Json.Value(pair.Value, "")),
        };
    }

    public void Write(Place place, string id)
    {
        Directory.CreateDirectory(place.Sessions);
        var given = new JsonObject();
        foreach (var (item, updated) in Given)
            given[item.ToString()] = updated;
        File.WriteAllText(PathOf(place, id), Json.Line(new JsonObject { ["project"] = Project, ["working"] = Working, ["prompt"] = Prompt, ["given"] = given }), new UTF8Encoding(false));
    }

    /// <summary>對話編號拿來當檔名：只留英文字母、數字、- 和 _</summary>
    public static string SafeName(string id) => new(id.Where(c => char.IsAsciiLetterOrDigit(c) | (c == '-') | (c == '_')).ToArray());
}

/// <summary>一段對話的整理進度（kb/jobs/&lt;對話編號&gt;.json）：對話檔在哪、對話開在哪個資料夾、整理到對話檔的第幾個 byte、同一個地方連續失敗幾次</summary>
internal sealed class Job
{
    public string Transcript { get; set; } = "";
    public string Project { get; set; } = "";
    public long Offset { get; set; }
    public int Failures { get; set; }

    public static string PathOf(Place place, string id) => Path.Combine(place.Jobs, Session.SafeName(id) + ".json");

    /// <summary>讀整理進度；沒有、讀不到就是 null</summary>
    public static Job? Read(Place place, string id) =>
        new[] { Json.Parse(Edge.Guard(() => File.ReadAllText(PathOf(place, id), Encoding.UTF8), "")) }
            .Where(node => node is JsonObject)
            .Select(node => new Job
            {
                Transcript = Json.Text(node, "transcript"),
                Project = Json.Text(node, "project"),
                Offset = Json.Long(node, "offset", 0),
                Failures = Json.Number(node, "failures", 0),
            })
            .FirstOrDefault();

    public void Write(Place place, string id)
    {
        Directory.CreateDirectory(place.Jobs);
        var temporary = PathOf(place, id) + ".tmp";
        File.WriteAllText(temporary, Json.Line(new JsonObject { ["transcript"] = Transcript, ["project"] = Project, ["offset"] = Offset, ["failures"] = Failures }), new UTF8Encoding(false));
        File.Move(temporary, PathOf(place, id), true);
    }
}
