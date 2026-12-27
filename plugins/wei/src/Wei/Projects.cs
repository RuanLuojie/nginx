using System.Text.RegularExpressions;

namespace Wei;

/// <summary>分成 public、private 兩格的專案：專案資料夾和它的兩格</summary>
internal sealed record Split(string Root, string Public, string Private);

/// <summary>一個檔、一個資料夾在哪個專案：往上找到的第一個分兩格的專案或 git repo；都不是的，專案就是對話開的資料夾</summary>
internal static partial class Projects
{
    /// <summary>這段對話開的資料夾：Claude Code 交來的 CLAUDE_PROJECT_DIR（AI 切換資料夾也不變），沒有就用事件裡的 cwd</summary>
    public static string Opened(string cwd) => Rule.First(Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR") + "", cwd);

    /// <summary>
    /// 分成兩格的專案：path 往上第一個符合的那一層；不是這種專案是 null。
    /// public 是建了 git repo、或旁邊有 private 的那一格（專案裡別的叫 public 的資料夾不算）；private 是旁邊有 public 的那一格
    /// </summary>
    public static Split? SplitOf(Place place, string path)
    {
        var (open, closed) = (place.Say("public_dir"), place.Say("private_dir"));
        return Folder.Up(path).Skip(1)
            .Where(folder => ((Folder.Name(folder) == open) & (Path.Exists(Path.Combine(folder, ".git")) | Directory.Exists(Path.Combine(folder, "..", closed))))
                | ((Folder.Name(folder) == closed) & Directory.Exists(Path.Combine(folder, "..", open))))
            .Select(folder => Path.GetDirectoryName(folder) + "")
            .Select(root => new Split(root, Path.Combine(root, open), Path.Combine(root, closed)))
            .FirstOrDefault();
    }

    /// <summary>
    /// 一個檔在哪個專案（專案資料夾的路徑）；不在任何專案裡是空的。裡面有 .git 的 private 是專案的一格，專案是它的上一層，旁邊有沒有 public 都一樣。
    /// 家目錄不當成專案（例：家目錄本身是存設定檔的 git repo）
    /// </summary>
    public static string RootOf(Place place, string path)
    {
        var (open, closed) = (place.Say("public_dir"), place.Say("private_dir"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = Folder.Up(path).Skip(1).FirstOrDefault(folder =>
            Path.Exists(Path.Combine(folder, open, ".git"))
            | (Directory.Exists(Path.Combine(folder, open)) & Directory.Exists(Path.Combine(folder, closed)))
            | (Path.Exists(Path.Combine(folder, closed, ".git")) & !Folder.Same(folder, home))
            | (Path.Exists(Path.Combine(folder, ".git")) & !Folder.Same(folder, home) & ((Folder.Name(folder) != closed) | Folder.Same(Path.GetDirectoryName(folder) + "", home))), "");
        // 近的那一層是 public 自己的 git repo：專案是裝著兩格的那一層
        var root = new[] { SplitOf(place, path) }.Where(split => split != null).Select(split => split!.Root).Where(outer => Folder.Under(found, outer)).FirstOrDefault(found);
        // git worktree（同一個 repo 另開的一份資料夾）：跟原本的 repo 是同一個專案
        return Worktree().Matches(Disk.Read(Path.Combine(Rule.First(found, "."), ".git"))).Take(found.Length).Select(match => RootOf(place, Path.Combine(match.Groups[1].Value, "x"))).Where(main => main.Length > 0).FirstOrDefault(root);
    }

    [GeneratedRegex(@"\Agitdir:\s*(.+)[\\/]\.git[\\/]worktrees[\\/]")]
    private static partial Regex Worktree();

    /// <summary>一個檔在哪個專案；不在專案裡、在對話開的資料夾底下，就是那個資料夾；都不是是空的（wei 不管那個檔）</summary>
    public static string Of(Place place, string path, string opened) =>
        Rule.First(RootOf(place, path), new[] { opened }.Where(folder => Folder.Under(path, folder)).Select(folder => Rule.First(RootOf(place, Path.Combine(folder, "x")), Full(folder))).FirstOrDefault(""));

    static string Full(string folder) => Edge.Guard(() => Folder.Trimmed(Path.GetFullPath(folder)), folder);

    /// <summary>一個專案資料夾，PLAN 記在哪個路徑底下：存過的就是它；存過的搬了家（同名、舊的資料夾不在了）是舊的那個路徑；沒存過是資料夾自己</summary>
    public static string Kept(Book book, string folder)
    {
        var known = book.Plans.Select(plan => plan.Project).Distinct().ToList();
        return Rule.First(known.Where(project => Folder.Same(project, folder)).FirstOrDefault(""),
            known.Where(project => string.Equals(Folder.Name(project), Folder.Name(folder), StringComparison.OrdinalIgnoreCase) & !Directory.Exists(project)).FirstOrDefault(""), folder);
    }

    /// <summary>
    /// Claude 寫的專案（資料夾的路徑，或存過的專案的名稱），PLAN 記在哪個路徑底下：路徑先照上面找到專案資料夾；找不到是空的
    /// </summary>
    /// <param name="given">Claude 寫的字；沒寫就是對話開的資料夾</param>
    public static string Resolve(Place place, Book book, string given, string opened)
    {
        var wanted = Rule.First(given.Trim(), opened);
        var known = book.Plans.Select(plan => plan.Project).Distinct().ToList();
        var folder = new[] { wanted }.Where(text => (text.IndexOfAny(['/', '\\']) >= 0) & Directory.Exists(text)).Select(text => Of(place, Path.Combine(Full(text), "x"), Full(text))).FirstOrDefault("");
        var same = known.Where(project => Folder.Same(project, Rule.First(folder, wanted)));
        var named = known.Where(project => string.Equals(Folder.Name(project), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return Rule.First(same.FirstOrDefault(""), Kept(book, folder), named.Where(_ => named.Count == 1).FirstOrDefault(""));
    }
}
