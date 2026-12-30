using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>一筆動作：哪個動作、哪個檔、哪一種東西、叫什麼、看什麼、值；Text 是這一樣東西自己的原文，看得出這一輪有沒有動到它</summary>
internal sealed record Fact(string Act, string File, string Kind, string Name, string Look, string Value, string Text = "")
{
    /// <summary>有就是這個字：條件成立才寫上去的值</summary>
    public static string Yes(bool holds, string word = "是") => string.Concat(Enumerable.Repeat(word, Convert.ToInt32(holds)));
}

/// <summary>一筆規則資料：text/checks.json 的一列，連到 rules/ 的一句</summary>
internal sealed record Ruled(string Rule, string Find, string Kind, string Look, string Wrong, string Than, string Then, string Mark, string Moment);

/// <summary>一筆不合：哪個動作不合哪一筆規則資料，和 rules/ 那一句原文</summary>
internal sealed record Hit(Fact Fact, Ruled Row, string Says)
{
    /// <summary>在哪個專案；不是專案裡的檔就是空的</summary>
    public string Project { get; init; } = "";

    /// <summary>同一樣：這一輪交過沒有、上一輪留下來的是不是它，都照這個認</summary>
    public string Key => $"{Row.Kind}｜{Row.Look}｜{Fact.Name}";
}

/// <summary>規則資料：動作拆成一筆一筆，用一段 LINQ 跟這裡的每一筆比</summary>
internal sealed partial class Checks
{
    public const string Stops = "擋", Gives = "交給它對";

    /// <summary>比對單一句子：拆句時不切開括號和反引號裡的分號</summary>
    [GeneratedRegex(@"(?:`[^`]*`|[（「](?>`[^`]*`|(?<deep>[（「])|(?<-deep>[）」])|[^（「）」`])*?(?(deep)(?!))[）」]|[^；])+")]
    private static partial Regex Sentence();

    /// <summary>比對反引號內容：找出規則裡的寫法</summary>
    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Quoted();

    /// <summary>比對空格標記：認出寫法裡可填任何字的位置</summary>
    [GeneratedRegex("<([^>]+)>")]
    private static partial Regex Slot();

    /// <summary>比對連續空白：比較前把空白統一</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>比對符號旁空白：排版不同不影響比對</summary>
    [GeneratedRegex(@"\s*([(),=:])\s*")]
    private static partial Regex Around();

    readonly Dictionary<string, string[]> lines;
    readonly Dictionary<(Ruled, bool), Regex[]> shapes = [];
    readonly Dictionary<string, Func<Fact, Ruled, bool>> wrongs;

    /// <summary>每一筆規則資料，和它連到的那幾句；剛好一句才算連得到</summary>
    public ILookup<Ruled, string> Says { get; }

    public Checks(Place place)
    {
        lines = Disk.Files(Path.Combine(place.Plugin, place.Say("rules_dir")), "*.md").ToDictionary(Folder.Name, file => Disk.Read(file).ReplaceLineEndings("\n").Split('\n'));
        Says = Json.List(Disk.Json(Path.Combine(place.Text, "checks.json")), "rows").Select(row => Json.List(row).Select(cell => Json.Value(cell, "")).ToArray()).Where(cells => cells.Length == 9)
            .Select(cells => new Ruled(cells[0], cells[1], cells[2], cells[3], cells[4], cells[5], cells[6], cells[7], cells[8]))
            .SelectMany(row => lines.GetValueOrDefault(row.Rule, []).SelectMany(Sentences).Where(says => says.Contains(row.Find, StringComparison.Ordinal)).Select(says => (row, says)))
            .ToLookup(pair => pair.row, pair => pair.says);
        wrongs = new()
        {
            ["是空的"] = (fact, _) => fact.Value.Length == 0,
            ["不是空的"] = (fact, _) => fact.Value.Length > 0,
            ["是"] = (fact, row) => fact.Value == row.Than,
            ["不是"] = (fact, row) => fact.Value != row.Than,
            ["大於"] = (fact, row) => int.Parse(fact.Value) > int.Parse(row.Than),
            ["對不上那一句的寫法"] = (fact, row) => !Shapes(row, false).Any(shape => shape.IsMatch(Flat(fact.Value))),
            ["不在那幾格"] = (fact, row) => !Shapes(row, true).Any(shape => shape.IsMatch(fact.Value)),
        };
    }

    /// <summary>那一句的指紋：改一個字就不一樣，知道這一筆要重看</summary>
    public static string Mark(string says) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(says)))[..8];

    /// <summary>一行拆成一句一句：括號、反引號外面的「；」才斷開</summary>
    public static IEnumerable<string> Sentences(string line) => Sentence().Matches(line).Select(found => found.Value.Trim(' ', '*'));

    /// <summary>正規化寫法：讓排版不同的同一段程式比得上</summary>
    static string Flat(string text) => Around().Replace(Spaces().Replace(text.Trim().TrimEnd(';'), " "), "$1");

    /// <summary>規則裡的寫法：反引號裡的字變成比對的樣子，&lt;表&gt; 這種空格什麼字都可以；listed 是那一句底下列的每一格</summary>
    Regex[] Shapes(Ruled row, bool listed)
    {
        static int Deep(string line) => line.TakeWhile(c => c == ' ').Count();
        IEnumerable<string> Listed()
        {
            var from = lines[row.Rule].SkipWhile(line => !line.Contains(row.Find, StringComparison.Ordinal)).ToList();
            return from.Skip(1).TakeWhile(line => Deep(line) > Deep(from[0])).Select(line => line.TrimStart()[2..].Split('：')[0]);
        }
        IEnumerable<string> Written() => lines[row.Rule].SelectMany(Sentences).Where(says => says.Contains(row.Find, StringComparison.Ordinal) | ((row.Than.Length > 0) & says.Contains(row.Than, StringComparison.Ordinal)));
        Regex Shape(string text)
        {
            var names = new List<string>();
            var shape = Slot().Replace(Regex.Escape(Flat(text)), found =>
            {
                var at = names.IndexOf(found.Groups[1].Value);
                names.Add(found.Groups[1].Value);
                return at >= 0 ? $"\\k<g{at}>" : $"(?<g{names.Count - 1}>[^/\\s(),]+)";
            });
            return new Regex("^" + shape + Fact.Yes(text.EndsWith('/'), ".+") + "$", RegexOptions.IgnoreCase);
        }
        return shapes[(row, listed)] = shapes.GetValueOrDefault((row, listed)) ??
            [.. (listed ? Listed() : Written()).SelectMany(text => Quoted().Matches(text).Select(found => Shape(found.Groups[1].Value)))];
    }

    /// <summary>兩邊來比：動作的種類、看什麼對得上的規則資料，照它寫的算對不對</summary>
    public List<Hit> Compare(IEnumerable<Fact> facts) =>
        (from fact in facts
         join rule in Says on (fact.Kind, fact.Look) equals (rule.Key.Kind, rule.Key.Look)
         where (rule.Count() == 1) & wrongs[rule.Key.Wrong](fact, rule.Key)
         select new Hit(fact, rule.Key, rule.First())).ToList();

    /// <summary>這一輪動到的才比：跟動手之前一模一樣的不算；「新開的」只比那時還沒有的</summary>
    public List<Hit> Touched(IEnumerable<Fact> now, IReadOnlyCollection<Fact> before)
    {
        var same = before.Select(fact => (fact.Kind, fact.Name, fact.Look, fact.Text, fact.Value)).ToHashSet();
        var had = before.Select(fact => (fact.Kind, fact.Name, fact.Look)).ToHashSet();
        return Compare(now.Where(fact => !same.Contains((fact.Kind, fact.Name, fact.Look, fact.Text, fact.Value))))
            .Where(hit => (hit.Row.Moment == "每輪做完") | ((hit.Row.Moment == "新開的") & !had.Contains((hit.Fact.Kind, hit.Fact.Name, hit.Fact.Look)))).ToList();
    }
}
