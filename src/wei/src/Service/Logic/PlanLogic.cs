using Wei.Service.Models;
using Wei.Service.Store;
using Wei.Service.Encoder;

namespace Wei.Service.Logic;

/// <summary>PLAN 的動作：存、改、拿掉、記下同意、找最像的</summary>
public sealed class PlanLogic(PlanStore store, VectorEncoder encoder)
{
    private const string Purpose = "目的";

    private readonly Lock writing = new();
    private readonly Lock filling = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>等變動：PLAN 變了就完成，開著的面板跟著換</summary>
    public Task Changed => changed.Task;

    /// <summary>現在是哪一份：PLAN 每變一次就換</summary>
    public string Stamp { get; private set; } = Guid.NewGuid().ToString();

    /// <summary>存一個功能：使用者講的需求當下存下來</summary>
    public Answer Save(Request request)
    {
        lock (writing)
        {
            var rows = store.QueryItems(request.project, [request.feature]);
            if (rows.Any(row => row.request == request.id))
            {
                return new Answer("");
            }

            var why = rows.Count > 0 ? $"這個專案已經有「{rows[0].feature}」：要改它就用 plan_edit。現在的內容：\n\n{Show(rows)}"
                : !request.add.Exists(cell => cell.item.Trim() == Purpose) ? $"要有一筆的項目名稱是「{Purpose}」：這個功能讓誰得到什麼"
                : request.add.Count < 2 ? "除了目的，至少要有一筆要做成什麼"
                : "";
            if (why.Length > 0)
            {
                return new Answer(why);
            }

            var folder = request.folder.Length == 0 || store.QueryItems(request.project).Exists(row => row.type == "project")
                ? Array.Empty<plan>()
                : [new plan { type = "project", project = request.project, folder = request.folder, request = request.id }];
            return Write([.. folder, .. request.add.Select(cell => New(request, request.feature, cell))], []);
        }
    }

    /// <summary>改一個功能：要改的那一筆已經被別段對話改過，就整個不改並告知</summary>
    public Answer Edit(Request request)
    {
        lock (writing)
        {
            var rows = store.QueryItems(request.project, [request.feature]);
            var name = request.rename.Trim().Length > 0 ? request.rename.Trim() : request.feature.Trim();
            if (rows.Any(row => row.request == request.id) || (request.again && store.QueryItems(request.project, [name]).Exists(row => row.request == request.id)))
            {
                return new Answer("");
            }

            if (rows.Count == 0)
            {
                return new Answer($"這個專案沒有「{request.feature}」：用 search 看有哪些功能，新的用 plan_save");
            }

            vw_plan? Kept(Cell cell) => rows.Find(row => string.Equals(row.item, cell.item.Trim(), StringComparison.OrdinalIgnoreCase));
            var add = request.add.Where(cell => Kept(cell)?.content != cell.content.Trim()).ToList();
            var moved = request.change.Where(cell => Kept(cell)?.content != cell.from.Trim())
                .Concat(request.delete.Where(cell => Kept(cell)?.content != cell.content.Trim()))
                .Concat(add.Where(cell => Kept(cell) is not null))
                .FirstOrDefault();
            var gone = request.delete.Select(cell => Kept(cell)?.id ?? 0).ToHashSet();
            var left = rows.Where(row => !gone.Contains(row.id!.Value)).ToList();
            var why = moved is not null ? $"「{moved.item}」不是那個字了，這次沒改。現在的內容：\n\n{Show(rows)}"
                : rows.Exists(row => row.item == Purpose && gone.Contains(row.id!.Value)) ? "目的那一筆不能拿掉：要換就用 change"
                : left.TrueForAll(row => row.item == Purpose) && add.TrueForAll(cell => cell.item.Trim() == Purpose) ? "改完就沒有內容了：整個功能不要了就用 plan_remove"
                : !string.Equals(name, rows[0].feature, StringComparison.OrdinalIgnoreCase) && store.QueryItems(request.project, [name]).Count > 0 ? $"這個專案已經有「{name}」，名稱不能重複"
                : "";
            if (why.Length > 0)
            {
                return new Answer(why);
            }

            var edited = left.Select(Stored).ToList();
            foreach (var row in edited)
            {
                row.feature = name;
                row.content = request.change.Find(cell => string.Equals(row.item, cell.item.Trim(), StringComparison.OrdinalIgnoreCase))?.content ?? row.content;
            }

            foreach (var row in edited.Where(row => row.item == Purpose && gone.Count > 0))
            {
                (row.confirmed_at, row.updated_at) = (null, DateTime.UtcNow);
            }

            edited.ForEach(row => row.request = request.id);
            return Write([.. edited, .. add.Select(cell => New(request, name, cell))], gone);
        }
    }

    /// <summary>拿掉一個功能：使用者說不要的，一筆都不留</summary>
    public Answer Remove(Request request)
    {
        lock (writing)
        {
            var rows = store.QueryItems(request.project, [request.feature]);
            return rows.Count > 0 || request.again ? Write([], [.. rows.Select(row => row.id!.Value)]) : new Answer($"這個專案沒有「{request.feature}」");
        }
    }

    /// <summary>記下同意：使用者看過的那一版才算，之後又被改過的不算</summary>
    public Answer Agree(Request request)
    {
        lock (writing)
        {
            var rows = store.QueryItems(request.project, [request.feature]);
            if (rows.Count == 0 || rows.Max(row => row.updated_at) != request.updated)
            {
                return new Answer("");
            }

            var waiting = rows.Where(row => row.confirmed_at is null).Select(Stored).ToList();
            waiting.ForEach(row => (row.confirmed_at, row.request) = (DateTime.UtcNow, request.id));
            return Write(waiting, []);
        }
    }

    /// <summary>整批寫進去：接舊版的資料用，算的時候別段對話先等</summary>
    public Answer Take(Func<List<vw_plan>, (List<plan> rows, HashSet<int> gone)> work)
    {
        lock (writing)
        {
            var (rows, gone) = work(store.QueryItems());
            return Write(rows, gone);
        }
    }

    /// <summary>找最像的：拿一句話跟每一筆比，分數由資料庫算</summary>
    public List<Scored> Rank(string? project, string sentence, int limit) => store.QueryRanked(project, sentence, encoder.Encode("query", sentence), limit);

    /// <summary>補向量：還沒有向量的那幾筆算好存回去，之後找得到</summary>
    public void Fill()
    {
        lock (filling)
        {
            foreach (var row in store.QueryItems().Where(row => row.waiting == true))
            {
                var vector = encoder.Encode("document", row.body!);
                lock (writing)
                {
                    if (store.QueryItem(row.id!.Value) is { } now && now.body == row.body)
                    {
                        var filled = Stored(now);
                        filled.vector = new Pgvector.Vector(vector);
                        store.InsertPlanList([filled]);
                    }
                }
            }
        }
    }

    /// <summary>寫進去：先寫再拿掉，成了就叫醒等變動的、補向量</summary>
    private Answer Write(List<plan> rows, HashSet<int> gone)
    {
        var why = store.InsertPlanList(rows);
        if (why.Length > 0)
        {
            return new Answer(why);
        }

        store.DeletePlanList(gone);
        Stamp = Guid.NewGuid().ToString();
        Interlocked.Exchange(ref changed, new(TaskCreationOptions.RunContinuationsAsynchronously)).SetResult();
        _ = Task.Run(Fill);
        return new Answer("");
    }

    /// <summary>新的一筆：把要存的一件事換成表的一列</summary>
    private static plan New(Request request, string feature, Cell cell) => new() { type = "plan", project = request.project, feature = feature, item = cell.item, content = cell.content, request = request.id };

    /// <summary>換成表的一列：改一筆時沒動到的欄位維持原值</summary>
    private static plan Stored(vw_plan row) => new()
    {
        id = row.id!.Value,
        type = row.type!,
        project = row.project!,
        feature = row.feature,
        item = row.item,
        content = row.content,
        request = row.request,
        confirmed_at = row.confirmed_at,
        created_at = row.created_at!.Value,
        updated_at = row.updated_at!.Value,
    };

    /// <summary>一個功能的全文：第一行是名稱和目的，下面一筆一行</summary>
    private static string Show(List<vw_plan> rows) => string.Join("\n", rows.Where(row => row.item != Purpose).Select(row => $"- {row.item}：{row.content}").Prepend($"{rows[0].feature}：{rows[0].purpose}"));
}

/// <summary>一件要存的事：項目名稱、內容、改之前的內容</summary>
public sealed record Cell(string item, string content, string from = "");

/// <summary>一個要求：對話送來要做的事，編號重送時不變</summary>
public sealed record Request
{
    public string ask { get; init; } = "";
    public Guid id { get; init; }
    public bool again { get; init; }
    public string project { get; init; } = "";
    public string folder { get; init; } = "";
    public string feature { get; init; } = "";
    public string rename { get; init; } = "";
    public string sentence { get; init; } = "";
    public int limit { get; init; }
    public string version { get; init; } = "";
    public DateTime? updated { get; init; }
    public List<Cell> add { get; init; } = [];
    public List<Cell> change { get; init; } = [];
    public List<Cell> delete { get; init; } = [];
}

/// <summary>寫入的結果：被擋下的原因，沒擋是空的</summary>
public sealed record Answer(string why);
