using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Shared;

/// <summary>Claude Code 記的外掛清單：這個外掛還在不在、裝著哪一版，每一支程式問的都是這一份；data 是 Claude Code 給它的資料資料夾（plugins/data/&lt;外掛&gt;-&lt;市集&gt;）</summary>
internal sealed class Installed(string data)
{
    private readonly string own = Folder.Name(data);

    /// <summary>Claude Code 放外掛的資料夾：清單、市集、每一版的程式檔都在裡面</summary>
    public string Plugins { get; } = Path.GetFullPath(Path.Combine(data, "..", ".."));

    /// <summary>外掛名稱：資料資料夾叫「外掛-市集」</summary>
    public string Name => own.Split('-')[0];

    /// <summary>市集名稱：資料資料夾叫「外掛-市集」</summary>
    private string Market => string.Join("-", own.Split('-').Skip(1));

    /// <summary>放這個外掛每一版程式檔的資料夾：移除之後整個刪掉</summary>
    public string Programs => Path.Combine(Plugins, "cache", Market, Name);

    /// <summary>這份資料專用的名字：同一個資料資料夾算出來的都一樣，服務、鎖都用它；Linux 上寫死在 /tmp 底下，因為暫存資料夾會照每段對話的 TMPDIR 變，各算各的就找不到同一個服務、擋不到別支</summary>
    public string Address
    {
        get
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(data));
            return (OperatingSystem.IsWindows() ? "" : "/tmp/") + Name + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? folder.ToLowerInvariant() : folder)))[..16];
        }
    }

    /// <summary>清單裡的外掛：讀不到、寫到一半的是沒有</summary>
    private JsonObject? Listed => Json.Field(Disk.Json(Path.Combine(Plugins, "installed_plugins.json")), "plugins") as JsonObject;

    /// <summary>使用者移除了這個外掛：清單讀得到、裡面沒有它才算；沒經過市集直接載入的（例：試用）不算</summary>
    public bool Removed => (Directory.Exists(Programs) || Json.Field(Disk.Json(Path.Combine(Plugins, "known_marketplaces.json")), Market) is not null)
        && Listed is { } listed && !listed.ContainsKey(Name + "@" + Market);

    /// <summary>裝著的版本：沒裝、讀不到的是空的</summary>
    public HashSet<string> Versions => Json.List(Listed, Name + "@" + Market).Select(one => Json.Text(one, "version")).ToHashSet();

    /// <summary>看著清單：使用者移除、換版時馬上知道；開始看的那一刻也看一次，才不會漏掉剛改的</summary>
    public FileSystemWatcher Watch(Action look)
    {
        var watcher = new FileSystemWatcher(Plugins, "installed_plugins.json");
        watcher.Changed += (_, _) => look();
        watcher.Created += (_, _) => look();
        watcher.Renamed += (_, _) => look();
        Full.Start(watcher);
        look();
        return watcher;
    }

    /// <summary>一個外掛資料夾是哪一版：宣告檔寫的版本</summary>
    public static string VersionOf(string plugin) => Json.Text(Disk.Json(Path.Combine(plugin, ".claude-plugin", "plugin.json")), "version");

    /// <summary>外掛資料夾裡的程式：Windows 直接開，Linux 由啟動檔挑這台能用的那一支</summary>
    public string Program(string plugin) => Path.Combine(plugin, "bin", OperatingSystem.IsWindows() ? Name + ".exe" : Name);

    /// <summary>被交辦的記號：帶著它的那一支一定自己做完，不再交給別支，所以最多只多開一支</summary>
    public string Mark => Name.ToUpperInvariant() + "_PASSED";

    /// <summary>換上的那一版的外掛資料夾：開著的對話叫到舊版的程式，做事的也是新版；被交辦的、mine 就是裝著的那一版、沒經過市集直接載入的，是空的</summary>
    public string Newer(string mine)
    {
        if (Environment.GetEnvironmentVariable(Mark) is not null)
        {
            return "";
        }

        var installed = Json.List(Listed, Name + "@" + Market);
        var folder = Json.Text(installed.FirstOrDefault(), "installPath");
        return installed.Any(one => Json.Text(one, "version") == VersionOf(mine)) || !File.Exists(Program(folder)) ? "" : folder;
    }

    /// <summary>交給換上的那一版做：它答什麼就是什麼；開不起來是沒有</summary>
    public string? Passed(string plugin, string[] arguments, string input) => Edge.Guard(() =>
    {
        var plain = new UTF8Encoding(false);
        var start = new ProcessStartInfo(Program(plugin), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = plain, StandardOutputEncoding = plain };
        start.Environment["CLAUDE_PLUGIN_ROOT"] = plugin;
        start.Environment[Mark] = "1";
        using var process = Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        return process.StandardOutput.ReadToEnd();
    }, (string?)null);
}
