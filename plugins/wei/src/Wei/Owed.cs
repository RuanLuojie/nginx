using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>
/// 使用者只有從回覆才知道的事（例：有檢查沒做完）：給 Claude 整句要原樣放進回覆的話，記下這段對話還欠這一句；回覆要結束時裡面沒有那一句，就擋下叫它補上。
/// 掛鉤自己的訊息顯不顯示由 app 決定，回覆在哪個環境都看得到
/// </summary>
/// <param name="folder">放這些紀錄的資料夾：第一行是那一句，下面是交給 Claude 的字；同名加 .said 的是這一輪的回覆已經有那一句</param>
/// <param name="settings">text/running.json</param>
internal sealed class Owed(string folder, JsonNode? settings)
{
    const string Said = ".said";

    string[] Files(string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern), []);

    List<string> Marks(string session) => Files(session + ".*").Where(mark => !mark.EndsWith(Said, StringComparison.Ordinal)).OrderBy(mark => mark, StringComparer.Ordinal).ToList();

    static string Read(string mark) => Edge.Guard(() => File.ReadAllText(mark), "");

    static void Drop(string mark) => Edge.Guard(() => File.Delete(mark));

    /// <summary>只留字：空白、強調和程式碼的符號、路徑的斜線拿掉，Claude 換了排版也對得上</summary>
    public static string Bare(string text) => Regex.Replace(text, @"[\s`*\\/]", "");

    /// <summary>要 Claude 講的一件事：交回給它的字，記下還沒講</summary>
    /// <param name="session">對話</param>
    /// <param name="key">哪一種事；自己要先做的寫在設定的「&lt;key&gt;_do」</param>
    /// <param name="sentence">要原樣放進回覆的那一句</param>
    public string Owe(string session, string key, string sentence)
    {
        var message = Json.Text(settings, "tell_ask").Replace("{{sentence}}", sentence).Replace("{{do}}", Json.Text(settings, key + "_do"));
        var mark = Path.Combine(folder, $"{session}.{key}");
        Edge.Guard(() =>
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(mark, sentence + "\n" + message);
            File.Delete(mark + Said);
        });
        return message;
    }

    /// <summary>
    /// 要結束回覆：每一句回覆裡有就記下講了，沒有的擋下；都有了是空的。同一輪被擋下、重打的回覆還要再對一次，因為重打時可能又拿掉那一句；
    /// 新的一輪才把之前講了的拿掉。Claude Code 沒交來回覆的字時看不出來，不擋
    /// </summary>
    public JsonObject Settle(string session, JsonObject payload)
    {
        foreach (var mark in Marks(session).Where(mark => !Json.Value(Json.Field(payload, "stop_hook_active"), false) & File.Exists(mark + Said)))
        {
            Drop(mark);
            Drop(mark + Said);
        }
        var reply = Bare(Json.Text(payload, "last_assistant_message"));
        var owed = Marks(session).ToLookup(mark => !payload.ContainsKey("last_assistant_message") | reply.Contains(Bare(Read(mark).Split('\n')[0]), StringComparison.Ordinal));
        foreach (var mark in owed[true])
            Edge.Guard(() => File.WriteAllText(mark + Said, ""));
        foreach (var mark in owed[false])
            Drop(mark + Said);
        var left = owed[false].Select(mark => string.Join("\n", Read(mark).Split('\n').Skip(1))).ToList();
        return Rule.Pick(left.Count > 0, () => new JsonObject { ["decision"] = "block", ["reason"] = Json.Text(settings, "tell_left") + string.Join("\n", left) }, () => new JsonObject());
    }

    /// <summary>對話關掉：這段對話的紀錄拿掉</summary>
    public void Forget(string session)
    {
        foreach (var mark in Files(session + ".*"))
            Drop(mark);
    }

    /// <summary>沒正常關掉的對話留下的紀錄：limit 之前的清掉</summary>
    public void Sweep(DateTime limit)
    {
        foreach (var mark in Files("*").Where(path => File.GetLastWriteTimeUtc(path) < limit))
            Drop(mark);
    }
}
