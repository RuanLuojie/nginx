namespace Wei;

/// <summary>交給 Claude 的規則：rules/ 底下每一條的原文，一個 hook 最多交 10,000 個字，所以分成幾份</summary>
internal sealed class Rules(Place place)
{
    /// <summary>每一條規則的檔，照檔名排（規則之間不分先後，排序只是讓每次交出去的一樣）</summary>
    public string[] Files => Disk.Files(Path.Combine(place.Plugin, place.Say("rules_dir")), "*.md");

    /// <summary>
    /// 第一份開頭是說明、草稿檔、紀錄位置、風格資料夾位置和現有的風格，接著是每一條規則；裝不下就開新的一份，一條不切開；
    /// 每一條前面放分隔線，Claude 才分得出一條規則從哪裡開始
    /// </summary>
    public List<string> Parts(string session)
    {
        var style = new Style(place);
        var parts = new List<string>
        {
            Reply.Fill(place.Say("core"), ("draft", new Draft(place).PathOf(session)), ("roles", place.In("roles_file")),
                ("style", style.Home), ("styles", style.Names()), ("style_page", style.Page)),
        };
        var limit = Json.Number(place.Texts, "part_limit", 9000);
        foreach (var rule in Files.Select(file => Disk.Read(file).Trim()).Where(rule => rule.Length > 0).Select(rule => place.Say("rule_sep") + rule))
            Rule.Pick(parts[^1].Length + rule.Length <= limit, () => parts[^1] += rule, () => parts.Add(place.Say("part_head") + rule));
        return parts;
    }
}
