using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>JSON 的讀寫：中文照原樣寫（不轉成 \uXXXX）；讀欄位時沒有、型別不對都交回預設值</summary>
internal static class Json
{
    public static string Pretty(JsonNode node) => Write(node, true);

    public static string Line(JsonNode node) => Write(node, false);

    static string Write(JsonNode node, bool indented)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>解開一段 JSON；不是 JSON 是 null</summary>
    public static JsonNode? Parse(string text) => Edge.Guard(() => JsonNode.Parse(text), null);

    public static JsonNode? Parse(byte[] bytes) => Edge.Guard(() => JsonNode.Parse(bytes), null);

    /// <summary>物件裡一個欄位的節點；node 不是物件、沒有這個欄位都是 null</summary>
    public static JsonNode? Field(JsonNode? node, string name) =>
        new[] { node as JsonObject }.Where(found => found != null).Select(found => found![name]).FirstOrDefault();

    /// <summary>一個值；不是這個型別（或是 null）就是 fallback</summary>
    public static T Value<T>(JsonNode? node, T fallback) =>
        new[] { node as JsonValue }.Where(found => found != null).Select(found => Edge.Guard(() => found!.GetValue<T>(), fallback)).FirstOrDefault(fallback)!;

    public static string Text(JsonNode? node, string name) => Value(Field(node, name), "");

    public static int Number(JsonNode? node, string name, int fallback) => Value(Field(node, name), fallback);

    public static long Long(JsonNode? node, string name, long fallback) => Value(Field(node, name), fallback);

    public static double Real(JsonNode? node, string name, double fallback) => Value(Field(node, name), fallback);

    public static bool Flag(JsonNode? node, string name) => Value(Field(node, name), false);

    /// <summary>清單；不是清單就是空的</summary>
    public static JsonArray List(JsonNode? node) => new[] { node as JsonArray }.Where(found => found != null).Select(found => found!).FirstOrDefault(new JsonArray());

    public static JsonArray List(JsonNode? node, string name) => List(Field(node, name));

    /// <summary>一格清單裡的每一段字</summary>
    public static List<string> Texts(JsonNode? node, string name) => List(node, name).Select(text => Value(text, "")).ToList();

    /// <summary>一段一段字寫成清單</summary>
    public static JsonArray Array(IEnumerable<string> texts) => new(texts.Select(text => (JsonNode)text).ToArray());

    /// <summary>物件的每一個欄位；不是物件就沒有</summary>
    public static IEnumerable<KeyValuePair<string, JsonNode?>> Pairs(JsonNode? node) =>
        new[] { node as JsonObject }.Where(found => found != null).SelectMany(found => found!);
}
