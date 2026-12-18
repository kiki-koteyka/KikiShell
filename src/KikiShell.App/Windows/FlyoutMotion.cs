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
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation)
        {
            if (hiding) FinishHide();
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
                FinishHide();
        };
        slide.BeginAnimation(TranslateTransform.YProperty, Animate(y, slide.Y));
        card.BeginAnimation(UIElement.OpacityProperty, fade);

        if (hiding)
        {
            // Страховка: анимация может не завершиться (clock снят, окно занято) —
            // тогда HWND останется висеть с невидимой карточкой («прозрачная штука»).
            var dispatcher = window.Dispatcher;
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { if (hiding && generation == _generation && window.IsVisible) FinishHide(); }));
            _hideDeadline ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            var deadline = _hideDeadline;
            deadline.Stop();
            deadline.Tick += HideDeadlineTick;
            deadline.Start();
        }
        else
        {
            _hideDeadline?.Stop();
        }
    }

    private System.Windows.Threading.DispatcherTimer? _hideDeadline;

    private void HideDeadlineTick(object? sender, EventArgs e)
    {
        _hideDeadline?.Stop();
        FinishHide();
    }

    // Идемпотентное завершение скрытия: скрывает HWND и восстанавливает базу для следующего показа.
    private void FinishHide()
    {
        _hideDeadline?.Stop();
        card.Opacity = 1;
        if (window.IsVisible) window.Hide();
        if (_hiding) _hiding = false;
    }
}
