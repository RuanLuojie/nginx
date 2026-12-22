using System.Text.Json.Nodes;

namespace Disegno;

/// <summary>
/// 沒做完的檢查要講出來：hook 開始時放一個檔、做事時一直開著，做完刪掉；被停掉的（例：超過時間上限）檔還在、卻沒有程式開著，
/// 下一句話就告訴使用者是哪一種檢查，也交給 Claude
/// </summary>
/// <param name="folder">放這些檔的資料夾</param>
/// <param name="settings">text/running.json</param>
internal sealed class Undone(string folder, JsonNode? settings)
{
    /// <summary>Windows 要寫「允許刪除」，檔開著時才刪得掉；Linux 只有「不分享」才是獨占的鎖</summary>
    static FileShare Share => new Dictionary<bool, FileShare> { [true] = FileShare.Delete, [false] = FileShare.None }[OperatingSystem.IsWindows()];

    /// <summary>做一件事，做的時候留著紀錄；沒有名字的事件（例：對話結束）不留。做到一半出錯的，紀錄也會留下來</summary>
    public void Watch(string session, string eventName, Action work)
    {
        var name = Json.Text(Json.Field(settings, "undone_names"), eventName);
        var mark = Path.Combine(folder, $"{session}.{DateTime.UtcNow.Ticks}-{Environment.ProcessId}");
        using var held = Rule.Pick((session.Length > 0) & (name.Length > 0), () => Edge.Guard(() => Open(mark, name), (FileStream?)null), () => null);
        work();
        Edge.Guard(() => File.Delete(mark));
    }

    static FileStream Open(string mark, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
        var held = new FileStream(mark, FileMode.CreateNew, FileAccess.Write, Share);
        held.Write(System.Text.Encoding.UTF8.GetBytes(name));
        held.Flush();
        return held;
    }

    string[] Marks(string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern), []);

    /// <summary>這段對話沒做完的檢查，各是哪一種；看過的拿掉，一次只講一次。還開著的是還在做的，不算</summary>
    List<string> Take(string session)
    {
        var names = new List<string>();
        foreach (var mark in Marks(session + ".*"))
        {
            var name = Edge.Guard<string?>(() =>
            {
                using var reader = new StreamReader(new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.None));
                return reader.ReadToEnd();
            }, null);
            Rule.Pick(name != null, () => Edge.Guard(() => File.Delete(mark)), () => false);
            names.Add(name + "");
        }
        return names.Where(name => name.Length > 0).Distinct().ToList();
    }

    /// <summary>一句話送進來時要回的東西，加上沒做完的檢查；沒有就原樣交回</summary>
    public JsonObject Tell(string session, JsonObject answer)
    {
        var names = Take(session);
        var message = Json.Text(settings, "undone").Replace("{{names}}", string.Join("、", names));
        return Rule.Pick(names.Count > 0, () =>
        {
            var given = Json.Text(Json.Field(answer, "hookSpecificOutput"), "additionalContext");
            answer["systemMessage"] = Joined(Json.Text(answer, "systemMessage"), message);
            answer["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "UserPromptSubmit",
                ["additionalContext"] = Joined(given, message + Json.Text(settings, "undone_ask")),
            };
            return answer;
        }, () => answer);
    }

    static string Joined(params string[] texts) => string.Join("\n\n", texts.Where(text => text.Length > 0));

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
