using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using MediaColor = System.Windows.Media.Color;
using MediaImage = System.Windows.Controls.Image;
using MediaBrushes = System.Windows.Media.Brushes;
using KikiShell.App.Services;

namespace KikiShell.App.Windows;

/// <summary>Список приложений: отдельная карточка над мастер-строкой, как в моке.</summary>
public partial class MixerWindow : MicaWPF.Controls.MicaWindow
{
    /// <summary>true — курсор на списке (родитель держит авто-скрытие).</summary>
    public event Action<bool>? HoverChanged;

    public bool HasSessions => _rows.Count > 0;

    /// <summary>Открыт и не находится в закрывающем fade.</summary>
    public bool IsOpen => IsVisible && !_closingFade;
    private int _visibilityGeneration;

    private readonly Dictionary<string, (Border Row, FrameworkElement Icon, Slider Slider, TextBlock Percent)> _rows = new();
    private bool _updatingUi;
    private bool _dragging;
    private bool _closingFade;

    private static readonly Dictionary<string, ImageSource> _iconCache = new();

    public MixerWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        CustomWindowChrome.CaptionHeight = 0;
        CustomWindowChrome.UseAeroCaptionButtons = false;
        CustomWindowChrome.GlassFrameThickness = new Thickness(0);
        VolumeService.Instance.Updated += OnUpdated;
        Closed += (_, _) => VolumeService.Instance.Updated -= OnUpdated;
        MouseEnter += (_, _) => HoverChanged?.Invoke(true);
        MouseLeave += (_, _) => HoverChanged?.Invoke(false);
        MouseMove += (_, _) => HoverChanged?.Invoke(true);
        SizeChanged += (_, _) => { if (IsVisible) PositionAbove(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) _dragging = false; };
        UpdateContent(VolumeService.Instance.Snapshot(refreshSessions: false));
    }

    internal void UpdateContent(VolumeSnapshot? snapshot)
    {
        _updatingUi = true;
        try { if (snapshot is { } snap) FillSessions(snap.Sessions); }
        finally { _updatingUi = false; }
    }

    public void ShowAbove(Window master)
    {
        ++_visibilityGeneration;
        BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        BorderCard.BeginAnimation(OpacityProperty, null);
        _closingFade = false;
        BorderCard.Opacity = 1;
        _master = master;
        Left = master.Left;
        Top = master.Top - ActualHeight - 8;
        FlyoutHost.ApplyAppearance(this, BorderCard);
        Slide.Y = 0;
        BorderCard.Opacity = 1;
        Show();
        UpdateLayout();
        Top = master.Top - ActualHeight - 8;
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        var rise = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        BorderCard.BeginAnimation(OpacityProperty, fade);
        Slide.BeginAnimation(TranslateTransform.YProperty, rise);
    }

    public new void Hide()
    {
        if (_closingFade) return;
        var generation = ++_visibilityGeneration;
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || !IsVisible)
        {
            BeginAnimation(OpacityProperty, null);
            BorderCard.BeginAnimation(OpacityProperty, null);
            base.Hide();
            BorderCard.Opacity = 1;
            _closingFade = false;
            return;
        }
        _closingFade = true;
        var fade = new DoubleAnimation(BorderCard.Opacity, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (generation != _visibilityGeneration) return;
            base.Hide();
            BorderCard.Opacity = 1;
            _closingFade = false;
        };
        BorderCard.BeginAnimation(OpacityProperty, fade);
    }

    private Window? _master;

    private void PositionAbove()
    {
        if (_master is { } master) Top = master.Top - ActualHeight - 8;
    }

    private void OnUpdated(VolumeSnapshot snapshot)
    {
        if (IsOpen && !_dragging) UpdateContent(snapshot);
    }

    private void FillSessions(IReadOnlyList<SessionVolume> sessions)
    {
        var ids = sessions.Select(session => session.Id).ToHashSet();
        foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            SessionsPanel.Children.Remove(_rows[id].Row);
            _rows.Remove(id);
        }
        var animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast && IsVisible;
        foreach (var session in sessions)
        {
            if (_rows.TryGetValue(session.Id, out var existing))
            {
                existing.Slider.ToolTip = session.Name;
                existing.Icon.Opacity = session.Muted ? 0.55 : 1;
                if (!IsAdjusting(existing.Slider)) existing.Slider.Value = session.Volume;
                existing.Percent.Text = FormatPercent(existing.Slider.Value);
                continue;
            }

            var slot = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(MediaColor.FromArgb(26, 255, 255, 255)),
                Child = CenterIcon(session),
            };
            slot.ToolTip = session.Name;
            slot.Opacity = session.Muted ? 0.55 : 1;
            Grid.SetColumn(slot, 0);

            var slider = new Slider
            {
                Style = (Style)FindResource("VolSlider"),
                Minimum = 0, Maximum = 1, Value = session.Volume,
                IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 8, 0),
                Tag = session.Id,
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, $"Громкость: {session.Name}");
            WatchDrag(slider);
            slider.ValueChanged += SessionVolumeChanged;
            Grid.SetColumn(slider, 1);

            var percent = new TextBlock
            {
                Text = FormatPercent(session.Volume),
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("Secondary"),
                Width = 40, TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            };
            Grid.SetColumn(percent, 2);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(slot);
            row.Children.Add(slider);
            row.Children.Add(percent);

            var capsule = new Border
            {
                Height = 42, Margin = new Thickness(0, 0, 0, 5), CornerRadius = new CornerRadius(21),
                BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(MediaColor.FromArgb(46, 255, 255, 255)),
                Background = new LinearGradientBrush(MediaColor.FromArgb(20, 255, 255, 255), MediaColor.FromArgb(5, 255, 255, 255), 105),
                Child = row,
            };
            if (animate)
            {
                capsule.Opacity = 1;
                var slide = new TranslateTransform(0, 0);
                capsule.RenderTransform = slide;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                var rise = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                capsule.BeginAnimation(OpacityProperty, fade);
                slide.BeginAnimation(TranslateTransform.YProperty, rise);
            }
            SessionsPanel.Children.Add(capsule);
            _rows.Add(session.Id, (capsule, slot, slider, percent));
        }
        SessionsScroll.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WatchDrag(Slider slider)
    {
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true), true);
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _dragging = false;
            // свежий замер с воркера: кэш мог быть снят до того, как drag доехал до CoreAudio — иначе отскок
            UpdateContent(VolumeService.Instance.SnapshotLive()
                ?? VolumeService.Instance.Snapshot(refreshSessions: false));
        }), true);
    }

    private static bool IsAdjusting(Slider slider) => Mouse.Captured is Thumb thumb && slider.IsAncestorOf(thumb);

    private static string FormatPercent(double level) => $"{Math.Round(level * 100)}%";

    private void SessionVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi) return;
        if (sender is Slider { Tag: string id })
        {
            if (_rows.TryGetValue(id, out var row)) row.Percent.Text = FormatPercent(e.NewValue);
            VolumeService.Instance.SetSession(id, e.NewValue);
        }
    }

    private static FrameworkElement CenterIcon(SessionVolume session)
    {
        var icon = CreateSessionIcon(session);
        icon.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        icon.VerticalAlignment = System.Windows.VerticalAlignment.Center;
        return icon;
    }

    private static FrameworkElement CreateSessionIcon(SessionVolume session)
    {
        if (session.ProcessId > 0)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(session.ProcessId);
                if (process.MainModule?.FileName is { } file)
                {
                        if (!_iconCache.TryGetValue(file, out var image))
                        {
                            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
                            if (icon is not null)
                            {
                                image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,
                                    Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(48, 48));
                                ((BitmapSource)image).Freeze();
                                _iconCache[file] = image; // null не кэшируем: следующая строка может достать иконку
                            }
                        }
                    if (image is not null)
                        return new MediaImage { Source = image, Width = 20, Height = 20, Stretch = Stretch.Uniform };
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        }
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,1H17V12H1Z M5,16H13 M9,12V16"), Stroke = MediaBrushes.White,
            StrokeThickness = 1.4, Width = 20, Height = 20, Stretch = Stretch.Uniform,
        };
    }
}
