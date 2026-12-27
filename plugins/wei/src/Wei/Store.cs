using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// 知識庫的一格，放一件事的一個答案：編號、專案（專案的名稱；每個專案都要照做的是空的）、名稱（在做什麼、要定的是哪一樣）、答案、
/// 建立時間、更新時間（使用者講那句話的時間），和算好的向量（還沒算是空的）
/// </summary>
internal sealed class Item
{
    public int Id { get; set; }
    public string Project { get; set; } = "";
    public string Name { get; set; } = "";
    public string Answer { get; set; } = "";
    public string Created { get; set; } = "";
    public string Updated { get; set; } = "";
    public float[] Vector { get; set; } = [];

    /// <summary>一格的字：名稱和答案；算向量、算關鍵字也用它</summary>
    public string Body => $"{Name}：{Answer}";

    /// <summary>交給 Claude 和背景 AI 看的一行：前面加編號和專案（例：#3（shop）寄包裹：用哪一家：郵局）；每個專案都要照做的只有編號</summary>
    public string Render() => $"#{Id}{Rule.First(string.Concat(new[] { Project }.Where(name => name.Length > 0).Select(name => $"（{name}）")), " ")}{Body}";

    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["project"] = Project,
        ["name"] = Name,
        ["answer"] = Answer,
        ["created"] = Created,
        ["updated"] = Updated,
        ["vector"] = Convert.ToBase64String(MemoryMarshal.AsBytes(Vector.AsSpan())),
    };

    public static Item FromJson(JsonNode? node) => new()
    {
        Id = Json.Number(node, "id", 0),
        Project = Json.Text(node, "project"),
        Name = Json.Text(node, "name"),
        Answer = Json.Text(node, "answer"),
        Created = Json.Text(node, "created"),
        Updated = Json.Text(node, "updated"),
        Vector = MemoryMarshal.Cast<byte, float>(Edge.Guard(() => Convert.FromBase64String(Json.Text(node, "vector")), [])).ToArray(),
    };
}

/// <summary>
/// PLAN 裡的一個功能：專案（專案資料夾的路徑）、功能名稱、目的、內容（原本區塊裡 - 開頭的那幾行，照原樣）、
/// 確定時間（使用者看過、回過的時間；還沒定是空的）、建立時間、更新時間
/// </summary>
internal sealed class Plan
{
    public string Project { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public List<string> Lines { get; set; } = [];
    public string Confirmed { get; set; } = "";
    public string Created { get; set; } = "";
    public string Updated { get; set; } = "";

    /// <summary>第一行：功能名稱：目的</summary>
    public string Head => $"{Name}：{Purpose}";

    /// <summary>整塊：第一行，下面是內容</summary>
    public string Block => string.Join("\n", Lines.Prepend(Head));

    public JsonObject ToJson() => new()
    {
        ["project"] = Project,
        ["name"] = Name,
        ["purpose"] = Purpose,
        ["lines"] = new JsonArray(Lines.Select(line => (JsonNode)line).ToArray()),
        ["confirmed"] = Confirmed,
        ["created"] = Created,
        ["updated"] = Updated,
    };

    public static Plan FromJson(JsonNode? node) => new()
    {
        Project = Json.Text(node, "project"),
        Name = Json.Text(node, "name"),
        Purpose = Json.Text(node, "purpose"),
        Lines = Json.Texts(node, "lines"),
        Confirmed = Json.Text(node, "confirmed"),
        Created = Json.Text(node, "created"),
        Updated = Json.Text(node, "updated"),
    };
}

/// <summary>整個資料檔：每個專案的 PLAN、每一條知識，和下一條知識要用的編號</summary>
internal sealed class Book
{
    public List<Plan> Plans { get; set; } = [];
    public int Next { get; set; } = 1;
    public List<Item> Items { get; set; } = [];

    public string ToJsonText() => Json.Pretty(new JsonObject
    {
        ["plans"] = new JsonArray(Plans.Select(plan => (JsonNode)plan.ToJson()).ToArray()),
        ["next"] = Next,
        ["items"] = new JsonArray(Items.Select(item => (JsonNode)item.ToJson()).ToArray()),
    });

    /// <summary>解開資料檔的字；不是 JSON 是 null</summary>
    public static Book? FromJsonText(string text) => new[] { Json.Parse(text) }.Where(node => node is JsonObject)
        .Select(node => new Book
        {
            Plans = Json.List(node, "plans").Select(Plan.FromJson).ToList(),
            Next = Json.Number(node, "next", 1),
            Items = Json.List(node, "items").Select(Item.FromJson).ToList(),
        })
        .FirstOrDefault();
}

/// <summary>資料檔的讀寫：讀的時候不鎖；寫的時候拿到鎖、寫到暫存檔再換上去，讀的人只會讀到舊的或新的一整份</summary>
internal static class Store
{
    /// <summary>讀整個資料檔：還沒有是空的；檔案壞了（不是 JSON）、一直讀不到是 null</summary>
    public static Book? Read(Place place) => Rule.Pick(File.Exists(place.Book),
        () => new[] { Edge.Until(() => Edge.Guard(() => File.ReadAllText(place.Book, Encoding.UTF8), (string?)null), 40, 50) }
            .Where(text => text != null).Select(text => Book.FromJsonText(text!)).FirstOrDefault(),
        () => new Book());

    /// <summary>讀整個資料檔，讀不到就當成空的（只用來查，不拿來寫回去）</summary>
    public static Book ReadOrEmpty(Place place) => Rule.Or(Read(place), new Book());

    /// <summary>拿著資料檔的鎖做一件事（同時只有一支程式在改）；拿不到就等，最多等兩分鐘，還拿不到就照樣做</summary>
    public static T Locked<T>(Place place, Func<T> work) => Held(place.Lock, 1200, 100, work);

    /// <summary>
    /// 鎖檔怎麼開：同時只有一支拿得到，而且鎖著的時候資料夾刪得掉（移除外掛時 Claude Code 要刪資料資料夾）。
    /// Windows 要寫「允許刪除」才刪得掉，而且照樣只有一支開得起來；Linux 鎖著的檔本來就刪得掉，
    /// 而且那邊只有「不分享」才是獨占的鎖，寫成別的會變成大家都拿得到
    /// </summary>
    public static FileShare LockShare => new Dictionary<bool, FileShare> { [true] = FileShare.Delete, [false] = FileShare.None }[OperatingSystem.IsWindows()];

    /// <summary>拿著一個鎖檔做一件事，做完鎖檔就不見；拿不到就等，最多試 times 次、每次等 pause 毫秒，還拿不到就照樣做</summary>
    public static T Held<T>(string lockFile, int times, int pause, Func<T> work)
    {
        Edge.Guard(() => Directory.CreateDirectory(Path.GetDirectoryName(lockFile)!));
        using var held = Edge.Until(() => Edge.Guard(() => new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, LockShare, 1, FileOptions.DeleteOnClose), (FileStream?)null), times, pause);
        return work();
    }

    /// <summary>寫回整個資料檔（要在 Locked 裡呼叫）；交回有沒有寫成</summary>
    public static bool Write(Place place, Book book)
    {
        Directory.CreateDirectory(place.Home);
        var temporary = place.Book + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
        {
            stream.Write(Encoding.UTF8.GetBytes(book.ToJsonText()));
            stream.Flush(true);
        }
        // Windows 上有人正在讀的檔換不掉：等一下再換
        return Edge.Until(() => Edge.Guard(() => File.Move(temporary, place.Book, true)), 100, 50);
    }

    /// <summary>
    /// 改資料檔的一件事：拿著鎖讀出來、交給 work 改、有改才寫回去。資料檔壞了讀不出來、寫不進去都不改，交回原因
    /// </summary>
    public static Change Change(Place place, Func<Book, Change> work) => Locked(place, () =>
    {
        var book = Read(place);
        var change = Rule.Pick(book != null, () => work(book!), () => new Change(false, "資料檔讀不出來，這次不改：" + place.Book));
        var written = Rule.Pick(change.Changed, () => Write(place, book!), () => true);
        return Rule.Pick(written, () => change, () => new Change(false, "資料檔寫不進去，這次沒改到：" + place.Book));
    });

    /// <summary>現在的時間，寫進建立時間、更新時間的格式</summary>
    public static string Now() => Stamp(DateTimeOffset.Now);

    /// <summary>資料檔記時間的寫法：這台電腦的時間，帶時差</summary>
    public static string Stamp(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");

    /// <summary>讀記下來的時間；讀不出來是 fallback</summary>
    public static DateTimeOffset Time(string text, DateTimeOffset fallback) => Edge.Guard(() => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture), fallback);
}

/// <summary>改一項的結果：有沒有改到資料檔、被擋下的原因（空字串是沒被擋）</summary>
internal sealed record Change(bool Changed, string Why)
{
    /// <summary>照順序檢查，第一個不合的就是擋下的原因；都合就是空字串</summary>
    public static string Reason(params (Func<bool> Fails, Func<string> Why)[] checks) =>
        checks.Where(check => check.Fails()).Select(check => check.Why()).FirstOrDefault("");

    /// <summary>照順序第一個成立的那一格；最後一格要寫一定成立的</summary>
    public static T Table<T>(params (bool When, Func<T> Then)[] rows) => rows.First(row => row.When).Then();
}

/// <summary>一段對話的整理進度（jobs/&lt;對話編號&gt;.json）：對話檔在哪、對話開在哪個資料夾、整理到對話檔的第幾個 byte、同一個地方連續失敗幾次</summary>
internal sealed class Job
{
    public string Transcript { get; set; } = "";
    public string Project { get; set; } = "";
    public long Offset { get; set; }
    public int Failures { get; set; }

    public static string PathOf(Place place, string id) => Path.Combine(place.Jobs, Talk.SafeName(id) + ".json");

    /// <summary>讀整理進度；沒有、讀不到就是 null</summary>
    public static Job? Read(Place place, string id) =>
        new[] { Disk.Json(PathOf(place, id)) }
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
