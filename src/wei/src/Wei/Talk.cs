using System.Text.Json.Nodes;

namespace Wei;

/// <summary>還沒講完的功能：追蹤使用者還沒回應的改動</summary>
internal sealed class Pending
{
    /// <summary>專案資料夾</summary>
    public string Project { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>存進去的更新時間：之後又被改過（例：別段對話），就不算使用者回過的那一份</summary>
    public string Updated { get; set; } = "";
    /// <summary>還沒確定：使用者回了、Claude 記下他同意了才動工。不用等的是記下來了的，做完講改了哪一行</summary>
    public bool Waits { get; set; }
    /// <summary>這一輪是使用者本人回了才開始的：這時才能記下他同意了；下一輪不是他開始的，就不算</summary>
    public bool Answered { get; set; }
    /// <summary>他第一次回的時候，整份交代過 Claude 了</summary>
    public bool Handed { get; set; }

    /// <summary>判斷是同一功能：不重複記同一個</summary>
    public bool Is(string project, string name) => Folder.Same(Project, project) & string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>寫成 JSON：下一個 hook 接著等使用者回</summary>
    public JsonObject ToJson() => new() { ["project"] = Project, ["name"] = Name, ["updated"] = Updated, ["waits"] = Waits, ["answered"] = Answered, ["handed"] = Handed };

    /// <summary>從 JSON 讀回：接得上這個功能講到哪裡</summary>
    public static Pending FromJson(JsonNode? node) => new()
    {
        Project = Json.Text(node, "project"), Name = Json.Text(node, "name"), Updated = Json.Text(node, "updated"),
        Waits = Json.Flag(node, "waits"), Answered = Json.Flag(node, "answered"), Handed = Json.Flag(node, "handed"),
    };
}

/// <summary>這段對話手上有的功能：拿過、存過全文；版本是那時的更新時間，子 AI 拿的主對話看不到，版本是空的；Spared 是上一次查只回沒變，再查就交全文</summary>
internal sealed class Taken
{
    public string Project { get; init; } = "";
    public string Name { get; init; } = "";
    public string Updated { get; init; } = "";
    public bool Spared { get; set; }

    /// <summary>寫成 JSON：下一個 hook 知道手上有什麼</summary>
    public JsonObject ToJson() => new() { ["project"] = Project, ["name"] = Name, ["updated"] = Updated, ["spared"] = Spared };

    /// <summary>從 JSON 讀回：接得上手上有什麼</summary>
    public static Taken FromJson(JsonNode? node) => new() { Project = Json.Text(node, "project"), Name = Json.Text(node, "name"), Updated = Json.Text(node, "updated"), Spared = Json.Flag(node, "spared") };
}

/// <summary>送進來、還不知道是不是使用者本人打的一句話：那時的整段字、時間（兩種寫法，跟 Talk 的 Time、Iso 一樣）、對話檔的長度</summary>
internal sealed record Arrival(string Prompt, long Time, string Iso, long From)
{
    public static readonly Arrival None = new("", 0, "", 0);

    /// <summary>寫成 JSON：把使用者這句話留給下一個 hook</summary>
    public JsonObject ToJson() => new() { ["prompt"] = Prompt, ["time"] = Time, ["iso"] = Iso, ["from"] = From };

    /// <summary>從 JSON 讀回：接上一個 hook 記的話</summary>
    public static Arrival FromJson(JsonNode? node) => new(Json.Text(node, "prompt"), Json.Long(node, "time", 0), Json.Text(node, "iso"), Json.Long(node, "from", 0));
}

/// <summary>對話紀錄：跨 hook 記住查過什麼、改過什麼、還欠什麼</summary>
internal sealed class Talk
{
    const int SaidKept = 20000;

    public string Project { get; set; } = "";
    public string Prompt { get; set; } = "";
    /// <summary>使用者最後一句話送出的時間：Time 拿來比檔案的修改時間（0 是還沒打過字），Iso 是同一刻的 UTC 時間字，拿來比對話檔裡的時間</summary>
    public long Time { get; set; }
    public string Iso { get; set; } = "";

    /// <summary>送進過訊息：沒有的（對話跑到一半才載入這一版）不擋改檔</summary>
    public bool Started { get; set; }
    /// <summary>這一輪的編號</summary>
    public string Turn { get; set; } = "";
    /// <summary>開始這一輪的那句話，還沒認出是誰送的；認出來之後、不用認的是空的</summary>
    public Arrival Arrival { get; set; } = Arrival.None;
    /// <summary>這一輪不是使用者本人打字開始的，或做到一半別的對話傳了話進來：確定過的功能不能改</summary>
    public bool Outside { get; set; }
    /// <summary>看過功能目錄的專案</summary>
    public List<string> Looked { get; set; } = [];
    /// <summary>手上有全文的功能；對話被壓縮就清空，因為不在 Claude 眼前了</summary>
    public List<Taken> Got { get; set; } = [];
    /// <summary>最後拿、最後存、最後記下他同意的那個功能還沒確定的專案：這時改檔就是在做還沒確定的</summary>
    public List<string> Held { get; set; } = [];
    /// <summary>這一輪動過程式的專案</summary>
    public List<string> Worked { get; set; } = [];
    /// <summary>這段對話拿過、存過的功能：「名稱：目的」，回覆前拿來對目的</summary>
    public List<string> Read { get; set; } = [];
    /// <summary>這一輪第一次改之前的樣子（還沒有這個功能的，名稱以外是空的）；確定時間是空的，就是這一輪開始時還沒定</summary>
    public List<Was> Before { get; set; } = [];
    public List<Pending> Pending { get; set; } = [];
    /// <summary>使用者這一句話之前，Claude 講過的字（只留字，排版拿掉）</summary>
    public string Said { get; set; } = "";
    /// <summary>使用者這一句話之後，Claude 講的字</summary>
    public string Fresh { get; set; } = "";

    /// <summary>對話紀錄路徑：每段對話各一份</summary>
    public static string PathOf(Place place, string id) => Path.Combine(place.Talks, SafeName(id) + ".json");

    /// <summary>讀對話的紀錄：接得上這段對話上一次做到哪裡</summary>
    public static Talk Of(Place place, string id)
    {
        var node = Disk.Json(PathOf(place, id));
        return new Talk
        {
            Project = Json.Text(node, "project"),
            Prompt = Json.Text(node, "prompt"),
            Time = Json.Long(node, "time", 0),
            Iso = Json.Text(node, "iso"),
            Got = Json.List(node, "taken").Select(Taken.FromJson).ToList(),
            Started = Json.Flag(node, "started"),
            Turn = Json.Text(node, "turn"),
            Outside = Json.Flag(node, "outside"),
            Arrival = Arrival.FromJson(Json.Field(node, "arrival")),
            Looked = Json.Texts(node, "looked"),
            Held = Json.Texts(node, "held"),
            Worked = Json.Texts(node, "worked"),
            Read = Json.Texts(node, "read"),
            Before = Json.List(node, "before").Select(Was.FromJson).ToList(),
            Pending = Json.List(node, "features").Concat(Json.List(node, "pending").Where(one => Json.Flag(one, "waits") && Json.Flag(one, "shown"))).Select(Wei.Pending.FromJson).ToList(),
            Said = Json.Text(node, "said"),
            Fresh = Json.Text(node, "fresh"),
        };
    }

    /// <summary>寫對話的紀錄：下一個 hook 接得下去</summary>
    public void Write(Place place, string id)
    {
        Disk.Write(PathOf(place, id), Json.Line(new JsonObject
        {
            ["project"] = Project, ["prompt"] = Prompt, ["time"] = Time, ["iso"] = Iso,
            ["taken"] = new JsonArray(Got.Select(one => (JsonNode)one.ToJson()).ToArray()),
            ["started"] = Started, ["turn"] = Turn, ["outside"] = Outside, ["arrival"] = Arrival.ToJson(),
            ["looked"] = Json.Array(Looked), ["held"] = Json.Array(Held), ["worked"] = Json.Array(Worked), ["read"] = Json.Array(Read),
            ["before"] = new JsonArray(Before.Select(was => (JsonNode)was.ToJson()).ToArray()),
            ["features"] = new JsonArray(Pending.Select(entry => (JsonNode)entry.ToJson()).ToArray()),
            ["said"] = Said[Math.Max(0, Said.Length - SaidKept)..], ["fresh"] = Fresh[Math.Max(0, Fresh.Length - SaidKept)..],
        }));
    }

    /// <summary>對話編號拿來當檔名：只留英文字母、數字、- 和 _，其他換成 _</summary>
    public static string SafeName(string id) => new(id.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray());

    /// <summary>判斷清單有此專案：路徑寫法不同也認得</summary>
    public static bool Has(List<string> projects, string project) => projects.Any(one => Folder.Same(one, project));

    /// <summary>加入專案清單：不重複加</summary>
    public static void Add(List<string> projects, string project)
    {
        if (!Has(projects, project))
        {
            projects.Add(project);
        }
    }
}
