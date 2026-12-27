namespace Wei;

/// <summary>PLAN 的功能怎麼查、怎麼改；內容改了，確定時間就清空</summary>
internal static class Plans
{
    /// <summary>一個專案的每一個功能，照建立的先後</summary>
    public static List<Plan> Of(Book book, string project) => book.Plans.Where(plan => Folder.Same(plan.Project, project)).ToList();

    public static Plan? Find(Book book, string project, string name) => Of(book, project).FirstOrDefault(plan => string.Equals(plan.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>一行的字，不管開頭的「- 」和頭尾空白</summary>
    public static string Bare(string line) => line.Trim().TrimStart('-').Trim();

    /// <summary>Claude 交來的內容變成一行一行：每行以 - 開頭，本來就縮排的照留，空行不要</summary>
    static List<string> Lines(IEnumerable<string> given) => given.SelectMany(text => text.Split('\n')).Select(line => line.TrimEnd()).Where(line => Bare(line).Length > 0)
        .Select(line => Rule.Pick(line.TrimStart().StartsWith('-'), () => line, () => "- " + line.TrimStart())).ToList();

    static string One(string text) => string.Join(" ", text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    /// <summary>新增一個功能：名稱、目的、至少一行內容；同一個專案裡名稱不重複</summary>
    public static Change Add(Book book, string project, string name, string purpose, IEnumerable<string> given)
    {
        var lines = Lines(given);
        var plan = new Plan { Project = project, Name = One(name), Purpose = One(purpose), Lines = lines, Created = Store.Now() };
        var why = Change.Reason(
            (() => (plan.Name.Length == 0) | (plan.Purpose.Length == 0), () => "要有功能名稱（name）和目的（purpose）"),
            (() => lines.Count == 0, () => "要有至少一行內容（lines）"),
            (() => Find(book, project, plan.Name) != null, () => $"這個專案已經有「{plan.Name}」：要改它就用 plan_edit。現在的內容：\n\n{Find(book, project, plan.Name)!.Block}"));
        return Rule.Pick(why.Length > 0, () => new Change(false, why), () =>
        {
            plan.Updated = plan.Created;
            book.Plans.Add(plan);
            return new Change(true, "");
        });
    }

    /// <summary>
    /// 改一個功能：照抄原本那一行來刪、來改，再加行，名稱、目的要改也一起改；要刪、要改的那一行已經不是那個字（例：別段對話剛改過）就整個不改。
    /// 改完跟原本一樣就不算改，確定時間照留
    /// </summary>
    public static Change Edit(Book book, string project, string name, string renamed, string purpose, IEnumerable<string> add, IReadOnlyList<(string From, string To)> change, IEnumerable<string> delete)
    {
        var plan = Find(book, project, name);
        var lines = new List<string>(Rule.Or(plan, new Plan()).Lines);
        int At(string text) => lines.FindIndex(line => Bare(line) == Bare(text));
        var gone = delete.Select(line => (From: line, To: "")).Concat(change).ToList();
        var missing = new List<string>();
        foreach (var (from, to) in gone)
            Rule.Pick(At(from) >= 0, () =>
            {
                var at = At(from);
                lines.RemoveAt(at);
                lines.InsertRange(at, Lines([to]));
            }, () => missing.Add(from));
        lines.AddRange(Lines(add).Where(line => At(line) < 0));
        var wanted = Rule.First(One(renamed), Rule.Or(plan, new Plan()).Name);
        var why = Change.Reason(
            (() => plan == null, () => $"這個專案沒有「{name}」：用 plan_list 看有哪些功能，新的用 plan_save"),
            (() => missing.Count > 0, () => $"「{missing[0]}」不是那個字了，這次沒改。現在的內容：\n\n{plan!.Block}"),
            (() => lines.Count == 0, () => "改完就沒有內容了：整個功能不要了就用 plan_remove"),
            (() => (Find(book, project, wanted) != null) & (Find(book, project, wanted) != plan), () => $"這個專案已經有「{wanted}」，名稱不能重複"));
        return Rule.Pick(why.Length > 0, () => new Change(false, why), () =>
        {
            var before = plan!.Block;
            (plan.Name, plan.Purpose, plan.Lines) = (wanted, Rule.First(One(purpose), plan.Purpose), lines);
            var changed = plan.Block != before;
            (plan.Confirmed, plan.Updated) = Rule.Pick(changed, () => ("", Store.Now()), () => (plan.Confirmed, plan.Updated));
            return new Change(changed, "");
        });
    }

    public static Change Remove(Book book, string project, string name)
    {
        var plan = Find(book, project, name);
        return Rule.Pick(plan == null, () => new Change(false, $"這個專案沒有「{name}」"), () => new Change(book.Plans.Remove(plan!), ""));
    }

    /// <summary>定下來：寫上確定時間；存進去之後又被改過的（更新時間不一樣）不算</summary>
    public static Change Confirm(Book book, string project, string name, string updated)
    {
        var settled = new[] { Find(book, project, name) }.Where(plan => plan != null).Where(plan => plan!.Updated == updated).ToList();
        foreach (var plan in settled)
            plan!.Confirmed = Store.Now();
        return new Change(settled.Count > 0, "");
    }

    /// <summary>
    /// 把每個專案的 PLAN 寫回那個專案的 PLAN.md（分兩格的放 private）：檔裡本來就有同名功能的那一塊換掉，別的照留，沒有的接在後面；
    /// 交回寫不回去的專案（例：資料夾不在了）
    /// </summary>
    public static List<string> WriteBack(Place place, Book book) => book.Plans.GroupBy(plan => Folder.Key(plan.Project)).Where(group =>
    {
        var project = group.First().Project;
        var inside = Path.Combine(project, place.Say("private_dir"));
        var folder = new[] { inside }.Where(_ => Directory.Exists(Path.Combine(project, place.Say("public_dir"))) | Path.Exists(Path.Combine(inside, ".git"))).Where(Directory.Exists).FirstOrDefault(project);
        var file = Path.Combine(folder, place.Say("plan_file"));
        var plans = group.ToDictionary(plan => plan.Name);
        var kept = Disk.Read(file).Replace("\r\n", "\n").Trim().Split("\n\n", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(block => !plans.ContainsKey(block.Split('\n')[0].Split('：')[0]));
        return !Rule.Pick(Directory.Exists(folder), () => Disk.Write(file, string.Join("\n\n", kept.Concat(group.Select(plan => plan.Block))) + "\n"), () => false);
    }).Select(group => group.First().Project).ToList();
}
