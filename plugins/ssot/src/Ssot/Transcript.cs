using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>對話裡的一句：誰說的（使用者或 Claude）、說了什麼、這一句在對話檔裡結束在第幾個 byte</summary>
internal sealed record Turn(bool User, string Text, long End);

/// <summary>讀 Claude Code 的對話檔（一行一個 JSON）：只拿使用者自己說的話和 Claude 回答的字，工具的結果、系統塞的訊息不拿</summary>
internal static class Transcript
{
    /// <summary>交給背景 AI 時標明誰說的</summary>
    static readonly Dictionary<bool, string> Speaker = new() { [true] = "使用者：\n", [false] = "Claude：\n" };

    /// <summary>每一種列怎麼變成一句：使用者說的、Claude 回答的；其他種類的列不要</summary>
    static readonly Dictionary<string, Func<JsonNode, long, IEnumerable<Turn>>> Rows = new()
    {
        ["user"] = Said,
        ["assistant"] = Answered,
    };

    /// <summary>從第 offset 個 byte 讀到檔尾（只讀完整的行；offset 超過檔案長度就從頭讀），交回每一句和讀到哪裡</summary>
    /// <param name="path">對話檔</param>
    /// <param name="offset">上次整理到的位置</param>
    /// <param name="end">讀到哪裡（最後一個完整的行結束的位置）</param>
    public static List<Turn> Read(string path, long offset, out long end)
    {
        var turns = new List<Turn>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var position = offset * Convert.ToInt64(offset <= stream.Length);
        stream.Position = position;
        end = position;
        var line = new MemoryStream();
        var buffer = new byte[1 << 16];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            var from = 0;
            foreach (var at in Enumerable.Range(0, read).Where(at => buffer[at] == '\n'))
            {
                line.Write(buffer, from, at - from);
                position += at - from + 1;
                from = at + 1;
                turns.AddRange(Parse(line.ToArray(), position));
                line.SetLength(0);
                end = position;
            }
            line.Write(buffer, from, read - from);
            position += read - from;
        }
        return turns;
    }

    /// <summary>一行變成一句（或沒有）：不是 JSON、子 AI 的對話都不要</summary>
    static IEnumerable<Turn> Parse(byte[] bytes, long end) =>
        new[] { Json.Parse(bytes) }.Where(row => (row is JsonObject) & !Json.Flag(row, "isSidechain"))
            .SelectMany(row => Rows.GetValueOrDefault(Json.Text(row, "type"), (_, _) => [])(row!, end));

    /// <summary>使用者自己說的：不是壓縮摘要、系統訊息、背景通知（origin 不是 human）；拿掉貼上的、引用的；空的不要</summary>
    static IEnumerable<Turn> Said(JsonNode row, long end) =>
        new[] { Words.OwnWords(Texts(row)) }
            .Where(said => (said.Length > 0) & Human(row))
            .Select(said => new Turn(true, said, end));

    static bool Human(JsonNode row) =>
        new[] { "", "human" }.Contains(Json.Text(Json.Field(row, "origin"), "kind")) & !Json.Flag(row, "isCompactSummary") & !Json.Flag(row, "isMeta");

    static IEnumerable<Turn> Answered(JsonNode row, long end) =>
        new[] { Texts(row).Trim() }.Where(answered => answered.Length > 0).Select(answered => new Turn(false, answered, end));

    /// <summary>一則訊息裡的字：內容是字串就是它，是清單就接起每一段 type 是 text 的</summary>
    static string Texts(JsonNode row)
    {
        var content = Json.Field(Json.Field(row, "message"), "content");
        return Json.Value(content, "") + string.Join("\n", Json.List(content).Where(piece => Json.Text(piece, "type") == "text").Select(piece => Json.Text(piece, "text")));
    }

    /// <summary>
    /// 切成好幾塊交給背景 AI：照順序，每塊不超過 limit 個字；只在使用者講的話前面切，不把一輪切成兩半（一輪本身太長就自己一塊）
    /// </summary>
    public static List<List<Turn>> Chunks(List<Turn> turns, int limit)
    {
        var chunks = new List<List<Turn>>();
        var current = new List<Turn>();
        var size = 0;
        foreach (var round in Rounds(turns))
        {
            var length = round.Sum(turn => turn.Text.Length);
            var full = (current.Count > 0) & (size + length > limit);
            chunks.AddRange(new[] { current }.Where(_ => full));
            current = Rule.Pick(full, () => new List<Turn>(), () => current);
            size = size * Convert.ToInt32(!full) + length;
            current.AddRange(round);
        }
        chunks.AddRange(new[] { current }.Where(chunk => chunk.Count > 0));
        return chunks;
    }

    /// <summary>一輪一輪分開：一輪從使用者講的一句開始，到下一句使用者講的話之前</summary>
    public static List<List<Turn>> Rounds(List<Turn> turns)
    {
        var round = 0;
        return turns.Select(turn => (Turn: turn, Round: round += Convert.ToInt32(turn.User)))
            .GroupBy(pair => pair.Round)
            .Select(group => group.Select(pair => pair.Turn).ToList())
            .ToList();
    }

    /// <summary>交給背景 AI 的對話：一句一段，標明誰說的</summary>
    public static string Render(IEnumerable<Turn> turns) => string.Join("\n\n", turns.Select(turn => Speaker[turn.User] + turn.Text));
}
