using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>wei 用到的位置：外掛資料夾（程式、規則、模型、給 Claude 的字）、資料資料夾（這台電腦跑起來的紀錄）</summary>
internal sealed class Place
{
    readonly Lazy<JsonNode?> texts, running;
    readonly Lazy<Link> link;

    /// <param name="plugin">外掛資料夾</param>
    /// <param name="data">Claude Code 給這個外掛的資料資料夾（CLAUDE_PLUGIN_DATA）</param>
    public Place(string plugin, string data)
    {
        Plugin = plugin;
        Data = data;
        Installed = new(data);
        link = new(() => new Link(this));
        texts = new(() => Disk.Json(Path.Combine(plugin, "text", "wei.json")));
        running = new(() => Disk.Json(Path.Combine(plugin, "text", "running.json")));
    }

    public string Plugin { get; }

    public string Data { get; }

    /// <summary>給 Claude 的字和資料夾名字（text/wei.json）</summary>
    public JsonNode? Texts => texts.Value;

    /// <summary>同市集的外掛互相看有沒有啟動、要告訴使用者的字（text/running.json）</summary>
    public JsonNode? Running => running.Value;

    /// <summary>取固定文字：給 Claude 的字集中放在文字檔</summary>
    public string Say(string name) => Json.Text(Texts, name);

    /// <summary>取資料夾位置：資料放哪裡由文字檔決定</summary>
    public string In(string name) => Path.Combine(Data, Say(name));

    /// <summary>連到微服務</summary>
    public Link Link => link.Value;

    /// <summary>這支程式讀過的 PLAN：同一次 hook 不重問</summary>
    public Book? Kept { get; set; }

    /// <summary>讀不到 PLAN 的原因；讀得到是空的</summary>
    public string Failed { get; set; } = "";

    /// <summary>忘掉讀過的：下一次重新問服務</summary>
    public void Forget() => (Kept, Failed) = (null, "");

    /// <summary>這一版：外掛宣告檔寫的版本</summary>
    public string Version => Installed.VersionOf(Plugin);

    public string Talks => Path.Combine(Data, "talks");
    public string Log => Path.Combine(Data, "wei.log");
    public string Model => Path.Combine(Plugin, "model");
    public string Text => Path.Combine(Plugin, "text");

    /// <summary>Claude Code 記的：這個外掛還在不在、裝著哪一版</summary>
    public Installed Installed { get; }

    /// <summary>由環境變數定位：找出外掛和資料資料夾，缺一個就不做事</summary>
    public static Place? FromEnvironment() => At(Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_DATA") + "");

    /// <summary>由指定資料夾定位：開機時 Windows 直接開它，沒有環境變數</summary>
    public static Place? At(string data)
    {
        var plugin = new[] { Environment.GetEnvironmentVariable("CLAUDE_PLUGIN_ROOT") + "" }
            .Concat(Folder.Up(AppContext.BaseDirectory))
            .FirstOrDefault(folder => (folder.Length > 0) & File.Exists(Path.Combine(folder, "model", "index.json")), "");
        return data.Trim().Length > 0 && plugin.Length > 0 ? new Place(plugin, data) : null;
    }

    /// <summary>寫一行紀錄：出問題時查得到，超過 1 MB 換檔</summary>
    public void Write(string what) => Edge.Guard(() =>
    {
        Directory.CreateDirectory(Data);
        if (Edge.Guard(() => new FileInfo(Log).Length, 0L) > 1_000_000)
        {
            File.Move(Log, Log + ".old", true);
        }

        File.AppendAllText(Log, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {what}\n", Encoding.UTF8);
    });
}
