using System.Text;
using System.Text.Json.Nodes;

namespace Ssot;

/// <summary>
/// ssot 的入口：
/// hook（Claude Code 的每個 hook 事件，從標準輸入讀事件）、mcp（給 Claude 查某一條知識的工具）、organize &lt;對話編號&gt;（背景整理一段對話）、
/// embed（開發用：算一段字的向量）
/// </summary>
internal static class Program
{
    const string Usage = "用法：ssot hook | ssot mcp | ssot organize <對話編號> | ssot embed <模型資料夾> <最多幾個 token>（字從標準輸入）";

    /// <summary>每個指令要幾個參數（含指令本身）、要不要找得到位置、怎麼做</summary>
    static readonly Dictionary<string, (int Arguments, bool NeedsPlace, Func<string[], Place?, int> Run)> Commands = new()
    {
        ["hook"] = (1, false, (_, place) => Hook(place)),
        ["mcp"] = (1, false, (_, place) => Tools(place)),
        ["organize"] = (2, true, (args, place) => Organize(args[1], place!)),
        ["embed"] = (3, false, (args, _) => Embed(args[1], int.Parse(args[2]))),
    };

    /// <summary>出錯時：hook 不能擋住 Claude Code，照樣正常結束；其他指令回 1</summary>
    static readonly Dictionary<string, int> FailureCodes = new() { ["hook"] = 0 };

    static int Main(string[] args)
    {
        var command = args.FirstOrDefault("");
        var place = Place.FromEnvironment();
        var (arguments, needsPlace, run) = Commands.GetValueOrDefault(command, (int.MaxValue, false, (_, _) => 2));
        var usable = (args.Length >= arguments) & (!needsPlace | (place != null));
        return Edge.Outermost(
            () => Rule.Pick(usable, () => run(args, place), () =>
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }),
            error => Rule.Pick(place != null, () => place!.Write($"{command} 出錯：{error}"), Rule.Nothing),
            FailureCodes.GetValueOrDefault(command, 1));
    }

    /// <summary>處理一個 hook 事件：讀標準輸入的事件，印出要交給 Claude Code 的 JSON；找不到位置、不是 JSON 物件就不做</summary>
    static int Hook(Place? place)
    {
        var payload = Json.Parse(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd()) as JsonObject;
        foreach (var (where, events) in new[] { (place, payload) }.Where(pair => (pair.place != null) & (pair.payload != null)))
        {
            var tuning = new Lazy<Tuning>(() => Tuning.Load(Path.Combine(where!.Model, "tuning.json")));
            using var bert = new Loaded(where!.Model);
            new Hooks(where, () => tuning.Value, () => bert.Value, arguments =>
            {
                Directory.CreateDirectory(where.Kb);
                // 在程式資料夾裡跑：Windows 刪不掉正在當工作資料夾的資料夾，放在資料資料夾的話，整理途中移除外掛會留下空資料夾
                Spawn.Detached(arguments, where.Plugin);
            }).Answer(events!, Print);
        }
        return 0;
    }

    static void Print(string? output)
    {
        var stdout = Console.OpenStandardOutput();
        stdout.Write(Encoding.UTF8.GetBytes(output + ""));
        stdout.Flush();
    }

    /// <summary>給 Claude 查知識的工具；找不到位置就當知識庫是空的</summary>
    static int Tools(Place? place)
    {
        new Mcp(() => new[] { place }.Where(found => found != null).Select(found => Store.ReadOrEmpty(found!)).FirstOrDefault(new Book()))
            .Serve(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)), Console.OpenStandardOutput());
        return 0;
    }

    /// <summary>背景整理一段對話</summary>
    static int Organize(string sessionId, Place place)
    {
        Spawn.LeaveSession();
        var tuning = Tuning.Load(Path.Combine(place.Model, "tuning.json"));
        using var bert = new Loaded(place.Model);
        new Organizer(place, tuning, () => bert.Value, new Writer(place).Ask).Run(sessionId);
        return 0;
    }

    /// <summary>開發用：算標準輸入那段字的向量，印成 JSON（切字的結果、向量）</summary>
    static int Embed(string folder, int length)
    {
        var text = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd();
        using var bert = new Bert(folder);
        var ids = new JsonArray(bert.Tokenize(text, length).Select(id => (JsonNode)id).ToArray());
        var vector = new JsonArray(bert.Embed(text, length).Select(value => (JsonNode)value).ToArray());
        Console.Out.Write(Json.Line(new JsonObject { ["ids"] = ids, ["vector"] = vector }));
        return 0;
    }

    /// <summary>用到才載入的模型；結束時有載入過才放掉</summary>
    sealed class Loaded(string folder) : IDisposable
    {
        readonly Lazy<Bert> bert = new(() => new Bert(folder));

        public Bert Value => bert.Value;

        public void Dispose()
        {
            foreach (var loaded in new[] { bert }.Where(lazy => lazy.IsValueCreated))
                loaded.Value.Dispose();
        }
    }
}
