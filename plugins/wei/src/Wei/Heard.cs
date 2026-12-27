namespace Wei;

/// <summary>使用者講的一句：這一塊對話裡的第幾句、說了什麼、Claude 在這之前最後說的、那時在做哪個專案、什麼時候說的</summary>
internal sealed record Said(int Number, string Text, string Before, string Project, string At);

/// <summary>要整理的一塊對話：使用者講的每一句，和交給背景 AI 看的字</summary>
internal sealed class Heard
{
    public List<Said> Sentences { get; } = [];

    /// <summary>交給背景 AI 的對話：一句一段，標明誰說的；使用者的標上第幾句、在做哪個專案</summary>
    public string Text { get; }

    /// <summary>讀一塊對話；在做哪個專案照那一輪 Claude 讀、改的檔，沒有動檔就沿用上一輪的，一開始是對話開的資料夾</summary>
    /// <param name="place">位置</param>
    /// <param name="folder">對話開在哪個資料夾</param>
    /// <param name="projects">已經有的專案名稱</param>
    /// <param name="turns">這一塊的每一句</param>
    public Heard(Place place, string folder, IReadOnlyList<string> projects, List<Turn> turns)
    {
        var (working, before) = (Search.ProjectOf(place, Path.Combine(folder, "x"), folder, projects), "");
        var lines = new List<string>();
        foreach (var round in Transcript.Rounds(turns))
        {
            working = Rule.First(round.SelectMany(turn => turn.Files).Select(file => Search.ProjectOf(place, file, folder, projects)).FirstOrDefault(name => name.Length > 0, ""), working);
            foreach (var turn in round.Where(turn => turn.Text.Length > 0))
                lines.Add(Rule.Pick(turn.User, () => Hear(turn, before, working), () => "Claude：\n") + turn.Text);
            before = Rule.First(round.Where(turn => !turn.User).Select(turn => turn.Text).LastOrDefault(text => text.Length > 0, ""), before);
        }
        Text = string.Join("\n\n", lines);
    }

    string Hear(Turn turn, string before, string working)
    {
        Sentences.Add(new Said(Sentences.Count + 1, turn.Text, before, working, turn.At));
        return $"使用者（第 {Sentences.Count} 句，在做 {working}）：\n";
    }
}
