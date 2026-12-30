using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Shared;

/// <summary>要告訴使用者的事：他只有從回覆才知道的（例：有檢查沒做完、PLAN 改了哪一筆），回覆漏了就再提一次；欠了什麼、講過沒有只記在這裡</summary>
internal sealed class Owed(string folder, JsonNode? settings)
{
    /// <summary>一件事最多交代 Claude 幾次：之後不再提，不會每一輪都叫它講</summary>
    private const int Most = 2;

    /// <summary>不主動提的：只記著回覆講過沒有</summary>
    public const int Quiet = Most + 1;

    /// <summary>列出記號檔：先欠的在前面，資料夾還沒建時當作沒有</summary>
    private string[] Marks(string pattern) => Edge.Guard(() => Directory.GetFiles(folder, pattern).OrderBy(File.GetCreationTimeUtc).ToArray(), []);

    /// <summary>記號檔的位置：每段對話每件事一個</summary>
    private string MarkOf(string session, string key) => Path.Combine(folder, $"{session}.{key}");

    /// <summary>只留字：開頭的項目符號、空白、強調和程式碼的符號、路徑的斜線拿掉，Claude 換了排版也對得上</summary>
    public static string Bare(string text) => Regex.Replace(text, @"^\s*-|[\s`*\\/]", "");

    /// <summary>寫下一件欠的事：還沒講的行、再交代時說的話、交代過幾次、上一則回覆是不是漏了</summary>
    private static void Keep(string mark, IEnumerable<string> lines, string say, int asked, bool left) =>
        Disk.Write(mark, Json.Line(new JsonObject { ["lines"] = Json.Array(lines), ["say"] = say, ["asked"] = asked, ["left"] = left }));

    /// <summary>欠一件事：lines 是回覆裡要看得到的字，say 是漏了的時候再交代一次的話（{{lines}} 換成還沒講的），asked 是已經交代過幾次；沒交代過的，下一句話就交代</summary>
    public void Owe(string session, string key, IEnumerable<string> lines, string say, int asked = 1) => Keep(MarkOf(session, key), lines, say, asked, asked == 0);

    /// <summary>交代過幾次還沒講：講過了、沒有這件事是沒有</summary>
    public int? Asked(string session, string key) => Disk.Json(MarkOf(session, key)) is { } kept ? Json.Number(kept, "asked", 0) : null;

    /// <summary>交代滿次數了：不會再提</summary>
    public bool Spent(string session, string key) => Asked(session, key) >= Most;

    /// <summary>要 Claude 原樣放一句話：它知道要講哪一句，回覆漏了會再交代一次</summary>
    public string Ask(string session, string key, string sentence)
    {
        var message = Json.Text(settings, "tell_ask").Replace("{{do}}", Json.Text(settings, key + "_do"));
        Owe(session, key, [sentence], Json.Text(settings, "tell_left") + message.Replace("{{sentence}}", "{{lines}}"));
        return message.Replace("{{sentence}}", sentence);
    }

    /// <summary>不用講了：這件事已經沒有了</summary>
    public void Drop(string session, string key) => Disk.Delete(MarkOf(session, key));

    /// <summary>回覆講到哪幾件：講了的拿掉；只講一部分的，剩下的重新算次數</summary>
    public void Settle(string session, string reply)
    {
        foreach (var mark in Marks(session + ".*"))
        {
            var kept = Disk.Json(mark);
            var all = Json.Texts(kept, "lines");
            var lines = all.Where(line => !reply.Contains(Bare(line), StringComparison.Ordinal)).ToList();
            var asked = Json.Number(kept, "asked", 0);
            if (lines.Count == 0)
            {
                Disk.Delete(mark);
            }
            else
            {
                Keep(mark, lines, Json.Text(kept, "say"), lines.Count < all.Count && asked < Quiet ? Math.Min(asked, 1) : asked, true);
            }
        }
    }

    /// <summary>上一則回覆漏掉的：使用者在這一則回覆看得到；同一種話合成一段</summary>
    public string Untold(string session)
    {
        var said = new Dictionary<string, List<string>>();
        foreach (var mark in Marks(session + ".*"))
        {
            var kept = Disk.Json(mark);
            var (lines, say, asked) = (Json.Texts(kept, "lines"), Json.Text(kept, "say"), Json.Number(kept, "asked", 0));
            if (Json.Flag(kept, "left") && asked < Most)
            {
                said[say] = [.. said.GetValueOrDefault(say, []), .. lines];
                Keep(mark, lines, say, asked + 1, false);
            }
        }

        return string.Join("\n\n", said.Select(one => one.Key.Replace("{{lines}}", string.Join("\n", one.Value))));
    }

    /// <summary>很久沒有再開的對話留下的紀錄：limit 之前的清掉；關掉的對話之後還會接著開，沒講的要留著</summary>
    public void Sweep(DateTime limit) => Disk.Sweep(folder, "*", limit);
}
