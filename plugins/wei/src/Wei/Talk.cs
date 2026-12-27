using System.Text.Json.Nodes;

namespace Wei;

/// <summary>這段對話改過、還沒跟使用者講完的一個功能</summary>
internal sealed class Pending
{
    /// <summary>專案資料夾</summary>
    public string Project { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>存進去的更新時間：之後又被改過（例：別段對話），就不算使用者回過的那一份</summary>
    public string Updated { get; set; } = "";
    /// <summary>這一句話之後多了、改了的行（連第一行「名稱：目的」）；只有拿掉的，就是拿掉的那幾行</summary>
    public List<string> Lines { get; set; } = [];
    /// <summary>還沒確定：使用者回了、Claude 記下他同意了才動工。不用等的是記下來了的，做完講改了哪一行</summary>
    public bool Waits { get; set; }
    /// <summary>回覆講過了</summary>
    public bool Shown { get; set; }
    /// <summary>這一輪是使用者本人回了才開始的：這時才能記下他同意了；下一輪不是他開始的，就不算</summary>
    public bool Answered { get; set; }
    /// <summary>他第一次回的時候，整份交代過 Claude 了</summary>
    public bool Handed { get; set; }

    public bool Is(string project, string name) => Folder.Same(Project, project) & string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    public JsonObject ToJson() => new() { ["project"] = Project, ["name"] = Name, ["updated"] = Updated, ["lines"] = Json.Array(Lines), ["waits"] = Waits, ["shown"] = Shown, ["answered"] = Answered, ["handed"] = Handed };

    public static Pending FromJson(JsonNode? node) => new()
    {
        Project = Json.Text(node, "project"), Name = Json.Text(node, "name"), Updated = Json.Text(node, "updated"),
        Lines = Json.Texts(node, "lines"), Waits = Json.Flag(node, "waits"), Shown = Json.Flag(node, "shown"), Answered = Json.Flag(node, "answered"), Handed = Json.Flag(node, "handed"),
    };
}

/// <summary>送進來、還不知道是不是使用者本人打的一句話：那時的整段字、時間（兩種寫法，跟 Talk 的 Time、Iso 一樣）、對話檔的長度</summary>
internal sealed record Arrival(string Prompt, long Time, string Iso, long From)
{
    public static readonly Arrival None = new("", 0, "", 0);

    public JsonObject ToJson() => new() { ["prompt"] = Prompt, ["time"] = Time, ["iso"] = Iso, ["from"] = From };

    public static Arrival FromJson(JsonNode? node) => new(Json.Text(node, "prompt"), Json.Long(node, "time", 0), Json.Text(node, "iso"), Json.Long(node, "from", 0));
}

/// <summary>
/// 一段對話的紀錄（talks/&lt;對話編號&gt;.json）。查知識用的：開在哪個資料夾、上一次碰到的專案、使用者最後一句話、給過哪幾條知識。
/// 先定才動工用的：查過 PLAN 的專案、這一輪動過程式的專案、這一句話之前每個功能的樣子、還沒講完的功能、Claude 講過的字
/// </summary>
internal sealed class Talk
{
    const int SaidKept = 20000;

    public string Project { get; set; } = "";
    /// <summary>這段對話上一次讀改的檔在哪個專案（還不知道是空的）</summary>
    public string Working { get; set; } = "";
    public string Prompt { get; set; } = "";
    /// <summary>使用者最後一句話送出的時間：Time 拿來比檔案的修改時間（0 是還沒打過字），Iso 是同一刻的 UTC 時間字，拿來比對話檔裡的時間</summary>
    public long Time { get; set; }
    public string Iso { get; set; } = "";
    /// <summary>這一句話之後撞過草稿沒</summary>
    public bool Collided { get; set; }
    /// <summary>使用者最近兩句話，各是不是 /wei:style 開頭</summary>
    public List<bool> Styles { get; set; } = [];
    /// <summary>給過的知識：編號 → 給的時候的更新時間</summary>
    public Dictionary<int, string> Given { get; set; } = [];
    /// <summary>這一句話找過知識的資料夾 → 那個資料夾裡的檔在哪個專案；換一句話、資料檔改了、對話被壓縮就重找</summary>
    public Dictionary<string, string> Sought { get; set; } = [];
    /// <summary>找知識時的那句話和資料檔的樣子</summary>
    public string Seeking { get; set; } = "";

    /// <summary>送進過訊息：沒有的（對話跑到一半才載入這一版）不擋改檔</summary>
    public bool Started { get; set; }
    /// <summary>這一輪的編號</summary>
    public string Turn { get; set; } = "";
    /// <summary>開始這一輪的那句話，還沒認出是誰送的；認出來之後、不用認的是空的</summary>
    public Arrival Arrival { get; set; } = Arrival.None;
    /// <summary>這一輪不是使用者本人打字開始的，或做到一半別的對話傳了話進來：確定過的功能不能改</summary>
    public bool Outside { get; set; }
    /// <summary>列過功能的專案、拿過（或存過）某個功能全文的專案；對話被壓縮就清空，因為全文已經不在 Claude 眼前</summary>
    public List<string> Looked { get; set; } = [];
    public List<string> Got { get; set; } = [];
    /// <summary>最後拿、最後存、最後記下他同意的那個功能還沒確定的專案：這時改檔就是在做還沒確定的</summary>
    public List<string> Held { get; set; } = [];
    /// <summary>這一輪動過程式的專案</summary>
    public List<string> Worked { get; set; } = [];
    /// <summary>這段對話拿過、存過的功能：「名稱：目的」，回覆前拿來對目的</summary>
    public List<string> Read { get; set; } = [];
    /// <summary>這一輪第一次改之前的樣子（還沒有這個功能的，名稱以外是空的）；確定時間是空的，就是這一輪開始時還沒定</summary>
    public List<Plan> Before { get; set; } = [];
    public List<Pending> Pending { get; set; } = [];
    /// <summary>使用者這一句話之前，Claude 講過的字（只留字，排版拿掉）</summary>
    public string Said { get; set; } = "";
    /// <summary>使用者這一句話之後，Claude 講的字</summary>
    public string Fresh { get; set; } = "";

    public static string PathOf(Place place, string id) => Path.Combine(place.Talks, SafeName(id) + ".json");

    /// <summary>讀一段對話的紀錄；沒有、讀不到就是新的</summary>
    public static Talk Of(Place place, string id)
    {
        var node = Disk.Json(PathOf(place, id));
        return new Talk
        {
            Project = Json.Text(node, "project"),
            Working = Json.Text(node, "working"),
            Prompt = Json.Text(node, "prompt"),
            Given = Json.Pairs(Json.Field(node, "given")).ToDictionary(pair => Edge.Guard(() => int.Parse(pair.Key), 0), pair => Json.Value(pair.Value, "")),
            Sought = Json.Pairs(Json.Field(node, "sought")).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, "")),
            Seeking = Json.Text(node, "seeking"),
            Time = Json.Long(node, "time", 0),
            Iso = Json.Text(node, "iso"),
            Collided = Json.Flag(node, "collided"),
            Styles = Json.List(node, "styles").Select(flag => Json.Value(flag, false)).ToList(),
            Got = Json.Texts(node, "got"),
            Started = Json.Flag(node, "started"),
            Turn = Json.Text(node, "turn"),
            Outside = Json.Flag(node, "outside"),
            Arrival = Arrival.FromJson(Json.Field(node, "arrival")),
            Looked = Json.Texts(node, "looked"),
            Held = Json.Texts(node, "held"),
            Worked = Json.Texts(node, "worked"),
            Read = Json.Texts(node, "read"),
            Before = Json.List(node, "before").Select(Plan.FromJson).ToList(),
            Pending = Json.List(node, "pending").Select(Wei.Pending.FromJson).ToList(),
            Said = Json.Text(node, "said"),
            Fresh = Json.Text(node, "fresh"),
        };
    }

    public void Write(Place place, string id)
    {
        var given = new JsonObject();
        foreach (var (item, updated) in Given)
            given[item.ToString()] = updated;
        var sought = new JsonObject();
        foreach (var (folder, working) in Sought)
            sought[folder] = working;
        Disk.Write(PathOf(place, id), Json.Line(new JsonObject
        {
            ["project"] = Project, ["working"] = Working, ["prompt"] = Prompt, ["time"] = Time, ["iso"] = Iso, ["collided"] = Collided,
            ["styles"] = new JsonArray(Styles.Select(flag => (JsonNode)flag).ToArray()), ["got"] = Json.Array(Got),
            ["given"] = given, ["sought"] = sought, ["seeking"] = Seeking, ["started"] = Started, ["turn"] = Turn, ["outside"] = Outside, ["arrival"] = Arrival.ToJson(),
            ["looked"] = Json.Array(Looked), ["held"] = Json.Array(Held), ["worked"] = Json.Array(Worked), ["read"] = Json.Array(Read),
            ["before"] = new JsonArray(Before.Select(plan => (JsonNode)plan.ToJson()).ToArray()),
            ["pending"] = new JsonArray(Pending.Select(entry => (JsonNode)entry.ToJson()).ToArray()),
            ["said"] = Said[Math.Max(0, Said.Length - SaidKept)..], ["fresh"] = Fresh[Math.Max(0, Fresh.Length - SaidKept)..],
        }));
    }

    /// <summary>對話編號拿來當檔名：只留英文字母、數字、- 和 _，其他換成 _</summary>
    public static string SafeName(string id) => new(id.Select(c => new Dictionary<bool, char> { [true] = c, [false] = '_' }[char.IsAsciiLetterOrDigit(c) | (c == '-') | (c == '_')]).ToArray());

    /// <summary>這個專案在不在清單裡</summary>
    public static bool Has(List<string> projects, string project) => projects.Any(one => Folder.Same(one, project));

    /// <summary>清單加上這個專案，有了就不重複加</summary>
    public static void Add(List<string> projects, string project) => projects.AddRange(new[] { project }.Where(one => !Has(projects, one)));
}
