using System.Text.RegularExpressions;
using System.Text;

namespace Ssot;

/// <summary>
/// 查知識的參數（model/tuning.json）：向量和關鍵字各佔多少、兩個門檻、關鍵字的參數、口頭語表；
/// 都用作者自己的 PLAN 和對話調好，跟著外掛發布
/// </summary>
internal sealed class Tuning
{
    /// <summary>向量佔幾成（關鍵字佔剩下的）</summary>
    public double VectorShare { get; init; } = 0.65;
    /// <summary>第一名至少要幾分才給</summary>
    public double Top { get; init; } = 0.71;
    /// <summary>前幾名之間要差多少才算明顯的落差</summary>
    public double Gap { get; init; } = 0.11;
    /// <summary>最多看前幾名找落差</summary>
    public int Group { get; init; } = 3;
    public double K1 { get; init; } = 1.2;
    public double B { get; init; } = 0.75;
    /// <summary>一個詞在知識裡出現的比例，要是平常講話裡的幾倍以上才算有意義（不然是口頭語）</summary>
    public double Lift { get; init; } = 2;
    /// <summary>平常講話的句數</summary>
    public int Sentences { get; init; } = 1;
    /// <summary>每個常用詞在平常講話裡出現在幾句</summary>
    public Dictionary<string, int> Chat { get; init; } = [];
    /// <summary>查詢句前面加的說明（bge 規定的）</summary>
    public string Prefix { get; init; } = "";
    public int QueryLength { get; init; } = 128;
    public int ItemLength { get; init; } = 512;
    /// <summary>新增一條知識時，跟舊的某一條向量相似度到這裡以上，就要背景 AI 先比對那一條</summary>
    public double Near { get; init; } = 0.9;

    public static Tuning Load(string path)
    {
        var node = Json.Parse(File.ReadAllText(path, Encoding.UTF8));
        var chat = Json.Field(node, "chat");
        return new Tuning
        {
            VectorShare = Json.Real(node, "vector", 0.65),
            Top = Json.Real(node, "top", 0.71),
            Gap = Json.Real(node, "gap", 0.11),
            Group = Json.Number(node, "group", 3),
            K1 = Json.Real(node, "k1", 1.2),
            B = Json.Real(node, "b", 0.75),
            Lift = Json.Real(node, "lift", 2),
            Near = Json.Real(node, "near", 0.9),
            Sentences = Json.Number(chat, "sentences", 1),
            Chat = Json.Pairs(Json.Field(chat, "df")).ToDictionary(pair => pair.Key, pair => Json.Value(pair.Value, 0)),
            Prefix = Json.Text(node, "prefix"),
            QueryLength = Json.Number(node, "queryLength", 128),
            ItemLength = Json.Number(node, "itemLength", 512),
        };
    }
}

/// <summary>一條知識對一句話的分數</summary>
internal sealed record Scored(Item Item, double Score, double Cosine, double Keyword);

/// <summary>查知識：每條知識的分數 = 向量相似度 × 向量佔的成數 + 關鍵字分 × 剩下的成數；照分數排好，再決定給哪幾條</summary>
internal static class Search
{
    /// <summary>
    /// 每條知識對這句話的分數，高的在前。關鍵字分是 BM25（詞的出現次數和稀少程度用整個知識庫算），
    /// 只用有意義的詞（扣掉口頭語），再除以這次的最高分（最高分是 0 就都是 0）；向量相似度是兩個長度 1 的向量的內積
    /// </summary>
    /// <param name="items">整個知識庫的知識</param>
    /// <param name="query">查詢的字</param>
    /// <param name="queryVector">查詢的向量</param>
    /// <param name="tuning">參數</param>
    public static List<Scored> Rank(IReadOnlyList<Item> items, string query, float[] queryVector, Tuning tuning)
    {
        var counts = Counts(items);
        var documents = Documents(counts);
        var total = Math.Max(1, items.Count);
        var average = items.Sum(item => counts[item.Id].Values.Sum()) / (double)total;
        var terms = Meaningful(documents, total, query, tuning);

        var keyword = items.ToDictionary(item => item.Id, item =>
        {
            var count = counts[item.Id];
            var length = count.Values.Sum();
            return terms.Where(count.ContainsKey).Sum(term =>
                Math.Log(1 + (total - documents[term] + 0.5) / (documents[term] + 0.5))
                * count[term] * (tuning.K1 + 1) / (count[term] + tuning.K1 * (1 - tuning.B + tuning.B * length / average)));
        });
        var best = Math.Max(keyword.Values.DefaultIfEmpty(0).Max(), double.Epsilon);

        return items.Select(item =>
            {
                var cosine = Bert.Dot(item.Vector, queryVector);
                var words = keyword[item.Id] / best;
                return new Scored(item, tuning.VectorShare * cosine + (1 - tuning.VectorShare) * words, cosine, words);
            })
            .OrderByDescending(scored => scored.Score)
            .ToList();
    }

    /// <summary>
    /// 給哪幾條：第一名過門檻，而且前幾名（tuning.Group）裡有一個明顯的落差（相鄰兩名差到 tuning.Gap 以上），
    /// 落差以上的那幾條都給；分數擠在一起分不出來、第一名沒過門檻、沒有知識，就不給
    /// </summary>
    public static List<Scored> Pick(List<Scored> ranked, Tuning tuning)
    {
        // 不到 Group 名的，後面補 -1 分（一定是明顯的落差）
        var scores = ranked.Select(scored => scored.Score).Concat(Enumerable.Repeat(-1.0, tuning.Group + 1)).ToList();
        var take = Enumerable.Range(1, tuning.Group).FirstOrDefault(at => scores[at - 1] - scores[at] >= tuning.Gap);
        return ranked.Take(take * Convert.ToInt32(scores[0] >= tuning.Top)).ToList();
    }

    /// <summary>這句話有沒有講到事情：裡面有沒有一個有意義的詞（知識裡有、不是口頭語）；沒有就不給知識（例：「好」「先不要」「照這樣改」）</summary>
    /// <param name="items">整個知識庫的知識</param>
    /// <param name="sentence">使用者自己打的那句話</param>
    /// <param name="tuning">參數</param>
    public static bool HasTopic(IReadOnlyList<Item> items, string sentence, Tuning tuning) =>
        Meaningful(Documents(Counts(items)), Math.Max(1, items.Count), sentence, tuning).Count > 0;

    /// <summary>知識名稱至少幾個字，這句話講到才算；兩個字的名字多半是平常的詞（例：網站、部署、授權）</summary>
    const int NamedLength = 3;

    /// <summary>
    /// 要比的知識：知道在做哪個專案時，只比那個專案的、共用的（專案空的），和這句話講到名字的（專案名稱或知識名稱）；
    /// 還不知道是哪個專案（project 是空的）就每一條都比
    /// </summary>
    /// <param name="items">整個知識庫的知識</param>
    /// <param name="project">這段對話正在做的專案</param>
    /// <param name="sentence">使用者自己打的那句話</param>
    public static List<Item> Candidates(IReadOnlyList<Item> items, string project, string sentence) =>
        items.Where(item => (project.Length == 0) | (item.ProjectName.Length == 0)
                | string.Equals(item.ProjectName, project, StringComparison.OrdinalIgnoreCase)
                | Named(sentence, item.ProjectName) | Named(sentence, new[] { item.Name }.Where(name => name.Length >= NamedLength).FirstOrDefault("")))
            .ToList();

    /// <summary>
    /// 一個檔在哪個專案：檔在對話開的資料夾底下，路徑裡第一段跟某個知識的專案名稱一樣的就是；
    /// 不在對話開的資料夾底下（例：Claude 自己的草稿、外掛的檔）、路徑裡沒有專案名稱，就是空的
    /// </summary>
    /// <param name="file">要讀或改的檔</param>
    /// <param name="folder">對話開在哪個資料夾</param>
    /// <param name="items">整個知識庫的知識</param>
    public static string ProjectOf(string file, string folder, IReadOnlyList<Item> items)
    {
        var projects = items.Select(item => item.ProjectName).Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Folder.Parts(file).Where(_ => Folder.Under(file, folder)).Select(part => projects.FirstOrDefault(name => string.Equals(name, part, StringComparison.OrdinalIgnoreCase), "")).FirstOrDefault(name => name.Length > 0, "");
    }

    /// <summary>這句話有沒有講到這個名字：不分大小寫；英文數字的名字前後不能接著英文數字（例：ww 不算講到 wwwroot）；空的名字不算</summary>
    static bool Named(string sentence, string name) =>
        (name.Length > 0) & Regex.IsMatch(sentence, @"(?<![a-z0-9])" + Regex.Escape(name) + @"(?![a-z0-9])", RegexOptions.IgnoreCase);

    /// <summary>有意義的詞：這段字裡的關鍵字，扣掉口頭語（在知識裡出現的比例，不到平常講話裡的 tuning.Lift 倍）</summary>
    static List<string> Meaningful(Dictionary<string, int> documents, int total, string text, Tuning tuning) =>
        Words.Grams(text).Distinct()
            .Where(term => documents.GetValueOrDefault(term) / (double)total / ((tuning.Chat.GetValueOrDefault(term) + 1) / (double)tuning.Sentences) >= tuning.Lift)
            .ToList();

    static Dictionary<int, Dictionary<string, int>> Counts(IReadOnlyList<Item> items) => items.ToDictionary(item => item.Id, item => Count(Words.Grams(item.Searchable)));

    /// <summary>每個詞出現在幾條知識裡</summary>
    static Dictionary<string, int> Documents(Dictionary<int, Dictionary<string, int>> counts) =>
        counts.Values.SelectMany(count => count.Keys).GroupBy(term => term).ToDictionary(group => group.Key, group => group.Count());

    static Dictionary<string, int> Count(List<string> grams) => grams.GroupBy(gram => gram).ToDictionary(group => group.Key, group => group.Count());
}
