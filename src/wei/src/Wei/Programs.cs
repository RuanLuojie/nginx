namespace Wei;

/// <summary>找外部程式：叫得到使用者電腦上裝的工具</summary>
internal static class Programs
{
    private static readonly string[] Extensions = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat"] : [""];

    /// <summary>在 PATH 找程式：沒有時回空字串讓呼叫端略過</summary>
    public static string Find(string name, params string[] more) =>
        (Environment.GetEnvironmentVariable("PATH") + "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Concat(more)
            .SelectMany(folder => Extensions.Select(extension => Path.Combine(folder.Trim('"'), name + extension)))
            .FirstOrDefault(File.Exists, "");
}
