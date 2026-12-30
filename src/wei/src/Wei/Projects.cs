using System.Text.RegularExpressions;

namespace Wei;

/// <summary>分成 public、private 兩格的專案：專案資料夾和它的兩格</summary>
internal sealed record Split(string Root, string Public, string Private);

/// <summary>一個檔、一個資料夾在哪個專案：往上找到的第一個分兩格的專案或 git repo；都不是的，專案就是對話開的資料夾</summary>
internal static partial class Projects
{
    /// <summary>這段對話開的資料夾：Claude Code 交來的 CLAUDE_PROJECT_DIR（AI 切換資料夾也不變），沒有就用事件裡的 cwd</summary>
    public static string Opened(string cwd) => Rule.First(Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR") + "", cwd);

    /// <summary>認出公開私有兩格的專案：兩格算同一個專案</summary>
    public static Split? SplitOf(Place place, string path)
    {
        var (open, closed) = (place.Say("public_dir"), place.Say("private_dir"));
        foreach (var folder in Folder.Up(path).Skip(1))
        {
            var root = Path.GetDirectoryName(folder) + "";
            if ((Folder.Name(folder) == open && (Path.Exists(Path.Combine(folder, ".git")) || Directory.Exists(Path.Combine(root, closed))))
                || (Folder.Name(folder) == closed && Directory.Exists(Path.Combine(root, open))))
            {
                return new Split(root, Path.Combine(root, open), Path.Combine(root, closed));
            }
        }

        return null;
    }

    /// <summary>找檔案所屬專案：家目錄不當專案</summary>
    public static string RootOf(Place place, string path)
    {
        var (open, closed) = (place.Say("public_dir"), place.Say("private_dir"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = "";
        foreach (var folder in Folder.Up(path).Skip(1))
        {
            var repo = Path.Exists(Path.Combine(folder, ".git")) && (Folder.Name(folder) != closed || Folder.Same(Path.GetDirectoryName(folder) + "", home));
            if (Path.Exists(Path.Combine(folder, open, ".git"))
                || (Directory.Exists(Path.Combine(folder, open)) && Directory.Exists(Path.Combine(folder, closed)))
                || (!Folder.Same(folder, home) && (repo || Path.Exists(Path.Combine(folder, closed, ".git")))))
            {
                found = folder;
                break;
            }
        }

        if (found.Length == 0)
        {
            return "";
        }

        var worktree = Worktree().Match(Disk.Read(Path.Combine(found, ".git")));
        if (worktree.Success && RootOf(place, Path.Combine(worktree.Groups[1].Value, "x")) is { Length: > 0 } main)
        {
            return main;
        }

        return SplitOf(place, path) is { } split && Folder.Under(found, split.Root) ? split.Root : found;
    }

    /// <summary>比對 worktree 指向：worktree 算回原本的專案</summary>
    [GeneratedRegex(@"\Agitdir:\s*(.+)[\\/]\.git[\\/]worktrees[\\/]")]
    private static partial Regex Worktree();

    /// <summary>檔在哪個專案：每一種查詢都照同一個專案資料夾算</summary>
    public static string Of(Place place, string path, string opened, Func<Book> book)
    {
        var root = RootOf(place, path);
        return root.Length > 0 || !Folder.Under(path, opened) ? root : Rule.First(
            RootOf(place, Path.Combine(opened, "x")),
            book().Folders.Values.Where(project => Folder.Under(path, project) && Folder.Under(project, opened)).MaxBy(project => project.Length) ?? "",
            Full(opened));
    }

    /// <summary>完整的路徑：寫法不同的同一個資料夾比得起來</summary>
    private static string Full(string folder) => Edge.Guard(() => Folder.Trimmed(Path.GetFullPath(folder)), folder);

    /// <summary>一個專案資料夾在資料裡叫什麼：平常是資料夾的名稱；同名的已經是別的資料夾（還在），前面加上一層的名稱</summary>
    public static string NameOf(Book book, string folder)
    {
        if (folder == Row.Everywhere || book.Rows.Exists(row => Row.Alike(row.Project, folder)))
        {
            return folder;
        }

        var name = Folder.Name(folder);
        var kept = book.Folders.GetValueOrDefault(name, folder);
        var taken = Row.Alike(name, Row.Everywhere) || (!Folder.Same(kept, folder) && Directory.Exists(kept));
        return book.Folders.FirstOrDefault(pair => Folder.Same(pair.Value, folder)).Key
            ?? (taken ? Folder.Name(Path.GetDirectoryName(Folder.Trimmed(folder)) + "") + "/" + name : name);
    }

    /// <summary>一個專案資料夾，資料記在哪個路徑底下：搬了家（同名、舊的資料夾不在了）是舊的那個路徑；沒存過是資料夾自己</summary>
    public static string Kept(Book book, string folder) => book.Folders.GetValueOrDefault(NameOf(book, folder), folder);

    /// <summary>Claude 寫的專案：寫路徑或名稱，都找得到 PLAN 記在哪個資料夾；PLAN 裡有、不知道資料夾在哪裡的是它的名稱；每個專案都要照做的是「共用」</summary>
    public static string Resolve(Place place, Book book, string given, string opened)
    {
        var wanted = Rule.First(given.Trim(), opened);
        if (wanted == Row.Everywhere)
        {
            return wanted;
        }

        var folder = wanted.IndexOfAny(['/', '\\']) >= 0 && Directory.Exists(wanted) ? Of(place, Path.Combine(Full(wanted), "x"), Full(wanted), () => book) : "";
        return book.Folders.Values.FirstOrDefault(project => Folder.Same(project, Rule.First(folder, wanted)))
            ?? (folder.Length > 0 ? Kept(book, folder) : book.Folders.GetValueOrDefault(wanted)
            ?? new[] { wanted, Folder.Name(wanted) }.Select(name => book.Rows.Find(row => Row.Alike(row.Project, name) && !book.Folders.ContainsKey(row.Project))?.Project).OfType<string>().FirstOrDefault(""));
    }
}
