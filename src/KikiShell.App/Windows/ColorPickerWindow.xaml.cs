using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace KikiShell.App.Windows;

public partial class ColorPickerWindow : Window
{
    private double _s, _v;
    private bool _ready, _sync;
    public string SelectedHex { get; private set; }

    internal ColorPickerWindow(Window owner, string heading, string initial)
    {
        Owner = owner;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/KikiShell.App;component/GraphiteStyles.xaml") });
        foreach (var key in new[] { "Canvas", "Panel", "Raised", "Surface3", "Ink", "TextSecondary", "Muted", "Line", "Divider", "Accent", "AccentInk", "RadiusSmall", "RadiusControl", "RadiusPreview", "RadiusCard", "CloseHover" })
            if (owner.TryFindResource(key) is { } value) Resources[key] = value;
        SelectedHex = initial;
        InitializeComponent();
        Heading.Text = Title = heading;
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(initial);
        OldSample.Background = new SolidColorBrush(color);
        _ready = true;
        FromColor(color);
        RefreshColor(writeHex: true);
    }

    private void FromColor(Color color)
    {
        var r = color.R / 255d;
        var g = color.G / 255d;
        var b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var d = max - Math.Min(r, Math.Min(g, b));
        var h = d == 0 ? HueSlider.Value : 60 * (max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d);
        _s = max == 0 ? 0 : d / max;
        _v = max;
        _sync = true;
        HueSlider.Value = (h + 360) % 360;
        _sync = false;
    }

    internal static Color Hsv(double h, double s, double v)
    {
        h = h % 360 / 60;
        var c = v * s;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = (int)h switch { 0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x), 3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x) };
        byte Byte(double n) => (byte)Math.Round((n + v - c) * 255);
        return Color.FromRgb(Byte(r), Byte(g), Byte(b));
    }

    private void RefreshColor(bool writeHex, Color? exact = null)
    {
        var color = exact ?? Hsv(HueSlider.Value, _s, _v);
        HueBase.Background = new SolidColorBrush(Hsv(HueSlider.Value, 1, 1));
        NewSample.Background = new SolidColorBrush(color);
        SelectedHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        if (writeHex)
        {
            _sync = true;
            HexBox.Text = SelectedHex;
            _sync = false;
        }
        ConfirmColor.IsEnabled = true;
        PickerError.Text = "";
        PlaceMarker();
    }

    private void PlaceMarker()
    {
        if (!_ready) return;
        System.Windows.Controls.Canvas.SetLeft(PlaneMarker, _s * ColorPlane.ActualWidth - 8);
        System.Windows.Controls.Canvas.SetTop(PlaneMarker, (1 - _v) * ColorPlane.ActualHeight - 8);
    }

    private void PlaneSizeChanged(object sender, SizeChangedEventArgs e) => PlaceMarker();
    private void HueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (_ready && !_sync) RefreshColor(true); }
    private void HexChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_ready || _sync) return;
        if (HexBox.Text.Length != 7 || !TaskbarProfile.IsPreviewColor(HexBox.Text))
        {
            ConfirmColor.IsEnabled = false;
            PickerError.Text = "Формат: #RRGGBB";
            return;
        }
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(HexBox.Text);
        FromColor(color);
        RefreshColor(false, color);
    }
    private void SetPlane(Point p)
    {
        if (ColorPlane.ActualWidth <= 0 || ColorPlane.ActualHeight <= 0) return;
        _s = Math.Clamp(p.X / ColorPlane.ActualWidth, 0, 1);
        _v = Math.Clamp(1 - p.Y / ColorPlane.ActualHeight, 0, 1);
        RefreshColor(true);
    }
    private void PlanePressed(object sender, MouseButtonEventArgs e)
    {
        ColorPlane.Focus();
        ColorPlane.CaptureMouse();
        SetPlane(e.GetPosition(ColorPlane));
        e.Handled = true;
    }
    private void PlaneMoved(object sender, MouseEventArgs e) { if (ColorPlane.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) SetPlane(e.GetPosition(ColorPlane)); }
    private void PlaneReleased(object sender, MouseButtonEventArgs e)
    {
        if (!ColorPlane.IsMouseCaptured) return;
        SetPlane(e.GetPosition(ColorPlane));
        ColorPlane.ReleaseMouseCapture();
    }
    private void PlaneKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: _s -= .01; break;
            case Key.Right: _s += .01; break;
            case Key.Up: _v += .01; break;
            case Key.Down: _v -= .01; break;
            default: return;
        }
        _s = Math.Clamp(_s, 0, 1);
        _v = Math.Clamp(_v, 0, 1);
        RefreshColor(true);
        e.Handled = true;
    }
    private void ConfirmClicked(object sender, RoutedEventArgs e) { if (ConfirmColor.IsEnabled) DialogResult = true; }
}
