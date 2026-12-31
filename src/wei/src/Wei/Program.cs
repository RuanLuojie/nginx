using System.Text;
using System.Text.Json.Nodes;
using Wei.Service.Entry;

namespace Wei;

/// <summary>wei 的入口：hook、給 Claude 的工具、面板的查詢、微服務都從這一支程式開始</summary>
internal static class Program
{
    private const string Usage = "用法：wei hook <第幾份規則 | said> | wei mcp | wei ask（要問微服務的事從標準輸入，一個 JSON，例：{\"ask\":\"rows\"}） | wei serve <資料資料夾> <開好時要通知的管道>（微服務本身，由 wei 自己開） | wei open <資料資料夾>（開機時開微服務；wei 已經移除的，把留下的刪掉） | wei remove <資料資料夾>（Linux：wei 移除之後把留下的刪掉；沒移除的不動）";

    /// <summary>程式入口：hook 出錯也不擋住 Claude Code</summary>
    public static int Main(string[] args)
    {
        var command = args.FirstOrDefault("");
        if (command == "postgres")
        {
            return Server.Lower(args[1..]);
        }

        var place = command is "serve" or "open" or "remove" ? Place.At(args.ElementAtOrDefault(1) ?? "") : Place.FromEnvironment();
        try
        {
            if (command == "serve" && place is not null)
            {
                return Server.Open(place, args[2]);
            }

            var mode = args.ElementAtOrDefault(1) ?? "";
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var output = Console.OpenStandardOutput();
            if (command is "hook" or "ask" && place is not null && place.Installed.Newer(place.Plugin) is { Length: > 0 } newer)
            {
                output.Write(Encoding.UTF8.GetBytes(place.Installed.Passed(newer, args, input.ReadToEnd()) ?? ""));
                return 0;
            }

            if (command == "hook")
            {
                if (Json.Parse(input.ReadToEnd()) is JsonObject payload && place is not null)
                {
                    new Hooks(place, mode).Answer(payload, text => output.Write(Encoding.UTF8.GetBytes(text)));
                }

                return 0;
            }

            if (command == "mcp")
            {
                new Mcp(place).Serve(input, output);
                return 0;
            }

            if (command == "ask" && place is not null && Json.Parse(input.ReadToEnd()) is JsonObject request)
            {
                var (done, failed) = place.Link.Ask(request);
                output.Write(Encoding.UTF8.GetBytes(Json.Line(new JsonObject { ["done"] = done?.DeepClone(), ["failed"] = failed })));
                return 0;
            }

            if (command == "open" && place is not null)
            {
                return place.Link.Open() ? 0 : 1;
            }

            if (command == "remove" && place is not null)
            {
                Removal.Finish(place.Installed, place.Data, Earlier.Of(place.Data), int.Parse(args.ElementAtOrDefault(2) ?? "0"));
                return 0;
            }

            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (Exception e)
        {
            place?.Write($"{command} 出錯：{e}");
            return command == "hook" ? 0 : 1;
        }
    }
}
