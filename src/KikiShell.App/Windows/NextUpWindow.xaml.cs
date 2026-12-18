using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using KikiShell.App.Services;

namespace KikiShell.App.Windows;

/// <summary>Compact "now playing" popup shown briefly when the track changes.</summary>
public partial class NextUpWindow : System.Windows.Window
{
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(2.8) };
    private readonly FlyoutMotion _motion;

    public NextUpWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        _motion = new(this, Slide, Card, Position);
        Closed += (_, _) => _autoHide.Stop();
        _autoHide.Tick += (_, _) => HideFlyout();
        MouseMove += (_, _) => { _autoHide.Stop(); _autoHide.Start(); };
        MouseLeave += (_, _) => { _autoHide.Stop(); _autoHide.Start(); };
    }

    internal void ShowTrack(MediaSnapshot snapshot)
    {
        TrackTitle.Text = string.IsNullOrEmpty(snapshot.Title) ? "Без названия" : snapshot.Title;
        TrackArtist.Text = string.IsNullOrEmpty(snapshot.Artist) ? "—" : snapshot.Artist;
        if (snapshot.Cover is { } cover)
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
        Services.FlyoutHost.ApplyAppearance(this, Card);
        _motion.Show();
        _autoHide.Stop();
        _autoHide.Start();
    }

    private void Position()
    {
        var work = FlyoutWindowStyle.WorkAreaNearCursor();
        Left = work.Left + (work.Width - ActualWidth) / 2; // по центру над таскбаром
        Top = work.Bottom - ActualHeight - 84;
    }

    public void HideFlyout()
    {
        _autoHide.Stop();
        _motion.Hide();
    }
}
