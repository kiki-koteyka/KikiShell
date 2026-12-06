using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace KikiShell.App.Windows;

/// <summary>
/// Настоящий переменный радиус размытия за окном (прототип на флайауте громкости):
/// Compositor → DesktopWindowTarget на hwnd → HostBackdropBrush (контент ПОД окном)
/// → Win2D GaussianBlurEffect с живым BlurAmount → SpriteVisual под контентом WPF.
/// Окно остаётся непрозрачным для WPF (Background прозрачный отдаём DWM-слою) —
/// ClearType не страдает. Радиус 0 → отключение (backdrop возвращает MicaWPF-схема).
/// </summary>
internal sealed class BackdropBlur : IDisposable
{
    private readonly Window _window;
    private Microsoft.UI.Dispatching.DispatcherQueueController? _dispatcherQueue;
    private Compositor? _compositor;
    private DesktopWindowTarget? _target;
    private CompositionEffectBrush? _brush;
    private SpriteVisual? _sprite;
    private double _radius;

    public BackdropBlur(Window window) => _window = window;

    /// <summary>Включить/изменить радиус (px). 0 — отключить.</summary>
    public void SetRadius(double radiusPx)
    {
        try
        {
            if (radiusPx <= 0) { Dispose(); return; }
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero) return;

            if (_compositor is null)
            {
                // WinRT-объекты требуют DispatcherQueue на текущем потоке
                _dispatcherQueue ??= Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
                _compositor = new Compositor();
                var interop = _compositor.As<ICompositorDesktopInterop>();
                _target = interop.CreateDesktopWindowTarget(hwnd, false);

                var blur = new GaussianBlurEffect
                {
                    Source = new CompositionEffectSourceParameter("backdrop"),
                    BlurAmount = (float)radiusPx,
                    BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard,
                };
                var factory = _compositor.CreateEffectFactory(
                    blur, new[] { "BlurAmount" });
                _brush = factory.CreateBrush();
                // Флаг DWM должен стоять ДО создания host backdrop brush, иначе E_ACCESSDENIED.
                var hwnd0 = new WindowInteropHelper(_window).Handle;
                var on0 = 1;
                _ = DwmSetWindowAttribute(hwnd0, DwmwaUseHostBackdropBrush, ref on0, sizeof(int));
                _brush.SetSourceParameter("backdrop", _compositor.CreateHostBackdropBrush());

                _sprite = _compositor.CreateSpriteVisual();
                _sprite.Brush = _brush;
                _sprite.Size = new Vector2((float)_window.ActualWidth, (float)_window.ActualHeight);
                _target.Root = _sprite;
                _window.SizeChanged += OnSizeChanged;

                // DWM: разрешить host backdrop brush на этом окне.
                var on = 1;
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseHostBackdropBrush, ref on, sizeof(int));
                _radius = radiusPx;
                Log.Write($"blur: attach r={radiusPx:0} ok");
            }
            else
            {
                _brush!.Properties.InsertScalar("BlurAmount", (float)radiusPx);
                _radius = radiusPx;
                Log.Write($"blur: r={radiusPx:0}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"blur: FAIL {ex.Message}");
            Dispose(); // откат на системную схему
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_sprite is not null)
            _sprite.Size = new Vector2((float)_window.ActualWidth, (float)_window.ActualHeight);
    }

    public bool IsActive => _compositor is not null;
    public double Radius => _radius;

    public void Dispose()
    {
        if (_compositor is null) return;
        try
        {
            _window.SizeChanged -= OnSizeChanged;
            if (_target is not null) _target.Root = null;
            _sprite = null; _brush = null; _target = null; _compositor = null;
            _radius = 0;
            Log.Write("blur: detached");
        }
        catch { }
    }

    private const int DwmwaUseHostBackdropBrush = 17;

    // ICompositorDesktopInterop не проецируется SDK — объявляем по схеме MS Docs (WinRT COM interop).
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        DesktopWindowTarget CreateDesktopWindowTarget(IntPtr hwndTarget, [MarshalAs(UnmanagedType.Bool)] bool isTopmost);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
