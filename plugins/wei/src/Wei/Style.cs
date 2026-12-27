using System.Net;

namespace Wei;

/// <summary>
/// 文本風格：一個風格一個資料夾，裡面一份範例一個檔。只有使用者打 /wei:style 的那一句和它的下一句（讓他可以直接在對話裡回答存進哪個風格）
/// 才能存、刪；其他時候、在子 AI 裡碰到風格資料夾的寫入、刪除都擋下；有變動就重新產生一覽頁
/// </summary>
internal sealed class Style(Place place)
{
    public string Home => place.In("style_dir");

    public string Page => Path.Combine(Home, place.Say("style_page_file"));

    /// <summary>現有的每一個風格，照名字排</summary>
    string[] Folders => Disk.Folders(Home);

    bool Talking(string folder) => File.Exists(Path.Combine(folder, place.Say("style_conversation_mark")));

    /// <summary>說過是對話用的風格</summary>
    public IEnumerable<string> ForTalk => Folders.Where(Talking);

    string Marked(string folder, string mark) => string.Concat(new[] { place.Say(mark) }.Where(_ => Talking(folder)));

    /// <summary>現有的風格名，對話用的標出來；Claude 照這份就知道有哪些，不用自己列風格資料夾（那會被擋下）</summary>
    public string Names() => Rule.First(string.Join(place.Say("style_list_sep"), Folders.Select(folder => Folder.Name(folder) + Marked(folder, "style_list_mark"))), place.Say("style_list_empty"));

    /// <summary>範例的檔名是存的日期時間加流水號（例：20261203-153000-01.md），一覽頁顯示成 2026-12-03 15:30</summary>
    static string Date(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file).PadRight(13);
        return $"{name[..4]}-{name[4..6]}-{name[6..8]} {name[9..11]}:{name[11..13]}";
    }

    /// <summary>一個風格一區：底下每一份範例照原文排，最新的在上面</summary>
    string Section(string folder)
    {
        var samples = Disk.Files(folder, "*.md").Reverse().ToList();
        var body = string.Concat(samples.Select(file => Reply.Fill(place.Say("style_page_sample"), ("date", WebUtility.HtmlEncode(Date(file))), ("text", WebUtility.HtmlEncode(Disk.Read(file))))));
        return Reply.Fill(place.Say("style_page_section"), ("name", WebUtility.HtmlEncode(Folder.Name(folder))), ("mark", Marked(folder, "style_page_mark")), ("count", samples.Count.ToString()), ("samples", body));
    }

    /// <summary>重新產生一覽頁；還沒有任何風格時寫怎麼存</summary>
    public void Refresh() => Disk.Write(Page, Reply.Fill(place.Say("style_page"), ("sections", Rule.First(string.Concat(Folders.Select(Section)), place.Say("style_page_empty")))));

    /// <summary>這個工具碰到風格資料夾：看檔案路徑、指令；斜線方向、大小寫都不管，家目錄寫法不同時看「資料夾名/style」那一段</summary>
    public bool Touched(Happening happening)
    {
        var touched = Folder.Key(happening.Target + " " + happening.Command);
        return (happening.Writes | happening.Runs) & new[] { Folder.Key(Home), Folder.Key(Folder.Name(place.Data) + "/" + place.Say("style_dir")) }.Any(mark => touched.Contains(mark, StringComparison.Ordinal));
    }

    /// <summary>這一句是不是 /wei:style 開頭</summary>
    public bool Asked(string prompt) => prompt.TrimStart().StartsWith(place.Say("style_command"), StringComparison.Ordinal);
}
