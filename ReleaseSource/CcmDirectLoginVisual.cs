using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
namespace CampaignHangar
{
    // Normal SC2 login through its rendered controls. The only credential
    // source is the account registered in Hangar; no Blizzard artifacts or
    // process memory are read. Keyboard delivery requires the pinned foreground HWND.
    internal static class CcmDirectLoginVisual
    {
        [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr hwnd,out NativeRect rect);
        [DllImport("user32.dll")]static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
        [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")]static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
        [DllImport("user32.dll")]static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
        [DllImport("user32.dll")]static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
        [StructLayout(LayoutKind.Explicit,Size=40)]struct LoginInput
        {
            [FieldOffset(0)]public uint Type;
            [FieldOffset(8)]public ushort Key;
            [FieldOffset(10)]public ushort Scan;
            [FieldOffset(12)]public uint Flags;
            [FieldOffset(16)]public uint Time;
            [FieldOffset(24)]public UIntPtr Extra;
            // x64 INPUT / MOUSEINPUT union. Keyboard flags remain at offset 12.
            [FieldOffset(20)]public uint MouseFlags;
        }
        [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint count,LoginInput[] inputs,int size);
        [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [StructLayout(LayoutKind.Sequential)]struct NativeRect{public int Left,Top,Right,Bottom;}
        sealed class Frame:IDisposable
        {
            internal Bitmap Image;
            internal Bitmap NativeRegion;
            internal Rectangle NativeRegionArea;
            internal Size Client;
            internal Rectangle[] Fields;
            internal RectangleF Region,RegionSelection;
            internal float RegionRight;
            internal string RegionChoiceDiagnostic,RegionCaptureMode;
            internal List<CcmOcrLine> Lines;
            public void Dispose(){if(Image!=null)Image.Dispose();if(NativeRegion!=null)NativeRegion.Dispose();}
        }
        sealed class LoginViewChangedException:System.IO.IOException {}
        // A small rendered client was observed to lose region glyphs and
        // reject the real field hit-test. Enlarge only the proven login window
        // before any credential is sent. Never reinterpret ambiguous OCR as
        // a successful region receipt or change a different game's window.
        internal static bool NeedsLargerLoginClient(Size client)
        {return client.Width>=640&&client.Height>=360&&(client.Width<1280||client.Height<720);}
        static Size PhysicalClientSize(IntPtr window)
        {
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {NativeRect r;return GetClientRect(window,out r)?new Size(r.Right,r.Bottom):Size.Empty;}
            finally {if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
        }
        sealed class LoginSizeLease
        {
            bool attempted;
            IntPtr window;
            Size enlarged;
            internal bool Enlarge(InputGate gate,Size original)
            {
                if(attempted||gate.CredentialsStarted||!NeedsLargerLoginClient(original))return false;
                attempted=true;gate.Require();
                uint owner;
                if(GetWindowThreadProcessId(gate.Window,out owner)==0||owner!=(uint)gate.Session.Id||
                    GetForegroundWindow()!=gate.Window||IsIconic(gate.Window)||IsZoomed(gate.Window)||
                    PhysicalClientSize(gate.Window)!=original)return false;
                if(!ShowWindowAsync(gate.Window,3))return false; // SW_MAXIMIZE
                window=gate.Window;
                var clock=Stopwatch.StartNew();
                while(clock.ElapsedMilliseconds<2500)
                {
                    gate.Token.ThrowIfCancellationRequested();gate.Verify();
                    if(!CcmDirectLaunch.Same(gate.Session,CcmDirectLaunch.Observe(gate.Root)))
                        throw new LoginViewChangedException();
                    var size=PhysicalClientSize(window);
                    if(IsZoomed(window)&&!size.IsEmpty&&size!=original)
                    {enlarged=size;break;}
                    Thread.Sleep(60);
                }
                if(gate.Trace!=null)gate.Trace("LOGIN_SMALL_CLIENT_ENLARGE;before="+original+
                    ";after="+enlarged+";credentialTextSent=false;freshFrameRequired=true");
                // Always invalidate the old frame, including a delayed resize.
                return true;
            }
            internal void Restore(string root,CcmGameSession session,Action<string> trace)
            {
                if(window==IntPtr.Zero||enlarged.IsEmpty)return;
                try
                {
                    uint owner;
                    // Respect a manual resize, HWND replacement, another client,
                    // or a foreground change. Never activate an unrelated window.
                    if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(root))||
                        GetWindowThreadProcessId(window,out owner)==0||owner!=(uint)session.Id||
                        GetForegroundWindow()!=window||!IsZoomed(window)||PhysicalClientSize(window)!=enlarged)
                    {if(trace!=null)trace("LOGIN_SMALL_CLIENT_RESTORE_SKIPPED;viewChanged=true");return;}
                    bool requested=ShowWindowAsync(window,9); // SW_RESTORE
                    if(requested)
                    {
                        var clock=Stopwatch.StartNew();
                        while(IsZoomed(window)&&clock.ElapsedMilliseconds<1500)Thread.Sleep(60);
                    }
                    if(trace!=null)trace("LOGIN_SMALL_CLIENT_RESTORE;requested="+requested+
                        ";maximized="+IsZoomed(window)+";client="+PhysicalClientSize(window));
                }
                catch(Exception){if(trace!=null)trace("LOGIN_SMALL_CLIENT_RESTORE_SKIPPED;viewChanged=true");}
            }
        }
        sealed class InputGate
        {
            internal string Root;internal CcmGameSession Session;internal IntPtr Window;
            internal Action Verify;internal CancellationToken Token;internal Action<string> Trace;internal bool CredentialsStarted;
            internal void WaitStable()
            {
                Require();
                var stable=Stopwatch.StartNew();
                while(stable.ElapsedMilliseconds<500)
                {
                    Require();
                    if(new[]{1,2,4,16,17,18,91,92}.Any(k=>(GetAsyncKeyState(k)&0x8000)!=0))stable.Restart();
                    Thread.Sleep(50);
                }
            }
            internal void Require()
            {
                Token.ThrowIfCancellationRequested();Verify();
                bool resumed=CcmForegroundPause.WaitAsync(
                    ()=>CcmDirectLaunch.Same(Session,CcmDirectLaunch.Observe(Root)),
                    ()=>{
                        IntPtr current=CcmContinueNavigator.AcquireDirectLoginWindow(Root,Session);
                        if(current!=IntPtr.Zero&&current!=Window)throw new LoginViewChangedException();
                        return current==Window&&GetForegroundWindow()==Window&&
                            !new[]{1,2,4,16,17,18,91,92}.Any(k=>(GetAsyncKeyState(k)&0x8000)!=0);
                    },
                    Verify,Token).GetAwaiter().GetResult();
                if(resumed)
                {
                    if(Trace!=null)Trace("LOGIN_FOREGROUND_RESUMED;recheckForm=true");
                    // Focus restoration invalidates pre-credential pixels too.
                    throw new LoginViewChangedException();
                }
            }
            internal void Click(RectangleF target,Size client)
            {
                Require();var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
                try
                {
                    NativeRect rect;if(!GetClientRect(Window,out rect)||rect.Right!=client.Width||rect.Bottom!=client.Height)
                        throw new LoginViewChangedException();
                    int x=(int)Math.Round((target.Left+target.Width/2)*client.Width/1280f);
                    int y=(int)Math.Round((target.Top+target.Height/2)*client.Height/720f);
                    var point=new Point(x,y);if(!ClientToScreen(Window,ref point)||!SetCursorPos(point.X,point.Y))
                        throw new System.IO.IOException("SC2 로그인 항목을 가리킬 수 없습니다.");
                    Thread.Sleep(80);Require();IntPtr packed=new IntPtr((y<<16)|(x&65535));
                    if(!PostMessage(Window,0x200,IntPtr.Zero,packed)||!PostMessage(Window,0x201,new IntPtr(1),packed))
                        throw new System.IO.IOException("SC2 로그인 선택 요청을 보내지 못했습니다.");
                    Thread.Sleep(60);Require();
                    if(!PostMessage(Window,0x202,IntPtr.Zero,packed))throw new System.IO.IOException("SC2 로그인 선택 종료 요청에 실패했습니다.");
                    Thread.Sleep(180);Require();
                }
                finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
            }
            // The embedded login browser needs an actual foreground mouse
            // click for text-field focus, not a posted message to the SC2
            // top-level window. Keep every session/foreground/DPI proof.
            // This sends no text and never relaxes the later focus witness.
            internal void ClickField(RectangleF target,Size client)
            {
                Require();var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
                try
                {
                    NativeRect rect;
                    if(!GetClientRect(Window,out rect)||rect.Right!=client.Width||rect.Bottom!=client.Height)
                        throw new LoginViewChangedException();
                    int x=(int)Math.Round((target.Left+target.Width/2)*client.Width/1280f);
                    int y=(int)Math.Round((target.Top+target.Height/2)*client.Height/720f);
                    if(x<0||y<0||x>=client.Width||y>=client.Height)throw new LoginViewChangedException();
                    var point=new Point(x,y);
                    if(!ClientToScreen(Window,ref point)||!SetCursorPos(point.X,point.Y))
                        throw new System.IO.IOException("SC2 로그인 입력칸을 가리킬 수 없습니다.");
                    Thread.Sleep(80);Require();
                    Point cursor;var currentPoint=new Point(x,y);
                    if(!GetClientRect(Window,out rect)||rect.Right!=client.Width||rect.Bottom!=client.Height||
                        !ClientToScreen(Window,ref currentPoint)||currentPoint!=point||
                        !GetCursorPos(out cursor)||cursor!=point||GetForegroundWindow()!=Window||
                        GetAncestor(WindowFromPoint(point),2)!=Window||
                        new[]{1,2,4,16,17,18,91,92}.Any(k=>(GetAsyncKeyState(k)&0x8000)!=0))
                        throw new LoginViewChangedException();
                    var inputs=new[]{new LoginInput{Type=0,MouseFlags=2},new LoginInput{Type=0,MouseFlags=4}};
                    uint sent=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf(typeof(LoginInput)));
                    if(sent!=inputs.Length)
                    {
                        if(sent==1)SendInput(1,new[]{new LoginInput{Type=0,MouseFlags=4}},Marshal.SizeOf(typeof(LoginInput)));
                        throw new System.IO.IOException("SC2 로그인 입력칸 클릭 전달에 실패했습니다.");
                    }
                    if(Trace!=null)Trace("LOGIN_FOREGROUND_FIELD_CLICK;credentialTextSent=false");
                    Thread.Sleep(180);Require();
                }
                finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
            }
            void Deliver(LoginInput[] inputs)
            {
                Require();
                try
                {
                    if(SendInput((uint)inputs.Length,inputs,Marshal.SizeOf(typeof(LoginInput)))!=inputs.Length)
                        throw new System.IO.IOException("SC2 로그인 키 전달에 실패했습니다.");
                }
                finally{Array.Clear(inputs,0,inputs.Length);}
            }
            static LoginInput Virtual(int key,bool up)
            {return new LoginInput {Type=1,Key=(ushort)key,Flags=up?2u:0u};}
            internal void Key(int key,int scan)
            {
                Deliver(new[]{Virtual(key,false),Virtual(key,true)});
                Thread.Sleep(100);Require();
            }
            internal void SubmitForm()
            {
                // No resumable check follows the Enter delivery: once sent,
                // this request must never restart and submit the form again.
                Deliver(new[]{Virtual(13,false),Virtual(13,true)});
                Thread.Sleep(100);
            }
            internal void ClearField()
            {
                // Real keyboard delivery is required by SC2's embedded login
                // browser; posting WM_CHAR reports delivery but does not edit it.
                Deliver(new[]{Virtual(17,false),Virtual(65,false),Virtual(65,true),Virtual(17,true),Virtual(8,false),Virtual(8,true)});
                Thread.Sleep(150);Require();
            }
            internal void Text(string text)
            {
                for(int offset=0;offset<text.Length;offset+=16)
                {
                    int length=Math.Min(16,text.Length-offset);var inputs=new LoginInput[length*2];
                    for(int i=0;i<length;i++)
                    {
                        ushort value=text[offset+i];
                        inputs[i*2]=new LoginInput{Type=1,Scan=value,Flags=4};
                        inputs[i*2+1]=new LoginInput{Type=1,Scan=value,Flags=6};
                    }
                    Deliver(inputs);Thread.Sleep(30);Require();
                }
                Thread.Sleep(250);Require();
            }
        }

        static List<CcmOcrLine> ReadArea(Bitmap image,RectangleF area,string language,bool preservePixels=false)
        {
            area=RectangleF.Intersect(area,new RectangleF(0,0,1280,720));
            var pixels=Rectangle.Round(new RectangleF(area.X*2,area.Y*2,area.Width*2,area.Height*2));
            using(var crop=image.Clone(pixels,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using(var enlarged=new Bitmap(Math.Min(2400,crop.Width*3),Math.Max(1,(int)(crop.Height*Math.Min(2400,crop.Width*3)/(double)crop.Width))))
            {
                using(var g=Graphics.FromImage(enlarged)) {
                    if(preservePixels) {
                        g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    }
                    g.DrawImage(crop,0,0,enlarged.Width,enlarged.Height);
                }
                enlarged.Tag=image.Tag;
                var lines=CcmMenuOcr.ReadLanguage(enlarged,language);float scale=area.Width/1280f;
                foreach(var line in lines){var b=line.Bounds;line.Bounds=new RectangleF(area.Left+b.Left*scale,area.Top+b.Top*scale,b.Width*scale,b.Height*scale);}
                return lines;
            }
        }
        static Frame Read(string root,CcmGameSession session)
        {
            // The embedded login browser may composite its current focus border
            // outside the window-only WGC texture. Prefer the already pinned,
            // foreground/occlusion-verified client frame, as for region menus.
            var captured=CcmContinueNavigator.CapturePinnedForegroundClient(root,session);
            if(captured==null)captured=CcmBackgroundCapture.CaptureClient(root,session);
            using(var raw=captured)
            {
                if(raw==null||raw.Width<640||raw.Height<360)return null;
                var image=new Bitmap(2560,1440);
                try
                {
                    using(var g=Graphics.FromImage(image))g.DrawImage(raw,0,0,2560,1440);
                    CcmMenuOcr.PreserveNativeAspect(image,raw.Size);
                    var fields=CcmLoginGeometry.Fields(image);if(fields.Length!=2){image.Dispose();return null;}
                    var lines=CcmMenuOcr.Read(image);string text=String.Concat(lines.Select(l=>CcmMenuOcr.Compact(l.Text)));
                    if(ServiceConnectionPending(lines)||text.Contains("라이선")||lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="확인"&&l.Bounds.Left>400&&l.Bounds.Right<900))
                    {image.Dispose();return null;}
                    var regions=lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="지역"&&l.Bounds.Right<fields[0].Left-80).ToArray();
                    bool login=lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="로그인"&&l.Bounds.Top>fields[1].Bottom&&l.Bounds.Left>=fields[1].Left&&l.Bounds.Right<=fields[1].Right);
                    if(!login)
                    {
                        var right=ReadArea(image,new RectangleF(fields[0].Left-20,fields[0].Top-20,fields[0].Width+40,200),"ko-KR");
                        login=right.Any(l=>CcmMenuOcr.Compact(l.Text)=="로그인"&&l.Bounds.Top>fields[1].Bottom);
                    }
                    if(regions.Length!=1||!login||Math.Abs(fields[0].Left-fields[1].Left)>3||Math.Abs(fields[0].Width-fields[1].Width)>6)
                    {image.Dispose();return null;}
                    var heading=regions[0].Bounds;
                    // Preserve only the native region strip. Do not retain a
                    // second full-screen image containing account fields.
                    var area=RectangleF.Intersect(new RectangleF(heading.Left-145,heading.Bottom+2,320,38),
                        new RectangleF(0,0,Math.Min(1280,fields[0].Left-24),720));
                    var native=Rectangle.Intersect(new Rectangle(Point.Empty,raw.Size),Rectangle.Round(new RectangleF(
                        area.X*raw.Width/1280f,area.Y*raw.Height/720f,area.Width*raw.Width/1280f,area.Height*raw.Height/720f)));
                    return new Frame {Image=image,Client=raw.Size,Fields=fields,Lines=lines,Region=heading,
                        NativeRegionArea=native,NativeRegion=native.Width>0&&native.Height>0?
                            raw.Clone(native,System.Drawing.Imaging.PixelFormat.Format32bppArgb):null};
                }
                catch{image.Dispose();throw;}
            }
        }
        static Frame ReadMenu(string root,CcmGameSession session,RectangleF region,RectangleF selected,float regionRight)
        {
            // Some native dropdown/compositor layers are not included in a
            // window-only WGC frame. Prefer the existing owner/foreground/
            // occlusion-checked client capture while input is authorized.
            var captured=CcmContinueNavigator.CapturePinnedForegroundClient(root,session);
            string captureMode=captured==null?"background-window":"foreground-client";
            if(captured==null)captured=CcmBackgroundCapture.CaptureClient(root,session);
            using(var raw=captured)
            {
                if(raw==null||raw.Width<640||raw.Height<360)return null;
                var image=new Bitmap(2560,1440);using(var g=Graphics.FromImage(image)) {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(raw,0,0,2560,1440);
                }
                CcmMenuOcr.PreserveNativeAspect(image,raw.Size);
                return new Frame {Image=image,Client=raw.Size,Region=region,RegionSelection=selected,RegionRight=regionRight,RegionCaptureMode=captureMode};
            }
        }
        internal static IntPtr WaitForInitialClientWindow(Func<bool> sameSession,Func<IntPtr> acquire,
            Action verify,CancellationToken token)
        {
            IntPtr window=IntPtr.Zero;
            // Startup can replace the splash HWND long after process creation.
            // This pre-credential wait must not consume active input deadlines.
            CcmForegroundPause.WaitAsync(sameSession,()=>{
                window=acquire();return window!=IntPtr.Zero;
            },verify,token).GetAwaiter().GetResult();
            return window;
        }
        internal static bool ServiceConnectionPending(IEnumerable<CcmOcrLine> observed)
        {
            if(observed==null)return false;
            string text=String.Concat(observed.Select(l=>CcmMenuOcr.Compact(l.Text)));
            return text.Contains("블리자드서비스")&&text.Contains("접속중");
        }
        internal static bool WaitForServiceConnection(Func<bool> pending,Action verify,
            Action wait,CancellationToken token,Action<string> trace)
        {
            bool waited=false;
            while(true)
            {
                token.ThrowIfCancellationRequested();verify();
                if(!pending())
                {
                    if(waited&&trace!=null)trace("LOGIN_SERVICE_CONNECTION_READY;recheckForm=true");
                    return waited;
                }
                if(!waited&&trace!=null)trace("LOGIN_SERVICE_WAITING;automaticCancel=false;offlinePlayClicked=false");
                waited=true;wait();
            }
        }
        internal static Bitmap CapturePreparationFrame(Func<Bitmap> foreground,
            Func<Bitmap> ownWindow,out string mode)
        {
            // Same pinned-session window fallback as Read/ReadMenu. A thrown
            // ownership/capture error is never converted into a fallback.
            var image=foreground();mode="foreground-client";
            if(image!=null)return image;
            image=ownWindow();mode=image==null?"unavailable":"background-window";
            return image;
        }
        static bool ReadServiceConnectionPending(string root,CcmGameSession session)
        {
            string captureMode;
            using(var raw=CapturePreparationFrame(
                ()=>CcmContinueNavigator.CapturePinnedForegroundClient(root,session),
                ()=>CcmBackgroundCapture.CaptureClient(root,session),out captureMode))
            {
                if(raw==null||raw.Width<640||raw.Height<360)return false;
                using(var image=new Bitmap(2560,1440))
                {
                    using(var g=Graphics.FromImage(image))g.DrawImage(raw,0,0,2560,1440);
                    CcmMenuOcr.PreserveNativeAspect(image,raw.Size);
                    return ServiceConnectionPending(CcmMenuOcr.Read(image));
                }
            }
        }

        // Native SC2's region controls can precede its embedded account form.
        // This proof authorizes only the observed region dropdown, never a
        // credential field or an authentication result.
        internal static bool TryPreparationRegionLayout(IEnumerable<CcmOcrLine> observed,
            out RectangleF heading,out RectangleF selected,out string code)
        {
            heading=selected=RectangleF.Empty;code=null;
            if(observed==null)return false;var lines=observed.ToList();
            if(ServiceConnectionPending(lines)||CcmMenuOcr.IsNavigation(lines)||CcmMenuOcr.IsDifficulty(lines)||
                CcmContinueNavigator.HasBlockingMenuDialog(lines)||
                lines.Any(l=>CcmMenuOcr.Compact(l.Text).Contains("블리자드서비스")||
                    CcmMenuOcr.Compact(l.Text)=="오프라인으로플레이"))return false;
            string[] labels={"지역","설정","나가기"};
            var anchors=new List<RectangleF>();
            foreach(string label in labels)
            {
                var found=lines.Where(l=>CcmMenuOcr.Compact(l.Text)==label).ToArray();
                if(found.Length!=1)return false;var r=found[0].Bounds;
                if(r.Width<=0||r.Height<=0||r.Left<0||r.Top<0||r.Right>1280||r.Bottom>720||
                    Single.IsNaN(r.X)||Single.IsNaN(r.Y)||Single.IsNaN(r.Width)||Single.IsNaN(r.Height))return false;
                anchors.Add(r);
            }
            float center=anchors[0].Left+anchors[0].Width/2;
            for(int i=1;i<anchors.Count;i++)
            {
                var r=anchors[i];if(r.Top<=anchors[i-1].Bottom||
                    Math.Abs(r.Left+r.Width/2-center)>Math.Max(16,r.Width))return false;
            }
            // Account management is created by the embedded browser later;
            // the native startup shell already exposes these three controls.
            // If the optional fourth caption exists, it must still be unique
            // and aligned below Exit. Never wait for it to initialize KR.
            var accounts=lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="계정관리").ToArray();
            if(accounts.Length>1)return false;
            if(accounts.Length==1)
            {
                var r=accounts[0].Bounds;
                if(r.Top<=anchors[2].Bottom||r.Width<=0||r.Height<=0||
                    Math.Abs(r.Left+r.Width/2-center)>Math.Max(16,r.Width))return false;
            }
            var region=anchors[0];var candidates=lines.Where(l=>RegionCode(l.Text)!=null&&
                l.Bounds.Left>=Math.Max(0,region.Left-260)&&l.Bounds.Right<=Math.Min(1280,region.Right+220)&&
                l.Bounds.Top>region.Bottom&&l.Bounds.Bottom<anchors[2].Bottom+100).ToArray();
            if(candidates.Length!=1)return false;var pick=candidates[0];
            if(pick.Bounds.Width<=0||pick.Bounds.Height<=0||pick.Bounds.Bottom>=anchors[1].Top||
                pick.Bounds.Top<region.Bottom+1)return false;
            heading=region;selected=pick.Bounds;code=RegionCode(pick.Text);return true;
        }
        sealed class PreparationRegion
        {internal RectangleF Heading,Selected;internal string Code,CaptureMode;internal Size Client;}
        static void MergePreparationLines(List<CcmOcrLine> lines,IEnumerable<CcmOcrLine> extra)
        {
            foreach(var next in extra)
            {
                string token=RegionCode(next.Text)??CcmMenuOcr.Compact(next.Text);
                bool same=lines.Any(old=>{
                    if((RegionCode(old.Text)??CcmMenuOcr.Compact(old.Text))!=token)return false;
                    var overlap=RectangleF.Intersect(old.Bounds,next.Bounds);
                    float area=Math.Min(old.Bounds.Width*old.Bounds.Height,next.Bounds.Width*next.Bounds.Height);
                    return area>0&&overlap.Width*overlap.Height>=area*.5f;
                });
                if(!same)lines.Add(next);
            }
        }
        static void TracePreparationAnchors(Action<string> trace,string view,List<CcmOcrLine> lines)
        {
            if(trace==null)return;
            trace("LOGIN_EARLY_REGION_ANCHORS;view="+view+";region="+
                lines.Count(l=>CcmMenuOcr.Compact(l.Text)=="지역")+";settings="+
                lines.Count(l=>CcmMenuOcr.Compact(l.Text)=="설정")+";exit="+
                lines.Count(l=>CcmMenuOcr.Compact(l.Text)=="나가기")+";accountManagement="+
                lines.Count(l=>CcmMenuOcr.Compact(l.Text)=="계정관리")+
                ";credentialTextLogged=false");
        }
        static void PreparationContrast(Bitmap image,RectangleF area)
        {
            var rect=Rectangle.Round(new RectangleF(area.X*2,area.Y*2,area.Width*2,area.Height*2));
            var bits=image.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var row=new int[rect.Width];
            try {
                for(int y=0;y<rect.Height;y++)
                {
                    var address=IntPtr.Add(bits.Scan0,y*bits.Stride);Marshal.Copy(address,row,0,row.Length);
                    for(int x=0;x<row.Length;x++)
                    {
                        int pixel=row[x],r=(pixel>>16)&255,g=(pixel>>8)&255,blue=pixel&255;
                        bool cyan=g>=45&&blue>=60&&r<230&&blue-r>=12&&g-r>=12;
                        bool white=r>=170&&g>=170&&blue>=170&&Math.Max(r,Math.Max(g,blue))-Math.Min(r,Math.Min(g,blue))<60;
                        row[x]=cyan||white?unchecked((int)0xff000000):unchecked((int)0xffffffff);
                    }
                    Marshal.Copy(row,0,address,row.Length);
                }
            }finally{Array.Clear(row,0,row.Length);image.UnlockBits(bits);}
        }
        internal static List<CcmOcrLine> ReadPreparationRegionFrame(Bitmap image,Action<string> trace=null)
        {
            var full=CcmMenuOcr.Read(image);TracePreparationAnchors(trace,"full",full);
            // Whole-frame vetoes stay authoritative. A crop can never turn
            // a service/authentication dialog or logged-in menu into a target.
            if(ServiceConnectionPending(full)||CcmMenuOcr.IsNavigation(full)||CcmMenuOcr.IsDifficulty(full)||
                CcmContinueNavigator.HasBlockingMenuDialog(full)||
                full.Any(l=>CcmMenuOcr.Compact(l.Text).Contains("블리자드서비스")||
                    CcmMenuOcr.Compact(l.Text)=="오프라인으로플레이"))return full;
            foreach(string label in new[]{"지역","설정","나가기","계정관리"})
                if(full.Count(l=>CcmMenuOcr.Compact(l.Text)==label)>1)return new List<CcmOcrLine>();
            // Core OCR now restores TextAngle to original visible pixels.
            // A complete, coherent full-frame proof needs no recovery crop.
            RectangleF provenHeading,provenSelected;string provenCode;
            if(TryPreparationRegionLayout(full,out provenHeading,out provenSelected,out provenCode))return full;
            var headings=full.Where(l=>CcmMenuOcr.Compact(l.Text)=="지역").ToArray();
            RectangleF anchor;
            if(headings.Length==1)anchor=headings[0].Bounds;
            else
            {
                // A read-only recovery crop may be located by two existing
                // native controls. Its own exact Region heading is mandatory
                // before it can ever authorize input.
                var settings=full.Where(l=>CcmMenuOcr.Compact(l.Text)=="설정").ToArray();
                var exits=full.Where(l=>CcmMenuOcr.Compact(l.Text)=="나가기").ToArray();
                if(settings.Length!=1||exits.Length!=1||settings[0].Bounds.Bottom>=exits[0].Bounds.Top)
                    return new List<CcmOcrLine>();
                anchor=new RectangleF(settings[0].Bounds.Left,Math.Max(0,settings[0].Bounds.Top-80),settings[0].Bounds.Width,10);
            }
            var sidebar=RectangleF.Intersect(new RectangleF(anchor.Left-260,anchor.Top-20,anchor.Width+480,250),
                new RectangleF(0,0,1280,720));
            if(sidebar.Width<8||sidebar.Height<8)return new List<CcmOcrLine>();
            // Reuse the established menu reader's neutral/chroma masks for
            // bright captions hidden by native blue button borders. Keep the
            // native pixel scale first: enlargement can lose small glyphs. Every
            // result remains in this exact capture's corrected pixel space.
            var recovered=new List<CcmOcrLine>();
            MergePreparationLines(recovered,CcmMenuOcr.ReadPanel(image,Rectangle.Round(sidebar),1));
            TracePreparationAnchors(trace,"native-pixels",recovered);
            RectangleF nativeHeading,nativeSelected;string nativeCode;
            if(TryPreparationRegionLayout(recovered,out nativeHeading,out nativeSelected,out nativeCode))return recovered;
            var regionRows=recovered.Where(l=>CcmMenuOcr.Compact(l.Text)=="지역").ToArray();
            if(regionRows.Length==1)
            {
                var r=regionRows[0].Bounds;
                var row=RectangleF.Intersect(new RectangleF(r.Left-145,r.Bottom+2,320,38),new RectangleF(0,0,1280,720));
                if(row.Width>=8&&row.Height>=8)MergePreparationLines(recovered,ReadArea(image,row,"en-US",true));
                RectangleF heading,selected;string code;
                if(TryPreparationRegionLayout(recovered,out heading,out selected,out code))return recovered;
            }

            foreach(bool contrast in new[]{false,true})
            using(var view=contrast?new Bitmap(image):null)
            {
                Bitmap source=view??image;
                if(contrast){source.Tag=image.Tag;PreparationContrast(source,sidebar);}
                // Positive coordinates come from one coherent bounded view.
                var lines=ReadArea(source,sidebar,"ko-KR",true);
                TracePreparationAnchors(trace,contrast?"contrast":"native",lines);
                var local=lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="지역").ToArray();
                if(local.Length!=1)continue;var r=local[0].Bounds;
                var row=RectangleF.Intersect(new RectangleF(r.Left-145,r.Bottom+2,320,38),new RectangleF(0,0,1280,720));
                if(row.Width>=8&&row.Height>=8)MergePreparationLines(lines,ReadArea(source,row,"en-US",true));
                RectangleF heading,selected;string code;
                if(TryPreparationRegionLayout(lines,out heading,out selected,out code))return lines;
            }
            return new List<CcmOcrLine>();
        }
        static PreparationRegion ReadPreparationRegion(string root,CcmGameSession session,Action<string> trace)
        {
            string captureMode;
            using(var raw=CapturePreparationFrame(
                ()=>CcmContinueNavigator.CapturePinnedForegroundClient(root,session),
                ()=>CcmBackgroundCapture.CaptureClient(root,session),out captureMode))
            {
                if(raw==null||raw.Width<640||raw.Height<360)return null;
                using(var image=new Bitmap(2560,1440))
                {
                    using(var g=Graphics.FromImage(image))g.DrawImage(raw,0,0,2560,1440);
                    CcmMenuOcr.PreserveNativeAspect(image,raw.Size);var lines=ReadPreparationRegionFrame(image,trace);
                    RectangleF heading,selected;string code;
                    if(!TryPreparationRegionLayout(lines,out heading,out selected,out code))return null;
                    return new PreparationRegion {Heading=heading,Selected=selected,Code=code,Client=raw.Size,CaptureMode=captureMode};
                }
            }
        }
        static bool SamePreparationTarget(RectangleF first,RectangleF next)
        {
            if(first.Width<=0||first.Height<=0||next.Width<=0||next.Height<=0)return false;
            var overlap=RectangleF.Intersect(first,next);
            float area=Math.Max(first.Width*first.Height,next.Width*next.Height);
            // OCR masks/deskewing may expand glyph edges without moving the
            // physical control. Require stable centers and substantial overlap,
            // never an identical word-box width from two different OCR views.
            return Math.Abs(first.Left+first.Width/2-next.Left-next.Width/2)<=3&&
                Math.Abs(first.Top+first.Height/2-next.Top-next.Height/2)<=3&&
                overlap.Width>0&&overlap.Height>0&&overlap.Width*overlap.Height>=area*.45f;
        }
        internal static bool SamePreparationRegion(RectangleF firstHeading,RectangleF firstSelected,
            string firstCode,Size firstClient,RectangleF nextHeading,RectangleF nextSelected,
            string nextCode,Size nextClient)
        {
            return firstClient==nextClient&&firstCode==nextCode&&
                !String.IsNullOrWhiteSpace(firstCode)&&
                SamePreparationTarget(firstHeading,nextHeading)&&SamePreparationTarget(firstSelected,nextSelected);
        }
        static bool TryPrepareKrBeforeAccountForm(string root,CcmGameSession session,
            InputGate gate,ref bool attempted)
        {
            if(attempted||gate.CredentialsStarted)return false;
            gate.Require();var first=ReadPreparationRegion(root,session,gate.Trace);if(first==null)return false;
            if(first.Code=="KR"){attempted=true;return false;}
            gate.WaitStable();gate.Require();var current=ReadPreparationRegion(root,session,gate.Trace);
            if(current==null)return false;
            bool stable=SamePreparationRegion(first.Heading,first.Selected,first.Code,first.Client,
                current.Heading,current.Selected,current.Code,current.Client);
            if(current.CaptureMode!=first.CaptureMode||!stable)
            {
                if(gate.Trace!=null)gate.Trace("LOGIN_EARLY_REGION_PROOF_CHANGED;captureSame="+
                    (current.CaptureMode==first.CaptureMode)+";layoutStable="+stable+
                    ";clientSame="+(current.Client==first.Client)+";regionSame="+(current.Code==first.Code));
                return false;
            }
            attempted=true;
            if(gate.Trace!=null)gate.Trace("LOGIN_EARLY_REGION_SOURCE;code="+current.Code+
                ";client="+current.Client+";capture="+current.CaptureMode+";credentialsAccessed=false;formNotRequired=true");
            using(var existing=ReadMenu(root,session,current.Heading,current.Selected,
                Math.Min(1280,current.Heading.Right+220)))
            {
                if(existing==null||existing.Client!=current.Client)return false;
                var open=RegionChoices(existing);
                if(open.Length>1)throw new System.IO.IOException("KR 지역 항목이 여러 곳에 표시되어 준비 입력을 중단했습니다.");
                if(open.Length==1)
                {
                    gate.Click(open[0].Bounds,existing.Client);
                    if(gate.Trace!=null)gate.Trace("LOGIN_EARLY_KR_SELECTION_REQUESTED;credentialsAccessed=false;authenticationNotInferred=true;dropdownAlreadyOpen=true");
                    return true;
                }
            }
            gate.Click(current.Selected,current.Client);gate.WaitStable();
            for(int attempt=0;attempt<4;attempt++)
            {
                gate.Require();
                using(var menu=ReadMenu(root,session,current.Heading,current.Selected,
                    Math.Min(1280,current.Heading.Right+220)))
                {
                    if(menu!=null&&menu.Client==current.Client)
                    {
                        var choices=RegionChoices(menu);
                        if(choices.Length>1)throw new System.IO.IOException("KR 지역 항목이 여러 곳에 표시되어 준비 입력을 중단했습니다.");
                        if(choices.Length==1)
                        {
                            gate.Require();gate.Click(choices[0].Bounds,menu.Client);
                            if(gate.Trace!=null)gate.Trace("LOGIN_EARLY_KR_SELECTION_REQUESTED;credentialsAccessed=false;authenticationNotInferred=true");
                            return true;
                        }
                    }
                }
                Thread.Sleep(200);
            }
            // Leave an unproven dropdown for the normal, freshly observed
            // form flow. Never toggle it again or enter credentials here.
            if(gate.Trace!=null)gate.Trace("LOGIN_EARLY_REGION_DEFERRED;credentialsAccessed=false;openerNotRepeated=true");
            return false;
        }

        static bool WaitInitialForm(string root,CcmGameSession session,InputGate gate)
        {
            var clock=CcmActiveClock.StartNew();
            long nextServiceProbe=0,nextDetailedMenuProbe=0,nextRegionProbe=0;
            bool earlyRegionAttempted=false;
            int formProbes=0,serviceProbes=0,fastMenuProbes=0,detailedMenuProbes=0;
            long formMs=0,serviceMs=0,menuMs=0;
            try {
            // Pre-credential Blizzard startup/service preparation may exceed 90 seconds on a cold client.
            // Keep a bounded observation wait; active input phases retain their shorter limits.
            while(clock.ElapsedMilliseconds<300000)
            {
                gate.Token.ThrowIfCancellationRequested();gate.Verify();
                if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(root)))
                    throw new System.IO.IOException("SC2 준비 중 실행 프로세스가 바뀌었습니다. 계정 정보를 보내지 않았습니다.");
                // Loading may recreate the HWND or return focus to its owner.
                // Rebind only before the first credential is ever transmitted.
                gate.Window=CcmContinueNavigator.AcquireDirectLoginWindow(root,session);
                if(gate.Window==IntPtr.Zero)
                {
                    if(gate.Trace!=null)gate.Trace("LOGIN_CLIENT_WINDOW_PREPARING;credentialsNotSent=true");
                    gate.Window=WaitForInitialClientWindow(
                        ()=>CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(root)),
                        ()=>CcmContinueNavigator.AcquireDirectLoginWindow(root,session),
                        gate.Verify,gate.Token);
                    continue;
                }
                gate.Require();
                var probeTime=Stopwatch.StartNew();++formProbes;
                using(var frame=Read(root,session)) {
                    formMs+=probeTime.ElapsedMilliseconds;
                    if(frame!=null){gate.WaitStable();gate.Require();return true;}
                }
                // Connecting is not a failure. Never select offline play or
                // cancel it: observe until it finishes, then recheck the form.
                if(clock.ElapsedMilliseconds>=nextServiceProbe)
                {
                    nextServiceProbe=clock.ElapsedMilliseconds+4000;probeTime.Restart();++serviceProbes;
                    bool waited=WaitForServiceConnection(
                        ()=>ReadServiceConnectionPending(root,session),gate.Verify,
                        ()=>Thread.Sleep(1000),gate.Token,gate.Trace);
                    serviceMs+=probeTime.ElapsedMilliseconds;
                    if(waited)
                    {
                        // Verified connection time does not exhaust the form
                        // initialization budget. Explicit user cancellation,
                        // client identity and selection checks remain active.
                        clock=CcmActiveClock.StartNew();
                        nextServiceProbe=nextDetailedMenuProbe=nextRegionProbe=0;
                        continue;
                    }
                }
                if(!earlyRegionAttempted&&CcmDirectLoginStore.PreferredRegion=="KR"&&clock.ElapsedMilliseconds>=nextRegionProbe)
                {
                    nextRegionProbe=clock.ElapsedMilliseconds+4000;
                    if(TryPrepareKrBeforeAccountForm(root,session,gate,ref earlyRegionAttempted))
                    {Thread.Sleep(300);continue;}
                }
                bool detailed=clock.ElapsedMilliseconds>=nextDetailedMenuProbe;
                if(detailed){nextDetailedMenuProbe=clock.ElapsedMilliseconds+10000;++detailedMenuProbes;}
                else ++fastMenuProbes;
                probeTime.Restart();
                var menu=CcmContinueNavigator.ReadBackgroundStartupMenu(root,session,detailed);
                menuMs+=probeTime.ElapsedMilliseconds;
                if(CcmContinueNavigator.IsAuthenticatedDirectMenu(menu))return false;
                Thread.Sleep(300);
            }
            throw new System.IO.IOException("SC2 로그인 화면이 준비되지 않았습니다. 계정 정보를 보내지 않았습니다.");
            } finally {
                if(gate.Trace!=null)gate.Trace("LOGIN_STARTUP_PROBES;forms="+formProbes+";service="+serviceProbes+
                    ";fastMenus="+fastMenuProbes+";detailedMenus="+detailedMenuProbes+
                    ";formMs="+formMs+";serviceMs="+serviceMs+";menuMs="+menuMs);
            }
        }
        static Frame WaitForm(string root,CcmGameSession session,InputGate gate)
        {
            var timer=CcmActiveClock.StartNew();
            while(timer.ElapsedMilliseconds<20000)
            {
                gate.Require();var frame=Read(root,session);if(frame!=null)return frame;
                Thread.Sleep(200);
            }
            throw new System.IO.IOException("지역 선택 후 로그인 입력칸이 준비되지 않아 계정 정보를 보내지 않았습니다.");
        }
        static string RegionCode(string value)
        {
            string code=CcmMenuOcr.Compact(value);
            if(code=="kr"||code=="한국"||code=="대한민국")return "KR";
            if(code=="us"||code=="ljs")return "US";
            if(code=="eu")return "EU";if(code=="cn")return "CN";if(code=="sea")return "SEA";
            // OCR can combine a dropdown's country code and localized name.
            // Require a complete explicit code token; "KRONOS" is not KR.
            var labelled=System.Text.RegularExpressions.Regex.Match(value??"",
                @"(?:^|\()\s*(KR|US|EU|CN|SEA)(?=$|[\s\-·\)]|[가-힣])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return labelled.Success?labelled.Groups[1].Value.ToUpperInvariant():null;
        }
        static CcmOcrLine SelectedRegion(Frame frame)
        {
            var r=frame.Region;
            var area=RectangleF.Intersect(new RectangleF(r.Left-145,r.Bottom+2,320,38),
                new RectangleF(0,0,Math.Min(1280,frame.Fields[0].Left-24),720));
            var lines=ReadArea(frame.Image,area,"en-US")
                .Where(l=>RegionCode(l.Text)!=null).OrderBy(l=>l.Bounds.Top).ToArray();
            if(lines.Length!=0)return lines[0];
            // Preserve the strict selected KR receipt. Re-read the bounded blue
            // code with the same proven region contrast used by the dropdown,
            // rather than interpreting an ambiguous glyph as KR.
            var source=Rectangle.Round(new RectangleF(area.X*2,area.Y*2,area.Width*2,area.Height*2));
            if(source.Width<=0||source.Height<=0)return null;
            // Small window fonts can lose R's diagonal in smooth resampling.
            // Preserve original color pixels once before the contrast passes.
            // All passes still require an exact country code; KA is not KR.
            foreach(bool contrast in new[]{false,true})
            foreach(int zoom in contrast?new[]{1,2,3}:new[]{3})
            using(var crop=frame.Image.Clone(source,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using(var enlarged=new Bitmap(crop.Width*zoom,crop.Height*zoom))
            {
                if(contrast)
                {
                var bits=crop.LockBits(new Rectangle(Point.Empty,crop.Size),
                    System.Drawing.Imaging.ImageLockMode.ReadWrite,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var row=new int[crop.Width];
                try
                {
                    for(int y=0;y<crop.Height;y++)
                    {
                        var address=IntPtr.Add(bits.Scan0,y*bits.Stride);Marshal.Copy(address,row,0,row.Length);
                        for(int x=0;x<row.Length;x++)
                        {
                            int pixel=row[x],red=(pixel>>16)&255,green=(pixel>>8)&255,blue=pixel&255;
                            bool glyph=green>=45&&blue>=60&&red<230&&blue-red>=12&&green-red>=12;
                            row[x]=glyph?unchecked((int)0xff000000):unchecked((int)0xffffffff);
                        }
                        Marshal.Copy(row,0,address,row.Length);
                    }
                }
                finally {Array.Clear(row,0,row.Length);crop.UnlockBits(bits);}
                }
                using(var graphics=Graphics.FromImage(enlarged))
                {
                    graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    graphics.DrawImage(crop,new Rectangle(Point.Empty,enlarged.Size));
                }
                enlarged.Tag=frame.Image.Tag;
                var known=CcmMenuOcr.ReadLanguage(enlarged,"en-US")
                    .Where(l=>RegionCode(l.Text)!=null).OrderBy(l=>l.Bounds.Top).ToArray();
                if(known.Length==0)continue;
                var selected=known[0];var bounds=selected.Bounds;float scale=area.Width/1280f;
                selected.Bounds=new RectangleF(area.Left+bounds.Left*scale,area.Top+bounds.Top*scale,
                    bounds.Width*scale,bounds.Height*scale);
                return selected;
            }
            return null;
        }
        // A prior verified glyph box locates the selected-code control, not
        // its value. Read only fresh native pixels at that location. No
        // ambiguous aliases, inferred selection, or cached code can pass.
        static string ExactRegionGlyph(string value)
        {
            string code=CcmMenuOcr.Compact(value);
            return code=="kr"||code=="us"||code=="eu"||code=="cn"||code=="sea"?
                code.ToUpperInvariant():null;
        }
        static string ReadRegionGlyph(Bitmap native,Rectangle glyph)
        {
            if(native==null||glyph.Width<3||glyph.Height<3||!new Rectangle(Point.Empty,native.Size).Contains(glyph))return null;
            var votes=new HashSet<string>(StringComparer.Ordinal);
            // Render the narrowly cropped native glyphs at OCR-friendly
            // scale. Distinct color and contrast reads may recover lost
            // diagonals, but conflicting exact labels are always rejected.
            foreach(int mode in new[]{0,1,2})
            using(var crop=native.Clone(glyph,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using(var enlarged=new Bitmap(crop.Width*4+32,crop.Height*4+32))
            {
                if(mode==2)
                {
                    for(int y=0;y<crop.Height;y++)for(int x=0;x<crop.Width;x++)
                    {
                        var p=crop.GetPixel(x,y);
                        bool bright=p.G>=100&&p.B>=125&&p.G+p.B>=255&&p.R>=45;
                        crop.SetPixel(x,y,bright?Color.Black:Color.White);
                    }
                }
                using(var g=Graphics.FromImage(enlarged))
                {
                    g.Clear(mode==2?Color.White:Color.FromArgb(6,18,32));
                    g.InterpolationMode=mode==1?System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic:
                        System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(crop,new Rectangle(16,16,crop.Width*4,crop.Height*4));
                }
                var lines=CcmMenuOcr.ReadLanguage(enlarged,"en-US");
                // Only a single, complete two/three-letter code in the
                // isolated label is accepted. Never use menu-row aliases.
                if(lines.Count!=1)continue;
                string exact=ExactRegionGlyph(lines[0].Text);
                if(exact!=null)votes.Add(exact);
            }
            if(votes.Count!=0)return votes.Count==1?votes.Single():null;
            // SC2's narrow client can render the selected code in an unusually
            // wide seven-pixel-high typeface. The actual KR witness read as KA
            // or KP at the original aspect. Isolate its bright ink and read
            // two independent vertical normalizations of those same pixels.
            // This is not an alias table: both reads must explicitly agree.
            using(var crop=native.Clone(glyph,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                int left=crop.Width,top=crop.Height,right=-1,bottom=-1;
                for(int y=0;y<crop.Height;y++)for(int x=0;x<crop.Width;x++)
                {
                    var p=crop.GetPixel(x,y);bool ink=p.R>=45&&p.G>=100&&p.B>=100;
                    crop.SetPixel(x,y,ink?Color.Black:Color.White);
                    if(ink){left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);}
                }
                if(right<left||bottom<top)return null;
                int width=right-left+1,height=bottom-top+1;
                if(height<4||width<height*1.8f||width>height*5f)return null;
                var inkBox=Rectangle.FromLTRB(left,top,right+1,bottom+1);inkBox.Inflate(2,2);
                inkBox=Rectangle.Intersect(inkBox,new Rectangle(Point.Empty,crop.Size));
                string first=null;
                foreach(int vertical in new[]{6,8})
                using(var enlarged=new Bitmap(inkBox.Width*4+40,inkBox.Height*vertical+40))
                {
                    using(var g=Graphics.FromImage(enlarged))
                    {
                        g.Clear(Color.White);g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                        g.DrawImage(crop,new Rectangle(20,20,inkBox.Width*4,inkBox.Height*vertical),inkBox,GraphicsUnit.Pixel);
                    }
                    var lines=CcmMenuOcr.ReadLanguage(enlarged,"en-US");
                    string exact=lines.Count==1?ExactRegionGlyph(lines[0].Text):null;
                    if(exact==null||(first!=null&&first!=exact))return null;
                    first=exact;
                }
                return first;
            }
        }
        static string ReadSelectedRegionHint(Frame frame,RectangleF previousHeading,RectangleF previousGlyph,Size previousClient)
        {
            if(frame==null||frame.NativeRegion==null||frame.Client!=previousClient||
                !SamePreparationTarget(previousHeading,frame.Region)||previousGlyph.IsEmpty||
                previousGlyph.Width<3||previousGlyph.Width>80||previousGlyph.Height<3||previousGlyph.Height>30)return null;
            var hint=previousGlyph;
            hint.Offset(frame.Region.Left-previousHeading.Left,frame.Region.Top-previousHeading.Top);
            hint.Inflate(5,4);
            var pixels=Rectangle.Round(new RectangleF(hint.X*frame.Client.Width/1280f,
                hint.Y*frame.Client.Height/720f,hint.Width*frame.Client.Width/1280f,hint.Height*frame.Client.Height/720f));
            if(!frame.NativeRegionArea.Contains(pixels))return null;
            pixels.Offset(-frame.NativeRegionArea.X,-frame.NativeRegionArea.Y);
            return ReadRegionGlyph(frame.NativeRegion,pixels);
        }
        static string DropdownRegionCode(string value)
        {
            string exact=RegionCode(value);if(exact!=null)return exact;
            string token=CcmMenuOcr.Compact(value);
            // Exact glyph readings observed in the real 4K cyan dropdown.
            // KR's ambiguous glyph is accepted only by the three-row geometry
            // proof below, never as a standalone selected-region receipt.
            if(token=="lfs"||token=="ijs"||token=="ljs")return "US";
            if(token=="elj"||token=="eij")return "EU";
            if(token=="kä"||token=="ka")return "KR";
            return null;
        }
        static CcmOcrLine[] VerifiedKrRegionRows(List<CcmOcrLine> lines)
        {
            return lines.Where(kr=>{
                if(RegionCode(kr.Text)=="KR")return true;
                if(DropdownRegionCode(kr.Text)!="KR")return false;
                float ky=kr.Bounds.Top+kr.Bounds.Height/2;
                foreach(var eu in lines.Where(l=>DropdownRegionCode(l.Text)=="EU"))
                {
                    float ey=eu.Bounds.Top+eu.Bounds.Height/2,gap=ky-ey;
                    float height=Math.Max(kr.Bounds.Height,eu.Bounds.Height);
                    float column=Math.Max(8,Math.Max(kr.Bounds.Width,eu.Bounds.Width)*.7f);
                    if(gap<height*.8f||gap>height*3.5f||Math.Abs(kr.Bounds.Left-eu.Bounds.Left)>column)continue;
                    if(lines.Any(us=>DropdownRegionCode(us.Text)=="US"&&
                        Math.Abs(us.Bounds.Left-eu.Bounds.Left)<=column&&
                        Math.Abs(ey-(us.Bounds.Top+us.Bounds.Height/2)-gap)<=Math.Max(3,gap*.25f)))return true;
                }
                return false;
            }).ToArray();
        }
        static List<CcmOcrLine> ReadRegionColumn(Bitmap image,RectangleF area,out List<string> shortLabels)
        {
            // Preserve glyph scale while scanning the whole available column.
            // Overlapping tiles prevent either clipping a right-hand dropdown
            // or shrinking two distinct rows into one uncertain OCR result.
            float width=Math.Min(320,area.Width);
            int count=Math.Max(1,(int)Math.Ceiling((area.Width-width)/240)+1);
            var found=new List<CcmOcrLine>();shortLabels=new List<string>();
            for(int i=0;i<count;i++)
            {
                float left=area.Left+(count==1?0:(area.Width-width)*i/(count-1));
                foreach(var line in ReadArea(image,new RectangleF(left,area.Top,width,area.Height),"en-US",true))
                {
                    string token=CcmMenuOcr.Compact(line.Text);
                    if(token.Length>=1&&token.Length<=4&&token.All(Char.IsLetter)&&shortLabels.Count<24)
                        shortLabels.Add(token+"@"+line.Bounds);
                    string code=DropdownRegionCode(line.Text);if(code==null)continue;
                    bool duplicate=found.Any(previous=>{
                        if(DropdownRegionCode(previous.Text)!=code)return false;
                        var overlap=RectangleF.Intersect(previous.Bounds,line.Bounds);
                        float minimum=Math.Min(previous.Bounds.Width*previous.Bounds.Height,line.Bounds.Width*line.Bounds.Height);
                        bool sameGlyph=minimum>0&&overlap.Width*overlap.Height>=minimum*.6f&&Math.Abs(previous.Bounds.Top-line.Bounds.Top)<5;
                        string first=CcmMenuOcr.Compact(previous.Text),second=CcmMenuOcr.Compact(line.Text);
                        bool firstName=first=="한국"||first=="대한민국",secondName=second=="한국"||second=="대한민국";
                        // A code and its localized name may be split/wrapped
                        // within the same option. Two explicit KR code rows
                        // remain distinct and therefore still fail uniqueness.
                        bool namePart=firstName!=secondName&&Math.Abs(previous.Bounds.Left-line.Bounds.Left)<160&&
                            Math.Abs(previous.Bounds.Top-line.Bounds.Top)<Math.Max(previous.Bounds.Height,line.Bounds.Height)*2;
                        return sameGlyph||namePart;
                    });
                    if(!duplicate)found.Add(line);
                }
            }
            return found;
        }
        static CcmOcrLine[] VerifiedRegionRows(List<CcmOcrLine> lines,string desired)
        {return desired=="KR"?VerifiedKrRegionRows(lines):lines.Where(l=>RegionCode(l.Text)==desired).ToArray();}
        static CcmOcrLine[] RegionChoices(Frame frame,string desired="KR")
        {
            // Follow the observed region control, not a narrow rectangle to
            // the left of the "Region" heading. Native layouts can center or
            // right-align dropdown labels at any client size. This bounded
            // left-panel area excludes the account/password input column.
            var anchor=frame.RegionSelection.IsEmpty?frame.Region:frame.RegionSelection;
            float left=Math.Max(0,anchor.Left-140);
            float right=frame.RegionRight>0?Math.Min(1280,frame.RegionRight):Math.Min(1280,anchor.Right+140);
            // The menu may extend to the right of its selected text. Observe
            // its entire available column up to the independently detected
            // account-field boundary, rather than choosing another fixed width.
            var area=RectangleF.Intersect(new RectangleF(left,anchor.Top-125,
                Math.Max(0,right-left),285),new RectangleF(0,0,1280,720));
            if(area.Width<8||area.Height<8)return new CcmOcrLine[0];
            List<string> plainLabels;
            var plainLines=ReadRegionColumn(frame.Image,area,out plainLabels);
            frame.RegionChoiceDiagnostic="area="+area+";codes="+String.Join(",",plainLines.Where(l=>DropdownRegionCode(l.Text)!=null).Select(l=>DropdownRegionCode(l.Text)+"@"+l.Bounds))+";shortRegionLabels="+String.Join(",",plainLabels);
            var plain=VerifiedRegionRows(plainLines,desired);
            if(plain.Length!=0)return plain;
            // A small window gives country codes only a few screen pixels.
            // Re-read the observed code column at its own glyph scale rather
            // than shrinking it into a wide panel full of unrelated controls.
            var codeArea=RectangleF.Intersect(area,new RectangleF(
                Math.Max(0,anchor.Left-Math.Max(12,anchor.Width)),
                anchor.Top-Math.Max(12,anchor.Height*2),
                Math.Max(100,Math.Min(300,anchor.Width*10)),
                Math.Max(160,Math.Min(300,anchor.Height*24))));
            if(codeArea.Width>=8 && codeArea.Height>=8) {
                List<string> labels;
                var focused=ReadRegionColumn(frame.Image,codeArea,out labels);
                frame.RegionChoiceDiagnostic+=";focusedArea="+codeArea+";focusedLabels="+String.Join(",",labels);
                var verified=VerifiedRegionRows(focused,desired);if(verified.Length!=0)return verified;
            }
            using(var mask=new Bitmap(frame.Image))
            {
                mask.Tag=frame.Image.Tag;
                var rect=Rectangle.Round(new RectangleF(area.X*2,area.Y*2,area.Width*2,area.Height*2));
                var bits=mask.LockBits(rect,System.Drawing.Imaging.ImageLockMode.ReadWrite,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var row=new int[rect.Width];
                try
                {
                    for(int y=0;y<rect.Height;y++)
                    {
                        var address=IntPtr.Add(bits.Scan0,y*bits.Stride);
                        Marshal.Copy(address,row,0,row.Length);
                        for(int x=0;x<row.Length;x++)
                        {
                            int pixel=row[x],r=(pixel>>16)&255,g=(pixel>>8)&255,blue=pixel&255;
                            bool cyan=g>=45&&blue>=60&&r<230&&blue-r>=12&&g-r>=12;
                            bool white=r>=170&&g>=170&&blue>=170&&
                                Math.Max(r,Math.Max(g,blue))-Math.Min(r,Math.Min(g,blue))<60;
                            bool glyph=cyan||white;
                            row[x]=glyph?unchecked((int)0xff000000):unchecked((int)0xffffffff);
                        }
                        Marshal.Copy(row,0,address,row.Length);
                    }
                }
                finally {Array.Clear(row,0,row.Length);mask.UnlockBits(bits);}
                List<string> maskedLabels;
                var masked=ReadRegionColumn(mask,area,out maskedLabels);
                frame.RegionChoiceDiagnostic+=";contrastCodes="+String.Join(",",masked.Where(l=>DropdownRegionCode(l.Text)!=null).Select(l=>DropdownRegionCode(l.Text)+"@"+l.Bounds))+";shortContrastLabels="+String.Join(",",maskedLabels);
                var verified=VerifiedRegionRows(masked,desired);if(verified.Length!=0)return verified;
                if(codeArea.Width>=8 && codeArea.Height>=8) {
                    List<string> labels;
                    var focused=ReadRegionColumn(mask,codeArea,out labels);
                    frame.RegionChoiceDiagnostic+=";focusedContrastLabels="+String.Join(",",labels);
                    return VerifiedRegionRows(focused,desired);
                }
                return verified;
            }
        }
        static bool Focused(Frame frame,int field)
        {
            var r=frame.Fields[field];r.Inflate(4,4);
            return CcmLoginGeometry.FocusBands(frame.Image).Any(b=>r.Contains(b)&&b.Width>frame.Fields[field].Width*.8);
        }
        static string AccountText(Frame frame)
        {
            var r=frame.Fields[0];r.Inflate(-2,-2);
            return String.Concat(ReadArea(frame.Image,r,"en-US").Select(l=>l.Text))
                .Replace(" ","").Replace("\t","").Replace("|","").Trim();
        }
        static bool AccountMatches(Frame frame,string registered)
        {
            if(frame==null||String.IsNullOrEmpty(registered))return false;
            if(AccountOcrCompatible(AccountText(frame),registered))return true;
            // Re-read only the observed account field with alternate sampling.
            // No fuzzy account expansion, ID overwrite, clipboard, or logging.
            var area=frame.Fields[0];area.Inflate(-2,-2);
            var source=Rectangle.Intersect(new Rectangle(area.X*2,area.Y*2,
                area.Width*2,area.Height*2),new Rectangle(Point.Empty,frame.Image.Size));
            if(source.Width<=0||source.Height<=0)return false;
            // Fractional resampling preserves punctuation that integer scaling can lose.
            foreach(float factor in new[]{1f,1.5f,2f,4f})
            using(var crop=new Bitmap(Math.Min(2400,(int)(source.Width*factor)),(int)(source.Height*factor)))
            {
                using(var graphics=Graphics.FromImage(crop))
                {
                    graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    graphics.DrawImage(frame.Image,new Rectangle(Point.Empty,crop.Size),source,GraphicsUnit.Pixel);
                }
                string observed=String.Concat(CcmMenuOcr.ReadLanguage(crop,"en-US")
                    .Select(l=>l.Text)).Replace(" ","").Replace("\t","").Replace("|","").Trim();
                if(AccountOcrCompatible(observed,registered))return true;
            }
            return false;
        }
        internal static void ClickPinnedControl(string root,CcmGameSession session,RectangleF target,Size client,Action verify)
        {
            var gate=new InputGate {Root=root,Session=session,Window=CcmContinueNavigator.AcquireDirectLoginWindow(root,session),Verify=verify??(()=>{}),Token=CancellationToken.None};
            gate.WaitStable();gate.Click(target,client);
        }
        internal static bool AccountOcrCompatible(string observed,string registered)
        {
            if(String.IsNullOrEmpty(observed)||String.IsNullOrEmpty(registered))return false;
            // The typed value remains the registered string, unchanged. This
            // only tolerates OCR's demonstrated tiny-font glyph ambiguities;
            // normal authentication still independently validates that pair.
            Func<string,string> visual=value=>value.Replace("I","l").Replace("|","l").Replace("1","l")
                .ToLowerInvariant().Replace("rn","m");
            return String.Equals(visual(observed),visual(registered),StringComparison.Ordinal);
        }
        internal static bool Submit(string root,CcmGameSession session,Action verify,CancellationToken token,Action<string> trace)
        {
            var sizing=new LoginSizeLease();
            try {while(true)
            {
                token.ThrowIfCancellationRequested();verify();
                try {return SubmitOnce(root,session,verify,token,trace,sizing);}
                catch(LoginViewChangedException)
                {if(trace!=null)trace("LOGIN_LAYOUT_RECHECK;submissionNotRepeated=true");}
            }}finally{sizing.Restore(root,session,trace);}
        }
        static void FocusField(string root,CcmGameSession session,InputGate gate,int field)
        {
            for(int attempt=0;attempt<3;attempt++)
            {
                using(var current=WaitForm(root,session,gate))gate.ClickField(current.Fields[field],current.Client);
                // Observe repaint completion without sending extra input. A
                // rejected focus proof never permits credential entry.
                for(int observation=0;observation<3;observation++)
                {
                    using(var current=WaitForm(root,session,gate))
                    {
                        bool focused=Focused(current,field);gate.Require();
                        if(gate.Trace!=null)gate.Trace("LOGIN_FIELD_FOCUS_PROOF;field="+field+
                            ";attempt="+(attempt+1)+";observation="+(observation+1)+
                            ";focused="+focused+";client="+current.Client+
                            ";fieldBounds="+current.Fields[field]);
                        if(focused)return;
                    }
                    Thread.Sleep(150);
                }
            }
            throw new System.IO.IOException("현재 SC2 창의 로그인 입력칸을 확인하지 못했습니다.");
        }
        static bool SubmitOnce(string root,CcmGameSession session,Action verify,CancellationToken token,Action<string> trace,LoginSizeLease sizing)
        {
            string desiredRegion=CcmDirectLoginStore.PreferredRegion;
            token.ThrowIfCancellationRequested();verify();
            IntPtr hwnd=IntPtr.Zero;
            var gate=new InputGate {Root=root,Session=session,Window=hwnd,Verify=verify,Token=token,Trace=trace};
            // Wait for a real form before locking down the input phase.
            if(!WaitInitialForm(root,session,gate))return false;
            trace("LOGIN_RENDERED_FORM_VERIFIED");
            using(var frame=WaitForm(root,session,gate))
            {
                if(frame==null)throw new System.IO.IOException("로그인 화면이 변경되어 입력하지 않았습니다.");
                if(sizing.Enlarge(gate,frame.Client))throw new LoginViewChangedException();
                var selected=SelectedRegion(frame);
                // OCR can finish after another window covered the form. Recheck
                // the pinned input target before accepting or rejecting its result.
                gate.Require();
                if(selected==null) {
                    trace("LOGIN_REGION_VIEW_PREPARING;inputSent=false;credentialAccess=false");
                    Thread.Sleep(800);
                    return false;
                }
                if(RegionCode(selected.Text)!=desiredRegion)
                {
                    frame.RegionSelection=selected.Bounds;frame.RegionRight=frame.Fields[0].Left-24;
                    trace("LOGIN_REGION_SOURCE code="+RegionCode(selected.Text)+";heading="+frame.Region+";selected="+selected.Bounds+";client="+frame.Client);
                    var openChoices=RegionChoices(frame,desiredRegion);
                    trace("LOGIN_REGION_INITIAL count="+openChoices.Length+";"+frame.RegionChoiceDiagnostic);
                    if(openChoices.Length>1)throw new System.IO.IOException(desiredRegion+" 지역 항목이 여러 곳에 표시되어 입력하지 않았습니다.");
                    if(openChoices.Length==1)
                    {
                        trace("LOGIN_REGION_MENU_ALREADY_OPEN;uniqueKr=true");
                        gate.Click(openChoices[0].Bounds,frame.Client);
                    }
                    else {
                    gate.Click(selected.Bounds,frame.Client);
                    bool regionClicked=false;
                    // Observe a fresh settled dropdown. Never repeatedly toggle
                    // its opener or reuse pixels captured mid-animation.
                    gate.WaitStable();
                    for(int attempt=0;attempt<4;attempt++)
                    {
                        gate.Require();
                        using(var menu=ReadMenu(root,session,frame.Region,selected.Bounds,frame.Fields[0].Left-24))
                        {
                            if(menu!=null)
                            {
                                var choices=RegionChoices(menu,desiredRegion);
                                trace("LOGIN_REGION_MENU attempt="+attempt+";capture="+menu.RegionCaptureMode+";count="+choices.Length+";"+menu.RegionChoiceDiagnostic);
                                if(choices.Length>1)throw new System.IO.IOException(desiredRegion+" 지역 항목이 여러 곳에 표시되어 입력하지 않았습니다.");
                                if(choices.Length==1){gate.Click(choices[0].Bounds,menu.Client);regionClicked=true;break;}
                            }
                        }
                        Thread.Sleep(200);
                    }
                    if(!regionClicked)throw new System.IO.IOException(desiredRegion+" 지역 항목을 유일하게 확인하지 못했습니다.");
                    }
                }
            }
            bool koreanRegionVerified=false;
            RectangleF verifiedHeading=RectangleF.Empty,verifiedGlyph=RectangleF.Empty;
            Size verifiedClient=Size.Empty;
            for(int attempt=0;attempt<4&&!koreanRegionVerified;attempt++)
            {
                gate.Require();
                using(var frame=WaitForm(root,session,gate))
                {
                    var selected=SelectedRegion(frame);
                    string observed=RegionCode((selected??new CcmOcrLine()).Text);
                    trace("LOGIN_REGION_SELECTION_PROOF;attempt="+(attempt+1)+";code="+
                        (observed??"Unknown")+";client="+frame.Client);
                    koreanRegionVerified=observed==desiredRegion;
                    if(koreanRegionVerified&&selected!=null)
                    {verifiedHeading=frame.Region;verifiedGlyph=selected.Bounds;verifiedClient=frame.Client;}
                }
                // Repaint observation only: do not re-click the region option.
                if(!koreanRegionVerified)Thread.Sleep(200);
            }
            if(!koreanRegionVerified)
                throw new System.IO.IOException(desiredRegion+" 지역 선택을 확인하지 못해 계정 정보를 보내지 않았습니다.");
            trace(desiredRegion=="KR"?"LOGIN_KR_REGION_VERIFIED":"LOGIN_US_REGION_VERIFIED");
            using(var account=CcmDirectLoginStore.Read(CcmDirectLoginStore.DefaultPath))
            {
                gate.Require();
                if(account.Region!=desiredRegion)throw new System.IO.IOException("접속 지역 설정이 바뀌었습니다. 계정 정보를 보내지 않았습니다.");
                gate.CredentialsStarted=true;
                if(!account.AccountRemembered)
                {
                    FocusField(root,session,gate,0);
                    gate.ClearField();gate.Text(account.Email);
                    // Blur the account field so its caret cannot become an OCR glyph.
                    gate.Key(9,15);
                }
                else
                {
                    trace("LOGIN_ACCOUNT_ENTRY_SKIPPED;remembered=true");
                    // Move the caret away without editing the remembered ID.
                    FocusField(root,session,gate,1);
                }
                bool passwordFocused=false;
                using(var frame=WaitForm(root,session,gate))
                {
                    if(frame==null||!AccountMatches(frame,account.Email))
                        throw new System.IO.IOException("계정 입력 확인에 실패해 비밀번호를 보내지 않았습니다.");
                    trace(account.AccountRemembered?"LOGIN_REMEMBERED_ACCOUNT_VISUALLY_COMPATIBLE":"LOGIN_REGISTERED_ACCOUNT_TYPED_AND_VISUALLY_COMPATIBLE");
                    passwordFocused=Focused(frame,1);
                }
                if(!passwordFocused)FocusField(root,session,gate,1);
                gate.ClearField();gate.Text(account.Password);
                bool submissionVerified=false;
                // CEF may repaint while the password's masked glyphs settle.
                // Retry observation only; never retype or submit on a failed proof.
                for(int attempt=0;attempt<3&&!submissionVerified;attempt++)
                {
                    gate.Require();
                    using(var frame=WaitForm(root,session,gate))
                    {
                        bool form=frame!=null;
                        bool focused=form&&Focused(frame,1);
                        var selected=form?SelectedRegion(frame):null;
                        string observed=RegionCode((selected??new CcmOcrLine()).Text);
                        string proofSource="full-region";
                        // A fresh narrow read may recover an unrecognized
                        // glyph, but never override a contradictory code.
                        if(form&&observed==null)
                        {observed=ReadSelectedRegionHint(frame,verifiedHeading,verifiedGlyph,verifiedClient);proofSource="native-glyph";}
                        bool korean=form&&observed==desiredRegion;
                        bool accountMatches=form&&AccountMatches(frame,account.Email);
                        submissionVerified=form&&focused&&korean&&accountMatches;
                        trace("LOGIN_SUBMISSION_PROOF;attempt="+(attempt+1)+";form="+form+
                            ";passwordFocused="+focused+";targetRegion="+desiredRegion+";regionMatches="+korean+";accountMatches="+accountMatches+
                            ";regionObserved="+(observed??"Unknown")+";regionProofSource="+proofSource);
                    }
                    if(!submissionVerified)Thread.Sleep(200);
                }
                if(!submissionVerified)
                    throw new System.IO.IOException("로그인 제출 전 계정·지역·비밀번호 칸을 다시 확인하지 못했습니다.");
                gate.SubmitForm();trace("LOGIN_FORM_SUBMITTED_ONCE;authenticationNotInferred=true");
                return true;
            }
        }
    }
}
