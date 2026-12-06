using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Media.Animation;

namespace KikiShell.App;

public partial class SplashWindow : Window
{
    private readonly string _scene;
    private readonly bool _blackSign;
    private bool _closed;

    // light: чёрные точки на светлом фоне; dark: белые на тёмном.
    public SplashWindow(bool light = false)
    {
        InitializeComponent();
        _scene = Path.Combine(AppContext.BaseDirectory, "Assets", "brand", "webview", "dotball-fuse.html");
        // Тема из editor.json: Light = светлый фон + чёрный знак, Dark = тёмный + белый.
        _blackSign = light;
        BallPlaceholder.Fill = new System.Windows.Media.SolidColorBrush(
            light ? System.Windows.Media.Color.FromRgb(0xDA, 0xDA, 0xDA)
                  : System.Windows.Media.Color.FromRgb(0x2A, 0x2A, 0x2A));
        Background = new System.Windows.Media.SolidColorBrush(
            light ? System.Windows.Media.Color.FromRgb(0xF5, 0xF5, 0xF5)
                  : System.Windows.Media.Color.FromRgb(0x05, 0x05, 0x05));
        VectorPath.Fill = new System.Windows.Media.SolidColorBrush(
            light ? System.Windows.Media.Color.FromRgb(0x05, 0x05, 0x05)
                  : System.Windows.Media.Color.FromRgb(0xF5, 0xF5, 0xF5));
        SourceInitialized += (_, _) => ApplyRoundedRegion();
        // Init по дескриптору окна: Show→Hide сразу подавляет Loaded — заствка пропадала навсегда.
        SourceInitialized += async (_, _) => await Init();
    }

    // Скругление углов окна (WebView2 — hwnd-контент, WPF-скругление его не режет).
    private void ApplyRoundedRegion()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var source = (System.Windows.Interop.HwndSource)System.Windows.PresentationSource.FromVisual(this);
            double scale = source?.CompositionTarget.TransformToDevice.M11 ?? 1;
            int w = (int)Math.Round(ActualWidth * scale), h = (int)Math.Round(ActualHeight * scale);
            int radius = (int)Math.Round(16 * scale); // 16 DIP ≈ дизайн-радиус приложения
            var rgn = CreateRoundRectRgn(0, 0, w, h, radius, radius);
            SetWindowRgn(hwnd, rgn, true);
        }
        catch (Exception ex) { Debug.WriteLine("Splash region: " + ex.Message); }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int wRound, int hRound);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);

    private async System.Threading.Tasks.Task Init()
    {
        try
        {
            var data = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KikiShell", "WebView2");
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: data);
            await Scene.EnsureCoreWebView2Async(env);
            Scene.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            Scene.CoreWebView2.Settings.AreDevToolsEnabled = false;
            // Fuse шлёт CustomEvent'ы kiki-fly-start / kiki-logo-ready — мостим их в webview-сообщения.
            await Scene.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                "window.addEventListener('kiki-logo-ready', () => window.chrome.webview.postMessage('logo-ready'));");
            Scene.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                if (e.TryGetWebMessageAsString().Contains("logo-ready"))
                {
                    Dispatcher.BeginInvoke(() => { ShowVectorSign(); BeginHandoff(); });
                }
            };
            // Fuse крутится до команды kiki:fly (README сцены): старт через 1.4 с после загрузки.
            Scene.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                if (_closed) return;
                // Первый кадр сцены нарисован — плейсхолдер больше не нужен.
                BallPlaceholder.Visibility = Visibility.Collapsed;
                ApplyRoundedRegion(); // регион по факту показа (при SourceInitialized размеры могли не устояться)
            };
            void ShowVectorSign()
            {
                if (_closed) return;
                Scene.Visibility = Visibility.Collapsed;      // hwnd-контент: ресайзить его нельзя
                BallPlaceholder.Visibility = Visibility.Collapsed;
                VectorSign.Visibility = Visibility.Visible;   // знак дальше рисует WPF и масштабируется layout'ом
            }
            // Fly стартует через 1.4 с после загрузки сцены (README fuse).
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(1400);
                try { await Scene.CoreWebView2.ExecuteScriptAsync("window.startFly()"); } catch { /* окно могло закрыться */ }
            });
            var url = new Uri(_scene).AbsoluteUri + (_blackSign ? "?color=black" : "");
            Scene.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Splash: " + ex.Message);
            Close();
            return;
        }
        // Страховка: полный цикл событием не закрылся — закрываем сами.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6.5) };
        timer.Tick += (_, _) => { CloseFade(); };
        timer.Start();
    }

    // Фейд всего окна на не-layered HWND с регионом даёт мигание в последний кадр.
    // На logo-ready: короткая пауза на готовый знак, затем хэндофф — окно приложения
    // показывается, заставка разрастается до его ректа и закрывается (фон одинаковый → бесшовно).
    private bool _handedOff;
    private void CloseFade()
    {
        if (_closed || !IsLoaded) return;
        _closed = true;
        Close();
    }

    public event EventHandler? HandoffRequested;

    private void BeginHandoff()
    {
        if (_handedOff || !IsLoaded) return;
        _handedOff = true;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(220); // пауза на собранный знак
            HandoffRequested?.Invoke(this, EventArgs.Empty);
        });
    }

}
