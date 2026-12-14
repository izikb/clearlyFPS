using System;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
class Renderer {
 [StructLayout(LayoutKind.Sequential)] struct Desc { public uint w,h,num,den,fmt,scan,scale,samples,quality,usage,buffers; public IntPtr hwnd; public int windowed,swap,flags; }
 [DllImport("d3d11.dll")] static extern int D3D11CreateDeviceAndSwapChain(IntPtr p,int typ, IntPtr dll,uint flags, IntPtr fl,uint count,uint sdk, ref Desc d, out IntPtr swap,out IntPtr device,out int level,out IntPtr ctx);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Present(IntPtr sc,uint interval,uint flags);
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd); static void Main(string[] a) {
 using(var f=new Form()) {
 f.Text="clearlyFPS renderer "+Process.GetCurrentProcess().Id;
 f.ShowInTaskbar=false; f.FormBorderStyle=FormBorderStyle.None; f.StartPosition=FormStartPosition.Manual; f.Bounds=a.Length>1?new System.Drawing.Rectangle(Screen.PrimaryScreen.Bounds.Right-24,Screen.PrimaryScreen.Bounds.Bottom-24,960,540):new System.Drawing.Rectangle(0,0,32,32); ShowWindow(f.Handle,4); var d=new Desc{w=128,h=128,fmt=28,samples=1,usage=32,buffers=2,hwnd=f.Handle,windowed=1,swap=0};
 IntPtr sc,dev,ctx; int level;
 Marshal.ThrowExceptionForHR(D3D11CreateDeviceAndSwapChain(IntPtr.Zero,1,IntPtr.Zero,0,IntPtr.Zero,0,7,ref d,out sc,out dev,out level,out ctx));
 var present=(Present)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(sc),8*IntPtr.Size),typeof(Present));
 var t=Stopwatch.StartNew();
 int seconds=a.Length==0 ? 12 : int.Parse(a[0]);
 while(t.Elapsed.TotalSeconds<seconds){Application.DoEvents(); if(a.Length<2 || a[1]!="still")present(sc,0,0); System.Threading.Thread.Sleep(15);}
 Marshal.Release(ctx);Marshal.Release(sc);Marshal.Release(dev);
 }
 }
}
