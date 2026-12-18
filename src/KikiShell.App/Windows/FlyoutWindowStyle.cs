using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KikiShell.App.Windows;

internal static class FlyoutWindowStyle
{
    internal static void ApplyNoChrome(System.Windows.Window window)
    {
        var chrome = new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0,
            UseAeroCaptionButtons = false,
            GlassFrameThickness = new System.Windows.Thickness(0),
            ResizeBorderThickness = new System.Windows.Thickness(0),
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(window, chrome);
    }

    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;

    internal static void ExcludeFromTaskSwitcher(Window window)
    {
        window.SourceInitialized += (_, _) => Apply(window);
        Apply(window);
    }

    private static void Apply(Window window)
    {
        // MicaWPF может создать HWND ещё при загрузке XAML.
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var style = GetWindowLong(handle, ExtendedStyle);
        var updated = (style | ToolWindow) & ~AppWindow;
        if (updated != style) SetWindowLong(handle, ExtendedStyle, updated);
    }

    // --- Активный монитор ---------------------------------------------------

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    /// <summary>Рабочая область (в DIP) монитора под курсором: флайаут появляется
    /// там, где пользователь, а не на основном мониторе. Fallback — WorkArea.</summary>
    /// <summary>Закрепить окно ниже другого: подложка размытия под флайаутом.</summary>
    internal static void PinWindowBelow(Window lower, Window upper)
    {
        var lowerHwnd = new System.Windows.Interop.WindowInteropHelper(lower).EnsureHandle();
        var upperHwnd = new System.Windows.Interop.WindowInteropHelper(upper).EnsureHandle();
        RemoveDwmBorder(lowerHwnd);
        RemoveDwmBorder(upperHwnd);
        const uint SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;
        SetWindowPos(lowerHwnd, upperHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    // DWMWA_BORDER_COLOR(34) = DWMWA_COLOR_NONE(0xFFFFFFFE): Win11 рисует вокруг topmost-окон
    // светлый DWM-бордюр — та самая постоянная «рамка», не зависящая от слайдера прозрачности.
    internal static void RemoveDwmBorder(System.Windows.Interop.WindowInteropHelper helper)
        => RemoveDwmBorder(helper.EnsureHandle());

    internal static void RemoveDwmBorder(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var none = unchecked((int)0xFFFFFFFE);
            _ = DwmSetWindowAttribute(hwnd, 34, ref none, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    internal static Rect WorkAreaNearCursor()
    {
        try
        {
            if (GetCursorPos(out var pt) && MonitorFromPoint(pt, MonitorDefaultToNearest) is { } monitor && monitor != IntPtr.Zero)
            {
                var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfoW(monitor, ref info) && GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                {
                    var scale = dpiX / 96.0;
                    var rc = info.RcWork;
                    return new Rect(rc.Left / scale, rc.Top / scale, (rc.Right - rc.Left) / scale, (rc.Bottom - rc.Top) / scale);
                }
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);
}
