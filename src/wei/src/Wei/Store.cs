using System.Globalization;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>PLAN 的一筆：專案、功能、項目名稱、內容</summary>
internal sealed class Row
{
    /// <summary>每個專案都要照做的，專案寫這個</summary>
    public const string Everywhere = "共用";
    /// <summary>功能的目的那一筆，項目名稱寫這個</summary>
    public const string Purpose = "目的";

    public int Id { get; init; }
    public string Project { get; init; } = "";
    public string Feature { get; init; } = "";
    public string Item { get; init; } = "";
    public string Content { get; init; } = "";
    public string Confirmed { get; init; } = "";
    public string Updated { get; init; } = "";
    /// <summary>這一筆的功能的目的</summary>
    public string Aim { get; init; } = "";
    /// <summary>這一筆的功能，每一筆使用者都同意了</summary>
    public bool Settled { get; init; }

    /// <summary>給 Claude 看的一行：每一種查詢交出的都是這幾欄</summary>
    public string Render() => string.Join("｜", "#" + Id, Project, Feature, Item, Content, Confirmed.Length > 0 ? Minute(Confirmed) : "還沒定", Minute(Updated));

    /// <summary>時間寫到分鐘：這台電腦的時間</summary>
    private static string Minute(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    /// <summary>同一個名稱：不分大小寫</summary>
    public static bool Alike(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>讀回一筆：微服務送來的</summary>
    public static Row FromJson(JsonNode? node) => new()
    {
        Id = Json.Number(node, "id", 0),
        Project = Json.Text(node, "project"),
        Feature = Json.Text(node, "feature"),
        Item = Json.Text(node, "item"),
        Content = Json.Text(node, "content"),
        Confirmed = Json.Text(node, "confirmed_at"),
        Updated = Json.Text(node, "updated_at"),
        Aim = Json.Text(node, "purpose"),
        Settled = Json.Flag(node, "settled"),
    };
}

/// <summary>整份 PLAN：全部的筆，和每個專案的資料夾在哪裡</summary>
internal sealed class Book
{
    public Dictionary<string, string> Folders { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Row> Rows { get; init; } = [];

    /// <summary>讀回整份：服務送來的每一筆</summary>
    public static Book From(JsonArray rows) => new()
    {
        Folders = rows.Where(row => Json.Text(row, "type") == "project").ToDictionary(row => Json.Text(row, "project"), row => Json.Text(row, "folder"), StringComparer.OrdinalIgnoreCase),
        Rows = [.. rows.Where(row => Json.Text(row, "type") == "plan").Select(Row.FromJson)],
    };
}

/// <summary>PLAN 的讀寫：都經過微服務；同一支程式裡讀過就不再問，寫了才重讀</summary>
internal static class Store
{
    /// <summary>讀整份 PLAN：服務關著、開不起來是沒有，這時不查、不擋</summary>
    public static Book? Read(Place place)
    {
        if (place.Kept is null && place.Failed.Length == 0)
        {
            var (done, failed) = place.Link.Ask(new JsonObject { ["ask"] = "rows" });
            place.Failed = failed;
            place.Kept = done is JsonArray rows ? Book.From(rows) : null;
        }

        return place.Kept;
    }

    /// <summary>讀整份 PLAN：服務沒開時當空的，流程不中斷</summary>
    public static Book ReadOrEmpty(Place place) => Read(place) ?? new Book();

    /// <summary>改 PLAN：交回被擋下的原因，沒擋是空的</summary>
    public static string Write(Place place, JsonObject request)
    {
        var (done, failed) = place.Link.Ask(request);
        place.Forget();
        return failed.Length > 0 ? failed : Json.Text(done, "why");
    }

    /// <summary>一次做一件：同一份資料的好幾支 hook 同時跑（例：一次讀好幾個檔）時，一支改完紀錄下一支才讀；上一支做到一半停掉就接著做</summary>
    public static T Held<T>(Place place, Func<T> work)
    {
        using var only = new Turn(place.Installed.Address + "-talks");
        return work();
    }
}
