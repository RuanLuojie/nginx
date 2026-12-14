using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>
/// 給 Claude 用的工具（MCP，一行一個 JSON-RPC 訊息）：knowledge_get 用編號或名稱查某一條知識，找不到時回「沒有這一條」
/// </summary>
internal sealed class Mcp
{
    const string Tool = "knowledge_get";

    readonly Func<Book> book;
    /// <summary>每個方法的回答；表裡沒有的方法回「沒有這個方法」</summary>
    readonly Dictionary<string, Func<JsonNode, JsonObject, string>> methods;

    /// <summary>建立工具</summary>
    /// <param name="book">讀知識庫的方法（每次查都重讀）</param>
    public Mcp(Func<Book> book)
    {
        this.book = book;
        methods = new()
        {
            ["initialize"] = (id, message) => Result(id, new JsonObject
            {
                ["protocolVersion"] = Rule.First(Json.Text(Json.Field(message, "params"), "protocolVersion"), "2025-06-18"),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "ssot-knowledge", ["version"] = "1.0.0" },
            }),
            ["ping"] = (id, _) => Result(id, new JsonObject()),
            ["tools/list"] = (id, _) => Result(id, new JsonObject { ["tools"] = new JsonArray(Describe()) }),
            ["tools/call"] = (id, message) => Call(id, Json.Field(message, "params")),
        };
    }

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

    static JsonObject Describe() => new()
    {
        ["name"] = Tool,
        ["description"] = "用編號或知識名稱查 ssot 知識庫裡的某一條知識，交回整條（編號、專案、知識名稱、知識目的、內容）；同一個名稱有好幾條時都交回；找不到時回「沒有這一條」。" +
                          "讀改檔案前會自動拿到相關的知識（前面有 #編號），要再看某一條、或找沒有自動給的知識時用這個。知識從之前的對話整理出來，跟現在的程式或使用者剛說的不一致時，以現在的為準。",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["ids"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["description"] = "知識編號，例：[2, 7]" },
                ["names"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "知識名稱，例：[\"登入\"]" },
            },
        },
    };

    /// <summary>呼叫工具：照編號、名稱找知識，每一個交回整條（同名的每一條都交回）或「沒有這一條」；兩樣都沒給就說沒給</summary>
    string Call(JsonNode id, JsonNode? parameters)
    {
        var arguments = Json.Field(parameters, "arguments");
        var ids = Json.List(arguments, "ids").Select(value => Json.Value(value, 0)).ToList();
        var names = Json.List(arguments, "names").Select(value => Json.Value(value, "").Trim()).Where(name => name.Length > 0).ToList();
        return Rule.Pick(Json.Text(parameters, "name") == Tool, () =>
        {
            var items = Rule.Pick(ids.Count + names.Count > 0, () => book().Items, () => new List<Item>());
            var parts = ids.Select(number => items.Where(item => item.Id == number).Select(item => item.Render()).FirstOrDefault($"#{number}：沒有這一條"))
                .Concat(names.Select(name => Rule.First(string.Join("\n\n", items.Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).Select(item => item.Render())), $"「{name}」：沒有這一條")));
            var text = Rule.First(string.Join("\n\n", parts), "沒有給編號（ids）或知識名稱（names）。");
            return Result(id, new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) });
        }, () => Error(id, -32602, "沒有這個工具"));
    }

    static string Result(JsonNode id, JsonObject result) => Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

    static string Error(JsonNode? id, int code, string text) =>
        Json.Line(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } });
}
