using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Wei.Service.Models;

namespace Wei.Service.Logic;

/// <summary>舊版的 PLAN 接過來：更新之後 PLAN 都在，還開著的舊版對話之後存的也在；舊的檔不動</summary>
public sealed partial class ImportLogic(PlanLogic plans, string folder, Action<Exception> failed)
{
    private const string Everywhere = "共用";
    private const string Purpose = "目的";

    private readonly string old = Earlier.Of(folder);
    private readonly string taken = Path.Combine(folder, "imported.json");

    /// <summary>等舊檔變：舊版的對話又存了東西就再接一次</summary>
    public FileSystemWatcher? Watch()
    {
        if (!Directory.Exists(old))
        {
            return null;
        }

        var watcher = new FileSystemWatcher(old, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, IncludeSubdirectories = false };
        void Again()
        {
            try
            {
                Take();
            }
            catch (Exception e)
            {
                failed(e);
            }
        }

        watcher.Changed += (_, _) => Again();
        watcher.Created += (_, _) => Again();
        watcher.Renamed += (_, _) => Again();
        Full.Start(watcher);
        return watcher;
    }

    /// <summary>接過來：跟上次接的比，多的、改的、拿掉的照做；新版改得比較晚的不動</summary>
    public void Take()
    {
        lock (taken)
        {
            var print = Removal.Print(old);
            if (Read() is not { } found)
            {
                return;
            }

            var now = found with { rows = found.rows.FindAll(row => row.planned) };

            var before = File.Exists(taken) ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(taken))! : new Kept([], []);
            var known = before.rows.ToDictionary(row => row.Key);
            var left = found.rows.Select(row => row.Key).ToHashSet();
            var changed = now.rows.Where(row => !known.TryGetValue(row.Key, out var was) || (was.content, was.confirmed) != (row.content, row.confirmed)).ToList();
            var removed = before.rows.Where(row => !left.Contains(row.Key)).ToList();
            var folders = now.folders.Where(pair => !before.folders.ContainsKey(pair.Key)).ToList();
            if (changed.Count + removed.Count + folders.Count == 0)
            {
                Removal.Remember(folder, print, FileMode.Truncate);
                return;
            }

            var answer = plans.Take(rows =>
            {
                var here = rows.Where(row => row.type == "plan").ToDictionary(row => Old.KeyOf(row.project!, row.feature!, row.item!));
                var projects = rows.Where(row => row.type == "project").Select(row => row.project!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var write = folders.Where(pair => !projects.Contains(pair.Key)).Select(pair => new plan { type = "project", project = pair.Key, folder = pair.Value }).ToList();
                foreach (var row in changed)
                {
                    var stays = here.TryGetValue(row.Key, out var kept);
                    if (stays ? kept!.content == row.content || kept.updated_at <= row.updated : !known.TryGetValue(row.Key, out var was) || was.content != row.content)
                    {
                        write.Add(new plan
                        {
                            id = kept?.id ?? 0,
                            type = "plan",
                            project = row.project,
                            feature = row.feature,
                            item = row.item,
                            content = row.content,
                            confirmed_at = row.confirmed ?? (kept?.content == row.content ? kept?.confirmed_at : null),
                            created_at = row.created,
                            updated_at = row.updated,
                        });
                    }
                }

                return (write, removed.Where(row => here.TryGetValue(row.Key, out var kept) && kept.content == row.content).Select(row => here[row.Key].id!.Value).ToHashSet());
            });
            if (answer.why.Length > 0)
            {
                throw new InvalidDataException("舊的資料接不過來：" + answer.why);
            }

            File.WriteAllText(taken + ".new", JsonSerializer.Serialize(now));
            File.Move(taken + ".new", taken, true);
            Removal.Remember(folder, print, FileMode.Truncate);
        }
    }

    /// <summary>讀舊版資料檔：0.10、0.11 的格式都接得過來，沒寫完的當作沒有</summary>
    private Kept? Read()
    {
        try
        {
            var (rowsPath, itemsPath) = (Path.Combine(old, "rows.json"), Path.Combine(old, "data.json"));
            if (File.Exists(rowsPath))
            {
                var kept = JsonNode.Parse(File.ReadAllText(rowsPath))!;
                var places = kept["folders"]?.AsObject().ToDictionary(pair => Named(pair.Key), pair => pair.Value!.GetValue<string>()) ?? [];
                var listed = (kept["rows"]?.AsArray() ?? []).Select(row => New(Text(row, "type") == "plan",
                    Text(row, "project"), Text(row, "feature"), Text(row, "item"), Text(row, "content"), Text(row, "confirmed_at"), Text(row, "created_at"), Text(row, "updated_at")));
                return Whole(places, listed);
            }

            if (!File.Exists(itemsPath))
            {
                return null;
            }

            var file = JsonNode.Parse(File.ReadAllText(itemsPath))!;
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<Old>();
            foreach (var item in file["items"]?.AsArray() ?? [])
            {
                var name = Text(item, "name").Split('：', 2);
                rows.Add(New(false, Text(item, "project"), name[0], name[^1], Text(item, "answer"), Text(item, "updated"), Text(item, "created"), Text(item, "updated")));
            }

            foreach (var feature in file["plans"]?.AsArray() ?? [])
            {
                var path = Path.TrimEndingDirectorySeparator(Text(feature, "project"));
                var owner = folders.FirstOrDefault(pair => string.Equals(pair.Value, path, StringComparison.OrdinalIgnoreCase)).Key;
                if (owner is null)
                {
                    var parts = path.Split('\\', '/');
                    owner = folders.ContainsKey(parts[^1]) && parts.Length > 1 ? parts[^2] + "/" + parts[^1] : parts[^1];
                    folders[owner] = path;
                }

                var lines = new List<(int indent, string item, string content)> { (0, Purpose, Text(feature, "purpose")) };
                foreach (var line in feature!["lines"]?.AsArray().Select(line => line!.GetValue<string>()) ?? [])
                {
                    var (indent, bare) = (line.Length - line.TrimStart().Length, line.Trim().TrimStart('-').Trim());
                    var part = Part().Match(bare);
                    var above = lines.Skip(1).LastOrDefault(one => one.indent < indent).item;
                    lines.Add((indent, (above is null ? "" : above + "／") + (part.Success ? part.Groups["item"].Value : bare), part.Groups["content"].Value));
                }

                rows.AddRange(lines.GroupBy(line => line.item.Trim(), StringComparer.OrdinalIgnoreCase).Select(same => New(true, owner, Text(feature, "name"), same.Key,
                    string.Join("；", same.Select(line => line.content.Trim()).Where(content => content.Length > 0).Distinct()), Text(feature, "confirmed"), Text(feature, "created"), Text(feature, "updated"))));
            }

            return Whole(folders, rows);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>整理：名稱對齊，同一件事寫了兩筆的留使用者定的、比較新的那一筆</summary>
    private static Kept Whole(Dictionary<string, string> folders, IEnumerable<Old> rows) => new(folders,
        [.. rows.Where(row => row.feature.Length > 0 && row.item.Length > 0).GroupBy(row => row.Key).Select(same => same.OrderByDescending(row => row.planned).ThenByDescending(row => row.updated).First())]);

    /// <summary>一筆舊的：字整理成資料庫存的樣子；只有項目沒有內容的，內容寫同一句</summary>
    private static Old New(bool planned, string project, string feature, string item, string content, string confirmed, string created, string updated)
    {
        var name = Space().Replace(item, " ").Trim();
        var text = Break().Replace(content, " ").Trim();
        var time = Time(updated) ?? DateTime.UnixEpoch;
        return new Old(Named(project), Space().Replace(feature, " ").Trim(), name, text.Length > 0 ? text : name, Time(confirmed), Time(created) ?? time, time) { planned = planned };
    }

    /// <summary>專案名稱：舊版每個專案都要照做的寫 all、空的</summary>
    private static string Named(string project) => project.Trim() is "" or "all" ? Everywhere : Space().Replace(project, " ").Trim();

    /// <summary>讀一格文字：舊資料缺欄位時不出錯</summary>
    private static string Text(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";

    /// <summary>時間：換成資料庫用的；空的、看不懂的是沒有</summary>
    private static DateTime? Time(string text) => DateTimeOffset.TryParse(text, out var time) ? new DateTime(time.UtcTicks / 10 * 10, DateTimeKind.Utc) : null;

    /// <summary>比對連續空白：整理舊內容時壓成一格</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    /// <summary>比對換行和前後空白：整理舊內容時併成一行</summary>
    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex Break();

    /// <summary>比對「名稱：內容」：把舊的一行拆成項目和內容</summary>
    [GeneratedRegex(@"\A(?<item>(?:（[^）]*）|「[^」]*」|『[^』]*』|《[^》]*》|[^：（「『《])+)：(?<content>.*)\z")]
    private static partial Regex Part();
}

/// <summary>舊版的一筆資料：匯入時承接舊格式的欄位</summary>
public sealed record Old(string project, string feature, string item, string content, DateTime? confirmed, DateTime created, DateTime updated)
{
    /// <summary>是 PLAN；舊的知識不接，只拿來認出它還在，之前接進來的就不會被當成拿掉了</summary>
    [JsonIgnore]
    public bool planned { get; init; }

    /// <summary>同一件事：專案、功能、項目名稱一樣，不分大小寫</summary>
    public string Key => KeyOf(project, feature, item);

    /// <summary>合成比對鍵：不分大小寫認出同一筆舊資料</summary>
    public static string KeyOf(string project, string feature, string item) => string.Join("\n", project, feature, item).ToLowerInvariant();
}

/// <summary>接過來的那一份：下次比得出舊版又改了什麼</summary>
public sealed record Kept(Dictionary<string, string> folders, List<Old> rows);
