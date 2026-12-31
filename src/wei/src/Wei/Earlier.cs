namespace Wei;

/// <summary>舊版的 wei 把 PLAN 放在哪裡：搬進資料庫、移除時刪掉都用這個位置</summary>
internal static class Earlier
{
    /// <summary>舊資料的資料夾：Claude Code 設定資料夾的 wei</summary>
    public static string Of(string data) => Path.GetFullPath(Path.Combine(data, "..", "..", "..", "wei"));
}
