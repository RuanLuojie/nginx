using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shared;

/// <summary>JSON 的讀寫：中文照原樣寫（不轉成 \uXXXX）；讀欄位時沒有、型別不對都交回預設值</summary>
internal static class Json
{
    /// <summary>寫成一行 JSON：中文不跳脫，方便人看和傳輸</summary>
    public static string Line(JsonNode node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>解析 JSON：格式壞掉時不中斷程式</summary>
    public static JsonNode? Parse(string text) => Edge.Guard(() => JsonNode.Parse(text), null);

    /// <summary>解析 JSON：格式壞掉時不中斷程式</summary>
    public static JsonNode? Parse(byte[] bytes) => Edge.Guard(() => JsonNode.Parse(bytes), null);

    /// <summary>取物件欄位：型態不對或缺欄位時安全略過</summary>
    public static JsonNode? Field(JsonNode? node, string name) =>
        (node as JsonObject)?[name];

    /// <summary>取值：型別不符時用備用值</summary>
    public static T Value<T>(JsonNode? node, T fallback) =>
        node is JsonValue value ? Edge.Guard(() => value.GetValue<T>(), fallback) : fallback;

    /// <summary>取文字欄位：缺欄位時當空字串</summary>
    public static string Text(JsonNode? node, string name) => Value(Field(node, name), "");

    /// <summary>取整數欄位：缺欄位時用備用值</summary>
    public static int Number(JsonNode? node, string name, int fallback) => Value(Field(node, name), fallback);

    /// <summary>取長整數欄位：放得下檔案大小和時間</summary>
    public static long Long(JsonNode? node, string name, long fallback) => Value(Field(node, name), fallback);

    /// <summary>取小數欄位：缺欄位時用備用值</summary>
    public static double Real(JsonNode? node, string name, double fallback) => Value(Field(node, name), fallback);

    /// <summary>取是非欄位：缺欄位時當否</summary>
    public static bool Flag(JsonNode? node, string name) => Value(Field(node, name), false);

    /// <summary>取清單：不是清單時當空的，可直接走訪</summary>
    public static JsonArray List(JsonNode? node) => node as JsonArray ?? [];

    /// <summary>取清單：不是清單時當空的，可直接走訪</summary>
    public static JsonArray List(JsonNode? node, string name) => List(Field(node, name));

    /// <summary>取字串清單：不用每處自己轉型</summary>
    public static List<string> Texts(JsonNode? node, string name) => List(node, name).Select(text => Value(text, "")).ToList();

    /// <summary>字串轉清單節點：方便放進回覆 JSON</summary>
    public static JsonArray Array(IEnumerable<string> texts) => new(texts.Select(text => (JsonNode)text).ToArray());

    /// <summary>走訪物件欄位：不是物件時不出錯</summary>
    public static IEnumerable<KeyValuePair<string, JsonNode?>> Pairs(JsonNode? node) =>
        node as JsonObject ?? [];
}
