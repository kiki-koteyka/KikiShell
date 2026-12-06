using Point = System.Windows.Point;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KikiShell.App.Windows;

/// <summary>
/// FluentFlyout-style lock key toast: a padlock whose shackle swings open when
/// the key is off, the key name and state, and a bottom state bar (wide/solid
/// when on, short/faint when off). Shows only the key that was pressed.
/// </summary>
public partial class LockKeysFlyoutWindow : MicaWPF.Controls.MicaWindow
{
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly FlyoutMotion _motion;

    public LockKeysFlyoutWindow()
    {
        InitializeComponent();
        FlyoutWindowStyle.ExcludeFromTaskSwitcher(this);
        _motion = new(this, Slide, Card, Position);
        Closed += (_, _) => _autoHide.Stop();
        _autoHide.Tick += (_, _) => HideFlyout();
    }

    /// <param name="vk">Virtual key code of the pressed lock key (0x14/0x90/0x91).</param>
    public void ShowState(int vk)
    {
        var name = vk switch
        {
            Interop.KeyHook.VkNumLock => "Num Lock",
            Interop.KeyHook.VkScrollLock => "Scroll Lock",
            _ => "Caps Lock",
        };
        // Состояние читается ПОСЛЕ прохода очереди клавиатуры: LL-hook срабатывает
        // до обновления toggle-бита — чтение сразу даёт инвертированный статус.
        // Показ целиком после прохода очереди: иначе окно видно со старым/пустым статусом.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            var isOn = (GetKeyState(vk) & 1) != 0;
            StateText.Text = name + (isOn ? " включён" : " выключен");
            AnimateState(isOn);
            Services.FlyoutHost.ApplyAppearance(this, Card);
            _motion.Show();
            _autoHide.Stop();
            _autoHide.Start();
        });
    }

    private void Position()
    {
        var work = FlyoutWindowStyle.WorkAreaNearCursor();
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 12;
    }

    public void HideFlyout()
    {
        _autoHide.Stop();
        _motion.Hide();
    }

    private void AnimateState(bool isOn)
    {
        var y = isOn ? 0 : -5;
        void Move(Animatable part, DependencyProperty property, double x, double baseline)
        {
            var current = (Point)part.GetValue(property);
            var target = new Point(x, baseline + y);
            part.BeginAnimation(property, null);
            part.SetValue(property, target);
            if (current != target && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                part.BeginAnimation(property, new PointAnimation(current, target, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }
        Move(ShackleStart, PathFigure.StartPointProperty, 8, 15);
        Move(ShackleLeft, LineSegment.PointProperty, 8, 12);
        Move(ShackleCurve, BezierSegment.Point1Property, 8, 5);
        Move(ShackleCurve, BezierSegment.Point2Property, 20, 5);
        Move(ShackleCurve, BezierSegment.Point3Property, 20, 12);
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int vk);
}
