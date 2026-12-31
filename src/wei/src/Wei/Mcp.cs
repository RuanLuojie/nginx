using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>給 Claude 的工具：查 PLAN 和規則、改 PLAN、記下使用者同意了；都傳話給微服務</summary>
internal sealed class Mcp(Place? place)
{
    private const string ProjectText = "專案資料夾的完整路徑，例：D:\\work\\shop；每個專案都要照做的寫「共用」；PLAN 裡已經有、沒有資料夾的，寫它的名稱";
    private const string RulesName = "規則";
    private const string NameText = "功能名稱，照 search 查到的寫";

    /// <summary>開服務：開對話就開，使用者上次關掉的也再開起來；查的時候等它開好</summary>
    private readonly Task opening = Task.Run(() => place?.Link.Open());

    /// <summary>組工具宣告：讓 Claude 知道有什麼工具和參數</summary>
    private static JsonNode Tool(string name, string about, string[] needed, params (string Name, JsonObject Shape)[] inputs) => new JsonObject
    {
        ["name"] = name,
        ["description"] = about,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(inputs.Select(input => KeyValuePair.Create(input.Name, (JsonNode?)input.Shape))),
            ["required"] = Json.Array(needed),
        },
    };

    /// <summary>宣告文字參數：讓 Claude 知道要填什麼</summary>
    private static JsonObject Text(string about) => new() { ["type"] = "string", ["description"] = about };

    /// <summary>宣告字串清單參數：讓 Claude 知道要填什麼</summary>
    private static JsonObject Texts(string about) => new() { ["type"] = "array", ["description"] = about, ["items"] = new JsonObject { ["type"] = "string" } };

    /// <summary>好幾筆：每一筆要給哪幾欄</summary>
    private static JsonObject Cells(string about, params string[] fields) => new()
    {
        ["type"] = "array",
        ["description"] = about,
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(fields.Select(field => KeyValuePair.Create(field, (JsonNode?)new JsonObject { ["type"] = "string" }))),
            ["required"] = Json.Array(fields),
        },
    };

    /// <summary>服務 MCP 訊息：讓 Claude 在對話中使用工具；對話開著時換了版，工具有哪些、怎麼答都由換上的那一版決定</summary>
    public void Serve(TextReader input, Stream output)
    {
        void Send(string message)
        {
            lock (output)
            {
                output.Write(Encoding.UTF8.GetBytes(message + "\n"));
                output.Flush();
            }
        }

        var answering = place?.Installed.Newer(place.Plugin) ?? "";
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = place?.Installed.Watch(() =>
            {
                if (Interlocked.Exchange(ref answering, place.Installed.Newer(place.Plugin)) != answering)
                {
                    Send(Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/tools/list_changed" }));
                }
            });
        }
        catch (Full full)
        {
            place!.Write(full.Message);
        }

        while (input.ReadLine() is { } line)
        {
            var newer = place?.Installed.Newer(place.Plugin) ?? "";
            var reply = newer.Length == 0 ? Handle(line.Trim()) : place!.Installed.Passed(newer, ["mcp"], line + "\n")?.Trim();
            if (reply?.Length > 0)
            {
                Send(reply);
            }
            else if (newer.Length > 0 && Json.Field(Json.Parse(line), "id")?.DeepClone() is { } id)
            {
                Send(Error(id, -32603, place!.Say("unopened")));
            }
        }

        watcher?.Dispose();
    }

    /// <summary>回一個 MCP 訊息：讓 Claude 查改 PLAN，這個專案沒有的功能從共用找</summary>
    public string? Handle(string line)
    {
        if (line.Length == 0)
        {
            return null;
        }

        var message = Json.Parse(line);
        if (message is not JsonObject)
        {
            return message is null ? Error(null, -32700, "不是 JSON") : Error(null, -32600, "不是 JSON-RPC 訊息");
        }

        if (Json.Field(message, "id")?.DeepClone() is not { } id)
        {
            return null;
        }

        var parameters = Json.Field(message, "params");
        switch (Json.Text(message, "method"))
        {
            case "initialize":
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = Rule.First(Json.Text(parameters, "protocolVersion"), "2025-06-18"),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = true } },
                    ["serverInfo"] = new JsonObject { ["name"] = "wei", ["version"] = place?.Version ?? "" },
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
            {
                JsonArray tools =
                [
                    Tool("search", "查 PLAN；project 寫「規則」是查 wei 的規則，features 寫要看哪幾條的名稱。改專案的檔之前做兩次：1. 只給 project：交回功能目錄，每個功能寫名稱、目的、裡面有哪些項目；這個專案的、每個專案都要照做的（共用）都在裡面；"
                        + "2. 給 project 和 features：照目錄挑這次要做的那個功能，交回它的全部內容，照它做。每一筆是：#編號｜專案｜功能｜項目名稱｜內容｜使用者什麼時候定的（還沒定）｜更新時間。",
                        ["project"], ("project", Text(ProjectText)), ("features", Texts("要看哪幾個功能的內容，照目錄上的名稱寫，例：[\"登入\"]；不給就是看目錄"))),
                    Tool("plan_save", "在 PLAN 新增一個功能。每一筆怎麼寫照「PLAN」那一條規則。",
                        ["project", "name", "rows"], ("project", Text(ProjectText)), ("name", Text("功能名稱")),
                        ("rows", Cells("一樣東西一筆，細節用分號隔開：item 是項目名稱，content 是內容；要有一筆的 item 是「目的」，例：[{\"item\": \"目的\", \"content\": \"讓會員進站台\"}, {\"item\": \"鎖定\", \"content\": \"密碼連續輸錯三次，鎖這個帳號十分鐘\"}]", "item", "content"))),
                    Tool("plan_edit", "改 PLAN 裡已經有的功能：加、改、拿掉其中幾筆，目的也是一筆，名稱要改也用它。",
                        ["project", "name"], ("project", Text(ProjectText)), ("name", Text(NameText)), ("new_name", Text("新的功能名稱，不改就不給")), ("add", Cells("要加的", "item", "content")),
                        ("change", Cells("要改的：item 是項目名稱，from 照抄它現在的內容，content 是改成的字", "item", "from", "content")), ("delete", Cells("要拿掉的：item 和現在的 content 照抄", "item", "content"))),
                    Tool("plan_remove", "把一個功能從 PLAN 整個拿掉。使用者說不要這個功能時用。", ["project", "name"], ("project", Text(ProjectText)), ("name", Text(NameText))),
                    Tool("plan_agree", "記下使用者同意了這幾個功能，記了才算定、才能動工。",
                        ["project", "names"], ("project", Text(ProjectText)), ("names", Texts("他同意的功能名稱，照 search 查到的寫，例：[\"登入\"]"))),
                ];
                return Result(id, new JsonObject { ["tools"] = tools });
            }
            case "tools/call":
            {
                var tool = Json.Text(parameters, "name");
                var input = Json.Field(parameters, "arguments");
                if (tool is not ("search" or "plan_save" or "plan_edit" or "plan_remove" or "plan_agree"))
                {
                    return Error(id, -32602, "沒有這個工具");
                }

                string Answer(bool done, string text) => Result(id, new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = !done });

                if (place is null)
                {
                    return Answer(false, "找不到 wei 的資料放在哪裡");
                }

                opening.Wait();
                place.Forget();
                var features = Json.Texts(input, "features");
                if (tool == "search" && Json.Text(input, "project").Trim() == RulesName)
                {
                    var (rules, unread) = place.Link.Ask(new JsonObject { ["ask"] = "rules", ["features"] = Json.Array(features) });
                    var bodies = Json.List(rules).Select(rule => Json.Text(rule, "body")).ToList();
                    return unread.Length > 0 ? Answer(false, unread) : Answer(true, features.Count > 0 ? Rule.First(string.Join("\n\n---\n\n", bodies), "沒有這一條規則：先只給 project 看有哪幾條。") : string.Join("\n", bodies.Select(body => "- " + body.Split('\n')[0])));
                }

                if (Store.Read(place) is not { } book)
                {
                    return Answer(false, place.Failed);
                }

                var project = Projects.Resolve(place, book, Json.Text(input, "project"), Projects.Opened(Environment.CurrentDirectory));
                if (project.Length == 0)
                {
                    return Answer(false, $"找不到這個專案：「{Json.Text(input, "project")}」。project 要寫專案資料夾的完整路徑；PLAN 裡已經有、沒有資料夾的，寫它的名稱。");
                }

                var name = Projects.NameOf(book, project);
                if (tool == "search")
                {
                    if (features.Count > 0)
                    {
                        var (rows, unread) = place.Link.Ask(new JsonObject { ["ask"] = "pick", ["project"] = name, ["features"] = Json.Array(features) });
                        return unread.Length > 0 ? Answer(false, unread) : Answer(true, Rule.First(string.Join("\n", Json.List(rows).Select(line => Json.Value(line, ""))), "沒有這個功能：先只給 project 看目錄，照目錄上的名稱寫。"));
                    }

                    string Listed(string title, string from) => string.Join("\n", book.Rows.Where(row => Row.Alike(row.Project, from)).GroupBy(row => row.Feature, StringComparer.OrdinalIgnoreCase).Select(feature =>
                        $"- {feature.Key}：{feature.First().Aim}{(feature.First().Settled ? "" : "（使用者還沒定）")}\n  項目：{string.Join("、", feature.Where(row => row.Item != Row.Purpose).Select(row => row.Item))}")) is { Length: > 0 } lines ? title + "\n" + lines : "";
                    return Answer(true, Rule.First(Reply.Joined(Listed("這個專案的功能：", name), name == Row.Everywhere ? "" : Listed("每個專案都要照做的功能（共用）：", Row.Everywhere)), "還沒有任何功能。"));
                }

                if (tool == "plan_agree")
                {
                    var missing = Json.Texts(input, "names").Where(wanted => !book.Rows.Exists(row => Row.Alike(row.Project, name) && Row.Alike(row.Feature, wanted.Trim()))).Select(wanted => $"「{wanted}」：這個專案沒有這個功能").ToList();
                    return missing.Count == 0 ? Answer(true, "收到。") : Answer(false, string.Join("\n", missing));
                }

                var why = Store.Write(place, new JsonObject
                {
                    ["ask"] = tool["plan_".Length..],
                    ["project"] = name,
                    ["folder"] = Path.IsPathRooted(project) ? project : "",
                    ["feature"] = Json.Text(input, "name"),
                    ["rename"] = Json.Text(input, "new_name"),
                    ["add"] = Given(input, tool == "plan_save" ? "rows" : "add"),
                    ["change"] = Given(input, "change"),
                    ["delete"] = Given(input, "delete"),
                });
                return why.Length > 0 ? Answer(false, why) : Answer(true, tool == "plan_save" ? "存好了。" : tool == "plan_edit" ? "改好了。" : "拿掉了。");
            }
            case var method:
                return Error(id, -32601, "沒有這個方法：" + method);
        }
    }

    /// <summary>工具給的好幾筆：照服務要的欄位交出去</summary>
    private static JsonArray Given(JsonNode? input, string name) =>
        new([.. Json.List(input, name).Select(row => (JsonNode)new JsonObject { ["item"] = Json.Text(row, "item"), ["content"] = Json.Text(row, "content"), ["from"] = Json.Text(row, "from") })]);

    /// <summary>包成功回覆：符合 JSON-RPC 格式</summary>
    private static string Result(JsonNode id, JsonObject result) => Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

    /// <summary>包錯誤回覆：讓呼叫端知道做不到的原因</summary>
    private static string Error(JsonNode? id, int code, string text) =>
        Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } });
}
