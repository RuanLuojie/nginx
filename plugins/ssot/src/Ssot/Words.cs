using System.Text.RegularExpressions;

namespace Ssot;

/// <summary>字的處理：關鍵字用的「兩個字一組」、使用者自己打的字</summary>
internal static partial class Words
{
    [GeneratedRegex(@"[a-z0-9][a-z0-9_.+#\-]*|[㐀-鿿]+")]
    private static partial Regex Runs();

    // 不是使用者自己打的字：成對的標籤包起來的一段（例：系統訊息、貼上的內容、指令的輸出）、<!-- --> 註解、> 開頭的引用行
    [GeneratedRegex(@"<([A-Za-z][\w-]*)\b[^>]*>.*?</\1\b[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Tagged();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"^[ \t]*>[^\n]*$", RegexOptions.Multiline)]
    private static partial Regex Quoted();

    /// <summary>一段怎麼切：英文數字（第一個字比中文小）一段算一個詞，兩個字以上才算、去掉結尾的 . -；中文每兩個字一組，只有一個字就是那個字</summary>
    static readonly Dictionary<bool, Func<string, IEnumerable<string>>> Cut = new()
    {
        [true] = run => new[] { run }.Where(word => word.Length >= 2).Select(word => word.TrimEnd('.', '-')),
        [false] = run => Enumerable.Range(0, Math.Max(1, run.Length - 1)).Select(at => run.Substring(at, Math.Min(2, run.Length))),
    };

    /// <summary>關鍵字：轉小寫後，照上面的切法切每一段</summary>
    /// <param name="text">要切的字</param>
    public static List<string> Grams(string text) =>
        Runs().Matches(text.ToLowerInvariant()).SelectMany(match => Cut[match.Value[0] < '㐀'](match.Value)).ToList();

    /// <summary>使用者自己打的字：拿掉標籤包起來的、註解、引用的行，去掉頭尾空白</summary>
    /// <param name="text">使用者送出的整段字</param>
    public static string OwnWords(string text) =>
        Quoted().Replace(Comment().Replace(Tagged().Replace(text, ""), ""), "").Trim();
}
