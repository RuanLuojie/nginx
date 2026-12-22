using System.Text.Json.Nodes;

namespace Disegno;

/// <summary>
/// 使用者只有從回覆才知道的事（例：有檢查沒做完）：交給 Claude 去講，記下這段對話還沒講；回覆要結束時裡面沒有那幾個字，就擋下叫它補上。
/// 掛鉤自己的訊息顯不顯示由 app 決定，回覆在哪個環境都看得到
/// </summary>
/// <param name="folder">放這些紀錄的資料夾</param>
/// <param name="settings">text/running.json</param>
internal sealed class Owed(string folder, JsonNode? settings)
{
    string Word(string key) => Json.Text(Json.Field(settings, "tell_words"), key);

    string[] Marks(string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern), []);

    /// <summary>要 Claude 講的一件事：交回給它的字，加上請它告訴使用者、那一句裡要有哪幾個字；記下還沒講</summary>
    public string Owe(string session, string key, string text)
    {
        var message = text + Json.Text(settings, "tell_ask").Replace("{{word}}", Word(key));
        Edge.Guard(() =>
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"{session}.{key}"), message);
        });
        return message;
    }

    /// <summary>要結束回覆：講了的拿掉紀錄，還沒講的擋下；都講了是空的。Claude Code 沒交來回覆的字時看不出來，不擋</summary>
    public JsonObject Settle(string session, JsonObject payload)
    {
        var reply = Json.Text(payload, "last_assistant_message");
        var owed = Marks(session + ".*").OrderBy(mark => mark, StringComparer.Ordinal)
            .ToLookup(mark => !payload.ContainsKey("last_assistant_message") | reply.Contains(Word(Path.GetExtension(mark)[1..])));
        foreach (var mark in owed[true])
            Edge.Guard(() => File.Delete(mark));
        var left = string.Join("\n", owed[false].Select(mark => Edge.Guard(() => File.ReadAllText(mark), "")).Where(text => text.Length > 0));
        return Rule.Pick(left.Length > 0, () => new JsonObject { ["decision"] = "block", ["reason"] = Json.Text(settings, "tell_left") + left }, () => new JsonObject());
    }

    /// <summary>對話關掉：這段對話的紀錄拿掉</summary>
    public void Forget(string session)
    {
        foreach (var mark in Marks(session + ".*"))
            Edge.Guard(() => File.Delete(mark));
    }

    /// <summary>沒正常關掉的對話留下的紀錄：limit 之前的清掉</summary>
    public void Sweep(DateTime limit)
    {
        foreach (var mark in Marks("*").Where(path => File.GetLastWriteTimeUtc(path) < limit))
            Edge.Guard(() => File.Delete(mark));
    }
}
