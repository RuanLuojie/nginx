using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// 給 Claude 用的工具（MCP，一行一個 JSON-RPC 訊息）：查 PLAN（plan_list 列出功能、plan_get 拿全文）、改 PLAN（plan_save、plan_edit、plan_remove）、記下使用者同意了（plan_agree）、
/// 查某一條知識（knowledge_get）。工具只管資料檔；能不能改、要不要等使用者由 hook 管
/// </summary>
internal sealed class Mcp
{
    const string ProjectText = "專案資料夾的完整路徑，例：D:\\work\\shop";

    readonly Place? place;
    /// <summary>每個方法的回答；表裡沒有的方法回「沒有這個方法」</summary>
    readonly Dictionary<string, Func<JsonNode, JsonObject, string>> methods;
    /// <summary>每個工具：說明、要給的東西（名稱、型別、說明）、一定要給的、怎麼做；交回（做成了沒、要給 Claude 看的字）</summary>
    readonly Dictionary<string, (string About, (string Name, JsonObject Shape)[] Inputs, string[] Needed, Func<JsonNode?, (bool Done, string Text)> Run)> tools;

    /// <param name="place">位置；找不到就當資料檔是空的</param>
    public Mcp(Place? place)
    {
        this.place = place;
        methods = new()
        {
            ["initialize"] = (id, message) => Result(id, new JsonObject
            {
                ["protocolVersion"] = Rule.First(Json.Text(Json.Field(message, "params"), "protocolVersion"), "2025-06-18"),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "wei", ["version"] = "1.0.0" },
            }),
            ["ping"] = (id, _) => Result(id, new JsonObject()),
            ["tools/list"] = (id, _) => Result(id, new JsonObject { ["tools"] = new JsonArray(tools!.Select(tool => (JsonNode)Describe(tool.Key)).ToArray()) }),
            ["tools/call"] = (id, message) => Call(id, Json.Field(message, "params")),
        };
        var project = ("project", Shape("string", ProjectText));
        var name = ("name", Shape("string", "功能名稱，照 plan_list 列的寫"));
        tools = new()
        {
            ["plan_list"] = ("列出一個專案的 PLAN 有哪些功能：每個功能的名稱和目的，和使用者定過了沒。改這個專案的檔之前先用它，再用 plan_get 拿要做的那個功能的全文。",
                [project], ["project"], input => InProject(input, (book, found) => (true, Rule.First(string.Join("\n", Plans.Of(book, found).Select(plan => $"- {plan.Head}{State(plan)}")), "這個專案還沒有任何功能。")))),
            ["plan_get"] = ("用名稱拿 PLAN 裡功能的全文（目的、每一行內容、使用者定過了沒）。只拿這次要做的那幾個。",
                [project, ("names", Shape("array", "功能名稱，照 plan_list 列的寫，例：[\"登入\"]"))], ["project", "names"],
                input => InProject(input, (book, found) => (true, string.Join("\n\n", Json.Texts(input, "names").Select(wanted => Full(book, found, wanted)))))),
            ["plan_save"] = ("在 PLAN 新增一個功能。寫法照「PLAN」那一條規則。",
                [project, ("name", Shape("string", "功能名稱")), ("purpose", Shape("string", "目的：這個功能讓誰得到什麼")), ("lines", Shape("array", "內容，一行一條需求，例：[\"- 密碼：8–64 個字\"]"))],
                ["project", "name", "purpose", "lines"],
                input => Changing(input, (book, found) => Plans.Add(book, found, Json.Text(input, "name"), Json.Text(input, "purpose"), Json.Texts(input, "lines")), "存好了。")),
            ["plan_edit"] = ("改 PLAN 裡已經有的功能：加行、改行、刪行，名稱、目的要改也用它。要改、要刪的那一行照抄原本的字。",
                [project, name, ("new_name", Shape("string", "新的功能名稱，不改就不給")), ("purpose", Shape("string", "新的目的，不改就不給")),
                 ("add", Shape("array", "要加在最後的行")), ("delete", Shape("array", "要刪的行，照抄原本的字")), ("change", Pairs())],
                ["project", "name"],
                input => Changing(input, (book, found) => Plans.Edit(book, found, Json.Text(input, "name"), Json.Text(input, "new_name"), Json.Text(input, "purpose"), Json.Texts(input, "add"),
                    Json.List(input, "change").Select(change => (Json.Text(change, "from"), Json.Text(change, "to"))).ToList(), Json.Texts(input, "delete")), "改好了。")),
            ["plan_remove"] = ("把一個功能從 PLAN 整個拿掉。使用者說不要這個功能時用。",
                [project, name], ["project", "name"], input => Changing(input, (book, found) => Plans.Remove(book, found, Json.Text(input, "name")), "拿掉了。")),
            ["plan_agree"] = ("記下使用者同意了這幾個功能，記了才算確定、才能動工。他本人看過、這一輪回的那句話是同意時才用；他在問、說先不要就不用。他要改內容才同意的，先用 plan_edit 改好再用。",
                [project, ("names", Shape("array", "他同意的功能名稱，照 plan_list 列的寫，例：[\"登入\"]"))], ["project", "names"],
                input => InProject(input, (book, found) =>
                {
                    // 確定時間由 hook 寫，因為工具看不到使用者回過沒有
                    var missing = Json.Texts(input, "names").Where(wanted => Plans.Find(book, found, wanted) == null).Select(wanted => $"「{wanted}」：這個專案沒有這個功能").ToList();
                    return (missing.Count == 0, Rule.First(string.Join("\n", missing), "收到。"));
                })),
            ["knowledge_get"] = ("用編號或名稱查知識庫的某一條，交回編號、專案、名稱、答案；同一個名稱在好幾個專案都有時都交回；找不到時回「沒有這一條」。" +
                    "讀改檔案前會自動拿到最像的幾條（前面有 #編號），要再看某一條、或找沒有自動給的時用這個。知識從之前的對話整理出來，跟現在的程式或使用者剛說的不一致時，以現在的為準。",
                [("ids", Shape("array", "知識編號，例：[2, 7]", "integer")), ("names", Shape("array", "知識名稱，例：[\"回覆\"]"))], [], input => (true, Knowledge(input))),
        };
    }

    static JsonObject Shape(string type, string about, string item = "string")
    {
        var shape = new JsonObject { ["type"] = type, ["description"] = about };
        Rule.Pick(type == "array", () => shape["items"] = new JsonObject { ["type"] = item }, Rule.Nothing);
        return shape;
    }

    static JsonObject Pairs() => new()
    {
        ["type"] = "array",
        ["description"] = "要改的行：from 照抄原本那一行，to 是改成的字；要在某一行後面插一行，to 寫那一行、換行、新的一行",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["from"] = new JsonObject { ["type"] = "string" }, ["to"] = new JsonObject { ["type"] = "string" } },
            ["required"] = new JsonArray("from", "to"),
        },
    };

    /// <summary>一直讀訊息、回答，讀到結束為止；空行、通知不回</summary>
    public void Serve(TextReader input, Stream output)
    {
        for (var line = input.ReadLine(); line != null; line = input.ReadLine())
            foreach (var reply in new[] { Handle(line.Trim()) }.Where(reply => reply != null))
            {
                output.Write(Encoding.UTF8.GetBytes(reply + "\n"));
                output.Flush();
            }
    }

    /// <summary>回一個訊息；空行、通知（沒有 id）不回</summary>
    public string? Handle(string line)
    {
        var message = Json.Parse(line);
        var id = new[] { Json.Field(message, "id") }.Where(found => found != null).Select(found => found!.DeepClone()).FirstOrDefault();
        // 照順序第一個符合的：空行不回、不是 JSON、不是物件、通知不回、照方法回答
        return new (bool When, Func<string?> Reply)[]
            {
                (line.Length == 0, () => null),
                (message == null, () => Error(null, -32700, "不是 JSON")),
                (message is not JsonObject, () => Error(null, -32600, "不是 JSON-RPC 訊息")),
                (id == null, () => null),
            }
            .Where(rule => rule.When).Select(rule => rule.Reply).DefaultIfEmpty(() => Answer(id!, (JsonObject)message!)).First()();
    }

    string Answer(JsonNode id, JsonObject message)
    {
        var method = Json.Text(message, "method");
        return methods.GetValueOrDefault(method, (_, _) => Error(id, -32601, "沒有這個方法：" + method))(id, message);
    }

    JsonObject Describe(string name)
    {
        var (about, inputs, needed, _) = tools[name];
        var properties = new JsonObject();
        foreach (var (input, shape) in inputs)
            properties[input] = shape.DeepClone();
        return new() { ["name"] = name, ["description"] = about, ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = Json.Array(needed) } };
    }

    string Call(JsonNode id, JsonNode? parameters)
    {
        var name = Json.Text(parameters, "name");
        return Rule.Pick(tools.ContainsKey(name), () =>
        {
            var (done, text) = tools[name].Run(Json.Field(parameters, "arguments"));
            return Result(id, new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = !done });
        }, () => Error(id, -32602, "沒有這個工具"));
    }

    // ---- PLAN ----

    Book Current() => Rule.Pick(place != null, () => Store.ReadOrEmpty(place!), () => new Book());

    static string State(Plan plan) => new Dictionary<bool, string> { [true] = "（使用者還沒定）", [false] = "" }[plan.Confirmed.Length == 0];

    static string Full(Book book, string project, string name) => new[] { Plans.Find(book, project, name) }.Where(plan => plan != null)
        .Select(plan => plan!.Block + "\n" + new Dictionary<bool, string> { [true] = "（使用者還沒定：先講給他看，他回了、那句話是同意，用 plan_agree 記下來才動工）", [false] = "（使用者定過了）" }[plan.Confirmed.Length == 0])
        .FirstOrDefault($"「{name}」：這個專案沒有這個功能");

    (bool, string) InProject(JsonNode? input, Func<Book, string, (bool, string)> work)
    {
        var book = Current();
        var given = Json.Text(input, "project");
        var project = Rule.Pick(place != null, () => Projects.Resolve(place!, book, given, Projects.Opened(Environment.CurrentDirectory)), () => "");
        return Rule.Pick(project.Length > 0, () => work(book, project), () => (false, $"找不到這個專案：「{given}」。project 要寫專案資料夾的完整路徑。"));
    }

    (bool, string) Changing(JsonNode? input, Func<Book, string, Change> work, string done) => InProject(input, (_, project) =>
    {
        var change = Store.Change(place!, book => work(book, project));
        return (change.Why.Length == 0, new (bool When, string Text)[] { (change.Why.Length > 0, change.Why), (change.Changed, done) }.Where(row => row.When).Select(row => row.Text).FirstOrDefault("跟原本一樣，沒有改。"));
    });

    // ---- 知識 ----

    /// <summary>照編號、名稱找知識，每一個交回整條（同名的每一條都交回）或「沒有這一條」；兩樣都沒給就說沒給</summary>
    string Knowledge(JsonNode? input)
    {
        var items = Current().Items;
        var parts = Json.List(input, "ids").Select(value => Json.Value(value, 0)).Select(number => items.Where(item => item.Id == number).Select(item => item.Render()).FirstOrDefault($"#{number}：沒有這一條"))
            .Concat(Json.Texts(input, "names").Select(name => name.Trim()).Where(name => name.Length > 0)
                .Select(name => Rule.First(string.Join("\n\n", items.Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).Select(item => item.Render())), $"「{name}」：沒有這一條")));
        return Rule.First(string.Join("\n\n", parts), "沒有給編號（ids）或知識名稱（names）。");
    }

    static string Result(JsonNode id, JsonObject result) => Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

    static string Error(JsonNode? id, int code, string text) =>
        Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } });
}
