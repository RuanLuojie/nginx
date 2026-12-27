using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// PLAN 確定了才動工：沒查過這個專案的 PLAN、正在做的功能使用者還沒確定，就不讓 Claude（連同子 AI）改專案裡的檔；
/// 正在做的是哪一個，看最後拿、最後存、最後記下他同意的是哪一個，因為一個檔屬於哪個功能，程式看不出來；這一輪動過工，就不能再改 PLAN；
/// 確定過的功能，只有使用者本人打字開始的那一輪能改。
/// 還沒確定的功能存進去之後，要在回覆裡原文講給使用者看；他本人回了下一句，Claude 看那句話是同意，用 plan_agree 記下來，兩樣都有，程式才寫上確定時間
/// </summary>
internal sealed class Gate(Place place, Checks checks)
{
    static readonly HashSet<string> Changes = ["plan_save", "plan_edit", "plan_remove"];

    /// <summary>在專案的 research/（分兩格的是 private/research/）試技術，不算動工</summary>
    bool Trying(string project, string file) =>
        new[] { project, Path.Combine(project, place.Say("private_dir")) }.Any(folder => Folder.Under(file, Path.Combine(folder, place.Say("trial_dir"))));

    static bool Temporary(string file) => new[] { Path.GetTempPath(), "/tmp" }.Any(folder => Folder.Under(file, folder));

    /// <summary>這個工具會改到哪幾個專案的檔；wei 自己的資料、系統的暫存資料夾、試技術的地方不算</summary>
    public List<string> Touching(Happening happening) => Files(happening)
        .Where(file => !Folder.Under(file, place.Data))
        .Select(file => (File: file, Project: Projects.Of(place, file, happening.Opened)))
        .Where(found => (found.Project.Length > 0) & !Trying(found.Project, found.File) & (Temporary(happening.Opened) | !Temporary(found.File)))
        .Select(found => found.Project).DistinctBy(Folder.Key).ToList();

    static IEnumerable<string> Files(Happening happening) =>
        new[] { happening.Target }.Where(file => happening.Writes & (file.Length > 0)).Select(file => Commands.Full(file, happening.Cwd))
            .Concat(new[] { happening.Command }.Where(_ => happening.Runs).SelectMany(command => Commands.Targets(command, happening.Cwd)));

    string Shown(IEnumerable<string> lines) => string.Join("\n", lines);

    static string Named(IEnumerable<Pending> entries) => string.Join("、", entries.Select(entry => entry.Name));

    // ---- 改檔之前 ----

    /// <summary>Claude 要改檔：交回擋下的原因，不擋是空的。沒送進過訊息的（還沒記到這段對話）不擋</summary>
    public string BeforeFile(Happening happening, Talk talk)
    {
        var misplaced = Rule.Pick(happening.Writes & talk.Started, () => Misplaced(happening), () => "");
        return Rule.Pick((misplaced.Length > 0) | !talk.Started, () => misplaced, () => Touching(happening).Select(project => Unready(talk, project)).FirstOrDefault(why => why.Length > 0, ""));
    }

    /// <summary>
    /// 放錯地方的：專案裡的 PLAN.md（存進資料庫）；分兩格的專案，private 才有的格（例：research）寫進 public，
    /// 或在 public 的 products/&lt;產品&gt;/ 新建那一格不放的東西（那一格只放宣告、說明、去處的資料夾）
    /// </summary>
    string Misplaced(Happening happening)
    {
        var target = Commands.Full(happening.Target, happening.Cwd);
        var project = Projects.Of(place, target, happening.Opened);
        var split = new[] { Projects.SplitOf(place, target) }.Where(found => found != null).Where(found => Folder.Under(target, found!.Public)).FirstOrDefault();
        var parts = new[] { split }.Where(found => found != null).SelectMany(found => Folder.Parts(target).Skip(Folder.Parts(found!.Public).Length)).ToArray();
        string Beside() => Path.Combine([split!.Private, .. parts]);
        return Change.Reason(
            (() => (project.Length > 0) & !Folder.Under(target, place.Data) & string.Equals(Folder.Name(target), place.Say("plan_file"), StringComparison.OrdinalIgnoreCase), () => Reply.Fill(place.Say("plan_file_denied"), ("project", project))),
            (() => parts.Take(1).Any(cell => Json.Texts(place.Texts, "private_cells").Contains(cell)), () => Reply.Fill(place.Say("plan_inside_denied"), ("place", Beside()))),
            (() => Stray(split, parts) & !File.Exists(target), () => Reply.Fill(place.Say("product_cell_denied"), ("place", Beside()))));
    }

    /// <summary>直接放在產品底下的只能是宣告和說明，資料夾只能是去處（deploy/ 底下有的，或這個產品的宣告裡列的）</summary>
    bool Stray(Split? split, string[] parts) => Rule.Pick((parts.Length >= 3) & (parts.FirstOrDefault() == place.Say("products_dir")), () =>
    {
        var declared = Disk.Json(Path.Combine(split!.Public, place.Say("products_dir"), parts[1], place.Say("product_file")));
        var places = Disk.Folders(Path.Combine(split.Public, place.Say("deploy_dir"))).Select(Folder.Name).Concat(Json.Pairs(Json.Field(declared, "deploy")).Select(pair => pair.Key));
        return !Rule.Pick(parts.Length == 3, () => Json.Texts(place.Texts, "product_files"), () => places.ToList()).Contains(parts[2]);
    }, () => false);

    /// <summary>這個專案還不能動工的原因：正在做的功能還沒定（別的功能還沒定不擋）、還沒列過有哪些功能、還沒拿過要做的那個功能的全文</summary>
    string Unready(Talk talk, string project)
    {
        var book = Store.ReadOrEmpty(place);
        var kept = Projects.Kept(book, project);
        var doing = talk.Pending.Where(entry => entry.Waits & Folder.Same(entry.Project, kept) & Talk.Has(talk.Held, kept)).ToList();
        var unsettled = checks.Compare(doing.Select(entry => new Fact("動工", kept, "功能", entry.Name, "確定時間", Rule.Or(Plans.Find(book, kept, entry.Name), new Plan()).Confirmed))).Select(hit => hit.Fact.Name).ToHashSet();
        var waiting = doing.Where(entry => unsettled.Contains(entry.Name)).ToList();
        string Settled() => Reply.Bullets(Plans.Of(book, kept).Where(plan => !waiting.Any(entry => entry.Is(kept, plan.Name)) & (plan.Confirmed.Length > 0)).Select(plan => plan.Head), place.Say("no_files"));
        return Change.Reason(
            (() => waiting.Any(entry => !entry.Answered), () => Reply.Fill(place.Say("plan_waiting_denied"), ("project", project), ("plans", Settled()), ("lines", Shown(waiting.Where(entry => !entry.Answered).SelectMany(entry => entry.Lines))))),
            (() => waiting.Count > 0, () => Reply.Fill(place.Say("plan_unrecorded_denied"), ("project", project), ("name", Named(waiting)), ("plans", Settled()), ("lines", Shown(waiting.SelectMany(entry => entry.Lines))))),
            (() => !Talk.Has(talk.Looked, kept), () => Reply.Fill(place.Say("plan_first_denied"), ("project", project))),
            (() => !Talk.Has(talk.Got, kept) & (Plans.Of(book, kept).Count > 0), () => Reply.Fill(place.Say("plan_get_denied"), ("project", project),
                ("plans", Reply.Bullets(Plans.Of(book, kept).Select(plan => plan.Head), "")))));
    }

    /// <summary>改檔的工具做完了：記下這一輪動過這幾個專案</summary>
    public void AfterFile(Happening happening, Talk talk)
    {
        foreach (var project in Touching(happening))
            Talk.Add(talk.Worked, Projects.Kept(Store.ReadOrEmpty(place), project));
    }

    // ---- 改 PLAN ----

    string ProjectOf(Happening happening) => Projects.Resolve(place, Store.ReadOrEmpty(place), Json.Text(happening.Input, "project"), happening.Opened);

    /// <summary>Claude 要改 PLAN：交回擋下的原因，不擋是空的；不擋的先留下改之前的樣子（同一輪再改，留的還是第一次改之前的）</summary>
    public string BeforePlan(Happening happening, Talk talk)
    {
        var project = ProjectOf(happening);
        var changing = Changes.Contains(happening.Own) & (project.Length > 0);
        var name = Json.Text(happening.Input, "name").Trim();
        // 改之前就確定過的：資料檔裡有確定時間，或這一輪改過、還沒講完的那一份原本有
        var settled = talk.Before.Where(plan => Is(plan, project, name)).Append(Rule.Or(Plans.Find(Store.ReadOrEmpty(place), project, name), new Plan())).Any(plan => plan.Confirmed.Length > 0);
        var why = Rule.Pick(changing, () => Change.Reason(
            (() => talk.Outside & settled, () => Reply.Fill(place.Say("plan_outside_denied"), ("name", name))),
            (() => Talk.Has(talk.Worked, project), () => place.Say("plan_worked_denied")),
            (() => !Talk.Has(talk.Looked, project), () => Reply.Fill(place.Say("plan_first_denied"), ("project", project)))), () => "");
        foreach (var one in new[] { name }.Where(one => changing & (why.Length == 0) & !talk.Before.Any(plan => Is(plan, project, one))))
            talk.Before.Add(Rule.Or(Plans.Find(Store.ReadOrEmpty(place), project, one), new Plan { Project = project, Name = one }));
        return Rule.Pick((happening.Own == "plan_agree") & (project.Length > 0), () => Unagreed(happening, talk, project), () => why);
    }

    /// <summary>Claude 要記下使用者同意了，還不能記的原因：他看過之後內容又被別段對話改過、他本人這一輪沒有回過；不擋是空的</summary>
    string Unagreed(Happening happening, Talk talk, string project)
    {
        var book = Store.ReadOrEmpty(place);
        return Asked(happening, book, project).Where(plan => plan.Confirmed.Length == 0).Select(plan =>
        {
            var entry = Rule.Or(talk.Pending.FirstOrDefault(kept => kept.Waits & kept.Is(project, plan.Name)), new Pending());
            return Change.Reason(
                (() => entry.Shown & (entry.Updated != plan.Updated), () => Reply.Fill(place.Say("plan_agree_moved"), ("name", plan.Name))),
                (() => !entry.Answered, () => Reply.Fill(place.Say("plan_agree_denied"), ("name", plan.Name))));
        }).FirstOrDefault(why => why.Length > 0, "");
    }

    /// <summary>工具的 names 寫的功能，資料檔裡有的那幾個</summary>
    static List<Plan> Asked(Happening happening, Book book, string project) =>
        Json.Texts(happening.Input, "names").Select(name => Plans.Find(book, project, name)).Where(plan => plan != null).Select(plan => plan!).ToList();

    /// <summary>記下使用者同意了：寫上確定時間；改了哪一行還沒講的，留著等回覆講</summary>
    string Agreed(Happening happening, Talk talk, string project)
    {
        var names = Asked(happening, Store.ReadOrEmpty(place), project).Select(plan => plan.Name).ToList();
        foreach (var entry in talk.Pending.Where(entry => entry.Waits & entry.Answered & names.Any(name => entry.Is(project, name))).ToList())
        {
            Store.Change(place, book => Plans.Confirm(book, project, entry.Name, entry.Updated));
            entry.Waits = false;
        }
        talk.Pending.RemoveAll(entry => entry.Shown & !entry.Waits);
        var book = Store.ReadOrEmpty(place);
        // 接著做的是他同意的這幾個，別的還沒確定不擋
        Point(talk, project, names);
        var settled = names.Where(name => Rule.Or(Plans.Find(book, project, name), new Plan()).Confirmed.Length > 0).ToList();
        return Rule.Pick(settled.Count > 0, () => Reply.Fill(place.Say("plan_agreed"), ("name", string.Join("、", settled))), () => "");
    }

    static bool Is(Plan plan, string project, string name) => Folder.Same(plan.Project, project) & string.Equals(plan.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>查 PLAN、改 PLAN 的工具做完了：記下查過、拿過；存進去的交回要 Claude 做的事（沒有是空的）</summary>
    public string AfterPlan(Happening happening, Talk talk)
    {
        var project = ProjectOf(happening);
        return Rule.Pick(project.Length > 0, () => new Dictionary<string, Func<string>>
        {
            ["plan_list"] = () => Looked(talk.Looked, project),
            ["plan_get"] = () => Fetched(happening, talk, project),
            ["plan_agree"] = () => Agreed(happening, talk, project),
        }.GetValueOrDefault(happening.Own, () => Rule.Pick(Changes.Contains(happening.Own), () => Saved(happening, talk, project), () => ""))(), () => "");
    }

    static string Looked(List<string> projects, string project)
    {
        Talk.Add(projects, project);
        return "";
    }

    /// <summary>現在拿、現在存、現在記下他同意的是這幾個功能：有一個還在等使用者確定，這個專案就先不能改檔</summary>
    static void Point(Talk talk, string project, IEnumerable<string> names)
    {
        var held = names.Any(name => talk.Pending.Any(entry => entry.Waits & entry.Is(project, name)));
        talk.Held.RemoveAll(one => Folder.Same(one, project));
        talk.Held.AddRange(new[] { project }.Where(_ => held));
    }

    void Remember(Talk talk, Plan plan) => talk.Read = talk.Read.Where(head => !head.StartsWith(plan.Name + "：", StringComparison.Ordinal)).Append(plan.Head).ToList();

    /// <summary>拿了全文：還沒定、這段對話也還沒講過的，一樣要先講給使用者看</summary>
    string Fetched(Happening happening, Talk talk, string project)
    {
        var book = Store.ReadOrEmpty(place);
        var found = Asked(happening, book, project);
        foreach (var plan in found)
        {
            // 別段對話改過的：這段講過的是舊的那一份，要重講
            talk.Pending.RemoveAll(entry => entry.Is(project, plan.Name) & (entry.Updated != plan.Updated));
            Looked(talk.Got, project);
            Remember(talk, plan);
        }
        var unsettled = found.Where(plan => (plan.Confirmed.Length == 0) & !talk.Pending.Any(entry => entry.Is(project, plan.Name))).ToList();
        talk.Pending.AddRange(unsettled.Select(plan => new Pending { Project = project, Name = plan.Name, Updated = plan.Updated, Waits = true, Lines = [plan.Head, .. plan.Lines] }));
        Rule.Pick(found.Count > 0, () => Point(talk, project, found.Select(plan => plan.Name)), Rule.Nothing);
        return Rule.Pick(unsettled.Count > 0, () => Reply.Fill(place.Say("plan_waits"), ("lines", Shown(unsettled.SelectMany(plan => plan.Lines.Prepend(plan.Head))))), () => "");
    }

    /// <summary>
    /// 存進去了：跟這一輪改之前的樣子比。改回原本的樣子：確定時間也還原。Claude 講過、他也回過了的（先談好才存）、
    /// 這一輪開始時就確定過的、他回了之後才改的：Claude 記下他同意了就能做，做完講改了哪幾行。其他的（新的、還沒確定的）：這一輪不動工，講給他看
    /// </summary>
    string Saved(Happening happening, Talk talk, string project)
    {
        var book = Store.ReadOrEmpty(place);
        var name = Json.Text(happening.Input, "name").Trim();
        var before = talk.Before.FirstOrDefault(plan => Is(plan, project, name), new Plan { Project = project, Name = name });
        var now = Rule.Or(Plans.Find(book, project, Rule.First(Json.Text(happening.Input, "new_name").Trim(), name)), new Plan());
        var (old, current) = (Rows(before), Rows(now));
        var (added, removed) = (Left(current, old), Left(old, current));
        var fresh = before.Confirmed.Length == 0;
        // 他本人回了才開始的這一輪，改他剛看過的那一份；別的對話中途傳話進來之後改的不算
        var answered = !talk.Outside & talk.Pending.Any(entry => (entry.Is(project, name) | entry.Is(project, now.Name)) & entry.Answered);
        // 他還沒看過的整塊講；看過的只講多了、改了的那幾行，只有拿掉的就是拿掉的那幾行；整個功能拿掉的講它的名稱和目的
        var lines = Change.Table(((now.Name.Length == 0), () => old.Take(1).ToList()), (fresh & !answered, () => current), (added.Count > 0, () => added), (true, () => removed));
        var said = lines.Where(line => line.TrimStart().StartsWith('-')).DefaultIfEmpty(now.Head).All(line => talk.Said.Contains(Owed.Bare(Plans.Bare(line)), StringComparison.Ordinal));
        string Drop()
        {
            talk.Pending.RemoveAll(entry => entry.Is(project, name) | entry.Is(project, now.Name));
            return "";
        }
        string Restore()
        {
            Drop();
            Store.Change(place, book => Plans.Confirm(book, project, now.Name, now.Updated));
            return "";
        }
        // replied：他回過了，等 Claude 記；shown：這幾行已經講過
        string Hold(bool waits, bool replied, bool shown, string words)
        {
            Drop();
            talk.Pending.Add(new Pending { Project = project, Name = Rule.First(now.Name, name), Updated = now.Updated, Waits = waits, Answered = replied, Handed = replied, Shown = shown, Lines = lines });
            return Reply.Fill(place.Say(words), ("name", now.Name), ("lines", Shown(lines)));
        }
        foreach (var plan in new[] { now }.Where(plan => plan.Name.Length > 0))
        {
            Looked(talk.Got, project);
            Remember(talk, plan);
            // 改了名稱：之後再改，還是跟這一輪改之前的那一份比
            talk.Before.AddRange(new[] { before }.Where(_ => !talk.Before.Any(kept => Is(kept, project, plan.Name)))
                .Select(kept => new Plan { Project = project, Name = plan.Name, Purpose = kept.Purpose, Lines = [.. kept.Lines], Confirmed = kept.Confirmed }));
        }
        var told = Change.Table<Func<string>>(
            (talk.Pending.Any(entry => entry.Is(project, now.Name) & (entry.Updated == now.Updated)), () => () => ""),
            ((now.Name.Length == 0) & (old.Count == 0), () => Drop),
            (now.Name.Length == 0, () => () => Hold(false, false, false, "plan_removed")),
            ((added.Count + removed.Count == 0) & (now.Confirmed.Length > 0), () => () => ""),
            ((added.Count + removed.Count == 0) & !fresh, () => Restore),
            (((added.Count > 0) & said & !talk.Outside) | ((added.Count + removed.Count == 0) & answered), () => () => Hold(true, true, true, "plan_settled")),
            (!fresh | answered, () => () => Hold(true, true, false, "plan_changed")),
            (true, () => () => Hold(true, false, false, "plan_waits")))();
        // 整個拿掉的不算在做它：正在做的還是原本那一個
        Rule.Pick(now.Name.Length > 0, () => Point(talk, project, [now.Name]), Rule.Nothing);
        return told;
    }

    static List<string> Rows(Plan plan) => Rule.Pick(plan.Lines.Count > 0, () => plan.Lines.Prepend(plan.Head).ToList(), () => []);

    /// <summary>from 裡有、other 裡沒有的行</summary>
    static List<string> Left(List<string> from, List<string> other) => from.Where(line => !other.Contains(line)).ToList();

    // ---- 一輪開始、結束 ----

    /// <summary>
    /// 使用者本人打了一句話：還沒動過程式；講給他看過、還沒確定的功能，這一輪 Claude 可以記下他同意了；交回要 Claude 怎麼看這句話（沒有是空的）。
    /// 第一次回的整份交代，之後每一句只提醒還有哪幾個沒確定
    /// </summary>
    public string Typed(Talk talk)
    {
        talk.Outside = false;
        (talk.Said, talk.Fresh) = (talk.Said + talk.Fresh, "");
        Forget(talk);
        var answered = talk.Pending.Where(entry => entry.Shown).ToList();
        var (first, again) = (answered.Where(entry => !entry.Handed).ToList(), answered.Where(entry => entry.Handed).ToList());
        Begin(talk);
        foreach (var entry in answered)
            (entry.Answered, entry.Handed) = (true, true);
        return Reply.Joined(
            Rule.Pick(first.Count > 0, () => Reply.Fill(place.Say("plan_answered"), ("name", Named(first)), ("lines", Shown(first.SelectMany(entry => entry.Lines)))), () => ""),
            Rule.Pick(again.Count > 0, () => Reply.Fill(place.Say("plan_still_waits"), ("name", Named(again))), () => ""));
    }

    /// <summary>還沒確定的那幾個，在別段對話已經確定、已經拿掉的：這段不用再等、不用再講</summary>
    void Forget(Talk talk) => Rule.Pick(talk.Pending.Any(entry => entry.Waits), () =>
    {
        var book = Store.ReadOrEmpty(place);
        talk.Pending.RemoveAll(entry => entry.Waits & new[] { Plans.Find(book, entry.Project, entry.Name) }.All(plan =>
            (plan == null) | ((Rule.Or(plan, new Plan()).Confirmed.Length > 0) & (Rule.Or(plan, new Plan()).Updated == entry.Updated))));
    }, Rule.Nothing);

    /// <summary>
    /// 不是使用者打的一句話送進來。別的對話傳來的（relayed）、開始新的一輪的（begins）：確定過的功能不能改，到使用者打下一句為止；
    /// 他上一句回的也不能再拿來記。做到一半的背景通知不影響這一輪
    /// </summary>
    public string Others(Talk talk, bool relayed, bool begins)
    {
        talk.Outside = talk.Outside | relayed | begins;
        foreach (var entry in talk.Pending.Where(_ => begins))
            entry.Answered = false;
        Rule.Pick(relayed & begins, () => Begin(talk), Rule.Nothing);
        return "";
    }

    /// <summary>還沒動過程式；還沒講完的，改之前的樣子留著，其他的這一輪重新算</summary>
    static void Begin(Talk talk)
    {
        talk.Worked = [];
        talk.Before.RemoveAll(plan => !talk.Pending.Any(entry => !entry.Shown & entry.Is(plan.Project, plan.Name)));
    }

    /// <summary>
    /// 要結束回覆：記下 Claude 講的字；存進去的那幾行回覆裡都有，就是講過了，少了哪幾行就擋下，交回原因。
    /// 使用者在別段對話已經確定的，不用再講。
    /// Claude Code 沒交來回覆的字時看不出來，不擋
    /// </summary>
    public string Replied(Happening happening, Talk talk)
    {
        var given = happening.Payload.ContainsKey("last_assistant_message");
        var reply = Owed.Bare(Json.Text(happening.Payload, "last_assistant_message"));
        talk.Fresh += reply;
        Forget(talk);
        var open = talk.Pending.Where(entry => given & !entry.Shown).ToList();
        var missing = checks.Compare(open.Select(entry => new Fact("回覆", entry.Project, "功能", entry.Name, "還沒講給使用者看的行",
            Shown(entry.Lines.Where(line => !reply.Contains(Owed.Bare(Plans.Bare(line)), StringComparison.Ordinal)))))).Select(hit => hit.Fact).ToList();
        foreach (var entry in open.Where(entry => !missing.Any(fact => entry.Is(fact.File, fact.Name))))
            entry.Shown = true;
        talk.Pending.RemoveAll(entry => entry.Shown & !entry.Waits);
        return Rule.Pick(missing.Count > 0, () => Reply.Fill(place.Say("plan_untold"), ("lines", Shown(missing.Select(fact => fact.Value)))), () => "");
    }
}
