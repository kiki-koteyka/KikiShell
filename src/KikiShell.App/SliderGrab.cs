using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KikiShell.App;

/// <summary>
/// Drag слайдера с зажатия ЛЮБОЙ точки дорожки — план Б (beam): полностью ручной
/// захват. RaiseEvent-хак не работает: Thumb не начинает capture по синтетическому
/// событию. Здесь: зажатие вне ручки → значение под курсор (с учётом ширины ручки)
/// → thumb.CaptureMouse() → MouseMove двигает Value → отпускание/release
/// снимает. Поднимаются DragStarted/DragCompleted, чтобы VolumeLine и
/// MixerWindow._dragging продолжали работать. Стили обязаны держать
/// IsMoveToPointEnabled=False (иначе дубль переноса до нас).
/// </summary>
public static class SliderGrab
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SliderGrab), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    // Состояние активного перетаскивания (захват держит Thumb активного слайдера).
    private static Slider? _active;
    private static Thumb? _activeThumb;

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;
        if ((bool)e.NewValue)
        {
            slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                new System.Windows.Input.MouseButtonEventHandler(OnDown), handledEventsToo: true);
            slider.AddHandler(UIElement.PreviewMouseMoveEvent,
                new System.Windows.Input.MouseEventHandler(OnMove), handledEventsToo: true);
            slider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                new System.Windows.Input.MouseButtonEventHandler(OnUp), handledEventsToo: true);
            slider.LostMouseCapture += OnLostCapture;
        }
        else
        {
            slider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, new System.Windows.Input.MouseButtonEventHandler(OnDown));
            slider.RemoveHandler(UIElement.PreviewMouseMoveEvent, new System.Windows.Input.MouseEventHandler(OnMove));
            slider.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, new System.Windows.Input.MouseButtonEventHandler(OnUp));
            slider.LostMouseCapture -= OnLostCapture;
        }
    }

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (_active is not null) return; // уже тащим
        var slider = (Slider)sender;
        if (slider.Template?.FindName("PART_Track", slider) is not Track track || track.Thumb is not { } thumb) return;
        if (thumb.IsMouseOver) return; // обычный захват ручки работает сам

        // Значение под курсор: дорожка минус ручка по краям.
        var point = e.GetPosition(track);
        var value = ValueFromPoint(point, track, thumb, slider);
        if (!double.IsNaN(value)) slider.Value = value;

        // Ручной захват: мышь связана с ручкой, двигаем Value сами.
        _active = slider;
        _activeThumb = thumb;
        if (thumb.CaptureMouse())
        {
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        }
        else
        {
            _active = null;
            _activeThumb = null;
        }
        e.Handled = true;
    }

    private static void OnMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!ReferenceEquals(sender, _active) || _activeThumb is not { } thumb) return;
        if (!thumb.IsMouseCaptured) return;
        if (e.MouseDevice.LeftButton != MouseButtonState.Pressed) return;
        var slider = (Slider)sender;
        if (slider.Template?.FindName("PART_Track", slider) is not Track track) return;
        var point = e.GetPosition(track);
        var value = ValueFromPoint(point, track, thumb, slider);
        if (!double.IsNaN(value)) slider.Value = value;
        e.Handled = true;
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(sender, _active)) return;
        EndDrag();
        e.Handled = true;
    }

    private static void OnLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _active)) EndDrag();
    }

    private static void EndDrag()
    {
        // Атомарный сброс ДО ReleaseMouseCapture: синхронный LostMouseCapture иначе
        // входит в EndDrag повторно и поднимает второй DragCompleted.
        var thumb = _activeThumb;
        _active = null;
        _activeThumb = null;
        if (thumb is { } t)
        {
            try { t.ReleaseMouseCapture(); } catch { }
            t.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        }
    }

    private static double ValueFromPoint(System.Windows.Point point, Track track, Thumb thumb, Slider slider)
    {
        double ratio = slider.Orientation == System.Windows.Controls.Orientation.Vertical
            ? Math.Clamp((track.ActualHeight - point.Y - thumb.ActualHeight / 2) / Math.Max(1, track.ActualHeight - thumb.ActualHeight), 0, 1)
            : Math.Clamp((point.X - thumb.ActualWidth / 2) / Math.Max(1, track.ActualWidth - thumb.ActualWidth), 0, 1);
        return slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }
}
