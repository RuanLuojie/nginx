using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>改一項的結果：有沒有改到知識庫、被擋下的原因（空字串是沒被擋）</summary>
internal sealed record Change(bool Changed, string Why);

/// <summary>
/// 整理知識：把一段對話交給背景 AI，照它交來的清單改知識庫（像改 PLAN 一樣：在對應的知識裡加一行、改一行、刪一行，沒有對應的才新增一條）；
/// 程式先檢查每一項對不對、有沒有重複，不合的帶原因再問一次
/// </summary>
internal sealed class Organizer
{
    /// <summary>同一塊連續失敗幾次就跳過</summary>
    const int Tries = 3;

    enum Outcome { Done, Split, Failed, Removed }

    /// <summary>一塊整理完之後要做的事：切小再問、往前、停下等下次、跳過這一塊</summary>
    enum Next { Split, Advance, Wait, Skip, Stop }

    readonly Place place;
    readonly Tuning tuning;
    readonly Func<Bert> bert;
    readonly Func<string, Answer> ask;
    readonly Dictionary<string, Func<Book, JsonObject, Change>> operations;

    /// <summary>建立整理的工作</summary>
    /// <param name="place">位置</param>
    /// <param name="tuning">參數（新增時跟舊的比多像）</param>
    /// <param name="bert">算向量的模型（用到才載入）</param>
    /// <param name="ask">問背景 AI 的方法</param>
    public Organizer(Place place, Tuning tuning, Func<Bert> bert, Func<string, Answer> ask)
    {
        this.place = place;
        this.tuning = tuning;
        this.bert = bert;
        this.ask = ask;
        operations = new() { ["new"] = New, ["edit"] = Edit, ["remove"] = Remove };
    }

    /// <summary>整理途中外掛被移除：程式資料夾標成移除了，或資料資料夾已經刪掉</summary>
    bool Gone => place.Removed | !Directory.Exists(place.Data);

    /// <summary>一塊對話最多幾個字</summary>
    public int ChunkLimit { get; init; } = 150_000;

    /// <summary>整理一段對話：從上次整理到的地方讀到對話檔最後，一塊一塊整理；同一段對話同時只有一支在整理（拿不到鎖就不做）；
    /// 鎖檔允許被刪，整理途中移除外掛時 Claude Code 才刪得掉資料資料夾</summary>
    /// <param name="sessionId">對話編號</param>
    public void Run(string sessionId)
    {
        Directory.CreateDirectory(place.Jobs);
        using var held = Edge.Guard(() => new FileStream(Path.Combine(place.Jobs, Session.SafeName(sessionId) + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete), (FileStream?)null);
        var job = Rule.Pick(held != null, () => Job.Read(place, sessionId), () => null);
        foreach (var found in new[] { job }.Where(found => found != null))
            Rule.Pick(File.Exists(found!.Transcript), () => Work(sessionId, found), () => File.Delete(Job.PathOf(place, sessionId)));
    }

    void Work(string sessionId, Job job)
    {
        var turns = Transcript.Read(job.Transcript, job.Offset, out var end);
        var queue = new LinkedList<List<Turn>>(Transcript.Chunks(turns, ChunkLimit));
        var waiting = false;
        while ((queue.First != null) & !waiting)
        {
            var chunk = queue.First!.Value;
            queue.RemoveFirst();
            var outcome = Organize(job.Project, chunk);
            var rounds = Transcript.Rounds(chunk);
            var next = new (bool When, Next Next)[]
                {
                    (outcome == Outcome.Removed, Next.Stop),
                    ((outcome == Outcome.Split) & (rounds.Count > 1), Next.Split),
                    (outcome == Outcome.Done, Next.Advance),
                    (job.Failures + 1 < Tries, Next.Wait),
                }
                .Where(rule => rule.When).Select(rule => rule.Next).DefaultIfEmpty(Next.Skip).First();
            new Dictionary<Next, Action>
            {
                // 太長或被擋：從中間的一輪切成兩塊，各自再問
                [Next.Split] = () =>
                {
                    var half = rounds.Count / 2;
                    queue.AddFirst(rounds.Skip(half).SelectMany(round => round).ToList());
                    queue.AddFirst(rounds.Take(half).SelectMany(round => round).ToList());
                },
                [Next.Advance] = () => Advance(sessionId, job, chunk[^1].End),
                // 失敗：這次停在這裡，下次開對話時再補整理
                [Next.Wait] = () =>
                {
                    job.Failures++;
                    job.Write(place, sessionId);
                    waiting = true;
                },
                // 外掛在整理途中被移除：什麼都不寫就結束
                [Next.Stop] = () => waiting = true,
                [Next.Skip] = () =>
                {
                    place.Write($"整理 {sessionId}：同一塊失敗 {Tries} 次，跳過這一塊");
                    Advance(sessionId, job, chunk[^1].End);
                },
            }[next]();
        }
        Rule.Pick(waiting, Rule.Nothing, () => Advance(sessionId, job, Math.Max(job.Offset, end)));
    }

    void Advance(string sessionId, Job job, long offset)
    {
        job.Offset = offset;
        job.Failures = 0;
        job.Write(place, sessionId);
    }

    /// <summary>整理一塊對話：問背景 AI、照清單改；有被擋下的項目，帶原因再問一次，第二次還不合的就不改（記下來）</summary>
    Outcome Organize(string folder, List<Turn> chunk)
    {
        var conversation = Transcript.Render(chunk);
        var answer = ask(Question(folder, conversation));
        return Rule.Pick(Gone, () => Outcome.Removed, () => Rule.Pick(answer.Ops != null, () =>
        {
            var rejected = Apply(answer.Ops!);
            var retry = Rule.Pick(rejected.Count > 0, () => ask(Retry(folder, conversation, rejected)), () => new Answer([], false, ""));
            Rule.Pick(Gone, Rule.Nothing, () => Rule.Pick(retry.Ops != null, () =>
            {
                foreach (var (op, why) in Apply(retry.Ops!))
                    place.Write($"沒有寫進去：{Json.Line(op)}；{why}");
            }, () => place.Write("重問失敗：" + retry.Why)));
            return Rule.Pick(Gone, () => Outcome.Removed, () => Outcome.Done);
        }, () =>
        {
            place.Write("整理失敗：" + answer.Why);
            return Rule.Pick(answer.TooLong, () => Outcome.Split, () => Outcome.Failed);
        }));
    }

    /// <summary>交給背景 AI 的問題：這段對話開在哪個資料夾、現有的每一條知識、這一段對話</summary>
    string Question(string folder, string conversation) =>
        $"## 這段對話開在這個資料夾\n{folder}\n\n## 現有的知識\n{Known()}\n\n## 這一段對話\n{conversation}";

    string Retry(string folder, string conversation, List<(JsonNode Op, string Why)> rejected) =>
        "上一次交來的這幾項沒有寫進去：\n" + string.Join("\n", rejected.Select(entry => $"- {Json.Line(entry.Op)}\n  原因：{entry.Why}")) +
        $"\n\n照原因修正後，只重交這幾項；不需要的就不交。\n\n## 這段對話開在這個資料夾\n{folder}\n\n## 現在的知識\n{Known()}\n\n## 這一段對話\n{conversation}";

    string Known()
    {
        var items = Store.ReadOrEmpty(place).Items;
        return Rule.Pick(items.Count == 0, () => "（還沒有）", () => string.Join("\n\n", items.Select(item => item.Render())));
    }

    /// <summary>照清單改知識庫（拿著知識庫的鎖）；回被擋下的項目和原因。知識庫的檔壞了讀不出來就整份不改，全部算被擋下</summary>
    public List<(JsonNode Op, string Why)> Apply(JsonArray ops) => Store.Locked(place, () =>
    {
        var book = Store.Read(place);
        return Rule.Pick(book != null, () =>
        {
            var changes = ops.OfType<JsonObject>()
                .Select(op => (Op: (JsonNode)op, Change: operations.GetValueOrDefault(Json.Text(op, "op"), (_, _) => new Change(false, "op 只能是 new、edit、remove"))(book!, op)))
                .ToList();
            Rule.Pick(changes.Any(entry => entry.Change.Changed), () => Store.Write(place, book!), Rule.Nothing);
            return changes.Where(entry => entry.Change.Why.Length > 0).Select(entry => (entry.Op, entry.Change.Why)).ToList();
        }, () => ops.Select(op => (op!, "知識庫的檔讀不出來，這次不改")).ToList());
    });

    /// <summary>照順序檢查，第一個不合的就是擋下的原因；都合就是空字串</summary>
    static string Reason(params (Func<bool> Fails, Func<string> Why)[] checks) =>
        checks.Where(check => check.Fails()).Select(check => check.Why()).FirstOrDefault("");

    /// <summary>新增一條：名稱、目的、每一行都要合格式；跟同一個專案的某一條同名、或跟某一條很像，又沒說確定是不同的事，就擋下要它先比對</summary>
    Change New(Book book, JsonObject op)
    {
        var item = new Item { Project = Json.Text(op, "project").Trim(), Name = Json.Text(op, "name").Trim(), Purpose = Json.Text(op, "purpose").Trim(), Lines = Lines(Json.Field(op, "lines")) };
        var distinct = Ids(Json.Field(op, "distinct"));
        var similar = new List<Item>();
        var why = Reason(
            (() => (item.Name.Length == 0) | (item.Purpose.Length == 0), () => "new 一定要給 name 和 purpose"),
            (() => item.Lines.Count == 0, () => "new 一定要給至少一行 lines"),
            (() => Invalid(item.Lines).Length > 0, () => $"「{Invalid(item.Lines)}」不是「項目：內容」的寫法"),
            (() =>
            {
                item.Vector = bert().Embed(item.Searchable, tuning.ItemLength);
                similar = book.Items.Where(old => !distinct.Contains(old.Id)
                    & ((string.Equals(old.Name, item.Name, StringComparison.OrdinalIgnoreCase) & string.Equals(old.ProjectName, item.ProjectName, StringComparison.OrdinalIgnoreCase))
                       | (Bert.Dot(old.Vector, item.Vector) >= tuning.Near))).ToList();
                return similar.Count > 0;
            }, () => $"可能跟 {string.Join("、", similar.Select(old => "#" + old.Id))} 講同一件事（現在的內容在下面的知識裡）：是同一件事就用 edit 改那一條，不要新增；" +
                     $"確定是不同的事，就在這一項加上 \"distinct\": [{string.Join(", ", similar.Select(old => old.Id))}] 再交一次"));
        return Rule.Pick(why.Length > 0, () => new Change(false, why), () =>
        {
            item.Id = book.Next++;
            item.Created = item.Updated = Store.Now();
            book.Items.Add(item);
            return new Change(true, "");
        });
    }

    /// <summary>
    /// 改一條：照清單刪行、改行、加行，專案、名稱和目的要改也一起改；要刪、要改的那一行一定要在原本的內容裡（先刪再改）；
    /// 改完跟原本一樣就不算改（不寫）
    /// </summary>
    Change Edit(Book book, JsonObject op)
    {
        var id = Json.Number(op, "id", 0);
        var item = book.Items.FirstOrDefault(old => old.Id == id);
        var lines = new List<string>(Rule.Or(item, new Item()).Lines);
        var deleted = Lines(Json.Field(op, "delete"));
        var changes = Json.List(op, "change").Select(change => (From: Line(Json.Text(change, "from")), To: Line(Json.Text(change, "to")))).ToList();
        var added = Lines(Json.Field(op, "add"));
        var remaining = new List<string>(lines);
        var why = Reason(
            (() => item == null, () => $"沒有 #{id} 這條知識"),
            (() => deleted.Any(line => !remaining.Remove(line)), () => $"#{id} 沒有「{deleted.First(line => !lines.Contains(line))}」這一行（要照抄原本那一行）"),
            (() => changes.Any(change => !remaining.Contains(change.From)), () => $"#{id} 沒有「{changes.First(change => !remaining.Contains(change.From)).From}」這一行（from 要照抄原本那一行）"),
            (() => Invalid(changes.Select(change => change.To).Concat(added).ToList()).Length > 0, () => $"「{Invalid(changes.Select(change => change.To).Concat(added).ToList())}」不是「項目：內容」的寫法"),
            (() =>
            {
                foreach (var (from, to) in changes)
                    remaining[remaining.IndexOf(from)] = to;
                remaining.AddRange(added.Where(line => !remaining.Contains(line)));
                return remaining.Count == 0;
            }, () => $"改完 #{id} 就沒有內容了：整條不要了就用 remove"));
        return Rule.Pick(why.Length > 0, () => new Change(false, why), () =>
        {
            var updated = new Item
            {
                Id = item!.Id, Project = new[] { Json.Field(op, "project") }.Where(given => given != null).Select(given => Json.Value(given, "").Trim()).FirstOrDefault(item.Project), Name = Rule.First(Json.Text(op, "name").Trim(), item.Name), Purpose = Rule.First(Json.Text(op, "purpose").Trim(), item.Purpose),
                Lines = remaining, Created = item.Created, Updated = Store.Now(), Vector = item.Vector,
            };
            return Rule.Pick((updated.Body == item.Body) & (updated.Project == item.Project), () => new Change(false, ""), () =>
            {
                updated.Vector = bert().Embed(updated.Searchable, tuning.ItemLength);
                book.Items[book.Items.IndexOf(item)] = updated;
                return new Change(true, "");
            });
        });
    }

    static Change Remove(Book book, JsonObject op)
    {
        var id = Json.Number(op, "id", 0);
        var item = book.Items.FirstOrDefault(old => old.Id == id);
        return Rule.Pick(item == null, () => new Change(false, $"沒有 #{id} 這條知識"), () => new Change(book.Items.Remove(item!), ""));
    }

    /// <summary>清單裡的每一行：去掉頭尾空白和開頭的「- 」，空的不要</summary>
    static List<string> Lines(JsonNode? node) => Json.List(node).Select(line => Line(Json.Value(line, ""))).Where(line => line.Length > 0).ToList();

    static string Line(string text) => text.Trim().TrimStart('-', '*', '•', ' ', '\t');

    /// <summary>第一個不是「項目：內容」的行（冒號是全形的，前後都要有字）；都合格是空字串</summary>
    static string Invalid(List<string> lines) => lines.FirstOrDefault(line =>
    {
        var at = line.IndexOf('：');
        return (at <= 0) | (line[(Math.Max(at, 0) + 1)..].Trim().Length == 0);
    }, "");

    static HashSet<int> Ids(JsonNode? node) => Json.List(node).Select(id => Json.Value(id, 0)).ToHashSet();
}
