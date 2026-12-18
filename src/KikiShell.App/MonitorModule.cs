using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.Windows.Threading;
using Media = System.Windows.Media;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace KikiShell.App;

public partial class MainWindow
{
    private static readonly HttpClient MonitorHttp = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _monitorPolling;
    private string _monitorSummary = "Ожидание данных…";
    private (string Metric, string Label, int Band)? _monitorIconKey;
    private bool _monitorReady, _monitorRuntime;
    // Позиция кольца — черновик до нажатия «Применить».
    private string _monitorPositionDraft = "AfterNetwork";
    // Статы в таскбаре через CmdStats: кэш последних значений и факт включения.
    private double? _statsCpu, _statsGpu, _statsRam, _statsVram, _statsDown, _statsUp;
    private volatile bool _statsInjected;
    // Отдельный от _injected флаг: сервис уже загружен для статистики (не трогает состояние панели задач).
    private volatile bool _statsHostInjected;

    private void InitMonitor(bool runtime)
    {
        _monitorRuntime = runtime;
        (_saved.MonitorMetric switch { "CPU" => MonitorCpuChoice, "GPU" => MonitorGpuChoice, _ => MonitorRamChoice }).IsChecked = true;
        MonitorIconSwitch.IsChecked = _saved.MonitorIconEnabled;
        MonitorWidgetSwitch.IsChecked = _saved.MonitorWallpaperWidget;
        MonitorCardBlurSwitch.IsChecked = _saved.MonitorCardBlur;
        MonitorCardBlurRadiusChoice.Value = _saved.MonitorCardBlurRadius;
        _monitorPositionDraft = _saved.MonitorTrayPosition;
        (_saved.MonitorTrayPosition switch
        {
            "BeforeLanguage" => MonitorPosBeforeLanguage,
            "BeforeClock" => MonitorPosBeforeClock,
            "End" => MonitorPosEnd,
            _ => MonitorPosAfterNetwork,
        }).IsChecked = true;
        MonitorOpacityChoice.Value = _saved.MonitorOpacity;
        DockChoice.IsChecked = _saved.DockAnimation;
        DockMaxScaleChoice.Value = _saved.DockMaxScale / 100.0;
        DockRadiusChoice.Value = _saved.DockEffectRadius;
        _monitorTimer.Tick += (_, _) => { if (_monitorPolling is null) _ = PollMonitorAsync(); };
        _monitorReady = true;
        UpdateMonitorPositionPreview();
        UpdateMonitorPreview();
        RefreshMonitorSettings();
    }

    private void MonitorVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        RefreshMonitorDemand();
        // debug: сам рендер превью в PNG (экранный захват окна даёт чёрный кадр)
        if (MonitorPage.IsVisible && Environment.GetEnvironmentVariable("KIKISHELL_DEBUG") == "1")
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                timer.Tick += (_, _) => { timer.Stop(); DumpMonitorPreview(); };
                timer.Start();
            }));
    }

    private void DumpMonitorPreview()
    {
        try
        {
            DumpVisual(MonitorPreviewStage, @"C:\KikiShell\build_out\mon-preview.png");
            DumpVisual(this, @"C:\KikiShell\build_out\mon-preview-window.png");
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(@"C:\KikiShell\build_out\mon-dump-error.txt",
                ex.ToString());
        }
    }

    internal static void DumpVisual(System.Windows.Media.Visual visual, string path)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(visual);
        double width = 0, height = 0;
        if (visual is FrameworkElement fe) { width = fe.ActualWidth; height = fe.ActualHeight; }
        else if (visual is System.Windows.Window w) { width = w.ActualWidth; height = w.ActualHeight; }
        if (width < 1 || height < 1) return;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);
    }

    // Черновик настроек из контролов: коммитится только кнопкой «Применить».
    private EditorSettings MonitorDraft => _saved with
    {
        MonitorMetric = MonitorCpuChoice.IsChecked == true ? "CPU" : MonitorGpuChoice.IsChecked == true ? "GPU" : "RAM",
        MonitorIconEnabled = MonitorIconSwitch.IsChecked == true,
        MonitorWallpaperWidget = MonitorWidgetSwitch.IsChecked == true,
        MonitorOpacity = MonitorOpacityChoice.Value,
        MonitorCardBlur = MonitorCardBlurSwitch.IsChecked == true,
        MonitorCardBlurRadius = (int)MonitorCardBlurRadiusChoice.Value,
        MonitorTrayPosition = _monitorPositionDraft,
    };

    // --- Dock-анимация: отдельная карточка, свой черновик и своё «Применить» ---
    private EditorSettings DockDraft => _saved with
    {
        DockAnimation = DockChoice.IsChecked == true,
        DockMaxScale = (int)Math.Round(Math.Clamp(DockMaxScaleChoice.Value, 1.01, 2.2) * 100),
        DockEffectRadius = (int)Math.Round(Math.Clamp(DockRadiusChoice.Value, 10, 200)),
    };

    private void DockDraftChanged(object sender, RoutedEventArgs e)
    {
        if (!_monitorReady || !_loadedSavedProfile) return;
        DockSettingsStatus.Text = DockDraft == _saved
            ? string.Empty
            : "Есть несохранённые изменения — нажмите «Применить».";
    }

    private void DockApplySettings(object sender, RoutedEventArgs e)
    {
        if (!_monitorReady || !_loadedSavedProfile) return;
        var draft = DockDraft;
        if (draft == _saved) { DockSettingsStatus.Text = "Нет изменений."; return; }
        try
        {
            _store.Save(draft);
            _saved = draft;
            DockSettingsStatus.Text = "Применено.";
            WriteStats();
        }
        catch (Exception ex) when (IsProfileError(ex))
        {
            DockSettingsStatus.Text = "Не удалось применить: " + ex.Message;
        }
    }

    private void MonitorDraftChanged(object sender, RoutedEventArgs e)
    {
        if (!_monitorReady || !_loadedSavedProfile) return;
        // превью живёт на черновике: тинт/показатель видны до «Применить»
        var draft = MonitorDraft;
        var selected = draft.MonitorMetric switch { "CPU" => _statsCpu, "GPU" => _statsGpu, _ => _statsRam };
        var pct = Math.Clamp(selected ?? 0, 0, 100) / 100.0;
        UpdateMonitorPreviewVisual(draft, pct);
        MonitorSettingsStatus.Text = draft == _saved
            ? string.Empty
            : "Есть несохранённые изменения — нажмите «Применить».";
    }

    private void MonitorPositionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton b || b.Tag is not string pos) return;
        _monitorPositionDraft = pos;
        UpdateMonitorPositionPreview();
        if (!_monitorReady || !_loadedSavedProfile) return;
        MonitorDraftChanged(null, new RoutedEventArgs());
    }

    // Слот = точка кольца в трее: обои и бар плавно сдвигаются, кольцо с карточкой стоят по центру.
    private void UpdateMonitorPositionPreview()
    {
        if (!_monitorReady || MonitorStageRoot.ActualWidth <= 0) return;
        var slot = _monitorPositionDraft switch { "BeforeLanguage" => 1, "BeforeClock" => 3, "End" => 4, _ => 2 };
        Grid.SetColumn(MonitorTrayGap, slot);
        Grid.SetColumn(MonitorTrayLanguage, slot == 1 ? 2 : 1);
        Grid.SetColumn(MonitorQuickSettings, slot <= 2 ? 3 : 2);
        Grid.SetColumn(MonitorTrayClock, slot == 4 ? 3 : 4);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var gap = MonitorTrayGap.TranslatePoint(new System.Windows.Point(MonitorTrayGap.ActualWidth / 2, 0), MonitorStageRoot);
            PanPreviewTo(MonitorStageRoot.ActualWidth / 2 - gap.X + MonitorBarPan.X);
        }));
    }

    private void PanPreviewTo(double bar)
    {
        var wall = bar * 2;
        if (!SystemParameters.ClientAreaAnimation)
        {
            MonitorBarPan.BeginAnimation(Media.TranslateTransform.XProperty, null);
            MonitorWallPan.BeginAnimation(Media.TranslateTransform.XProperty, null);
            MonitorBarPan.X = bar;
            MonitorWallPan.X = wall;
            return;
        }
        var anim = new System.Windows.Media.Animation.DoubleAnimation
        {
            To = bar,
            Duration = TimeSpan.FromMilliseconds(360),
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        var animWall = new System.Windows.Media.Animation.DoubleAnimation
        {
            To = wall,
            Duration = TimeSpan.FromMilliseconds(460),
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        MonitorBarPan.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
        MonitorWallPan.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, animWall);
    }

    private void MonitorLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MonitorControls is null || !e.WidthChanged) return;
        bool stacked = e.NewSize.Width < 790;
        MonitorLayout.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(430);
        MonitorLayout.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 20);
        MonitorLayout.ColumnDefinitions[2].Width = new GridLength(stacked ? 0 : 1, GridUnitType.Star);
        Grid.SetColumn(MonitorControls, stacked ? 0 : 2);
        Grid.SetRow(MonitorControls, stacked ? 1 : 0);
        MonitorControls.Margin = new Thickness(0, stacked ? 12 : 0, 0, 0);
        MonitorPreviewStage.MaxWidth = stacked ? 430 : double.PositiveInfinity;
    }

    private void MonitorStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMonitorPositionPreview();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateMonitorBackdropCrops));
    }

    private void UpdateMonitorBackdropCrops()
    {
        if (MonitorWallpaperScene is null || !MonitorWallpaperScene.IsLoaded) return;
        foreach (var layer in new[] { MonitorPreviewBlurStrip, MonitorPreviewCardBackdrop })
        {
            if (layer.ActualWidth <= 0 || layer.ActualHeight <= 0 || layer.Background is not Media.VisualBrush brush) continue;
            var crop = layer.TransformToVisual(MonitorWallpaperScene).TransformBounds(new Rect(layer.RenderSize));
            if (brush.Viewbox != crop) brush.Viewbox = crop;
        }
    }

    // Визуал превью: дуги родной геометрии натива (зазор 40° внизу), blur и тинт карточки — по черновику.
    private void UpdateMonitorPreviewVisual(EditorSettings draft, double pct)
    {
        if (MonitorPreviewCard is null || !_monitorReady) return;
        ApplyMonitorPreviewPalette();
        pct = (int)Math.Clamp(pct * 100 + 1e-9, 0, 100) / 100.0;
        SetRing(MonitorPreviewCardArc, MonitorPreviewCardValue, pct, radius: 35.8, center: 40.0);
        SetRing(MonitorPreviewTrayArc, MonitorPreviewTrayValue, pct, radius: 15.4, center: 18.0);
        MonitorPreviewCardCaption.Text = draft.MonitorMetric switch { "CPU" => "Процессор", "GPU" => "Графика", _ => "Память" };
        var blur = draft.MonitorCardBlur ? Math.Max(0, draft.MonitorCardBlurRadius) : 0;
        MonitorPreviewCardBackdrop.Effect = blur > 0 ? new Media.Effects.BlurEffect { Radius = blur } : null;
        MonitorPreviewCardBackdrop.Opacity = blur > 0 ? 1 : 0;
        MonitorPreviewCardShade.Opacity = blur > 0 ? 1 : 0;
        MonitorPreviewCard.BorderBrush = blur > 0
            ? new Media.SolidColorBrush(_windowsLight ? Media.Color.FromArgb(0x30, 0, 0, 0) : Media.Color.FromArgb(0x36, 255, 255, 255))
            : (Media.Brush)MonitorStageRoot.Resources["MonitorOutline"];
        var opacity = Math.Clamp(draft.MonitorOpacity, 0, 1);
        var alpha = (byte)Math.Round(255 * Math.Min(Math.Round(opacity * 100), 95) / 100);
        MonitorPreviewCardTint.Background = new Media.SolidColorBrush(_windowsLight ? Media.Color.FromArgb(alpha, 255, 255, 255) : Media.Color.FromArgb(alpha, 0x2B, 0x2B, 0x2B));
        var pctValue = (int)Math.Clamp(pct * 100 + 1e-9, 0, 100);
        var arcColor = LoadColor(pctValue, _windowsLight);
        MonitorPreviewCardArc.Stroke = new Media.SolidColorBrush(arcColor);
        MonitorPreviewTrayArc.Stroke = new Media.SolidColorBrush(LoadColor(pctValue, false));
        UpdateMonitorBackdropCrops();
    }

    private void ApplyMonitorSettings(object sender, RoutedEventArgs e)
    {
        if (!_monitorReady || !_loadedSavedProfile) return;
        var draft = MonitorDraft;
        if (draft == _saved) { MonitorSettingsStatus.Text = "Нет изменений."; return; }
        try
        {
            _store.Save(draft);
            _saved = draft;
            RefreshMonitorSettings();
            WriteStats();
            MonitorSettingsStatus.Text = "Применено.";
        }
        catch (Exception ex) when (IsProfileError(ex))
        {
            MonitorSettingsStatus.Text = "Не удалось применить: " + ex.Message;
        }
    }

    // Снимок для резидента в explorer: проценты, сеть, выбранный показатель и вид карточки.
    private void WriteStats()
    {
        var metric = _saved.MonitorMetric switch { "CPU" => 1, "GPU" => 2, _ => 0 };
        KikiTb.WriteStats((int)(_statsCpu ?? -1), (int)(_statsRam ?? -1), (int)(_statsGpu ?? -1),
            (int)(_statsVram ?? -1), (int)(_statsDown ?? -1), (int)(_statsUp ?? -1),
            metric, _saved.MonitorCardBlur ? _saved.MonitorCardBlurRadius * 10 : 0, (int)Math.Round(_saved.MonitorOpacity * 100), _saved.MonitorTrayPositionIndex,
            _saved.DockAnimation ? 1 : 0, _saved.DockAnimationType, _saved.DockMaxScale, _saved.DockEffectRadius,
            _saved.DockSpacing, _saved.DockBounceDelay, _saved.DockFocusDuration,
            _saved.DockDisableVerticalBounce ? 1 : 0, _saved.DockDisableBounce ? 1 : 0, _saved.DockLerpSpeed,
            _saved.DockLabelsMode ? 1 : 0, _saved.DockExcludeSystemMode);
    }

    private void RefreshMonitorSettings()
    {
        var background = new Media.SolidColorBrush(Media.Color.FromArgb((byte)Math.Round(_saved.MonitorOpacity * 255), 0, 0, 0));
        background.Freeze();
        MonitorWallpaperCard.Background = background;
        MonitorWallpaperCard.Visibility = _saved.MonitorWallpaperWidget ? Visibility.Visible : Visibility.Collapsed;
        PushStatsToTaskbar();
        RefreshMonitorDemand();
    }

    private void RefreshMonitorDemand()
    {
        if (!_monitorReady || !_monitorRuntime) return;
        var needed = MonitorPage.IsVisible || MonitorWallpaperCard.IsVisible || _saved.MonitorIconEnabled;
        if (needed && !_monitorTimer.IsEnabled)
        {
            _monitorTimer.Start();
            if (_monitorPolling is null) _ = PollMonitorAsync();
        }
        else if (!needed)
        {
            _monitorTimer.Stop();
            _monitorPolling?.Cancel();
        }
    }

    internal static (double? Cpu, double? Gpu, double? Ram, string Status) ParseMonitor(string json, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("timestamp", out var stamp) || stamp.ValueKind != JsonValueKind.Number ||
            !stamp.TryGetDouble(out var timestamp) || !double.IsFinite(timestamp) || Math.Abs(now.ToUnixTimeMilliseconds() / 1000d - timestamp) > 8)
            return (null, null, null, "Данные устарели или нет времени замера");
        if (!root.TryGetProperty("psutil", out var stats) || stats.ValueKind != JsonValueKind.Object)
            return (null, null, null, "Нет показателей");
        double? Read(string key) => stats.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n is >= 0 and <= 100 ? n : null;
        return (Read("cpu"), Read("gpu_usage"), Read("memory"), "PerformanceMonitor · локально");
    }

    // Дополнительные показатели источника: видеопамять (%) и сеть (КБ/с).
    internal static (double? Vram, double? Down, double? Up) ParseMonitorExtra(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("psutil", out var stats) || stats.ValueKind != JsonValueKind.Object)
            return (null, null, null);
        double? Read(string key) => stats.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) && n >= 0 ? n : null;
        return (Read("vram_usage") is { } vram && vram <= 100 ? vram : null, Read("download_speed"), Read("upload_speed"));
    }

    private async Task PollMonitorAsync()
    {
        using var token = new CancellationTokenSource();
        _monitorPolling = token;
        try
        {
            var json = await MonitorHttp.GetStringAsync("http://127.0.0.1:5000/performance", token.Token);
            if (!token.IsCancellationRequested)
            {
                var main = ParseMonitor(json, DateTimeOffset.UtcNow);
                // свежесть у всего снимка одна: протухший JSON не отдаёт VRAM/сеть в кольцо
                var extra = main.Status == "PerformanceMonitor · локально" ? ParseMonitorExtra(json) : (null, null, null);
                _statsVram = extra.Vram; _statsDown = extra.Down; _statsUp = extra.Up;
                ShowMonitorData(main);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested) ShowMonitorData((null, null, null, "PerformanceMonitor недоступен"));
        }
        finally { _monitorPolling = null; }
    }

    private void ShowMonitorData((double? Cpu, double? Gpu, double? Ram, string Status) data)
    {
        static string Percent(double? value) => value is { } number ? $"{number:0}%" : "—";
        var text = $"CPU  {Percent(data.Cpu)}   GPU  {Percent(data.Gpu)}   RAM  {Percent(data.Ram)}";
        MonitorWallpaperReadout.Text = $"{text}\n{data.Status}";
        MonitorGpuValue.Text = Percent(data.Gpu);
        MonitorCpuValue.Text = Percent(data.Cpu);
        MonitorCpuValue.Foreground = new Media.SolidColorBrush(LoadColor(data.Cpu is { } cpu ? (int)cpu : -1, _windowsLight));
        MonitorGpuValue.Foreground = new Media.SolidColorBrush(LoadColor(data.Gpu is { } gpu ? (int)gpu : -1, _windowsLight));
        MonitorVramValue.Foreground = new Media.SolidColorBrush(LoadColor(_statsVram is { } vramColor ? (int)vramColor : -1, _windowsLight));
        MonitorSourceStatus.Text = data.Status;
        // карточка превью: VRAM и сеть — те же живые значения, что уходят в таскбар
        MonitorVramValue.Text = _statsVram is { } vram ? Percent(vram) : "—";
        MonitorDownValue.Text = _statsDown is { } down ? $"{FormatRate(down)}" : "—";
        MonitorUpValue.Text = _statsUp is { } up ? $"{FormatRate(up)}" : "—";
        _statsCpu = data.Cpu; _statsGpu = data.Gpu; _statsRam = data.Ram;
        WriteStats();
        PushStatsToTaskbar();
        var selected = _saved.MonitorMetric switch { "CPU" => data.Cpu, "GPU" => data.Gpu, _ => data.Ram };
        UpdateMonitorIcon(selected, Percent(selected));
        UpdateMonitorPreview();
    }

    // Скорость сети в единицах нативной карточки: КБ/с до 1 МБ/с, выше — МБ/с с запятой.
    private static string FormatRate(double kbps) => kbps >= 1000
        ? $"{(kbps / 1000).ToString("F1", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))} МБ/с"
        : $"{kbps:0} КБ/с";

    // Живое превью: дуги колец = выбранный показатель, тинт карточки = слайдер прозрачности.
    private void UpdateMonitorPreview()
    {
        if (MonitorPreviewCard is null || !_monitorReady) return;
        var draft = MonitorDraft;
        var selected = draft.MonitorMetric switch { "CPU" => _statsCpu, "GPU" => _statsGpu, _ => _statsRam };
        var pct = Math.Clamp(selected ?? 0, 0, 100) / 100.0;
        UpdateMonitorPreviewVisual(draft, pct);
    }

    private bool? _monitorPreviewLight;

    private void ApplyMonitorPreviewPalette()
    {
        var light = _windowsLight;
        if (_monitorPreviewLight == light) return;
        _monitorPreviewLight = light;
        Set("MonitorInk", light ? "#000000" : "#FFFFFF");
        Set("MonitorMuted", light ? "#9E1F1F1F" : "#9EFFFFFF");
        Set("MonitorOutline", light ? "#14000000" : "#1FFFFFFF");
        Set("MonitorRule", light ? "#20000000" : "#14FFFFFF");
        Set("MonitorCardTrack", light ? "#1F000000" : "#29FFFFFF");
        Set("MonitorTrayTrack", light ? "#47000000" : "#38FFFFFF");

        void Set(string key, string color) => MonitorStageRoot.Resources[key] =
            new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(color));
    }

    private static Media.Color LoadColor(int value, bool light)
    {
        bool red = value >= 85;
        bool yellow = value >= 65 && !red;
        if (light)
            return red ? Media.Color.FromRgb(185, 28, 28) : yellow ? Media.Color.FromRgb(161, 98, 7) : Media.Color.FromRgb(21, 128, 61);
        return red ? Media.Color.FromRgb(248, 113, 113) : yellow ? Media.Color.FromRgb(250, 204, 21) : Media.Color.FromRgb(74, 222, 128);
    }

    // Дуга кольца: явная геометрия (как GDI-натив: старт 110°, по часовой, зазор 40° внизу) — без dash-эвристики.
    private static System.Windows.Point CirclePoint(double cx, double cy, double r, double deg)
    {
        var rad = deg * Math.PI / 180.0;
        return new System.Windows.Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    private static string ArcGeometry(double cx, double cy, double r, double sweepDeg)
    {
        const double StartDeg = 110.0;   // нижний-левый край зазора (как TrackStart в нативе)
        const double FullSweep = 320.0;  // 360 - зазор 40°
        var sweep = Math.Clamp(sweepDeg, 0.1, FullSweep);
        var a = CirclePoint(cx, cy, r, StartDeg);
        var b = CirclePoint(cx, cy, r, StartDeg + sweep);
        var large = sweep > 180 ? 1 : 0;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"M {a.X:F2} {a.Y:F2} A {r:F2} {r:F2} 0 {large} 1 {b.X:F2} {b.Y:F2}");
    }

    private static void SetRing(System.Windows.Shapes.Path arc, System.Windows.Controls.TextBlock value, double pct, double radius, double center)
    {
        var fraction = Math.Clamp(pct, 0, 1);
        if (fraction <= 0)
        {
            arc.Data = null;
            value.Text = "0";
            return;
        }
        var cx = center;
        var cy = center;
        arc.Data = System.Windows.Media.Geometry.Parse(ArcGeometry(cx, cy, radius, fraction * 320.0));
        value.Text = $"{Math.Round(fraction * 100):0}";
    }

    // Показ значка-тумблера теперь управляет статами прямо в XAML панели задач.
    private long _statsRetryAfterTicks; // Interlocked: пишется из Task.Run, читается с UI
    private int _statsPushBusy;

    private void PushStatsToTaskbar()
    {
        // Резидентная схема Windhawk-типа: инъекция один раз в СВЕЖИЙ explorer;
        // инжектор сам отказывается, если в процессе уже есть любой наш модуль.
        // Значения приложение пишет в Stats-MMF на каждом опросе, обновляет текст
        // поток внутри explorer — командный канал только на вкл/выкл.
        if (!_monitorRuntime) return;
        if (_saved.MonitorIconEnabled)
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _statsRetryAfterTicks)) return;
            // K-09: explorer мог перезапуститься — командный канал умер, флаги врут.
            if (_statsInjected && !KikiTb.CommandChannelAlive())
            {
                _statsInjected = false;
                _statsHostInjected = false;
            }
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _statsRetryAfterTicks)) return;
            if (Interlocked.Exchange(ref _statsPushBusy, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try {
                if (!_statsInjected)
                {
                    if (!_statsHostInjected)
                    {
                        var dll = KikiTb.FindFile("KikiTbSvc.dll");
                        var injector = KikiTb.FindFile("KikiTbInject.exe");
                        if (dll is null || injector is null) { Interlocked.Exchange(ref _statsRetryAfterTicks, DateTime.UtcNow.AddMinutes(1).Ticks); return; }
                        var ok = await Task.Run(() => KikiTb.Inject(injector, dll));
                        if (!ok) { Interlocked.Exchange(ref _statsRetryAfterTicks, DateTime.UtcNow.AddMinutes(1).Ticks); return; }
                        _statsHostInjected = true;
                        await Task.Delay(400);
                    }
                    var applied = await Task.Run(() => KikiTb.SendStats(true, (int)(_statsCpu ?? 0), (int)(_statsRam ?? 0), (int)(_statsGpu ?? 0)));
                    if (!applied.ok) {
                        // K-09: канал умер между проверкой и командой — сброс на переинъекцию.
                        if (applied.result == unchecked((int)0x80070002)) _statsHostInjected = false;
                        // Молчаливый провал выглядел как «кнопка ничего не делает»: показывать причину.
                        MonitorSettingsStatus.Text = applied.result == unchecked((int)0x80070015)
                            ? "KikiMon: рамка трея в explorer ещё не готова, повторяю…"
                            : $"KikiMon: панель не приняла кольцо (0x{applied.result:X8}), повторяю…";
                        Interlocked.Exchange(ref _statsRetryAfterTicks, DateTime.UtcNow.AddSeconds(5).Ticks);
                        return;
                    }
                    _statsInjected = true;
                }
                }
                finally { Interlocked.Exchange(ref _statsPushBusy, 0); }
            });
        }
        else if (_statsInjected)
        {
            _statsInjected = false;
            _ = Task.Run(() => KikiTb.SendStats(false, 0, 0, 0));
        }
    }



    private void UpdateMonitorIcon(double? value, string label)
    {
        var key = (_saved.MonitorMetric, label, value is null ? 0 : value >= 85 ? 3 : value >= 65 ? 2 : 1);
        if (key == _monitorIconKey) return;
        // 64×64: центр (32,32), кольцо R=26, зазор 40° строго вниз; на 32px даунскейл сам GDI/трей.
        const float Size = 64f, PenWidth = 7.2f, GapDeg = 40f;
        const float TrackStart = 110f, TrackSweep = 360f - GapDeg;
        using var bitmap = new Drawing.Bitmap((int)Size, (int)Size);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        var accentColor = value is null ? Drawing.Color.Silver : value >= 85 ? Drawing.Color.Tomato : value >= 65 ? Drawing.Color.Gold : Drawing.Color.MediumSeaGreen;
        using var track = new Drawing.Pen(Drawing.Color.FromArgb(64, 64, 64), PenWidth);
        using var rest = new Drawing.Pen(Drawing.Color.FromArgb(80, accentColor), PenWidth);
        using var arc = new Drawing.Pen(accentColor, PenWidth);
        track.StartCap = track.EndCap = Drawing.Drawing2D.LineCap.Round;
        rest.StartCap = rest.EndCap = Drawing.Drawing2D.LineCap.Round;
        arc.StartCap = arc.EndCap = Drawing.Drawing2D.LineCap.Round;
        var ringRect = new Drawing.RectangleF(PenWidth / 2f, PenWidth / 2f, Size - PenWidth, Size - PenWidth);
        graphics.FillEllipse(Drawing.Brushes.Black, 2, 2, Size - 4, Size - 4);
        graphics.DrawArc(track, ringRect, TrackStart, TrackSweep);
        if (value is > 0)
        {
            var sweep = (float)(value.Value / 100.0 * TrackSweep);
            if (sweep < TrackSweep - 2f) graphics.DrawArc(rest, ringRect, TrackStart + sweep, TrackSweep - sweep);
            graphics.DrawArc(arc, ringRect, TrackStart, sweep);
        }
        using var font = new Drawing.Font("Segoe UI", 22, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        var text = label.TrimEnd('%');
        using var typographic = (Drawing.StringFormat)Drawing.StringFormat.GenericTypographic.Clone();
        var measured = graphics.MeasureString(text, font, Drawing.PointF.Empty, typographic);
        float tx = (Size - measured.Width) / 2f;
        float ty = (Size - measured.Height) / 2f + 1.5f;
        graphics.DrawString(text, font, Drawing.Brushes.White, tx, ty, typographic);
        using (var pixels = new System.IO.MemoryStream())
        {
            bitmap.Save(pixels, Drawing.Imaging.ImageFormat.Png);
            pixels.Position = 0;
            var preview = new System.Windows.Media.Imaging.BitmapImage();
            preview.BeginInit();
            preview.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            preview.StreamSource = pixels;
            preview.EndInit();
            preview.Freeze();
            if (FindName("MonitorIconPreview") is System.Windows.Controls.Image iconPreview) iconPreview.Source = preview;
        }
        _monitorIconKey = key;
    }

    private void CloseMonitorWindows()
    {
        if (_statsInjected)
        {
            _statsInjected = false;
            _ = Task.Run(() => KikiTb.SendStats(false, 0, 0, 0));
        }
        _monitorIconKey = null;
    }

    private void DisposeMonitor()
    {
        _monitorReady = false;
        _monitorTimer.Stop();
        _monitorPolling?.Cancel();
        CloseMonitorWindows();
    }
}
