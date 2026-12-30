using System.Text.Json.Nodes;

namespace Wei;

/// <summary>改之前的樣子：比得出這一輪改了什麼，使用者沒看過的不會當成看過</summary>
internal sealed class Was
{
    public Plan Plan { get; set; } = new();
    public bool Seen { get; set; }

    /// <summary>寫成 JSON：跟對話的紀錄放在一起</summary>
    public JsonObject ToJson()
    {
        var node = Plan.ToJson();
        node["seen"] = Seen;
        return node;
    }

    /// <summary>從 JSON 讀回：下一個 hook 接著比</summary>
    public static Was FromJson(JsonNode? node) => new() { Plan = Plan.FromJson(node), Seen = Json.Flag(node, "seen") };
}

/// <summary>PLAN 面板：知道使用者在這段對話旁邊看不看得到 PLAN 的全文</summary>
internal static class Pane
{
    /// <summary>面板紀錄的位置：一段對話一個檔，不會認成別段對話的面板</summary>
    private static string PathOf(Place place, string id) => Path.Combine(place.In("panes_dir"), Talk.SafeName(id) + ".json");

    /// <summary>面板讀了 PLAN：記下使用者看得到的每一個功能是哪一版</summary>
    public static void Read(Place place, Book book)
    {
        if (Environment.GetEnvironmentVariable("WEI_PANE") is { Length: > 0 } id)
        {
            var shown = Plans.All(book).ToDictionary(plan => Plans.KeyOf(plan.Project, plan.Name), plan => (JsonNode?)plan.Updated);
            Disk.Write(PathOf(place, id), Json.Line(new JsonObject(shown)));
        }
    }

    /// <summary>看得到 PLAN：這段對話開著面板</summary>
    public static bool Shows(Place place, string id) => File.Exists(PathOf(place, id));

    /// <summary>看得到現在這一版：面板停在舊的一版時，改的行照樣要講；拿掉了的，面板上也沒有了才算</summary>
    public static bool Has(Place place, string id, Pending entry) => Disk.Json(PathOf(place, id)) is { } shown && Json.Text(shown, Plans.KeyOf(entry.Project, entry.Name)) == entry.Updated;
}
