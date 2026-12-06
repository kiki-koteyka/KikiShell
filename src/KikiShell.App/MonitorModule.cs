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
    private TextBlock? _monitorText;
    private string _monitorSummary = "Ожидание данных…";
    private (string Metric, string Label, int Band)? _monitorIconKey;
    private bool _monitorReady, _monitorRuntime;
    // Позиция кольца — черновик до нажатия «Применить».
    private string _monitorPositionDraft = "AfterNetwork";
    // Статы в таскбаре через CmdStats: кэш последних значений и факт включения.
    private double? _statsCpu, _statsGpu, _statsRam, _statsVram, _statsDown, _statsUp;
    private bool _statsInjected;
    // Отдельный от _injected флаг: сервис уже загружен для статистики (не трогает состояние панели задач).
    private bool _statsHostInjected;

    private void InitMonitor(bool runtime)
    {
        _monitorRuntime = runtime;
        (_saved.MonitorMetric switch { "CPU" => MonitorCpuChoice, "GPU" => MonitorGpuChoice, _ => MonitorRamChoice }).IsChecked = true;
        MonitorIconChoice.IsChecked = _saved.MonitorIconEnabled;
        MonitorWidgetChoice.IsChecked = _saved.MonitorWallpaperWidget;
        MonitorCardBlurChoice.IsChecked = _saved.MonitorCardBlur;
        _monitorPositionDraft = _saved.MonitorTrayPosition;
        MonitorOpacityChoice.Value = _saved.MonitorOpacity;
        DockChoice.IsChecked = _saved.DockAnimation;
        DockMaxScaleChoice.Value = _saved.DockMaxScale / 100.0;
        DockRadiusChoice.Value = _saved.DockEffectRadius;
        _monitorTimer.Tick += (_, _) => { if (_monitorPolling is null) _ = PollMonitorAsync(); };
        _monitorReady = true;
        UpdateMonitorPositionPreview();
        RefreshMonitorSettings();
    }

    private void MonitorVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshMonitorDemand();

    // Черновик настроек из контролов: коммитится только кнопкой «Применить».
    private EditorSettings MonitorDraft => _saved with
    {
        MonitorMetric = MonitorCpuChoice.IsChecked == true ? "CPU" : MonitorGpuChoice.IsChecked == true ? "GPU" : "RAM",
        MonitorIconEnabled = MonitorIconChoice.IsChecked == true,
        MonitorWallpaperWidget = MonitorWidgetChoice.IsChecked == true,
        MonitorOpacity = MonitorOpacityChoice.Value,
        MonitorCardBlur = MonitorCardBlurChoice.IsChecked == true,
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
        MonitorSettingsStatus.Text = MonitorDraft == _saved
            ? string.Empty
            : "Есть несохранённые изменения — нажмите «Применить».";
    }

    private void MonitorPositionSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button b || b.Tag is not string pos) return;
        if (!_monitorReady || !_loadedSavedProfile) return;
        _monitorPositionDraft = pos;
        UpdateMonitorPositionPreview();
        MonitorDraftChanged(null, new RoutedEventArgs());
    }

    private void UpdateMonitorPositionPreview()
    {
        (string slot, string ring)[] items =
        {
            ("MonitorSlotBeforeLanguage", "MonitorRingBeforeLanguage"),
            ("MonitorSlotAfterNetwork", "MonitorRingAfterNetwork"),
            ("MonitorSlotBeforeClock", "MonitorRingBeforeClock"),
            ("MonitorSlotEnd", "MonitorRingEnd"),
        };
        foreach (var (slotName, ringName) in items)
        {
            if (FindName(slotName) is not System.Windows.Controls.Button button) continue;
            var selected = button.Tag as string == _monitorPositionDraft;
            button.BorderBrush = selected ? (Media.Brush)FindResource("Accent") : (Media.Brush)FindResource("Divider");
            if (FindName(ringName) is System.Windows.Shapes.Ellipse ring)
                ring.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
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
            metric, _saved.MonitorCardBlur ? 1 : 0, (int)Math.Round(_saved.MonitorOpacity * 100), _saved.MonitorTrayPositionIndex,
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
        var battery = Forms.SystemInformation.PowerStatus;
        var charge = (battery.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) != 0 ||
            battery.BatteryChargeStatus == Forms.BatteryChargeStatus.Unknown || battery.BatteryLifePercent is < 0 or > 1
            ? "—" : Percent(battery.BatteryLifePercent * 100);
        var text = $"CPU  {Percent(data.Cpu)}   GPU  {Percent(data.Gpu)}   RAM  {Percent(data.Ram)}";
        _monitorSummary = $"{text}\nБатарея  {charge}\n{data.Status}";
        MonitorCpuValue.Text = Percent(data.Cpu);
        MonitorGpuValue.Text = Percent(data.Gpu);
        MonitorRamValue.Text = Percent(data.Ram);
        MonitorBatteryValue.Text = charge;
        MonitorSourceStatus.Text = data.Status;
        MonitorWallpaperReadout.Text = $"{text}\n{data.Status}";
        if (_monitorText is not null) _monitorText.Text = _monitorSummary;
        _statsCpu = data.Cpu; _statsGpu = data.Gpu; _statsRam = data.Ram;
        WriteStats();
        PushStatsToTaskbar();
        var selected = _saved.MonitorMetric switch { "CPU" => data.Cpu, "GPU" => data.Gpu, _ => data.Ram };
        UpdateMonitorIcon(selected, Percent(selected));
    }

    // Показ значка-тумблера теперь управляет статами прямо в XAML панели задач.
    private DateTime _statsRetryAfter = DateTime.MinValue;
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
            if (DateTime.UtcNow < _statsRetryAfter) return;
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
                        if (dll is null || injector is null) { _statsRetryAfter = DateTime.UtcNow.AddMinutes(1); return; }
                        var ok = await Task.Run(() => KikiTb.Inject(injector, dll));
                        if (!ok) { _statsRetryAfter = DateTime.UtcNow.AddMinutes(1); return; }
                        _statsHostInjected = true;
                        await Task.Delay(400);
                    }
                    var applied = await Task.Run(() => KikiTb.SendStats(true, (int)(_statsCpu ?? 0), (int)(_statsRam ?? 0), (int)(_statsGpu ?? 0)));
                    if (!applied.ok && applied.result != unchecked((int)0x80070015)) {
                        _statsRetryAfter = DateTime.UtcNow.AddMinutes(1);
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
            MonitorIconPreview.Source = preview;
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
