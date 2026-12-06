using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KikiShell.App.Windows;

/// <summary>ScrollViewer с инерционным сглаживанием колесика (экспоненциальный догон).</summary>
public sealed class SmoothScrollViewer : ScrollViewer
{
    private double _target;
    private bool _animating;

    public SmoothScrollViewer()
    {
        Unloaded += (_, _) => StopChase();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopChase(); };
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled || ScrollableHeight <= 0 || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            StopChase();
            base.OnMouseWheel(e);
            return;
        }
        if (!_animating) _target = VerticalOffset;
        e.Handled = true;
        _target = Math.Clamp(_target - e.Delta * ScrollMouseDelta, 0, ScrollableHeight);
        if (!_animating)
        {
            _animating = true;
            CompositionTarget.Rendering += Chase;
        }
    }

    // Шаг колеса в пикселях прокрутки за тик Delta.
    private const double ScrollMouseDelta = 0.76;

    private void StopChase()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= Chase;
    }

    private void Chase(object? sender, EventArgs e)
    {
        if (!IsVisible || !IsLoaded) { StopChase(); return; }
        _target = Math.Clamp(_target, 0, ScrollableHeight);
        var current = VerticalOffset;
        var next = current + (_target - current) * 0.18;
        if (Math.Abs(_target - next) < 0.5)
        {
            next = _target;
            StopChase();
        }
        ScrollToVerticalOffset(next);
    }
}
