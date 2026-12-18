using System.Windows;

namespace KikiShell.App;

public partial class App : System.Windows.Application
{
    private static System.Threading.Mutex? _mutex;
    private static bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool createdNew;
        _mutex = new System.Threading.Mutex(true, "KikiShell_SingleInstance_Mutex", out createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            // Мьютекс существует, но владелец мог умереть (abandoned): пытаемся забрать.
            try
            {
                if (_mutex.WaitOne(200, exitContext: false))
                {
                    _ownsMutex = true;
                }
            }
            catch (System.Threading.AbandonedMutexException)
            {
                _ownsMutex = true;
            }
            if (!_ownsMutex)
            {
                // Другой живой экземпляр — выходим.
                Shutdown();
                return;
            }
        }
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        if (e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase)) { window.StartInTray(); return; }

        // Тема заставки из editor.json: светлая — светлый фон и чёрный знак.
        bool light = false;
        try { light = ProfileStore.Local().Load().Theme == EditorTheme.Light; }
        catch { /* Graphite */ }
        var splash = new SplashWindow(light);
        bool fadeOk = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var shown = false;

        void PresentMain(Window? cover)
        {
            if (shown) return;
            shown = true;
            var root = window.RootLayout;
            root.Opacity = fadeOk ? 0 : 1;

            void Ready(object? sender, EventArgs e)
            {
                window.ContentRendered -= Ready;
                if (cover is { IsVisible: true }) cover.Close();
                if (!fadeOk) return;
                root.Opacity = 1;
                root.BeginAnimation(System.Windows.UIElement.OpacityProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(
                        0, 1, TimeSpan.FromMilliseconds(180))
                    { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
            }

            window.ContentRendered += Ready;
            window.Show();
        }

        splash.HandoffRequested += (_, _) => Dispatcher.Invoke(() => PresentMain(splash));
        splash.Closed += (_, _) => PresentMain(null);
        splash.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}