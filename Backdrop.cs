using System;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace clearlyFPS {
// One desktop visual samples the backdrop across the full form. Apply the
// rounded clip after sampling to avoid separate blur kernels at the edges.
internal sealed class AcrylicLayer : NativeWindow, IDisposable {
    [ComImport,Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop {
        void CreateDesktopWindowTarget(IntPtr window,int topmost,out IntPtr result);
    }
    [StructLayout(LayoutKind.Sequential)] struct QueueOptions {public int size,thread,apartment;}
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions options,out IntPtr controller);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr wnd,int attr,ref int value,int len);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int mode);
    // Keep one dispatcher and compositor alive for the UI thread. The setup
    // and results windows own and release their individual visuals.
    [ThreadStatic] static Windows.System.DispatcherQueueController queue;
    [ThreadStatic] static Compositor compositor;
    DesktopWindowTarget target;
    SpriteVisual surface;
    CompositionRoundedRectangleGeometry shape;
    CompositionGeometricClip clip;
    CompositionBackdropBrush brush;
    Size size;
    bool moving;
    public bool Enabled=>target!=null;
    static void InitCompositor() {
        if(compositor!=null)return;
        if(Windows.System.DispatcherQueue.GetForCurrentThread()==null) {
            var options=new QueueOptions{size=Marshal.SizeOf(typeof(QueueOptions)),thread=2,apartment=2};
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options,out var ptr));
            try {queue=(Windows.System.DispatcherQueueController)Marshal.GetObjectForIUnknown(ptr);}
            finally {Marshal.Release(ptr);}
        }
        compositor=new Compositor();
    }
    public AcrylicLayer() {
        try {
            CreateHandle(new CreateParams {Style=unchecked((int)0x80000000),ExStyle=0x082000a0,Width=1,Height=1});
            Glass.CustomFrame(Handle);
            // DWMWA_USE_HOSTBACKDROPBRUSH. Fall back to the form tint if unavailable.
            int on=1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle,17,ref on,4));
            InitCompositor();
            ((ICompositorDesktopInterop)(object)compositor).CreateDesktopWindowTarget(Handle,1,out var ptr);
            try {target=(DesktopWindowTarget)Marshal.GetObjectForIUnknown(ptr);}
            finally {Marshal.Release(ptr);}
            surface=compositor.CreateSpriteVisual();
            brush=compositor.CreateHostBackdropBrush();
            shape=compositor.CreateRoundedRectangleGeometry();
            clip=compositor.CreateGeometricClip(shape);
            surface.Clip=clip;
            surface.Brush=brush;
            target.Root=surface;
        } catch(Exception e) when(e is ExternalException || e is InvalidCastException ||
                e is TypeLoadException || e is MissingMethodException || e is NotSupportedException ||
                e is DllNotFoundException || e is EntryPointNotFoundException || e is ArgumentException ||
                e is InvalidOperationException || e is UnauthorizedAccessException) {
            Dispose();
        }
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x84){m.Result=(IntPtr)(-1);return;}
        if(m.Msg==0x21){m.Result=(IntPtr)3;return;}
        base.WndProc(ref m);
    }
    public void Position(Form owner) {
        if(moving || !Enabled)return;
        moving=true;
        try {
            var rect=owner.Bounds;
            if(!owner.Visible || owner.WindowState==FormWindowState.Minimized || owner.Opacity==0) {Hide();return;}
            if(rect.Size!=size) {
                size=rect.Size;
                surface.Size=shape.Size=new Vector2(rect.Width,rect.Height);
                shape.CornerRadius=new Vector2(Glass.PanelRadius*owner.DeviceDpi/96f);
            }
            SetWindowPos(Handle,owner.Handle,rect.X,rect.Y,rect.Width,rect.Height,0x50);
        } finally {moving=false;}
    }
    public void Hide(){if(Enabled)ShowWindow(Handle,0);}
    public void Dispose() {
        target?.Dispose();target=null;
        surface?.Dispose();surface=null;
        clip?.Dispose();clip=null;
        shape?.Dispose();shape=null;
        brush?.Dispose();brush=null;
        if(Handle!=IntPtr.Zero)DestroyHandle();
    }
}
}
