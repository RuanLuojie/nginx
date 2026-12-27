namespace Wei;

/// <summary>在 PATH 裡找一支程式</summary>
internal static class Programs
{
    static readonly Dictionary<bool, string[]> Extensions = new() { [true] = [".exe", ".cmd", ".bat"], [false] = [""] };

    /// <summary>PATH 裡（和另外給的資料夾裡）第一個叫這個名字的程式；沒有是空字串</summary>
    public static string Find(string name, params string[] more) =>
        (Environment.GetEnvironmentVariable("PATH") + "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Concat(more)
            .SelectMany(folder => Extensions[OperatingSystem.IsWindows()].Select(extension => Path.Combine(folder.Trim('"'), name + extension)))
            .FirstOrDefault(File.Exists, "");
}
