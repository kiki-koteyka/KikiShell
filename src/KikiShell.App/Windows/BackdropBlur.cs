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
/// Compositor → DesktopWindowTarget на hwnd подложки → BackdropBrush (контент ПОД окном)
/// → Win2D GaussianBlurEffect с живым BlurAmount → SpriteVisual под контентом WPF.
/// Окно остаётся непрозрачным для WPF (Background прозрачный отдаём DWM-слою) —
/// ClearType не страдает. Радиус 0 → отключение (backdrop возвращает MicaWPF-схема).
/// </summary>
internal sealed class BackdropBlur : IDisposable
{
    private readonly Window _window;
    private static IntPtr _dqController; // системная DispatcherQueue UI-потока, живёт до конца процесса
    private Compositor? _compositor;
    private DesktopWindowTarget? _target;
    private CompositionEffectBrush? _brush;
    private SpriteVisual? _sprite;
    private CompositionBackdropBrush? _source;
    private double _radius;
    private byte _alpha;
    private byte _tintR, _tintG, _tintB;
    private double _dim;
    public BackdropBlur(Window window) => _window = window;

    /// <param name="dim">Затемнение фона в ступенях экспозиции (&lt;0 темнее); 0 — без изменения.</param>
    public void SetRadius(double radiusPx, byte alpha = 0, byte tintR = 0, byte tintG = 0, byte tintB = 0, double dim = 0)
    {
        if (radiusPx <= 0)
        {
            if (_sprite is not null) _sprite.Brush = null;
            _radius = 0;
            return;
        }
        if (IsActive && _radius == radiusPx && _alpha == alpha && _tintR == tintR && _tintG == tintG && _tintB == tintB && _dim == dim) return;

        try
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero) { Log.Write($"blur: hwnd zero r={radiusPx}"); return; }
            if (_target is null)
            {
                EnsureDispatcherQueue();
                _compositor ??= new Compositor();
                var interop = _compositor.As<ICompositorDesktopInterop>();
                var hr = interop.CreateDesktopWindowTarget(hwnd, false, out var ptr);
                Marshal.ThrowExceptionForHR(hr);
                try { _target = MarshalInterface<DesktopWindowTarget>.FromAbi(ptr); }
                finally { Marshal.Release(ptr); }
            }
            if (_sprite is null)
            {
                var on = 1;
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, DwmwaUseHostBackdropBrush, ref on, sizeof(int)));
                var sprite = _compositor!.CreateSpriteVisual();
                _target.Root = sprite;
                _sprite = sprite;
                _window.SizeChanged += OnSizeChanged;
        _window.LocationChanged += (_, _) => UpdateSpriteGeometry();
            }
            OnSizeChanged(_window, null!);

            // Радиус меняет кисть, а не target: HWND сохраняет один слой до закрытия.
            var effect = new GaussianBlurEffect
            {
                Source = new CompositionEffectSourceParameter("backdrop"),
                BlurAmount = (float)(radiusPx / 3.0),
            };
            // Без тинта светлый текст не читается на светлом фоне: вместо плоской заливки
            // приглушаем сам размытый фон — структура картинки остаётся.
            global::Windows.Graphics.Effects.IGraphicsEffect blurred = effect;
            if (dim < 0) blurred = new ExposureEffect { Source = effect, Exposure = (float)dim };
            var composite = new CompositeEffect();
            composite.Sources.Add(blurred);
            composite.Sources.Add(new ColorSourceEffect { Color = global::Windows.UI.Color.FromArgb(alpha, tintR, tintG, tintB) });
            using var factory = _compositor!.CreateEffectFactory(composite);
            var brush = factory.CreateBrush();
            try
            {
                // HostBackdropBrush у DWM уже размыт (проверено: без эффекта ступень 10-90% ~100 px),
                // радиус в нём не управляется. BackdropBrush отдаёт резкий фон, радиус задаёт эффект.
                _source ??= _compositor.CreateBackdropBrush();
                brush.SetSourceParameter("backdrop", _source);
                _sprite.Brush = brush;
            }
            catch { brush.Dispose(); throw; }
            var previous = _brush;
            _brush = brush;
            _radius = radiusPx;
            _alpha = alpha;
            _tintR = tintR; _tintG = tintG; _tintB = tintB;
            _dim = dim;
            previous?.Dispose();
            Log.Write($"blur: composition r={radiusPx:0} amount={radiusPx / 3.0:0.##}");
        }
        catch (Exception ex)
        {
            Log.Write($"blur: FAIL {ex.HResult:X8} {ex.Message}");
            SetRadius(0);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSpriteGeometry();

    private void UpdateSpriteGeometry()
    {
        if (_sprite is null) return;
        // Спрайт живёт в координатах HWND: на масштабе 125% окно 388 DIP занимает
        // 485 физических px. Размер в физических пикселях, иначе блюр закрывает
        // часть окна (кривой хитбокс, не на весь элемент).
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(_window);
        _sprite.Size = new Vector2(
            (float)(_window.ActualWidth * dpi.DpiScaleX),
            (float)(_window.ActualHeight * dpi.DpiScaleY));
    }

    public bool IsActive => _radius > 0 && _sprite is not null;
    public double Radius => _radius;

    /// <summary>Пластина без блюра: тинт поверх чистого снимка рабочего стола.
    /// Радиус 0 — не «кисть снята», а гладкая подложка с чистыми скруглёнными краями,
    /// чтобы при выключенном блюре не выпадал квадратный Acrylic с кривыми углами.</summary>
    public void SetTintPlate(byte alpha, byte tintR, byte tintG, byte tintB)
    {
        try
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero) return;
            if (_target is null)
            {
                EnsureDispatcherQueue();
                _compositor ??= new Compositor();
                var interop = _compositor.As<ICompositorDesktopInterop>();
                var hr = interop.CreateDesktopWindowTarget(hwnd, false, out var ptr);
                Marshal.ThrowExceptionForHR(hr);
                try { _target = MarshalInterface<DesktopWindowTarget>.FromAbi(ptr); }
                finally { Marshal.Release(ptr); }
            }
            if (_sprite is null)
            {
                var on = 1;
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, DwmwaUseHostBackdropBrush, ref on, sizeof(int)));
                var sprite = _compositor!.CreateSpriteVisual();
                _target.Root = sprite;
                _sprite = sprite;
                _window.SizeChanged += OnSizeChanged;
                _window.LocationChanged += (_, _) => UpdateSpriteGeometry();
            }
            OnSizeChanged(_window, null!);

            var tint = new ColorSourceEffect { Color = global::Windows.UI.Color.FromArgb(alpha, tintR, tintG, tintB) };
            using var factory = _compositor!.CreateEffectFactory(tint);
            var brush = factory.CreateBrush();
            _sprite.Brush = brush;
            var previous = _brush;
            _brush = brush;
            _radius = 0;
            _alpha = alpha;
            _tintR = tintR; _tintG = tintG; _tintB = tintB;
            previous?.Dispose();
            Log.Write("blur: tint plate r=0");
        }
        catch (Exception ex)
        {
            Log.Write($"blur: plate FAIL {ex.HResult:X8} {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_compositor is null) return;
        try
        {
            _window.SizeChanged -= OnSizeChanged;
            if (_target is not null) _target.Root = null;
            // WinRT composition объекты держат натив-ресурсы до Close, не до GC.
            try { (_sprite as IDisposable)?.Dispose(); } catch { }
            try { (_brush as IDisposable)?.Dispose(); } catch { }
            try { _source?.Dispose(); } catch { }
            _source = null;
            try { (_target as IDisposable)?.Dispose(); } catch { }
            try { (_compositor as IDisposable)?.Dispose(); } catch { }
            _sprite = null; _brush = null; _target = null; _compositor = null;
            _radius = 0;
            Log.Write("blur: detached");
        }
        catch { }
    }

    private const int DwmwaUseHostBackdropBrush = 17;

    // Windows.System.DispatcherQueue на UI-потоке создаётся только Win32-API CoreMessaging
    // (в WinRT-проекции нет CreateOnCurrentThread).
    // dispatcherqueue.h: DQTYPE_THREAD_CURRENT=2 (1 — dedicated), DQTAT_COM_STA=2.
    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr dispatcherQueueController);

    private static void EnsureDispatcherQueue()
    {
        if (_dqController != IntPtr.Zero) return;
        var options = new DispatcherQueueOptions
        {
            dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
            threadType = 2,
            apartmentType = 2,
        };
        var hr = CreateDispatcherQueueController(options, out _dqController);
        if (hr < 0) throw new COMException($"CreateDispatcherQueueController hr=0x{hr:X8}", hr);
    }

    // ICompositorDesktopInterop не проецируется SDK — объявляем по схеме MS Docs (WinRT COM interop).
    // Метод по спеке: HRESULT CreateDesktopWindowTarget(HWND, BOOL, IDesktopWindowTarget**).
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        [PreserveSig]
        int CreateDesktopWindowTarget(IntPtr hwndTarget, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr result);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
