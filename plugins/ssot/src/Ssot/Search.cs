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
        var counts = items.ToDictionary(item => item.Id, item => Count(Words.Grams(item.Searchable)));
        var documents = items.SelectMany(item => counts[item.Id].Keys).GroupBy(term => term).ToDictionary(group => group.Key, group => group.Count());
        var total = Math.Max(1, items.Count);
        var average = items.Sum(item => counts[item.Id].Values.Sum()) / (double)total;
        var terms = Words.Grams(query).Distinct()
            .Where(term => documents.GetValueOrDefault(term) / (double)total / ((tuning.Chat.GetValueOrDefault(term) + 1) / (double)tuning.Sentences) >= tuning.Lift)
            .ToList();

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

    static Dictionary<string, int> Count(List<string> grams) => grams.GroupBy(gram => gram).ToDictionary(group => group.Key, group => group.Count());
}
