using System.Text.Json.Nodes;

namespace Wei;

/// <summary>PLAN 裡的一個功能：把它的每一筆合起來看</summary>
internal sealed class Plan
{
    /// <summary>專案資料夾的路徑；不知道在哪裡的是專案名稱</summary>
    public string Project { get; init; } = "";
    public string Name { get; init; } = "";
    public string Purpose { get; init; } = "";
    public List<string> Lines { get; init; } = [];
    /// <summary>每一筆使用者都同意了</summary>
    public bool Settled { get; init; }
    /// <summary>最後改的那一筆的時間</summary>
    public string Updated { get; init; } = "";

    /// <summary>第一行：功能名稱：目的</summary>
    public string Head => $"{Name}：{Purpose}";

    /// <summary>寫成 JSON：跟對話的紀錄放在一起</summary>
    public JsonObject ToJson() => new()
    {
        ["project"] = Project,
        ["name"] = Name,
        ["purpose"] = Purpose,
        ["lines"] = Json.Array(Lines),
        ["settled"] = Settled,
        ["updated"] = Updated,
    };

    /// <summary>從 JSON 讀回：下一個 hook 接著比</summary>
    public static Plan FromJson(JsonNode? node) => new()
    {
        Project = Json.Text(node, "project"),
        Name = Json.Text(node, "name"),
        Purpose = Json.Text(node, "purpose"),
        Lines = Json.Texts(node, "lines"),
        Settled = Json.Flag(node, "settled"),
        Updated = Json.Text(node, "updated"),
    };
}

/// <summary>查 PLAN 功能：比對時共用的做法</summary>
internal static class Plans
{
    /// <summary>每一個功能：把全部專案的每一筆合成一個一個功能來看</summary>
    public static List<Plan> All(Book book) => Group(book.Rows, book);

    /// <summary>合成功能：每一筆照專案和功能合起來</summary>
    public static List<Plan> Group(IEnumerable<Row> all, Book book) =>
        [.. all.GroupBy(row => (row.Project.ToLowerInvariant(), row.Feature.ToLowerInvariant())).Select(rows => new Plan
        {
            Project = book.Folders.GetValueOrDefault(rows.First().Project, rows.First().Project),
            Name = rows.First().Feature,
            Purpose = rows.First().Aim,
            Lines = [.. rows.Where(row => row.Item != Row.Purpose).Select(row => $"- {row.Item}：{row.Content}")],
            Settled = rows.First().Settled,
            Updated = rows.Max(row => row.Updated)!,
        })];

    /// <summary>一個專案的功能：照建立的先後</summary>
    public static List<Plan> Of(Book book, string project)
    {
        var name = Projects.NameOf(book, project);
        return Group(book.Rows.Where(row => Row.Alike(row.Project, name)), book);
    }

    /// <summary>找一個功能：照名稱，不分大小寫</summary>
    public static Plan? Find(Book book, string project, string name) => Of(book, project).Find(plan => Row.Alike(plan.Name, name.Trim()));

    /// <summary>照名稱拿幾個功能的每一筆：這個專案沒有的，從每個專案都要照做的（共用）找</summary>
    public static List<Row> Pick(Book book, string project, List<string> features)
    {
        var name = Projects.NameOf(book, project);
        return [.. features.SelectMany(feature => new[] { name, Row.Everywhere }.Select(from => book.Rows.Where(row => Row.Alike(row.Project, from) && Row.Alike(row.Feature, feature.Trim())).ToList()).FirstOrDefault(rows => rows.Count > 0) ?? [])];
    }

    /// <summary>一個功能的記法：哪個專案的哪個功能</summary>
    public static string KeyOf(string project, string name) => (Folder.Key(Folder.Trimmed(project)) + "｜" + name).ToLowerInvariant();

    /// <summary>取一行的本文：比對不受項目符號和空白影響</summary>
    public static string Bare(string line) => line.Trim().TrimStart('-').Trim();
}
