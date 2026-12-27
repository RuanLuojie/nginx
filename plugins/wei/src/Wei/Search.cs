using System.Text;
using System.Text.RegularExpressions;

namespace Wei;

/// <summary>
/// 查知識的參數（model/tuning.json）：向量和關鍵字各佔多少、給幾格、口頭語表；都用作者自己的對話調好，跟著外掛發布
/// </summary>
internal sealed class Tuning
{
    /// <summary>向量佔幾成（關鍵字佔剩下的）</summary>
    public double VectorShare { get; init; } = 0.6;
    /// <summary>一次給最像的幾格</summary>
    public int Give { get; init; } = 5;
    /// <summary>一句話至少要有幾個有意義的詞才找</summary>
    public int Terms { get; init; } = 2;
    /// <summary>一個詞在知識裡出現的比例，要是平常講話裡的幾倍以上才算有意義（不然是口頭語）</summary>
    public double Lift { get; init; } = 2;
    /// <summary>平常講話裡超過幾句用到的字，是本來就有的詞，不當成打錯的專案名稱</summary>
    public int Common { get; init; } = 20;
    /// <summary>平常講話的句數</summary>
    public int Sentences { get; init; } = 1;
    /// <summary>每個常用詞在平常講話裡出現在幾句</summary>
    public Dictionary<string, int> Chat { get; init; } = [];
    /// <summary>查詢句前面加的說明（bge 規定的）</summary>
    public string Prefix { get; init; } = "";
    public int QueryLength { get; init; } = 128;
    public int ItemLength { get; init; } = 512;
    /// <summary>新開一格時，跟舊的某一格向量相似度到這裡以上，就要背景 AI 先比對那一格</summary>
    public double Near { get; init; } = 0.9;
    /// <summary>一格的名稱加答案最多幾個字</summary>
    public int Cell { get; init; } = 120;

    public static Tuning Load(string path)
    {
        var node = Json.Parse(File.ReadAllText(path, Encoding.UTF8));
        var chat = Json.Field(node, "chat");
        return new Tuning
        {
            VectorShare = Json.Real(node, "vector", 0.6),
            Give = Json.Number(node, "give", 5),
            Terms = Json.Number(node, "terms", 2),
            Lift = Json.Real(node, "lift", 2),
            Common = Json.Number(node, "common", 20),
            Near = Json.Real(node, "near", 0.9),
            Cell = Json.Number(node, "cell", 120),
            Sentences = Json.Number(chat, "sentences", 1),
            Chat = Json.Pairs(Json.Field(chat, "df")).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, 0)),
            Prefix = Json.Text(node, "prefix"),
            QueryLength = Json.Number(node, "queryLength", 128),
            ItemLength = Json.Number(node, "itemLength", 512),
        };
    }
}

/// <summary>一堆字裡的關鍵字：一句話講到的有意義的詞，每一段字裡有多少</summary>
/// <param name="texts">要比的每一段字</param>
/// <param name="tuning">參數</param>
internal sealed class Keywords
{
    readonly Tuning tuning;
    readonly List<HashSet<string>> words;
    /// <summary>每個詞出現在幾段字裡</summary>
    readonly Dictionary<string, int> documents;

    public Keywords(IReadOnlyList<string> texts, Tuning tuning)
    {
        this.tuning = tuning;
        words = texts.Select(text => Words.Grams(text).ToHashSet()).ToList();
        documents = words.SelectMany(found => found).GroupBy(term => term).ToDictionary(group => group.Key, group => group.Count());
    }

    /// <summary>有意義的詞：這句話的關鍵字，扣掉這堆字裡沒有的、口頭語（在這堆字裡出現的比例，不到平常講話裡的 tuning.Lift 倍）</summary>
    public List<string> Terms(string sentence) =>
        Words.Grams(sentence).Distinct()
            .Where(term => documents.GetValueOrDefault(term) / (double)Math.Max(1, words.Count) / ((tuning.Chat.GetValueOrDefault(term) + 1) / (double)tuning.Sentences) >= tuning.Lift)
            .ToList();

    /// <summary>第 at 段字的關鍵字分，0 到 1：這幾個詞有多少在這一段裡，越少見的詞算越重；都不像就都低</summary>
    public double Score(int at, List<string> terms) =>
        terms.Where(words[at].Contains).Sum(Weight) / Math.Max(terms.Sum(Weight), double.Epsilon);

    /// <summary>這段字有幾成已經寫在其中一段裡：每一段都比，最多的那一段</summary>
    public double Written(string text)
    {
        var terms = Words.Grams(text).Distinct().ToList();
        return words.Select(found => terms.Count(found.Contains) / (double)Math.Max(1, terms.Count)).DefaultIfEmpty(0).Max();
    }

    double Weight(string term)
    {
        var found = documents.GetValueOrDefault(term);
        return Math.Log(1 + (words.Count - found + 0.5) / (found + 0.5));
    }
}

/// <summary>一格對一句話的分數</summary>
internal sealed record Scored(Item Item, double Score, double Cosine, double Keyword);

/// <summary>查知識：一格的分數 = 向量相似度 × 向量佔的成數 + 關鍵字分 × 剩下的成數；照分數排，給最像的幾格</summary>
internal static class Search
{
    /// <summary>要比的每一格對這句話的分數，高的在前；詞的稀少程度用整個知識庫算</summary>
    /// <param name="items">整個知識庫的格</param>
    /// <param name="keywords">整個知識庫的關鍵字</param>
    /// <param name="wanted">要比的格</param>
    /// <param name="sentence">要查的那句話</param>
    /// <param name="vector">那句話的向量</param>
    /// <param name="tuning">參數</param>
    public static List<Scored> Rank(IReadOnlyList<Item> items, Keywords keywords, IEnumerable<Item> wanted, string sentence, float[] vector, Tuning tuning)
    {
        var terms = keywords.Terms(sentence);
        var chosen = wanted.Select(item => item.Id).ToHashSet();
        return items.Select((item, at) => (Item: item, At: at)).Where(found => chosen.Contains(found.Item.Id))
            .Select(found => (found.Item, Cosine: Bert.Dot(found.Item.Vector, vector), Keyword: keywords.Score(found.At, terms)))
            .Select(found => new Scored(found.Item, tuning.VectorShare * found.Cosine + (1 - tuning.VectorShare) * found.Keyword, found.Cosine, found.Keyword))
            .OrderByDescending(scored => scored.Score)
            .ToList();
    }

    public static Keywords Of(IReadOnlyList<Item> items, Tuning tuning) => new(items.Select(item => item.Body).ToList(), tuning);

    /// <summary>這句話有沒有講到事情：有意義的詞夠不夠多；不夠就不給知識（例：「好」「先不要」「照這樣改」）</summary>
    public static bool HasTopic(Keywords keywords, string sentence, Tuning tuning) => keywords.Terms(sentence).Count >= tuning.Terms;

    /// <summary>
    /// 要比的格：知道在做哪個專案時，只比那個專案的、每個專案都要照做的（專案空的），和這句話講到名字的專案的；
    /// 還不知道是哪個專案（project 是空的）就每一格都比
    /// </summary>
    /// <param name="items">整個知識庫的格</param>
    /// <param name="project">這段對話正在做的專案</param>
    /// <param name="sentence">使用者自己打的那句話</param>
    /// <param name="tuning">參數</param>
    public static List<Item> Candidates(IReadOnlyList<Item> items, string project, string sentence, Tuning tuning)
    {
        var wanted = Mentioned(sentence, Names(items), tuning).Append(project).Append("").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return items.Where(item => (project.Length == 0) | wanted.Contains(item.Project)).ToList();
    }

    /// <summary>知識庫裡有的專案名稱</summary>
    public static List<string> Names(IEnumerable<Item> items) => items.Select(item => item.Project).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// 這句話講到哪幾個專案：名稱寫對的，和打錯一兩個字的（例：Drvie 是 Drive）；
    /// 同一個字像兩個以上的專案、或本來就是平常講話用的詞，就不算
    /// </summary>
    public static List<string> Mentioned(string sentence, IReadOnlyList<string> projects, Tuning tuning) =>
        projects.Where(project => Named(sentence, project))
            .Concat(Words.Grams(sentence).Where(word => (word[0] < '㐀') & (tuning.Chat.GetValueOrDefault(word) <= tuning.Common))
                .Select(word => projects.Where(project => Typed(word, project.ToLowerInvariant())).ToList())
                .Where(found => found.Count == 1).Select(found => found[0]))
            .Distinct().ToList();

    /// <summary>專案名稱至少幾個字，才認打錯的；太短的名稱差一個字就是別的詞</summary>
    const int Typable = 5;

    /// <summary>名稱幾個字以上，可以錯兩個字</summary>
    const int Long = 8;

    /// <summary>word 是不是打錯的 name：英文數字的名稱，差一個字（長的名稱差兩個字）以內</summary>
    static bool Typed(string word, string name) =>
        (name.Length >= Typable) & name.All(char.IsAscii) & (Distance(word, name) <= 1 + Convert.ToInt32(name.Length >= Long));

    /// <summary>兩個字差幾步：多一個字、少一個字、換一個字、相鄰兩個字對調，都算一步</summary>
    static int Distance(string a, string b)
    {
        var steps = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            for (var j = 0; j <= b.Length; j++)
                steps[i, j] = Rule.Pick(i * j == 0, () => i + j, () => new[]
                {
                    steps[i - 1, j] + 1, steps[i, j - 1] + 1, steps[i - 1, j - 1] + Convert.ToInt32(a[i - 1] != b[j - 1]),
                    steps[Math.Max(i - 2, 0), Math.Max(j - 2, 0)] + 1 + (a.Length + b.Length) * Convert.ToInt32(!Swapped(a, b, i, j)),
                }.Min());
        return steps[a.Length, b.Length];
    }

    static bool Swapped(string a, string b, int x, int y) =>
        (Math.Min(x, y) > 1) & (a[x - 1] == b[Math.Max(y - 2, 0)]) & (a[Math.Max(x - 2, 0)] == b[y - 1]);

    /// <summary>
    /// 一個檔在哪個專案：檔在對話開的資料夾底下，路徑裡第一段跟某個專案名稱一樣的就是；都不一樣就是它所在的專案資料夾的名稱；
    /// 不在對話開的資料夾底下（例：Claude 自己的草稿、外掛的檔）是空的
    /// </summary>
    /// <param name="place">位置</param>
    /// <param name="file">要讀或改的檔</param>
    /// <param name="folder">對話開在哪個資料夾</param>
    /// <param name="projects">已經有的專案名稱</param>
    public static string ProjectOf(Place place, string file, string folder, IReadOnlyList<string> projects) =>
        new[] { file }.Where(path => Folder.Under(path, folder))
            .Select(path => Rule.First(Folder.Parts(path).Select(part => projects.FirstOrDefault(name => string.Equals(name, part, StringComparison.OrdinalIgnoreCase), "")).FirstOrDefault(name => name.Length > 0, ""),
                Folder.Name(Projects.Of(place, path, folder))))
            .FirstOrDefault("");

    /// <summary>這段字有沒有講到這個名字：不分大小寫；英文數字的名字前後不能接著英文數字（例：ww 不算講到 wwwroot）；空的名字不算</summary>
    public static bool Named(string sentence, string name) =>
        (name.Length > 0) & Regex.IsMatch(sentence, @"(?<![a-z0-9])" + Regex.Escape(name) + @"(?![a-z0-9])", RegexOptions.IgnoreCase);
}
