namespace Wei;

/// <summary>PLAN 確定了才動工：使用者看過、確定過要做成什麼，Claude 才改得了專案裡的檔</summary>
internal sealed class Gate(Place place, Checks checks)
{
    private static readonly HashSet<string> Changes = ["plan_save", "plan_edit", "plan_remove"];

    private readonly Owed owed = new Handed(place).Owed;

    /// <summary>一個功能的那筆欠帳叫什麼：拿來當檔名</summary>
    private static string DebtOf(string project, string name) => "plan-" + Checks.Mark(Plans.KeyOf(project, name));

    /// <summary>講給使用者看過了：該讓他看到的行都講了</summary>
    private bool Shown(string id, Pending entry) => owed.Asked(id, DebtOf(entry.Project, entry.Name)) is null;

    /// <summary>欠使用者幾行：他只有從回覆才知道 PLAN 變了什麼</summary>
    private void Owe(string id, string project, string name, List<string> lines, int asked)
    {
        if (checks.Compare([new Fact("回覆", project, "功能", name, "還沒講給使用者看的行", Shown(lines))]).Count > 0)
        {
            owed.Owe(id, DebtOf(project, name), lines, place.Say("plan_untold"), asked);
        }
        else
        {
            owed.Drop(id, DebtOf(project, name));
        }
    }

    /// <summary>不用再等、不用再講的功能：連欠的一起拿掉</summary>
    private void Drop(string id, Talk talk, Predicate<Pending> gone)
    {
        foreach (var entry in talk.Pending.FindAll(gone))
        {
            talk.Pending.Remove(entry);
            owed.Drop(id, DebtOf(entry.Project, entry.Name));
        }
    }

    /// <summary>會改到的專案：知道這個工具動到哪幾個專案，拿它們的 PLAN 來擋</summary>
    public List<string> Touching(Happening happening)
    {
        var files = new List<string>();
        if (happening.Writes && happening.Target.Length > 0)
        {
            files.Add(Commands.Full(happening.Target, happening.Cwd));
        }

        if (happening.Runs)
        {
            files.AddRange(Commands.Targets(happening.Command, happening.Cwd, happening.Tool == "PowerShell"));
        }

        var projects = new List<string>();
        foreach (var file in files.Where(file => !Folder.Under(file, place.Data) && (Temporary(happening.Opened) || !Temporary(file))))
        {
            var project = Projects.Of(place, file, happening.Opened, () => Store.ReadOrEmpty(place));
            var trying = new[] { project, Path.Combine(project, place.Say("private_dir")) }.Any(folder => Folder.Under(file, Path.Combine(folder, place.Say("trial_dir"))));
            if (project.Length > 0 && !trying)
            {
                Talk.Add(projects, project);
            }
        }

        return projects;
    }

    /// <summary>暫存的檔：不算在專案裡</summary>
    private static bool Temporary(string file) => Folder.Under(file, Path.GetTempPath()) || Folder.Under(file, "/tmp");

    /// <summary>接成多行文字：把清單交給 Claude 看</summary>
    private static string Shown(IEnumerable<string> lines) => string.Join("\n", lines);

    /// <summary>列出功能名稱：提示文字指出是哪幾個功能</summary>
    private static string Named(IEnumerable<Pending> entries) => string.Join("、", entries.Select(entry => entry.Name));

    /// <summary>改檔之前：東西放對地方、PLAN 確定過，才讓 Claude 改專案裡的檔</summary>
    public string BeforeFile(Happening happening, Talk talk)
    {
        if (!talk.Started)
        {
            return "";
        }

        if (happening.Writes)
        {
            var target = Commands.Full(happening.Target, happening.Cwd);
            var root = Projects.Of(place, target, happening.Opened, () => Store.ReadOrEmpty(place));
            if (root.Length > 0 && !Folder.Under(target, place.Data) && string.Equals(Folder.Name(target), place.Say("plan_file"), StringComparison.OrdinalIgnoreCase))
            {
                return Reply.Fill(place.Say("plan_file_denied"), ("project", root));
            }

            if (Projects.SplitOf(place, target) is { } split && Folder.Under(target, split.Public))
            {
                var parts = Folder.Parts(target)[Folder.Parts(split.Public).Length..];
                var beside = Path.Combine([split.Private, .. parts]);
                if (parts.Length > 0 && Json.Texts(place.Texts, "private_cells").Contains(parts[0]))
                {
                    return Reply.Fill(place.Say("plan_inside_denied"), ("place", beside));
                }

                if (parts.Length >= 3 && parts[0] == place.Say("products_dir") && !File.Exists(target))
                {
                    var declared = Disk.Json(Path.Combine(split.Public, place.Say("products_dir"), parts[1], place.Say("product_file")));
                    var allowed = parts.Length == 3
                        ? Json.Texts(place.Texts, "product_files")
                        : [.. Disk.Folders(Path.Combine(split.Public, place.Say("deploy_dir"))).Select(Folder.Name), .. Json.Pairs(Json.Field(declared, "deploy")).Select(pair => pair.Key)];
                    if (!allowed.Contains(parts[2]))
                    {
                        return Reply.Fill(place.Say("product_cell_denied"), ("place", beside));
                    }
                }
            }
        }

        foreach (var project in Touching(happening))
        {
            if (Store.Read(place) is not { } book)
            {
                return "";
            }

            var kept = Projects.Kept(book, project);
            var doing = talk.Pending.Where(entry => entry.Waits && Folder.Same(entry.Project, kept) && Talk.Has(talk.Held, kept)).ToList();
            var unsettled = checks.Compare(doing.Select(entry => new Fact("動工", kept, "功能", entry.Name, "確定時間", Fact.Yes(Plans.Find(book, kept, entry.Name) is { Settled: true })))).Select(hit => hit.Fact.Name).ToHashSet();
            var waiting = doing.Where(entry => unsettled.Contains(entry.Name)).ToList();
            if (waiting.Exists(entry => !entry.Answered))
            {
                return Reply.Fill(place.Say("plan_waiting_denied"), ("project", project), ("show", Show(happening.Id)), ("name", Named(waiting.Where(entry => !entry.Answered))));
            }

            if (waiting.Count > 0)
            {
                return Reply.Fill(place.Say("plan_unrecorded_denied"), ("project", project), ("name", Named(waiting)));
            }

            if (!talk.Got.Exists(one => Folder.Same(one.Project, kept)) && (Plans.Of(book, kept).Count > 0 || !Talk.Has(talk.Looked, kept)))
            {
                return Reply.Fill(place.Say(Talk.Has(talk.Looked, kept) ? "plan_whole_denied" : "plan_first_denied"), ("project", project));
            }
        }

        return "";
    }

    /// <summary>改檔的工具做完了：記下這一輪動過這幾個專案</summary>
    public void AfterFile(Happening happening, Talk talk)
    {
        foreach (var project in Touching(happening))
        {
            Talk.Add(talk.Worked, Projects.Kept(Store.ReadOrEmpty(place), project));
        }
    }

    /// <summary>改 PLAN 之前：確定過的只有使用者本人改得動，沒經過他同意的記不下來</summary>
    public string BeforePlan(Happening happening, Talk talk)
    {
        if (Store.Read(place) is not { } book || Projects.Resolve(place, book, Json.Text(happening.Input, "project"), happening.Opened) is not { Length: > 0 } project)
        {
            return "";
        }

        if (happening.Own == "plan_agree")
        {
            foreach (var plan in Asked(happening, "names", book, project).Where(plan => !plan.Settled))
            {
                var entry = talk.Pending.Find(kept => kept.Waits && kept.Is(project, plan.Name));
                if (entry is not null && Shown(happening.Id, entry) && entry.Updated != plan.Updated)
                {
                    return Reply.Fill(place.Say("plan_agree_moved"), ("name", plan.Name));
                }

                if (entry is not { Answered: true })
                {
                    return Reply.Fill(place.Say("plan_agree_denied"), ("name", plan.Name), ("show", Show(happening.Id)));
                }
            }

            return "";
        }

        if (!Changes.Contains(happening.Own))
        {
            return "";
        }

        var name = Json.Text(happening.Input, "name").Trim();
        var now = Plans.Find(book, project, name) ?? new Plan { Project = project, Name = name };
        var before = talk.Before.Find(was => Is(was.Plan, project, name));
        if (talk.Outside && (now.Settled || before is { Plan.Settled: true }))
        {
            return Reply.Fill(place.Say("plan_outside_denied"), ("name", name));
        }

        if (Talk.Has(talk.Worked, project))
        {
            return place.Say("plan_worked_denied");
        }

        if (!Talk.Has(talk.Looked, project))
        {
            return Reply.Fill(place.Say("plan_first_denied"), ("project", project));
        }

        talk.Got.RemoveAll(one => Is(one, project, name) && one.Updated != now.Updated);
        if (before is null)
        {
            talk.Before.Add(new Was { Plan = now, Seen = now.Settled || Heard(talk, project, name) });
        }

        return "";
    }

    /// <summary>問到的功能：只看工具這次寫的、PLAN 裡有的那幾個</summary>
    private static List<Plan> Asked(Happening happening, string field, Book book, string project) =>
        [.. Json.Texts(happening.Input, field).Select(name => Plans.Find(book, project, name)).OfType<Plan>()];

    /// <summary>他剛回過的功能：分得出使用者本人這一輪回的，和別的對話傳來的</summary>
    private static bool Heard(Talk talk, string project, string name) => !talk.Outside && talk.Pending.Exists(entry => entry.Is(project, name) && entry.Answered);

    /// <summary>是不是這一個功能：不分大小寫</summary>
    private static bool Is(Taken one, string project, string name) => Folder.Same(one.Project, project) && Row.Alike(one.Name, name);

    /// <summary>是不是這一個功能：不分大小寫</summary>
    private static bool Is(Plan plan, string project, string name) => Folder.Same(plan.Project, project) && Row.Alike(plan.Name, name);

    /// <summary>查或改完 PLAN 的把關：使用者還沒定的先等他，定過的直接做</summary>
    public string AfterPlan(Happening happening, Talk talk)
    {
        if (Store.Read(place) is not { } book || Projects.Resolve(place, book, Json.Text(happening.Input, "project"), happening.Opened) is not { Length: > 0 } project)
        {
            return "";
        }

        if (happening.Own == "search")
        {
            if (Json.Texts(happening.Input, "features").Count == 0)
            {
                Talk.Add(talk.Looked, project);
                Talk.Add(talk.Looked, Row.Everywhere);
                return "";
            }

            foreach (var plan in Plans.Group(Plans.Pick(book, project, Json.Texts(happening.Input, "features")), book))
            {
                Drop(happening.Id, talk, entry => entry.Is(plan.Project, plan.Name) && entry.Updated != plan.Updated);
                Remember(happening, talk, plan);
            }

            var found = Asked(happening, "features", book, project);
            var unsettled = found.FindAll(plan => !plan.Settled && !talk.Pending.Exists(entry => entry.Is(project, plan.Name)));
            foreach (var plan in unsettled)
            {
                talk.Pending.Add(new Pending { Project = project, Name = plan.Name, Updated = plan.Updated, Waits = true });
                Owe(happening.Id, project, plan.Name, [plan.Head, .. plan.Lines], Owed.Quiet);
            }

            if (found.Count > 0)
            {
                Point(talk, project, found.Select(plan => plan.Name));
            }

            return unsettled.Count > 0 ? Reply.Fill(place.Say("plan_waits"), ("name", string.Join("、", unsettled.Select(plan => plan.Name))), ("show", Show(happening.Id))) : "";
        }

        if (happening.Own == "plan_agree")
        {
            var names = Asked(happening, "names", book, project).ConvertAll(plan => plan.Name);
            foreach (var entry in talk.Pending.Where(entry => entry.Waits && entry.Answered && names.Exists(name => entry.Is(project, name))))
            {
                Agree(book, project, entry.Name, entry.Updated);
                entry.Waits = false;
            }

            talk.Pending.RemoveAll(entry => !entry.Waits && Shown(happening.Id, entry));
            Point(talk, project, names);
            var settled = names.Where(name => Plans.Find(Store.ReadOrEmpty(place), project, name) is { Settled: true }).ToList();
            return settled.Count > 0 ? Reply.Fill(place.Say("plan_agreed"), ("name", string.Join("、", settled))) : "";
        }

        if (!Changes.Contains(happening.Own))
        {
            return "";
        }

        var name = Json.Text(happening.Input, "name").Trim();
        var was = talk.Before.Find(kept => Is(kept.Plan, project, name)) ?? new Was { Plan = new() { Project = project, Name = name } };
        var before = was.Plan;
        var now = Plans.Find(book, project, Rule.First(Json.Text(happening.Input, "new_name").Trim(), name)) ?? new Plan();
        List<string> old = before.Lines.Count > 0 ? [before.Head, .. before.Lines] : [];
        List<string> current = now.Lines.Count > 0 ? [now.Head, .. now.Lines] : [];
        var added = Left(current, old);
        var same = added.Count + Left(old, current).Count == 0;
        var answered = Heard(talk, project, name) || Heard(talk, project, now.Name);
        if (now.Name.Length > 0 && !Is(before, project, now.Name) && talk.Before.Contains(was) && !talk.Before.Exists(kept => Is(kept.Plan, project, now.Name)))
        {
            talk.Before.Remove(was);
            talk.Before.Add(new Was { Seen = was.Seen, Plan = new() { Project = project, Name = now.Name, Purpose = before.Purpose, Lines = before.Lines, Settled = before.Settled } });
        }

        var touched = talk.Before.Where(kept => Folder.Same(kept.Plan.Project, project)).Select(kept =>
        {
            var plan = Plans.Find(book, project, kept.Plan.Name);
            var (earlier, later) = (kept.Seen ? kept.Plan.Lines : [], plan?.Lines ?? []);
            return (kept.Plan, Now: plan, Lost: Left(earlier, later), Came: Left(later, earlier));
        }).ToList();
        var loose = touched.SelectMany(one => one.Lost).Select(Plans.Bare).ToList();
        var arrived = touched.ConvertAll(one => one.Came.Where(line => !loose.Remove(Plans.Bare(line))).ToList());
        var owing = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (var at = 0; at < touched.Count; at++)
        {
            var (plan, after, lost, _) = touched[at];
            var gone = lost.Where(line => loose.Remove(Plans.Bare(line))).ToList();
            var dropped = gone.Select(line => "- " + place.Say("plan_dropped") + Plans.Bare(line));
            owing[plan.Name] = after is not null ? [after.Head, .. arrived[at], .. dropped] : gone.Count == lost.Count ? [plan.Head] : [.. dropped];
        }

        var lines = owing.GetValueOrDefault(Rule.First(now.Name, name), []);
        var said = lines.Where(line => line.TrimStart().StartsWith('-')).DefaultIfEmpty(now.Head).All(line => talk.Said.Contains(Owed.Bare(Plans.Bare(line)), StringComparison.Ordinal));
        if (now.Name.Length > 0 && (old.Count == 0 || talk.Got.Exists(one => Is(one, project, name))))
        {
            talk.Got.RemoveAll(one => Is(one, project, name));
            Remember(happening, talk, now);
        }

        string Hold(bool waits, bool replied, string words)
        {
            Drop(happening.Id, talk, entry => entry.Is(project, name) || entry.Is(project, now.Name));
            talk.Pending.Add(new Pending { Project = project, Name = Rule.First(now.Name, name), Updated = now.Updated, Waits = waits, Answered = replied, Handed = replied });
            if (words != "plan_settled")
            {
                Owe(happening.Id, project, Rule.First(now.Name, name), lines, 1);
            }

            return Reply.Joined(Reply.Fill(place.Say(words), ("name", now.Name), ("show", Show(happening.Id)), ("lines", Shown(lines))),
                words == "plan_waits" ? Reply.Fill(place.Say("plan_lines"), ("lines", Shown(lines))) : "");
        }

        var told = "";
        if (now.Name.Length == 0)
        {
            if (old.Count > 0)
            {
                told = Hold(false, false, "plan_removed");
            }
            else
            {
                Drop(happening.Id, talk, entry => entry.Is(project, name));
            }
        }
        else if (!talk.Pending.Exists(entry => entry.Is(project, now.Name) && entry.Updated == now.Updated) && !(same && now.Settled))
        {
            if (same && before.Settled)
            {
                Drop(happening.Id, talk, entry => entry.Is(project, name) || entry.Is(project, now.Name));
                Agree(book, project, now.Name, now.Updated);
            }
            else if ((added.Count > 0 && said && !talk.Outside) || (same && answered))
            {
                told = Hold(true, true, "plan_settled");
            }
            else if (before.Settled || answered)
            {
                told = Hold(true, true, "plan_changed");
            }
            else
            {
                told = Hold(true, false, "plan_waits");
            }
        }

        foreach (var entry in talk.Pending.Where(entry => !Shown(happening.Id, entry) && Folder.Same(entry.Project, project) && owing.ContainsKey(entry.Name)))
        {
            Owe(happening.Id, project, entry.Name, owing[entry.Name], 1);
        }

        if (now.Name.Length > 0)
        {
            Point(talk, project, [now.Name]);
        }

        return told;
    }

    /// <summary>記下同意：請服務把看過的那一版寫成定了</summary>
    private void Agree(Book book, string project, string name, string updated) =>
        Store.Write(place, new() { ["ask"] = "agree", ["project"] = Projects.NameOf(book, project), ["feature"] = name, ["updated"] = updated });

    /// <summary>現在拿、現在存、現在記下他同意的是這幾個功能：有一個還在等使用者確定，這個專案就先不能改檔</summary>
    private static void Point(Talk talk, string project, IEnumerable<string> names)
    {
        talk.Held.RemoveAll(one => Folder.Same(one, project));
        if (names.Any(name => talk.Pending.Exists(entry => entry.Waits && entry.Is(project, name))))
        {
            talk.Held.Add(project);
        }
    }

    /// <summary>記下看過的功能：改檔前知道手上有沒有全文，再查同一份不用整份再交，回覆前拿目的來對</summary>
    private static void Remember(Happening happening, Talk talk, Plan plan)
    {
        if (!talk.Got.Exists(one => Is(one, plan.Project, plan.Name) && one.Updated == plan.Updated))
        {
            talk.Got.RemoveAll(one => Is(one, plan.Project, plan.Name));
            talk.Got.Add(new Taken { Project = plan.Project, Name = plan.Name, Updated = happening.Inside ? "" : plan.Updated });
        }

        talk.Read.RemoveAll(head => head.StartsWith(plan.Name + "：", StringComparison.Ordinal));
        talk.Read.Add(plan.Head);
    }

    /// <summary>查到的裡面，這段對話手上已經有、之後沒變的：只講沒變，其他的照樣交全文；剛講過沒變、又再查的，是手上沒有了，交全文；都沒拿過的是空的，子 AI 看不到主對話拿過的</summary>
    public string Trimmed(Happening happening, Talk talk)
    {
        if (happening.Own != "search" || happening.Inside || Store.Read(place) is not { } book || Projects.Resolve(place, book, Json.Text(happening.Input, "project"), happening.Opened) is not { Length: > 0 } project)
        {
            return "";
        }

        var rows = Plans.Pick(book, project, Json.Texts(happening.Input, "features"));
        var held = Plans.Group(rows, book).Select(plan => talk.Got.Find(one => Is(one, plan.Project, plan.Name) && one.Updated == plan.Updated)).OfType<Taken>().ToList();
        held.ForEach(one => one.Spared = !one.Spared);
        var same = held.FindAll(one => one.Spared).ConvertAll(one => one.Name);
        return same.Count > 0
            ? Reply.Joined(Shown(rows.Where(row => !same.Exists(name => Row.Alike(name, row.Feature))).Select(row => row.Render())), Reply.Fill(place.Say("plan_same"), ("name", string.Join("、", same))))
            : "";
    }

    /// <summary>怎麼講給使用者看：看得到面板的不用再讀一次原文</summary>
    private string Show(string id) => place.Say(Pane.Shows(place, id) ? "show_pane" : "show_lines");

    /// <summary>少了的行：找得出一份有、另一份沒有的行</summary>
    private static List<string> Left(List<string> from, List<string> other) => [.. from.Where(line => !other.Exists(kept => Plans.Bare(kept) == Plans.Bare(line)))];

    /// <summary>使用者本人打了一句話：講給他看過、還沒確定的功能，這一輪 Claude 可以記下他同意了；第一次回的才交代</summary>
    public string Typed(string id, Talk talk)
    {
        talk.Outside = false;
        (talk.Said, talk.Fresh) = (talk.Said + talk.Fresh, "");
        Forget(id, talk);
        Begin(id, talk);
        var answered = talk.Pending.FindAll(entry => Shown(id, entry));
        var first = answered.FindAll(entry => !entry.Handed);
        answered.ForEach(entry => (entry.Answered, entry.Handed) = (true, true));
        return first.Count > 0 ? Reply.Fill(place.Say("plan_answered"), ("name", Named(first))) : "";
    }

    /// <summary>還沒確定的那幾個，在別段對話已經確定、已經拿掉的：這段不用再等、不用再講</summary>
    private void Forget(string id, Talk talk)
    {
        if (talk.Pending.Exists(entry => entry.Waits) && Store.Read(place) is { } book)
        {
            Drop(id, talk, entry => entry.Waits && Plans.Find(book, entry.Project, entry.Name) is null or { Settled: true });
        }
    }

    /// <summary>處理非使用者打的話：別的對話或新一輪不能當成同意去改定案</summary>
    public void Others(string id, Talk talk, bool relayed, bool begins)
    {
        talk.Outside = talk.Outside || relayed || begins;
        if (begins)
        {
            talk.Pending.ForEach(entry => entry.Answered = false);
        }

        if (relayed && begins)
        {
            Begin(id, talk);
        }
    }

    /// <summary>新的一輪：上一輪講完的不再算，還沒講完的接著算</summary>
    private void Begin(string id, Talk talk)
    {
        talk.Worked = [];
        talk.Before.RemoveAll(was => !talk.Pending.Exists(entry => !Shown(id, entry) && entry.Is(was.Plan.Project, was.Plan.Name)));
    }

    /// <summary>回覆講到哪裡：改了的 PLAN 沒講到的行留到下一則回覆講；全文在對話旁邊的面板看得到的，講到名稱就算</summary>
    public void Replied(Happening happening, Talk talk)
    {
        talk.Fresh += Owed.Bare(Json.Text(happening.Payload, "last_assistant_message"));
        Forget(happening.Id, talk);
        foreach (var entry in talk.Pending.Where(entry => Pane.Has(place, happening.Id, entry)))
        {
            if (owed.Asked(happening.Id, DebtOf(entry.Project, entry.Name)) is { } asked)
            {
                owed.Owe(happening.Id, DebtOf(entry.Project, entry.Name), [entry.Name], place.Say("plan_unnamed"), asked);
            }
        }

        if (happening.Payload.ContainsKey("last_assistant_message"))
        {
            owed.Settle(happening.Id, talk.Fresh);
        }

        Drop(happening.Id, talk, entry => !entry.Waits && (Shown(happening.Id, entry) || owed.Spent(happening.Id, DebtOf(entry.Project, entry.Name))));
    }

    /// <summary>最像的幾筆：使用者這句話用得到的 PLAN，Claude 思考前就拿到</summary>
    public string Similar(Happening happening)
    {
        if (Store.Read(place) is not { } book || Projects.Resolve(place, book, "", happening.Opened) is not { Length: > 0 } project)
        {
            return "";
        }

        var (done, _) = place.Link.Ask(new() { ["ask"] = "find", ["project"] = Projects.NameOf(book, project), ["sentence"] = happening.Typed, ["limit"] = 3 });
        var rows = Json.List(done).Select(one => Row.FromJson(Json.Field(one, "row")).Render()).ToList();
        return rows.Count > 0 ? place.Say("found") + "\n\n" + Shown(rows) : "";
    }

    /// <summary>沒交到 Claude 手上的交代：他回過的那幾個功能，下一句話整份再交代一次</summary>
    public static void Unheard(Talk talk)
    {
        foreach (var entry in talk.Pending.Where(entry => entry.Answered))
        {
            entry.Handed = false;
        }
    }
}
