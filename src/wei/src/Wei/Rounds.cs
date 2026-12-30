using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>退回到滿還沒改好的一樣：使用者知道是哪一個，之後改好了也認得出來</summary>
internal sealed record Left(string Project, string Key, string File);

/// <summary>一輪的紀錄：下一個 hook 接得上這一輪做了什麼、查到哪裡</summary>
internal sealed class Round
{
    /// <summary>這一輪的編號；做到一半又送進來的話是同一個</summary>
    public string Id { get; set; } = "";
    /// <summary>退回幾次</summary>
    public int Back { get; set; }
    /// <summary>回覆打出來之後才查到、要它自己對的那幾句：下一句話交給它</summary>
    public string Later { get; set; } = "";
    /// <summary>這一輪交過的句子</summary>
    public HashSet<string> Given { get; set; } = [];
    public List<Left> Owed { get; set; } = [];
    /// <summary>動手之前記下了哪幾個專案（專案資料夾 → 記在哪個檔）、什麼時候記的；檢查過了才拿掉</summary>
    public Dictionary<string, string> Seen { get; set; } = [];
    public long Since { get; set; }

    /// <summary>從 JSON 讀回：接得上這一輪</summary>
    public static Round FromJson(JsonNode? node) => new()
    {
        Id = Json.Text(node, "id"), Back = Json.Number(node, "back", 0), Later = Json.Text(node, "later"), Since = Json.Long(node, "since", 0),
        Given = Json.Texts(node, "given").ToHashSet(),
        Owed = Json.List(node, "owed").Select(one => new Left(Json.Text(one, "project"), Json.Text(one, "key"), Json.Text(one, "file"))).ToList(),
        Seen = Json.Pairs(Json.Field(node, "seen")).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, "")),
    };

    /// <summary>字典轉 JSON：存這一輪的紀錄</summary>
    public static JsonObject Object(Dictionary<string, string> texts) => new(texts.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));

    /// <summary>寫成 JSON：下一個 hook 接著查</summary>
    public JsonObject ToJson() => new()
    {
        ["id"] = Id, ["back"] = Back, ["later"] = Later, ["since"] = Since, ["given"] = Json.Array(Given),
        ["owed"] = new JsonArray(Owed.Select(one => (JsonNode)new JsonObject { ["project"] = one.Project, ["key"] = one.Key, ["file"] = one.File }).ToArray()),
        ["seen"] = Object(Seen),
    };
}

/// <summary>一輪查出來的：寫錯要改的，和要 Claude 自己對的</summary>
internal sealed record Compared(List<Hit> Hits, List<Hit> Given);

/// <summary>動作照規則檢查：Claude 寫出來的東西照著規則，使用者不用自己一份一份看</summary>
internal sealed partial class Rounds(Place place, Checks checks)
{
    readonly Owed owed = new Handed(place).Owed;

    /// <summary>還沒改好的那一樣，欠帳叫什麼：拿來當檔名</summary>
    static string DebtOf(string project, string key) => "check-" + Checks.Mark(project + "｜" + key);

    /// <summary>一輪最多退回幾次：Claude Code 連續被擋 8 次就不聽了</summary>
    const int Most = 5;

    /// <summary>一種只列前幾樣的名字：一次改很多檔時，全列會蓋掉規則那一句</summary>
    const int Listed = 5;

    string Folder => place.In("rounds_dir");

    /// <summary>本輪紀錄路徑：每段對話各一份</summary>
    string PathOf(string session) => Path.Combine(Folder, session + ".json");

    /// <summary>這段對話的這一輪：次數和交過的從頭算，還沒檢查的、還沒改好的接著算</summary>
    Round Of(Happening happening, Talk talk)
    {
        var round = Round.FromJson(Disk.Json(PathOf(happening.Id)));
        var turn = Rule.First(happening.Turn, talk.Turn);
        return round.Id == turn ? round : new Round { Id = turn, Owed = round.Owed, Later = round.Later, Seen = round.Seen, Since = round.Since };
    }

    /// <summary>存本輪紀錄：下一個 hook 接著用</summary>
    void Keep(Happening happening, Round round) => Disk.Write(PathOf(happening.Id), Json.Line(round.ToJson()));

    // ---- 動手之前 ----

    /// <summary>記下專案原貌：之後看得出改了什麼；對話所在專案一定記，別的專案看得出會改到才記，免得算到別段對話的改動</summary>
    void Remember(Happening happening, Round round, IEnumerable<string> touching)
    {
        var opened = Projects.RootOf(place, Path.Combine(happening.Opened, "x"));
        foreach (var project in touching.Append(opened).Where(project => project.Length > 0 & !round.Seen.Keys.Any(seen => Shared.Folder.Same(seen, project))).DistinctBy(Shared.Folder.Key).ToList())
        {
            var file = Path.Combine(Folder, $"{happening.Id}.{Guid.NewGuid():N}.seen");
            round.Since = round.Seen.Count > 0 ? round.Since : DateTime.UtcNow.Ticks;
            Disk.Write(file, Json.Line(Round.Object(Files.Seen(place, project))));
            round.Seen[project] = file;
        }
    }

    /// <summary>做之前的檢查：要問使用者的先照規則對過，電腦產生的檔不會被手改</summary>
    public string Before(Happening happening, Talk talk, List<string> touching)
    {
        var round = Of(happening, talk);
        if (happening.Writes || happening.Runs)
        {
            Remember(happening, round, touching);
        }

        var target = Commands.Full(happening.Target, happening.Cwd);
        var beside = target.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Edge.Guard(() => Directory.GetFiles(Path.GetDirectoryName(target)!, "*.cs"), []).Select(Disk.Read) : [];
        List<Fact> facts = happening.Asks ? [new Fact("提問", "", "提問", "", "問使用者的話", "有")]
            : happening.Writes && happening.Target.Length > 0 ? [new Fact("寫檔", target, "檔", target, "是產生出來的", Fact.Yes(Sources.Generated(target, Disk.Read(target), beside)))]
            : [];
        var hits = checks.Compare(facts).ToLookup(hit => hit.Row.Then == Checks.Stops);
        var given = Once(round, hits[false]);
        Keep(happening, round);
        return Reply.Joined(Say("check_back_write", hits[true], Lines), Say("check_before", given, Lines));
    }

    // ---- 當下交的句子 ----

    /// <summary>組交付鍵：認出同一件事交過沒有</summary>
    static string Asked(Hit hit) => $"{hit.Fact.File}｜{hit.Key}｜{hit.Row.Find}";

    /// <summary>濾掉交過的項目：同一輪不重複提醒</summary>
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

    /// <summary>問句：看得出回覆是不是在問使用者</summary>
    [GeneratedRegex(@"[？?]$")]
    private static partial Regex Question();

    /// <summary>存好草稿：這一輪動過的檔現在就比，在打出定稿之前改好；連同寫回覆的那幾句一起交</summary>
    public string Drafted(Happening happening, Talk talk, string draft)
    {
        var round = Of(happening, talk);
        var (hits, given) = Compare(round);
        var fresh = Once(round, given);
        Keep(happening, round);
        return Reply.Joined(Say("check_back", hits, Lines), Say("check_give", fresh, Names),
            Moment(happening, talk, new Fact("回覆", "", "回覆", "", "交給使用者的字", draft), new Fact("回覆", "", "回覆", "", "在問使用者", Fact.Yes(Question().IsMatch(draft.Trim().Split('\n')[^1].Trim(' ', '*', '_', '）', ')'))))));
    }

    // ---- 一輪做完 ----

    /// <summary>比對本輪改動：找出不合規則和要 Claude 自己對的</summary>
    Compared Compare(Round round)
    {
        var found = new Compared([], []);
        foreach (var project in round.Seen.Keys.Concat(round.Owed.Select(one => one.Project)).DistinctBy(Shared.Folder.Key).Where(Directory.Exists))
        {
            var before = Json.Pairs(Disk.Json(round.Seen.GetValueOrDefault(project, "\0"))).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, ""));
            var now = Files.Seen(place, project);
            var changed = now.Keys.Where(file => round.Seen.ContainsKey(project) & (now[file] != before.GetValueOrDefault(file))).ToHashSet();
            changed.ExceptWith(Files.Brought(place, project, changed, new DateTime(round.Since, DateTimeKind.Utc)));
            var still = round.Owed.Where(one => Shared.Folder.Same(one.Project, project)).ToList();
            var looked = changed.Union(still.Select(one => one.File)).ToHashSet();
            List<Fact> after = [], old = [];
            if (looked.Count > 0)
            {
                after = Files.Facts(project, now, looked);
                old = Files.Facts("", before, [.. looked, .. before.Keys.Where(file => !now.ContainsKey(file))]);
            }

            var kept = still.Select(one => one.Key).ToHashSet();
            var touched = checks.Touched(after.Where(fact => changed.Contains(fact.File)), old).ToLookup(hit => hit.Row.Then == Checks.Stops);
            found.Hits.AddRange(touched[true].Concat(checks.Compare(after).Where(hit => kept.Contains(hit.Key))).DistinctBy(hit => hit.Key).Select(hit => hit with { Project = project }));
            found.Given.AddRange(touched[false]);
        }
        return found;
    }

    /// <summary>要結束回覆：寫錯的檔改好才結束；其他要交代的留到下一句話，已經打出來的回答不用重貼</summary>
    public string Done(Happening happening, Talk talk)
    {
        var round = Of(happening, talk);
        var (hits, all) = Compare(round);
        var most = hits.All(hit => round.Owed.Any(one => Same(one, hit))) ? 1 : Most;
        var back = (hits.Count > 0) & (round.Back < most);
        var given = Say("check_give", Once(round, all), Names);
        round.Back += Convert.ToInt32(back);
        if (!back)
        {
            round.Later = Reply.Joined(round.Later, given);
            foreach (var one in round.Owed.Where(one => !hits.Any(hit => Same(one, hit))))
            {
                owed.Drop(happening.Id, DebtOf(one.Project, one.Key));
            }

            foreach (var hit in hits.Where(hit => !round.Owed.Any(one => Same(one, hit))))
            {
                owed.Owe(happening.Id, DebtOf(hit.Project, hit.Key), [Reply.Fill(place.Say("check_line"), ("name", hit.Fact.Name), ("look", hit.Row.Look), ("file", Shared.Folder.Name(hit.Fact.File)))], place.Say("check_tell"), 0);
            }

            round.Owed = hits.Select(hit => new Left(hit.Project, hit.Key, hit.Fact.File)).ToList();
            foreach (var file in round.Seen.Values)
                Disk.Delete(file);
            round.Seen = [];
        }

        Keep(happening, round);
        return back ? Reply.Joined(Say("check_back", hits, Lines), given, place.Say("check_after")) : "";
    }

    /// <summary>上一則回覆打出來之後才查到的：這一則回覆之前對好</summary>
    public string Late(Happening happening, Talk talk)
    {
        var round = Of(happening, talk);
        var later = round.Later;
        round.Later = "";
        Keep(happening, round);
        return later;
    }

    /// <summary>是不是同一樣：上一輪留下來的不會當成新寫錯的</summary>
    static bool Same(Left one, Hit hit) => Shared.Folder.Same(one.Project, hit.Project) & (one.Key == hit.Key);

    /// <summary>有才講：把那幾句填進給 Claude 的字</summary>
    string Say(string name, IEnumerable<Hit> hits, Func<List<Hit>, string> shown) =>
        hits.Take(1).Select(_ => Reply.Fill(place.Say(name), ("lines", shown(hits.ToList())))).FirstOrDefault("");

    /// <summary>依規則分組排版：讓 Claude 看出違反哪一句</summary>
    string Under(IEnumerable<IGrouping<string, Hit>> says, Func<IGrouping<string, Hit>, IEnumerable<string>> shown) =>
        string.Join("\n\n", says.Select(group => Reply.Fill(place.Say("check_rule"), ("says", group.Key)) + "\n" + string.Join("\n", shown(group).Distinct().Select(line => "- " + line))));

    /// <summary>每一句規則底下，不合的一樣一行：哪個檔、叫什麼、看什麼、現在是什麼</summary>
    string Lines(List<Hit> hits) => Under(hits.GroupBy(hit => hit.Says), group => group.Select(hit =>
        string.Join("　", new[] { hit.Fact.File, Fact.Yes(hit.Fact.Name != hit.Fact.File, hit.Fact.Name), hit.Row.Look + Fact.Yes(hit.Fact.Value.Length > 0, "：" + hit.Fact.Value) }.Where(part => part.Length > 0))));

    /// <summary>列出要對的項目：太多時只列一部分</summary>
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
        if (round.Owed.Count > 0)
        {
            Disk.Write(PathOf(session), Json.Line(round.ToJson()));
        }
        else
        {
            Disk.Delete(PathOf(session));
        }
    }

    /// <summary>沒正常關掉的對話留下的：limit 之前的清掉</summary>
    public void Sweep(DateTime limit) => Disk.Sweep(Folder, "*", limit);
}
