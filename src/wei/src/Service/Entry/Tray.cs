using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Wei.Service.Entry;

/// <summary>右下角的圖示：使用者看得到 wei 開著，按右鍵關得掉；電腦關機時跟著關</summary>
[SupportedOSPlatform("windows")]
public sealed partial class Tray : IDisposable
{
    private const uint Called = 0x8001;
    private const uint Destroy = 0x0002, EndSession = 0x0016, Close = 0x0010, RightUp = 0x0205;

    private readonly Procedure procedure;
    private readonly Thread thread;
    private nint window;

    /// <summary>放上圖示：自己一條執行緒收滑鼠和關機的通知</summary>
    public Tray(Action close)
    {
        procedure = (handle, message, w, l) =>
        {
            switch (message)
            {
                case Called when (uint)l == RightUp:
                    var menu = CreatePopupMenu();
                    AppendMenu(menu, 0, 1, "關閉 wei");
                    GetCursorPos(out var at);
                    SetForegroundWindow(handle);
                    var chosen = TrackPopupMenu(menu, 0x0100, at.X, at.Y, 0, handle, 0);
                    DestroyMenu(menu);
                    if (chosen == 1)
                    {
                        Chosen = true;
                        close();
                    }

                    return 0;
                case EndSession when w != 0:
                    close();
                    Ended.Wait();
                    return 0;
                case Destroy:
                    PostQuitMessage(0);
                    return 0;
                default:
                    return DefWindowProc(handle, message, w, l);
            }
        };
        var shown = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            var module = GetModuleHandle(null);
            var kind = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(procedure), Instance = module, Name = Marshal.StringToHGlobalUni("wei") };
            RegisterClassEx(ref kind);
            window = CreateWindowEx(0, "wei", "wei", 0, 0, 0, 0, 0, 0, 0, module, 0);
            var icon = new Icon { Size = (uint)Marshal.SizeOf<Icon>(), Window = window, Id = 1, Flags = 7, Message = Called, Picture = ExtractIcon(module, Environment.ProcessPath!, 0), Tip = "wei" };
            ShellNotifyIcon(0, ref icon);
            shown.Set();
            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                DispatchMessage(ref message);
            }

            ShellNotifyIcon(2, ref icon);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        shown.Wait();
    }

    /// <summary>使用者自己按關閉的：開著的對話不再把它開回來</summary>
    public bool Chosen { get; private set; }

    /// <summary>資料庫關好了：關機可以繼續</summary>
    public ManualResetEventSlim Ended { get; } = new();

    /// <summary>拿掉通知圖示：服務結束時系統列不留下圖示</summary>
    public void Dispose()
    {
        Ended.Set();
        PostMessage(window, Close, 0, 0);
        thread.Join();
    }

    private delegate nint Procedure(nint window, uint message, nint w, nint l);

    /// <summary>螢幕座標：接收滑鼠位置好在那裡開選單</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    /// <summary>視窗訊息：訊息迴圈收系統送來的事件</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint W, L;
        public uint Time;
        public Point At;
    }

    /// <summary>視窗類別資料：註冊收圖示事件的隱藏視窗</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu, Name, SmallIcon;
    }

    /// <summary>通知圖示資料：告訴系統列要顯示什麼圖示和說明</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Icon
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Picture;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    /// <summary>操作系統列圖示：放上、更新、拿掉通知圖示</summary>
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool ShellNotifyIcon(uint what, ref Icon icon);

    /// <summary>取出圖示：拿程式檔裡的圖示來顯示</summary>
    [DllImport("shell32.dll", EntryPoint = "ExtractIconW", CharSet = CharSet.Unicode)]
    private static extern nint ExtractIcon(nint instance, string file, uint index);

    /// <summary>取得模組控制代碼：註冊視窗時要指明是哪支程式</summary>
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

    /// <summary>註冊視窗類別：建隱藏視窗前要先有類別</summary>
    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WindowClass kind);

    /// <summary>建立視窗：需要一個視窗接收圖示事件</summary>
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint extra, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint value);

    /// <summary>預設訊息處理：沒特別處理的訊息照系統做法</summary>
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint window, uint message, nint w, nint l);

    /// <summary>取下一個訊息：讓訊息迴圈等事件進來</summary>
    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out Message message, nint window, uint first, uint last);

    /// <summary>分派訊息：把訊息交給視窗的處理函式</summary>
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern nint DispatchMessage(ref Message message);

    /// <summary>送訊息給視窗：讓別的執行緒通知圖示執行緒</summary>
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint w, nint l);

    /// <summary>要求結束訊息迴圈：讓圖示執行緒收工</summary>
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);

    /// <summary>建立彈出選單：按圖示時給使用者選</summary>
    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    /// <summary>加選單項目：放使用者可以按的指令</summary>
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);

    /// <summary>顯示選單：取得使用者按了哪一項</summary>
    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint area);

    /// <summary>銷毀選單：用完釋放系統資源</summary>
    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    /// <summary>取得滑鼠位置：選單開在使用者點的地方</summary>
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point at);

    /// <summary>把視窗拉到前景：點別處時選單才會收起來</summary>
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
