using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KikiShell.App.Windows;

// Прозрачность анимируем на КАРТОЧКЕ, не на окне: Window.Opacity делает HWND
// layered и отключает ClearType (пиксельный текст на время перехода).
internal sealed class FlyoutMotion(Window window, TranslateTransform slide, FrameworkElement card, Action position)
{
    private bool _hiding;
    private int _generation;

    public void Show()
    {
        if (window.IsVisible && !_hiding) return;
        if (!window.IsVisible)
        {
            card.Opacity = 0;
            slide.Y = 10;
            window.Show();
            window.UpdateLayout();
            position();
        }
        Transition(false);
    }

    public void Hide()
    {
        if (window.IsVisible && !_hiding) Transition(true);
    }

    private void Transition(bool hiding)
    {
        _hiding = hiding;
        var generation = ++_generation;
        var opacity = card.Opacity;
        var y = slide.Y;
        card.BeginAnimation(UIElement.OpacityProperty, null);
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        card.Opacity = hiding ? 0 : 1;
        slide.Y = hiding ? 10 : 0;
        if (SystemParameters.HighContrast)
        {
            if (hiding) window.Hide();
            return;
        }

        DoubleAnimation Animate(double from, double to) => new(from, to, TimeSpan.FromMilliseconds(hiding ? 160 : 220))
        {
            EasingFunction = new CubicEase { EasingMode = hiding ? EasingMode.EaseIn : EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        var fade = Animate(opacity, card.Opacity);
        fade.Completed += (_, _) =>
        {
            if (hiding && generation == _generation)
            {
                window.Hide();
                card.Opacity = 1; // база для следующего показа
            }
        };
        slide.BeginAnimation(TranslateTransform.YProperty, Animate(y, slide.Y));
        card.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
