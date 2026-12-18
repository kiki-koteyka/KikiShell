using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using KikiShell.App.Services;

namespace KikiShell.App.Windows;

/// <summary>Now-playing flyout above the tray. Opens on media keys and track change.</summary>
public partial class MediaFlyoutWindow : System.Windows.Window
{
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly FlyoutMotion _motion;

    public MediaFlyoutWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        _motion = new(this, Slide, Card, Position);
        Closed += (_, _) => _autoHide.Stop();
        _autoHide.Tick += (_, _) => HideFlyout();
        MouseMove += (_, _) => { _autoHide.Stop(); _autoHide.Start(); };
        MouseLeave += (_, _) => RestartAutoHide();
        MediaService.Instance.Updated += OnUpdated;
        Closed += (_, _) => MediaService.Instance.Updated -= OnUpdated;
        UpdateContent(MediaService.Instance.Last);
    }

    public async void ShowFlyout()
    {
        try { await MediaService.Instance.RefreshAsync(); } catch { }
        UpdateContent(MediaService.Instance.Last);
        Services.FlyoutHost.ApplyAppearance(this, Card);
        _motion.Show();
        _autoHide.Stop();
        _autoHide.Start();
    }

    public void HideFlyout()
    {
        _autoHide.Stop();
        _motion.Hide();
    }

    private void RestartAutoHide()
    {
        _autoHide.Stop();
        _autoHide.Start();
    }

    private void Position()
    {
        var work = FlyoutWindowStyle.WorkAreaNearCursor();
        // По центру над таскбаром активного экрана — как нативная громкость Win11.
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 12;
    }

    private void OnUpdated(MediaSnapshot? snapshot)
    {
        if (IsVisible) UpdateContent(snapshot);
    }

    private void UpdateContent(MediaSnapshot? snapshot)
    {
        var active = snapshot is not null && !string.IsNullOrEmpty(snapshot.Title);
        if (active && snapshot is { } snap)
        {
            TrackTitle.Text = string.IsNullOrEmpty(snap.Title) ? "Без названия" : snap.Title;
            TrackArtist.Text = string.IsNullOrEmpty(snap.Artist) ? "—" : snap.Artist;
            if (snap.Cover is { } cover)
            {
                Cover.Source = cover;
                Cover.Visibility = Visibility.Visible;
                CoverBorder.Background = System.Windows.Media.Brushes.Transparent;
            }
            else
            {
                Cover.Source = null;
                Cover.Visibility = Visibility.Collapsed;
                CoverBorder.Background = (System.Windows.Media.Brush)FindResource("Raised");
            }
            PlayPauseIcon.Data = Geometry.Parse(snap.IsPlaying
                ? "M4,2H7.4V16H4Z M10.6,2H14V16H10.6Z"
                : "M4.5,2L14.5,9L4.5,16Z");
            System.Windows.Automation.AutomationProperties.SetName(PlayPauseButton, snap.IsPlaying ? "Пауза" : "Воспроизведение");
            ShuffleIcon.Opacity = snap.Shuffle ? 1 : 0.4;
            RepeatIcon.Opacity = snap.Repeat == RepeatMode.Off ? 0.4 : 1;
            RepeatOne.Visibility = snap.Repeat == RepeatMode.Track ? Visibility.Visible : Visibility.Collapsed;
            var fraction = snap.Duration > TimeSpan.Zero ? snap.Position / snap.Duration : 0;
            ProgressFill.Width = Math.Clamp(fraction, 0, 1) * Math.Max(0, Card.ActualWidth - 36);
            PositionText.Text = FormatTime(snap.Position);
            DurationText.Text = FormatTime(snap.Duration);
        }
        else
        {
            TrackTitle.Text = "Нет активного воспроизведения";
            TrackArtist.Text = "KikiShell медиа";
            Cover.Source = null;
            Cover.Visibility = Visibility.Collapsed;
            PlayPauseIcon.Data = Geometry.Parse("M4.5,2L14.5,9L4.5,16Z");
            ProgressFill.Width = 0;
            PositionText.Text = "0:00";
            DurationText.Text = "0:00";
            ShuffleIcon.Opacity = 0.4;
            RepeatIcon.Opacity = 0.4;
            RepeatOne.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time <= TimeSpan.Zero) return "0:00";
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }

    private async void PlayPauseClicked(object sender, RoutedEventArgs e) => await MediaService.Instance.TogglePlayPauseAsync();
    private async void NextClicked(object sender, RoutedEventArgs e) => await MediaService.Instance.NextAsync();
    private async void PrevClicked(object sender, RoutedEventArgs e) => await MediaService.Instance.PreviousAsync();
    private async void ShuffleClicked(object sender, RoutedEventArgs e) => await MediaService.Instance.ToggleShuffleAsync();
    private async void RepeatClicked(object sender, RoutedEventArgs e) => await MediaService.Instance.CycleRepeatAsync();
}
