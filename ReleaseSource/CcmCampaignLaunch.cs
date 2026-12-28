using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CampaignHangar
{
    // Authentication does not consume campaign files. Keep its input checks
    // bound to the already-verified manifests; full payload verification stays
    // at the game-request boundary rather than every keystroke/OCR poll.
    internal sealed class CcmLaunchInputWitness
    {
        readonly Func<string,string> read;
        readonly Dictionary<string,string> stamps;
        internal CcmLaunchInputWitness(IEnumerable<string> paths,Func<string,string> read)
        {
            this.read=read;
            stamps=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p=>p,p=>read(p),StringComparer.OrdinalIgnoreCase);
        }
        internal void Verify()
        {
            foreach(var pair in stamps)
                if(!String.Equals(pair.Value,read(pair.Key),StringComparison.Ordinal))
                    throw new IOException("로그인 준비 중 적용 상태·캠페인 기록이 변경되어 실행을 중단했습니다.");
        }
    }
internal enum CcmLaunchChoice { Cancel, QuickLaunch, ContinueViaBattleNet, DirectGame, DirectContinue, OpenSave, OpenBattleNet, ConnectBattleNet, InGameLoadMenu, DirectResume }
    internal enum CcmExecutionMethod { MapLoad, MenuAutomation }
    internal sealed class CcmExecutionPreference
    {
        public string battleNet {get;set;}
        public string direct {get;set;}
        internal MoveJournalWriter.JournalProof predecessor;
        internal bool observed;
        public CcmExecutionPreference(){battleNet="MapLoad";direct="MapLoad";}
        internal CcmExecutionMethod Get(string source)
        {
            CcmExecutionMethod method;
            return Enum.TryParse(source=="battleNet"?battleNet:direct,out method)&&
                Enum.IsDefined(typeof(CcmExecutionMethod),method)?method:CcmExecutionMethod.MapLoad;
        }
        internal void Set(string source,CcmExecutionMethod method)
        {if(source=="battleNet")battleNet=method.ToString();else direct=method.ToString();}
        internal static CcmExecutionPreference Load(string path)
        {
            try
            {
                MoveJournalWriter.JournalProof proof;
                var value=Library.ReadBoundJson<CcmExecutionPreference>(path,1024*1024,out proof);
                if(proof!=null&&value==null)throw new InvalidDataException("실행 방식 설정이 손상됐습니다.");
                value=value??new CcmExecutionPreference();value.predecessor=proof;value.observed=true;return value;
            }
            catch(Exception){return new CcmExecutionPreference();}
        }
        internal static void Save(string path,CcmExecutionPreference value)
        {
            if(value==null||!value.observed)throw new IOException("기존 실행 방식 설정을 확인하지 못했습니다. 원본을 유지합니다.");
            value.predecessor=ResetOwnedArtifact.WriteBoundJson(path,value,"ccm-method",value.predecessor);
        }
    }
    internal enum CcmDifficulty { Unspecified, Easy, Normal, Hard, Brutal }
    internal enum CcmLaunchRecoveryChoice { Close, ConnectBattleNet, DirectGame }
    // An official launch request may still be queued even if no SC2 PID
    // has appeared. This is not a definitive launch refusal.
    internal sealed class CcmSsoUncertainException : IOException
    {
        internal CcmSsoUncertainException(string message,Exception inner=null):base(message,inner){}
    }
    internal sealed class CcmBattleNetPreference
    {
        public string executable {get;set;}
    }

    // Official Battle.net authentication and validated applied-map/file launch
    // remain separate. A direct map request does not prove campaign initialization.
    internal static partial class CcmCampaignLaunch
    {
        static void TraceCase20Launch(string message)
        {
            try
            {
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "case20-launch-flow.log");
                File.AppendAllText(path,DateTime.UtcNow.ToString("o")+" "+message+
                    Environment.NewLine,Encoding.UTF8);
            }
            catch(Exception){}
        }
        internal static CcmLaunchChoice AuthenticatedImmediateChoice(CcmLaunchChoice choice)
        {
            // DirectGame is now a separately verified SC2Switcher -run map
            // path. It must not be silently rewritten to the Battle.net UI
            // route; DirectContinue remains separately guarded below.
            return choice;
        }
        internal static AppDialog CreateExistingProgressDialog(CcmLaunchChoice choice,
            string storage,string documents,string campaignId)
        {
            if(choice!=CcmLaunchChoice.DirectContinue && choice!=CcmLaunchChoice.DirectResume &&
                choice!=CcmLaunchChoice.ContinueViaBattleNet && choice!=CcmLaunchChoice.InGameLoadMenu &&
                choice!=CcmLaunchChoice.OpenSave)return null;
            string risk=BankConnectionHealth.ExistingProgressWarning(storage,documents,campaignId);
            return risk==null?null:new AppDialog("기존 진행 확인 필요",risk,
                "복귀 미확인 상태로 실행","취소");
        }
        internal static CcmLaunchChoice AuthenticatedMenuChoice(CcmLaunchChoice choice)
        {
            if(choice==CcmLaunchChoice.DirectContinue)return CcmLaunchChoice.InGameLoadMenu;
            return AuthenticatedImmediateChoice(choice);
        }
        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hwnd,int command);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
        [StructLayout(LayoutKind.Sequential)]
        struct NativeWindowRect
        {
            internal int Left,Top,Right,Bottom;
        }
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool GetWindowRect(IntPtr hwnd,out NativeWindowRect rect);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        delegate bool EnumWindowsCallback(IntPtr hwnd,IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsCallback callback,IntPtr lParam);
        internal static bool HangarOverlapsGame(Rectangle hangar,Rectangle game)
        {return !hangar.IsEmpty&&!game.IsEmpty&&hangar.IntersectsWith(game);}
        // The Hangar's native dialogs are owned by its main window. On a
        // negative-origin secondary monitor that window can sit directly over
        // the SC2 client and make an otherwise valid game HWND unobservable.
        // Once the user has confirmed an authenticated launch/save request,
        // park only our own Hangar window when the two real window rectangles
        // overlap, then place the cursor over the pinned game without clicking.
        internal static bool ParkHangarWindowForGame(Hangar hangar,CcmGameSession session)
        {
            if(session==null)return false;
            try
            {
                IntPtr gameHwnd=IntPtr.Zero;
                using(var process=Process.GetProcessById(session.Id))
                {
                    if(process.HasExited||!String.Equals(
                        Path.GetFileName(CcmDirectLaunch.ExecutablePath(process)),"SC2_x64.exe",
                        StringComparison.OrdinalIgnoreCase)||
                        !String.Equals(CcmDirectLaunch.ExecutablePath(process),session.Executable,
                            StringComparison.OrdinalIgnoreCase))return false;
                    gameHwnd=process.MainWindowHandle;
                }
                NativeWindowRect gameRect,hangarRect;
                if(gameHwnd==IntPtr.Zero||!GetWindowRect(gameHwnd,out gameRect))return false;
                var gameArea=Rectangle.FromLTRB(gameRect.Left,gameRect.Top,
                    gameRect.Right,gameRect.Bottom);
                bool parked=false;
                if(hangar!=null&&hangar.IsHandleCreated&&
                    GetWindowRect(hangar.Handle,out hangarRect))
                {
                    var hangarArea=Rectangle.FromLTRB(hangarRect.Left,hangarRect.Top,
                        hangarRect.Right,hangarRect.Bottom);
                    if(HangarOverlapsGame(hangarArea,gameArea))
                    {
                        hangar.WindowState=FormWindowState.Minimized;
                        parked=true;
                        TraceCase20Launch("parked Hangar window overlap=true gameHwnd="+
                            gameHwnd.ToInt64()+" gameRect="+gameArea+" hangarRect="+hangarArea);
                    }
                }
                // Battle.net's main window may be left on the same secondary
                // monitor as SC2. It can cover the entire game client even
                // after SSO has launched the game, so park only visible
                // Battle.net windows whose rectangles actually overlap SC2.
                var battleNetPids=new HashSet<int>();
                foreach(var process in Process.GetProcessesByName("Battle.net"))
                {
                    try
                    {
                        if(!process.HasExited&&String.Equals(
                            Path.GetFileName(CcmDirectLaunch.ExecutablePath(process)),
                            "Battle.net.exe",StringComparison.OrdinalIgnoreCase))
                            battleNetPids.Add(process.Id);
                    }
                    catch(Exception){}
                    finally{process.Dispose();}
                }
                var battleNetWindows=new List<IntPtr>();
                EnumWindows(delegate(IntPtr hwnd,IntPtr ignored)
                {
                    uint pid=0;GetWindowThreadProcessId(hwnd,out pid);
                    if(pid!=0&&battleNetPids.Contains((int)pid)&&
                        IsWindowVisible(hwnd)&&!IsIconic(hwnd))battleNetWindows.Add(hwnd);
                    return true;
                },IntPtr.Zero);
                foreach(IntPtr hwnd in battleNetWindows)
                {
                    NativeWindowRect client;
                    if(!GetWindowRect(hwnd,out client))continue;
                    var area=Rectangle.FromLTRB(client.Left,client.Top,client.Right,client.Bottom);
                    if(!HangarOverlapsGame(area,gameArea))continue;
                    ShowWindowAsync(hwnd,6);
                    parked=true;
                    TraceCase20Launch("parked Battle.net window overlap=true hwnd="+
                        hwnd.ToInt64()+" gameHwnd="+gameHwnd.ToInt64()+
                        " gameRect="+gameArea+" battleNetRect="+area);
                }
                bool pointerHeld=(GetAsyncKeyState(1)&0x8000)!=0||
                    (GetAsyncKeyState(2)&0x8000)!=0||
                    (GetAsyncKeyState(4)&0x8000)!=0;
                if(parked&&!pointerHeld)
                    Cursor.Position=new Point(gameArea.Left+gameArea.Width/2,
                        gameArea.Top+gameArea.Height/2);
                if(parked)TraceCase20Launch("launcher windows parked for live game gameHwnd="+
                    gameHwnd.ToInt64()+" gameRect="+gameArea+" pointerMoved="+
                    (!pointerHeld));
                return parked;
            }
            catch(Exception error)
            {
                TraceCase20Launch("hangar park failed: "+error.GetType().Name+":"+error.Message);
                return false;
            }
        }

        // A process count is not a readiness signal: Battle.net may have
        // several Chromium/Agent children while its actual client window is
        // absent, hidden, minimized or being replaced. Require one live,
        // visible, non-minimized main HWND owned by the exact configured
        // executable, then re-open the process and pin PID/start-time/HWND.
        // This proves only that the client window is rendered; it does NOT
        // prove login/authentication or that an S2 request will start SC2.
        internal static bool BattleNetWindowEvidence(bool processAlive,
            bool pathMatches,bool hwndValid,bool visible,bool minimized,
            bool ownerMatches,bool rectValid,int width,int height)
        {
            return processAlive&&pathMatches&&hwndValid&&visible&&!minimized&&
                ownerMatches&&rectValid&&width>=640&&height>=360;
        }
        // A visible Battle.net window is not sufficient: the product page may
        // still show Update, or the client may be on its home page. Only one
        // exact Play label in the known lower-left action-button band is a
        // launch authorization signal. Unknown/ambiguous OCR always blocks.
        internal static string BattleNetActionState(
            System.Collections.Generic.IEnumerable<CcmOcrLine> lines,float normalizedHeight)
        {
            if(lines==null||Single.IsNaN(normalizedHeight)||normalizedHeight<360)
                return "UNKNOWN";
            var band=lines.Where(line=>line!=null&&!line.Bounds.IsEmpty&&
                line.Bounds.Left>=0&&line.Bounds.Left<=300&&line.Bounds.Right<=330&&
                line.Bounds.Height>0&&line.Bounds.Height<=50&&
                line.Bounds.Top>=normalizedHeight-165&&
                line.Bounds.Bottom<=normalizedHeight-15&&
                line.Bounds.Top+line.Bounds.Height/2f>=normalizedHeight-150&&
                line.Bounds.Top+line.Bounds.Height/2f<=normalizedHeight-30).ToArray();
            // Full-window OCR and the enlarged lower-left panel OCR overlap.
            // Collapse only substantially overlapping copies of the same
            // exact label. Distinct Play labels remain ambiguous and fail closed.
            var unique=new System.Collections.Generic.List<CcmOcrLine>();
            foreach(var line in band)
            {
                string value=CcmMenuOcr.Compact(line.Text);
                bool duplicate=unique.Any(existing=>{
                    if(CcmMenuOcr.Compact(existing.Text)!=value)return false;
                    var overlap=RectangleF.Intersect(existing.Bounds,line.Bounds);
                    float smaller=Math.Min(existing.Bounds.Width*existing.Bounds.Height,
                        line.Bounds.Width*line.Bounds.Height);
                    return smaller>0&&overlap.Width*overlap.Height>=smaller*.75f&&
                        Math.Abs(existing.Bounds.Left+existing.Bounds.Width/2-
                            line.Bounds.Left-line.Bounds.Width/2)<=8&&
                        Math.Abs(existing.Bounds.Top+existing.Bounds.Height/2-
                            line.Bounds.Top-line.Bounds.Height/2)<=8;
                });
                if(!duplicate)unique.Add(line);
            }
            var play=unique.Where(line=>{
                string value=CcmMenuOcr.Compact(line.Text);
                return value=="플레이"||value=="play";
            }).ToArray();
            var update=unique.Where(line=>{
                string value=CcmMenuOcr.Compact(line.Text);
                return value=="업데이트"||value=="update";
            }).ToArray();
            if(play.Length==1&&update.Length==0)return "PLAY";
            if(update.Length==1&&play.Length==0)return "UPDATE";
            if(play.Length>0||update.Length>0)return "UNKNOWN";
            return "UNKNOWN";
        }
        internal static bool BattleNetPlayButtonEvidence(
            System.Collections.Generic.IEnumerable<CcmOcrLine> lines,float normalizedHeight)
        {return BattleNetActionState(lines,normalizedHeight)=="PLAY";}
        // The lower-left game-version selector must identify SC2 on the same
        // frame as the exact Play label. A generic Play button alone can
        // belong to a different product, even when the S2 URI was just sent.
        internal static bool BattleNetStarCraftProductEvidence(
            System.Collections.Generic.IEnumerable<CcmOcrLine> lines,float normalizedHeight)
        {
            if(lines==null||Single.IsNaN(normalizedHeight)||normalizedHeight<360)return false;
            var titles=lines.Where(line=>line!=null&&!line.Bounds.IsEmpty&&
                line.Bounds.Left>=0&&line.Bounds.Right<=350&&line.Bounds.Height>0&&
                line.Bounds.Height<=45&&line.Bounds.Top>=normalizedHeight-285&&
                line.Bounds.Bottom<=normalizedHeight-155).Where(line=>{
                    string text=CcmMenuOcr.Compact((line.Text??"").Normalize(NormalizationForm.FormKC));
                    return text=="스타크래프트ii"||text=="starcraftii";
                }).ToArray();
            if(titles.Length==0)return false;
            // Duplicate readings from the full frame and enlarged crop are
            // allowed, but two distinct title positions are not.
            var first=titles[0].Bounds;
            return titles.All(line=>{
                var bounds=line.Bounds;
                return Math.Abs(bounds.Left+bounds.Width/2-first.Left-first.Width/2)<=16&&
                    Math.Abs(bounds.Top+bounds.Height/2-first.Top-first.Height/2)<=12;
            });
        }
        static bool HasVerifiedBattleNetWindow(Process process,string executable)
        {
            try
            {
                if(process==null||process.HasExited)return false;
                string selected=Path.GetFullPath(executable);
                string observed=Path.GetFullPath(CcmDirectLaunch.ExecutablePath(process));
                bool pathMatches=String.Equals(observed,selected,
                    StringComparison.OrdinalIgnoreCase);
                int pid=process.Id;
                long started=process.StartTime.ToUniversalTime().Ticks;
                IntPtr hwnd=process.MainWindowHandle;
                bool valid=hwnd!=IntPtr.Zero&&IsWindow(hwnd);
                bool visible=valid&&IsWindowVisible(hwnd);
                bool minimized=valid&&IsIconic(hwnd);
                uint owner=0;
                bool ownerMatches=valid&&GetWindowThreadProcessId(hwnd,out owner)!=0&&
                    owner==(uint)pid;
                NativeWindowRect rect=new NativeWindowRect();
                bool rectValid=valid&&GetWindowRect(hwnd,out rect);
                int width=rectValid?rect.Right-rect.Left:0;
                int height=rectValid?rect.Bottom-rect.Top:0;
                if(!BattleNetWindowEvidence(true,pathMatches,valid,visible,
                    minimized,ownerMatches,rectValid,width,height))return false;

                using(var current=Process.GetProcessById(pid))
                {
                    if(current.HasExited||
                        current.StartTime.ToUniversalTime().Ticks!=started||
                        current.MainWindowHandle!=hwnd||
                        !String.Equals(Path.GetFullPath(CcmDirectLaunch.ExecutablePath(current)),
                            selected,StringComparison.OrdinalIgnoreCase)||
                        !IsWindow(hwnd)||!IsWindowVisible(hwnd)||IsIconic(hwnd))return false;
                    uint currentOwner;
                    NativeWindowRect currentRect;
                    if(GetWindowThreadProcessId(hwnd,out currentOwner)==0||
                        currentOwner!=(uint)pid||!GetWindowRect(hwnd,out currentRect))return false;
                    return BattleNetWindowEvidence(true,true,true,true,false,true,true,
                        currentRect.Right-currentRect.Left,
                        currentRect.Bottom-currentRect.Top);
                }
            }
            catch(System.ComponentModel.Win32Exception){return false;}
            catch(InvalidOperationException){return false;}
            catch(UnauthorizedAccessException){return false;}
            catch(ArgumentException){return false;}
            catch(IOException){return false;}
        }

        // Login-only is a user-requested window action, not authorization to
        // launch another client or infer an authenticated account. Bring the
        // existing official application to the foreground when it has one
        // uniquely identifiable top-level window. A tray-only or replaced
        // window fails closed and leaves the already-running app untouched.
        internal static bool TryShowRunningBattleNet(string executable)
        {
            if(String.IsNullOrWhiteSpace(executable)||!Path.IsPathRooted(executable))
                return false;
            string selected=Path.GetFullPath(executable);
            IntPtr window=IntPtr.Zero;
            int ownerPid=0;
            long ownerStarted=0;
            foreach(var process in Process.GetProcessesByName("Battle.net"))
            {
                try
                {
                    if(process.HasExited||
                        !String.Equals(process.MainModule.FileName,selected,
                            StringComparison.OrdinalIgnoreCase))continue;
                    IntPtr candidate=process.MainWindowHandle;
                    if(candidate==IntPtr.Zero)continue;
                    if(window!=IntPtr.Zero&&window!=candidate)return false;
                    window=candidate;
                    ownerPid=process.Id;
                    ownerStarted=process.StartTime.ToUniversalTime().Ticks;
                }
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
                catch(UnauthorizedAccessException){}
                finally {process.Dispose();}
            }
            if(window==IntPtr.Zero)return false;
            try
            {
                using(var current=Process.GetProcessById(ownerPid))
                {
                    if(current.HasExited||
                        current.StartTime.ToUniversalTime().Ticks!=ownerStarted||
                        current.MainWindowHandle!=window||
                        !String.Equals(current.MainModule.FileName,selected,
                            StringComparison.OrdinalIgnoreCase))return false;
                    uint windowOwner;
                    if(!IsWindow(window)||GetWindowThreadProcessId(window,out windowOwner)==0||
                        windowOwner!=(uint)ownerPid)return false;
                    if(IsIconic(window))ShowWindow(window,9);
                    return SetForegroundWindow(window);
                }
            }
            catch(ArgumentException){return false;}
            catch(System.ComponentModel.Win32Exception){return false;}
            catch(InvalidOperationException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }

        internal static string Family(string slot)
        {
            switch(slot)
            {
                case "wol": return "자유의 날개";
                case "hots": return "군단의 심장";
                case "lotv": return "공허의 유산";
                case "nco": return "노바 비밀 작전";
                default: throw new InvalidDataException("CCM 캠페인 계열을 확인할 수 없습니다.");
            }
        }

        internal static string GameSwitcher(string gameRoot)
        {
            if(String.IsNullOrWhiteSpace(gameRoot))
                throw new InvalidDataException("설정에서 스타크래프트 II 설치 경로를 선택해 주세요.");
            string root=Path.GetFullPath(gameRoot);
            if(!File.Exists(Path.Combine(root,"StarCraft II.exe")))
                throw new FileNotFoundException("선택한 경로에 StarCraft II.exe가 없습니다.");
            return Storage.RequireGameSwitcherAccess(root);
        }

        // Stores only a user-selected local EXE path in the channel's profile.
        // Authentication, browser cookies, login state and tokens belong to
        // Blizzard's official client and are never read by CampaignHangar.
        internal static string LinkedBattleNet(string preferenceFile)
        {
            if(String.IsNullOrWhiteSpace(preferenceFile)||!File.Exists(preferenceFile))
                return null;
            try
            {
                MoveJournalWriter.JournalProof proof;
                var value=Library.ReadBoundJson<CcmBattleNetPreference>(preferenceFile,1024*1024,out proof);
                return value==null||String.IsNullOrWhiteSpace(value.executable)
                    ?null:BattleNetExecutable(value.executable);
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            catch(System.Security.SecurityException){return null;}
            catch(ArgumentException){return null;}
        }
        internal static string LinkBattleNet(string preferenceFile,string selectedExecutable)
        {
            return LinkBattleNet(preferenceFile,selectedExecutable,Library.OptionalStateProof(preferenceFile));
        }
        internal static string LinkBattleNet(string preferenceFile,string selectedExecutable,MoveJournalWriter.JournalProof predecessor)
        {
            string executable=BattleNetExecutable(selectedExecutable);
            Library.WriteBoundJson(preferenceFile,new CcmBattleNetPreference {executable=executable},predecessor);
            return executable;
        }
        static string BattleNetExecutable(string overrideExecutable=null)
        {
            string[] sources;
            if(!String.IsNullOrWhiteSpace(overrideExecutable))
                sources=new[]{overrideExecutable};
            else
            {
                var candidates=new System.Collections.Generic.List<string>();
                // The current user's registered installation may be on any
                // drive. Also recover the path of an already-running client
                // when an installer did not populate the uninstall registry.
                foreach(var running in Process.GetProcessesByName("Battle.net"))
                    try
                    {
                        string path=running.MainModule.FileName;
                        if(!String.IsNullOrWhiteSpace(path))candidates.Add(path);
                    }
                    catch(System.ComponentModel.Win32Exception){}
                    catch(InvalidOperationException){}
                    finally{running.Dispose();}
                foreach(var location in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
                    foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64})
                        try
                        {
                            using(var hive=RegistryKey.OpenBaseKey(location,view))
                            using(var key=hive.OpenSubKey(
                                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Battle.net"))
                            {
                                string folder=key==null?null:key.GetValue("InstallLocation") as string;
                                if(!String.IsNullOrWhiteSpace(folder))
                                    candidates.Add(Path.Combine(folder,"Battle.net.exe"));
                            }
                        }
                        catch(System.Security.SecurityException){}
                        catch(UnauthorizedAccessException){}
                candidates.Add(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Battle.net","Battle.net.exe"));
                candidates.Add(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Battle.net","Battle.net.exe"));
                sources=candidates.ToArray();
            }
            foreach(string candidate in sources)
            {
                if(String.IsNullOrWhiteSpace(candidate)||!Path.IsPathRooted(candidate)||
                    candidate.StartsWith(@"\\",StringComparison.Ordinal)||
                    !String.Equals(Path.GetFileName(candidate),"Battle.net.exe",
                        StringComparison.OrdinalIgnoreCase))continue;
                string full=Path.GetFullPath(candidate);
                if(File.Exists(full))return full;
            }
            throw new FileNotFoundException(
                "Battle.net 앱을 찾을 수 없습니다. 공식 Battle.net 데스크톱 앱을 설치하고 한 번 로그인한 뒤 다시 시도하세요. "+
                "격납고는 계정 비밀번호나 인증 토큰을 저장하지 않습니다.");
        }

        internal static ProcessStartInfo BattleNet(string overrideExecutable=null)
        {
            string executable=BattleNetExecutable(overrideExecutable);
            Storage.RequireExecutableAccess(executable);
            return new ProcessStartInfo(executable) {
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)
            };
        }

        internal static ProcessStartInfo Menu(string gameRoot,string overrideExecutable=null)
        {
            if(String.IsNullOrWhiteSpace(gameRoot)||
                !File.Exists(Path.Combine(Path.GetFullPath(gameRoot),"StarCraft II.exe")))
                throw new FileNotFoundException("설정한 스타크래프트 II 설치 경로를 확인해 주세요.");
            string executable=BattleNetExecutable(overrideExecutable);
            Storage.RequireExecutableAccess(executable);
            // Battle.net owns SSO and account reauthentication. This --exec
            // form is an observed client launch request, NOT a documented
            // public authentication API or proof that a session is valid.
            // The caller must independently observe the intended SC2 PID,
            // start time, executable, HWND and campaign menu. Never read,
            // copy, cache or inject Blizzard credentials/session artifacts.
            return new ProcessStartInfo(executable,"--exec=\"launch S2\"") {
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)
            };
        }
        // A real client test proved that SC2Switcher -sso=1 -launch -uid s2
        // still opens the login prompt. Do NOT use these arguments as an
        // authentication workaround. Battle.net --exec is the only observed
        // working authenticated launcher path.
        internal static ProcessStartInfo DirectGame(string gameRoot)
        {
            string executable=GameSwitcher(gameRoot);
            return new ProcessStartInfo(executable,"-launch") {
                UseShellExecute=false,WorkingDirectory=Path.GetFullPath(gameRoot)
            };
        }
        // Read-only feasibility probe, NOT a New Campaign action. Starting
        // this map directly can bypass cinematic/difficulty selection and
        // campaign Bank initialization. Do not expose it as a live New Game
        // button until that state transition has passed isolated/real QA.
        internal static string FirstMissionMapForReview(string gameRoot,string slot)
        {
            if(!String.Equals(slot,"wol",StringComparison.OrdinalIgnoreCase))
                return null; // HotS/LotV/NCO entry maps not verified yet.
            if(String.IsNullOrWhiteSpace(gameRoot))return null;
            string root=Path.GetFullPath(gameRoot);
            string candidate=Path.Combine(root,"Maps","Campaign","traynor01.SC2Map");
            if(File.Exists(candidate))
                return ValidPackedFirstMissionMap(candidate)?candidate:null;
            if(Directory.Exists(candidate))
                return ValidLooseFirstMissionMap(candidate)?candidate:null;
            return null;
        }
        // Campaign-specific launchMap overrides may live below
        // Maps\CustomCampaigns rather than the vanilla family path. Reuse the
        // exact installed campaign manifest/hash gate before inspecting the
        // packed or loose map metadata; never infer a map from its filename.
        internal static string FirstMissionMapForReview(string gameRoot,Campaign item)
        {
            try
            {
                string candidate=EntryMap(gameRoot,item);
                if(File.Exists(candidate))
                    return ValidPackedFirstMissionMap(candidate)?candidate:null;
                if(Directory.Exists(candidate))
                    return ValidLooseFirstMissionMap(candidate)?candidate:null;
            }
            catch(Exception){return null;}
            return null;
        }
        static XmlDocument ReadMapXml(byte[] bytes)
        {
            if(bytes==null||bytes.Length==0)return null;
            var settings=new XmlReaderSettings {
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=32L*1024*1024
            };
            var document=new XmlDocument {XmlResolver=null};
            using(var stream=new MemoryStream(bytes))
            using(var reader=XmlReader.Create(stream,settings))document.Load(reader);
            return document;
        }
        static bool ValidMapMembers(byte[] documentInfo,byte[] bankList)
        {
            var info=ReadMapXml(documentInfo);
            var banks=ReadMapXml(bankList);
            return info!=null&&info.DocumentElement!=null&&
                String.Equals(info.DocumentElement.Name,"DocInfo",StringComparison.Ordinal)&&
                banks!=null&&banks.DocumentElement!=null&&
                String.Equals(banks.DocumentElement.Name,"BankList",StringComparison.Ordinal)&&
                banks.DocumentElement.SelectNodes(".//Bank").Count>0;
        }
        static bool ValidLooseFirstMissionMap(string candidate)
        {
            try
            {
                CcmSaveArchive.NoLinks(candidate);
                string info=Path.Combine(candidate,"DocumentInfo");
                string banks=Path.Combine(candidate,"BankList.xml");
                if(!File.Exists(info)||!File.Exists(banks))return false;
                CcmSaveArchive.NoLinks(info);CcmSaveArchive.NoLinks(banks);
                if(new FileInfo(info).Length>32L*1024*1024||
                    new FileInfo(banks).Length>32L*1024*1024)return false;
                return ValidMapMembers(File.ReadAllBytes(info),File.ReadAllBytes(banks));
            }
            catch(Exception){return false;}
        }
        static bool ValidPackedFirstMissionMap(string candidate)
        {
            try
            {
                CcmSaveArchive.NoLinks(candidate);
                // This is a metadata review, not an author patch. Never ask
                // StormLib for writable access to an applied/source map.
                // The shared reader pins the source and bounds member sizes.
                var members=StormMpq.ReadOnlyTransitionMembers(candidate,
                    new[]{"DocumentInfo","BankList.xml"});
                byte[] info,banks;
                return members.TryGetValue("DocumentInfo",out info)&&
                    members.TryGetValue("BankList.xml",out banks)&&ValidMapMembers(info,banks);
            }
            catch(Exception){return false;}
        }

        internal static bool IsBattleNetRunning(string executable,bool requireReady=false)
        {
            int matches=0;
            IntPtr readyWindow=IntPtr.Zero;
            bool ambiguousReadyWindow=false;
            foreach(var running in Process.GetProcessesByName("Battle.net"))
                try
                {
                    if(!String.Equals(CcmDirectLaunch.ExecutablePath(running),executable,
                        StringComparison.OrdinalIgnoreCase))continue;
                    matches++;
                    if(requireReady&&HasVerifiedBattleNetWindow(running,executable))
                    {
                        IntPtr candidate=running.MainWindowHandle;
                        if(readyWindow!=IntPtr.Zero&&readyWindow!=candidate)
                            ambiguousReadyWindow=true;
                        readyWindow=candidate;
                    }
                }
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
                finally{running.Dispose();}
            return requireReady?readyWindow!=IntPtr.Zero&&!ambiguousReadyWindow:matches>0;
        }
        internal static bool ShouldRestoreRunningBattleNetForReadyProbe(
            bool wasRunning,bool ready,bool userAuthorizedActivation)
        {return wasRunning&&!ready&&userAuthorizedActivation;}
        // Battle.net's Chromium surface is captured without activation or
        // mouse/keyboard input. PrintWindow renders the exact owned HWND; the
        // OCR result is normalized to 1280px width by CcmMenuOcr.Read. A home
        // page, Update button, missing OCR, or multiple matching windows all
        // fail closed and no S2 command is sent.
        static bool IsPinnedBattleNetWindow(int pid,long started,IntPtr hwnd,
            string selected)
        {
            try
            {
                using(var current=Process.GetProcessById(pid))
                {
                    uint owner=0;
                    return !current.HasExited&&
                        current.StartTime.ToUniversalTime().Ticks==started&&
                        current.MainWindowHandle==hwnd&&
                        String.Equals(Path.GetFullPath(CcmDirectLaunch.ExecutablePath(current)),
                            selected,StringComparison.OrdinalIgnoreCase)&&
                        GetWindowThreadProcessId(hwnd,out owner)!=0&&owner==(uint)pid&&
                        HasVerifiedBattleNetWindow(current,selected);
                }
            }
            catch(Exception){return false;}
        }
        internal static bool IsBattleNetPlayAvailable(string executable,
            bool userAuthorizedActivation=false)
        {
            try
            {
                using(var dpi=new BattleNetPhysicalScope())
                    return IsBattleNetPlayAvailablePhysical(executable,userAuthorizedActivation);
            }
            catch(Exception error)
            {
                TraceCase20Launch("BattleNet physical-coordinate preflight refused: "+error.GetType().Name);
                return false;
            }
        }
        static bool ReadBattleNetPlayFrame(Bitmap image,string captureMode)
        {
            if(image==null)return false;
            int width=image.Width,height=image.Height;
            if(width<640||height<360||width>5000||height>5000)return false;
            var lines=CcmMenuOcr.Read(image);
            float normalizedHeight=height/(width/1280f);
            try{lines.AddRange(CcmMenuOcr.ReadPanel(image,new Rectangle(
                0,Math.Max(0,(int)normalizedHeight-150),330,120)));}catch(Exception){}
            try{lines.AddRange(CcmMenuOcr.ReadPanel(image,new Rectangle(
                0,Math.Max(0,(int)normalizedHeight-280),350,125),3.0));}catch(Exception){}
            string actionState=BattleNetActionState(lines,normalizedHeight);
            bool sc2Product=BattleNetStarCraftProductEvidence(lines,normalizedHeight);
            string actionLabels=String.Join(";",lines.Where(line=>{
                string value=CcmMenuOcr.Compact(line.Text);
                return value=="플레이"||value=="play"||value=="업데이트"||value=="update";
            }).Select(line=>CcmMenuOcr.Compact(line.Text)+"@"+
                Math.Round(line.Bounds.Left)+","+Math.Round(line.Bounds.Top)+","+
                Math.Round(line.Bounds.Width)+","+Math.Round(line.Bounds.Height)).ToArray());
            TraceCase20Launch("BattleNet "+captureMode+" OCR state="+actionState+
                " sc2Product="+sc2Product+" normalizedHeight="+normalizedHeight.ToString("0.0")+
                " capture="+width+"x"+height+" labels="+(actionLabels.Length==0?"none":actionLabels));
            return actionState=="PLAY"&&sc2Product;
        }
        static bool IsBattleNetPlayAvailablePhysical(string executable,
            bool userAuthorizedActivation)
        {
            if(String.IsNullOrWhiteSpace(executable)||!Path.IsPathRooted(executable))return false;
            string selected;
            try{selected=Path.GetFullPath(executable);}catch(Exception){return false;}
            int pid=0,matches=0;
            long started=0;
            IntPtr hwnd=IntPtr.Zero;
            foreach(var process in Process.GetProcessesByName("Battle.net"))
                try
                {
                    if(!String.Equals(Path.GetFullPath(CcmDirectLaunch.ExecutablePath(process)),
                        selected,StringComparison.OrdinalIgnoreCase)||
                        !HasVerifiedBattleNetWindow(process,selected))continue;
                    matches++;pid=process.Id;started=process.StartTime.ToUniversalTime().Ticks;
                    hwnd=process.MainWindowHandle;
                }
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
                catch(UnauthorizedAccessException){}
                catch(ArgumentException){}
                finally{process.Dispose();}
            if(matches!=1||hwnd==IntPtr.Zero)
            {
                TraceCase20Launch("BattleNet preflight blocked: unique client window count="+matches);
                return false;
            }
            if(!IsPinnedBattleNetWindow(pid,started,hwnd,selected))
            {
                TraceCase20Launch("BattleNet preflight blocked: pinned PID/start/path/HWND changed before activation");
                return false;
            }
            NativeWindowRect rect;
            if(!GetWindowRect(hwnd,out rect))
            {
                TraceCase20Launch("BattleNet preflight blocked: GetWindowRect failed");
                return false;
            }
            int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
            if(width<640||height<360||width>5000||height>5000)
            {
                TraceCase20Launch("BattleNet preflight blocked: invalid window size="+width+"x"+height);
                return false;
            }
            string semantic=ReadBattleNetSemanticPlayState(pid,started,hwnd,selected);
            TraceCase20Launch("BattleNet semantic SC2 Play state="+semantic+
                " pid="+pid+" hwnd="+hwnd+" foreground="+GetForegroundWindow());
            if(semantic=="PLAY")
                return IsPinnedBattleNetWindow(pid,started,hwnd,selected);
            if(semantic=="NOT_READY")return false;
            // r496: a foreground-only desktop copy could not recover when the
            // user was working elsewhere. Capture the exact pinned Battle.net
            // window using WGC, independent of desktop z-order. A fresh frame
            // must contain both SC2's product selector and exact Play label;
            // the same window identity must still be valid after the OCR.
            if(GetForegroundWindow()!=hwnd)
            {
                try
                {
                    using(var image=CcmBackgroundCapture.CaptureVerifiedWindow(hwnd,(uint)pid,
                        ()=>IsPinnedBattleNetWindow(pid,started,hwnd,selected),false))
                    {
                        if(image!=null&&ReadBattleNetPlayFrame(image,"window-capture")&&
                            IsPinnedBattleNetWindow(pid,started,hwnd,selected))return true;
                    }
                }
                catch(Exception error){TraceCase20Launch("BattleNet window capture unavailable: "+error.GetType().Name);}
            }
            bool play=false;
            try
            {
                // The user has explicitly chosen a Hangar launch action. A
                // plain SetForegroundWindow is often refused by Windows when
                // the Hangar and Battle.net input queues differ. Use the
                // narrowly scoped authorized activation helper only for this
                // explicit request, pinning the exact Battle.net PID as well
                // as its HWND/path/start time before inspecting desktop pixels.
                if(GetForegroundWindow()!=hwnd)
                {
                    if(!userAuthorizedActivation)
                    {
                        TraceCase20Launch("BattleNet preflight blocked: background client without explicit activation authorization");
                        return false;
                    }
                    bool activated=CcmContinueNavigator.TryAuthorizedForegroundWindow(
                        hwnd,(uint)pid);
                    TraceCase20Launch("BattleNet authorized foreground attempt pid="+pid+
                        " result="+activated+" foreground="+GetForegroundWindow());
                    if(!activated)return false;
                    System.Threading.Thread.Sleep(180);
                }
                if(GetForegroundWindow()!=hwnd||!IsWindow(hwnd)||
                    !IsWindowVisible(hwnd)||IsIconic(hwnd)||
                    !IsPinnedBattleNetWindow(pid,started,hwnd,selected)||
                    !GetWindowRect(hwnd,out rect))
                {
                    TraceCase20Launch("BattleNet preflight blocked: foreground/visibility/pinned identity changed after activation");
                    return false;
                }
                width=rect.Right-rect.Left;height=rect.Bottom-rect.Top;
                if(width<640||height<360||width>5000||height>5000)
                {
                    TraceCase20Launch("BattleNet preflight blocked: post-activation size="+width+"x"+height);
                    return false;
                }
                using(var image=new Bitmap(width,height))
                using(var graphics=Graphics.FromImage(image))
                {
                    graphics.CopyFromScreen(rect.Left,rect.Top,0,0,
                        new Size(width,height),CopyPixelOperation.SourceCopy);
                    play=ReadBattleNetPlayFrame(image,"foreground");
                }
            }
            catch(Exception error)
            {
                TraceCase20Launch("BattleNet foreground capture/OCR exception="+error.GetType().Name+
                    ":"+error.Message);
                return false;
            }
            bool pinnedAfterCapture=IsPinnedBattleNetWindow(pid,started,hwnd,selected)&&
                GetForegroundWindow()==hwnd;
            TraceCase20Launch("BattleNet preflight final play="+play+
                " pinned="+pinnedAfterCapture+" pid="+pid);
            return play&&pinnedAfterCapture;
        }
        // An accepted Battle.net command does not prove that StarCraft II
        // actually started. Check the configured installation, not a random
        // SC2 process in a different installation.
        internal static bool IsStarCraftRunning(string gameRoot)
        {
            string prefix=Path.GetFullPath(gameRoot).TrimEnd(
                Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+
                Path.DirectorySeparatorChar;
            foreach(string name in new[]{"SC2_x64","SC2"})
                foreach(var process in Process.GetProcessesByName(name))
                    try
                    {
                        if(!process.HasExited&&
                            CcmDirectLaunch.ExecutablePath(process).StartsWith(prefix,
                                StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch(System.ComponentModel.Win32Exception){}
                    catch(InvalidOperationException){}
                    catch(UnauthorizedAccessException){}
                    finally{process.Dispose();}
            return false;
        }

        static void StartVerified(ProcessStartInfo start
            )
        {
            using(var process=Process.Start(start))
                if(process==null)
                    throw new IOException("Battle.net 실행 프로세스를 시작하지 못했습니다.");
        }

        // When Battle.net is closed, its Chromium/Agent startup may not be
        // ready to consume an immediate --exec request. Open the official app,
        // wait for initialization, THEN ask it to launch StarCraft II.
        // Already-running clients get the command immediately. After sending,
        // verify the actual SC2 process instead of incorrectly treating an
        // accepted Battle.net command as a successful game launch. A delayed
        // command cannot be distinguished from a lost command by PID absence.
        // Never automatically resend an S2 request whose outcome is uncertain.
        // This cannot bypass login, MFA, region/account selection or maintenance.
        internal static async Task<bool> LaunchStarCraftAsync(
            string gameRoot,string overrideExecutable=null
            ,
            Action verifyRequestContext=null,
            Action<CcmGameSession> onVerifiedSession=null
            ,
            bool userAuthorizedActivation=false
            )
        {
            // Do not hold a launch selection only at the beginning/end of
            // an asynchronous Battle.net wait. A different CCM can be applied
            // while Battle.net initializes, before even the first S2 command.
            Action requireContext=verifyRequestContext??(()=>{});
            requireContext();
            var launch=Menu(gameRoot,overrideExecutable);
            // A separate SC2 can start while Battle.net initializes. A loose
            // game-name or matching-path poll cannot detect another install,
            // ambiguous clients or a newly appeared authenticated game.
            // Observe unique identity before every SSO request and during
            // polling; QA injects only synthetic sessions, never real SC2.
            Func<string,CcmGameSession> observeGame=CcmDirectLaunch.Observe;
            string gamePrefix=Path.GetFullPath(gameRoot).TrimEnd(
                Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+
                Path.DirectorySeparatorChar;
            CcmGameSession firstVerifiedGame=null;
            Func<bool> confirmedSession=()=>{
                var session=observeGame(gameRoot);
                if(session!=null)
                {
                    if(session.Id<=0||session.StartedUtcTicks<=0||
                        String.IsNullOrWhiteSpace(session.Executable)||
                        !Path.GetFullPath(session.Executable).StartsWith(
                            gamePrefix,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("다른 설치 또는 미확인 스타2 세션이 나타나 공식 실행 요청을 중단했습니다.");
                    if(firstVerifiedGame!=null&&!CcmDirectLaunch.Same(firstVerifiedGame,session))
                        throw new IOException("SSO 대기 중 스타2 PID·시작 시각·실행 경로가 교체되어 입력을 중단했습니다.");
                    if(firstVerifiedGame==null)firstVerifiedGame=session;
                    if(onVerifiedSession!=null)onVerifiedSession(session);
                    return true;
                }
                return false;
            };
            // An existing session is authoritative before a launch request.
            // A mocked/legacy "gameStarted" poll is only meaningful AFTER a
            // launch request; it may still refer to a previous QA command.
            // Production must never accept a process-name-only indication as
            // the identity of the game started by official Battle.net. QA
            // alone can use its injected gameStarted fixture without a PID.
            Func<bool> safeGameAppeared=()=>confirmedSession()
                ;
            Func<string,bool> clientRunning=path=>IsBattleNetRunning(path);
            bool wasRunning=clientRunning(launch.FileName);
            requireContext();
            if(confirmedSession())return !wasRunning;
            if(!wasRunning)
            {
                // A different Hangar window or the user can start the same
                // official client between the first running check and the
                // cold StartVerified call. Observe again at this boundary:
                // never launch a second login app or allow a cold retry plan
                // when the linked client has already become warm.
                requireContext();
                wasRunning=clientRunning(launch.FileName);
            }
            if(!wasRunning)
            {
                requireContext();
                if(confirmedSession())return true;
                StartVerified(BattleNet(overrideExecutable));
                bool ready=false;
                for(int i=0;i<40;i++)
                {
                    await Task.Delay(500);
                    requireContext();
                    if(confirmedSession())return true;
                    if(IsBattleNetRunning(launch.FileName,true))
                    {
                        ready=true;
                        break;
                    }
                }
                if(!ready)
                    throw new IOException("Battle.net을 열었지만 실행 준비가 끝나지 않았습니다. "+
                        "Battle.net 앱에서 로그인을 마치고 스타2 실행을 다시 눌러 주세요.");
                // Allow the client to attach its login/Agent session after
                // its UI becomes ready; never inspect authentication tokens.
                await Task.Delay(1200);
                requireContext();
                if(confirmedSession())return true;
            }
            else if(!IsBattleNetRunning(launch.FileName,true))
            {
                // A single newly-spawned Battle.net process may exist before
                // Chromium/Agent are ready. An established running client is
                // launched immediately; an initializing client waits.
                // An explicit launch action authorizes one restore of the
                // uniquely pinned existing client. A minimized window cannot
                // pass the readiness predicate by waiting alone. This does
                // not start a client, send S2, or establish authentication.
                if(ShouldRestoreRunningBattleNetForReadyProbe(
                    wasRunning,false,userAuthorizedActivation))
                {
                    requireContext();
                    if(confirmedSession())return false;
                    {
                        bool restored=TryShowRunningBattleNet(launch.FileName);
                        TraceCase20Launch("BattleNet authorized existing-window restore requested once; foregroundResult="+restored);
                    }
                }
                bool ready=false;
                for(int i=0;i<40;i++)
                {
                    await Task.Delay(500);
                    requireContext();
                    if(confirmedSession())return false;
                    if(IsBattleNetRunning(launch.FileName,true))
                    {
                        ready=true;
                        break;
                    }
                }
                if(!ready)
                    throw new IOException("Battle.net이 실행 중이지만 준비되지 않았습니다. "+
                        "앱의 로그인·업데이트를 마친 뒤 스타2 실행을 다시 눌러 주세요.");
            }
            requireContext();
            if(confirmedSession())return !wasRunning;
            // A cold Battle.net opens Home, and a warm client can be on a
            // different product. Select the exact SC2 navigation tab once;
            // this is UI navigation, not an SSO or game-launch request.
            bool prepareProduct=userAuthorizedActivation;
            if(prepareProduct)
                await PrepareStarCraftProductPageAsync(launch.FileName,
                    requireContext,confirmedSession);
            requireContext();
            if(confirmedSession())return !wasRunning;
            // Recheck readiness at dispatch, not just before the settle delay.
            // A matching client process is advisory, not authentication.
            TraceCase20Launch("BattleNet Play preflight begin explicitActivationAuthorized="+
                userAuthorizedActivation+" warmClient="+wasRunning);
            if(!IsBattleNetPlayAvailable(launch.FileName,userAuthorizedActivation))
                throw new IOException("Battle.net 스타크래프트 II 화면에서 '플레이' 버튼을 확인하지 못했습니다. 업데이트 또는 다른 화면에서는 실행 요청을 보내지 않았습니다. 스타2 제품 화면의 플레이 상태를 확인한 뒤 다시 시도해 주세요.");
            requireContext();
            if(confirmedSession())return !wasRunning;
            // The callback is not evidence of process creation. Once the
            // actual request starts, no fallback or repeat is safe without
            // independent confirmation of the pending request's disposition.
            requireContext();
            if(confirmedSession())return !wasRunning;
            try
            {
                StartVerified(launch);
                const int polls=120;
                for(int i=0;i<polls;i++)
                {
                    requireContext();
                    if(safeGameAppeared())return !wasRunning;
                    await Task.Delay(500);
                    requireContext();
                }
                if(safeGameAppeared())return !wasRunning;
            }
            catch(Exception error)
            {
                throw new CcmSsoUncertainException(
                    "Battle.net 실행 요청 이후 상태 확인에 실패했습니다. 중복 실행을 보내지 않았습니다. "+error.Message,error);
            }
            throw new CcmSsoUncertainException(
                "Battle.net은 열렸지만 스타크래프트 II 실행이 확인되지 않았습니다. "+
                "60초 동안 프로세스를 관측했으며 요청은 반복하지 않았습니다. "+
                "Battle.net에서 실행 대기가 끝났는지 확인한 뒤 다시 선택해 주세요.");
        }

        internal static ProcessStartInfo Save(string gameRoot,string selectedFile)
        {
            if(String.IsNullOrWhiteSpace(selectedFile)||
                !String.Equals(Path.GetExtension(selectedFile),".SC2Save",StringComparison.OrdinalIgnoreCase)||
                !File.Exists(selectedFile)||new FileInfo(selectedFile).Length==0)
                throw new InvalidDataException("사용자가 선택한 유효한 .SC2Save 저장 파일이 필요합니다.");
            string file=Path.GetFullPath(selectedFile);
            // SC2Switcher is also the registered handler for .SC2Save files.
            // The quoted path is passed as an argument, never via a shell.
            // Windows' .SC2Save handler uses exactly this path. Direct save
            // launch cannot inherit Battle.net's SSO in the verified PC.
            return new ProcessStartInfo(GameSwitcher(gameRoot),"\""+file+"\"") {
                UseShellExecute=false,WorkingDirectory=Path.GetFullPath(gameRoot)
            };
        }
    }

    internal static class CcmDifficultyPreference
    {
        internal static CcmDifficulty Load(string file)
        {
            try
            {
                if(!File.Exists(file)||new FileInfo(file).Length>1024)return CcmDifficulty.Normal;
                CcmDifficulty value;
                if(Enum.TryParse<CcmDifficulty>(Data.Read<string>(file),out value)&&
                    value>=CcmDifficulty.Easy&&value<=CcmDifficulty.Brutal)return value;
            }
            catch(Exception){}
            return CcmDifficulty.Normal;
        }
        internal static void Save(string file,CcmDifficulty value)
        {
            if(value<CcmDifficulty.Easy||value>CcmDifficulty.Brutal)throw new ArgumentOutOfRangeException("value");
            if(File.Exists(file)&&Load(file)==value)return;
            ResetOwnedArtifact.WriteJson(file,value.ToString(),"ccm-difficulty");
        }
    }
    // Keep native radio semantics, with predictable multiline text painting.
    internal sealed class CcmDifficultyChoice : RadioButton
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if(Width<2||Height<2)return;
            using(var brush=new System.Drawing.Drawing2D.LinearGradientBrush(ClientRectangle,
                Color.FromArgb(Math.Min(255,BackColor.R+12),Math.Min(255,BackColor.G+12),Math.Min(255,BackColor.B+12)),
                BackColor,90f))e.Graphics.FillRectangle(brush,ClientRectangle);
            using(var pen=new Pen(FlatAppearance.BorderColor))
                e.Graphics.DrawRectangle(pen,0,0,Math.Max(0,Width-1),Math.Max(0,Height-1));
            var textBounds=new Rectangle(6,3,Math.Max(1,ClientSize.Width-12),Math.Max(1,ClientSize.Height-6));
            TextRenderer.DrawText(e.Graphics,Text,Font,textBounds,Enabled?ForeColor:GlassTheme.Muted,
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-4,-4));
        }
    }
    internal sealed class CcmCampaignLaunchDialog : ThemeForm
    {
        internal CcmLaunchChoice Choice {get;private set;}
        internal CcmDifficulty Difficulty {get;private set;}
        internal string StartPart {get;private set;}
        internal CcmExecutionMethod ExecutionMethod {get;private set;}
        readonly CcmExecutionPreference executionPreferences;
        readonly Action<CcmExecutionPreference> rememberExecution;
        CcmDifficulty preferredDifficulty;
        readonly Action<CcmDifficulty> rememberDifficulty;
        readonly List<RadioButton> difficultyOptions=new List<RadioButton>();
        bool syncingDifficulty;
        readonly TableLayoutPanel launchLayout;
        readonly TableLayoutPanel primaryChoices;
        readonly Panel advancedViewport;
        readonly RowStyle advancedRow;
        readonly MetalButton advancedToggle;
        readonly Label detailedHelp;
        readonly MetalButton helpToggle;
        bool advancedExpanded;
        bool helpExpanded;
        bool fittingLaunchText;
        bool launchCaptionFitQueued;
        int compactClientHeight;
        int grownTargetClientHeight;
        bool grewForAdvanced;
        Panel primaryViewport;
        bool arrangingPrimaryViewport;
        internal bool AdvancedOptionsExpanded {get{return advancedExpanded;}}
        protected override bool ShowWithoutActivation {
            get {
                return base.ShowWithoutActivation;
            }
        }

        internal CcmCampaignLaunchDialog(Campaign item):this(item,CcmDifficulty.Normal,null){}
        internal CcmCampaignLaunchDialog(Campaign item,CcmDifficulty preferred,Action<CcmDifficulty> remember)
            :this(item,preferred,remember,new CcmExecutionPreference(),null){}
        internal CcmCampaignLaunchDialog(Campaign item,CcmDifficulty preferred,
            Action<CcmDifficulty> remember,CcmExecutionPreference execution,
            Action<CcmExecutionPreference> rememberMethod)
        {
            executionPreferences=execution??new CcmExecutionPreference();rememberExecution=rememberMethod;
            preferredDifficulty=preferred>=CcmDifficulty.Easy&&preferred<=CcmDifficulty.Brutal?preferred:CcmDifficulty.Normal;
            rememberDifficulty=remember;
            StartPart="main";
            if(item==null||!CampaignApplyMode.ForCcm(item))
                throw new InvalidDataException("CCM 캠페인 실행 정보가 없습니다.");
            Choice=CcmLaunchChoice.Cancel;Difficulty=CcmDifficulty.Unspecified;
            Text="캠페인 실행 · "+item.name;ShowInTaskbar=false;
            ClientSize=new Size(920,694);MinimumSize=new Size(780,664);
            Padding=new Padding(22,18,22,16);StartPosition=FormStartPosition.CenterParent;
            launchLayout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,
                Margin=Padding.Empty,BackColor=Color.Transparent};
            launchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            launchLayout.RowStyles.Add(new RowStyle(SizeType.Absolute,100));
            launchLayout.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
            launchLayout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            launchLayout.RowStyles.Add(new RowStyle(SizeType.Absolute,0));
            advancedRow=new RowStyle(SizeType.Absolute,0);launchLayout.RowStyles.Add(advancedRow);
            launchLayout.RowStyles.Add(new RowStyle(SizeType.Absolute,56));
            var heading=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty,BackColor=Color.Transparent};
            heading.RowStyles.Add(new RowStyle(SizeType.Absolute,20));heading.RowStyles.Add(new RowStyle(SizeType.Percent,100));heading.RowStyles.Add(new RowStyle(SizeType.Absolute,24));
            heading.Controls.Add(new Label {Text="CAMPAIGN CONTROL",Dock=DockStyle.Fill,Font=new Font("Consolas",8.5f,FontStyle.Bold),ForeColor=GlassTheme.Accent},0,0);
            heading.Controls.Add(new Label {Text=item.name,Dock=DockStyle.Fill,Font=new Font("맑은 고딕",16,FontStyle.Bold),ForeColor=GlassTheme.Text,
                TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,AccessibleName=item.name},0,1);
            heading.Controls.Add(new Label {Text=CcmCampaignLaunch.Family(item.slot),Dock=DockStyle.Fill,Font=new Font("맑은 고딕",9),ForeColor=GlassTheme.Muted},0,2);
            var intro=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,250));
            intro.Controls.Add(new Label {Text="실행 방식을 고르고, 새 캠페인 난이도를 선택하세요.",
                Dock=DockStyle.Fill,ForeColor=GlassTheme.Muted,Font=new Font("맑은 고딕",10),
                TextAlign=ContentAlignment.MiddleLeft},0,0);
            var loginSettings=new LinkLabel {Text="즉시 실행 로그인 설정",AccessibleName="즉시 실행 로그인 설정",
                Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleRight,LinkColor=GlassTheme.Accent};
            loginSettings.LinkClicked+=delegate {using(var dialog=new CcmDirectLoginSettingsDialog())dialog.ShowDialog(this);};
            intro.Controls.Add(loginSettings,1,0);
            var availableParts=CcmCampaignLaunch.StartOptions(item);
            if(item.slot=="lotv")
            {
                intro.RowCount=2;intro.RowStyles.Add(new RowStyle(SizeType.Absolute,40));intro.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
                launchLayout.RowStyles[1].Height=82;ClientSize=new Size(ClientSize.Width,ClientSize.Height+42);
                var partLine=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.LeftToRight,WrapContents=false,Margin=Padding.Empty};
                partLine.Controls.Add(new Label {Text="시작 구간",AutoSize=true,ForeColor=GlassTheme.Muted,Margin=new Padding(0,8,10,0)});
                if(availableParts.Count>0)
                {
                    int main=availableParts.FindIndex(x=>x.Key=="main");
                    StartPart=availableParts[main>=0?main:0].Key;
                    foreach(var option in availableParts)
                    {
                        var part=new RadioButton {Text=option.ToString(),Tag=option.Key,AutoSize=true,
                            Name="campaignStartPart"+option.Key,Checked=option.Key==StartPart,ForeColor=GlassTheme.Text,
                            BackColor=Color.Transparent,Margin=new Padding(4,7,12,0)};
                        part.CheckedChanged+=delegate {if(part.Checked)StartPart=(string)part.Tag;};
                        partLine.Controls.Add(part);
                    }
                    partLine.Controls.Add(new Label {Text="모드에 포함된 구간만 표시합니다.",AutoSize=true,ForeColor=GlassTheme.Muted,Font=new Font("맑은 고딕",9),Margin=new Padding(10,9,0,0)});
                }
                else partLine.Controls.Add(new Label {Text="구간 구성이 확인되지 않아 기본 본편으로 시작합니다.",AutoSize=true,ForeColor=GlassTheme.Muted,Margin=new Padding(0,8,0,0)});
                intro.Controls.Add(partLine,0,1);intro.SetColumnSpan(partLine,2);
            }

            primaryChoices=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,
                Margin=Padding.Empty,BackColor=Color.Transparent};
            primaryChoices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            primaryChoices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            primaryChoices.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            primaryChoices.Controls.Add(FourChoiceMode("Battle.net 실행","배틀넷으로 새 캠페인","배틀넷으로 이어하기",
                CcmLaunchChoice.QuickLaunch,CcmLaunchChoice.DirectContinue,
                "Battle.net에 로그인한 뒤 실행합니다.","battleNet"),0,0);
            primaryChoices.Controls.Add(FourChoiceMode("즉시 실행","즉시 새 캠페인","즉시 이어하기",
                CcmLaunchChoice.DirectGame,CcmLaunchChoice.DirectResume,
                "SC2에 직접 로그인해 실행합니다.","direct"),1,0);
            // Compatibility fields for development inspectors. There are no
            // additional launch actions or expansion panels in the visible UI.
            advancedViewport=new Panel {Visible=false};advancedToggle=new MetalButton {GradientSurface=true,Visible=false};
            helpToggle=new MetalButton {GradientSurface=true,Visible=false};detailedHelp=new Label {Visible=false};
            advancedViewport.Controls.Add(advancedToggle);advancedViewport.Controls.Add(helpToggle);
            advancedViewport.Controls.Add(detailedHelp);launchLayout.Controls.Add(advancedViewport,0,4);
            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));
            footer.Controls.Add(new Label {Text="이어하기에서 해당 캠페인의 저장을 선택합니다.",Dock=DockStyle.Fill,
                TextAlign=ContentAlignment.MiddleLeft,ForeColor=GlassTheme.Muted,Font=new Font("맑은 고딕",9.5f)},0,0);
            var cancel=new MetalButton {GradientSurface=true,Text="취소",AccessibleName="실행 취소",Dock=DockStyle.Fill,
                Margin=new Padding(8,8,0,4),DialogResult=DialogResult.Cancel};CancelButton=cancel;
            footer.Controls.Add(cancel,1,0);
            launchLayout.Controls.Add(heading,0,0);launchLayout.Controls.Add(intro,0,1);
            primaryViewport=new Panel {Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
            primaryChoices.Dock=DockStyle.Top;primaryViewport.Controls.Add(primaryChoices);
            primaryViewport.SizeChanged+=delegate {FitPrimaryChoicesViewport();};
            launchLayout.Controls.Add(primaryViewport,0,2);launchLayout.Controls.Add(footer,0,5);
            Controls.Add(launchLayout);
            Action fitWindow=()=>{if(Visible&&WindowState==FormWindowState.Normal)
                Location=ConstrainWindowOrigin(Bounds,Screen.FromRectangle(Bounds).WorkingArea);};
            Shown+=delegate {FitPrimaryChoicesViewport();CenterOnLaunchOwner(this,Owner);fitWindow();QueueLaunchCaptionFit();};
            SizeChanged+=delegate {FitPrimaryChoicesViewport();fitWindow();QueueLaunchCaptionFit();};
            foreach(Control caption in LaunchDescendants(this))
            {
                if(!(caption is Label)&&!(caption is MetalButton)&&!(caption is RadioButton))continue;
                Control bound=caption;bound.SizeChanged+=delegate {QueueLaunchCaptionFit();};
                bound.FontChanged+=delegate {QueueLaunchCaptionFit();};
                bound.HandleCreated+=delegate {QueueLaunchCaptionFit();};
            }
            KeyPreview=true;KeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.KeyCode==Keys.Escape){e.Handled=true;DialogResult=DialogResult.Cancel;}
            };
        }

        internal void FitPrimaryChoicesViewport()
        {
            if(arrangingPrimaryViewport || primaryViewport==null || primaryViewport.ClientSize.Width<=0)return;
            arrangingPrimaryViewport=true;
            try {
                int required=1;
                foreach(TableLayoutPanel mode in primaryChoices.Controls) {
                    int fixedRows=(int)Math.Ceiling(mode.RowStyles.Cast<RowStyle>()
                        .Where(x=>x.SizeType==SizeType.Absolute).Sum(x=>x.Height));
                    var hint=mode.GetControlFromPosition(0,8);
                    int hintHeight=hint==null?0:TextLayout.Measure(hint,hint.Text,
                        Math.Max(1,mode.ClientSize.Width-mode.Padding.Horizontal)).Height;
                    required=Math.Max(required,fixedRows+Math.Max(24,hintHeight)+mode.Padding.Vertical+mode.Margin.Vertical);
                }
                int fixedOuter=(int)Math.Ceiling(launchLayout.RowStyles.Cast<RowStyle>()
                    .Where(x=>x.SizeType==SizeType.Absolute).Sum(x=>x.Height));
                int frame=Height-ClientSize.Height;
                int available=Screen.FromControl(Owner??this).WorkingArea.Height;
                MinimumSize=new Size(MinimumSize.Width,Math.Min(available,required+fixedOuter+Padding.Vertical+frame));
                primaryChoices.Height=Math.Max(primaryViewport.ClientSize.Height,required);
            }finally{arrangingPrimaryViewport=false;}
        }

        TableLayoutPanel FourChoiceMode(string title,string newTitle,string continueTitle,
            CcmLaunchChoice newChoice,CcmLaunchChoice continueChoice,string note,string prefix)
        {
            var mode=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=9,
                Padding=new Padding(18),Margin=new Padding(7),BackColor=GlassTheme.Surface};
            mode.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int height in new[]{34,28,44,76,24,48,18,70})mode.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
            mode.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            mode.Controls.Add(new Label {Text=title,Dock=DockStyle.Fill,Font=new Font("맑은 고딕",15,FontStyle.Bold),ForeColor=GlassTheme.Text,TextAlign=ContentAlignment.MiddleLeft},0,0);
            mode.Controls.Add(new Label {Text=note,Dock=DockStyle.Fill,Font=new Font("맑은 고딕",9),ForeColor=GlassTheme.Muted,TextAlign=ContentAlignment.MiddleLeft},0,1);
            mode.Paint+=delegate(object sender,PaintEventArgs e){
                if(mode.Width<2||mode.Height<2)return;
                using(var brush=new System.Drawing.Drawing2D.LinearGradientBrush(mode.ClientRectangle,GlassTheme.Field,GlassTheme.Surface,105f))
                    e.Graphics.FillRectangle(brush,mode.ClientRectangle);
                using(var pen=new Pen(Color.FromArgb(80,GlassTheme.Accent)))e.Graphics.DrawRectangle(pen,0,0,mode.Width-1,mode.Height-1);
                using(var pen=new Pen(GlassTheme.Accent,2))e.Graphics.DrawLine(pen,18,0,mode.Width-18,0);
            };
            var methodChoice=new FlowLayoutPanel {Name=prefix+"ExecutionMethod",AccessibleName=title+" 실행 방식",
                Dock=DockStyle.Fill,FlowDirection=FlowDirection.LeftToRight,WrapContents=false,Margin=new Padding(0,3,0,8),BackColor=Color.Transparent};
            var fastMethod=new RadioButton {Text="맵 바로 로딩 · 빠름",AutoSize=true,ForeColor=GlassTheme.Text,
                Name=prefix+"MapLoad",Margin=new Padding(0,5,12,0),Checked=executionPreferences.Get(prefix)!=CcmExecutionMethod.MenuAutomation};
            var menuMethod=new RadioButton {Text="자동 클릭 · 느림",AutoSize=true,ForeColor=GlassTheme.Text,
                Name=prefix+"MenuAutomation",Margin=new Padding(0,5,0,0),Checked=executionPreferences.Get(prefix)==CcmExecutionMethod.MenuAutomation};
            Action rememberMethod=()=>{
                executionPreferences.Set(prefix,menuMethod.Checked?CcmExecutionMethod.MenuAutomation:CcmExecutionMethod.MapLoad);
                if(rememberExecution!=null)try{rememberExecution(executionPreferences);}
                catch(Exception error){using(var message=new AppDialog("실행 방식 저장","선택한 실행 방식을 저장하지 못했습니다.\n"+error.Message))message.ShowDialog(this);}
            };
            fastMethod.CheckedChanged+=delegate {if(fastMethod.Checked)rememberMethod();};
            menuMethod.CheckedChanged+=delegate {if(menuMethod.Checked)rememberMethod();};
            methodChoice.Controls.Add(fastMethod);methodChoice.Controls.Add(menuMethod);mode.Controls.Add(methodChoice,0,2);
            var start=new MetalButton {GradientSurface=true,Text=newTitle,AccessibleName=newTitle,Name=prefix+"NewCampaign",
                Dock=DockStyle.Fill,Primary=true,Margin=new Padding(0,4,0,6),Font=new Font("맑은 고딕",12,FontStyle.Bold)};
            var levels=ActionGrid(4,1);levels.AccessibleName=title+" 새 캠페인 난이도";
            var values=new[]{CcmDifficulty.Easy,CcmDifficulty.Normal,CcmDifficulty.Hard,CcmDifficulty.Brutal};
            var names=new[]{"쉬움","보통","어려움","아주 어려움"};
            var options=new List<RadioButton>();
            for(int i=0;i<4;i++) {
                var radio=new CcmDifficultyChoice {Text=i==3?"아어":names[i],AccessibleName=title+" 난이도 "+names[i],
                    Name=prefix+"Difficulty"+values[i],Tag=values[i],Checked=values[i]==preferredDifficulty,
                    Dock=DockStyle.Fill,Margin=new Padding(2),ForeColor=GlassTheme.Text,Appearance=Appearance.Button,TextAlign=ContentAlignment.MiddleCenter,FlatStyle=FlatStyle.Flat,
                    Font=new Font("맑은 고딕",9),AutoSize=false};
                options.Add(radio);levels.Controls.Add(radio,i,0);
                Action paintChoice=()=>{radio.BackColor=radio.Checked?Color.FromArgb(GlassTheme.Accent.R/4,GlassTheme.Accent.G/4,GlassTheme.Accent.B/4):GlassTheme.Surface;
                    radio.FlatAppearance.BorderColor=radio.Checked?GlassTheme.Accent:GlassTheme.Muted;};
                radio.CheckedChanged+=delegate {paintChoice();};paintChoice();
                difficultyOptions.Add(radio);
                radio.CheckedChanged+=delegate {
                    if(!radio.Checked||syncingDifficulty)return;
                    preferredDifficulty=(CcmDifficulty)radio.Tag;
                    syncingDifficulty=true;
                    try {foreach(var other in difficultyOptions)other.Checked=(CcmDifficulty)other.Tag==preferredDifficulty;}
                    finally {syncingDifficulty=false;}
                    if(rememberDifficulty!=null)
                    {
                        try {rememberDifficulty(preferredDifficulty);}
                        catch(Exception error){using(var message=new AppDialog("난이도 설정 저장","선택한 난이도를 저장하지 못했습니다.\n"+error.Message))message.ShowDialog(this);}
                    }
                };
            }
            start.Click+=delegate {
                var selected=options.SingleOrDefault(r=>r.Checked);
                if(selected==null)return;
                Difficulty=(CcmDifficulty)selected.Tag;ExecutionMethod=menuMethod.Checked?CcmExecutionMethod.MenuAutomation:CcmExecutionMethod.MapLoad;Choice=newChoice;DialogResult=DialogResult.OK;
            };
            var resume=new MetalButton {GradientSurface=true,Text=continueTitle,AccessibleName=continueTitle,Name=prefix+"Continue",
                Dock=DockStyle.Fill,Margin=new Padding(0,8,0,4),Font=new Font("맑은 고딕",12,FontStyle.Bold)};
            resume.Click+=delegate {ExecutionMethod=menuMethod.Checked?CcmExecutionMethod.MenuAutomation:CcmExecutionMethod.MapLoad;Choice=continueChoice;Difficulty=CcmDifficulty.Unspecified;DialogResult=DialogResult.OK;};
            mode.Controls.Add(start,0,3);
            mode.Controls.Add(new Label {Text="새 캠페인 난이도",Dock=DockStyle.Fill,ForeColor=GlassTheme.Muted,Font=new Font("맑은 고딕",9)},0,4);
            mode.Controls.Add(levels,0,5);
            mode.Controls.Add(new Label {Height=1,Dock=DockStyle.Bottom,BackColor=GlassTheme.Muted,Margin=new Padding(0,8,0,8)},0,6);
            mode.Controls.Add(resume,0,7);
            mode.Controls.Add(new Label {Text="승리·마지막 저장 중 선택합니다.",Dock=DockStyle.Fill,ForeColor=GlassTheme.Muted,
                TextAlign=ContentAlignment.MiddleLeft,Font=new Font("맑은 고딕",9)},0,8);
            return mode;
        }


        static System.Collections.Generic.IEnumerable<Control> LaunchDescendants(Control control)
        {
            foreach(Control child in control.Controls)
            {
                yield return child;
                foreach(Control nested in LaunchDescendants(child))yield return nested;
            }
        }

        // Font changes trigger parent layout. Never make them synchronously
        // from SizeChanged while the parent is still assigning child bounds.
        void QueueLaunchCaptionFit()
        {
            if(launchCaptionFitQueued||fittingLaunchText||IsDisposed||Disposing||!IsHandleCreated)return;
            launchCaptionFitQueued=true;
            BeginInvoke((MethodInvoker)delegate {
                launchCaptionFitQueued=false;
                if(IsDisposed||Disposing)return;
                foreach(var caption in LaunchDescendants(this))FitLaunchCaption(caption);
            });
        }

        void FitLaunchCaption(Control control)
        {
            if(fittingLaunchText||control.IsDisposed||control.ClientSize.Width<24||
                control.ClientSize.Height<16||String.IsNullOrWhiteSpace(control.Text))return;
            var label=control as Label;
            var metal=control as MetalButton;
            var radio=control as RadioButton;
            if(label==null&&metal==null&&radio==null)return;
            fittingLaunchText=true;
            try
            {
                float initial=control.Font.SizeInPoints,minimum=radio!=null?7f:8.5f;
                for(float size=initial;size>=minimum;size-=0.5f)
                {
                    var measure=TextLayout.Measure(control,control.Text,
                        radio!=null?Math.Max(1,control.ClientSize.Width-12):
                        label!=null&&!label.AutoEllipsis?
                            Math.Max(1,control.ClientSize.Width-control.Padding.Horizontal):
                            Int32.MaxValue);
                    int height=radio!=null?measure.Height+6:label!=null?
                        measure.Height+control.Padding.Vertical:
                        control.Font.Height+6;
                    int allowedWidth=radio!=null?control.ClientSize.Width-12:metal!=null?control.ClientSize.Width-18:
                        control.ClientSize.Width-control.Padding.Horizontal;
                    if(height<=control.ClientSize.Height&&
                        (label!=null&&(label.AutoEllipsis||measure.Width<=allowedWidth)||
                         (metal!=null||radio!=null)&&measure.Width<=allowedWidth))
                        break;
                    if(size<=minimum)break;
                    control.Font=new Font(control.Font.FontFamily,Math.Max(minimum,size-0.5f),
                        control.Font.Style,GraphicsUnit.Point);
                }
            }
            finally {fittingLaunchText=false;}
        }

        static Label SectionTitle(string text,bool prominent=false)
        {
            return new Label {Text=text,Dock=DockStyle.Fill,
                Font=new Font("맑은 고딕",prominent?11f:10.5f,FontStyle.Bold),
                ForeColor=GlassTheme.Text,TextAlign=ContentAlignment.MiddleLeft,
                UseMnemonic=false};
        }

        TableLayoutPanel MainChoice(string title,string hint,CcmLaunchChoice choice,bool primary)
        {
            var card=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,
                Padding=new Padding(7,7,7,5),Margin=new Padding(3,2,8,4),
                BackColor=GlassTheme.Surface};
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            card.RowStyles.Add(new RowStyle(SizeType.Percent,65));
            card.RowStyles.Add(new RowStyle(SizeType.Percent,35));
            var button=new MetalButton {GradientSurface=true,Text=title,Dock=DockStyle.Fill,
                Primary=primary,Appearance=ButtonAppearance.Action,
                Margin=Padding.Empty,Font=new Font("맑은 고딕",11.5f,FontStyle.Bold),
                AccessibleName=title,AccessibleDescription=hint};
            button.Click+=delegate {
                Choice=choice;Difficulty=CcmDifficulty.Unspecified;
                DialogResult=DialogResult.OK;
            };
            var note=new Label {Text=hint,Dock=DockStyle.Fill,
                Font=new Font("맑은 고딕",9f),ForeColor=GlassTheme.Muted,
                TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false};
            card.Controls.Add(button,0,0);
            card.Controls.Add(note,0,1);
            return card;
        }

        static TableLayoutPanel ActionGrid(int columns,int rows)
        {
            var grid=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=columns,
                RowCount=rows,Margin=Padding.Empty,BackColor=Color.Transparent};
            for(int col=0;col<columns;col++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/columns));
            for(int row=0;row<rows;row++)
                grid.RowStyles.Add(new RowStyle(SizeType.Percent,100f/rows));
            return grid;
        }

        static void AddStackItem(TableLayoutPanel stack,Control item)
        {
            int index=stack.RowCount++;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(item,0,index);
        }

        static void AddSection(TableLayoutPanel stack,string title,string note,
            TableLayoutPanel buttons,int height)
        {
            var box=new TableLayoutPanel {Dock=DockStyle.Top,ColumnCount=1,RowCount=3,
                AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                Padding=new Padding(3,7,3,8),Margin=new Padding(2,3,3,5),
                BackColor=GlassTheme.Field};
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            var heading=SectionTitle(title);
            heading.Padding=new Padding(7,0,0,0);
            var hint=new Label {Text=note,Dock=DockStyle.Fill,
                Font=new Font("맑은 고딕",9f),ForeColor=GlassTheme.Muted,
                TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,
                Padding=new Padding(7,0,2,0)};
            box.Controls.Add(heading,0,0);
            box.Controls.Add(buttons,0,1);
            box.Controls.Add(hint,0,2);
            AddStackItem(stack,box);
        }

        void FitDetailedHelp()
        {
            if(!helpExpanded||advancedViewport.ClientSize.Width<=0)return;
            int width=Math.Max(220,advancedViewport.ClientSize.Width-
                SystemInformation.VerticalScrollBarWidth-30);
            detailedHelp.MaximumSize=new Size(width,0);
        }


        // An expanding dialog can outgrow the space beneath its initial
        // position, especially beside a taskbar or on a secondary monitor.
        // Keep the entire native frame on the chosen monitor when it fits.
        // This is deliberately not used for off-screen QA previews.
        internal static void CenterOnLaunchOwner(Form dialog,Form host)
        {
            if(host==null||host.IsDisposed||host.WindowState==FormWindowState.Minimized)return;
            Rectangle work=Screen.FromControl(host).WorkingArea;
            dialog.MinimumSize=new Size(Math.Min(dialog.MinimumSize.Width,work.Width),Math.Min(dialog.MinimumSize.Height,work.Height));
            dialog.Size=new Size(Math.Min(dialog.Width,work.Width),Math.Min(dialog.Height,work.Height));
            Rectangle bounds=dialog.Bounds;
            bounds.Location=new Point(host.Left+(host.Width-bounds.Width)/2,
                host.Top+(host.Height-bounds.Height)/2);
            dialog.Location=ConstrainWindowOrigin(bounds,work);
        }

        internal static Point ConstrainWindowOrigin(Rectangle window,Rectangle work)
        {
            if(work.Width<=0||work.Height<=0)return window.Location;
            int lastX=Math.Max(work.Left,work.Right-window.Width);
            int lastY=Math.Max(work.Top,work.Bottom-window.Height);
            return new Point(Math.Max(work.Left,Math.Min(window.Left,lastX)),
                Math.Max(work.Top,Math.Min(window.Top,lastY)));
        }

        void RefreshResponsiveAdvancedLayout() { }

        void SetAdvancedOptionsExpanded(bool expand) { }

        void AddOption(TableLayoutPanel layout,int index,string text,CcmLaunchChoice value)
        {
            var button=new MetalButton {GradientSurface=true,Text=text,Dock=DockStyle.Fill,
                MinimumSize=new Size(100,42),Margin=new Padding(4),
                Font=new Font("맑은 고딕",10f,FontStyle.Bold),AccessibleName=text};
            button.Click+=delegate {Choice=value;Difficulty=CcmDifficulty.Unspecified;DialogResult=DialogResult.OK;};
            layout.Controls.Add(button,index%layout.ColumnCount,index/layout.ColumnCount);
        }
        void AddDifficulty(TableLayoutPanel layout,int index,string text,CcmDifficulty level,
            CcmLaunchChoice choice=CcmLaunchChoice.QuickLaunch)
        {
            var button=new MetalButton {GradientSurface=true,Text=text,Dock=DockStyle.Fill,Margin=new Padding(4),
                Font=new Font("맑은 고딕",10f,FontStyle.Bold),AccessibleName="새 캠페인 난이도 "+text};
            button.Click+=delegate {Choice=choice;Difficulty=level;DialogResult=DialogResult.OK;};
            layout.Controls.Add(button,index%layout.ColumnCount,index/layout.ColumnCount);
        }
        void AddResume(TableLayoutPanel layout,int index,string text,CcmLaunchChoice choice)
        {
            var button=new MetalButton {GradientSurface=true,Text=text,Dock=DockStyle.Fill,Margin=new Padding(4),
                Font=new Font("맑은 고딕",10f,FontStyle.Bold),AccessibleName=text};
            button.Click+=delegate {Choice=choice;Difficulty=CcmDifficulty.Unspecified;DialogResult=DialogResult.OK;};
            layout.Controls.Add(button,index%layout.ColumnCount,index/layout.ColumnCount);
        }
    }
    internal sealed class CcmBattleNetFailureNotice : ThemeForm
    {
        internal const string Message="플레이버튼을 못찾았습니다 직접 실행해주세요";
        internal const int AutoCloseMilliseconds=5000;
        readonly System.Windows.Forms.Timer closeTimer=new System.Windows.Forms.Timer {Interval=AutoCloseMilliseconds};
        readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>();
        protected override bool ShowWithoutActivation {get{return true;}}
        internal CcmBattleNetFailureNotice()
        {
            Text="SC2 실행 안내";ShowInTaskbar=false;ControlBox=false;
            FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(590,116);Padding=new Padding(24);
            Controls.Add(new Label {Text=Message,AccessibleName=Message,Dock=DockStyle.Fill,
                ForeColor=GlassTheme.Text,Font=new Font("맑은 고딕",11.5f),TextAlign=ContentAlignment.MiddleCenter});
            closeTimer.Tick+=delegate {closeTimer.Stop();Close();};
            Shown+=delegate {closeTimer.Start();};
            FormClosed+=delegate {closeTimer.Dispose();closed.TrySetResult(true);};
        }
        internal static async Task ShowAsync(IWin32Window owner)
        {
            using(var notice=new CcmBattleNetFailureNotice())
            {
                notice.Show(owner);
                await notice.closed.Task;
            }
        }
    }

    internal sealed class CcmLaunchFailureDialog : ThemeForm
    {
        internal CcmLaunchRecoveryChoice Choice {get;private set;}
        protected override bool ShowWithoutActivation {
            get {
                return base.ShowWithoutActivation;
            }
        }
        internal CcmLaunchFailureDialog(string reason)
        {
            Choice=CcmLaunchRecoveryChoice.Close;
            Text="스타2 자동 실행 실패 · 수동 실행 안내";
            ClientSize=new Size(780,348);MinimumSize=new Size(720,320);
            Padding=new Padding(22);StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;
            var layout=new TableLayoutPanel {
                Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty,
                BackColor=Color.Transparent
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,120));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,74));
            var message=new Label {
                Text="자동 실행에 실패했습니다. 직접 실행해 주세요.\n\n"+
                    "Battle.net 위치를 수동으로 연결하면 다음 자동 실행에도 사용됩니다. "+
                    "연결할 수 없어도 게임 창만 열기는 계속 사용할 수 있습니다.",
                Dock=DockStyle.Fill,Font=new Font("맑은 고딕",10.5f),
                ForeColor=GlassTheme.Text,BackColor=Color.Transparent,
                TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,
                UseMnemonic=false
            };
            var detail=new TextBox {
                Text="확인 내용: "+reason,Dock=DockStyle.Fill,
                ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
                BorderStyle=BorderStyle.None,BackColor=GlassTheme.Background,
                ForeColor=GlassTheme.Muted,Font=new Font("맑은 고딕",10f),
                TabStop=false
            };
            var buttons=new TableLayoutPanel {
                Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,
                BackColor=Color.Transparent,Margin=Padding.Empty
            };
            for(int i=0;i<3;i++)
                buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100/3f));
            Add(buttons,0,"Battle.net 수동 연결",CcmLaunchRecoveryChoice.ConnectBattleNet);
            Add(buttons,1,"게임 창만 열기",CcmLaunchRecoveryChoice.DirectGame);
            Add(buttons,2,"닫기",CcmLaunchRecoveryChoice.Close);
            layout.Controls.Add(message,0,0);
            layout.Controls.Add(detail,0,1);
            layout.Controls.Add(buttons,0,2);
            Controls.Add(layout);
            KeyPreview=true;
            KeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.KeyCode==Keys.Escape){e.Handled=true;DialogResult=DialogResult.Cancel;}
            };
        }
        void Add(TableLayoutPanel layout,int index,string text,CcmLaunchRecoveryChoice value)
        {
            var button=new MetalButton {GradientSurface=true,
                Text=text,Dock=DockStyle.Fill,Margin=new Padding(5),
                Font=new Font("맑은 고딕",10f,FontStyle.Bold),AccessibleName=text
            };
            button.Click+=delegate {
                Choice=value;
                DialogResult=value==CcmLaunchRecoveryChoice.Close?
                    DialogResult.Cancel:DialogResult.OK;
            };
            layout.Controls.Add(button,index,0);
        }
    }

    public sealed partial class Hangar
    {
        // Synthetic launch hooks exist only in development builds. The
        // production assembly must not carry writable QA delegates or fields.
        int ccmLaunchInFlight;
        internal static bool TryBeginCcmLaunch(ref int inFlight)
        {return System.Threading.Interlocked.CompareExchange(ref inFlight,1,0)==0;}
        string ccmLaunchReadinessCacheStamp;
        DateTime ccmLaunchReadinessCacheUtc;
        bool ccmLaunchReadinessCacheValue;
        bool ccmLaunchReadinessCacheSet;

        // One identity observer is shared by the launcher-to-menu handoff.
        // Synthetic sessions exist only for the isolated development harness.
        Func<CcmGameSession> CcmMenuObserver()
        {
            string selectedRoot=game.Text;
            return ()=>CcmDirectLaunch.Observe(selectedRoot);
        }
        CcmGameSession PinCcmMenuSession(Func<CcmGameSession> observe)
        {
            var session=observe();
            if(session==null&&!(isolated&&AppChannel.IsDevelopment))
                throw new IOException("실행된 스타2의 PID·시작 시각·설치 경로를 확인하지 못해 메뉴 입력을 중단했습니다.");
            return session;
        }

        string CcmBattleNetPreferenceFile
        {
            get {
                string profile=isolated?root+"-profile":
                    Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),AppChannel.Profile);
                return Path.Combine(profile,"battlenet-executable.json");
            }
        }
        bool ConnectCcmBattleNet(Action verifyRequestContext=null)
        {
            string selected=null;
            string preferenceFile=CcmBattleNetPreferenceFile;
            var predecessor=Library.OptionalStateProof(preferenceFile);
            using(var picker=new OpenFileDialog {
                Filter="Battle.net 공식 실행기 (Battle.net.exe)|Battle.net.exe",
                Title="Battle.net.exe를 수동으로 찾아 연결",
                CheckFileExists=true,Multiselect=false,FileName="Battle.net.exe"
            })
            {
                string previous=CcmCampaignLaunch.LinkedBattleNet(preferenceFile);
                if(!String.IsNullOrWhiteSpace(previous))
                    picker.InitialDirectory=Path.GetDirectoryName(previous);
                if(picker.ShowDialog(this)!=DialogResult.OK)return false;
                selected=picker.FileName;
            }
            if(String.IsNullOrWhiteSpace(selected))return false;
            // The file picker is modal and may outlive the selected campaign.
            // Never persist a path from a stale launch request.
            if(verifyRequestContext!=null)verifyRequestContext();
            if(!String.Equals(preferenceFile,CcmBattleNetPreferenceFile,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Battle.net 연결 프로필이 변경되었습니다.");
            string linked=CcmCampaignLaunch.LinkBattleNet(preferenceFile,selected,predecessor);
            status.Text="Battle.net 수동 연결 저장 완료 · "+linked+
                " · 다음부터 해당 위치로 자동 실행을 시도합니다.";
            AddJob(status.Text);
            return true;
        }
        void StartCcmProcess(ProcessStartInfo start)
        {
            using(var process=Process.Start(start))
            {
                if(process==null)throw new IOException("실행 요청을 시작하지 못했습니다.");
            }
        }
        async Task<bool> RecoverCcmAutoLaunch(Campaign item,Exception failure,
            CcmLaunchChoice requested,CcmDifficulty difficulty=CcmDifficulty.Unspecified,
            Action verifySelection=null,CcmSaveRecord selectedRecord=null)
        {
            bool locationMissing=false;
            try {CcmCampaignLaunch.BattleNet(CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile));}
            catch(FileNotFoundException) {locationMissing=true;}
            // A valid client path with a launch failure never opens a location
            // picker or sends another SSO/Switcher request. An uncertain prior
            // request also remains single-shot even if its path later vanished.
            if(!locationMissing||failure is CcmSsoUncertainException)
            {
                status.Text=CcmBattleNetFailureNotice.Message;
                AddJob(status.Text);
                TraceCase20Launch("Battle.net launch failed;pathMissing="+locationMissing+
                    ";errorType="+failure.GetType().Name+";manualLocationOffered=false;retrySent=false");
                if(!isolated)await CcmBattleNetFailureNotice.ShowAsync(this);
                if(!IsDisposed&&status.Text==CcmBattleNetFailureNotice.Message)status.Text="";
                return false;
            }
            if(verifySelection!=null)verifySelection();
            if(!ConnectCcmBattleNet(verifySelection))return false;
            if(verifySelection!=null)verifySelection();
            else RequireCcmLaunchStillSafe(item);
            // A newly selected valid Battle.net path is immediately usable.
            // Do not loop indefinitely if the official app still cannot start S2.
            string linkedRetryClient=CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile);
            if(String.IsNullOrWhiteSpace(linkedRetryClient))
                throw new IOException("수동 연결한 Battle.net 실행 경로를 확인할 수 없어 재실행하지 않았습니다.");
            Action verifyRetryContext=()=>{
                if(verifySelection!=null)verifySelection();
                else RequireCcmLaunchStillSafe(item);
                if(!String.Equals(CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile),
                    linkedRetryClient,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Battle.net 수동 연결 경로가 재시도 도중 변경되어 실행하지 않았습니다.");
            };
            Exception retryFailure=null;
            CcmGameSession verifiedRetrySession=null;
            try
            {
                await CcmCampaignLaunch.LaunchStarCraftAsync(
                    game.Text,linkedRetryClient,
                    verifyRetryContext,session=>{
                        if(verifiedRetrySession!=null&&
                            !CcmDirectLaunch.Same(verifiedRetrySession,session))
                            throw new IOException("SSO 복구 대기 중 스타2 프로세스가 교체됐습니다.");
                        verifiedRetrySession=session;
                    },userAuthorizedActivation:true);
            }
            catch(Exception error){retryFailure=error;}
            if(retryFailure!=null)
            {
                status.Text=CcmBattleNetFailureNotice.Message;AddJob(status.Text);
                if(!isolated)await CcmBattleNetFailureNotice.ShowAsync(this);
                if(!IsDisposed&&status.Text==CcmBattleNetFailureNotice.Message)status.Text="";
                return false;
            }
            verifyRetryContext();
            var retryMenuObserver=CcmMenuObserver();
            var retrySession=PinCcmMenuSession(retryMenuObserver);
            if((verifiedRetrySession==null&&!(isolated&&AppChannel.IsDevelopment))||
                (verifiedRetrySession!=null&&
                    !CcmDirectLaunch.Same(verifiedRetrySession,retrySession)))
                throw new IOException("SSO 재시도가 확인한 스타2와 메뉴로 이동할 게임이 달라 자동 입력하지 않았습니다.");
            return await NavigateCcmRequested(item,CcmCampaignLaunch.AuthenticatedMenuChoice(requested),difficulty,
                verifyRetryContext,retrySession,retryMenuObserver,selectedRecord);
        }

        string CcmLaunchReadinessStamp(Campaign item,string mode,string gameRoot)
        {return CcmLaunchReadinessStamp(item,mode,gameRoot,false);}
        string CcmLaunchReadinessStamp(Campaign item,string mode,string gameRoot,bool metadataOnly)
        {
            try
            {
                var state=library.Current();
                if(state==null||state.managed==null||state.originals==null||
                    !String.Equals(state.active,item.id,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(state.versionKey,item.versionKey,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(state.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(state.applyMode,mode,StringComparison.OrdinalIgnoreCase))return null;
                var stamp=new StringBuilder(4096);
                stamp.Append(item.id).Append('|').Append(item.versionKey).Append('|')
                    .Append(item.slot).Append('|').Append(mode).Append('|').Append(state.gameRoot);
                string activePath=Path.Combine(root,"active.json");
                var activeInfo=new FileInfo(activePath);
                if(!activeInfo.Exists)return null;
                stamp.Append("|A:").Append(activeInfo.Length).Append(':')
                    .Append(activeInfo.LastWriteTimeUtc.Ticks).Append(':')
                    // active.json is small. Hash it on every stamp check so
                    // same-size/same-time replacement cannot preserve a stale
                    // readiness cache entry.
                    .Append(Data.Hash(activePath));
                string manifestPath=Path.Combine(library.VersionFolder(item),"manifest.json");
                if(!File.Exists(manifestPath))return null;
                stamp.Append("|M:").Append(Data.Hash(manifestPath));
                long journalLowestValidUsn;
                string journalStamp=CcmLaunchUsnJournalStamp(gameRoot,
                    out journalLowestValidUsn);
                // FSCTL_QUERY_USN_JOURNAL may be denied to a normal
                // interactive process. Per-file USN reads still work without
                // elevation; bind them to the volume identity and skip the
                // retained-journal lower-bound check in that case.
                if(journalStamp==null)
                {
                    journalStamp=CcmLaunchVolumeIdentity(gameRoot);
                    journalLowestValidUsn=0;
                }
                if(journalStamp==null)return null;
                foreach(var node in state.managed)
                {
                    if(CcmForegroundPause.CurrentRequest!=null)CcmForegroundPause.CurrentRequest();
                    if(node==null||String.IsNullOrWhiteSpace(node.path))return null;
                    string full=Path.Combine(gameRoot,node.path);
                    if(node.directory)
                    {
                        var directory=new DirectoryInfo(full);
                        if(!directory.Exists)return null;
                        stamp.Append("|D:").Append(node.path).Append(':')
                            .Append(directory.LastWriteTimeUtc.Ticks).Append(':');
                        string directoryChange=CcmLaunchDirectoryChangeTreeStamp(full,
                            journalStamp,journalLowestValidUsn,false,!metadataOnly);
                        if(directoryChange==null)return null;
                        stamp.Append(directoryChange);
                    }
                    else
                    {
                        var file=new FileInfo(full);
                        if(!file.Exists)return null;
                        string fileUsn=CcmLaunchFileChangeStamp(full,false,false,
                            journalStamp,journalLowestValidUsn,!metadataOnly);
                        if(fileUsn==null)return null;
                        stamp.Append("|F:").Append(node.path).Append(':')
                            .Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks)
                            .Append(':').Append(fileUsn);
                    }
                }
                // Original custody backups are not consumed by launch
                // readiness. They remain fully verified for apply/remove and
                // recovery; reopening hundreds of backup files at every menu
                // checkpoint only added HDD metadata traffic.
                return stamp.ToString();
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return null;}
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,
            IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle handle,uint code,
            IntPtr input,uint inputSize,byte[] output,uint outputSize,
            out uint returned,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
            int informationClass,IntPtr information,uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetVolumeInformation(string root,StringBuilder volumeName,
            uint volumeNameSize,out uint serial,out uint maximumComponentLength,
            out uint fileSystemFlags,StringBuilder fileSystemName,uint fileSystemNameSize);
        static string CcmLaunchVolumeIdentity(string path)
        {
            try
            {
                string root=Path.GetPathRoot(Path.GetFullPath(path));
                if(String.IsNullOrWhiteSpace(root))return null;
                var volumeName=new StringBuilder(64);
                var fileSystemName=new StringBuilder(32);
                uint serial,maximumComponentLength,fileSystemFlags;
                if(GetVolumeInformation(root,volumeName,(uint)volumeName.Capacity,
                    out serial,out maximumComponentLength,out fileSystemFlags,
                    fileSystemName,(uint)fileSystemName.Capacity))
                    return "V:"+serial.ToString("X8")+":"+fileSystemName;
                return "PATH:"+root.ToUpperInvariant();
            }
            catch(Exception){return null;}
        }
        static string CcmLaunchUsnJournalStamp(string path,out long lowestValidUsn)
        {
            lowestValidUsn=0;
            // FSCTL_QUERY_USN_JOURNAL (0x000900F4). Journal ID detects
            // delete/recreate/reset; LowestValidUsn detects a record that
            // has fallen out of the retained journal window. NextUsn is
            // intentionally excluded because unrelated writes would defeat
            // the cache on every checkpoint.
            const uint FsctlQueryUsnJournal=0x000900F4;
            const uint GenericRead=0x80000000;
            const uint ShareRead=1,ShareWrite=2,ShareDelete=4,OpenExisting=3;
            string root=Path.GetPathRoot(Path.GetFullPath(path));
            if(String.IsNullOrWhiteSpace(root)||root.Length<2||root[1]!=':')return null;
            string volume="\\\\.\\"+root.Substring(0,2);
            using(var handle=CreateFile(volume,GenericRead,
                ShareRead|ShareWrite|ShareDelete,IntPtr.Zero,OpenExisting,0,IntPtr.Zero))
            {
                if(handle==null||handle.IsInvalid)return null;
                byte[] buffer=new byte[80];uint returned;
                if(!DeviceIoControl(handle,FsctlQueryUsnJournal,IntPtr.Zero,0,
                    buffer,(uint)buffer.Length,out returned,IntPtr.Zero)||returned<40)
                    return null;
                ulong journalId=BitConverter.ToUInt64(buffer,0);
                long firstUsn=BitConverter.ToInt64(buffer,8);
                lowestValidUsn=BitConverter.ToInt64(buffer,24);
                if(journalId==0||firstUsn<0||lowestValidUsn<0)return null;
                return "J:"+journalId.ToString("X16")+":"+
                    firstUsn.ToString("X16")+":"+lowestValidUsn.ToString("X16");
            }
        }
        internal static string CcmLaunchFileUsnStamp(string path,bool directory)
        {
            // FSCTL_READ_FILE_USN_DATA (0x000900EB) returns the NTFS file ID
            // and last-change USN without reading file contents. Unlike size
            // and timestamps, the USN changes when same-size bytes are
            // rewritten and the old last-write time is restored. Include the
            // journal identity/range when accessible; if volume-journal access
            // is denied, bind the per-file USN to the volume serial instead.
            // If per-file USN itself is unavailable, the caller uses SHA-256.
            long lowestValidUsn;
            string journal=CcmLaunchUsnJournalStamp(path,out lowestValidUsn);
            if(journal==null)
            {
                journal=CcmLaunchVolumeIdentity(path);
                lowestValidUsn=0;
            }
            return CcmLaunchFileUsnStamp(path,directory,journal,lowestValidUsn);
        }
        static string CcmLaunchFileUsnStamp(string path,bool directory,
            string journal,long lowestValidUsn)
        {
            if(journal==null)return null;
            const uint ReadAttributes=0x80,ShareRead=1,ShareWrite=2,ShareDelete=4,
                OpenExisting=3,BackupSemantics=0x02000000;
            using(var handle=CreateFile(path,ReadAttributes,ShareRead|ShareWrite|ShareDelete,
                IntPtr.Zero,OpenExisting,BackupSemantics,IntPtr.Zero))
            {
                if(handle==null||handle.IsInvalid)return null;
                return CcmLaunchHandleUsnStamp(handle,journal,lowestValidUsn);
            }
        }
        [ThreadStatic] static byte[] usnReadScratch;
        internal static string CcmLaunchHandleUsnStamp(SafeFileHandle handle,string journal,long lowestValidUsn)
        {
            if(journal==null)return null;
            const uint FsctlReadFileUsnData=0x000900EB;
            byte[] buffer=usnReadScratch??(usnReadScratch=new byte[4096]);uint returned;
            if(!DeviceIoControl(handle,FsctlReadFileUsnData,IntPtr.Zero,0,
                buffer,(uint)buffer.Length,out returned,IntPtr.Zero))return null;
            if(returned<32)return null;
            uint recordLength=BitConverter.ToUInt32(buffer,0);
            ushort major=BitConverter.ToUInt16(buffer,4);
            if(recordLength>returned)return null;
            if(major==2&&recordLength>=60)
            {
                long fileUsn=BitConverter.ToInt64(buffer,24);
                if(fileUsn<=0||fileUsn<lowestValidUsn)return null;
                return journal+":V2:"+BitConverter.ToInt64(buffer,8).ToString("X16")+":"+
                    fileUsn.ToString("X16");
            }
            if(major==3&&recordLength>=76)
            {
                long fileUsn=BitConverter.ToInt64(buffer,40);
                if(fileUsn<=0||fileUsn<lowestValidUsn)return null;
                return journal+":V3:"+BitConverter.ToString(buffer,8,16).Replace("-","")+":"+
                    fileUsn.ToString("X16");
            }
            return null;
        }
        internal static string CcmLaunchInputStateStamp(string path)
        {
            if(!File.Exists(path))return "MISSING";
            return CcmLaunchFileMetadataStamp(path,false)??("SHA256:"+Data.Hash(path));
        }
        internal static string CcmLaunchFileChangeStamp(string path,bool directory,
            bool forceShaFallback)
        {
            long lowestValidUsn=0;
            string journal=forceShaFallback?null:CcmLaunchUsnJournalStamp(path,out lowestValidUsn);
            if(forceShaFallback)lowestValidUsn=0;
            return CcmLaunchFileChangeStamp(path,directory,forceShaFallback,
                journal,lowestValidUsn);
        }
        internal static string CcmLaunchDirectoryChangeTreeStamp(string directory,
            bool forceShaFallback)
        {
            long lowestValidUsn=0;
            string journal=forceShaFallback?null:CcmLaunchUsnJournalStamp(directory,
                out lowestValidUsn);
            if(forceShaFallback)lowestValidUsn=0;
            return CcmLaunchDirectoryChangeTreeStamp(directory,journal,
                lowestValidUsn,forceShaFallback);
        }
        static string CcmLaunchFileChangeStamp(string path,bool directory,
            bool forceShaFallback,string journal,long lowestValidUsn)
        {return CcmLaunchFileChangeStamp(path,directory,forceShaFallback,journal,lowestValidUsn,true);}
        static string CcmLaunchFileChangeStamp(string path,bool directory,
            bool forceShaFallback,string journal,long lowestValidUsn,bool allowShaFallback)
        {
            if(!forceShaFallback)
            {
                string usn,metadata;
                CcmLaunchCombinedFileWitness(path,directory,journal,lowestValidUsn,out usn,out metadata);
                if(usn!=null&&metadata!=null)return usn+"|"+metadata;
                if(usn!=null)return usn;
                if(metadata!=null)return metadata;
            }
            if(!allowShaFallback)return null;
            if(directory)return CcmLaunchDirectoryShaStamp(path);
            return "SHA256:"+Data.Hash(path);
        }
        static string CcmLaunchFileMetadataStamp(string path,bool directory)
        {
            // Metadata-only handles avoid asking for content reads/AV scans.
            // Keep the same file identity, change-time and reparse checks.
            const uint ReadAttributes=0x80,ShareRead=1,ShareWrite=2,ShareDelete=4,
                OpenExisting=3,BackupSemantics=0x02000000;
            try
            {
                using(var handle=CreateFile(path,ReadAttributes,ShareRead|ShareWrite|ShareDelete,
                    IntPtr.Zero,OpenExisting,BackupSemantics,IntPtr.Zero))
                {
                    if(handle==null||handle.IsInvalid)return null;
                    return ReadFileMetadataStamp(handle,path,directory);
                }
            }
            catch(Exception){return null;}
        }
        static string ReadFileMetadataStamp(SafeFileHandle handle,string path,bool directory)
        {
            // FILE_BASIC_INFO = 40 bytes; FileIdInfo = 24 bytes.
            IntPtr basic=Marshal.AllocHGlobal(40),identity=Marshal.AllocHGlobal(24);
            try
            {
                if(!GetFileInformationByHandleEx(handle,0,basic,40)||
                    !GetFileInformationByHandleEx(handle,18,identity,24))return null;
                long changeTime=Marshal.ReadInt64(basic,24);
                uint attributes=unchecked((uint)Marshal.ReadInt32(basic,32));
                ulong volume=unchecked((ulong)Marshal.ReadInt64(identity,0));
                byte[] fileId=new byte[16];Marshal.Copy(IntPtr.Add(identity,8),fileId,0,16);
                var info=directory?(FileSystemInfo)new DirectoryInfo(path):new FileInfo(path);
                if((info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                long bytes=directory?0:((FileInfo)info).Length;
                return "META:"+volume.ToString("X16")+":"+
                    BitConverter.ToString(fileId).Replace("-","")+":"+
                    changeTime.ToString("X16")+":"+attributes.ToString("X8")+":"+
                    bytes.ToString("X16")+":"+info.LastWriteTimeUtc.Ticks.ToString("X16");
            }
            finally{Marshal.FreeHGlobal(basic);Marshal.FreeHGlobal(identity);}
        }
        internal static string CcmLaunchDirectoryUsnTreeStamp(string directory)
        {
            // A directory's own USN is not guaranteed to change when a child
            // file is rewritten. Walk the complete managed tree and pin every
            // directory/file identity+USN, including entries not present in
            // the manifest. This catches unowned additions even if directory
            // timestamps are restored. If any entry lacks a journal witness,
            // the caller switches to the full recursive SHA fallback.
            long lowestValidUsn;
            string journal=CcmLaunchUsnJournalStamp(directory,out lowestValidUsn);
            return CcmLaunchDirectoryUsnTreeStamp(directory,journal,lowestValidUsn);
        }
        static string CcmLaunchDirectoryChangeTreeStamp(string directory,
            string journal,long lowestValidUsn,bool forceShaFallback)
        {return CcmLaunchDirectoryChangeTreeStamp(directory,journal,lowestValidUsn,forceShaFallback,true);}
        static string CcmLaunchDirectoryChangeTreeStamp(string directory,
            string journal,long lowestValidUsn,bool forceShaFallback,bool allowShaFallback)
        {
            if(!forceShaFallback)
            {
                string combined=CcmLaunchCombinedDirectoryTreeStamp(directory,journal,lowestValidUsn);
                if(combined!=null)return combined;
            }
            return allowShaFallback?CcmLaunchDirectoryShaStamp(directory):null;
        }
        static void CcmLaunchCombinedFileWitness(string path,bool directory,string journal,
            long lowestValidUsn,out string usn,out string metadata)
        {
            usn=null;metadata=null;
            const uint ReadAttributes=0x80,ShareRead=1,ShareWrite=2,ShareDelete=4,
                OpenExisting=3,BackupSemantics=0x02000000;
            using(var handle=CreateFile(path,ReadAttributes,ShareRead|ShareWrite|ShareDelete,
                IntPtr.Zero,OpenExisting,BackupSemantics,IntPtr.Zero))
            {
                if(handle==null||handle.IsInvalid)return;
                usn=CcmLaunchHandleUsnStamp(handle,journal,lowestValidUsn);
                metadata=ReadFileMetadataStamp(handle,path,directory);
            }
        }
        static string CcmLaunchCombinedDirectoryTreeStamp(string directory,string journal,long lowestValidUsn)
        {
            try
            {
                Action verify=CcmForegroundPause.CurrentRequest;
                if(verify!=null)verify();
                string rootPath=Path.GetFullPath(directory).TrimEnd('\\','/');
                var pending=new Stack<string>();pending.Push(rootPath);
                var directories=new List<string>();var files=new List<string>();
                while(pending.Count>0)
                {
                    if(verify!=null)verify();
                    string current=pending.Pop();var info=new DirectoryInfo(current);
                    if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                    directories.Add(current);
                    foreach(string child in Directory.GetDirectories(current))
                    {var di=new DirectoryInfo(child);if((di.Attributes&FileAttributes.ReparsePoint)!=0)return null;pending.Push(child);}
                    foreach(string file in Directory.GetFiles(current))
                    {var fi=new FileInfo(file);if((fi.Attributes&FileAttributes.ReparsePoint)!=0)return null;files.Add(file);}
                }
                directories.Sort(StringComparer.OrdinalIgnoreCase);files.Sort(StringComparer.OrdinalIgnoreCase);
                var usnTree=new StringBuilder();var metadataTree=new StringBuilder();
                bool haveUsn=journal!=null,haveMetadata=true;
                foreach(string path in directories.Concat(files))
                {
                    if(verify!=null)verify();
                    bool isDirectory=directories.BinarySearch(path,StringComparer.OrdinalIgnoreCase)>=0;
                    string usn,metadata;
                    CcmLaunchCombinedFileWitness(path,isDirectory,journal,lowestValidUsn,out usn,out metadata);
                    if(usn==null)haveUsn=false;
                    if(metadata==null)haveMetadata=false;
                    string kind=isDirectory?"D:":"F:",relative=path.Substring(rootPath.Length);
                    metadataTree.Append(kind).Append(relative).Append(':').Append(metadata).Append('|');
                    usnTree.Append(kind).Append(relative).Append(':');
                    if(!isDirectory)
                    {var info=new FileInfo(path);usnTree.Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(':');}
                    usnTree.Append(usn).Append('|');
                }
                string u=haveUsn?"USN-TREE:"+usnTree.ToString():null;
                string m=haveMetadata?"META-TREE:"+metadataTree.ToString():null;
                return u!=null&&m!=null?u+"|"+m:(u??m);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return null;}
        }
        static string CcmLaunchDirectoryMetadataTreeStamp(string directory)
        {
            try
            {
                string rootPath=Path.GetFullPath(directory).TrimEnd('\\','/');
                var pending=new Stack<string>();pending.Push(rootPath);
                var directories=new List<string>();var files=new List<string>();
                while(pending.Count>0)
                {
                    string current=pending.Pop();var info=new DirectoryInfo(current);
                    if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                    directories.Add(current);
                    foreach(string child in Directory.GetDirectories(current))
                    {var di=new DirectoryInfo(child);if((di.Attributes&FileAttributes.ReparsePoint)!=0)return null;pending.Push(child);}
                    foreach(string file in Directory.GetFiles(current))
                    {var fi=new FileInfo(file);if((fi.Attributes&FileAttributes.ReparsePoint)!=0)return null;files.Add(file);}
                }
                directories.Sort(StringComparer.OrdinalIgnoreCase);files.Sort(StringComparer.OrdinalIgnoreCase);
                var stamp=new StringBuilder();
                foreach(string path in directories)
                {
                    string metadata=CcmLaunchFileMetadataStamp(path,true);if(metadata==null)return null;
                    stamp.Append("D:").Append(path.Substring(rootPath.Length)).Append(':').Append(metadata).Append('|');
                }
                foreach(string path in files)
                {
                    string metadata=CcmLaunchFileMetadataStamp(path,false);if(metadata==null)return null;
                    stamp.Append("F:").Append(path.Substring(rootPath.Length)).Append(':').Append(metadata).Append('|');
                }
                return "META-TREE:"+stamp.ToString();
            }
            catch(Exception){return null;}
        }
        static string CcmLaunchDirectoryUsnTreeStamp(string directory,
            string journal,long lowestValidUsn)
        {
            if(journal==null)return null;
            try
            {
                string rootPath=Path.GetFullPath(directory).TrimEnd('\\','/');
                var pending=new Stack<string>();pending.Push(rootPath);
                var directories=new List<string>();var files=new List<string>();
                while(pending.Count>0)
                {
                    string current=pending.Pop();
                    var info=new DirectoryInfo(current);
                    if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                    directories.Add(current);
                    foreach(string child in Directory.GetDirectories(current))
                    {
                        var childInfo=new DirectoryInfo(child);
                        if((childInfo.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                        pending.Push(child);
                    }
                    foreach(string file in Directory.GetFiles(current))
                    {
                        var fileInfo=new FileInfo(file);
                        if((fileInfo.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                        files.Add(file);
                    }
                }
                directories.Sort(StringComparer.OrdinalIgnoreCase);
                files.Sort(StringComparer.OrdinalIgnoreCase);
                var stamp=new StringBuilder();
                foreach(string path in directories)
                {
                    string usn=CcmLaunchFileUsnStamp(path,true,journal,lowestValidUsn);
                    if(usn==null)return null;
                    stamp.Append("D:").Append(path.Substring(rootPath.Length)).Append(':')
                        .Append(usn).Append('|');
                }
                foreach(string path in files)
                {
                    string usn=CcmLaunchFileUsnStamp(path,false,journal,lowestValidUsn);
                    if(usn==null)return null;
                    var info=new FileInfo(path);
                    stamp.Append("F:").Append(path.Substring(rootPath.Length)).Append(':')
                        .Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks)
                        .Append(':').Append(usn).Append('|');
                }
                return "USN-TREE:"+stamp.ToString();
            }
            catch(Exception){return null;}
        }
        static string CcmLaunchDirectoryShaStamp(string directory)
        {
            // Non-NTFS/unsupported-USN fallback. Enumerate without following
            // junctions or reparse points and hash every regular file. This is
            // intentionally expensive but only used when a reliable journal
            // witness is unavailable; fail closed on any ambiguous node.
            try
            {
                var pending=new Stack<string>();pending.Push(Path.GetFullPath(directory));
                var entries=new List<string>();
                while(pending.Count>0)
                {
                    string current=pending.Pop();
                    var info=new DirectoryInfo(current);
                    if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                    foreach(string child in Directory.GetDirectories(current))
                    {
                        var childInfo=new DirectoryInfo(child);
                        if((childInfo.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                        pending.Push(child);
                    }
                    foreach(string file in Directory.GetFiles(current))
                    {
                        var fileInfo=new FileInfo(file);
                        if((fileInfo.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                        entries.Add(file);
                    }
                }
                entries.Sort(StringComparer.OrdinalIgnoreCase);
                var stamp=new StringBuilder();
                foreach(string file in entries)
                {
                    var info=new FileInfo(file);
                    stamp.Append(Path.GetFullPath(file).Substring(
                        Path.GetFullPath(directory).TrimEnd('\\','/').Length))
                        .Append(':').Append(info.Length).Append(':')
                        .Append(info.LastWriteTimeUtc.Ticks).Append(':')
                        .Append(Data.Hash(file)).Append('|');
                }
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    return "SHA256-DIR:"+BitConverter.ToString(
                        sha.ComputeHash(Encoding.UTF8.GetBytes(stamp.ToString()))).Replace("-","");
            }
            catch(Exception){return null;}
        }

        internal bool CcmVersionReadyToLaunch(Campaign item)
        {
            return CcmVersionReadyToLaunch(item,game.Text);
        }
        internal bool CcmVersionReadyToLaunch(Campaign item,string gameRoot)
        {return CcmVersionReadyToLaunch(item,gameRoot,false);}
        internal bool CcmVersionReadyToLaunch(Campaign item,string gameRoot,bool cachedOnly)
        {
            // Another Hangar may be moving these files even when this window
            // has not received its own busy notification.
            try {using(CcmTransitionGate.Enter(library.Root,gameRoot)){}}
            catch(IOException){return false;}
            if(!CampaignApplyMode.ForCcm(item)||
                String.IsNullOrWhiteSpace(item.id)||
                String.IsNullOrWhiteSpace(item.versionKey))return false;
            // Applied id/version alone cannot identify a campaign family.
            // Do not let an outdated or forged card redirect an otherwise
            // verified WoL installation into HotS/LotV/Nova menu actions.
            var installed=library.FindVersion(item.id,item.versionKey);
            if(installed==null||
                !String.Equals(installed.slot,item.slot,StringComparison.OrdinalIgnoreCase))
                return false;
            string mode=applyModeStore.Resolve(item);
            // Physical readiness hashes deployed containers. Repeating the
            // full multi-gigabyte pass at every Battle.net/menu checkpoint can
            // reread gigabytes. The cheap stamp now includes NTFS file ID/USN
            // for every managed file, so same-size rewrites with restored
            // timestamps invalidate the cache. Original custody backups are
            // not consumed by launch readiness; apply/remove/recovery retain
            // their independent full custody verification.
            TraceCase20Launch("CcmVersionReadyToLaunch stamp begin id="+item.id);
            string readinessStamp=CcmLaunchReadinessStamp(item,mode,gameRoot,cachedOnly);
            TraceCase20Launch("CcmVersionReadyToLaunch stamp end id="+item.id+
                " available="+(readinessStamp!=null));
            if(readinessStamp!=null&&ccmLaunchReadinessCacheSet&&
                String.Equals(readinessStamp,ccmLaunchReadinessCacheStamp,StringComparison.Ordinal)&&
                // A launch can legitimately spend several minutes in the
                // Battle.net/native-dialog/menu handoff. Rehashing the same
                // multi-gigabyte SC2Mod payload every 120 seconds made a slow
                // menu transition trigger another full disk read. The stamp
                // is still rebuilt on every call and invalidates this cache
                // when active.json, manifest, or any managed-file USN
                // changes. Keep the verified result for one bounded launch
                // session window rather than repeatedly hashing identical data.
                (DateTime.UtcNow-ccmLaunchReadinessCacheUtc).TotalSeconds<1800)
                return ccmLaunchReadinessCacheValue;
            ccmLaunchReadinessCacheSet=false;
            // Reuse a completed content verification across app restarts only
            // while active.json, the manifest, volume/file identities and every
            // managed-file USN/change time remain exactly the same.
            string proofPath=isolated?CcmReadinessProof.CachePathIn(root+"-profile",root,gameRoot):
                CcmReadinessProof.CachePath(root,gameRoot);
            if(readinessStamp!=null&&CcmReadinessProof.TryRead(proofPath,readinessStamp,DateTime.UtcNow))
            {
                ccmLaunchReadinessCacheStamp=readinessStamp;
                ccmLaunchReadinessCacheUtc=DateTime.UtcNow;
                ccmLaunchReadinessCacheValue=true;ccmLaunchReadinessCacheSet=true;
                TraceCase20Launch("CcmVersionReadyToLaunch persistent proof hit;fullContentRead=false");
                return true;
            }
            // Advisory preflight can reuse an existing exact content proof.
            // A miss must NOT trigger a second multi-gigabyte hash pass here;
            // the normal inspector and the actual transaction remain strict.
            if(cachedOnly)return false;
            bool ready;
            if(library.IsVanillaCcmActive)
            {
                if(mode!=CampaignApplyMode.Ccm&&mode!=CampaignApplyMode.CcmFull)return false;
                var state=library.VanillaActive();
                if(!String.Equals(state.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase))
                    return false;
                var branch=state.branches.FirstOrDefault(x=>
                    String.Equals(x.campaign,item.id,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(x.versionKey,item.versionKey,StringComparison.OrdinalIgnoreCase));
                ready=branch!=null&&library.VanillaApplyMode(item)==mode&&
                    library.VanillaBranchPhysicallyReady(item,gameRoot);
            }
            else
            {
                var applied=library.Current();
                TraceCase20Launch("CcmVersionReadyToLaunch physical begin id="+item.id+
                    " mode="+mode+" game="+gameRoot);
                ready=String.Equals(applied.active,item.id,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(applied.versionKey,item.versionKey,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(applied.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)&&
                    applied.applyMode==mode&&
                    library.ManagedCcmLaunchPhysicallyReady(item,gameRoot);
                TraceCase20Launch("CcmVersionReadyToLaunch physical end id="+item.id+
                    " ready="+ready);
            }
            if(ready&&readinessStamp!=null)
            {
                // The deployment may have changed while the full hash pass
                // was running. Re-read the lightweight USN stamp before
                // publishing the cache proof; a changed or unavailable stamp
                // invalidates the result instead of caching a mixed snapshot.
                string verifiedStamp=CcmLaunchReadinessStamp(item,mode,gameRoot);
                if(!String.Equals(readinessStamp,verifiedStamp,StringComparison.Ordinal))
                {
                    TraceCase20Launch("CcmVersionReadyToLaunch stamp changed during physical verification id="+item.id);
                    return false;
                }
                ccmLaunchReadinessCacheStamp=verifiedStamp;
                ccmLaunchReadinessCacheUtc=DateTime.UtcNow;
                ccmLaunchReadinessCacheValue=true;
                ccmLaunchReadinessCacheSet=true;
                try
                {
                    CcmReadinessProof.Save(proofPath,verifiedStamp,DateTime.UtcNow);
                    TraceCase20Launch("CcmVersionReadyToLaunch persistent proof saved;fullContentVerified=true");
                }
                catch(Exception){TraceCase20Launch("CcmVersionReadyToLaunch persistent proof unavailable;launchVerificationRetained=true");}
            }
            return ready;
        }

        void RequireCcmLaunchStillSafe(Campaign item)
        {
            using(CcmTransitionGate.Enter(library.Root,game.Text))
            {
            if(!CcmVersionReadyToLaunch(item))
                throw new IOException("게임 준비 중 적용 캠페인·버전·방식이 바뀌었습니다. 메뉴 입력을 중단했습니다.");
            if(BankPlaySafety.HasUnresolvedMove(root))
                TraceCase20Launch("Bank recovery pending;game deployment verified;launch remains available");
            }
        }

        Tuple<CcmLaunchChoice,CcmDifficulty,string,CcmExecutionMethod> ShowCcmCampaignLaunchDialogOnUiThread(
            Campaign item)
        {
            Func<Tuple<CcmLaunchChoice,CcmDifficulty,string,CcmExecutionMethod>> show=delegate {
                TraceCase20Launch("LaunchInstalledCcm dialog-create thread="+
                    System.Threading.Thread.CurrentThread.ManagedThreadId+
                    " invokeRequired="+InvokeRequired+
                    " syncContext="+(System.Threading.SynchronizationContext.Current==null?"null":
                        System.Threading.SynchronizationContext.Current.GetType().FullName));
                string difficultyFile=Path.Combine(Path.GetDirectoryName(applyPreferenceFile),"ccm-difficulty.json");
                string methodFile=Path.Combine(Path.GetDirectoryName(applyPreferenceFile),"ccm-execution-method.json");
                using(var dialog=new CcmCampaignLaunchDialog(item,CcmDifficultyPreference.Load(difficultyFile),
                    value=>CcmDifficultyPreference.Save(difficultyFile,value),CcmExecutionPreference.Load(methodFile),
                    value=>CcmExecutionPreference.Save(methodFile,value)))
                {
                    TraceCase20Launch("LaunchInstalledCcm showing native choice dialog id="+
                        item.id+" hwndBefore="+dialog.Handle.ToInt64()+
                        " visible="+dialog.Visible+" owner="+Handle.ToInt64());
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return null;
                    TraceCase20Launch("LaunchInstalledCcm native choice returned choice="+
                        dialog.Choice+" difficulty="+dialog.Difficulty);
                    return Tuple.Create(dialog.Choice,dialog.Difficulty,dialog.StartPart,dialog.ExecutionMethod);
                }
            };
            if(IsDisposed||Disposing)
                throw new ObjectDisposedException("Hangar","캠페인 실행 선택 창을 표시할 소유 창이 종료됐습니다.");
            if(InvokeRequired)
            {
                TraceCase20Launch("LaunchInstalledCcm marshaling native choice to UI thread currentThread="+
                    System.Threading.Thread.CurrentThread.ManagedThreadId+
                    " ownerHandle="+Handle.ToInt64());
                return (Tuple<CcmLaunchChoice,CcmDifficulty,string,CcmExecutionMethod>)Invoke(show);
            }
            return show();
        }
        internal Task<bool> LaunchInstalledCcm(Campaign item)
        {
            return LaunchInstalledCcmPrepared(item,null);
        }
        async Task<bool> LaunchInstalledCcmPrepared(Campaign item,
            Tuple<CcmLaunchChoice,CcmDifficulty,string,CcmExecutionMethod> preparedSelection)
        {
            TraceCase20Launch("LaunchInstalledCcm enter id="+(item==null?"":item.id)+
                " busy="+busy+" inFlight="+ccmLaunchInFlight);
            if(busy||distributionView.DownloadInProgress||
                !TryBeginCcmLaunch(ref ccmLaunchInFlight))
            { status.Text="작업 중에는 캠페인을 실행할 수 없습니다.";return false; }
            // Reserve the launch before the first readiness await. Otherwise
            // two UI messages can both pass readiness and dispatch dialogs/SSO.
            // The existing finally releases every early return and exception.
            CcmLaunchProgress ownProgress=null,launchRequest=null;
            try
            {
            if(ccmLaunchProgress==null)ownProgress=BeginCcmLaunchProgress(item.name,"설치 파일을 확인하고 있습니다.");
            launchRequest=ccmLaunchProgress;
            if(launchRequest!=null)launchRequest.RequireActive();
            if(library.HasUnreviewedApplyIntent)
            {
                // A half-cleared review can have NO original markers while
                // review-operation.pending.json is still authoritative.
                // Never recommend immediate reapply or start official SSO
                // until the same game/Save/Bank evidence has been reviewed.
                status.Text="CCM 적용 또는 승인 복구가 미완료입니다. 설정 > 전환 복구에서 이전 파일·설정·Save·Bank 기록을 검증하고 사용자 확인 후 재시도하세요. 증거가 일치하지 않으면 파일을 보존하며 실행하지 않습니다.";
                if(!isolated)AppDialog.Info(this,status.Text,"CCM 실행 안전 차단");
                return false;
            }
            string readinessGameRoot=game.Text;
            TraceCase20Launch("LaunchInstalledCcm readiness recheck begin id="+item.id+
                " game="+readinessGameRoot);
            bool launchReady;
            using(launchRequest==null?null:launchRequest.SuspendFileWorkTimeout())
                launchReady=await Task.Run(()=>CcmVersionReadyToLaunch(item,readinessGameRoot));
            if(launchRequest!=null)launchRequest.RequireActive();
            TraceCase20Launch("LaunchInstalledCcm readiness recheck result="+launchReady+
                " id="+item.id);
            if(!launchReady)
            {
                status.Text="선택한 CCM의 실제 파일·버전·적용 방식이 현재 설치 상태와 다릅니다. 다른 계열 전환으로 공유 모드가 교체됐을 수 있습니다. 캠페인을 안전하게 재적용한 뒤 실행하세요.";
                if(!isolated)AppDialog.Info(this,status.Text,"CCM 실행 전 확인");
                return false;
            }
            // The selected card is an immutable execution choice even if
            // another window switches to a different *valid* installed CCM
            // while the dialog, picker, Battle.net or OCR is open. Current()
            // alone would approve the newly selected version.
            string selectedId=item.id,selectedVersion=item.versionKey,
                selectedSlot=item.slot,selectedMode=applyModeStore.Resolve(item),
                selectedGameRoot=readinessGameRoot,selectedDocuments=library.CcmSaveDocuments;
            Action verifyIdentity=()=>{
                if(launchRequest!=null)launchRequest.RequireActive();
                if(!String.Equals(item.id,selectedId,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(item.versionKey,selectedVersion,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(item.slot,selectedSlot,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(applyModeStore.Resolve(item),selectedMode,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(game.Text,selectedGameRoot,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(library.CcmSaveDocuments,selectedDocuments,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("선택 후 캠페인·적용 버전·계열·설치·계정 경로가 변경됐습니다. 실행하지 않았습니다.");
            };
            // Login-only and manual Battle.net linking remain available during
            // unresolved Bank movement. They must NOT accept a different valid
            // applied CCM selected while their native dialogs are open.
            Action verifyWithoutBank=()=>{
                verifyIdentity();
                if(!CcmVersionReadyToLaunch(item))
                    throw new IOException("선택 후 실제 적용 캠페인이 바뀌어 Battle.net 요청을 중단했습니다.");
            };
            Action verifySelection=()=>{
                verifyIdentity();
                RequireCcmLaunchStillSafe(item);
            };
            var inputWitness=new CcmLaunchInputWitness(new[]{Path.Combine(root,"active.json"),
                Path.Combine(root,"vanilla-ccm-active.json"),Path.Combine(library.VersionFolder(item),"manifest.json")},
                CcmLaunchInputStateStamp);
            Action verifyAuthenticationInput=()=>{
                verifyIdentity();
                using(CcmTransitionGate.Enter(library.Root,selectedGameRoot))
                {
                    inputWitness.Verify();
                    if(BankPlaySafety.HasUnresolvedMove(root))
                        TraceCase20Launch("Bank recovery pending;authentication identity guards retained");
                }
            };
                CcmLaunchChoice choice;
                CcmDifficulty difficulty=CcmDifficulty.Unspecified;
                string startPart="main";
                CcmExecutionMethod executionMethod=CcmExecutionMethod.MapLoad;
                {
                    TraceCase20Launch("LaunchInstalledCcm dialog-request thread="+
                        System.Threading.Thread.CurrentThread.ManagedThreadId+
                        " invokeRequired="+InvokeRequired+
                        " syncContext="+(System.Threading.SynchronizationContext.Current==null?"null":
                            System.Threading.SynchronizationContext.Current.GetType().FullName));
                    if(launchRequest!=null)launchRequest.SetStage("실행 방식을 선택해 주세요.");
                    var selection=preparedSelection??ShowCcmCampaignLaunchDialogOnUiThread(item);
                    if(selection==null)return false;
                    choice=selection.Item1;
                    difficulty=selection.Item2;startPart=selection.Item3;executionMethod=selection.Item4;
                }
                if(launchRequest!=null){launchRequest.RequireActive();launchRequest.SetStage("선택한 실행을 준비하고 있습니다.");}
                TraceCase20Launch("LaunchInstalledCcm choice="+choice+" difficulty="+difficulty+" method="+executionMethod);
                if(choice==CcmLaunchChoice.Cancel)return false;
                // Immediate actions reuse a pinned officially authenticated
                // SC2 session. DirectGame hands its verified map to Switcher;
                // DirectContinue uses the official in-game save chooser.
                // No credentials or session data are read, copied or injected.
                choice=CcmCampaignLaunch.AuthenticatedImmediateChoice(choice);
                bool isNewCampaign=choice==CcmLaunchChoice.QuickLaunch||choice==CcmLaunchChoice.DirectGame;
                bool nativeNewCampaign=isNewCampaign&&executionMethod==CcmExecutionMethod.MenuAutomation&&CcmCampaignLaunch.UseNativeNewCampaign(item,startPart);
                bool menuResume=executionMethod==CcmExecutionMethod.MenuAutomation&&
                    (choice==CcmLaunchChoice.DirectContinue||choice==CcmLaunchChoice.DirectResume);
                if(isNewCampaign&&executionMethod==CcmExecutionMethod.MenuAutomation&&!nativeNewCampaign)
                    throw new InvalidDataException("선택한 구간 또는 전용 시작맵은 맵 바로 로딩으로 실행해 주세요. 자동 클릭은 기본 본편 새 캠페인에 지원됩니다.");
                Campaign startItem=item;
                if(isNewCampaign&&startPart!="main")
                {
                    var part=CcmCampaignLaunch.StartOptions(item).SingleOrDefault(x=>x.Key==startPart);
                    if(part==null)throw new InvalidDataException("이 모드에서 선택한 시작 구간을 확인하지 못했습니다.");
                    startItem=Data.Json.Deserialize<Campaign>(Data.Json.Serialize(item));startItem.launcherMap=part.Map;
                }

                if(difficulty!=CcmDifficulty.Unspecified&&choice!=CcmLaunchChoice.QuickLaunch&&
                    choice!=CcmLaunchChoice.DirectGame)
                    throw new InvalidDataException("난이도는 새 캠페인 실행 방식에서만 선택할 수 있습니다.");
                if(choice==CcmLaunchChoice.ConnectBattleNet)
                {
                    verifyWithoutBank();
                    return ConnectCcmBattleNet(verifyWithoutBank);
                }
                // Login-only must remain possible while Bank movement is
                // unresolved; no SC2 game, mission, Bank or Save is touched.
                if(choice==CcmLaunchChoice.OpenBattleNet)verifyWithoutBank();
                else verifySelection();
                if(choice!=CcmLaunchChoice.OpenBattleNet&&!EnsureBankPlaySafe())return false;
                if(choice==CcmLaunchChoice.OpenBattleNet)verifyWithoutBank();
                else verifySelection();
                // Explicit resume is not proof that the Banks needed by the
                // campaign are live. Warn before a process/save handoff, while
                // retaining the user's ability to launch a mod deliberately.
                using(var bankRiskDialog=CcmCampaignLaunch.CreateExistingProgressDialog(choice,
                    root,selectedDocuments,item.id))
                {
                    if(bankRiskDialog!=null)
                    {
                        if(bankRiskDialog.ShowDialog(this)!=DialogResult.OK)return false;
                        verifySelection();
                    }
                }
                bool viaBattleNet=choice==CcmLaunchChoice.QuickLaunch||
                    choice==CcmLaunchChoice.ContinueViaBattleNet||
                    choice==CcmLaunchChoice.InGameLoadMenu||
                    choice==CcmLaunchChoice.DirectContinue;
                string selectedSave=null;
                CcmSaveRecord selectedRecord=null;
                if(choice==CcmLaunchChoice.DirectContinue||choice==CcmLaunchChoice.DirectResume)
                {
                    verifySelection();
                    {
                        if(launchRequest!=null)launchRequest.SetStage("이어할 저장 두 개를 확인하고 있습니다.");
                        await Task.Run(()=>library.CaptureCcmSaves(item));
                        verifySelection();
                        if(launchRequest!=null)launchRequest.SetStage("이어할 저장을 선택해 주세요.");
                        using(var picker=new CcmResumeSaveDialog(root,item,library.CcmSaveDocuments,game.Text))
                        {
                            if(picker.ShowDialog(this)!=DialogResult.OK)return false;
                            verifySelection();
                            selectedRecord=picker.Selected;
                            if(selectedRecord==null)
                                throw new InvalidDataException("저장 선택 창이 확인을 반환했지만 선택한 저장 레코드가 없습니다. 자동 실행하지 않았습니다.");
                            selectedSave=CcmSaveArchive.ValidatedFile(
                                root,item,selectedRecord,library.CcmSaveDocuments);
                            // The account/profile label is required in the
                            // protected save-owner record, but a plain launch
                            // log is not an appropriate place to repeat the
                            // complete stable Battle.net account identifier.
                            // Retain only the final four characters of each
                            // path component for correlation across retries.
                            string accountLog=String.Join("/",(selectedRecord.account??"")
                                .Split('/').Select(part=>part.Length<=4?
                                    new string('*',part.Length):
                                    new string('*',part.Length-4)+part.Substring(part.Length-4)));
                            TraceCase20Launch("resume picker selected campaign="+item.id+
                                " account="+accountLog+" map="+selectedRecord.map+
                                " shaPrefix="+(selectedRecord.sha256??"").Substring(0,
                                    Math.Min(12,(selectedRecord.sha256??"").Length))+
                                " source="+Path.GetFileName(selectedRecord.source)+
                                " validated="+(!String.IsNullOrWhiteSpace(selectedSave)));
                        }
                    }
                }
                if(launchRequest!=null)launchRequest.SetStage("SC2 실행을 준비하고 있습니다.");
                if(choice==CcmLaunchChoice.OpenSave)
                {
                    verifySelection();
                    if(String.IsNullOrWhiteSpace(selectedSave))using(var file=new OpenFileDialog {
                        Filter="스타크래프트 II 저장 파일 (*.SC2Save)|*.SC2Save",
                        Title="이어할 캠페인의 저장 파일 직접 선택",
                        CheckFileExists=true,Multiselect=false
                    })
                    {
                        string documents=Path.Combine(Environment.GetFolderPath(
                            Environment.SpecialFolder.MyDocuments),"StarCraft II");
                        if(Directory.Exists(documents))file.InitialDirectory=documents;
                        if(file.ShowDialog(this)!=DialogResult.OK)return false;
                        selectedSave=file.FileName;
                    }
                }
                string linkedAtSelection=CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile);
                string overrideBattleNet=linkedAtSelection;
                // The official executable chosen for this launch must remain
                // the user's selected Battle.net client through cold/warm
                // waits, S2 retries and failure recovery.
                Action verifyOfficialClient=()=>{
                    verifySelection();
                    if(!String.Equals(CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile),
                        linkedAtSelection,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Battle.net 실행기 경로가 SSO 준비 중 변경되어 실행하지 않았습니다.");
                };
                ProcessStartInfo start=null;
                if(choice==CcmLaunchChoice.OpenBattleNet)
                    start=CcmCampaignLaunch.BattleNet(overrideBattleNet);
                if(choice==CcmLaunchChoice.QuickLaunch||choice==CcmLaunchChoice.DirectGame||
                    choice==CcmLaunchChoice.OpenSave)
                {
                    verifySelection();
                    await Task.Run(()=>{
                        if(choice==CcmLaunchChoice.OpenSave)library.CaptureCcmSaves(item);
                        else library.CaptureCcmSaves(item.id,item.versionKey);
                    });
                    verifySelection();
                }
                if(choice!=CcmLaunchChoice.OpenBattleNet)
                {
                    // Before ANY official/direct game request, the selected
                    // campaign must have a verified save observation. A
                    // competing archive writer or a failed observation may
                    // previously have been swallowed as a status warning,
                    // allowing the game to start without that baseline.
                    // Refuse and let the user retry after the lock clears.
                    if(!library.ObserveCcmSaves(item,false))
                        throw new IOException(library.LastCcmSaveBackup??
                            "세이브 적용 시점을 기록하지 못해 게임 실행을 중단했습니다.");
                    verifySelection();
                    activity.ObserveTime(null,null,
                        (double)Stopwatch.GetTimestamp()/Stopwatch.Frequency);
                }
                if(viaBattleNet)
                {
                    verifySelection();
                    var observeMenu=CcmMenuObserver();
                    CcmGameSession initialGame=null;
                    bool alreadyRunning;
                    {
                        // Unlike a loose name-only process probe, this
                        // enforces a unique verified PID, start time and
                        // executable inside the configured game installation.
                        // A second SC2 or another install is a refusal, not a
                        // reason to launch a third client.
                        initialGame=observeMenu();
                        alreadyRunning=initialGame!=null;
                    }
                    // Reuse the authenticated game before even resolving a
                    // Battle.net EXE. No second process or login handoff.
                    if(alreadyRunning)
                    {
                        if(initialGame!=null&&!CcmDirectLaunch.Same(
                            initialGame,observeMenu()))
                            throw new IOException("게임을 확인하는 중 스타2 프로세스가 바뀌었습니다. 자동 입력하지 않았습니다.");
                        verifySelection();
                    }
                    else
                    {
                    status.Text="Battle.net 준비 상태 확인 후 스타2를 실행합니다.";
                    Exception failure=null;
                    CcmGameSession verifiedSsoGame=null;
                    try
                    {
                        if(launchRequest!=null)launchRequest.SetStage("Battle.net에서 SC2 실행을 확인하고 있습니다.");
                        await CcmCampaignLaunch.LaunchStarCraftAsync(
                            game.Text,overrideBattleNet,
                            verifyOfficialClient,session=>{
                                if(verifiedSsoGame!=null&&
                                    !CcmDirectLaunch.Same(verifiedSsoGame,session))
                                    throw new IOException("공식 SSO 시작 후 스타2 프로세스가 교체됐습니다.");
                                verifiedSsoGame=session;
                            },userAuthorizedActivation:true);
                    }
                    catch(Exception error){failure=error;}
                    if(failure!=null)
                    {
                        // A stale campaign context is a refusal, not an SSO
                        // failure that offers manual Switcher recovery.
                        verifyOfficialClient();
                        return await RecoverCcmAutoLaunch(
                            item,failure,choice,difficulty,verifySelection,selectedRecord);
                    }
                    verifyOfficialClient();
                    var newGameSession=PinCcmMenuSession(observeMenu);
                    if((verifiedSsoGame==null&&!(isolated&&AppChannel.IsDevelopment))||
                        (verifiedSsoGame!=null&&
                            !CcmDirectLaunch.Same(verifiedSsoGame,newGameSession)))
                        throw new IOException("공식 SSO에서 확인한 게임과 새 캠페인 메뉴의 프로세스가 달라 입력하지 않았습니다.");
                    }
                    choice=choice==CcmLaunchChoice.QuickLaunch?CcmLaunchChoice.DirectGame:CcmLaunchChoice.DirectResume;
                    TraceCase20Launch("BattleNet authenticated;dispatchSelectedFileDirectly=true;saveSelected="+(selectedRecord!=null));
                }
                if(choice==CcmLaunchChoice.DirectGame||choice==CcmLaunchChoice.DirectContinue||
                    choice==CcmLaunchChoice.DirectResume||choice==CcmLaunchChoice.OpenSave)
                {
                    string launchGameRoot=game.Text;
                    CcmMissionTelemetrySnapshot directTelemetryBaseline=null;
                    string directExpectedMap=null;
                    string[] directCampaignMaps=CcmCampaignLaunch.MissionMapManifest(item);
                    if(!isolated&&!nativeNewCampaign)
                    {
                        try{directTelemetryBaseline=CcmMissionTelemetry.CaptureBaseline(library.CcmSaveDocuments);}
                        catch(Exception error){AddJob("직접 실행 임무 텔레메트리 기준 스냅샷 실패: "+error.Message);}
                        try
                        {
                            directExpectedMap=choice==CcmLaunchChoice.DirectGame?
                                CcmCampaignLaunch.EntryMap(launchGameRoot,startItem):
                                selectedRecord!=null?selectedRecord.map:
                                    CcmSaveMetadata.ReadMap(selectedSave);
                        }
                        catch(Exception error){AddJob("직접 실행 요청의 실제 임무 비교 맵을 확인하지 못했습니다: "+error.Message);}
                    }
                    Func<CcmGameSession> observeSession=()=>{
                        if(launchRequest!=null)launchRequest.RequireActive();
                        return CcmDirectLaunch.Observe(launchGameRoot);
                    };
                    CcmGameSession directMenuProofSession=null;
                    Stopwatch directMenuProofAge=null;
                    Func<CcmGameSession,Task> checkMenu=async session=>{
                        verifyAuthenticationInput();
                        // Reuse only this request's freshly observed menu, with
                        // unchanged PID/start/path. Do not repeat slow OCR under
                        // an eight-second timeout immediately after it passed.
                        if(directMenuProofAge!=null&&directMenuProofAge.ElapsedMilliseconds<=5000&&
                            CcmDirectLaunch.Same(session,directMenuProofSession)&&
                            CcmDirectLaunch.Same(session,observeSession()))
                        {
                            TraceCase20Launch("direct authenticated menu proof reused;sameSession=true;ageMs="+directMenuProofAge.ElapsedMilliseconds);
                            return;
                        }
                        await CcmContinueNavigator.RequireBackgroundAuthenticatedMenuAsync(
                            launchGameRoot,session,verifyAuthenticationInput,90000,TraceCase20Launch);
                        directMenuProofSession=session;directMenuProofAge=Stopwatch.StartNew();
                    };
                    if(!isolated)
                    {
                        if(launchRequest!=null)launchRequest.SetObservationStage("SC2 로그인 화면과 접속 준비를 확인하고 있습니다.");
                        status.Text="SC2 로그인 준비 중 · 로그인 완료 전에는 맵·저장 요청을 보내지 않습니다.";
                        long clientRequestUtcTicks=DateTime.UtcNow.Ticks;
                        Action verifyLogin=()=>{
                            if(IsDisposed||Disposing)throw new IOException("격납고가 닫혀 로그인을 중단했습니다.");
                            if(InvokeRequired)Invoke(verifyAuthenticationInput);else verifyAuthenticationInput();
                        };
                        await CcmDirectLaunch.EnsureAuthenticatedClientAsync(observeSession,()=>{
                            using(CcmTransitionGate.Enter(library.Root,launchGameRoot))
                            {
                                verifySelection();
                                if(observeSession()!=null)throw new IOException("SC2가 이미 시작되어 중복 실행하지 않았습니다.");
                                // -launch starts only the client. Never request -run before authentication.
                                StartCcmProcess(CcmCampaignLaunch.DirectGame(launchGameRoot));
                                TraceCase20Launch("direct client bootstrap requested;mapSent=false;battleNetStarted=false");
                            }
                        },async pinned=>{
                            if(viaBattleNet)return;
                            // An existing authenticated session needs no credential access.
                            var state=await Task.Run(()=>CcmContinueNavigator.ReadBackgroundDirectMenu(launchGameRoot,pinned));
                            if(CcmContinueNavigator.IsAuthenticatedDirectMenu(state))return;
                            if(!CcmDirectLoginStore.Configured)
                            {
                                status.Text="SC2에서 로그인해 주세요 · 로그인 완료 후 선택한 캠페인을 실행합니다.";
                                return;
                            }
                            status.Text="등록한 계정으로 SC2 로그인 중";
                            bool submitted=await CcmDirectLogin.TrySubmitAsync(launchGameRoot,
                                Math.Min(clientRequestUtcTicks,pinned.StartedUtcTicks),verifyLogin,
                                message=>{
                                    TraceCase20Launch("direct login "+message);
                                    if(launchRequest!=null&&(message=="LOGIN_RENDERED_FORM_VERIFIED"||message=="LOGIN_NATIVE_FORM_VERIFIED"))
                                        launchRequest.SetStage("등록한 계정으로 SC2 로그인 중");
                                });
                            if(!CcmDirectLaunch.Same(pinned,observeSession()))
                                throw new IOException("로그인 중 SC2가 바뀌어 맵을 보내지 않았습니다.");
                            TraceCase20Launch("direct login submission="+submitted+";authenticationSuccessNotInferred=true");
                            status.Text=submitted?"SC2 로그인 완료를 확인 중":
                                "SC2 자동 입력을 확인하지 못했습니다 · 게임에서 로그인하면 선택한 캠페인을 실행합니다.";
                        },pinned=>checkMenu(pinned));
                        // This boundary observes authentication, not the map request.
                        // Keep lightweight immutable selection/Bank guards here;
                        // the actual map/start dispatch retains full verification.
                        verifyAuthenticationInput();
                        TraceCase20Launch("direct authenticated menu verified before map dispatch;menuObservationInputSent=false");
                    }
                    if(nativeNewCampaign&&!isolated)
                    {
                        verifyAuthenticationInput();var nativeSession=observeSession();
                        if(nativeSession==null)throw new IOException("새 캠페인을 시작할 SC2 세션이 없습니다.");
                        if(launchRequest!=null)launchRequest.SetStage("게임에서 새 캠페인을 시작하고 있습니다.");
                        TraceCase20Launch("native-new-campaign requested;firstMissionTestMap=false;family="+item.slot);
                        return await NavigateCcmRequested(item,CcmLaunchChoice.QuickLaunch,difficulty,
                            verifyAuthenticationInput,nativeSession,observeSession,
                            verifyBeforeStart:verifySelection,verifyAfterDispatch:verifyAuthenticationInput);
                    }
                    if(menuResume&&!isolated)
                    {
                        verifySelection();var menuSession=observeSession();
                        if(menuSession==null)throw new IOException("저장을 불러올 SC2 세션이 없습니다.");
                        if(launchRequest!=null)launchRequest.SetStage("게임 메뉴에서 선택한 저장을 불러오고 있습니다.");
                        return await NavigateCcmRequested(item,CcmLaunchChoice.InGameLoadMenu,CcmDifficulty.Unspecified,
                            verifySelection,menuSession,observeSession,selectedRecord);
                    }
                    Func<ProcessStartInfo> verifiedPlan=()=>{
                        verifySelection();
                        if(choice==CcmLaunchChoice.DirectGame)
                        {
                            if(isolated)return CcmCampaignLaunch.NewCampaignMap(launchGameRoot,startItem,difficulty);
                            string original=CcmCampaignLaunch.EntryMap(launchGameRoot,startItem);
                            string loader=CcmCampaignTransition.Prepare(launchGameRoot,original,startItem.slot,difficulty,null,startItem);
                            TraceCase20Launch("normal-campaign transition prepared;target="+directExpectedMap+";campaignIndex="+
                                CcmCampaignTransition.CampaignIndex(startItem.slot,"/"+original.Replace('\\','/'))+";originalMapUnchanged=true");
                            return new ProcessStartInfo(CcmCampaignLaunch.GameSwitcher(launchGameRoot),"-run \""+loader+"\"") {
                                UseShellExecute=false,WorkingDirectory=Path.GetFullPath(launchGameRoot)
                            };
                        }
                        string file=selectedRecord!=null?
                            CcmSaveArchive.ValidatedFile(
                                root,item,selectedRecord,library.CcmSaveDocuments):
                            choice==CcmLaunchChoice.OpenSave&&
                                true?
                            CcmSaveArchive.ValidatedManualFile(
                                root,item,selectedSave,library.CcmSaveDocuments):selectedSave;
                        return CcmCampaignLaunch.Save(launchGameRoot,file);
                    };
                    long directRequestUtcTicks=0;
                    CcmHubSaveRun directHubRun=null;
                    Action<ProcessStartInfo,CcmGameSession> startExistingMap=(plan,pinned)=>{
                        string expectedSwitcher=Path.Combine(Path.GetFullPath(launchGameRoot),
                            "Support64","SC2Switcher_x64.exe");
                        if(!File.Exists(expectedSwitcher))
                            expectedSwitcher=Path.Combine(Path.GetFullPath(launchGameRoot),
                                "Support","SC2Switcher.exe");
                        if(plan==null||!String.Equals(Path.GetFullPath(plan.FileName),
                            expectedSwitcher,StringComparison.OrdinalIgnoreCase)||
                            String.IsNullOrWhiteSpace(plan.Arguments)||
                            !(choice==CcmLaunchChoice.DirectGame?plan.Arguments.StartsWith("-run ",StringComparison.Ordinal):String.Equals(plan.Arguments,verifiedPlan().Arguments,StringComparison.Ordinal))||
                            !String.Equals(Path.GetFullPath(plan.WorkingDirectory),
                                Path.GetFullPath(launchGameRoot),StringComparison.OrdinalIgnoreCase))
                            throw new IOException("기존 인증 세션에는 설치 경로가 고정된 SC2Switcher -run 맵 요청만 허용됩니다.");
                        using(CcmTransitionGate.Enter(library.Root,launchGameRoot))
                        {
                            verifySelection();
                            if(!CcmDirectLaunch.Same(pinned,observeSession()))
                                throw new IOException("맵 검증 중 기존 SC2 세션이 바뀌어 실행을 중단했습니다.");
                            var current=verifiedPlan();
                            if(!String.Equals(current.FileName,plan.FileName,StringComparison.OrdinalIgnoreCase)||
                                !String.Equals(current.WorkingDirectory,plan.WorkingDirectory,StringComparison.OrdinalIgnoreCase)||
                                !String.Equals(current.Arguments,plan.Arguments,StringComparison.Ordinal)||
                                current.UseShellExecute!=plan.UseShellExecute)
                                throw new IOException("검증 후 직접 맵 요청이 바뀌어 실행하지 않았습니다.");
                            if(!CcmDirectLaunch.Same(pinned,observeSession()))
                                throw new IOException("맵 전달 직전에 기존 SC2 세션이 바뀌었습니다.");
                            if(item.slot=="nco")try {
                                string hubSource=CcmSaveArchive.NormalizeHubSourceMap(directExpectedMap);
                                if(selectedRecord!=null&&!CcmSaveArchive.OwnedMaps(item).Contains(hubSource))
                                    hubSource=CcmSaveArchive.CertifiedHubSource(root,library.CcmSaveDocuments,item,selectedRecord);
                                directHubRun=CcmSaveArchive.PrepareHubRun(root,library.CcmSaveDocuments,item,hubSource,pinned);
                            }catch(Exception error){TraceCase20Launch("hub Save run not witnessed;original ownership retained;reason="+error.Message);}
                            directRequestUtcTicks=DateTime.UtcNow.Ticks;
                            TraceCase20Launch("existing-session direct map request dispatch begin"+
                                " campaign="+item.id+" family="+item.slot+" pid="+pinned.Id+
                                " executable="+plan.FileName+" arguments="+plan.Arguments+
                                " workingDirectory="+plan.WorkingDirectory+
                                " authSource=observed-authenticated-menu"+
                                " inputSent=false;credentialAccess=false");
                            StartCcmProcess(plan);
                            TraceCase20Launch("existing-session direct map request dispatch returned"+
                                " campaign="+item.id+" pid="+pinned.Id+
                                " requestUtcTicks="+directRequestUtcTicks+
                                " sessionStillPinned="+CcmDirectLaunch.Same(pinned,observeSession()));
                        }
                    };
                    try
                    {
                    var existing=await CcmDirectLaunch.DispatchAsync(observeSession,checkMenu,
                        ()=>Task.Run(verifiedPlan),plan=>{
                            // Reopen the immutable copy and check ownership immediately
                            // before the request. The earlier picker/plan can be stale.
                            using(CcmTransitionGate.Enter(library.Root,launchGameRoot))
                            {
                                verifySelection();
                                if(observeSession()!=null)
                                    throw new IOException("파일 검증 직전에 스타2가 새로 시작됐습니다. 중복 실행 요청을 중단했습니다.");
                                var current=verifiedPlan();
                                if(!String.Equals(current.FileName,plan.FileName,StringComparison.OrdinalIgnoreCase)||
                                    !String.Equals(current.WorkingDirectory,plan.WorkingDirectory,StringComparison.OrdinalIgnoreCase)||
                                    !String.Equals(current.Arguments,plan.Arguments,StringComparison.Ordinal)||
                                    current.UseShellExecute!=plan.UseShellExecute)
                                    throw new IOException("검증 후 실행 파일·맵·저장 요청이 바뀌었습니다. 실행하지 않았습니다.");
                                if(observeSession()!=null)
                                    throw new IOException("게임 상태가 변경돼 파일 전달 요청을 취소했습니다.");
                                directRequestUtcTicks=DateTime.UtcNow.Ticks;
                                StartCcmProcess(plan);
                            }
                        },choice==CcmLaunchChoice.DirectGame||choice==CcmLaunchChoice.DirectResume,startExistingMap);
                    if(!isolated)
                    {
                        if(directRequestUtcTicks<=0)
                            throw new IOException("직접 실행 요청의 새 프로세스 경계를 확인하지 못했습니다.");
                        status.Text=item.name+" · "+(existing==null?"새 SC2 프로세스":"기존 로그인 SC2 세션")+
                            "에 직접 맵 요청을 전달했습니다. 실제 임무 로딩을 확인하고 있습니다.";
                        if(launchRequest!=null)launchRequest.SetObservationStage("선택한 임무의 로딩을 확인하고 있습니다.");
                        var observed=await CcmContinueNavigator.ObserveDirectRequestAsync(
                            launchGameRoot,item.slot,difficulty,directRequestUtcTicks,verifyAuthenticationInput,
                            directTelemetryBaseline,directExpectedMap,directCampaignMaps,existing,selectedRecord!=null);
                        if(observed.LaunchHandoffVerified)try {
                            CcmSaveArchive.ConfirmHubRun(root,library.CcmSaveDocuments,item,directHubRun);
                        }catch(Exception error){TraceCase20Launch("hub Save loading witness not published;reason="+error.Message);}
                        TraceCase20Launch("direct observation result state="+observed.LastObservedState+
                            " entry="+observed.MissionEntryVerified+" gameplay="+observed.GameplayVerified+
                            " hud="+observed.MissionHudObserved+" f2="+observed.MissionPlayableVerified+
                            " movement="+observed.MissionMovementVerified+
                            " failure="+(observed.FailureReason??""));
                        status.Text=item.name+" · "+observed.LastObservedState+
                            " · "+(observed.RequestDeliveredOnly?"실행 요청 전달 · 게임 화면에서 진입을 확인해 주세요":observed.LaunchHandoffVerified?"게임 진입 확인 · 자동화 종료":observed.MissionSetupScreenObserved?"맵 시작 설정 화면 확인":observed.MissionEntered?"임무 HUD 확인":"로딩 진입 미확인")+
                            (observed.MissionClockAdvancing?" · 진행 시계 확인":"")+
                            " · "+(observed.FailureReason??"");
                        AddJob(status.Text);
                        AddJob(observed.EvidenceSummary());
                        return observed.RequestDeliveredOnly||observed.LaunchHandoffVerified||observed.MissionEntryVerified||observed.MissionSetupScreenObserved||observed.MissionHudObserved;
                    }
                    status.Text=item.name+" · "+
                        (choice==CcmLaunchChoice.DirectGame?"적용 캠페인의 시작 맵 직접 실행":
                            choice==CcmLaunchChoice.DirectContinue?"공식 게임 내 저장 메뉴 불러오기 요청":
                                "선택한 저장 원본의 검증 사본 별도 실행")+" · 실행 요청 완료 · "+
                        (existing==null?"게임 시작·로그인·파일 로딩은 미확인입니다. 게임에서 확인해 주세요.":
                            "기존 게임의 메뉴를 확인한 뒤 요청했습니다. 파일 수신·로딩·로그인 유지는 미확인입니다.");
                    AddJob(status.Text);return true;
                    }
                    finally
                    {
                    }
                }
                if(start==null)throw new InvalidDataException("지원되는 캠페인 실행 방법을 선택해 주세요.");
                if(choice==CcmLaunchChoice.OpenBattleNet)
                {
                    // Bank repair is not required to open the official login
                    // app, but the applied CCM and chosen executable must
                    // still match the original native selection at dispatch.
                    verifyWithoutBank();
                    if(!String.Equals(CcmCampaignLaunch.LinkedBattleNet(CcmBattleNetPreferenceFile),
                        linkedAtSelection,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Battle.net 로그인 앱 실행 직전에 연결 경로가 변경되어 요청을 중단했습니다.");
                    // The login-only command is not a game/SSO request. If
                    // the exact linked official client is already running,
                    // do not launch another Battle.net process just to reopen
                    // a login prompt. Do not claim that it is authenticated.
                    bool alreadyRunning=CcmCampaignLaunch.IsBattleNetRunning(start.FileName);
                    if(alreadyRunning)
                    {
                        bool shown=CcmCampaignLaunch.TryShowRunningBattleNet(start.FileName);
                        status.Text=item.name+
                            (shown?
                                " · Battle.net 앱이 이미 실행 중입니다. 중복 실행하지 않고 기존 창을 앞으로 표시했습니다. 로그인 상태는 앱에서 확인해 주세요.":
                                " · Battle.net 앱이 이미 실행 중입니다. 중복 실행하지 않았습니다. 기존 Battle.net 창에서 로그인 상태를 확인해 주세요.");
                        AddJob(status.Text);
                        return true;
                    }
                }
                else verifySelection();
                StartCcmProcess(start);
                status.Text=item.name+" · Battle.net 로그인 앱 열기 · 실행 요청 완료";
                AddJob(status.Text);return true;
            }
            catch(OperationCanceledException)
            {
                TraceCase20Launch("launch request cancelled;stage="+(launchRequest==null?"none":launchRequest.Stage));
                status.Text="실행 요청을 취소했습니다.";return false;
            }
            catch(Exception error)
            {
                TraceCase20Launch("launch request failed;type="+error.GetType().Name+";message="+error.Message);
                status.Text="CCM 캠페인을 실행하지 못했습니다 · "+error.Message;
                if(!isolated)AppDialog.Info(this,status.Text,"CCM 실행 실패");
                else Console.Error.WriteLine("ISOLATED CCM LAUNCH ERROR: "+error.Message);
                return false;
            }
            finally {
                try {
                    if(launchRequest!=null&&launchRequest.CancellationRequested&&!IsDisposed)status.Text="실행 요청을 취소했습니다.";
                    EndCcmLaunchProgress(ownProgress);
                } finally {System.Threading.Interlocked.Exchange(ref ccmLaunchInFlight,0);}
            }
        }
    }
}
