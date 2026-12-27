using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>
/// wei 的入口：hook &lt;參數&gt;（Claude Code 的每個 hook 事件，從標準輸入讀事件）、mcp（給 Claude 查 PLAN 和知識的工具）、
/// organize &lt;對話編號&gt;（背景整理一段對話）、vectors &lt;資料資料夾&gt;（搬舊知識時一次算好向量）、
/// remove &lt;資料資料夾&gt;（移除前把 PLAN 寫回各專案的 PLAN.md、刪掉資料檔）、embed（開發用：算一段字的向量）
/// </summary>
internal static class Program
{
    const string Usage = "用法：wei hook <第幾份規則 | said> | wei mcp | wei organize <對話編號> | wei remove <wei 的資料資料夾> | wei vectors <wei 的資料資料夾> | wei embed <模型資料夾> <最多幾個 token>（字從標準輸入）";

    /// <summary>每個指令要幾個參數（含指令本身）、要不要找得到位置、怎麼做</summary>
    static readonly Dictionary<string, (int Arguments, bool NeedsPlace, Func<string[], Place?, int> Run)> Commands = new()
    {
        ["hook"] = (1, false, (args, place) => Hook(args.ElementAtOrDefault(1) + "", place)),
        ["mcp"] = (1, false, (_, place) => Tools(place)),
        ["organize"] = (2, true, (args, place) => Organize(args[1], place!)),
        ["remove"] = (2, false, (args, _) => Remove(args[1])),
        ["vectors"] = (2, false, (args, _) => Vectors(args[1])),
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

    static string Input() => new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)).ReadToEnd();

    /// <summary>處理一個 hook 事件：讀標準輸入的事件，印出要交給 Claude Code 的 JSON；找不到位置、不是 JSON 物件就不做</summary>
    static int Hook(string mode, Place? place)
    {
        var payload = Json.Parse(Input()) as JsonObject;
        foreach (var (where, happened) in new[] { (place, payload) }.Where(pair => (pair.place != null) & (pair.payload != null)))
        {
            var tuning = new Lazy<Tuning>(() => Tuning.Load(Path.Combine(where!.Model, "tuning.json")));
            using var bert = new Loaded(where!.Model);
            // 在程式資料夾裡跑：Windows 刪不掉正在當工作資料夾的資料夾，放在資料資料夾的話，背景還在做時移除外掛會留下空資料夾
            new Hooks(where, mode, () => tuning.Value, () => bert.Value, arguments => Spawn.Detached(arguments, where.Plugin)).Answer(happened!, Print);
        }
        return 0;
    }

    static void Print(string output)
    {
        var stdout = Console.OpenStandardOutput();
        stdout.Write(Encoding.UTF8.GetBytes(output));
        stdout.Flush();
    }

    static int Tools(Place? place)
    {
        new Mcp(place).Serve(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)), Console.OpenStandardOutput());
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

    /// <summary>移除 wei 之前：把 PLAN 寫回各專案的 PLAN.md，全部寫成了才刪掉資料檔；有寫不回去的就不刪，印出是哪個專案</summary>
    static int Remove(string data)
    {
        var place = Place.At(data);
        var book = Rule.Pick(place != null, () => Store.Read(place!), () => null);
        var left = Rule.Pick(book != null, () => Plans.WriteBack(place!, book!), () => ["資料檔讀不出來"]);
        Rule.Pick(left.Count == 0, () => Disk.DeleteFolder(place!.Home), Rule.Nothing);
        Print(new Dictionary<bool, Func<string>>
        {
            [true] = () => string.Concat(book!.Plans.Select(plan => plan.Project).DistinctBy(Folder.Key).Select(project => $"PLAN 寫回 {project}\n")) + "資料檔刪掉了\n",
            [false] = () => "資料檔沒有刪，這幾個寫不回去：\n" + string.Concat(left.Select(project => project + "\n")),
        }[left.Count == 0]());
        return Convert.ToInt32(left.Count > 0);
    }

    /// <summary>搬舊知識用：資料檔裡還沒算向量的格，一次算好</summary>
    static int Vectors(string data)
    {
        var place = Place.At(data)!;
        var tuning = Tuning.Load(Path.Combine(place.Model, "tuning.json"));
        using var bert = new Loaded(place.Model);
        var change = Store.Change(place, book =>
        {
            var empty = book.Items.Where(item => item.Vector.Length == 0).ToList();
            foreach (var item in empty)
                item.Vector = bert.Value.Embed(item.Body, tuning.ItemLength);
            Print($"算好 {empty.Count} 格\n");
            return new Change(empty.Count > 0, "");
        });
        Print(change.Why);
        return Convert.ToInt32(change.Why.Length > 0);
    }

    /// <summary>開發用：算標準輸入那段字的向量，印成 JSON（切字的結果、向量）</summary>
    static int Embed(string folder, int length)
    {
        var text = Input();
        using var bert = new Bert(folder);
        var ids = new JsonArray(bert.Tokenize(text, length).Select(id => (JsonNode)id).ToArray());
        var vector = new JsonArray(bert.Embed(text, length).Select(value => (JsonNode)value).ToArray());
        Print(Json.Line(new JsonObject { ["ids"] = ids, ["vector"] = vector }));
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
