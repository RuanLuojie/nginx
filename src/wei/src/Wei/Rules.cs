namespace Wei;

/// <summary>交給 Claude 的規則：開對話時 Claude 拿得到每一條規則的原文</summary>
internal sealed class Rules(Place place)
{
    /// <summary>規則的檔：每次交出去的順序都一樣</summary>
    public string[] Files => Disk.Files(Path.Combine(place.Plugin, place.Say("rules_dir")), "*.md");

    /// <summary>規則分成幾份：每一份都裝得進一個 hook，一條規則不切開、不漏掉</summary>
    public List<string> Parts(string session)
    {
        var parts = new List<string>
        {
            Reply.Fill(place.Say("core"), ("draft", new Draft(place).PathOf(session)), ("roles", place.In("roles_file"))),
        };
        var limit = Json.Number(place.Texts, "part_limit", 9000);
        foreach (var rule in Files.Select(file => Disk.Read(file).Trim()).Where(rule => rule.Length > 0).Select(rule => place.Say("rule_sep") + rule))
        {
            var room = parts.FindIndex(part => part.Length + rule.Length <= limit);
            if (room >= 0)
            {
                parts[room] += rule;
            }
            else
            {
                parts.Add(place.Say("part_head") + rule);
            }
        }
        return parts;
    }
}
