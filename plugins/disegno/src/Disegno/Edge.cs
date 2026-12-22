using System.Text.Json;

namespace Disegno;

/// <summary>
/// 邊界：外部依賴（檔案、JSON、別的程式、作業系統）會丟的例外只在這裡接，接到就交回預先給的值；
/// 程式其他地方不寫 try，只用這裡的方法
/// </summary>
internal static class Edge
{
    /// <summary>做一件碰外部的事；檔案、JSON、程式、系統呼叫出錯就交回 fallback</summary>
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

    /// <summary>做一件碰外部的事，不要結果；出錯就算了，交回有沒有做成</summary>
    public static bool Guard(Action work) => Guard(() =>
    {
        work();
        return true;
    }, false);

    /// <summary>
    /// 整支程式的最外層：上面沒接到的錯（程式自己的錯）也在這裡接，交給 failed 記下來，回 fallback；
    /// hook 出錯不能擋住 Claude Code
    /// </summary>
    public static int Outermost(Func<int> work, Action<Exception> failed, int fallback)
    {
        try
        {
            return work();
        }
        catch (Exception error)
        {
            failed(error);
            return fallback;
        }
    }

    /// <summary>做到成功為止，最多 times 次，每次失敗等 pause 毫秒；交回有沒有成功</summary>
    public static bool Until(Func<bool> attempt, int times, int pause) =>
        Enumerable.Range(0, times).Any(_ => Rule.Pick(attempt(), () => true, () => Wait(pause)));

    /// <summary>拿到東西（不是 null）為止，最多 times 次，每次拿不到等 pause 毫秒；都拿不到是 null</summary>
    public static T? Until<T>(Func<T?> attempt, int times, int pause) where T : class =>
        Enumerable.Range(0, times).Select(_ => attempt()).Select(found => Rule.Pick(found == null, () => Pause(found, pause), () => found)).FirstOrDefault(found => found != null);

    static bool Wait(int pause)
    {
        Thread.Sleep(pause);
        return false;
    }

    static T? Pause<T>(T? value, int pause)
    {
        Thread.Sleep(pause);
        return value;
    }
}

/// <summary>一個判斷寫成一張表：條件成立、不成立各對到一個做法</summary>
internal static class Rule
{
    public static T Pick<T>(bool condition, Func<T> yes, Func<T> no) => new Dictionary<bool, Func<T>> { [true] = yes, [false] = no }[condition]();

    public static void Pick(bool condition, Action yes, Action no) => new Dictionary<bool, Action> { [true] = yes, [false] = no }[condition]();

    /// <summary>什麼都不做（表裡「不用做」的那一格）</summary>
    public static void Nothing() { }

    /// <summary>有值（不是 null）就是它，沒有就是 fallback</summary>
    public static T Or<T>(T? value, T fallback) where T : class => new[] { value }.Where(found => found != null).Select(found => found!).FirstOrDefault(fallback)!;

    /// <summary>第一個不是空字串的；都是空的就是空字串</summary>
    public static string First(params string[] values) => values.FirstOrDefault(value => value.Length > 0, "");
}
