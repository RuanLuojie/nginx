using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>
/// bge-small-zh-v1.5 算向量：切字照 Hugging Face 的 BertTokenizer（不轉小寫），模型照 BertModel 一層一層算，
/// 取 [CLS] 那一格、正規化成長度 1。不用外部函式庫；權重直接對應到 model.safetensors，不整份讀進記憶體
/// </summary>
internal sealed unsafe class Bert : IDisposable
{
    const int Hidden = 512, HeadSize = 64, Heads = Hidden / HeadSize, Layers = 4, Inner = 2048, LongestWord = 100;
    const float Epsilon = 1e-12f;

    /// <summary>切字時一個字元怎麼處理：丟掉、斷開（空白）、自己一格（中文字、標點）、跟前後接成一個字詞</summary>
    enum Kind { Drop, Space, Alone, Join }

    static readonly HashSet<int> KeptControls = ['\t', '\n', '\r'];
    static readonly HashSet<int> Dropped = [0, 0xFFFD];
    static readonly HashSet<UnicodeCategory> ControlCategories =
        [UnicodeCategory.Control, UnicodeCategory.Format, UnicodeCategory.Surrogate, UnicodeCategory.PrivateUse, UnicodeCategory.OtherNotAssigned];
    static readonly HashSet<UnicodeCategory> PunctuationCategories =
    [
        UnicodeCategory.ConnectorPunctuation, UnicodeCategory.DashPunctuation, UnicodeCategory.OpenPunctuation, UnicodeCategory.ClosePunctuation,
        UnicodeCategory.InitialQuotePunctuation, UnicodeCategory.FinalQuotePunctuation, UnicodeCategory.OtherPunctuation,
    ];
    static readonly (int Low, int High)[] AsciiPunctuation = [(33, 47), (58, 64), (91, 96), (123, 126)];
    static readonly (int Low, int High)[] Chinese =
        [(0x4E00, 0x9FFF), (0x3400, 0x4DBF), (0x20000, 0x2A6DF), (0x2A700, 0x2B73F), (0x2B740, 0x2B81F), (0x2B820, 0x2CEAF), (0xF900, 0xFAFF), (0x2F800, 0x2FA1F)];
    /// <summary>WordPiece：字詞開頭的那一段不加前綴，後面的加 ##</summary>
    static readonly string[] Prefix = ["", "##"];

    readonly MemoryMappedFile file;
    readonly MemoryMappedViewAccessor view;
    readonly byte* start;
    readonly Dictionary<string, (long Offset, int Length)> tensors;
    readonly Dictionary<string, int> vocab = [];
    readonly int cls, sep, unk;

    /// <summary>載入模型資料夾（vocab.txt、model.safetensors）</summary>
    /// <param name="folder">模型資料夾</param>
    public Bert(string folder)
    {
        var lines = File.ReadAllLines(Path.Combine(folder, "vocab.txt"), Encoding.UTF8);
        for (var i = 0; i < lines.Length; i++)
            vocab[lines[i]] = i;
        cls = vocab["[CLS]"];
        sep = vocab["[SEP]"];
        unk = vocab["[UNK]"];

        // safetensors：開頭 8 bytes 是說明的長度，接著是說明（JSON：每個權重的型別、形狀、位置），後面是權重本身
        var stream = new FileStream(Path.Combine(folder, "model.safetensors"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, false);
        view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        start = pointer + view.PointerOffset;
        var headerLength = *(long*)start;
        var header = JsonNode.Parse(new ReadOnlySpan<byte>(start + 8, (int)headerLength).ToArray())!;
        tensors = Json.Pairs(header)
            .Where(pair => Json.Text(pair.Value, "dtype") == "F32")
            .ToDictionary(pair => pair.Key, pair =>
            {
                var offsets = Json.List(pair.Value, "data_offsets").Select(offset => Json.Value(offset, 0L)).ToArray();
                return (8 + headerLength + offsets[0], (int)((offsets[1] - offsets[0]) / 4));
            });
    }

    /// <summary>放掉對應到檔案的記憶體</summary>
    public void Dispose()
    {
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
    }

    /// <summary>一段字的向量（長度 512、已正規化）</summary>
    /// <param name="text">要算的字</param>
    /// <param name="maxLength">最多幾個 token（含 [CLS]、[SEP]），超過的切掉</param>
    public float[] Embed(string text, int maxLength)
    {
        var ids = Tokenize(text, maxLength);
        var count = ids.Count;
        var word = Weight("embeddings.word_embeddings.weight");
        var position = Weight("embeddings.position_embeddings.weight");
        var type = Weight("embeddings.token_type_embeddings.weight");
        var x = new float[count * Hidden];
        for (var t = 0; t < count; t++)
            for (var h = 0; h < Hidden; h++)
                x[t * Hidden + h] = word[ids[t] * Hidden + h] + position[t * Hidden + h] + type[h];
        Normalize(x, count, "embeddings.LayerNorm");
        // 前幾層每一列都算；最後一層只要 [CLS] 那一格，查詢和後面的計算只算第一列
        for (var layer = 0; layer < Layers - 1; layer++)
            x = Layer(x, count, layer, count);
        x = Layer(x, count, Layers - 1, 1);
        var length = Math.Max(MathF.Sqrt(Dot(x.AsSpan(0, Hidden), x.AsSpan(0, Hidden))), 1e-12f);
        return x.Take(Hidden).Select(value => value / length).ToArray();
    }

    /// <summary>切字：照 BertTokenizer（清掉控制字元、中文字一個字一格、標點一個一格、WordPiece），前後加 [CLS]、[SEP]</summary>
    /// <param name="text">要切的字</param>
    /// <param name="maxLength">最多幾個 token（含 [CLS]、[SEP]）</param>
    public List<int> Tokenize(string text, int maxLength)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            words.AddRange(new[] { current.ToString() }.Where(word => word.Length > 0));
            current.Clear();
        }
        var actions = new Dictionary<Kind, Action<Rune>>
        {
            [Kind.Drop] = _ => Rule.Nothing(),
            [Kind.Space] = _ => Flush(),
            [Kind.Alone] = rune =>
            {
                Flush();
                words.Add(rune.ToString());
            },
            [Kind.Join] = rune => current.Append(rune.ToString()),
        };
        foreach (var rune in text.EnumerateRunes())
            actions[Classify(rune)](rune);
        Flush();
        return new[] { cls }.Concat(words.SelectMany(Piece).Take(maxLength - 2)).Append(sep).ToList();
    }

    /// <summary>一個字元在切字時怎麼處理：照順序第一個符合的</summary>
    static Kind Classify(Rune rune) => new (Func<Rune, bool> Test, Kind Kind)[]
        {
            (value => Dropped.Contains(value.Value) | IsControl(value), Kind.Drop),
            (value => KeptControls.Contains(value.Value) | Rune.IsWhiteSpace(value), Kind.Space),
            (value => Within(Chinese, value.Value) | IsPunctuation(value), Kind.Alone),
        }
        .Where(rule => rule.Test(rune)).Select(rule => rule.Kind).DefaultIfEmpty(Kind.Join).First();

    static bool IsControl(Rune rune) => !KeptControls.Contains(rune.Value) & ControlCategories.Contains(Rune.GetUnicodeCategory(rune));

    static bool IsPunctuation(Rune rune) => Within(AsciiPunctuation, rune.Value) | PunctuationCategories.Contains(Rune.GetUnicodeCategory(rune));

    static bool Within((int Low, int High)[] ranges, int value) => ranges.Any(range => (value >= range.Low) & (value <= range.High));

    /// <summary>一個字詞照 WordPiece 拆成 token（從頭找最長的、後面的加 ##）；太長、拆不完整個算 [UNK]</summary>
    IEnumerable<int> Piece(string word)
    {
        var runes = word.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
        var found = new List<int>();
        var begin = runes.Length * Convert.ToInt32(runes.Length > LongestWord);
        while (begin < runes.Length)
        {
            // 從最長的往短的找第一個在字表裡的；都沒有就是 -1，結束拆
            var (end, id) = Enumerable.Range(begin + 1, runes.Length - begin).Reverse()
                .Select(stop => (stop, vocab.GetValueOrDefault(Prefix[Math.Sign(begin)] + string.Concat(runes[begin..stop]), -1)))
                .FirstOrDefault(match => match.Item2 >= 0, (runes.Length, -1));
            found.Add(id);
            begin = end;
        }
        return Rule.Pick(found.Count == 0 | found.Contains(-1), () => new List<int> { unk }, () => found);
    }

    /// <summary>一層 Transformer：自注意力、加回去正規化、前饋、加回去正規化；rows 是要算出幾列（最後一層只要第一列）</summary>
    float[] Layer(float[] x, int count, int layer, int rows)
    {
        var name = $"encoder.layer.{layer}.";
        var query = Linear(x, rows, Hidden, Hidden, name + "attention.self.query");
        var key = Linear(x, count, Hidden, Hidden, name + "attention.self.key");
        var value = Linear(x, count, Hidden, Hidden, name + "attention.self.value");
        var context = new float[rows * Hidden];
        var scale = 1f / MathF.Sqrt(HeadSize);
        Parallel.For(0, rows * Heads, job =>
        {
            var row = job / Heads;
            var head = job % Heads;
            var scores = new float[count];
            var q = query.AsSpan(row * Hidden + head * HeadSize, HeadSize);
            var top = float.MinValue;
            for (var j = 0; j < count; j++)
            {
                scores[j] = Dot(q, key.AsSpan(j * Hidden + head * HeadSize, HeadSize)) * scale;
                top = Math.Max(top, scores[j]);
            }
            var total = 0f;
            for (var j = 0; j < count; j++)
                total += scores[j] = MathF.Exp(scores[j] - top);
            var target = context.AsSpan(row * Hidden + head * HeadSize, HeadSize);
            for (var j = 0; j < count; j++)
            {
                var weight = scores[j] / total;
                var source = value.AsSpan(j * Hidden + head * HeadSize, HeadSize);
                for (var d = 0; d < HeadSize; d++)
                    target[d] += weight * source[d];
            }
        });
        var attention = Linear(context, rows, Hidden, Hidden, name + "attention.output.dense");
        for (var i = 0; i < rows * Hidden; i++)
            attention[i] += x[i];
        Normalize(attention, rows, name + "attention.output.LayerNorm");
        var inner = Linear(attention, rows, Hidden, Inner, name + "intermediate.dense");
        for (var i = 0; i < inner.Length; i++)
            inner[i] = (float)(0.5 * inner[i] * (1 + Erf(inner[i] / Math.Sqrt(2))));
        var output = Linear(inner, rows, Inner, Hidden, name + "output.dense");
        for (var i = 0; i < rows * Hidden; i++)
            output[i] += attention[i];
        Normalize(output, rows, name + "output.LayerNorm");
        return output;
    }

    /// <summary>全連接層：輸出 = 輸入 × 權重的轉置 + 偏差（權重形狀是 [輸出, 輸入]）</summary>
    float[] Linear(float[] x, int rows, int inputs, int outputs, string name)
    {
        var y = new float[rows * outputs];
        Parallel.For(0, outputs, o =>
        {
            var weight = Weight(name + ".weight").Slice(o * inputs, inputs);
            var bias = Weight(name + ".bias")[o];
            for (var r = 0; r < rows; r++)
                y[r * outputs + o] = Dot(x.AsSpan(r * inputs, inputs), weight) + bias;
        });
        return y;
    }

    /// <summary>LayerNorm：每一列減平均、除標準差，再乘 weight 加 bias</summary>
    void Normalize(float[] x, int rows, string name)
    {
        var weight = Weight(name + ".weight");
        var bias = Weight(name + ".bias");
        for (var r = 0; r < rows; r++)
        {
            var row = x.AsSpan(r * Hidden, Hidden);
            double mean = 0, variance = 0;
            foreach (var v in row)
                mean += v;
            mean /= Hidden;
            foreach (var v in row)
                variance += (v - mean) * (v - mean);
            variance /= Hidden;
            var inverse = 1 / Math.Sqrt(variance + Epsilon);
            for (var h = 0; h < Hidden; h++)
                row[h] = (float)((row[h] - mean) * inverse) * weight[h] + bias[h];
        }
    }

    ReadOnlySpan<float> Weight(string name)
    {
        var (offset, length) = tensors[name];
        return new ReadOnlySpan<float>(start + offset, length);
    }

    /// <summary>兩段數字的內積（照 a 的長度算；a 是空的就是 0）</summary>
    internal static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        var width = Vector<float>.Count;
        var i = 0;
        for (; i <= a.Length - width; i += width)
            sum += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
        var total = Vector.Sum(sum);
        for (; i < a.Length; i++)
            total += a[i] * b[i];
        return total;
    }

    /// <summary>誤差函數（GELU 用）；Numerical Recipes 的近似，相對誤差小於 1.2e-7；負數照正數算再加負號</summary>
    static double Erf(double x)
    {
        var z = Math.Abs(x);
        var t = 1 / (1 + 0.5 * z);
        var tail = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 + t * (0.27886807
            + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return Math.CopySign(1 - tail, x);
    }
}
