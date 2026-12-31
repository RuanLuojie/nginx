using System.Text;

namespace Wei;

/// <summary>對話檔：認得出一輪是誰開始的</summary>
internal static class Transcript
{
    /// <summary>使用者本人：在對話框打的、用指令直接交給 Claude 的</summary>
    private static readonly HashSet<string> Person = ["", "human", "sdk"];

    /// <summary>自己開始的一輪：排程、定時開始的不當成使用者說的話；從送出那時的長度往後讀，寫到一半的那一行跳過</summary>
    public static bool Automatic(string path, long offset, string turn) => Edge.Guard(() =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = offset <= stream.Length ? offset : 0;
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        while (reader.ReadLine() is { } line)
        {
            var row = line.Contains(turn, StringComparison.Ordinal) ? Json.Parse(line) : null;
            var (origin, source) = (Json.Text(row, "turnOrigin"), Json.Text(row, "promptSource"));
            if (Json.Text(row, "type") == "user" && Json.Text(row, "promptId") == turn && origin.Length + source.Length > 0)
            {
                return !Person.Contains(origin) || source == "system";
            }
        }

        return false;
    }, false);
}
