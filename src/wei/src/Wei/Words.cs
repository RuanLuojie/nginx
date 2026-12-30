using System.Text.RegularExpressions;

namespace Wei;

/// <summary>字的處理：分得出哪些是使用者自己打的字</summary>
internal static partial class Words
{
    // 不是使用者自己打的字：成對的標籤包起來的一段（例：系統訊息、貼上的內容、指令的輸出）、<!-- --> 註解、> 開頭的引用行
    /// <summary>比對標籤區塊：去掉系統塞進來的內容</summary>
    [GeneratedRegex(@"<([A-Za-z][\w-]*)\b[^>]*>.*?</\1\b[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Tagged();

    /// <summary>比對 HTML 註解：不當成使用者的話</summary>
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>比對引用行：不當成使用者的話</summary>
    [GeneratedRegex(@"^[ \t]*>[^\n]*$", RegexOptions.Multiline)]
    private static partial Regex Quoted();

    /// <summary>取使用者親手打的字：標籤、註解、引用的內容不算他說的</summary>
    public static string OwnWords(string text) =>
        Quoted().Replace(Comment().Replace(Tagged().Replace(text, ""), ""), "").Trim();
}
