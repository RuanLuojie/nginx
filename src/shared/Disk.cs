using System.Text;
using System.Text.Json.Nodes;

namespace Shared;

/// <summary>檔案的讀寫：讀不到就是空的，寫不進去就算了（交回有沒有寫成）</summary>
internal static class Disk
{
    static readonly UTF8Encoding Plain = new(false);

    /// <summary>讀文字檔：讀不到當空的</summary>
    public static string Read(string path) => Edge.Guard(() => File.ReadAllText(path, Encoding.UTF8), "");

    /// <summary>讀 JSON 檔：讀不到或壞掉當沒有</summary>
    public static JsonNode? Json(string path) => Shared.Json.Parse(Read(path));

    /// <summary>寫文字檔：自動建資料夾，失敗只回報不中斷</summary>
    public static bool Write(string path, string text) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Plain);
    });

    /// <summary>刪檔：刪不掉不中斷</summary>
    public static bool Delete(string path) => Edge.Guard(() => File.Delete(path));

    /// <summary>刪整個資料夾：清舊資料失敗不中斷</summary>
    public static void DeleteFolder(string path) => Edge.Guard(() => Directory.Delete(path, true));

    /// <summary>列出檔案：順序固定，沒有資料夾當空的</summary>
    public static string[] Files(string folder, string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern).Order(StringComparer.Ordinal).ToArray(), []);

    /// <summary>列出子資料夾：順序固定</summary>
    public static string[] Folders(string folder) => Edge.Guard(() => Directory.GetDirectories(folder).Order(StringComparer.Ordinal).ToArray(), []);

    /// <summary>取最後修改時間：沒有檔案時視為很舊</summary>
    public static DateTime Changed(string path) => Edge.Guard(() => File.GetLastWriteTimeUtc(path), DateTime.MinValue);

    /// <summary>清掉過期檔：資料夾不無限長大</summary>
    public static void Sweep(string folder, string pattern, DateTime limit)
    {
        foreach (var file in Files(folder, pattern).Where(file => Changed(file) < limit))
            Delete(file);
    }
}
