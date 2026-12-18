using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KikiShell.App.Updates;

namespace KikiShell.App;

public partial class MainWindow : Window
{
    private void LoadUserWallpaper()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var path = key?.GetValue("Wallpaper") as string;
            if (!string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path))
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.EndInit();
                DesktopImage.Source = bmp;
                // то же превью обоев в стенде KikiMon: дефолтная рисованная картинка заменяется реальной
                if (FindName("MonitorPreviewWallpaper") is System.Windows.Controls.Image monitorWallpaper)
                    monitorWallpaper.Source = bmp;
            }
        }
        catch { }
    }

    private void InitTrayIcon()
    {
        using var resource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/KikiShell.ico", UriKind.Absolute)).Stream;
        using var icon = new System.Drawing.Icon(resource);
        _trayLogo = (System.Drawing.Icon)icon.Clone();
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _trayLogo,
            Text = "KikiShell — Панель задач",
            Visible = false,
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть KikiShell", null, (_, _) => { Show(); WindowState = WindowState.Normal; Activate(); });
        menu.Items.Add("Применить к Windows", null, (_, _) => ApplyWindows(null, null));
        menu.Items.Add("Вернуть фон Windows", null, (_, _) => RestoreWindows());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Медиа-флайаут", null, (_, _) => Services.FlyoutHost.ShowMediaFlyout());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => { try { if (_applied) RestoreWindows(); } catch { } FlushProfileSave(); FlushFlyoutSave(); DisposeMonitor(); Services.FlyoutHost.Shutdown(); _trayIcon.Visible = false; _trayIcon.Dispose(); System.Windows.Application.Current.Shutdown(); });
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => { Show(); WindowState = WindowState.Normal; Activate(); };
    }

    private static readonly string[] ThemeBrushes = ["Canvas", "Panel", "Raised", "Surface3", "Ink", "TextSecondary", "Muted", "Line", "Divider", "Accent", "AccentInk"];
    private static readonly string[][] Palettes =
    [
        ["#050505", "#0F0F0F", "#161616", "#1C1C1C", "#EAEAEA", "#B8B8B8", "#8A8A8A", "#222222", "#1A1A1A", "#FFFFFF", "#050505"],
        ["#F5F5F5", "#FFFFFF", "#F0F0F0", "#E6E6E6", "#111111", "#444444", "#6B6B6B", "#D8D8D8", "#D0D0D0", "#111111", "#FFFFFF"],
    ];
    private readonly ProfileStore _store;
    private readonly CancellationTokenSource _closing = new();
    private EditorSettings _saved = EditorSettings.Default;
    private bool _ready;
    private bool _loadedSavedProfile = true;
    private ReleaseInfo? _release;
    private bool _injected;
    private bool _applied;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayLogo;
    private bool _applying;
    private bool _windowsLight;

    private static bool ReadWindowsLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int light && light == 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
    }

    private void WindowsPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color or Microsoft.Win32.UserPreferenceCategory.VisualStyle)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var current = ReadWindowsLightTheme();
            if (current == _windowsLight) return;
            _windowsLight = current;

            if (_flyoutReady && _loadedSavedProfile) Services.FlyoutHost.RefreshAllAppearance();
        }));
    }
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValue = "KikiShell";

    private static string? StartupCommand()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path) || !string.Equals(System.IO.Path.GetFileName(path), "KikiShell.App.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var temp = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(temp, StringComparison.OrdinalIgnoreCase) ? null : $"\"{path}\" --tray";
    }

    private void RefreshStartup()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupRegistryPath);
            var registered = key?.GetValue(StartupValue) is string;
            StartupButton.IsEnabled = registered || StartupCommand() is not null;
            StartupButton.Content = registered ? "Отключить автозапуск" : "Запускать в трее при входе";
            StartupStatus.Text = registered ? "Автозапуск зарегистрирован." : StartupCommand() is null
                ? "Для автозапуска запусти KikiShell из постоянной папки." : "Автозапуск выключен.";
        }
        catch (Exception ex) when (IsProfileError(ex) || ex is System.Security.SecurityException)
        { StartupButton.IsEnabled = false; StartupStatus.Text = "Не удалось прочитать настройки автозапуска."; }
    }

    private void ToggleStartup(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(StartupRegistryPath);
            if (key.GetValue(StartupValue) is string) key.DeleteValue(StartupValue, throwOnMissingValue: false);
            else if (StartupCommand() is { } command) key.SetValue(StartupValue, command);
            RefreshStartup();
        }
        catch (Exception ex) when (IsProfileError(ex) || ex is System.Security.SecurityException)
        { StartupStatus.Text = "Не удалось изменить автозапуск: " + ex.Message; }
    }

    internal void StartInTray()
    {
        if (_trayIcon is not null) _trayIcon.Visible = true;
    }

    // Перезапуск: отложенный старт нового процесса после выхода текущего (муьютекс освободится).
    private void RestartApp(object sender, RoutedEventArgs e)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
            "/c timeout /t 2 /nobreak >nul & start \"\" \"" + exe + "\"")
        { CreateNoWindow = true, UseShellExecute = false };
        System.Diagnostics.Process.Start(psi);
        System.Windows.Application.Current.Shutdown();
    }

    public MainWindow() : this(ProfileStore.Local(), true) { }

    internal MainWindow(ProfileStore store, bool startRuntime)
    {
        _store = store;
        InitializeComponent();
        TintPopup.CustomPopupPlacementCallback = PlaceTintPopup;
        Deactivated += (_, _) => TintPopup.IsOpen = false;
        _profileSave.Tick += (_, _) => FlushProfileSave();
        _flyoutSave.Tick += (_, _) => FlushFlyoutSave();
        AttachSegmentPill(ThemeSegmentFrame);
        if (startRuntime)
        {
            InitTrayIcon();
            Services.FlyoutHost.Start();
        }
        string? notice = null;
        try { _saved = _store.Load(); }
        catch (Exception ex) when (IsProfileError(ex))
        {
            _loadedSavedProfile = false;
            notice = "Не удалось прочитать сохранённый профиль. Исходный файл не изменён.";
        }
        _ready = true;
        LoadUserWallpaper();
        _windowsLight = ReadWindowsLightTheme();

        RefreshStartup();
        ShowDraft(_saved, notice);
        LoadFlyoutSettings();
        InitMonitor(startRuntime);

        foreach (var button in new[] { MinimizeButton, MaximizeButton, CloseButton })
        {
            button.MouseEnter += (_, _) => UpdateCaptionHover(button, true);
            button.MouseLeave += (_, _) => UpdateCaptionHover(button, false);
        }
        RadiusSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, e) => SetRadiusGrip(e.OriginalSource, true)), true);
        RadiusSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            SetRadiusGrip(e.OriginalSource, false);
            SnapRadiusAnimated();
        }), true);
        SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged;
            DisposeMonitor();
            _closing.Cancel();
            // Не Dispose: CheckUpdates (async void) может ещё читать _closing.Token после await.
            _profileSave.Stop();
            _flyoutSave.Stop();
            if (startRuntime) Services.FlyoutHost.Shutdown();
            if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            _trayLogo?.Dispose();
        };

        // Minimize to tray instead of closing
        Closing += (s, e) =>
        {
            FlushProfileSave();
            FlushFlyoutSave();
            if (!startRuntime) return;
            e.Cancel = true;
            Hide();
            if (_trayIcon is not null) _trayIcon.Visible = true;
        };
    }

    private TaskbarMode SelectedMode => ModeBlur.IsChecked == true ? TaskbarMode.Blur : ModeTint.IsChecked == true ? TaskbarMode.Tint
        : ModeClear.IsChecked == true ? TaskbarMode.Clear : TaskbarMode.System;
    private EditorTheme SelectedTheme => ThemeLight.IsChecked == true ? EditorTheme.Light : EditorTheme.Graphite;

    // Carry the other modules' saved settings through: the panel draft must not
    // wipe Flyouts state (or any future module) when the profile is written.
    private string? _previewTint;

    private void PickPreviewColor(object sender, RoutedEventArgs e)
    {
        OpenTintPopup(PreviewColorButton, _previewTint ?? "#0F0F0F", none: false, recent: null, allowNone: false);
    }

    private void ChooseTintPreset(object sender, RoutedEventArgs e) =>
        SetPreviewTint((sender as System.Windows.Controls.Button)?.Tag as string);

    private void SetPreviewTint(string? color)
    {
        _previewTint = color;
        PreviewTintStatus.Text = color ?? "Цвет по умолчанию";
        if (_ready) { Render(animate: false); QueueProfileSave(); }
    }

    private EditorSettings Draft => _saved with
    {
        Taskbar = _saved.Taskbar with
        {
            Mode = SelectedMode, BlurRadius = RadiusSlider.Value,
            PreviewTint = _previewTint, PreviewTintOpacity = PreviewTintSlider.Value == 100 && _saved.Taskbar.PreviewTintOpacity is null
                ? null : PreviewTintSlider.Value / 100,
        },
        Theme = SelectedTheme,
    };

    private System.Windows.Controls.RadioButton ModeChoice(TaskbarMode mode) => mode switch
    {
        TaskbarMode.Blur => ModeBlur,
        TaskbarMode.Tint => ModeTint,
        TaskbarMode.Clear => ModeClear,
        _ => ModeSystem,
    };

    private System.Windows.Controls.RadioButton ThemeChoice(EditorTheme theme) => theme switch
    {
        EditorTheme.Light => ThemeLight,
        _ => ThemeGraphite,
    };

    private void ShowDraft(EditorSettings value, string? message = null)
    {
        _ready = false;
        ModeChoice(value.Taskbar.Mode).IsChecked = true;
        RadiusSlider.Value = value.Taskbar.BlurRadius;
        SetPreviewTint(value.Taskbar.PreviewTint);
        PreviewTintSlider.Value = (value.Taskbar.PreviewTintOpacity ?? 1) * 100;
        ThemeChoice(value.Theme).IsChecked = true;
        _ready = true;
        ApplyTheme();
        Render(message, animate: false);
    }

    // BlurEffect animations hold the last animated value (FillBehavior.HoldEnd), so a plain
    // Radius assignment after an animation would be ignored. Release the old animation first.
    private void SetPreviewBlurRadius(double target, bool animate)
    {
        var current = PreviewBlur.Radius;
        PreviewBlur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, null);
        PreviewBlur.Radius = target;
        if (!animate || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast
            || Math.Abs(current - target) < .01) return;
        PreviewBlur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty,
            new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
    }

    private void DrawStatus(string message)
    {
        if (EditorStatus.Text == message) return;
        EditorStatus.Text = message;
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(EditorStatus);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void Render(string? message = null, bool animate = true)
    {
        var draft = Draft.Taskbar;
        var mode = draft.Mode;
        var showBlur = mode == TaskbarMode.Blur && draft.BlurRadius > 0;
        BlurWallpaper.Visibility = showBlur ? Visibility.Visible : Visibility.Collapsed;
        SetPreviewBlurRadius(showBlur ? draft.BlurRadius : 0, animate);
        // Превью = применение: в Tint плотность идёт напрямую в нативный слой, без легаси-фактора.
        var opacity = mode switch
        {
            TaskbarMode.Clear => 0d,
            TaskbarMode.Tint => draft.PreviewTintOpacity ?? 1,
            TaskbarMode.Blur => .27 * (draft.PreviewTintOpacity ?? 1),
            _ => 1,
        };
        TaskbarShade.Background = (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(
            mode is TaskbarMode.Tint or TaskbarMode.Blur ? draft.PreviewTint ?? "#160F0F0F" : "#160F0F0F")!;
        TransitionOpacity(TaskbarShade, opacity, animate);
        // The radius block stays in the layout in every mode: outside Blur it is
        // visible but disabled instead of collapsing and jumping the other settings.
        RadiusGroup.IsEnabled = draft.Mode == TaskbarMode.Blur;
        RadiusGroup.Opacity = draft.Mode == TaskbarMode.Blur ? 1 : 0.45;
        RadiusValue.Text = $"{draft.BlurRadius:0} px";
        var description = mode switch
        {
            TaskbarMode.Clear => "прозрачный фон",
            TaskbarMode.Tint => "затемнённый фон",
            TaskbarMode.Blur => $"размытие · {draft.BlurRadius:0.##}",
            _ => "штатный фон",
        };
        PreviewLabel.Text = $"Рабочий стол · {description}";
        var dirty = Draft != (_saved with { Taskbar = _saved.Taskbar });
        DrawStatus(message ?? (!_loadedSavedProfile ? "Профиль не прочитан. Сохранение отключено, чтобы не перезаписать файл."
            : dirty ? "Есть несохранённые правки." : "Нет несохранённых правок."));
    }

    private static void TransitionOpacity(UIElement view, double value, bool animate, int milliseconds = 180)
    {
        if ((double)view.GetAnimationBaseValue(OpacityProperty) == value && animate) return;
        var current = view.Opacity;
        view.Opacity = value;
        if (!animate || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || Math.Abs(current - value) < .001)
        {
            view.BeginAnimation(OpacityProperty, null);
            return;
        }
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
    }

    private static void UpdateCaptionHover(System.Windows.Controls.Button button, bool hovered, bool animate = true)
    {
        if (button.Template.FindName("CaptionHover", button) is UIElement fill)
            TransitionOpacity(fill, hovered ? 1 : 0, animate, 115);
    }

    private void ApplyTheme()
    {
        if (SystemParameters.HighContrast)
        {
            System.Windows.Media.Brush[] system = [System.Windows.SystemColors.WindowBrush, System.Windows.SystemColors.WindowBrush, System.Windows.SystemColors.ControlBrush,
                System.Windows.SystemColors.WindowBrush,
                System.Windows.SystemColors.WindowTextBrush, System.Windows.SystemColors.WindowTextBrush, System.Windows.SystemColors.GrayTextBrush,
                System.Windows.SystemColors.WindowTextBrush, System.Windows.SystemColors.WindowTextBrush,
                System.Windows.SystemColors.HighlightBrush, System.Windows.SystemColors.HighlightTextBrush];
            for (var i = 0; i < ThemeBrushes.Length; i++) Resources[ThemeBrushes[i]] = system[i];
            Resources["CloseHover"] = System.Windows.SystemColors.ControlBrush;
        }
        else
        {
            var palette = Palettes[(int)SelectedTheme];
            Resources["CloseHover"] = new SolidColorBrush(SelectedTheme == EditorTheme.Graphite
                ? System.Windows.Media.Color.FromRgb(73, 73, 73) : System.Windows.Media.Color.FromRgb(199, 199, 199));
            for (var i = 0; i < ThemeBrushes.Length; i++)
            {
                var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(palette[i]));
                brush.Freeze();
                Resources[ThemeBrushes[i]] = brush;
            }
        }
    }

    private void SystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
        {
            ApplyTheme();
            foreach (var button in new[] { MinimizeButton, MaximizeButton, CloseButton }) UpdateCaptionHover(button, button.IsMouseOver, animate: false);
            Render(animate: false);
        }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private bool _railExpanded;


    private void ToggleRail(object sender, RoutedEventArgs e)
    {
        // Logical state: the animated intermediate width cannot be trusted for direction.
        _railExpanded = !_railExpanded;
        var target = _railExpanded ? 216.0 : 64.0;
        var animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        System.Windows.Automation.AutomationProperties.SetName(HamburgerButton,
            _railExpanded ? "Свернуть панель модулей" : "Развернуть панель модулей");
        RailLabelsOpacity(_railExpanded ? 1 : 0, animate ? 220 : 0);

        // Release any held animation before touching the base value, or the
        // assignment would be ignored while the old clock still holds the width.
        var from = Rail.Width;
        Rail.BeginAnimation(WidthProperty, null);
        Rail.Width = target;
        // Верхнее поле держит бургер ниже скруглённого угла окна в обоих состояниях.
        RailDock.Margin = _railExpanded
            ? new Thickness(10, 4, 10, 12)
            : new Thickness(10, 4, 10, 10);
        if (!animate || Math.Abs(from - target) < 0.01) return;

        Rail.BeginAnimation(WidthProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        }, HandoffBehavior.SnapshotAndReplace);
    }

    private void RailLabelsOpacity(double target, int milliseconds = 0)
    {
        foreach (var item in new[] { ModuleTaskbar, ModuleWallpaper, ModuleProfiles, ModuleFlyouts, ModuleMonitor, ModuleAbout })
        {
            if (item.Content is not StackPanel panel) continue;
            foreach (var child in panel.Children.OfType<System.Windows.Controls.TextBlock>())
            {
                child.BeginAnimation(OpacityProperty, milliseconds > 0
                    ? new DoubleAnimation(child.Opacity, target, TimeSpan.FromMilliseconds(milliseconds))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop }
                    : null);
                child.Opacity = target;
            }
        }
    }

    private void ModuleChanged(object sender, RoutedEventArgs e)
    {
        // Fires during InitializeComponent while later pages are still null — skip those passes.
        if (TaskbarPage is null || WallpaperPage is null || ProfilesPage is null || AboutPage is null || FlyoutsPage is null || MonitorPage is null) return;
        if (sender is not System.Windows.Controls.RadioButton rb) return;
        FrameworkElement? selected = rb.Name switch
        {
            "ModuleTaskbar" => TaskbarPage,
            "ModuleWallpaper" => WallpaperPage,
            "ModuleMonitor" => MonitorPage,
            "ModuleProfiles" => ProfilesPage,
            "ModuleFlyouts" => FlyoutsPage,
            "ModuleAbout" => AboutPage,
            _ => null,
        };
        if (selected is null) return;
        foreach (var page in new FrameworkElement[] { TaskbarPage, WallpaperPage, ProfilesPage, FlyoutsPage, MonitorPage, AboutPage })
        {
            page.BeginAnimation(OpacityProperty, null);
            page.RenderTransform = Transform.Identity;
            page.Visibility = page == selected ? Visibility.Visible : Visibility.Collapsed;
        }

        var offset = new TranslateTransform();
        selected.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.YProperty, PageEntrance(12, 0));
        selected.BeginAnimation(OpacityProperty, PageEntrance(0.25, 1));

        Title = $"KikiShell — {rb.Name}";
    }

    private static DoubleAnimation PageEntrance(double from, double to) =>
        new(from, to, TimeSpan.FromMilliseconds(280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };

    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    private void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Data = Geometry.Parse(maximized ? "M0,3H7V10H0Z M3,3V0H10V7H7" : "M0,0H10V10H0Z");
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Восстановить размер" : "Развернуть");
        // Рамка нужна в normal-состоянии (для ресайза за край), при maximize — ноль,
        // иначе контент обрезается снизу на фуллскрине.
        Padding = maximized ? new Thickness(0) : SystemParameters.WindowResizeBorderThickness;
        ApplyMaximizedInset();
    }

    // При maximize WindowChrome обрезает HWND по рабочей области, но корневый Grid
    // раскладывается на весь увеличенный HWND — низ уходит в невидимую зону.
    // Приводим клиентскую раскладку к rcWork монитора.
    private void ApplyMaximizedInset()
    {
        if (RootLayout is null) return;
        if (WindowState != WindowState.Maximized) { RootLayout.Margin = new Thickness(0); return; }
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            if (!GetWindowRect(hwnd, out RECT rect)) return;
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var wa = screen.WorkingArea;
            var source = (System.Windows.Interop.HwndSource)System.Windows.PresentationSource.FromVisual(this);
            double scale = source?.CompositionTarget.TransformToDevice.M11 ?? 1;
            if (scale <= 0) scale = 1;
            RootLayout.Margin = new Thickness(
                Math.Max(0, wa.Left - rect.Left) / scale,
                Math.Max(0, wa.Top - rect.Top) / scale,
                Math.Max(0, rect.Right - wa.Right) / scale,
                Math.Max(0, rect.Bottom - wa.Bottom) / scale);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("inset: " + ex.Message); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private bool? _editorStacked;

    private void ModeGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.UniformGrid grid)
            grid.Columns = e.NewSize.Width >= (grid.Columns == 4 ? 510 : 536) ? 4 : 2;
    }

    private void EditorSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < (_editorStacked == true ? 896 : 864);
        if (_editorStacked == stacked) return;
        var animate = _editorStacked.HasValue && ControlsPanel.IsVisible &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        _editorStacked = stacked;
        ControlsPanel.BeginAnimation(OpacityProperty, null);
        Grid.SetColumnSpan(ScenePanel, stacked ? 3 : 1);
        Grid.SetColumnSpan(ControlsPanel, stacked ? 3 : 1);
        Grid.SetRow(ControlsPanel, stacked ? 1 : 0);
        Grid.SetColumn(ControlsPanel, stacked ? 0 : 2);
        Editor.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 32);
        ControlsPanel.Margin = new Thickness(0, stacked ? 24 : 0, 0, 0);
        if (animate)
            ControlsPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    private void DesktopSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DesktopStage is null || PreviewCrop is null || e.NewSize.Width <= 0) return;
        var height = Math.Clamp(e.NewSize.Width * 9 / 16, 210, 390);
        if (Math.Abs(DesktopStage.Height - height) > 0.5) DesktopStage.Height = height;
        var bar = 48 / height;
        PreviewCrop.Viewbox = new Rect(0, 1 - bar, 1, bar);
        // ClipToBounds does not round children: clip the scene to the card radius explicitly.
        var radius = (CornerRadius)FindResource("RadiusPreview");
        DesktopStage.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), radius.TopLeft, radius.TopLeft);
    }

    private void DraftChanged(object sender, RoutedEventArgs e) { if (_ready) { Render(); QueueProfileSave(); } }
    private bool ThumbDragging() => RadiusSlider.Template?.FindName("PART_Track", RadiusSlider) is Track { Thumb.IsDragging: true };

    private void SnapRadiusAnimated()
    {
        RadiusSlider.Value = Math.Round(RadiusSlider.Value);
        QueueProfileSave();
    }

    private void RadiusChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!ThumbDragging() && Math.Abs(RadiusSlider.Value - Math.Round(RadiusSlider.Value)) > .01)
            RadiusSlider.Value = Math.Round(RadiusSlider.Value);
        Render(animate: false);
        QueueProfileSave();
    }

    private static void SetRadiusGrip(object source, bool dragging)
    {
        if (source is not Thumb thumb || thumb.Template.FindName("Grip", thumb) is not Border { RenderTransform: ScaleTransform scale } grip) return;
        if (scale.IsFrozen) grip.RenderTransform = scale = scale.Clone();
        var current = scale.ScaleX;
        var animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var target = dragging && animate ? 0.65 : 1;
        scale.ScaleX = target;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animate
            ? new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(dragging ? 90 : 150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            }
            : null);
    }

    // --- Скользящая пилюля сегментов -----------------------------------------

    internal static void AttachSegmentPill(Border frame)
    {
        var grid = new Grid();
        var content = frame.Child;
        frame.Child = grid;
        grid.Children.Add(content);
        var pill = new Border
        {
            CornerRadius = new CornerRadius(9),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            RenderTransform = new TranslateTransform(),
        };
        pill.SetResourceReference(Border.BackgroundProperty, "Accent");
        grid.Children.Insert(0, pill);
        frame.Tag = pill;
        frame.Loaded += (_, _) => MoveSegmentPill(frame, animate: false);
        frame.SizeChanged += (_, _) => MoveSegmentPill(frame, animate: false);
    }

    internal static void MoveSegmentPill(Border frame, bool animate)
    {
        if (frame.Child is not Grid grid || frame.Tag is not Border pill) return;
        var selected = FindCheckedSegment(grid);
        if (selected is null) { pill.Opacity = 0; return; }
        pill.Opacity = 1;
        var origin = selected.TranslatePoint(new System.Windows.Point(0, 0), grid);
        pill.Width = selected.ActualWidth;
        pill.Height = Math.Max(0, selected.ActualHeight - 6);
        var t = (TranslateTransform)pill.RenderTransform;
        var x = origin.X;
        var from = t.X;
        t.BeginAnimation(TranslateTransform.XProperty, null);
        t.X = x;
        if (animate && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, x, TimeSpan.FromMilliseconds(220))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    private static System.Windows.Controls.RadioButton? FindCheckedSegment(System.Windows.DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.RadioButton { IsChecked: true } radio) return radio;
            var found = FindCheckedSegment(child);
            if (found is not null) return found;
        }
        return null;
    }

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        MoveSegmentPill(ThemeSegmentFrame, animate: true);
        if (!_ready) return;
        ApplyTheme();
        Render(animate: false);
        QueueProfileSave();
    }

    private readonly System.Windows.Threading.DispatcherTimer _profileSave = new() { Interval = TimeSpan.FromMilliseconds(350) };
    // Debounce записи настроек флайаутов: слайдер прозрачности пишет на каждый тик.
    private readonly System.Windows.Threading.DispatcherTimer _flyoutSave = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private void QueueProfileSave()
    {
        if (!_ready || !_loadedSavedProfile) return;
        _profileSave.Stop();
        _profileSave.Start();
    }

    private void FlushProfileSave()
    {
        if (!_profileSave.IsEnabled) return;
        if (ThumbDragging()) { _profileSave.Stop(); _profileSave.Start(); return; }
        _profileSave.Stop();
        if (!_ready || !_loadedSavedProfile) return;
        try
        {
            var draft = Draft;
            var settings = draft;
            if (settings == _saved) return;
            _store.Save(settings);
            _saved = settings;
            Render("Профиль предпросмотра сохранён.", animate: false);
        }
        catch (Exception ex) when (IsProfileError(ex)) { DrawStatus("Не удалось сохранить профиль: " + ex.Message); }
    }

    // Одна кнопка «Применить» на вкладке Панель задач: сначала мгновенный dock (MMF),
    // затем KikiTB (инъекция при необходимости). Статусы — в своих карточках и EditorStatus.
    private void ApplyTaskbarAll(object? sender, RoutedEventArgs? e)
    {
        DockApplySettings(this, new RoutedEventArgs());
        ApplyWindows(sender, e);
    }

    private void FlyoutApplyNow(object? sender, RoutedEventArgs e)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        _flyoutSave.Stop();
        ApplyFlyoutSettings();
        try
        {
            _store.Save(_saved);
            FlyoutSettingsStatus.Text = "Применено.";
        }
        catch (Exception ex) when (IsProfileError(ex))
        {
            FlyoutSettingsStatus.Text = "Не удалось применить: " + ex.Message;
        }
    }

    // Системный тон «Затемнённого» берётся из черновика: #RGB/#ARGB × плотность → ABGR для нативного слоя.
    private int? TintAbgrFromDraft()
    {
        if (Draft.Taskbar.Mode != TaskbarMode.Tint) return null;
        var hex = Draft.Taskbar.PreviewTint ?? "#160F0F0F";
        var s = hex.TrimStart('#');
        try
        {
            byte a = 255, r, g, b;
            if (s.Length == 8) { a = Convert.ToByte(s[..2], 16); r = Convert.ToByte(s.Substring(2, 2), 16); g = Convert.ToByte(s.Substring(4, 2), 16); b = Convert.ToByte(s.Substring(6, 2), 16); }
            else if (s.Length == 6) { r = Convert.ToByte(s[..2], 16); g = Convert.ToByte(s.Substring(2, 2), 16); b = Convert.ToByte(s.Substring(4, 2), 16); }
            else return null;
            var alpha = (byte)Math.Round(a * Math.Clamp(Draft.Taskbar.PreviewTintOpacity ?? 1, 0, 1));
            return KikiTb.ToAbgr(r, g, b, alpha);
        }
        catch { return null; }
    }

    private async void ApplyWindows(object? sender, RoutedEventArgs? e)
    {
        if (_applying) return;
        // Snapshot the settings before leaving the UI thread (Draft читает UI-контролы —
        // из Task.Run это thread-affinity нарушение).
        var policy = KikiTb.PolicyOf(Draft.Taskbar);
        var radius = Draft.Taskbar.BlurRadius;
        var tintAbgr = TintAbgrFromDraft();
        var showBorder = Draft.Taskbar.ShowBorder;
        if (_applied || policy is null || policy == 0) { RestoreWindows(); return; }
        var safety = KikiTb.InjectionSafety();
        if (safety is not null) { DrawStatus("KikiTB: " + safety); return; }

        _applying = true;
        TaskbarApplyButton.IsEnabled = false;
        DrawStatus(_injected ? "KikiTB: применяю…" : "KikiTB: загружаю компонент в explorer…");
        try
        {
            if (!_injected)
            {
                var dll = KikiTb.FindFile("KikiTbSvc.dll");
                var inj = KikiTb.FindFile("KikiTbInject.exe");
                if (dll is null || inj is null) { DrawStatus("KikiTB: не найдены KikiTbSvc.dll / KikiTbInject.exe."); return; }
                var injResult = await Task.Run(() => KikiTb.InjectSafe());
                if (!injResult.ok) { DrawStatus("KikiTB: " + injResult.error); return; }
                _injected = true;
                await Task.Delay(400); // let the taskbar finish registering its visuals
            }
            var applied = await Task.Run(() =>
            {
                var result = KikiTb.Apply(policy.Value, radius, tintAbgr);
                if (!result.ok) return result;
                // линия панели — часть профиля (импорт show_line): применяем вместе с фоном
                _ = KikiTb.SetBorderVisibility(showBorder);
                return result;
            });
            if (applied.ok)
            {
                DrawStatus($"KikiTB: фон панели применён ({KikiTb.PolicyName(policy.Value)}). Повторное нажатие вернёт исходный вид.");
                TaskbarApplyButton.Content = "Вернуть фон Windows";
                _applied = true;
            }
            else DrawStatus($"KikiTB: панель отклонила применение (код {applied.result}).");
        }
        catch (Exception ex)
        {
            DrawStatus("KikiTB: ошибка — " + ex.Message);
            Log.Write($"ApplyWindows exception: {ex}\n");
        }
        finally
        {
            _applying = false;
            TaskbarApplyButton.IsEnabled = true;
        }
    }

    private void RestoreWindows()
    {
        if (_applying) return;
        try
        {
            var (ok, _) = KikiTb.Restore();
            if (!ok) { DrawStatus("KikiTB: откат не подтверждён."); return; }
            // Натив RestoreAll выгрузил и кольцо статистики: сбросить флаги клиента,
            // чтобы повторная инъекция была возможна без перезапуска приложения.
            _statsInjected = false;
            _statsHostInjected = false;
            DrawStatus(ok ? "KikiTB: прежний фон панели восстановлен." : "KikiTB: откат не прошёл, проверьте панель.");
        }
        catch { DrawStatus("KikiTB: сервис не доступен; откат не подтверждён."); return; }
        TaskbarApplyButton.Content = "Применить к Windows";
        _applied = false;
    }

    private void CancelDraft(object sender, RoutedEventArgs e)
    {
        ShowDraft(_saved with { Taskbar = _saved.Taskbar }, "Редактор вернулся к сохранённому профилю.");
        ModeChoice(_saved.Taskbar.Mode).Focus();
    }

    private void ImportTranslucentTb(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = TranslucentTbReader.Read(TranslucentTbReader.LocalPath);
            ShowDraft(Draft with { Taskbar = profile }, "Настройки TranslucentTB прочитаны. Оригинал не изменён.");
            QueueProfileSave();
        }
        catch (Exception ex) when (IsProfileError(ex)) { DrawStatus("Не удалось импортировать TranslucentTB: " + ex.Message); }
    }

    private static bool IsProfileError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException;

    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        _release = null;
        ReleaseNotes.Visibility = ReleaseButton.Visibility = UpdatesPanel.Visibility = Visibility.Collapsed;
        DrawStatus("Обновления: проверяем канал релизов…");
        var repository = Environment.GetEnvironmentVariable("KIKISHELL_GITHUB_REPOSITORY");
        if (string.IsNullOrWhiteSpace(repository))
        {
            SetUpdateStatus("Канал GitHub не настроен. Сетевой запрос не выполнялся.", showPanel: false);
            DrawStatus("Обновления: канал GitHub не настроен, запрос не выполнялся.");
            return;
        }
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        SpinUpdateIcon(true, button);
        var cancellation = _closing.Token;
        try
        {
            var version = typeof(MainWindow).Assembly.GetName().Version!;
            var current = new Version(version.Major, version.Minor, version.Build);
            _release = await ReleaseChecker.CheckAsync(repository, current, cancellation);
            if (cancellation.IsCancellationRequested) return;
            if (_release is not { } release)
            {
                SetUpdateStatus($"Для версии {current} более нового стабильного релиза не найдено.", showPanel: false);
                DrawStatus("Обновления: новый стабильный релиз не найден.");
                return;
            }
            SetUpdateStatus($"Доступна версия {release.Version}. " + (release.HasPackage
                ? "Пакет ZIP доступен на GitHub."
                : "В релизе нет ZIP для Windows x64."), showPanel: true);
            DrawStatus($"Обновления: доступна версия {release.Version}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or HttpRequestException or ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested)
            {
                SetUpdateStatus("Не удалось проверить релиз: " + ex.Message, showPanel: false);
                DrawStatus("Обновления: проверка не удалась.");
            }
        }
        finally
        {
            if (!cancellation.IsCancellationRequested) SpinUpdateIcon(false, button);
            UpdateIconButton.IsEnabled = true;
        }
    }

    private static System.Windows.DependencyObject? FindDescendantByTag(System.Windows.DependencyObject node, object tag)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is System.Windows.FrameworkElement { Tag: var t } && Equals(t, tag)) return child;
            if (FindDescendantByTag(child, tag) is { } found) return found;
        }
        return null;
    }

    private void SetUpdateStatus(string text, bool showPanel)
    {
        UpdateStatus.Text = text;
        if (showPanel && _release is { } release)
        {
            ReleaseNotes.Text = release.Notes;
            ReleaseNotes.Visibility = string.IsNullOrWhiteSpace(release.Notes) ? Visibility.Collapsed : Visibility.Visible;
            ReleaseButton.Visibility = Visibility.Visible;
            UpdatesPanel.Visibility = Visibility.Visible;
            UpdatesPanel.BringIntoView();
        }
        else
        {
            ReleaseNotes.Visibility = ReleaseButton.Visibility = UpdatesPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void SpinUpdateIcon(bool running, System.Windows.DependencyObject source)
    {
        // Иконка без имени на нижней панели каждой вкладки — кольцо ищем по Tag в дереве кнопки.
        if (FindDescendantByTag(source, "UpdateRing") is not System.Windows.Shapes.Ellipse ring) return;
        ring.Visibility = running ? Visibility.Visible : Visibility.Hidden;
        if (ring.RenderTransform is not RotateTransform rotation) return;
        rotation.BeginAnimation(RotateTransform.AngleProperty, running && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast
            ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1100)) { RepeatBehavior = RepeatBehavior.Forever }
            : null);
        rotation.Angle = 0;
    }

    private void OpenRelease(object sender, RoutedEventArgs e)
    {
        if (_release is not { } release) return;
        try { Process.Start(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            SetUpdateStatus("Не удалось открыть браузер: " + ex.Message, showPanel: true);
        }
    }

    // --- KikiFlyouts settings ------------------------------------------------

    private bool _flyoutReady;

    private void LoadFlyoutSettings()
    {
        _flyoutReady = false;
        Windows.VolumeFlyoutWindow.RestoreOrphanedOsd();
        FlyoutOpacitySlider.Value = _saved.FlyoutOpacity * 100;
        FlyoutOpacityValue.Text = $"{Math.Round(_saved.FlyoutOpacity * 100)}%";
        FlyoutBlurRadiusChoice.Value = _saved.FlyoutBlurRadius;
        RefreshFlyoutTintUi();
        (_saved.VolumeAppearance switch
        {
            VolumeSliderAppearance.Teeth => VolumeTeethChoice,
            VolumeSliderAppearance.Ribbon => VolumeRibbonChoice,
            _ => VolumeM3Choice,
        }).IsChecked = true;
        MediaFlyoutBox.IsChecked = _saved.MediaFlyout;
        VolumeFlyoutBox.IsChecked = _saved.VolumeFlyout;
        LockKeysBox.IsChecked = _saved.LockKeysFlyout;
        NextUpBox.IsChecked = _saved.NextUpFlyout;
        ApplyFlyoutSettings();
        _flyoutReady = true;
    }

    private void ApplyFlyoutSettings()
    {
        Services.FlyoutHost.FlyoutOpacity = _saved.FlyoutOpacity;
        Services.FlyoutHost.FlyoutBlurRadius = _saved.FlyoutBlurRadius;
        Services.FlyoutHost.FlyoutTint = _saved.FlyoutTint;
        Services.FlyoutHost.FlyoutTintEnabled = _saved.FlyoutTintEnabled;
        Services.FlyoutHost.MediaFlyoutEnabled = _saved.MediaFlyout;
        Services.FlyoutHost.VolumeFlyoutEnabled = _saved.VolumeFlyout;
        Services.FlyoutHost.LockKeysEnabled = _saved.LockKeysFlyout;
        Services.FlyoutHost.NextUpEnabled = _saved.NextUpFlyout;
        System.Windows.Application.Current.Resources["FlyoutVolumeAppearance"] = _saved.VolumeAppearance;
        Services.FlyoutHost.ApplyCardTint(FlyoutBackgroundPreview);
        Services.FlyoutHost.RefreshVisibleAppearance();
        Services.FlyoutHost.RefreshAllAppearance();
    }

    // История цветов подложки: новый вперёд, без повторов, не больше шести.
    private static string[] RememberTint(EditorSettings saved, string hex)
    {
        var list = new List<string> { hex };
        foreach (var item in saved.FlyoutTintRecent ?? Array.Empty<string>())
        {
            if (list.Count >= 6) break;
            if (item is null || list.Exists(h => string.Equals(h, item, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(item);
        }
        return list.ToArray();
    }

    private void RefreshFlyoutTintUi()
    {
        var enabled = _saved.FlyoutTintEnabled;
        var color = System.Windows.Media.Color.FromRgb(0, 0, 0);
        try { color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_saved.FlyoutTint ?? "#000000"); } catch { }
        FlyoutTintText.Text = enabled ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : "Без тинта";
        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        FlyoutTintSwatch.Background = brush;
        FlyoutTintOff.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        FlyoutOpacitySlider.IsEnabled = enabled;
        FlyoutOpacityValue.Opacity = enabled ? 1 : 0.45;
    }

    // --- Выпадающая панель цвета (подложка флайаутов и тон предпросмотра) -----------------

    private int _tintPopupTarget; // 0 — подложка флайаутов, 1 — тон предпросмотра
    private long _tintPopupClosedAt;

    private CustomPopupPlacement[] PlaceTintPopup(System.Windows.Size popupSize, System.Windows.Size targetSize, System.Windows.Point offset) =>
        // правый край панели — по правому краю кнопки, открывается вверх
        new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new System.Windows.Point(targetSize.Width - popupSize.Width, -popupSize.Height + 4), PopupPrimaryAxis.Horizontal) };

    private void OpenTintPopup(System.Windows.Controls.Button target, string hex, bool none, string[]? recent, bool allowNone)
    {
        if (target == FlyoutTintButton && (!_flyoutReady || !_loadedSavedProfile)) return;
        // При StaysOpen=False клик по кнопке закрывает Popup на MouseDown и сразу шлёт Click — не переоткрываем обратно.
        if (Environment.TickCount64 - _tintPopupClosedAt < 250) return;
        _tintPopupTarget = target == PreviewColorButton ? 1 : 0;
        TintPicker.Changed -= TintPickerChanged;
        TintPicker.Changed += TintPickerChanged;
        TintPopup.PlacementTarget = target;
        TintPicker.Open(hex, none, recent, allowNone);
        TintPopup.IsOpen = true;
    }

    private void TintPickerChanged(string? hex)
    {
        if (_tintPopupTarget == 1)
        {
            if (hex is not null) SetPreviewTint(hex);
            return;
        }
        ApplyFlyoutTint(hex, hex is not null, remember: false);
    }

    private void TintPopupClosed(object? sender, EventArgs e)
    {
        _tintPopupClosedAt = Environment.TickCount64;
        if (_tintPopupTarget != 0) return;
        ApplyFlyoutTint(TintPicker.IsNone ? null : TintPicker.CurrentHex, !TintPicker.IsNone);
    }

    private void FlyoutTintClicked(object sender, RoutedEventArgs e) =>
        OpenTintPopup(FlyoutTintButton, _saved.FlyoutTint ?? "#000000", !_saved.FlyoutTintEnabled, _saved.FlyoutTintRecent, allowNone: true);

    // remember=false — живой предпросмотр при переборе; в историю цвет попадает один раз, при закрытии панели.
    private void ApplyFlyoutTint(string? hex, bool enabled, bool remember = true)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        _saved = _saved with
        {
            FlyoutTintEnabled = enabled,
            // Цвет запоминаем и при «Без тинта»: включить обратно — вернётся прежний цвет.
            FlyoutTint = hex ?? _saved.FlyoutTint,
            FlyoutTintRecent = remember && hex is not null ? RememberTint(_saved, hex) : _saved.FlyoutTintRecent,
        };
        RefreshFlyoutTintUi();
        if (remember) SaveFlyoutSettings(enabled ? "цвет подложки обновлён." : "тинт подложки выключен.");
        else ApplyFlyoutSettings();
    }

    private void SaveFlyoutSettings(string status)
    {
        if (!_loadedSavedProfile) return;
        ApplyFlyoutSettings(); // в памяти и на карточках — сразу, диск — debounce'ом
        _flyoutSave.Stop();
        _flyoutSave.Start();
        DrawStatus("KikiFlyouts: " + status);
    }

    private void FlushFlyoutSave()
    {
        if (!_flyoutSave.IsEnabled) return;
        if (ThumbDragging() || System.Windows.Input.Mouse.Captured is System.Windows.Controls.Primitives.Thumb) { _flyoutSave.Stop(); _flyoutSave.Start(); return; }
        _flyoutSave.Stop();
        if (!_loadedSavedProfile) return;
        try { _store.Save(_saved); }
        catch (Exception ex) when (IsProfileError(ex)) { DrawStatus("Не удалось сохранить настройки флайаутов: " + ex.Message); }
    }

    private void VolumeAppearanceChanged(object sender, RoutedEventArgs e)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        var appearance = ReferenceEquals(sender, VolumeTeethChoice) ? VolumeSliderAppearance.Teeth
            : ReferenceEquals(sender, VolumeRibbonChoice) ? VolumeSliderAppearance.Ribbon : VolumeSliderAppearance.M3;
        _saved = _saved with { VolumeAppearance = appearance };
        SaveFlyoutSettings("стиль громкости обновлён.");
    }

    private void FlyoutOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        var opacity = Math.Clamp(e.NewValue / 100.0, 0.30, 1.0); // минимум 30%: ниже просвечивают края фона и бледнеет текст
        FlyoutOpacityValue.Text = $"{Math.Round(opacity * 100)}%";
        _saved = _saved with { FlyoutOpacity = opacity };
        SaveFlyoutSettings($"прозрачность {Math.Round(opacity * 100)}%.");
    }

    private void FlyoutBlurChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        var radius = (int)Math.Round(Math.Clamp(e.NewValue, 0, 40));
        _saved = _saved with { FlyoutBlurRadius = radius };
        SaveFlyoutSettings(radius > 0 ? $"размытие фона {radius} px." : "размытие фона выключено.");
    }

    private void FlyoutToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_flyoutReady || !_loadedSavedProfile) return;
        _saved = _saved with
        {
            MediaFlyout = MediaFlyoutBox.IsChecked == true,
            VolumeFlyout = VolumeFlyoutBox.IsChecked == true,
            LockKeysFlyout = LockKeysBox.IsChecked == true,
            NextUpFlyout = NextUpBox.IsChecked == true,
        };
        SaveFlyoutSettings("набор флайаутов обновлён.");
    }

}
