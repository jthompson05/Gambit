using System.Runtime.InteropServices;

namespace Gambit.Services;

/// <summary>
/// The child window, inside Gambit's main window, that holds the chess.com page.
///
/// WebView2 in windowed mode gets Edge's native touchpad handling (glide, smooth pinch-zoom);
/// WinUI's own WebView2 control doesn't. Gambit keeps this window exactly over the content area.
///
/// Inside a WinUI 3 window a child window normally gets no mouse or touchpad input at all: WinUI
/// takes it for itself (microsoft-ui-xaml #10826). The culprit is Chromium's layered "Intermediate
/// D3D Window", which draws the page and is marked click-through (WS_EX_TRANSPARENT). With that one
/// flag cleared, the input reaches the page again. Chromium's input window ("Chrome Legacy Window")
/// stays on top, so it's still the one that gets the input, touchpad gestures included. Chromium
/// makes a new such window now and then (e.g. when its GPU process restarts), so new ones are
/// watched for.
/// </summary>
public sealed class WebWindow : IDisposable
{
    private const string ClassName = "GambitWebWindow";
    private static WndProc? s_wndProc;           // kept alive for the window class
    private static readonly Dictionary<IntPtr, WebWindow> s_windows = [];

    private readonly IntPtr _hook;
    private readonly WinEventProc _hookProc;     // kept alive for the hook

    public IntPtr Handle { get; }

    /// <summary>Raised with the new client size in physical pixels.</summary>
    public event Action<int, int>? Resized;

    public WebWindow(IntPtr parent)
    {
        EnsureClass();
        const uint WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
        Handle = CreateWindowEx(0, ClassName, "Gambit page", WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            0, 0, 100, 100, parent, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        if (Handle == IntPtr.Zero) throw new InvalidOperationException("Could not create the page window.");
        s_windows[Handle] = this;
        RaiseAboveContent();

        const uint EVENT_OBJECT_CREATE = 0x8000, EVENT_OBJECT_SHOW = 0x8002;
        const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        _hookProc = (_, _, hwnd, idObject, _, _, _) =>
        {
            if (idObject == 0 /* OBJID_WINDOW */ && hwnd != IntPtr.Zero && IsDescendant(Handle, hwnd)) LetTakeInput(hwnd);
        };
        _hook = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_SHOW, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    /// <summary>Lets Chromium's windows inside the page window take input (see above).</summary>
    public void LetPageTakeInput() => EnumChildWindows(Handle, s_letTakeInput, IntPtr.Zero);

    private static readonly EnumWindowsProc s_letTakeInput = (hwnd, _) => { LetTakeInput(hwnd); return true; };

    private static void LetTakeInput(IntPtr hwnd)
    {
        const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20;
        var name = new System.Text.StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        if (name.ToString() != "Intermediate D3D Window") return;
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((style & WS_EX_TRANSPARENT) != 0) SetWindowLong(hwnd, GWL_EXSTYLE, style & ~WS_EX_TRANSPARENT);
    }

    /// <summary>Puts the page above WinUI's content, but beneath the window buttons, which float over its corner.</summary>
    public void RaiseAboveContent()
    {
        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
        SetWindowPos(Handle, PlaceBelow(), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    /// <summary>The window to sit just beneath: Windows' caption buttons, or the top (HWND_TOP) without them.</summary>
    private IntPtr PlaceBelow() => FindWindowEx(GetParent(Handle), IntPtr.Zero, "ReunionWindowingCaptionControls", null);

    /// <summary>Places the window, in physical pixels within Gambit's window, back above WinUI's content.</summary>
    public void SetBounds(int x, int y, int width, int height)
    {
        const uint SWP_NOACTIVATE = 0x0010;
        SetWindowPos(Handle, PlaceBelow(), x, y, Math.Max(1, width), Math.Max(1, height), SWP_NOACTIVATE);
        LetPageTakeInput();
    }

    /// <summary>
    /// Moves the window without resizing it, as cheaply as possible: for following the sidebar's
    /// slide frame by frame. (A resize makes the page lay itself out again, which takes a frame or two.)
    /// </summary>
    public void MoveTo(int x, int y)
    {
        const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
        SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public void Show(bool visible)
    {
        const int SW_HIDE = 0, SW_SHOWNA = 8;
        ShowWindow(Handle, visible ? SW_SHOWNA : SW_HIDE);
    }

    public bool IsVisible => IsWindowVisible(Handle);

    /// <summary>Gives the page window the keyboard focus.</summary>
    public void Focus() => SetFocus(Handle);

    public void Dispose()
    {
        UnhookWinEvent(_hook);
        s_windows.Remove(Handle);
        DestroyWindow(Handle);
    }

    private static void EnsureClass()
    {
        if (s_wndProc is not null) return;
        s_wndProc = WindowProc;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(IntPtr.Zero, 32512), // IDC_ARROW
            // No background: the page window stays see-through wherever the page is (its
            // corner, see MainWindow.UpdateWebClip), showing Gambit's own content beneath.
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref wc);
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_SIZE = 0x0005, WM_ERASEBKGND = 0x0014;
        if (msg == WM_ERASEBKGND) return 1;
        if (msg == WM_SIZE && s_windows.TryGetValue(hwnd, out var window))
        {
            long l = lParam.ToInt64();
            window.Resized?.Invoke((int)(l & 0xFFFF), (int)((l >> 16) & 0xFFFF));
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int cursor);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc proc, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "IsChild")] private static extern bool IsDescendant(IntPtr parent, IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
