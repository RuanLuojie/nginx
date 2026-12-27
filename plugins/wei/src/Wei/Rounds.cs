using System.Text.Json.Nodes;

namespace Wei;

/// <summary>退回到滿還沒改好的一樣：在哪個專案、哪一樣、哪個檔，回覆裡講過了沒有</summary>
internal sealed record Left(string Project, string Key, string File, bool Said);

/// <summary>一輪的紀錄（rounds/&lt;對話編號&gt;.json）：動手之前每個檔的樣子在哪、退回幾次、交過哪幾句、還沒改好的、用指令做過什麼</summary>
internal sealed class Round
{
    /// <summary>這一輪的編號；做到一半又送進來的話是同一個</summary>
    public string Id { get; set; } = "";
    /// <summary>退回幾次、叫它在回覆裡講幾次</summary>
    public int Back { get; set; }
    public int Told { get; set; }
    /// <summary>這一輪交過的句子</summary>
    public HashSet<string> Given { get; set; } = [];
    public List<Left> Owed { get; set; } = [];
    /// <summary>動手之前記下了哪幾個專案（專案資料夾 → 記在哪個檔）、什麼時候記的；檢查過了才拿掉</summary>
    public Dictionary<string, string> Seen { get; set; } = [];
    public long Since { get; set; }
    public HashSet<string> Backed { get; set; } = [];
    public HashSet<string> Own { get; set; } = [];
    public Dictionary<string, string> Scripts { get; set; } = [];

    public static Round FromJson(JsonNode? node) => new()
    {
        Id = Json.Text(node, "id"), Back = Json.Number(node, "back", 0), Told = Json.Number(node, "told", 0), Since = Json.Long(node, "since", 0),
        Given = Json.Texts(node, "given").ToHashSet(), Backed = Json.Texts(node, "backed").ToHashSet(), Own = Json.Texts(node, "own").ToHashSet(),
        Owed = Json.List(node, "owed").Select(one => new Left(Json.Text(one, "project"), Json.Text(one, "key"), Json.Text(one, "file"), Json.Flag(one, "said"))).ToList(),
        Seen = Texts(node, "seen"), Scripts = Texts(node, "scripts"),
    };

    static Dictionary<string, string> Texts(JsonNode? node, string name) => Json.Pairs(Json.Field(node, name)).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, ""));

    public static JsonObject Object(Dictionary<string, string> texts) => new(texts.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));

    public JsonObject ToJson() => new()
    {
        ["id"] = Id, ["back"] = Back, ["told"] = Told, ["since"] = Since, ["given"] = Json.Array(Given), ["backed"] = Json.Array(Backed), ["own"] = Json.Array(Own),
        ["owed"] = new JsonArray(Owed.Select(one => (JsonNode)new JsonObject { ["project"] = one.Project, ["key"] = one.Key, ["file"] = one.File, ["said"] = one.Said }).ToArray()),
        ["seen"] = Object(Seen), ["scripts"] = Object(Scripts),
    };
}

/// <summary>
/// 動作照規則檢查：第一次要動檔之前記下每個檔的樣子，要結束回覆時只比這一輪動到的。使用者講過的規則不合就退回，其他的把那幾句交給 Claude 對；
/// 退回到滿還沒改好的，叫它在回覆裡講是哪一個；跑了收不回來的指令、要問使用者的話，做之前先交一次那幾句
/// </summary>
internal sealed class Rounds(Place place, Checks checks)
{
    /// <summary>一輪最多退回幾次、叫它講幾次：Claude Code 連續被擋 8 次就不聽了</summary>
    const int Most = 5, Tellings = 3;

    /// <summary>一種只列前幾樣的名字：一次改很多檔時，全列會蓋掉規則那一句</summary>
    const int Listed = 5;

    string Folder => place.In("rounds_dir");

    string PathOf(string session) => Path.Combine(Folder, session + ".json");

    /// <summary>這段對話的這一輪；新的一輪，次數和交過的從頭算，還沒檢查的、還沒改好的留著</summary>
    Round Of(Happening happening, Talk talk)
    {
        var round = Round.FromJson(Disk.Json(PathOf(happening.Id)));
        var turn = Rule.First(happening.Turn, talk.Turn);
        return Rule.Pick(round.Id == turn, () => round, () => new Round { Id = turn, Owed = round.Owed, Seen = round.Seen, Since = round.Since });
    }

    void Keep(Happening happening, Round round) => Disk.Write(PathOf(happening.Id), Json.Line(round.ToJson()));

    // ---- 動手之前 ----

    /// <summary>要動檔、跑指令之前：這一輪還沒記過的專案，記下每個檔現在的樣子</summary>
    /// <param name="touching">這個工具看得出來會改到的專案</param>
    void Remember(Happening happening, Round round, IEnumerable<string> touching)
    {
        // 對話開的資料夾在專案裡，指令改了什麼看不出來也要抓得到；別的專案只有看得出來會改到才算，因為那裡可能有別段對話在做
        var opened = Projects.RootOf(place, Path.Combine(happening.Opened, "x"));
        foreach (var project in touching.Append(opened).Where(project => project.Length > 0 & !round.Seen.Keys.Any(seen => Wei.Folder.Same(seen, project))).DistinctBy(Wei.Folder.Key).ToList())
        {
            var file = Path.Combine(Folder, $"{happening.Id}.{Guid.NewGuid():N}.seen");
            round.Since = Rule.Pick(round.Seen.Count > 0, () => round.Since, () => DateTime.UtcNow.Ticks);
            Disk.Write(file, Json.Line(Round.Object(Files.Seen(place, project))));
            round.Seen[project] = file;
        }
    }

    /// <summary>
    /// 要用一個工具：記下檔的樣子。跑了收不回來的指令前面沒有先做該做的、要跳選項問使用者：把管它的那幾句交給 Claude，這一次先不做；
    /// 同一樣再做一次就放行。直接寫電腦產生的檔：擋下。交回擋下的原因，不擋是空的
    /// </summary>
    public string Before(Happening happening, Talk talk, List<string> touching)
    {
        var round = Of(happening, talk);
        Rule.Pick(happening.Writes | happening.Runs, () => Remember(happening, round, touching), Rule.Nothing);
        var target = Commands.Full(happening.Target, happening.Cwd);
        var facts = Change.Table<Func<List<Fact>>>(
            (happening.Runs, () => () => Doing(round, talk).Of(happening.Command, happening.Cwd)),
            (happening.Asks, () => () => [new Fact("提問", "", "提問", "", "問使用者的話", "有")]),
            (happening.Writes & (happening.Target.Length > 0), () => () => [new Fact("寫檔", target, "檔", target, "是產生出來的", Fact.Yes(Sources.Generated(Disk.Read(target))))]),
            (true, () => () => []))();
        var hits = checks.Compare(facts).ToLookup(hit => hit.Row.Then == Checks.Stops);
        var given = Once(round, hits[false]);
        Keep(happening, round);
        return Reply.Joined(Say("check_back_write", hits[true], Lines), Say("check_before", given, Lines));
    }

    static Acts Doing(Round round, Talk talk) => new(talk.Said) { Backed = [.. round.Backed], Own = [.. round.Own], Scripts = new(round.Scripts) };

    /// <summary>指令做成了：記下它備份了什麼、開了什麼、寫了哪些腳本；沒做成的不算</summary>
    public void After(Happening happening, Talk talk)
    {
        var round = Of(happening, talk);
        var acts = Doing(round, talk);
        Rule.Pick(happening.Runs, () => acts.Of(happening.Command, happening.Cwd), () => []);
        (round.Backed, round.Own, round.Scripts) = (acts.Backed, acts.Own, acts.Scripts);
        Rule.Pick(happening.Runs, () => Keep(happening, round), Rule.Nothing);
    }

    // ---- 當下交的句子 ----

    static string Asked(Hit hit) => $"{hit.Fact.File}｜{hit.Key}｜{hit.Row.Find}";

    /// <summary>這一輪還沒交過的；交了就記下來</summary>
    static List<Hit> Once(Round round, IEnumerable<Hit> hits)
    {
        var fresh = hits.Where(hit => !round.Given.Contains(Asked(hit))).ToList();
        round.Given.UnionWith(fresh.Select(Asked));
        return fresh;
    }

    /// <summary>到了一個時候（使用者送出一句話、第一次失敗、要回使用者）：交出管它的那幾句，同一輪只交一次</summary>
    public string Moment(Happening happening, Talk talk, params Fact[] facts)
    {
        var round = Of(happening, talk);
        var given = Once(round, checks.Compare(facts));
        Keep(happening, round);
        return Say("check_moment", given, hits => string.Join("\n", hits.Select(hit => "- " + hit.Says).Distinct()));
    }

    /// <summary>存好草稿：這一輪動過的檔現在就比，在打出定稿之前改好；連同寫回覆的那幾句一起交</summary>
    public string Drafted(Happening happening, Talk talk, string draft)
    {
        var round = Of(happening, talk);
        var (hits, given, _) = Compare(round);
        var fresh = Once(round, given);
        Keep(happening, round);
        return Reply.Joined(Say("check_back", hits, Lines), Say("check_give", fresh, Names),
            Moment(happening, talk, new Fact("回覆", "", "回覆", "", "交給使用者的字", draft), new Fact("回覆", "", "回覆", "", "在問使用者", Fact.Yes(Acts.Asks(draft)))));
    }

    // ---- 一輪做完 ----

    /// <summary>不合的（連同上一輪留下來、還是不合的）、要交給它對的，和現在每個專案的樣子</summary>
    (List<Hit> Hits, List<Hit> Given, Dictionary<string, HashSet<string>> Looked) Compare(Round round)
    {
        var (hits, given, looked) = (new List<Hit>(), new List<Hit>(), new Dictionary<string, HashSet<string>>());
        foreach (var project in round.Seen.Keys.Concat(round.Owed.Select(one => one.Project)).DistinctBy(Wei.Folder.Key).Where(Directory.Exists))
        {
            var before = Json.Pairs(Disk.Json(round.Seen.GetValueOrDefault(project, "\0"))).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, ""));
            var now = Files.Seen(place, project);
            var changed = now.Keys.Where(file => round.Seen.ContainsKey(project) & (now[file] != before.GetValueOrDefault(file))).ToHashSet();
            changed.ExceptWith(Files.Brought(place, project, changed, new DateTime(round.Since, DateTimeKind.Utc)));
            var owed = round.Owed.Where(one => Wei.Folder.Same(one.Project, project)).ToList();
            looked[project] = changed.Union(owed.Select(one => one.File)).ToHashSet();
            var (after, old) = Rule.Pick(looked[project].Count > 0, () => (Files.Facts(project, now, looked[project]), Files.Facts("", before, [.. looked[project], .. before.Keys.Where(file => !now.ContainsKey(file))])), () => ([], []));
            var kept = owed.Select(one => one.Key).ToHashSet();
            var touched = checks.Touched(after.Where(fact => changed.Contains(fact.File)), old).ToLookup(hit => hit.Row.Then == Checks.Stops);
            hits.AddRange(touched[true].Concat(checks.Compare(after).Where(hit => kept.Contains(hit.Key))).DistinctBy(hit => hit.Key).Select(hit => hit with { Project = project }));
            given.AddRange(touched[false]);
        }
        return (hits, given, looked);
    }

    /// <summary>
    /// 要結束回覆：這一輪寫錯的退回，最多 5 次；上一輪留下來的退回 1 次；退回到滿的，叫它在回覆裡原樣講是哪一個，最多叫 3 次。
    /// 都過了、或講了，這一輪才算檢查過，還沒改好的留到下一輪。交回擋下的原因，不擋是空的
    /// </summary>
    public string Done(Happening happening, Talk talk)
    {
        var round = Of(happening, talk);
        var (hits, all, _) = Compare(round);
        var reply = Owed.Bare(Json.Text(happening.Payload, "last_assistant_message"));
        var most = Rule.Pick(hits.All(hit => round.Owed.Any(one => Same(one, hit))), () => 1, () => Most);
        var said = hits.ToLookup(hit => round.Owed.Any(one => Same(one, hit) & one.Said) | reply.Contains(Owed.Bare(Line(hit)), StringComparison.Ordinal));
        var back = (hits.Count > 0) & (round.Back < most);
        var tell = !back & said[false].Any() & (round.Told < Tellings) & happening.Payload.ContainsKey("last_assistant_message");
        var given = Rule.Pick(tell, () => [], () => Once(round, all));
        round.Back += Convert.ToInt32(back);
        round.Told += Convert.ToInt32(tell);
        Rule.Pick(back | tell | (given.Count > 0), Rule.Nothing, () =>
        {
            round.Owed = hits.Select(hit => new Left(hit.Project, hit.Key, hit.Fact.File, said[true].Contains(hit))).ToList();
            foreach (var file in round.Seen.Values)
                Disk.Delete(file);
            round.Seen = [];
        });
        Keep(happening, round);
        return Reply.Joined(
            Say("check_back", hits.Where(_ => back), Lines),
            Say("check_tell", said[false].Where(_ => tell), left => string.Join("\n", left.Select(hit => "- " + Line(hit)))),
            Say("check_give", given, Names));
    }

    static bool Same(Left one, Hit hit) => Wei.Folder.Same(one.Project, hit.Project) & (one.Key == hit.Key);

    string Line(Hit hit) => Reply.Fill(place.Say("check_line"), ("name", hit.Fact.Name), ("look", hit.Row.Look), ("file", Wei.Folder.Name(hit.Fact.File)));

    /// <summary>有才講：把那幾句填進給 Claude 的字</summary>
    string Say(string name, IEnumerable<Hit> hits, Func<List<Hit>, string> shown) =>
        hits.Take(1).Select(_ => Reply.Fill(place.Say(name), ("lines", shown(hits.ToList())))).FirstOrDefault("");

    string Under(IEnumerable<IGrouping<string, Hit>> says, Func<IGrouping<string, Hit>, IEnumerable<string>> shown) =>
        string.Join("\n\n", says.Select(group => Reply.Fill(place.Say("check_rule"), ("says", group.Key)) + "\n" + string.Join("\n", shown(group).Distinct().Select(line => "- " + line))));

    /// <summary>每一句規則底下，不合的一樣一行：哪個檔、叫什麼、看什麼、現在是什麼</summary>
    string Lines(List<Hit> hits) => Under(hits.GroupBy(hit => hit.Says), group => group.Select(hit =>
        string.Join("　", new[] { hit.Fact.File, Fact.Yes(hit.Fact.Name != hit.Fact.File, hit.Fact.Name), hit.Row.Look + Fact.Yes(hit.Fact.Value.Length > 0, "：" + hit.Fact.Value) }.Where(part => part.Length > 0))));

    /// <summary>每一句規則底下，要對的是哪幾樣</summary>
    string Names(List<Hit> hits) => Under(hits.GroupBy(hit => hit.Says), group => group.GroupBy(hit => hit.Row.Kind + Fact.Yes(hit.Row.Look != "哪一支", "的" + hit.Row.Look)).Select(kind =>
        kind.Key + "：" + string.Join("、", kind.Take(Listed).Select(hit => hit.Fact.Name)) + Fact.Yes(kind.Count() > Listed, Reply.Fill(place.Say("check_more"), ("count", (kind.Count() - Listed).ToString())))));

    // ---- 對話關掉 ----

    /// <summary>對話關掉：動手之前的樣子不用了；還沒改好的留著，接著開同一段對話時還要算</summary>
    public void Forget(string session)
    {
        foreach (var file in Disk.Files(Folder, session + ".*.seen"))
            Disk.Delete(file);
        var round = Round.FromJson(Disk.Json(PathOf(session)));
        round.Seen = [];
        Rule.Pick(round.Owed.Count > 0, () => Disk.Write(PathOf(session), Json.Line(round.ToJson())), () => Disk.Delete(PathOf(session)));
    }

    /// <summary>沒正常關掉的對話留下的：limit 之前的清掉</summary>
    public void Sweep(DateTime limit) => Disk.Sweep(Folder, "*", limit);
}
