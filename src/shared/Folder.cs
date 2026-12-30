namespace Shared;

/// <summary>資料夾路徑的比較：Windows 不分大小寫；結尾的斜線不算</summary>
internal static class Folder
{
    /// <summary>去掉結尾分隔符號：路徑比較才一致</summary>
    public static string Trimmed(string path) => path.TrimEnd('\\', '/');

    /// <summary>判斷同一路徑：Windows 不分大小寫</summary>
    public static bool Same(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>切出路徑各段：兩種分隔符號都認得</summary>
    public static string[] Parts(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>判斷在資料夾底下：分辨檔案屬於哪裡</summary>
    public static bool Under(string path, string folder) =>
        (Trimmed(folder).Length > 0) & Parts(path).Take(Parts(folder).Length).SequenceEqual(Parts(folder), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>取最後一段名稱：兩種分隔符號都認得</summary>
    public static string Name(string path)
    {
        var trimmed = Trimmed(path);
        return trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    /// <summary>比對用的寫法：正斜線、小寫</summary>
    public static string Key(string path) => path.Replace('\\', '/').ToLowerInvariant();

    /// <summary>往上列出各層資料夾：找專案時由近到遠</summary>
    public static IEnumerable<string> Up(string folder)
    {
        for (var at = Edge.Guard(() => new DirectoryInfo(folder), (DirectoryInfo?)null); at != null; at = at.Parent)
            yield return Trimmed(at.FullName) + (at.Parent is null ? Path.DirectorySeparatorChar + "" : "");
    }
}
