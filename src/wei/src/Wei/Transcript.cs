using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>對話檔：知道使用者自己打了什麼、Claude 寫了哪些檔</summary>
internal static class Transcript
{
    /// <summary>讀對話檔：再長的對話也讀得完，寫到一半的那一行留到下次</summary>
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

    /// <summary>使用者打的字：分得出他自己打的，和貼上的、系統塞的</summary>
    public static string SaidIn(JsonNode row)
    {
        var typed = (Json.Text(row, "type") == "user") & new[] { "", "human" }.Contains(Json.Text(Json.Field(row, "origin"), "kind"))
            & !new[] { "isSidechain", "isCompactSummary", "isMeta" }.Any(flag => Json.Flag(row, flag));
        var content = Json.Field(Json.Field(row, "message"), "content");
        var texts = Json.List(content).Where(piece => Json.Text(piece, "type") == "text").Select(piece => Json.Text(piece, "text"));
        return typed ? Words.OwnWords(Json.Value(content, "") + string.Join("\n", texts)) : "";
    }

    /// <summary>使用者本人：在對話框打的、用指令直接交給 Claude 的</summary>
    static readonly HashSet<string> Person = ["", "human", "sdk"];

    /// <summary>自己開始的一輪：排程、定時開始的不當成使用者說的話</summary>
    public static bool Automatic(string path, long offset, string turn) => Edge.Guard(() =>
    {
        var rows = new List<JsonNode>();
        var mark = Encoding.UTF8.GetBytes(turn);
        Lines(path, offset, (bytes, _) => rows.AddRange(new[] { bytes }.Where(line => (rows.Count == 0) & (line.AsSpan().IndexOf(mark) >= 0)).Select(Json.Parse)
            .Where(row => (Json.Text(row, "type") == "user") & (Json.Text(row, "promptId") == turn) & ((Json.Text(row, "turnOrigin") + Json.Text(row, "promptSource")).Length > 0)).Select(row => row!)));
        return rows.Any(row => !Person.Contains(Json.Text(row, "turnOrigin")) | (Json.Text(row, "promptSource") == "system"));
    }, false);

    static readonly HashSet<string> Writers = ["Write", "Edit", "MultiEdit", "NotebookEdit"];

    /// <summary>寫過的檔：知道 Claude 在這段對話動過哪些檔</summary>
    public static IEnumerable<string> WrittenIn(JsonNode row) =>
        Json.List(Json.Field(Json.Field(row, "message"), "content")).Where(piece => (Json.Text(piece, "type") == "tool_use") & Writers.Contains(Json.Text(piece, "name")))
            .Select(piece => Json.Field(piece, "input")).Select(input => Rule.First(Json.Text(input, "file_path"), Json.Text(input, "notebook_path"))).Where(file => file.Length > 0);
}
