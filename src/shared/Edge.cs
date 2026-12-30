using System.Text.Json;

namespace Shared;

/// <summary>碰外部的事：檔案、JSON、別的程式出錯時交回預先給的值，不會擋住 Claude Code</summary>
internal static class Edge
{
    /// <summary>包住外部操作：檔案、JSON、系統呼叫出錯時不讓程式中斷</summary>
    public static T Guard<T>(Func<T> work, T fallback)
    {
        try
        {
            return work();
        }
        catch (IOException) { return fallback; }
        catch (UnauthorizedAccessException) { return fallback; }
        catch (JsonException) { return fallback; }
        catch (FormatException) { return fallback; }
        catch (InvalidOperationException) { return fallback; }
        catch (System.ComponentModel.Win32Exception) { return fallback; }
        catch (DllNotFoundException) { return fallback; }
        catch (EntryPointNotFoundException) { return fallback; }
        catch (ArgumentException) { return fallback; }
    }

    /// <summary>包住外部操作：檔案、JSON、系統呼叫出錯時不讓程式中斷</summary>
    public static bool Guard(Action work) => Guard(() =>
    {
        work();
        return true;
    }, false);
}

/// <summary>好幾個值挑一個：前面的沒有就用後面的</summary>
internal static class Rule
{
    /// <summary>取第一個非空字串：依優先順序決定值</summary>
    public static string First(params string[] values) => values.FirstOrDefault(value => value.Length > 0, "");
}
