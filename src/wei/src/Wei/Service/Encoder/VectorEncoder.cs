using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Numerics.Tensors;
using System.Text.Json;
using Microsoft.ML.Tokenizers;

namespace Wei.Service.Encoder;

/// <summary>向量轉換：讓查詢能用意思找到 PLAN，字不送到電腦外面</summary>
public sealed unsafe class VectorEncoder : IDisposable
{
    private const int Width = 768;
    private const int Head = 256;
    private const int Heads = 3;

    /// <summary>最多讀幾個字：使用者在等的那句話讀前面就好，不讓他等太久</summary>
    private static readonly Dictionary<string, int> Longest = new()
    {
        ["query"] = 512,
        ["document"] = 2048,
    };

    /// <summary>提示：每一種用途給模型的提示</summary>
    private static readonly Dictionary<string, string> Prompts = new()
    {
        ["query"] = "task: search result | query: ",
        ["document"] = "title: none | text: ",
    };

    private readonly Tokenizer tokenizer;
    private readonly Dictionary<string, Block> blocks;
    private readonly List<IDisposable> open = [];

    /// <summary>載入模型：權重留在硬碟上，用到才讀進記憶體</summary>
    public VectorEncoder(string folder)
    {
        using var vocabulary = File.OpenRead(Path.Combine(folder, "tokenizer.model"));
        tokenizer = SentencePieceTokenizer.Create(vocabulary, addBeginningOfSentence: true, addEndOfSentence: true);

        var files = new Dictionary<string, nint>();
        foreach (var path in Directory.GetFiles(folder, "weights-*.bin"))
        {
            var file = MemoryMappedFile.CreateFromFile(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, false);
            var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* start = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
            files[Path.GetFileName(path)] = (nint)start;
            open.AddRange([view, file]);
        }

        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "index.json")));
        blocks = index.RootElement.EnumerateObject().ToDictionary(one => one.Name, one => new Block(
            one.Value.GetProperty("shape")[0].GetInt32(),
            one.Value.GetProperty("shape").EnumerateArray().Last().GetInt32(),
            one.Value.TryGetProperty("scale", out var scale) ? scale.GetSingle() : 1,
            one.Value.TryGetProperty("zero", out var zero) ? zero.GetInt32() : 0,
            [.. one.Value.GetProperty("pieces").EnumerateArray().Select(piece => (piece.GetProperty("row").GetInt32(), files[piece.GetProperty("file").GetString()!] + piece.GetProperty("offset").GetInt32()))]));
    }

    /// <summary>轉成向量：把一段文字轉成 768 維向量</summary>
    public float[] Encode(string purpose, string text)
    {
        var ids = tokenizer.EncodeToIds(Prompts[purpose] + text);
        var count = Math.Min(ids.Count, Longest[purpose]);
        var state = new float[count * Width];
        for (var at = 0; at < count; at++)
        {
            Read(blocks["embed_tokens"], ids[at], state.AsSpan(at * Width, Width));
        }

        TensorPrimitives.Multiply(state, MathF.Sqrt(Width), state);

        for (var layer = 0; layer < 24; layer++)
        {
            var name = $"layers.{layer}.";
            var reach = layer % 6 == 5 ? "global" : "local";
            var given = Normalize(state, name + "input_layernorm");
            var query = Normalize(Multiply(given, name + "attn.q_proj"), name + "attn.q_norm");
            var key = Normalize(Multiply(given, name + "attn.k_proj"), name + "attn.k_norm");
            var value = Multiply(given, name + "attn.v_proj");
            Rotate(query, Heads, reach);
            Rotate(key, 1, reach);

            var seen = new float[count * Width];
            Parallel.For(0, count * Heads, one =>
            {
                var weights = new float[count];
                for (var at = 0; at < count; at++)
                {
                    weights[at] = TensorPrimitives.Dot<float>(query.AsSpan(one * Head, Head), key.AsSpan(at * Head, Head)) * 0.0625f;
                }

                TensorPrimitives.SoftMax(weights, weights);
                var into = seen.AsSpan(one * Head, Head);
                for (var at = 0; at < count; at++)
                {
                    TensorPrimitives.MultiplyAdd(value.AsSpan(at * Head, Head), weights[at], into, into);
                }
            });
            TensorPrimitives.Add(state, Normalize(Multiply(seen, name + "attn.o_proj"), name + "post_attention_layernorm"), state);

            given = Normalize(state, name + "pre_feedforward_layernorm");
            var gate = Multiply(given, name + "mlp.gate_proj");
            for (var at = 0; at < gate.Length; at++)
            {
                gate[at] = 0.5f * gate[at] * (1 + MathF.Tanh(0.7978845608f * (gate[at] + (0.044715f * gate[at] * gate[at] * gate[at]))));
            }

            TensorPrimitives.Multiply(gate, Multiply(given, name + "mlp.up_proj"), gate);
            TensorPrimitives.Add(state, Normalize(Multiply(gate, name + "mlp.down_proj"), name + "post_feedforward_layernorm"), state);
        }

        state = Normalize(state, "layers.24.final_norm_layernorm");
        var mean = new float[Width];
        for (var at = 0; at < count; at++)
        {
            TensorPrimitives.Add(mean, state.AsSpan(at * Width, Width), mean);
        }

        TensorPrimitives.Divide(mean, count, mean);
        var vector = Multiply(Multiply(mean, "dense_1"), "dense_2");
        TensorPrimitives.Divide(vector, MathF.Sqrt(TensorPrimitives.SumOfSquares<float>(vector) + 1e-6f), vector);
        return vector;
    }

    /// <summary>釋放模型：服務關閉時放掉權重檔</summary>
    public void Dispose() => open.ForEach(one => one.Dispose());

    /// <summary>讀一列：八位元的權重換回浮點</summary>
    private static void Read(Block block, int row, Span<float> into)
    {
        var (first, start) = block.Pieces.Last(piece => piece.Row <= row);
        var from = (sbyte*)start + ((long)(row - first) * block.Width);
        var zero = new Vector<int>(block.Zero);
        var scale = new Vector<float>(block.Scale);
        for (var at = 0; at < into.Length; at += Vector<sbyte>.Count)
        {
            System.Numerics.Vector.Widen(System.Numerics.Vector.Load(from + at), out var low, out var high);
            System.Numerics.Vector.Widen(low, out var one, out var two);
            System.Numerics.Vector.Widen(high, out var three, out var four);
            (System.Numerics.Vector.ConvertToSingle(one - zero) * scale).CopyTo(into[at..]);
            (System.Numerics.Vector.ConvertToSingle(two - zero) * scale).CopyTo(into[(at + Vector<float>.Count)..]);
            (System.Numerics.Vector.ConvertToSingle(three - zero) * scale).CopyTo(into[(at + (2 * Vector<float>.Count))..]);
            (System.Numerics.Vector.ConvertToSingle(four - zero) * scale).CopyTo(into[(at + (3 * Vector<float>.Count))..]);
        }
    }

    /// <summary>乘權重：每一個字的狀態乘上一塊權重</summary>
    private float[] Multiply(float[] given, string name)
    {
        var block = blocks[name];
        var rows = block.Rows;
        var count = given.Length / rows;
        var result = new float[count * block.Width];
        var share = Math.Max(1, rows / 16);
        var gate = new Lock();
        Parallel.For(0, (rows + share - 1) / share, () => (Sum: new float[result.Length], Row: new float[4 * block.Width]), (part, _, own) =>
        {
            for (var row = part * share; row < Math.Min(rows, (part + 1) * share); row += 4)
            {
                for (var next = 0; next < 4; next++)
                {
                    Read(block, row + next, own.Row.AsSpan(next * block.Width, block.Width));
                }

                fixed (float* weights = own.Row, sums = own.Sum)
                {
                    for (var at = 0; at < count; at++)
                    {
                        var x = given.AsSpan((at * rows) + row, 4);
                        var (a, b, c, d) = (new Vector<float>(x[0]), new Vector<float>(x[1]), new Vector<float>(x[2]), new Vector<float>(x[3]));
                        var sum = sums + (at * block.Width);
                        for (var column = 0; column < block.Width; column += Vector<float>.Count)
                        {
                            var from = weights + column;
                            System.Numerics.Vector.Store(System.Numerics.Vector.FusedMultiplyAdd(System.Numerics.Vector.Load(from), a, System.Numerics.Vector.FusedMultiplyAdd(System.Numerics.Vector.Load(from + block.Width), b, System.Numerics.Vector.FusedMultiplyAdd(System.Numerics.Vector.Load(from + (2 * block.Width)), c, System.Numerics.Vector.FusedMultiplyAdd(System.Numerics.Vector.Load(from + (3 * block.Width)), d, System.Numerics.Vector.Load(sum + column))))), sum + column);
                        }
                    }
                }
            }

            return own;
        }, own =>
        {
            lock (gate)
            {
                TensorPrimitives.Add(result, own.Sum, result);
            }
        });
        return result;
    }

    /// <summary>正規化：每一列調成同樣的大小，再乘上那一塊的比例</summary>
    private float[] Normalize(float[] given, string name)
    {
        var block = blocks[name];
        var weight = new ReadOnlySpan<float>((void*)block.Pieces[0].Start, block.Width);
        var result = new float[given.Length];
        for (var at = 0; at < given.Length; at += block.Width)
        {
            var row = given.AsSpan(at, block.Width);
            TensorPrimitives.Multiply(row, 1 / MathF.Sqrt((TensorPrimitives.SumOfSquares<float>(row) / block.Width) + 1e-6f), result.AsSpan(at, block.Width));
            TensorPrimitives.Multiply(result.AsSpan(at, block.Width), weight, result.AsSpan(at, block.Width));
        }

        return result;
    }

    /// <summary>標上位置：讓模型知道每個字排在第幾個</summary>
    private void Rotate(float[] given, int heads, string reach)
    {
        const int half = Head / 2;
        var (cos, sin, first) = (new float[half], new float[half], new float[half]);
        for (var at = 0; at < given.Length / Head; at++)
        {
            Read(blocks["cos_cache_" + reach], at / heads, cos);
            Read(blocks["sin_cache_" + reach], at / heads, sin);
            var one = given.AsSpan(at * Head, half);
            var two = given.AsSpan((at * Head) + half, half);
            for (var column = 0; column < half; column++)
            {
                first[column] = (cos[column] * one[column]) - (sin[column] * two[column]);
                two[column] = (sin[column] * one[column]) + (cos[column] * two[column]);
            }

            first.CopyTo(one);
        }
    }

    /// <summary>一塊權重：在檔裡的位置，和換回浮點要的數字</summary>
    private sealed record Block(int Rows, int Width, float Scale, int Zero, (int Row, nint Start)[] Pieces);
}
