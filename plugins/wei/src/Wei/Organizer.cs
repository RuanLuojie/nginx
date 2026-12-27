using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// 整理知識：把一段對話交給背景 AI，它交回使用者定下的每一件事、最近的是哪一格、跟那一格的關係；
/// 程式先檢查每一筆對不對，再照關係開一格、換掉那一格的答案、或不動；不合的帶原因再問一次
/// </summary>
internal sealed class Organizer
{
    /// <summary>同一塊連續失敗幾次就跳過</summary>
    const int Tries = 3;

    /// <summary>一格的字有這幾成寫在 PLAN 或規則的同一行，就是已經寫過的</summary>
    const double Copied = 0.8;

    /// <summary>交給背景 AI 看的 PLAN 和規則：一句話最多幾行、關鍵字分至少幾分</summary>
    const int Lines = 3;
    const double Related = 0.3;

    enum Outcome { Done, Split, Failed, Removed }

    /// <summary>一塊整理完之後要做的事：切小再問、往前、停下等下次、跳過這一塊</summary>
    enum Next { Split, Advance, Wait, Skip, Stop }

    readonly Place place;
    readonly Tuning tuning;
    readonly Func<Bert> bert;
    readonly Func<string, Answer> ask;
    /// <summary>這一筆跟最近那一格的關係，各要怎麼改</summary>
    readonly Dictionary<string, Func<Book, Told, Change>> relations;
    /// <summary>這一塊對話要給背景 AI 看的格</summary>
    HashSet<int> near = [];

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
        relations = new() { ["same"] = Same, ["instead"] = Instead, ["beside"] = Beside };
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
        using var held = Edge.Guard(() => new FileStream(Path.Combine(place.Jobs, Talk.SafeName(sessionId) + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, Store.LockShare), (FileStream?)null);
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

    /// <summary>整理一塊對話：問背景 AI、照它交的改；有被擋下的，帶原因再問一次，第二次還不合的就不改（記下來）</summary>
    Outcome Organize(string folder, List<Turn> chunk)
    {
        var book = Store.ReadOrEmpty(place);
        var known = Search.Names(book.Items).Concat(book.Plans.Select(plan => Folder.Name(plan.Project))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var heard = new Heard(place, folder, known, chunk);
        return Rule.Pick(heard.Sentences.Count == 0, () => Outcome.Done, () => Organize(book, heard, known));
    }

    Outcome Organize(Book book, Heard heard, List<string> known)
    {
        var projects = known.Concat(heard.Sentences.Select(said => said.Project)).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        near = Nearby(book, heard);
        var question = $"## 專案\n{string.Join("、", projects)}\n\n## PLAN 和規則已經有的\n{Rule.First(string.Join("\n", Planned(book, heard)), "（沒有相近的）")}";
        var answer = ask($"{question}\n\n## 現有的格\n{Known()}\n\n## 這一段對話\n{heard.Text}");
        return Rule.Pick(Gone, () => Outcome.Removed, () => Rule.Pick(answer.Cells != null, () =>
        {
            var rejected = Apply(answer.Cells!, heard.Sentences, projects);
            var retry = Rule.Pick(rejected.Count > 0, () => ask("上一次交來的這幾筆沒有寫進去：\n" + string.Join("\n", rejected.Select(entry => $"- {Json.Line(entry.Cell)}\n  原因：{entry.Why}")) +
                $"\n\n照原因修正後，只重交這幾筆；不需要的就不交。\n\n{question}\n\n## 現在的格\n{Known()}\n\n## 這一段對話\n{heard.Text}"), () => new Answer([], false, ""));
            Rule.Pick(Gone, Rule.Nothing, () => Rule.Pick(retry.Cells != null, () =>
            {
                foreach (var (cell, why) in Apply(retry.Cells!, heard.Sentences, projects))
                    place.Write($"沒有寫進去：{Json.Line(cell)}；{why}");
            }, () => place.Write("重問失敗：" + retry.Why)));
            return Rule.Pick(Gone, () => Outcome.Removed, () => Outcome.Done);
        }, () =>
        {
            place.Write("整理失敗：" + answer.Why);
            return Rule.Pick(answer.TooLong, () => Outcome.Split, () => Outcome.Failed);
        }));
    }

    /// <summary>跟這一塊對話相近的格：拿使用者的每一句、和 Claude 在它之前說的（使用者只回「可以」時，事情在 Claude 說的裡面）去找，各拿最像的幾格</summary>
    HashSet<int> Nearby(Book book, Heard heard)
    {
        var keywords = Search.Of(book.Items, tuning);
        return Rule.Pick(book.Items.Count <= tuning.Give, () => book.Items.ToList(), () => Spoken(heard)
                .SelectMany(text => Search.Rank(book.Items, keywords, book.Items, text, bert().Embed(tuning.Prefix + text, tuning.QueryLength), tuning).Take(tuning.Give).Select(scored => scored.Item)).ToList())
            .Select(item => item.Id).ToHashSet();
    }

    static List<string> Spoken(Heard heard) => heard.Sentences.SelectMany(said => new[] { said.Text, said.Before }).Where(text => text.Length > 0).Distinct().ToList();

    /// <summary>PLAN 和規則裡跟這一塊對話相近的行</summary>
    List<string> Planned(Book book, Heard heard)
    {
        var lines = Written(book);
        var keywords = new Keywords(lines, tuning);
        return Spoken(heard).SelectMany(text =>
            {
                var terms = keywords.Terms(text);
                return Enumerable.Range(0, lines.Count).Select(at => (Line: lines[at], Score: keywords.Score(at, terms))).Where(found => found.Score >= Related).OrderByDescending(found => found.Score).Take(Lines);
            })
            .Select(found => found.Line).Distinct().ToList();
    }

    /// <summary>PLAN 的每一行（前面加專案和功能名稱）、wei 規則的每一行</summary>
    List<string> Written(Book book) =>
        book.Plans.SelectMany(plan => plan.Lines.Select(line => $"- {Folder.Name(plan.Project)}／{plan.Name}：{line.Trim().TrimStart('-').Trim()}"))
            .Concat(new Rules(place).Files.SelectMany(file => Disk.Read(file).Split('\n')).Select(line => line.Trim()).Where(line => line.Length > 0).Select(line => "- 規則：" + line.TrimStart('*', '-', ' ')))
            .ToList();

    string Known() => Rule.First(string.Join("\n", Store.ReadOrEmpty(place).Items.Where(item => near.Contains(item.Id)).Select(item => item.Render())), "（還沒有）");

    /// <summary>照背景 AI 交的一筆一筆改知識庫（拿著知識庫的鎖）；回被擋下的和原因。資料檔壞了讀不出來就整份不改，全部算被擋下</summary>
    /// <param name="cells">背景 AI 交的</param>
    /// <param name="sentences">這一塊對話裡使用者講的每一句</param>
    /// <param name="projects">可以寫的專案名稱</param>
    public List<(JsonNode Cell, string Why)> Apply(JsonArray cells, IReadOnlyList<Said> sentences, IReadOnlyList<string> projects) => Store.Locked(place, () =>
    {
        var book = Store.Read(place);
        return Rule.Pick(book != null, () =>
        {
            var written = new Lazy<Keywords>(() => new Keywords(Written(book!), tuning));
            var changes = cells.OfType<JsonObject>().Select(cell => (Cell: (JsonNode)cell, Change: Put(book!, cell, sentences, projects, written))).ToList();
            Rule.Pick(changes.Any(entry => entry.Change.Changed), () => Store.Write(place, book!), Rule.Nothing);
            return changes.Where(entry => entry.Change.Why.Length > 0).Select(entry => (entry.Cell, entry.Change.Why)).ToList();
        }, () => cells.Select(cell => (cell!, "資料檔讀不出來，這次不改")).ToList());
    });

    /// <summary>檢查過的一筆：最近那一格、專案、名稱、答案、使用者什麼時候講的、PLAN 和規則已經寫的</summary>
    sealed record Told(Item? Near, string Project, string Name, string Answer, string At, Lazy<Keywords> Written)
    {
        public string Body => $"{Name}：{Answer}";
    }

    Change Put(Book book, JsonObject cell, IReadOnlyList<Said> sentences, IReadOnlyList<string> projects, Lazy<Keywords> written)
    {
        var (number, closest, relation, project) = (Json.Number(cell, "said", 0), Json.Number(cell, "near", 0), Json.Text(cell, "is"), Json.Text(cell, "project").Trim());
        var said = sentences.FirstOrDefault(sentence => sentence.Number == number);
        var found = book.Items.FirstOrDefault(item => item.Id == closest);
        var named = projects.FirstOrDefault(name => string.Equals(name, project, StringComparison.OrdinalIgnoreCase), "");
        var told = new Told(found, named, Line(Json.Text(cell, "name")), Line(Json.Text(cell, "answer")),
            Store.Stamp(Store.Time(Rule.Or(said, new Said(0, "", "", "", "")).At, DateTimeOffset.Now)), written);
        var why = Change.Reason(
            (() => said == null, () => $"said 要寫使用者第幾句講的（1 到 {sentences.Count}）"),
            (() => !relations.ContainsKey(relation), () => "is 只能是 same、instead、beside"),
            (() => (found == null) & (relation != "beside"), () => $"沒有 #{closest} 這一格"),
            (() => project.Length > named.Length, () => $"project 只能是「專案」那一段列的名稱，每個專案都要照做的寫空字串"));
        return Rule.Pick(why.Length > 0, () => new Change(false, why), () => relations[relation](book, told));
    }

    /// <summary>同一件事、答案一樣：這個專案已經照著它做就不動；原本只有別的專案有的，這個專案也有了</summary>
    Change Same(Book book, Told told) => Set(book, told with { Name = told.Near!.Name, Answer = told.Near.Answer });

    /// <summary>同一件事、答案換了：換掉舊的；沒有答案是這件事不用再管，拿掉那一格</summary>
    Change Instead(Book book, Told told)
    {
        var kept = told with { Name = told.Near!.Name };
        return Rule.Pick(told.Answer.Length == 0, () => new Change(Mine(book, kept).Count(item => book.Items.Remove(item)) > 0, ""),
            () => Rule.Pick(Long(kept).Length > 0, () => new Change(false, Long(kept)), () => Set(book, kept)));
    }

    /// <summary>另一件事：開新的一格；PLAN、規則已經寫了的不開；同名、跟別的格很像的要先比對</summary>
    Change Beside(Book book, Told told)
    {
        var vector = new Lazy<float[]>(() => bert().Embed(told.Body, tuning.ItemLength));
        var seen = book.Items.Where(item => Shown(item, told.Project)).ToList();
        var twin = new Lazy<Item?>(() => seen.Where(item => (item.Id != Rule.Or(told.Near, new Item()).Id) & (Bert.Dot(item.Vector, vector.Value) >= tuning.Near)).MaxBy(item => Bert.Dot(item.Vector, vector.Value)));
        var same = seen.FirstOrDefault(item => Alike(item.Name, told.Name));
        return Rule.Pick((told.Answer.Length == 0) | (told.Written.Value.Written(told.Body) >= Copied), () => new Change(false, ""), () =>
        {
            var why = Change.Reason(
                (() => told.Name.Length == 0, () => "beside 一定要給 name"),
                (() => Search.Named(told.Name, told.Project), () => $"name 不寫專案名稱「{told.Project}」，專案寫在 project；拿掉之後再看一次有沒有這一格"),
                (() => Long(told).Length > 0, () => Long(told)),
                (() => same != null, () => $"已經有同名的 #{Look(same!)}：是同一件事就用 same 或 instead，不是就換一個分得出來的名稱"),
                (() => twin.Value != null, () => $"跟 #{Look(twin.Value!)} 很像：是同一件事就用 same 或 instead；確定是不同的事，near 寫 {twin.Value!.Id}、is 寫 beside 再交一次"));
            return Rule.Pick(why.Length > 0, () => new Change(false, why), () => Set(book, told));
        });
    }

    /// <summary>重問時背景 AI 要看得到這一格；交回編號</summary>
    int Look(Item item)
    {
        near.Add(item.Id);
        return item.Id;
    }

    /// <summary>太長的原因；不長是空的</summary>
    string Long(Told told) => Rule.Pick(told.Body.Length > tuning.Cell, () => $"name 加 answer 最多 {tuning.Cell} 個字，現在 {told.Body.Length} 個：只寫現在要照做的那一個答案；講了兩件事就分成兩格", () => "");

    /// <summary>做這個專案時拿得到這一格：這個專案的、每個專案都要照做的；要寫的是每個專案都要照做的，就全部都算</summary>
    static bool Shown(Item item, string project) => (project.Length == 0) | (item.Project.Length == 0) | string.Equals(item.Project, project, StringComparison.OrdinalIgnoreCase);

    static List<Item> Mine(Book book, Told told) => book.Items.Where(item => Alike(item.Name, told.Name) & Shown(item, told.Project)).ToList();

    /// <summary>
    /// 寫這個專案這件事的答案：有這一格就換掉，沒有就開一格；比那一格早講的不寫（舊對話比較晚整理時，不蓋掉後來定的）。
    /// 每個專案的答案都一樣了，就合成一格
    /// </summary>
    Change Set(Book book, Told told)
    {
        var mine = Mine(book, told);
        var newer = mine.Any(item => Store.Time(item.Updated, DateTimeOffset.MinValue) > Store.Time(told.At, DateTimeOffset.MaxValue));
        var already = (mine.Count == 1) & mine.Any(item => (item.Answer == told.Answer) & ((item.Project.Length == 0) | (told.Project.Length > 0)));
        return Rule.Pick(newer | already, () => new Change(false, ""), () =>
        {
            var rest = book.Items.Where(item => Alike(item.Name, told.Name)).Except(mine).ToList();
            var agreed = (rest.Count > 0) & rest.All(item => Alike(item.Answer, told.Answer));
            var old = mine.Concat(rest.Where(_ => agreed)).FirstOrDefault();
            var gone = mine.Concat(rest.Where(_ => agreed)).ToHashSet();
            var shared = agreed | mine.Any(item => item.Project.Length == 0);
            var cell = new Item
            {
                Id = Rule.Pick(old != null, () => old!.Id, () => book.Next++), Project = Rule.Pick(shared, () => "", () => told.Project), Name = told.Name, Answer = told.Answer,
                Created = Rule.Or(old, new Item { Created = told.At }).Created, Updated = told.At,
            };
            cell.Vector = bert().Embed(cell.Body, tuning.ItemLength);
            book.Items.RemoveAll(gone.Contains);
            book.Items.Add(cell);
            return new Change(true, "");
        });
    }

    /// <summary>兩段字一樣：不分大小寫，不看空白和標點</summary>
    static bool Alike(string a, string b) => Bare(a) == Bare(b);

    static string Bare(string text) => string.Concat(text.ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>寫成一行：換行、連續的空白變成一個空白</summary>
    static string Line(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
