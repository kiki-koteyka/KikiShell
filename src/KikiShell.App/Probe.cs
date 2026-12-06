using System;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
class P {
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop {
        [PreserveSig] int CreateDesktopWindowTarget(IntPtr hwndTarget, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, [MarshalAs(UnmanagedType.IUnknown)] out object target);
    }
    void M() {
        var c = new Compositor();
        IntPtr punk = Marshal.GetIUnknownForObject(c);
        IntPtr ppv;
        Guid g = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");
        Marshal.QueryInterface(punk, ref g, out ppv);
        var interop = (ICompositorDesktopInterop)Marshal.GetTypedObjectForIUnknown(ppv, typeof(ICompositorDesktopInterop));
        interop.CreateDesktopWindowTarget(IntPtr.Zero, true, out var t);
        var brush = c.CreateHostBackdropBrush();
        System.Console.WriteLine(t?.GetType());
    }
}
