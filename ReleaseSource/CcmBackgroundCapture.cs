using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
namespace CampaignHangar
{
 // Window-specific Windows Graphics Capture. Pixels stay in memory. No
 // desktop capture, cursor movement, focus change or persistent screenshot.
 internal static class CcmBackgroundCapture
 {
  [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface ICaptureInterop { IntPtr CreateForWindow(IntPtr window,ref Guid iid); IntPtr CreateForMonitor(IntPtr monitor,ref Guid iid); }
  [ComImport,Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IBufferAccess { void Buffer(out IntPtr data); }
  [DllImport("d3d11.dll")]static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,IntPtr levels,uint count,uint sdk,out IntPtr device,out uint feature,out IntPtr context);
  [DllImport("d3d11.dll")]static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr device);
  [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint process);
  [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
  [DllImport("user32.dll")]static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
  [DllImport("user32.dll")]static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
  [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out Rect rect,int size);
  [StructLayout(LayoutKind.Sequential)]struct Rect {public int Left,Top,Right,Bottom;}
  static Type Win(string name){return Type.GetType(name+", Windows, ContentType=WindowsRuntime",true);}
  static object Prop(object value,string name){return value.GetType().GetProperty(name).GetValue(value,null);}
  static void Dispose(object value){var d=value as IDisposable;if(d!=null)d.Dispose();}
  static object Wait(object operation,Type result)
  {
   var assembly=Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
   var method=assembly.GetType("System.WindowsRuntimeSystemExtensions").GetMethods().First(x=>x.Name=="AsTask"&&x.IsGenericMethodDefinition&&x.GetGenericArguments().Length==1&&x.GetParameters().Length==1&&x.GetParameters()[0].ParameterType.Name=="IAsyncOperation`1");
   var task=(Task)method.MakeGenericMethod(result).Invoke(null,new[]{operation});
   if(!task.Wait(4000))throw new IOException("배경 화면 응답 시간이 초과됐습니다.");
   return task.GetType().GetProperty("Result").GetValue(task,null);
  }
  internal static Bitmap CaptureClient(string gameRoot,CcmGameSession session)
  {
   if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(gameRoot)))throw new IOException("SC2 세션이 바뀌었습니다.");
   // Foreground frames use the existing guarded game-only copy path.
   // Recreate a D3D capture device only when that path is unavailable.
   var foreground=CcmContinueNavigator.CapturePinnedForegroundClient(gameRoot,session);
   if(foreground!=null)return foreground;
   IntPtr hwnd=CcmContinueNavigator.GameWindow(gameRoot,session);
   uint owner;GetWindowThreadProcessId(hwnd,out owner);
   if(hwnd==IntPtr.Zero||owner!=session.Id)return null;
   return CaptureVerifiedWindow(hwnd,owner,()=>CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(gameRoot))&&
       CcmContinueNavigator.GameWindow(gameRoot,session)==hwnd,true);
  }
  // WGC captures only the named HWND, including when another window owns
  // foreground. Require the caller's exact process/start/path/window proof
  // both before and after each fresh frame. Never capture the desktop here.
  internal static Bitmap CaptureVerifiedWindow(IntPtr hwnd,uint expectedOwner,Func<bool> stillPinned,bool clientOnly)
  {
   uint owner;
   if(hwnd==IntPtr.Zero||expectedOwner==0||stillPinned==null||!stillPinned()||
       GetWindowThreadProcessId(hwnd,out owner)==0||owner!=expectedOwner)return null;
   var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
   object pool=null,capture=null,frame=null,softwareBitmap=null,device=null;
   IntPtr native=IntPtr.Zero,context=IntPtr.Zero,dxgi=IntPtr.Zero,wrapped=IntPtr.Zero;
   try
   {
    Rect client,bounds;var origin=new Point(0,0);
    if(!GetClientRect(hwnd,out client)||!ClientToScreen(hwnd,ref origin)||DwmGetWindowAttribute(hwnd,9,out bounds,16)!=0)return null;
    var itemType=Win("Windows.Graphics.Capture.GraphicsCaptureItem");
    var factory=WindowsRuntimeMarshal.GetActivationFactory(itemType);
    var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    var itemPointer=((ICaptureInterop)factory).CreateForWindow(hwnd,ref iid);
    object item;try{item=Marshal.GetObjectForIUnknown(itemPointer);}finally{Marshal.Release(itemPointer);}
    uint feature;Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out native,out feature,out context));
    var dxgiIid=new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native,ref dxgiIid,out dxgi));
    Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out wrapped));
    device=Marshal.GetObjectForIUnknown(wrapped);
    var poolType=Win("Windows.Graphics.Capture.Direct3D11CaptureFramePool");
    pool=poolType.GetMethod("CreateFreeThreaded").Invoke(null,new[]{device,Enum.ToObject(Win("Windows.Graphics.DirectX.DirectXPixelFormat"),87),(object)1,Prop(item,"Size")});
    capture=poolType.GetMethod("CreateCaptureSession").Invoke(pool,new[]{item});
    var sessionType=Win("Windows.Graphics.Capture.GraphicsCaptureSession");
    var cursor=sessionType.GetProperty("IsCursorCaptureEnabled");if(cursor!=null)cursor.SetValue(capture,false,null);
    sessionType.GetMethod("StartCapture").Invoke(capture,null);
    var clock=Stopwatch.StartNew();
    while((frame=poolType.GetMethod("TryGetNextFrame").Invoke(pool,null))==null&&clock.ElapsedMilliseconds<2500)Thread.Sleep(30);
    if(frame==null)return null;
    object content=Prop(frame,"ContentSize");
    int width=Convert.ToInt32(content.GetType().GetField("Width").GetValue(content));
    int height=Convert.ToInt32(content.GetType().GetField("Height").GetValue(content));
    if(width!=bounds.Right-bounds.Left||height!=bounds.Bottom-bounds.Top)return null;
    var bitmapType=Win("Windows.Graphics.Imaging.SoftwareBitmap");
    var surfaceType=Win("Windows.Graphics.DirectX.Direct3D11.IDirect3DSurface");
    softwareBitmap=Wait(bitmapType.GetMethod("CreateCopyFromSurfaceAsync",new[]{surfaceType}).Invoke(null,new[]{Prop(frame,"Surface")}),bitmapType);
    int pixelWidth=Convert.ToInt32(Prop(softwareBitmap,"PixelWidth")),pixelHeight=Convert.ToInt32(Prop(softwareBitmap,"PixelHeight"));
    if(pixelWidth<width||pixelHeight<height||pixelWidth>16384||pixelHeight>16384)return null;
    int bytes=checked(pixelWidth*pixelHeight*4);
    object buffer=Activator.CreateInstance(Win("Windows.Storage.Streams.Buffer"),new object[]{(uint)bytes});
    bitmapType.GetMethod("CopyToBuffer").Invoke(softwareBitmap,new[]{buffer});
    IntPtr data;((IBufferAccess)buffer).Buffer(out data);
    byte[] ownedPixels=new byte[bytes];
    Marshal.Copy(data,ownedPixels,0,bytes);GC.KeepAlive(buffer);
    using(var whole=new Bitmap(pixelWidth,pixelHeight,PixelFormat.Format32bppArgb))
    {
     var locked=whole.LockBits(new Rectangle(0,0,pixelWidth,pixelHeight),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
     try{for(int row=0;row<pixelHeight;row++)Marshal.Copy(ownedPixels,row*pixelWidth*4,IntPtr.Add(locked.Scan0,row*locked.Stride),pixelWidth*4);}
     finally{whole.UnlockBits(locked);Array.Clear(ownedPixels,0,ownedPixels.Length);}
     var crop=clientOnly?new Rectangle(origin.X-bounds.Left,origin.Y-bounds.Top,client.Right,client.Bottom):new Rectangle(0,0,width,height);
     if(crop.X<0||crop.Y<0||crop.Right>width||crop.Bottom>height)return null;
     Rect after,afterBounds;var afterOrigin=new Point(0,0);
     if(!GetClientRect(hwnd,out after)||!ClientToScreen(hwnd,ref afterOrigin)||
        DwmGetWindowAttribute(hwnd,9,out afterBounds,16)!=0||
        after.Right!=client.Right||after.Bottom!=client.Bottom||afterOrigin!=origin||
        afterBounds.Left!=bounds.Left||afterBounds.Top!=bounds.Top||afterBounds.Right!=bounds.Right||afterBounds.Bottom!=bounds.Bottom||
        GetWindowThreadProcessId(hwnd,out owner)==0||owner!=expectedOwner||!stillPinned())return null;
     return whole.Clone(crop,PixelFormat.Format32bppArgb);
    }
   }
   finally
   {
    Dispose(softwareBitmap);Dispose(frame);Dispose(capture);Dispose(pool);Dispose(device);
    if(wrapped!=IntPtr.Zero)Marshal.Release(wrapped);if(dxgi!=IntPtr.Zero)Marshal.Release(dxgi);
    if(context!=IntPtr.Zero)Marshal.Release(context);if(native!=IntPtr.Zero)Marshal.Release(native);
    if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);
   }
  }
 }
}
