using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KikiShell.App.Windows;

internal static class FlyoutWindowStyle
{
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
