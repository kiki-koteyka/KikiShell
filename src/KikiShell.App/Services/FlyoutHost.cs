using System.Windows;
using System.Windows.Threading;
using KikiShell.App.Interop;
using KikiShell.App.Windows;

using System.Runtime.InteropServices;

namespace KikiShell.App.Services;

/// <summary>
/// Wires the keyboard hook, SMTC service and the three flyout windows together.
/// All UI work lands on the main dispatcher: the hook callback runs on the
/// thread that installed it (the UI thread), SMTC events are marshalled by
/// MediaService already.
/// </summary>
internal static class FlyoutHost
{
    private static readonly object Gate = new();
    private static KeyHook? _hook;
    private static Dispatcher? _keyDispatcher;
    private static void OnKeyPressed(int vk) => _keyDispatcher?.BeginInvoke(() => OnKey(vk));
    private static MediaFlyoutWindow? _media;
    private static LockKeysFlyoutWindow? _locks;
    private static NextUpWindow? _nextUp;
    private static VolumeFlyoutWindow? _volume;

    public static bool MediaFlyoutEnabled { get; set; } = true;
    public static bool LockKeysEnabled { get; set; } = true;
    public static bool NextUpEnabled { get; set; } = true;
    public static bool VolumeFlyoutEnabled { get; set; } = true;
    /// <summary>Card opacity for every flyout (0.30..1.0), persisted in editor.json.</summary>
    public static double FlyoutOpacity { get; set; } = 0.94;
    public static bool FlyoutBackdropBlur { get; set; } = true;
    /// <summary>Шкала KikiTB 0-40 px: 0 — без размытия (backdrop None), &gt;0 — акрил.
    /// Системный acrylic в Windows радиус не экспонирует — значение сейчас работает как порог.</summary>
    public static int FlyoutBlurRadius { get; set; } = 9;

    // Тинт по умолчанию чёрный: при прозрачности читается текст, при размытии карточка выделяется.
    public const byte TintR = 0, TintG = 0, TintB = 0;

    public static void ApplyCardTint(System.Windows.Controls.Border card)
    {
        card.Opacity = 1;
        // Нелинейная кривая (beam): поверх тёмного акрила линейная alpha сжимает
        // верх диапазона (240↔205 = 2-11 уровней яркости — ниже порога восприятия),
        // гамма 1.35 раздвигает верх, слайдер даёт заметный визуальный сдвиг.
        var alpha = (byte)Math.Round(255 * Math.Pow(Math.Clamp(FlyoutOpacity, 0.30, 1.0), 1.35));
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, TintR, TintG, TintB));
        brush.Freeze();
        card.Background = brush;
        Log.Write($"tint: card={card.Name} alpha={alpha} opacity={FlyoutOpacity:0.###}");
    }

    public static void ApplyAppearance(MicaWPF.Controls.MicaWindow window, System.Windows.Controls.Border card)
    {
        if (!AppearanceCards.TryGetValue(window, out _)) AppearanceCards.Add(window, card);
        var backdrop = FlyoutBackdropBlur ? MicaWPF.Core.Enums.BackdropType.Acrylic : MicaWPF.Core.Enums.BackdropType.None;
        window.SystemBackdropType = backdrop;
        MicaWPF.Core.Extensions.WindowExtension.EnableBackdrop(window, backdrop); // безусловно: смена на видимом окне иначе не применяется
        ApplyCardTint(card);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MicaWPF.Controls.MicaWindow, System.Windows.Controls.Border> AppearanceCards = new();

    internal static void RefreshVisibleAppearance()
    {
        foreach (var pair in AppearanceCards)
            if (pair.Key.IsVisible) ApplyAppearance(pair.Key, pair.Value);
    }

    /// <summary>Применить внешность ко ВСЕМ зарегистрированным окнам (включая невидимые)
    /// и перерисовать VolumeLine — DynamicResource смена ресурса не всегда доводит её.</summary>
    internal static void RefreshAllAppearance()
    {
        foreach (var pair in AppearanceCards)
        {
            try
            {
                ApplyAppearance(pair.Key, pair.Value);
                InvalidateVolumeLines(pair.Key);
            }
            catch { }
        }
    }

    private static void InvalidateVolumeLines(System.Windows.Window window)
    {
        void Walk(System.Windows.DependencyObject node)
        {
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                if (System.Windows.Media.VisualTreeHelper.GetChild(node, i) is not { } child) continue;
                if (child is VolumeLine line) line.InvalidateVisual();
                Walk(child);
            }
        }
        Walk(window);
    }

    public static void Start()
    {
        lock (Gate)
        {
            if (_hook is not null) return;
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            _hook = new KeyHook();
            // именованный делегат: иначе повторный Start вешает вторую подписку → двойной показ
            _hook.KeyPressed += OnKeyPressed;
            _keyDispatcher = dispatcher;
            if (!_hook.Start()) Log.Write("KeyHook: SetWindowsHookEx не установился — флайауты по клавишам не сработают");
            VolumeService.Instance.Start();
            MediaService.Instance.Start();
            MediaService.Instance.TrackStarted += OnTrackStarted;
            MediaService.Instance.SessionLost += () => dispatcher.BeginInvoke(() =>
            {
                if (_media is { IsLoaded: true }) _media.HideFlyout();
            });
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            if (_hook is null) return;
            _hook.KeyPressed -= OnKeyPressed;
            _hook.Dispose();
            _hook = null;
            _keyDispatcher = null;
            MediaService.Instance.TrackStarted -= OnTrackStarted;
            MediaService.Instance.Dispose();
            VolumeService.Instance.Dispose();
            _media = null;
            _locks = null;
            _nextUp = null;
            _volume = null;
        }
    }

    public static void ShowMediaFlyout()
    {
        _media ??= NewMediaFlyout();
        _media.ShowFlyout();
    }

    private static MediaFlyoutWindow NewMediaFlyout()
    {
        var w = new MediaFlyoutWindow();
        w.Closed += (_, _) => _media = null; // закрытое окно не переиспользуем
        return w;
    }

    public static void ShowLockKeys(int vk)
    {
        _locks ??= NewLocksFlyout();
        _locks.ShowState(vk);
    }

    private static LockKeysFlyoutWindow NewLocksFlyout()
    {
        var w = new LockKeysFlyoutWindow();
        w.Closed += (_, _) => _locks = null;
        return w;
    }

    public static void ShowVolumeFlyout()
    {
        // No show-debounce on purpose: the flyout must react instantly to every
        // volume keypress (FF's debounce is the lag the operator complained about).
        // Showing an already-visible window only refreshes values and the timer.
        _volume ??= NewVolumeFlyout();
        _volume.ShowFlyout();
    }

    private static VolumeFlyoutWindow NewVolumeFlyout()
    {
        var w = new VolumeFlyoutWindow();
        w.Closed += (_, _) => _volume = null;
        return w;
    }


    private static void OnKey(int vk)
    {
        switch (vk)
        {
            case KeyHook.VkCapsLock or KeyHook.VkNumLock or KeyHook.VkScrollLock when LockKeysEnabled:
                ShowLockKeys(vk);
                break;
            case KeyHook.VkMediaPlayPause or KeyHook.VkMediaNext or KeyHook.VkMediaPrev or KeyHook.VkMediaStop when MediaFlyoutEnabled:
                ShowMediaFlyout();
                break;
            case KeyHook.VkVolumeMute or KeyHook.VkVolumeDown or KeyHook.VkVolumeUp when VolumeFlyoutEnabled:
                ShowVolumeFlyout();
                break;
        }
    }

    private static void OnTrackStarted(MediaSnapshot snapshot)
    {
        if (!NextUpEnabled) return;
        // The full flyout already shows the new track when open on screen.
        if (_media is { IsVisible: true }) return;
        if (_nextUp is { IsLoaded: false }) _nextUp = null;
        _nextUp ??= NewNextUp();
        _nextUp.ShowTrack(snapshot);
    }

    private static NextUpWindow NewNextUp()
    {
        var w = new NextUpWindow();
        w.Closed += (_, _) => _nextUp = null;
        return w;
    }
}
