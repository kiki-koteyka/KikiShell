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
public partial class VolumeFlyoutWindow : MicaWPF.Controls.MicaWindow
{
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private readonly FlyoutMotion _motion;
    private readonly BackdropBlur _blur;
    private bool _updatingUi;
    private bool _dragging;
    private MixerWindow? _mixer;

    public VolumeFlyoutWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        CustomWindowChrome.CaptionHeight = 0;
        CustomWindowChrome.UseAeroCaptionButtons = false;
        CustomWindowChrome.GlassFrameThickness = new Thickness(0);
        _motion = new(this, Slide, Card, Position);
        _blur = new BackdropBlur(this);
        _autoHide.Tick += (_, _) =>
        {
            _autoHide.Stop();
            if (IsInteracting()) _autoHide.Start(); else HideFlyout();
        };
        MouseEnter += (_, _) => KeepOpen();
        MouseMove += (_, _) => { if (IsVisible) KeepOpen(); };
        MouseLeave += (_, _) => RestartAutoHide();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _dragging = false; };
        VolumeService.Instance.Updated += OnUpdated;
        Closed += (_, _) =>
        {
            VolumeService.Instance.Updated -= OnUpdated;
            RestoreNativeOsd();
            _blur.Dispose();
            _autoHide.Stop();
            if (_mixer is { } m) { m.Close(); _mixer = null; }
        };
        WatchMasterDrag();
        UpdateContent(VolumeService.Instance.Snapshot(refreshSessions: false));
    }

    // --- Показ/скрытие ------------------------------------------------------

    public void ShowFlyout()
    {
        UpdateContent(VolumeService.Instance.SnapshotLive()
            ?? VolumeService.Instance.Snapshot(refreshSessions: false));
        if (!IsVisible) HideNativeOsd();
        Services.FlyoutHost.ApplyAppearance(this, Card);
        ApplyBlur();
        _motion.Show();
        RestartAutoHide();
    }

    public void HideFlyout()
    {
        RestoreNativeOsd();
        _autoHide.Stop();
        _motion.Hide();
        if (_mixer is { IsOpen: true } mixer) mixer.Hide();
    }

    private void RestartAutoHide()
    {
        _autoHide.Stop();
        if (IsVisible && !IsInteracting())
            _autoHide.Start();
    }

    private void KeepOpen()
    {
        _autoHide.Stop(); // показом управляет ShowFlyout; _motion.Show здесь застревал
    }

    private static bool PointerInside(Window window)
    {
        if (!window.IsVisible || !window.IsLoaded
            || window.ActualWidth <= 0 || window.ActualHeight <= 0) return false;

        var point = Mouse.GetPosition(window);
        return point.X >= 0 && point.Y >= 0
            && point.X < window.ActualWidth
            && point.Y < window.ActualHeight;
    }

    private bool IsInteracting()
    {
        if (PointerInside(this) || IsMouseCaptureWithin)
            return true;

        return _mixer is { IsOpen: true } mixer
            && (PointerInside(mixer) || mixer.IsMouseCaptureWithin);
    }

    private void Position()
    {
        var work = FlyoutWindowStyle.WorkAreaNearCursor();
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 12;
    }

    private void ApplyBlur()
    {
        var radius = Services.FlyoutHost.FlyoutBlurRadius;
        try
        {
            if (radius > 0)
            {
                // Системный backdrop глушим: слой размытия даёт композиция, два бэкдропа конфликтуют.
                SystemBackdropType = MicaWPF.Core.Enums.BackdropType.None;
                MicaWPF.Core.Extensions.WindowExtension.EnableBackdrop(this, MicaWPF.Core.Enums.BackdropType.None);
                Background = System.Windows.Media.Brushes.Transparent;
                _blur.SetRadius(radius);
            }
            else if (_blur.IsActive)
            {
                _blur.SetRadius(0);
                Background = System.Windows.Media.Brushes.Transparent;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"blur apply FAIL {ex.Message}");
            // откат: без прозрачности и без размытия, системная схема
            _blur.SetRadius(0);
            Background = (System.Windows.Media.Brush)FindResource("Surface");
            SystemBackdropType = MicaWPF.Core.Enums.BackdropType.Acrylic;
            MicaWPF.Core.Extensions.WindowExtension.EnableBackdrop(this, MicaWPF.Core.Enums.BackdropType.Acrylic);
        }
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
            if (hovered)
                KeepOpen();
            else
                RestartAutoHide();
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

    private static IntPtr? _osdIsland;
    private static bool _osdHidden;

    private static void HideNativeOsd()
    {
        try
        {
            // XAML-остров контентный: позиция живёт в composition, SetWindowPos его не двигает.
            // HideVolumeOSD на Win11 скрывает через SW_MINIMIZE, возвращает через SW_RESTORE.
            var island = _osdIsland = FindOsdIsland(); // без ??=: ручка могла протухнуть
            if (island is not { } handle || handle == IntPtr.Zero) return;
            if (_osdHidden) return;
            if (!ShowWindow(handle, SwMinimize)) return;
            _osdHidden = true;
            Log.Write("osd: native hidden");
        }
        catch (Exception ex) { Log.Write($"osd: hide FAIL {ex.Message}"); }
    }

    private static void RestoreNativeOsd()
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
            var bridge = FindWindowExW(island, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            if (bridge == IntPtr.Zero) continue;
            if (FindWindowExW(bridge, IntPtr.Zero, "Windows.UI.Input.InputSite.WindowClass", null) == IntPtr.Zero) continue;
            // Отличаем OSD-остров от острова панели задач: OSD маленький и у нижнего края,
            // панель — во всю ширину экрана.
            if (!GetWindowRect(island, out var rect)) continue;
            var screen = Screen.FromHandle(island).Bounds;
            if (rect.Right - rect.Left >= screen.Width * 0.4) continue;
            return island;
        }
        return IntPtr.Zero;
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
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
}
