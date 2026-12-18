using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KikiShell.App.Services;

namespace KikiShell.App.Windows;

/// <summary>Флайаут громкости: мастер-строка с кнопками/слайдером и раскрывающийся микшер приложений.</summary>
public partial class VolumeFlyoutWindow : System.Windows.Window
{
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(2.6) };
    // Проводник показывает системный OSD с задержкой после клавиши: одного вызова на нажатии мало.
    private readonly DispatcherTimer _osdGuard = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private int _osdGuardTicks;
    private readonly FlyoutMotion _motion;
    private BackdropBlur? _blur;
    private Window? _blurHost;
    private bool _updatingUi;
    private bool _dragHold;
    private bool _dragging;
    private MixerWindow? _mixer;

    public VolumeFlyoutWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        _motion = new(this, Slide, Card, Position);
        _osdGuard.Tick += (_, _) =>
        {
            if (++_osdGuardTicks > 12 || !IsVisible) { _osdGuard.Stop(); return; }
            HideNativeOsd();
        };
        _autoHide.Tick += (_, _) =>
        {
            _autoHide.Stop();
            // Решение по факту: capture, курсор на окне (Win32-поллинг) или в открытом микшере.
            // _dragHold в решении не участвует: залипший hold не должен держать окно вечно.
            var mixer = _mixer is { IsOpen: true } ? _mixer : null;
            var interacting = IsMouseCaptureWithin || PointerInside(this)
                || (mixer is not null && (PointerInside(mixer) || mixer.IsMouseCaptureWithin));
            Log.Write($"tick: interacting={interacting}");
            if (interacting) _autoHide.Start(); else HideFlyout();
        };
        // Скрытие не зависит от мышиных событий (они на этом окне не приходят): поллит таймер.
        MouseEnter += (_, _) => { Log.Write("mouse: enter"); };
        MouseLeave += (_, _) => { Log.Write("mouse: leave"); };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) _dragging = false;
        };
        VolumeService.Instance.Updated += OnUpdated;
        Closed += (_, _) =>
        {
            VolumeService.Instance.Updated -= OnUpdated;
            RestoreNativeOsd();
            _autoHide.Stop();
            if (_mixer is { } m) { m.Close(); _mixer = null; }
        };
        WatchMasterDrag();
        UpdateContent(VolumeService.Instance.Snapshot(refreshSessions: false));
    }

    // --- Показ/скрытие ------------------------------------------------------

    public void ShowFlyout() => ShowFlyout(suppressNativeOsd: true);

    internal void ShowFlyout(bool suppressNativeOsd)
    {
        try
        {
            UpdateContent(VolumeService.Instance.SnapshotLive()
                ?? VolumeService.Instance.Snapshot(refreshSessions: false));
            if (suppressNativeOsd && !IsVisible)
            {
                HideNativeOsd();
                _osdGuardTicks = 0;
                _osdGuard.Stop();
                _osdGuard.Start();
            }
            Services.FlyoutHost.ApplyAppearance(this, Card);
            _motion.Show();
            _dragHold = false;
            _autoHide.Stop();
            _autoHide.Start(); // поллинг курсора сам решит на первом тике
        }
        catch (Exception ex)
        {
            // Исключение не должно оставлять окно в подвешенном состоянии.
            Log.Write($"show FAIL {ex.Message}");
            HideFlyout();
        }
    }

    public void HideFlyout()
    {
        Log.Write("hide: HideFlyout");
        _dragHold = false;
        Services.FlyoutHost.HideHost(this); // страховка: стеклянный хост не переживает скрытие
        try { RestoreNativeOsd(); } catch { }
        _osdGuard.Stop();
        _autoHide.Stop();
        try { _motion.Hide(); }
        catch { Hide(); } // анимация не поднялась — прячем принудительно
        try { if (_mixer is { IsOpen: true } mixer) mixer.Hide(); } catch { }
    }

    private void RestartAutoHide()
    {
        _autoHide.Stop();
        if (IsVisible)
        {
            _autoHide.Start();
            Log.Write("autohide: started");
        }
    }

    private void KeepOpen()
    {
        // Таймер НЕ останавливаем: тик сам решает по геометрии, останавливать нельзя —
        // self-heal скрытия и удержание в drag живут в тике. Исключение expand не оставит окно.
        _dragHold = true;
    }

    private void ReleaseHold()
    {
        _dragHold = false;
        RestartAutoHide();
    }

    private static bool PointerInside(Window window)
    {
        // WPF mouse-tracking на этом окне мёртв (tool-window/backdrop) — поллим Win32.
        if (!window.IsVisible || !window.IsLoaded) return false;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return false;
        if (!GetCursorPos(out var pt)) return false;
        return pt.X >= rect.Left && pt.X < rect.Right && pt.Y >= rect.Top && pt.Y < rect.Bottom;
    }

    private bool IsInteracting()
    {
        if (_dragHold || PointerInside(this) || IsMouseCaptureWithin)
            return true;

        return _mixer is { IsOpen: true } mixer
            && (PointerInside(mixer) || mixer.IsMouseCaptureWithin);
    }

    private void Position()
    {
        var work = FlyoutWindowStyle.WorkAreaNearCursor();
        // По центру над таскбаром — как нативная громкость Win11.
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 12;
    }

    internal double AppliedCompositionBlurRadius => 0;

    // Окно-подложка под флайаутом: на нём живёт DesktopWindowTarget с размытием рабочего стола.
    // На HwndSource самого флайаута спрайт рисуется ПОВЕРХ WPF-контента (текст пропадает) —
    // поэтому размытие вынесено на отдельный HWND, закреплённый ниже окна громкости.
    private Window EnsureBlurHost()
    {
        if (_blurHost is { IsLoaded: true }) return _blurHost;
        var rect = CardHostRect();
        _blurHost?.Close();
        _blurHost = new Window
        {
            Width = Math.Max(rect.w, 60),
            Height = Math.Max(rect.h, 40),
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0D, 0x0D, 0x0D)),
            Left = Left + rect.x, Top = Top + rect.y,
        };
        _blur = new BackdropBlur(_blurHost);
        _blurHost.Show();
        if (IsLoaded) SyncBlurHostBounds();
        FlyoutWindowStyle.PinWindowBelow(_blurHost, this);
        return _blurHost;
    }

    // Подложка строго по карточке: пластина размером с окно торчала вокруг карточки
    // статичной «рамкой», не зависящей от слайдера непрозрачности.
    // RenderTransform (Slide) не учитывается — подложка стоит на месте раскладки.
    private (double x, double y, double w, double h, double radius) CardHostRect()
    {
        var card = Card;
        if (card is { } && card.ActualWidth >= 1 && card.ActualHeight >= 1 && IsLoaded)
        {
            var origin = card.TranslatePoint(new System.Windows.Point(0, 0), this);
            var radius = card.CornerRadius.TopLeft;
            if (radius <= 0) radius = 12;
            // 1px наружу: пластина заходит под край карточки, без белой щели по периметру.
            return (origin.X - 1, origin.Y - 1, card.ActualWidth + 2, card.ActualHeight + 2, radius + 1);
        }
        return (0, 0, Math.Max(ActualWidth, 60), Math.Max(ActualHeight, 40), 14);
    }

    private void SyncBlurHostBounds()
    {
        if (_blurHost is not { } host || !host.IsLoaded) return;
        var rect = CardHostRect();
        host.Width = Math.Max(rect.w, 60);
        host.Height = Math.Max(rect.h, 40);
        host.Left = Left + rect.x;
        host.Top = Top + rect.y;
        ApplyRoundedRegion(host, (int)Math.Round(rect.radius));
    }

    private static void ApplyRoundedRegion(Window window, int radius)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        if (window.ActualWidth < 1 || window.ActualHeight < 1) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var w = (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX);
        var h = (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY);
        var r = (int)Math.Round(radius * dpi.DpiScaleX);
        var region = CreateRoundRectRgn(0, 0, w + 1, h + 1, r, r);
        SetWindowRgn(hwnd, region, true);
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    private System.Windows.Media.Color TintColor =>
        Services.FlyoutHost.EffectiveLight ? System.Windows.Media.Color.FromRgb(245, 245, 245) : System.Windows.Media.Color.FromRgb(0, 0, 0);

    internal bool TryApplyCompositionBlur(double radius, byte alpha)
    {
        // Заглушка: двухоконная композиция больше не используется (Accent Policy).
        _blur?.SetRadius(0);
        _blurHost?.Hide();
        Background = System.Windows.Media.Brushes.Transparent;
        return false;
    }

    // --- Обновление ---------------------------------------------------------

    private void OnUpdated(VolumeSnapshot snapshot)
    {
        if (IsVisible && !_dragging) UpdateContent(snapshot);
    }

    internal void UpdateContent(VolumeSnapshot? snapshot)
    {
        _updatingUi = true;
        try
        {
            if (snapshot is not { } snap) return;
            if (!_dragging) MasterSlider.Value = snap.Master; // во время drag'а слайдер не прыгает
            MasterPercent.Text = ((int)Math.Round(snap.Master * 100)).ToString();
            SetSpeakerGlyph(snap.Muted);
        }
        finally { _updatingUi = false; }
    }

    private bool _muted;

    private void SetSpeakerGlyph(bool muted)
    {
        _muted = muted;
        // muted: динамик с крестом; обычный: динамик с дугами.
        SpeakerIcon.Data = Geometry.Parse(muted
            ? "M2,7H5L9,4V14L5,11H2Z M11,6L17,12 M17,6L11,12"
            : "M2,7H5L9,4V14L5,11H2Z M11.5,6.5Q14,9 11.5,11.5 M14,4Q18,9 14,14");
    }

    private void WatchMasterDrag()
    {
        MasterSlider.AddHandler(Thumb.DragStartedEvent,
            new DragStartedEventHandler((_, _) => _dragging = true), true);
        MasterSlider.AddHandler(Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) =>
            {
                _dragging = false;
                // свежий замер с воркера: кэш мог быть снят до того, как drag доехал до CoreAudio — иначе отскок
                UpdateContent(VolumeService.Instance.SnapshotLive()
                    ?? VolumeService.Instance.Snapshot(refreshSessions: false));
                RestartAutoHide(); // таймер не должен умирать после drag'а
            }), true);
    }

    // --- Обработчики --------------------------------------------------------

    private void MuteClicked(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        SetSpeakerGlyph(_muted); // оптимистично: не ждём VolumeService.Updated
        VolumeService.Instance.ToggleMute();
    }

    private void MasterChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi) return;
        MasterPercent.Text = ((int)Math.Round(e.NewValue * 100)).ToString();
        VolumeService.Instance.SetMaster(e.NewValue);
    }

    private void ExpandClicked(object sender, RoutedEventArgs e)
    {
        KeepOpen();
        try
        {
            if (_mixer is null || !_mixer.IsLoaded) _mixer = CreateMixer(); // закрытое окно нельзя показать
            if (_mixer.IsOpen)
            {
                _mixer.Hide();
                RotateChevron(0);
                ReleaseHold();
            }
            else
            {
                _mixer.UpdateContent(VolumeService.Instance.SnapshotLive()
                    ?? VolumeService.Instance.Snapshot(refreshSessions: false));
                _mixer.ShowAbove(this);
                RotateChevron(180);
            }
            ExpandButton.ToolTip = null;
        }
        catch (Exception ex)
        {
            Log.Write($"volume: expand FAIL {ex.Message}");
            ExpandButton.ToolTip = "Не удалось открыть микшер";
        }
    }

    private MixerWindow CreateMixer()
    {
        var mixer = new MixerWindow
        {
            Owner = this,
        };
        mixer.HoverChanged += hovered =>
        {
            // Hover только продлевает окно: держать его вечно нельзя (залипший _dragHold).
            RestartAutoHide();
        };
        mixer.Closed += (_, _) =>
        {
            // Hold мог быть поставлен этим микшером: отпускаем только если он всё ещё текущий.
            if (ReferenceEquals(_mixer, mixer)) { _mixer = null; ReleaseHold(); }
        };
        return mixer;
    }

    private void RotateChevron(double angle)
    {
        var animation = new DoubleAnimation(ChevronRotation.Angle, angle, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        ChevronRotation.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    // --- Подавление нативного OSD (схема HideVolumeOSD) ----------------------
    // Нативный OSD винды живёт в island-окне "XamlExplorerHostIslandWindow"
    // (ребёнок DesktopWindowContentBridge → DesktopWindowXamlSource → InputSite).
    // Сдвигаем его за экран и делаем проницаемым, при закрытии окна восстанавливаем.

    private IntPtr? _osdIsland;
    private bool _osdHidden;

    private void HideNativeOsd()
    {
        try
        {
            // XAML-остров контентный: позиция живёт в composition, SetWindowPos его не двигает.
            // HideVolumeOSD на Win11 скрывает через SW_MINIMIZE, возвращает через SW_RESTORE.
            IntPtr? island = FindOsdIsland(); // без ??=: ручка могла протухнуть
            if (island is not { } handle || handle == IntPtr.Zero) return;
            // Повторные вызовы: проводник мог развернуть остров у нас за спиной.
            if (IsIconic(handle)) { if (_osdIsland is null) _osdIsland = (IntPtr)handle; _osdHidden = true; return; }
            if (!ShowWindow(handle, SwMinimize)) return;
            _osdIsland = (IntPtr)handle;
            _osdHidden = true;
            Log.Write("osd: native hidden");
        }
        catch (Exception ex) { Log.Write($"osd: hide FAIL {ex.Message}"); }
    }

    private void RestoreNativeOsd()
    {
        if (!_osdHidden) return;
        try
        {
            if (_osdIsland is { } island && island != IntPtr.Zero && IsWindow(island))
                ShowWindow(island, SwRestore);
            Log.Write("osd: native restored");
        }
        catch (Exception ex) { Log.Write($"osd: restore FAIL {ex.Message}"); }
        finally
        {
            _osdHidden = false;
            _osdIsland = null;
        }
    }

    private static IntPtr FindOsdIsland()
    {
        // Классы на Win11 (22000+): "Windows.UI.Composition.DesktopWindowContentBridge"
        // и "Windows.UI.Input.InputSite.WindowClass" (легаси-имена больше не используются).
        IntPtr island = IntPtr.Zero;
        while ((island = FindWindowExW(IntPtr.Zero, island, "XamlExplorerHostIslandWindow", null)) != IntPtr.Zero)
        {
            if (IsOsdIsland(island)) return island;
        }
        return IntPtr.Zero;
    }

    private static bool IsOsdIsland(IntPtr island)
    {
        var bridge = FindWindowExW(island, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
        if (bridge == IntPtr.Zero) return false;
        if (FindWindowExW(bridge, IntPtr.Zero, "Windows.UI.Input.InputSite.WindowClass", null) == IntPtr.Zero) return false;
        // Отличаем OSD-остров от острова панели задач: OSD маленький и у нижнего края,
        // панель — во всю ширину экрана.
        if (!GetWindowRect(island, out var rect)) return false;
        var screen = Screen.FromHandle(island).Bounds;
        return rect.Right - rect.Left < screen.Width * 0.4;
    }

    // K-32: прежний экземпляр мог умереть с OSD в SW_MINIMIZE — новый экземпляр
    // при старте разворачивает все свёрнутые OSD-острова, иначе томность невидима до рестарта explorer.
    public static void RestoreOrphanedOsd()
    {
        try
        {
            IntPtr island = IntPtr.Zero;
            var restored = 0;
            while ((island = FindWindowExW(IntPtr.Zero, island, "XamlExplorerHostIslandWindow", null)) != IntPtr.Zero)
            {
                if (IsOsdIsland(island) && IsIconic(island) && ShowWindow(island, SwRestore)) restored++;
            }
            if (restored > 0) Log.Write($"osd: restored {restored} orphaned island(s)");
        }
        catch (Exception ex) { Log.Write($"osd: orphan restore FAIL {ex.Message}"); }
    }

    private const int SwMinimize = 6;
    private const int SwRestore = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
}
