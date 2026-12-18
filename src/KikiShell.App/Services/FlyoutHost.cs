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
    /// <summary>Card opacity for every flyout (0..1.0), persisted in editor.json.</summary>
    public static double FlyoutOpacity { get; set; } = 0.94;
    // Светлая тема флайаутов убрана (решение пользователя 2026-12-11): палитра и тинт всегда тёмные.
    internal static bool EffectiveLight => false;
    // K-30: одно поле блюра — радиус, 0 = выкл.
    public static int FlyoutBlurRadius { get; set; } = 9;
    /// <summary>Цвет тинта подложки (HEX); null — чёрный, как было по умолчанию.</summary>
    public static string? FlyoutTint { get; set; }
    /// <summary>Без тинта карточка показывает только размытый фон (плотность не действует).</summary>
    public static bool FlyoutTintEnabled { get; set; } = true;
    /// <summary>Насколько темнее показывать размытый фон в режиме «Без тинта» (ступени экспозиции).</summary>
    public const double NoTintDim = -1.5;

    private static System.Windows.Media.Color TintColor
    {
        get
        {
            try { return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(FlyoutTint ?? "#000000"); }
            catch { return System.Windows.Media.Color.FromRgb(0, 0, 0); }
        }
    }

    private static byte CardAlpha => FlyoutTintEnabled ? (byte)Math.Round(255 * Math.Clamp(FlyoutOpacity, 0.30, 1.0)) : (byte)0;

    public static void ApplyCardTint(System.Windows.Controls.Border card)
    {
        var alpha = CardAlpha;
        var tc = TintColor;
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, tc.R, tc.G, tc.B));
        brush.Freeze();
        card.Background = brush;
        Log.Write($"tint: card={card.Name} alpha={alpha} opacity={FlyoutOpacity:0.###}");
    }

    public static void ApplyAppearance(System.Windows.Window window, System.Windows.Controls.Border card)
    {
        if (!AppearanceCards.TryGetValue(window, out _))
        {
            AppearanceCards.Add(window, card);
            ApplyWindowThemeResources(window);
        }

        // The layered foreground has exactly one WPF tint until a correctly sized host is ready.
        // Do not create its HWND here or mutate its native region during the first layout.
        // Без тинта фон приглушается эффектом в хосте, поэтому хост нужен и при 0 px.
        var radius = FlyoutTintEnabled ? Math.Max(0, FlyoutBlurRadius) : Math.Max(1, FlyoutBlurRadius);
        if (radius == 0)
        {
            if (BlurHosts.TryGetValue(window, out var existing)) existing.Disable();
            ApplyCardTint(card);
            return;
        }

        var host = BlurHosts.GetValue(window, w => new FlyoutBlurHost(w, card));
        host.Apply(radius, CardAlpha, TintColor, FlyoutTintEnabled ? 0 : NoTintDim);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Window, FlyoutBlurHost> BlurHosts = new();

    private static void ApplyWindowThemeResources(System.Windows.Window window)
    {
        void Set(string key, string color) => window.Resources[key] =
            new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        // Тёмная палитра без вариантов: светлой темы больше нет.
        Set("Pressed", "#3DFFFFFF");
        Set("Surface", "#F00D0D0D");
        Set("Stroke", "#2E262626");
        Set("Ink", "#EAEAEA");
        Set("Secondary", "#B8B8B8");
        Set("Muted", "#8A8A8A");
        Set("Accent", "#FFFFFF");
        Set("Track", "#2E8A8A8A");
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Window, System.Windows.Controls.Border> AppearanceCards = new();

    /// <summary>Явно спрятать стеклянный хост флайаута (страховка гонки при скрытии).</summary>
    internal static void HideHost(System.Windows.Window window)
    {
        if (BlurHosts.TryGetValue(window, out var host)) host.HideHost();
    }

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
            // Окна держат HWND и подписки до Close, не до GC.
            try { _media?.Close(); } catch { }
            try { _locks?.Close(); } catch { }
            try { _nextUp?.Close(); } catch { }
            try { _volume?.Close(); } catch { }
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
