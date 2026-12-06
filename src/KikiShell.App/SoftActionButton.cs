using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KikiShell.App;

public sealed class SoftActionButton : System.Windows.Controls.Button
{
    private static readonly CubicEase EaseOut = CreateEase();
    private ScaleTransform? _scale;
    private TranslateTransform? _offset;

    public override void OnApplyTemplate()
    {
        StopMotion();
        base.OnApplyTemplate();
        _scale = null;
        _offset = null;
        if (GetTemplateChild("MotionFace") is not FrameworkElement face) return;
        var transforms = new TransformGroup();
        _scale = new ScaleTransform();
        _offset = new TranslateTransform();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_offset);
        face.RenderTransform = transforms;
    }

    public void ShowPress() => BeginPressMotion();

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        if ((bool)e.NewValue) BeginPressMotion();
        else BeginReleaseMotion();
    }

    protected override void OnClick()
    {
        // Enter и доступное Invoke вызывают Click без состояния IsPressed.
        if (CanAnimate && !IsPressed)
        {
            BeginPressMotion();
            Dispatcher.BeginInvoke(BeginReleaseMotion, DispatcherPriority.ContextIdle);
        }
        base.OnClick();
    }

    public void StopMotion()
    {
        _scale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _offset?.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private bool CanAnimate => _scale is not null && _offset is not null
        && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal void BeginPressMotion()
    {
        if (!CanAnimate) { StopMotion(); return; }
        Move(_scale!, ScaleTransform.ScaleXProperty, .97, 65, FillBehavior.HoldEnd);
        Move(_scale!, ScaleTransform.ScaleYProperty, .97, 65, FillBehavior.HoldEnd);
        Move(_offset!, TranslateTransform.YProperty, 1, 65, FillBehavior.HoldEnd);
    }

    private void BeginReleaseMotion()
    {
        if (!CanAnimate) { StopMotion(); return; }
        Move(_scale!, ScaleTransform.ScaleXProperty, 1, 160, FillBehavior.Stop);
        Move(_scale!, ScaleTransform.ScaleYProperty, 1, 160, FillBehavior.Stop);
        Move(_offset!, TranslateTransform.YProperty, 0, 160, FillBehavior.Stop);
    }

    private static void Move(Animatable target, DependencyProperty property, double value, int duration, FillBehavior fill) =>
        target.BeginAnimation(property, new DoubleAnimation((double)target.GetValue(property), value, TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = EaseOut,
            FillBehavior = fill,
        });

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
