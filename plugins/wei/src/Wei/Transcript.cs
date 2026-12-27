using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>對話裡的一句：誰說的（使用者或 Claude）、說了什麼、這一句在對話檔裡結束在第幾個 byte、什麼時候說的、Claude 在這一句讀或改了哪些檔</summary>
internal sealed record Turn(bool User, string Text, long End, string At, IReadOnlyList<string> Files);

/// <summary>讀 Claude Code 的對話檔（一行一個 JSON）：只拿使用者自己說的話和 Claude 回答的字，工具的結果、系統塞的訊息不拿</summary>
internal static class Transcript
{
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
        end = Lines(path, offset, (bytes, at) => turns.AddRange(Parse(bytes, at)));
        return turns;
    }

    /// <summary>從第 offset 個 byte 起，把每一個完整的行（和它結束的位置）交給 each；一行一行讀，不整份放進記憶體。交回最後一個完整的行結束的位置</summary>
    public static long Lines(string path, long offset, Action<byte[], long> each)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var position = offset * Convert.ToInt64(offset <= stream.Length);
        stream.Position = position;
        var end = position;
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
                each(line.ToArray(), position);
                line.SetLength(0);
                end = position;
            }
            line.Write(buffer, from, read - from);
            position += read - from;
        }
        return end;
    }

    /// <summary>一列裡使用者自己打的字；不是使用者的列、系統塞的訊息是空的</summary>
    public static string SaidIn(JsonNode row) =>
        new[] { row }.Where(_ => (Json.Text(row, "type") == "user") & !Json.Flag(row, "isSidechain")).SelectMany(_ => Said(row, 0)).Select(turn => turn.Text).FirstOrDefault("");

    /// <summary>誰開始一輪的欄位裡，算使用者本人的：在對話框打的、用指令直接交給 Claude 的；沒有這個欄位的是舊版的 Claude Code</summary>
    static readonly HashSet<string> Person = ["", "human", "sdk"];

    /// <summary>這一輪是程式自己開始的（例：排程、/loop 到時間）：看對話檔裡這一輪的第一列；找不到那一列就當成使用者打的</summary>
    /// <param name="path">對話檔</param>
    /// <param name="offset">從第幾個 byte 找起：那句話送進來時對話檔的長度，那一列在它後面</param>
    /// <param name="turn">這一輪的編號</param>
    public static bool Automatic(string path, long offset, string turn) => Edge.Guard(() =>
    {
        var rows = new List<JsonNode>();
        var mark = Encoding.UTF8.GetBytes(turn);
        Lines(path, offset, (bytes, _) => rows.AddRange(new[] { bytes }.Where(line => (rows.Count == 0) & (line.AsSpan().IndexOf(mark) >= 0)).Select(Json.Parse)
            .Where(row => (Json.Text(row, "type") == "user") & (Json.Text(row, "promptId") == turn) & ((Json.Text(row, "turnOrigin") + Json.Text(row, "promptSource")).Length > 0)).Select(row => row!)));
        return rows.Any(row => !Person.Contains(Json.Text(row, "turnOrigin")) | (Json.Text(row, "promptSource") == "system"));
    }, false);

    static readonly HashSet<string> Writers = ["Write", "Edit", "MultiEdit", "NotebookEdit"];

    static readonly HashSet<string> FileTools = ["Read", .. Writers];

    /// <summary>一列裡用 Write、Edit 這類工具寫的檔</summary>
    public static IEnumerable<string> WrittenIn(JsonNode row) => FilesIn(row, Writers);

    static IEnumerable<string> FilesIn(JsonNode row, HashSet<string> tools) =>
        Json.List(Json.Field(Json.Field(row, "message"), "content")).Where(piece => (Json.Text(piece, "type") == "tool_use") & tools.Contains(Json.Text(piece, "name")))
            .Select(piece => Json.Field(piece, "input")).Select(input => Rule.First(Json.Text(input, "file_path"), Json.Text(input, "notebook_path"))).Where(file => file.Length > 0);

    /// <summary>一行變成一句（或沒有）：不是 JSON、子 AI 的對話都不要</summary>
    static IEnumerable<Turn> Parse(byte[] bytes, long end) =>
        new[] { Json.Parse(bytes) }.Where(row => (row is JsonObject) & !Json.Flag(row, "isSidechain"))
            .SelectMany(row => Rows.GetValueOrDefault(Json.Text(row, "type"), (_, _) => [])(row!, end));

    /// <summary>使用者自己說的：不是壓縮摘要、系統訊息、背景通知（origin 不是 human）；拿掉貼上的、引用的；空的不要</summary>
    static IEnumerable<Turn> Said(JsonNode row, long end) =>
        new[] { Words.OwnWords(Texts(row)) }
            .Where(said => (said.Length > 0) & Human(row))
            .Select(said => new Turn(true, said, end, Json.Text(row, "timestamp"), []));

    static bool Human(JsonNode row) =>
        new[] { "", "human" }.Contains(Json.Text(Json.Field(row, "origin"), "kind")) & !Json.Flag(row, "isCompactSummary") & !Json.Flag(row, "isMeta");

    static IEnumerable<Turn> Answered(JsonNode row, long end) =>
        new[] { new Turn(false, Texts(row).Trim(), end, Json.Text(row, "timestamp"), FilesIn(row, FileTools).ToList()) }.Where(turn => turn.Text.Length + turn.Files.Count > 0);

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
}
