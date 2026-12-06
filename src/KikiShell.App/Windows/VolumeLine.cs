using Pen = System.Windows.Media.Pen;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KikiShell.App.Windows;

public sealed class VolumeLine : FrameworkElement
{
    private Slider? _slider;
    public static readonly DependencyProperty AppearanceProperty = DependencyProperty.Register(nameof(Appearance),
        typeof(VolumeSliderAppearance), typeof(VolumeLine), new FrameworkPropertyMetadata(VolumeSliderAppearance.M3,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public VolumeSliderAppearance Appearance
    {
        get => (VolumeSliderAppearance)GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    private double _phase;
    private TimeSpan? _lastFrame;
    private bool _rendering;
    private static readonly DependencyProperty WaveProperty = DependencyProperty.Register("Wave", typeof(double),
        typeof(VolumeLine), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Pen Active = CreatePen(Brushes.White);
    private static readonly Pen Inactive = CreatePen(Brushes.Gray);

    public VolumeLine()
    {
        _pulse.Tick += (_, _) => { _pulse.Stop(); SetWave(0, true); };
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => { if (!IsVisible) SetWave(0, false); };
    }

    private static Pen CreatePen(Brush brush)
    {
        var pen = new Pen(brush, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private bool _dragging;

    private void Attach()
    {
        if (_slider is not null || TemplatedParent is not Slider slider) return;
        _slider = slider;
        slider.ValueChanged += ValueChanged;
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(DragStarted));
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(DragCompleted));
        InvalidateVisual();
    }

    private void Detach()
    {
        _pulse.Stop();
        if (_slider is { } slider)
        {
            slider.ValueChanged -= ValueChanged;
            slider.RemoveHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(DragStarted));
            slider.RemoveHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(DragCompleted));
            _slider = null;
        }
        SetWave(0, false);
    }

    private void ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        InvalidateVisual();
        if (_dragging || _slider is null || SystemParameters.HighContrast) return;
        // Внешнее изменение (клавиши громкости, другое приложение): короткая волна, затухает в покое.
        if (!IsVisible) return;
        SetWave(1, true);
        _pulse.Stop();
        _pulse.Start();
    }

    private void DragStarted(object sender, DragStartedEventArgs e)
    {
        _dragging = true;
        _pulse.Stop();
        SetWave(1, true);
    }

    private void DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragging = false;
        SetWave(0, true);
    }

    private void SetWave(double target, bool animate)
    {
        var from = (double)GetValue(WaveProperty);
        BeginAnimation(WaveProperty, null);
        SetValue(WaveProperty, target);
        if (!animate || SystemParameters.HighContrast || !IsVisible)
        {
            StopPhase();
            return;
        }
        if (!_rendering)
        {
            _rendering = true;
            CompositionTarget.Rendering += RenderPhase;
        }
        var animation = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(target > 0 ? 160 : 280))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
        if (target == 0) animation.Completed += (_, _) => StopPhase();
        BeginAnimation(WaveProperty, animation);
    }

    private void RenderPhase(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame) return;
        if (_lastFrame is { } previous)
            _phase = (_phase + Math.Clamp((frame.RenderingTime - previous).TotalSeconds, 0, .04) * Math.Tau * .65) % Math.Tau;
        _lastFrame = frame.RenderingTime;
        InvalidateVisual();
    }

    private void StopPhase()
    {
        if (_rendering) CompositionTarget.Rendering -= RenderPhase;
        _rendering = false;
        _lastFrame = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_slider is null || ActualWidth <= 24) return;
        const double start = 12;
        var right = ActualWidth - start;
        var value = Math.Clamp(_slider.Value, 0, 1);
        var end = start + (right - start) * value;
        var y = ActualHeight / 2;
        var reaction = (double)GetValue(WaveProperty);
        if (Appearance == VolumeSliderAppearance.Ribbon)
        {
            var h = 18 + reaction * 3.5;
            dc.DrawRoundedRectangle(Brushes.DimGray, null, new Rect(start, y - 9, right - start, 18), 9, 9);
            if (end > start)
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(start, y - h / 2, end - start, h), h / 2, h / 2);
            return;
        }
        if (Appearance == VolumeSliderAppearance.Teeth)
        {
            var baseline = y + 10;
            dc.DrawLine(Inactive, new Point(start, baseline + 4), new Point(right, baseline + 4));
            var count = Math.Max(1, (int)((right - start) / 8));
            for (var i = 0; i <= count; i++)
            {
                var x = start + (right - start) * i / count;
                var h = 4 + 9.0 * i / count + 5 * reaction * Math.Max(0, 1 - Math.Abs(x - end) / 24);
                dc.DrawRoundedRectangle(x <= end && value > 0 ? Brushes.White : Brushes.Gray, null,
                    new Rect(x - 1.4, baseline - h, 2.8, h), 1.4, 1.4);
            }
            var marker = new StreamGeometry();
            using (var g = marker.Open())
            {
                g.BeginFigure(new Point(end - 5, y - 17), true, true);
                g.LineTo(new Point(end + 5, y - 17), true, false);
                g.LineTo(new Point(end, y - 10), true, false);
            }
            marker.Freeze();
            dc.DrawGeometry(Brushes.White, null, marker);
            return;
        }
        if (end + 8 < right)
        {
            dc.DrawLine(Inactive, new Point(end + 8, y), new Point(right, y));
            dc.DrawEllipse(Brushes.White, null, new Point(right, y), 2, 2);
        }
        if (end <= start) return;
        var amplitude = (double)GetValue(WaveProperty) * (1.5 + 3.5 * value);
        if (amplitude < .001)
        {
            dc.DrawLine(Active, new Point(start, y), new Point(end, y));
            return;
        }
        var path = new StreamGeometry();
        using (var context = path.Open())
        {
            context.BeginFigure(new Point(start, y), false, false);
            for (var x = start + 1.25; x < end; x += 1.25)
            {
                var taper = Math.Min(1, Math.Min(x - start, end - x) / 8);
                context.LineTo(new Point(x, y + amplitude * taper * Math.Sin((x - start) / 40 * Math.Tau - _phase)), true, true);
            }
            context.LineTo(new Point(end, y), true, true);
        }
        dc.DrawGeometry(null, Active, path);
    }
}
