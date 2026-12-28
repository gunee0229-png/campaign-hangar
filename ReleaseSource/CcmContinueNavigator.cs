using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace CampaignHangar
{
    // Observation-based campaign navigation. Only a positively recognized
    // Korean SC2 menu may receive a mouse click. Never load/save a Bank here,
    // infer user progress, or use a direct SC2Switcher launch to fake SSO.
    internal enum CcmMenuScreen { Unknown, BattleNetLogin, Home, Selector, Wol, Hots, LotvEpisodes, Lotv, Nco,
        WolNewOnly, HotsNewOnly, LotvNewOnly, NcoNewOnly }

    internal sealed class CcmContinueNavigationResult
    {
        internal string Family;
        internal bool ReachedContinue;
        internal bool ContinueAvailable;
        internal bool ContinueClicked;
        internal bool ReachedDifficulty;
        internal bool NewCampaignClicked;
        internal CcmDifficulty RequestedDifficulty;
        internal bool DifficultyClicked;
        internal bool DifficultySelectionVerified;
        // Separate observations from queued input. No field below is
        // inferred merely from a successful Windows input call.
        internal bool StartInputAttempted;
        internal bool StartInputDispatched;
        internal bool DirectRequestDispatched;
        internal bool DirectSaveRequestDispatched;
        internal bool MoreMenuInputAttempted;
        internal bool MoreMenuInputDispatched;
        internal bool SaveMenuInputAttempted;
        internal bool SaveMenuInputDispatched;
        internal bool SaveChooserDialogObserved;
        internal CcmSaveRecord RequestedSaveRecord;
        internal bool SaveRowInputAttempted,SaveRowInputDispatched,SaveRowSelectedObserved;
        internal bool SaveLoadInputAttempted,SaveLoadInputDispatched;
        internal bool StartDialogExited;
        internal bool ProgressWarningObserved;
        internal bool LoadingObserved;
        // A ready prompt is not an observation of the initial loading phase.
        internal bool LoadingStartObserved;
        internal bool LoadingStartFromReadOnlyAdvancingFrames;
        internal bool LoadingReadyObserved;
        internal bool LoadingReadyFromSaveHudClock;
        internal bool LoadingContinueAttempted;
        internal bool LoadingContinueDispatched;
        internal bool MissionHudObserved;
        internal bool MissionSetupScreenObserved;
        // Launch handoff ends normal observation; it does not claim that the
        // mission has finished loading, or that its identity/difficulty passed.
        internal bool LoadingHandoffObserved;
        internal bool RequestDeliveredOnly;
        internal bool CinematicHandoffObserved;
        internal bool MapHandoffObserved;
        internal bool NativeStartHandoffObserved;
        internal bool LaunchHandoffVerified
        {
            get { return (LoadingHandoffObserved||CinematicHandoffObserved||MapHandoffObserved||NativeStartHandoffObserved)&&
                (DirectRequestDispatched?1:0)+(StartInputDispatched?1:0)+(ContinueClicked?1:0)+(SaveLoadInputDispatched&&!DirectRequestDispatched?1:0)==1&&
                (!StartInputDispatched||StartInputAttempted&&DifficultySelectionVerified)&&
                !ProgressWarningObserved&&RequestWindowHandle!=0&&RequestProcessId>0&&
                RequestStartedUtcTicks>0&&!String.IsNullOrWhiteSpace(RequestExecutable); }
        }
        internal bool MissionEntered;
        internal bool MissionClockAdvancing;
        // CASE20's requested live acceptance boundary is a completed loading
        // transition followed by a stable mission HUD. It is independent of
        // F2, unit control, mission completion and optional telemetry.
        internal bool MissionEntryVerified
        {
            get
            {
                int requests=(StartInputDispatched?1:0)+(ContinueClicked?1:0)+
                    (DirectRequestDispatched?1:0);
                return requests==1&&RequestWindowHandle!=0&&RequestProcessId>0&&
                    RequestStartedUtcTicks>0&&!String.IsNullOrWhiteSpace(RequestExecutable)&&
                    (!StartInputDispatched||(StartInputAttempted&&DifficultySelectionVerified&&
                        RequestedDifficulty!=CcmDifficulty.Unspecified))&&
                    !ProgressWarningObserved&&LoadingStartObserved&&LoadingReadyObserved&&
                    MissionEntered&&MissionHudObserved;
            }
        }
        internal bool MissionPlayableVerified;
        // A non-progress-changing F2 selection probe must produce a stable
        // visible selection-panel transition before playability is proven.
        internal bool MissionControlProbeAttempted,MissionControlProbeDispatched,
            MissionControlProbeObserved;
        internal bool MissionMovementAttempted,MissionMovementDispatched,
            MissionMovementVerified;
        internal string MissionMovementBeforeSha256,MissionMovementAfterSha256,
            MissionMovementBeforeCapture,MissionMovementAfterCapture;
        internal string MissionControlProbeFailure,MissionControlBeforeSha256,
            MissionControlAfterSha256;
        internal double MissionControlDeltaPercent;
        // A generic mission HUD is not proof of the requested map/save.
        // These remain false until a mission-specific source is validated.
        internal bool MissionIdentityVerified=false;
        internal bool InMissionDifficultyVerified=false;
        internal string ObservedDifficultyText;
        internal string ObservedMissionId,ObservedMissionMap,MissionTelemetryFailure;
        internal int ObservedEngineDifficultyValue=-1,ObservedMissionTimeSeconds;
        internal long MissionRequestUtcTicks;
        internal CcmMissionTelemetrySnapshot MissionTelemetryBaseline;
        internal string MissionExpectedFamily,MissionExpectedMap;
        internal string[] MissionCampaignMapPaths;
        internal string LastObservedState;
        internal string FailureReason;
        internal string Message;
        // The dispatch witness is not an identity or difficulty proof.
        // It prevents a different window in the same process from silently
        // inheriting the request's subsequent observations.
        internal long RequestWindowHandle;
        internal int RequestProcessId;
        internal long RequestStartedUtcTicks;
        internal string RequestExecutable;
        internal bool GameplayVerified
        {
            get
            {
                int requests=(StartInputDispatched?1:0)+(ContinueClicked?1:0)+(DirectRequestDispatched?1:0);
                return requests==1&&RequestWindowHandle!=0&&RequestProcessId>0&&
                    RequestStartedUtcTicks>0&&!String.IsNullOrWhiteSpace(RequestExecutable)&&
                    (!StartInputDispatched||(StartInputAttempted&&DifficultySelectionVerified&&
                        RequestedDifficulty!=CcmDifficulty.Unspecified))&&
                    !ProgressWarningObserved&&LoadingStartObserved&&LoadingReadyObserved&&MissionEntered&&MissionHudObserved&&
                    MissionClockAdvancing&&MissionPlayableVerified&&MissionMovementVerified&&
                    MissionIdentityVerified&&InMissionDifficultyVerified;
            }
        }
        internal string EvidenceSummary()
        {
            return "시작 요청="+(StartInputDispatched||ContinueClicked||DirectRequestDispatched)+
                ", 새 캠페인 입력 시도/전송="+StartInputAttempted+"/"+StartInputDispatched+
                ", 이어하기 입력 전송="+ContinueClicked+
                ", 직접 실행 요청 전송="+DirectRequestDispatched+
                ", 요청 창="+RequestWindowHandle+
                ", 요청 PID="+RequestProcessId+
                ", 요청 시작 시각 확인="+(RequestStartedUtcTicks>0)+
                ", 요청 실행 파일 확인="+(!String.IsNullOrWhiteSpace(RequestExecutable))+
                ", 더 보기 시도="+MoreMenuInputAttempted+
                ", 더 보기 전송="+MoreMenuInputDispatched+
                ", 저장 메뉴 시도="+SaveMenuInputAttempted+
                ", 저장 메뉴 전송="+SaveMenuInputDispatched+
                ", 저장 선택창 관측="+SaveChooserDialogObserved+
                ", 저장 행 선택 시도/전송/강조 확인="+SaveRowInputAttempted+"/"+
                    SaveRowInputDispatched+"/"+SaveRowSelectedObserved+
                ", 저장 불러오기 시도/전송="+SaveLoadInputAttempted+"/"+
                    SaveLoadInputDispatched+
                ", 진행 경고="+ProgressWarningObserved+
                ", 로딩 시작 관측="+LoadingStartObserved+
                ", 로딩 완료 관측="+LoadingReadyObserved+
                ", 로딩 계속 입력 시도/전송="+LoadingContinueAttempted+"/"+LoadingContinueDispatched+
                ", 임무 진입 관측="+MissionEntered+
                ", 임무 진입 기준 통과="+MissionEntryVerified+
                ", HUD="+MissionHudObserved+", 시계 진행="+MissionClockAdvancing+
                ", 플레이 입력 시험 시도/전송/관측="+MissionControlProbeAttempted+"/"+
                    MissionControlProbeDispatched+"/"+MissionControlProbeObserved+
                ", 플레이 패널 변화율="+MissionControlDeltaPercent.ToString("0.000")+"%"+
                ", 실제 조작="+MissionPlayableVerified+
                ", 이동 시도/전송/관측="+MissionMovementAttempted+"/"+
                    MissionMovementDispatched+"/"+MissionMovementVerified+
                ", 이동 전후 화면="+(MissionMovementBeforeSha256??"미확인")+"/"+
                    (MissionMovementAfterSha256??"미확인")+
                ", 임무 식별="+MissionIdentityVerified+
                ", 게임 내부 난이도="+InMissionDifficultyVerified+
                ", 관측 임무 ID="+(ObservedMissionId??"미확인")+
                ", 관측 맵="+(ObservedMissionMap??"미확인")+
                ", 관측 엔진 난이도 값="+ObservedEngineDifficultyValue+
                ", 관측 임무 시간="+ObservedMissionTimeSeconds+
                ", 요청 난이도="+RequestedDifficulty+
                ", 관측 난이도 문자="+(ObservedDifficultyText??"미확인")+
                ", 실게임 완료="+GameplayVerified;
        }
    }

    internal static class CcmContinueNavigator
    {

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { internal int Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct ClientPoint { internal int X,Y; }
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach,uint attachTo,bool attachInput);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref ClientPoint point);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out ClientPoint point);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [StructLayout(LayoutKind.Sequential)]
        struct LastInputStamp { internal uint Size,Tick; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInputStamp info);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(ClientPoint point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,
            int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int maxCount);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd,StringBuilder text,int maxCount);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wParam,IntPtr lParam);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        static bool PhysicalLeftButtonDown()
        {return (GetAsyncKeyState(1)&0x8000)!=0;}
        static bool PhysicalPointerButtonDown()
        {return PhysicalLeftButtonDown()||(GetAsyncKeyState(2)&0x8000)!=0||
            (GetAsyncKeyState(4)&0x8000)!=0||(GetAsyncKeyState(5)&0x8000)!=0||
            (GetAsyncKeyState(6)&0x8000)!=0;}

        // A retry must not fight recent user interaction in another window.
        // Use only the OS's last-input timestamp, never key content/hooks.
        internal static bool ActivationRetryAllowed(bool sampleValid,uint now,
            uint lastInput,bool pointerHeld)
        {return ActivationBlockReason(sampleValid,now,lastInput,pointerHeld)=="IDLE";}
        internal static string ActivationBlockReason(bool sampleValid,uint now,
            uint lastInput,bool pointerHeld)
        {
            if(!sampleValid)return "INVALID_INPUT_SAMPLE";
            if(pointerHeld)return "POINTER_BUTTON_HELD";
            uint age=unchecked(now-lastInput);
            if(age>=0x80000000)return "AMBIGUOUS_INPUT_AGE";
            return age>=1500?"IDLE":"RECENT_INPUT";
        }
        internal static bool ActivationFocusAttemptAllowed(string reason,
            bool userAuthorized,bool pointerHeld)
        {
            if(pointerHeld)return false;
            if(reason=="IDLE")return true;
            return userAuthorized&&reason=="RECENT_INPUT";
        }
        internal static bool AuthorizedActivationWindowAttemptAllowed(
            bool userAuthorized,IntPtr attemptedWindow,IntPtr currentWindow)
        {
            return userAuthorized&&currentWindow!=IntPtr.Zero&&
                attemptedWindow!=currentWindow;
        }
        internal static bool AuthorizedActivationRetryAllowed(bool userAuthorized,
            IntPtr attemptedWindow,IntPtr currentWindow,int attempts,
            long elapsedMilliseconds,long nextRetryMilliseconds,string inputReason)
        {
            if(!userAuthorized||currentWindow==IntPtr.Zero||attempts<0||
                (inputReason!="IDLE"&&inputReason!="RECENT_INPUT"))
                return false;
            if(attemptedWindow!=currentWindow)return true;
            // Only the first explicit launch may consume its recent click.
            // Later retries must wait for actual idle, so an authorized Save
            // request cannot repeatedly steal focus while the user works.
            return inputReason=="IDLE"&&attempts>0&&
                elapsedMilliseconds>=nextRetryMilliseconds;
        }
        internal static bool AuthorizedForegroundOwnerMatches(uint actualOwnerPid,
            uint expectedOwnerPid)
        {
            return actualOwnerPid!=0&&
                (expectedOwnerPid==0||actualOwnerPid==expectedOwnerPid);
        }
        internal static bool IdleForGameActivation()
        {return GameActivationBlockReason()=="IDLE";}
        static string GameActivationBlockReason()
        {
            var info=new LastInputStamp{Size=(uint)Marshal.SizeOf(typeof(LastInputStamp))};
            bool valid=GetLastInputInfo(ref info);
            return ActivationBlockReason(valid,unchecked((uint)Environment.TickCount),
                info.Tick,PhysicalPointerButtonDown());
        }
        static string GameActivationIdleMilliseconds()
        {
            var info=new LastInputStamp{Size=(uint)Marshal.SizeOf(typeof(LastInputStamp))};
            if(!GetLastInputInfo(ref info))return "invalid";
            uint age=unchecked((uint)Environment.TickCount-info.Tick);
            return age>=0x80000000?"ambiguous":age.ToString(CultureInfo.InvariantCulture);
        }
        // A user explicitly chose a Hangar launch action. Windows may still
        // refuse a plain SetForegroundWindow after Battle.net's child process
        // appears behind another app. Spend that one authorization by briefly
        // joining the current foreground and pinned game input queues, then
        // restore the queues immediately. This never reads input content and
        // never runs while a physical pointer button is held.
        internal static bool TryAuthorizedForegroundWindow(IntPtr hwnd)
        {return TryAuthorizedForegroundWindow(hwnd,0);}
        internal static bool TryAuthorizedForegroundWindow(IntPtr hwnd,
            uint expectedOwnerPid)
        {
            if(hwnd==IntPtr.Zero)
            {TraceMenuInput("authorized-focus-reacquire-blocked",hwnd,"reason=NULL_HWND");return false;}
            if(PhysicalPointerButtonDown())
            {TraceMenuInput("authorized-focus-reacquire-blocked",hwnd,"reason=POINTER_BUTTON_HELD");return false;}
            uint gamePid=0;
            uint gameThread=GetWindowThreadProcessId(hwnd,out gamePid);
            if(gameThread==0||!AuthorizedForegroundOwnerMatches(gamePid,
                expectedOwnerPid))
            {TraceMenuInput("authorized-focus-reacquire-blocked",hwnd,
                "reason=OWNER_MISMATCH;actual="+gamePid+";expected="+expectedOwnerPid);return false;}
            IntPtr foreground=GetForegroundWindow();
            uint foregroundPid=0;
            uint foregroundThread=foreground==IntPtr.Zero?0:
                GetWindowThreadProcessId(foreground,out foregroundPid);
            uint current=GetCurrentThreadId();
            var attached=new List<uint>();
            try
            {
                // The caller reaches this method only after an explicit
                // Hangar launch/continue action pinned this exact SC2 PID and
                // HWND. Limit the Windows foreground grant to that pinned
                // game process before joining queues, never ASFW_ANY.
                // No pointer-held state can pass the guard above.
                AllowSetForegroundWindow(unchecked((int)gamePid));
                if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);
                if(foregroundThread!=0&&foregroundThread!=current&&
                    AttachThreadInput(current,foregroundThread,true))
                    attached.Add(foregroundThread);
                if(gameThread!=current&&gameThread!=foregroundThread&&
                    AttachThreadInput(current,gameThread,true))
                    attached.Add(gameThread);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetActiveWindow(hwnd);
                SetFocus(hwnd);
                uint finalOwner=0;
                bool success=GetForegroundWindow()==hwnd&&!IsIconic(hwnd)&&
                    IsWindowVisible(hwnd)&&
                    GetWindowThreadProcessId(hwnd,out finalOwner)!=0&&
                    AuthorizedForegroundOwnerMatches(finalOwner,gamePid);
                if(success)success=TryKeepAuthorizedGameClientVisible(hwnd,gamePid);
                TraceMenuInput(success?"authorized-focus-reacquire-succeeded":
                    "authorized-focus-reacquire-failed",hwnd,
                    "foreground="+GetForegroundWindow().ToInt64()+
                    ";foregroundPid="+foregroundPid+";owner="+gamePid+
                    ";thread="+gameThread+";foregroundThread="+foregroundThread);
                return success;
            }
            finally
            {
                for(int i=attached.Count-1;i>=0;i--)
                    AttachThreadInput(current,attached[i],false);
            }
        }

        [Conditional("DEVELOPMENT")]
        static void TraceMenuInput(string stage,IntPtr hwnd,string detail)
        {
        }

        // Capture and input must use the same physical client pixels. A
        // PowerShell probe and the PerMonitorV2 launcher otherwise receive
        // different virtualized rectangles at 125/150/200 percent scaling.
        sealed class PhysicalClientScope : IDisposable
        {
            readonly IntPtr previous;
            internal PhysicalClientScope()
            {
                try
                {
                    previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
                    if(previous==IntPtr.Zero)previous=SetThreadDpiAwarenessContext(new IntPtr(-3));
                }
                catch(EntryPointNotFoundException)
                {throw new NotSupportedException("이 Windows에서는 게임 화면 배율을 안전하게 확인할 수 없습니다. 게임 메뉴에서 직접 선택해 주세요.");}
                if(previous==IntPtr.Zero)throw new IOException("게임 화면 배율 좌표를 확인하지 못했습니다.");
            }
            public void Dispose(){SetThreadDpiAwarenessContext(previous);}
        }

        internal static int BrightCount(Bitmap image,int x1,int y1,int x2,int y2)
        {
            int count=0;
            for(int y=y1;y<y2;y++)
                for(int x=x1;x<x2;x++)
                {
                    Color p=image.GetPixel(x,y);
                    if(p.R>150&&p.G>170&&p.B>165)count++;
                }
            return count;
        }

        static int GoldContinueCount(Bitmap image)
        {
            int count=0;
            for(int y=465;y<504;y++)
                for(int x=68;x<236;x++)
                {
                    Color p=image.GetPixel(x,y);
                    if(p.R>90&&p.G>45&&p.B<90&&p.R>p.B*1.65)count++;
                }
            return count;
        }
        internal static int GoldPixelsNear(Bitmap image,RectangleF labelBounds)
        {
            if(image==null||image.Width<640||image.Height<360||
                labelBounds.IsEmpty)return 0;
            float sx=image.Width/1280f,sy=image.Height/720f;
            float padX=Math.Max(72,labelBounds.Width*1.4f);
            float padY=Math.Max(22,labelBounds.Height*1.6f);
            int left=Math.Max(0,(int)Math.Floor((labelBounds.Left-padX)*sx));
            int right=Math.Min(image.Width,(int)Math.Ceiling((labelBounds.Right+padX)*sx));
            int top=Math.Max(0,(int)Math.Floor((labelBounds.Top-padY)*sy));
            int bottom=Math.Min(image.Height,(int)Math.Ceiling((labelBounds.Bottom+padY)*sy));
            if(right<=left||bottom<=top)return 0;
            int count=0;
            int stepX=Math.Max(1,(int)Math.Round(sx));
            int stepY=Math.Max(1,(int)Math.Round(sy));
            for(int y=top;y<bottom;y+=stepY)
                for(int x=left;x<right;x+=stepX)
                {
                    Color p=image.GetPixel(x,y);
                    if(p.R>90&&p.G>45&&p.B<90&&p.R>p.B*1.65)count++;
                }
            return count;
        }
        internal static bool ContinueButtonIsEnabled(Bitmap image,RectangleF labelBounds)
        {return GoldPixelsNear(image,labelBounds)>=24;}

        static byte[] TitleSignature(Bitmap image)
        {
            var result=new byte[700];
            int index=0;
            for(int cy=0;cy<14;cy++)
                for(int cx=0;cx<50;cx++)
                {
                    int bright=0;
                    for(int yy=0;yy<4;yy++)
                        for(int xx=0;xx<4;xx++)
                        {
                            int x=66+(cx*4+xx)*190/(50*4);
                            int y=205+(cy*4+yy)*43/(14*4);
                            Color p=image.GetPixel(x,y);
                            if(p.R>155&&p.G>168&&p.B>174)bright++;
                        }
                    result[index++]=(byte)bright;
                }
            return result;
        }

        internal static double SignatureDifference(byte[] first,byte[] second)
        {
            if(first==null||second==null||first.Length!=700||second.Length!=700)
                throw new InvalidDataException("캠페인 메뉴 검증 표본이 잘못됐습니다.");
            double count=0;
            for(int i=0;i<first.Length;i++)count+=Math.Abs(first[i]-second[i]);
            return count/(first.Length*16.0);
        }

        internal static CcmMenuScreen Classify(Bitmap image)
        {
            if(image==null||image.Width!=1280||image.Height!=720)
                return CcmMenuScreen.Unknown;

            // Four independent episode headings identify the campaign
            // selector; never treat a login dialog as the selector.
            if(BrightCount(image,135,100,245,132)>110&&
                BrightCount(image,435,100,560,132)>110&&
                BrightCount(image,736,100,860,132)>110&&
                BrightCount(image,1042,100,1185,132)>110)
                return CcmMenuScreen.Selector;

            if(BrightCount(image,72,210,270,250)<650)
                return CcmMenuScreen.Unknown;

            int gold=GoldContinueCount(image);
            if(gold<200)
            {
                // Legacy of the Void has an extra Prologue/Main/Epilogue
                // selector before the actual Continue screen.
                if(BrightCount(image,75,430,224,473)>55&&
                    BrightCount(image,255,430,410,473)>55&&
                    BrightCount(image,435,430,580,473)>50)
                    return CcmMenuScreen.LotvEpisodes;
            }
            byte[] actual=TitleSignature(image);
            var templates=new[] {CcmMenuSignatures.Wol,CcmMenuSignatures.Hots,
                CcmMenuSignatures.Lotv,CcmMenuSignatures.Nco};
            var types=new[] {CcmMenuScreen.Wol,CcmMenuScreen.Hots,
                CcmMenuScreen.Lotv,CcmMenuScreen.Nco};
            double best=Double.MaxValue,second=Double.MaxValue;
            CcmMenuScreen matched=CcmMenuScreen.Unknown;
            for(int i=0;i<templates.Length;i++)
            {
                double diff=SignatureDifference(actual,templates[i]);
                if(diff<best){second=best;best=diff;matched=types[i];}
                else if(diff<second)second=diff;
            }
            // Do not click if two localized titles cannot be distinguished.
            if(best>=0.048||second-best<=0.013)return CcmMenuScreen.Unknown;
            // The title still identifies a fresh campaign. Continue remains
            // unavailable until its gold enabled button is actually observed.
            if(gold<650)return matched==CcmMenuScreen.Wol?CcmMenuScreen.WolNewOnly:
                matched==CcmMenuScreen.Hots?CcmMenuScreen.HotsNewOnly:
                matched==CcmMenuScreen.Lotv?CcmMenuScreen.LotvNewOnly:CcmMenuScreen.NcoNewOnly;
            return matched;
        }

        static IntPtr GameWindow(string gameRoot)
        {
            return GameWindow(gameRoot,CcmDirectLaunch.Observe(gameRoot));
        }
        internal static void RequireSameGame(CcmGameSession expected,CcmGameSession observed)
        {
            if(expected==null||!CcmDirectLaunch.Same(expected,observed))
                throw new IOException("게임 메뉴 확인 중 스타2 PID·설치 경로·시작 시각이 바뀌었습니다. 입력을 중단했습니다.");
        }
        internal static IntPtr GameWindow(string gameRoot,CcmGameSession pinned)
        {
            if(pinned==null)return IntPtr.Zero;
            RequireSameGame(pinned,CcmDirectLaunch.Observe(gameRoot));
            try
            {
                using(var process=Process.GetProcessById(pinned.Id))
                {
                    if(process.HasExited||
                        process.StartTime.ToUniversalTime().Ticks!=pinned.StartedUtcTicks||
                        !String.Equals(CcmDirectLaunch.ExecutablePath(process),pinned.Executable,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("게임 프로세스가 바뀌어 자동 입력을 중단했습니다.");
                    // MainWindowHandle can switch to SC2's trigger-debug dialog.
                    // Select the unique real rendering window of the pinned PID.
                    IntPtr selected=IntPtr.Zero;bool ambiguous=false;
                    EnumWindows((window,unused)=>{
                        uint owner;GetWindowThreadProcessId(window,out owner);
                        var kind=new StringBuilder(256);
                        GetClassName(window,kind,kind.Capacity);
                        if(!IsGameRenderWindowCandidate(pinned.Id,owner,kind.ToString(),
                            IsWindowVisible(window),GetWindow(window,4)==IntPtr.Zero))return true;
                        if(selected!=IntPtr.Zero){ambiguous=true;return false;}
                        selected=window;return true;
                    },IntPtr.Zero);
                    return ambiguous?IntPtr.Zero:selected;
                }
            }
            catch(ArgumentException)
            {throw new IOException("게임 프로세스가 종료되어 자동 입력을 중단했습니다.");}
        }

        internal static bool IsGameRenderWindowCandidate(int expectedPid,uint owner,
            string windowClass,bool visible,bool unowned)
        {
            return expectedPid>0&&owner==(uint)expectedPid&&visible&&unowned&&
                String.Equals(windowClass,"StarCraft II",StringComparison.Ordinal);
        }
        delegate bool EnumWindowCallback(IntPtr hwnd,IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowCallback callback,IntPtr state);

        static Bitmap Capture(IntPtr hwnd)
        {return CaptureScaled(hwnd,1280);}
        internal static bool SupportedClientSize(int width,int height)
        {
            // Resource/readability bounds, never an aspect-ratio whitelist.
            return width>=320&&height>=240&&width<=16384&&height<=16384&&
                (long)width*height<=64L*1024*1024;
        }
        static bool HasRenderedContent(Bitmap image)
        {
            int count=0,stepX=Math.Max(1,image.Width/64),stepY=Math.Max(1,image.Height/36);
            for(int y=stepY/2;y<image.Height;y+=stepY)
                for(int x=stepX/2;x<image.Width;x+=stepX)
                {
                    Color p=image.GetPixel(x,y);
                    if(Math.Max(p.R,Math.Max(p.G,p.B))>60&&++count>=40)return true;
                }
            return false;
        }
        static void ActivateGameWindow(IntPtr hwnd)
        {
            if(hwnd==IntPtr.Zero)throw new IOException("게임 창 핸들이 없습니다.");
            uint pid;
            if(GetWindowThreadProcessId(hwnd,out pid)==0||pid==0)
                throw new IOException("게임 창 소유 프로세스를 확인하지 못했습니다.");
            var owner=PinnedInputOwner(hwnd,pid);
            using(var process=Process.GetProcessById((int)pid))
                if(!String.Equals(Path.GetFileName(CcmDirectLaunch.ExecutablePath(process)),
                    "SC2_x64.exe",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("스타2 게임 창이 아닌 대상은 활성화하지 않습니다.");
            // A foreground request is advisory. Repeat only the normal
            // Windows activation request; never synthesize global keystrokes,
            // attach foreign input queues, change the foreground lock or
            // promote to TOPMOST. A transient loss must not be a login error.
            var elapsed=Stopwatch.StartNew();
            long nextRequest=0;
            int stable=0;
            while(elapsed.ElapsedMilliseconds<10000)
            {
                if(!owner())throw new IOException("활성화 중 게임 창 소유권이 변경됐습니다.");
                if(GetForegroundWindow()==hwnd&&!IsIconic(hwnd))
                {
                    if(stable==0&&IdleForGameActivation())
                    {
                        bool promoted=TryPromoteNormalGameWindow(hwnd);
                        TraceMenuInput("activation-zorder-promotion",hwnd,"promoted="+promoted);
                    }
                    if(++stable>=2)return;
                }
                else
                {
                    stable=0;
                    if(elapsed.ElapsedMilliseconds>=nextRequest)
                    {
                        if(IdleForGameActivation())
                        {
                            if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);
                            SetForegroundWindow(hwnd);
                        }
                        nextRequest=elapsed.ElapsedMilliseconds+1000;
                    }
                }
                Thread.Sleep(80);
            }
            throw new IOException("스타크래프트 II 창의 전면 활성화가 10초 동안 확보되지 않았습니다. 화면 입력은 전송하지 않았습니다.");
        }
        class ObservationInvalidatedException : IOException
        {
            internal ObservationInvalidatedException(string message):base(message){}
        }
        // This type is emitted ONLY before a button/key DOWN can be queued.
        // It distinguishes a safe fresh observation from uncertain delivery.
        sealed class InputNotDispatchedException : ObservationInvalidatedException
        {
            internal InputNotDispatchedException(string message):base(message){}
        }
        static void RequirePreDispatchObservation(Action verify)
        {
            try {verify();}
            catch(ObservationInvalidatedException error)
            {throw new InputNotDispatchedException(error.Message);}
        }
        // Pin the physical geometry from the semantic observation through
        // dispatch. Negative virtual-desktop origins are legitimate. A move,
        // resize, DPI transition or focus loss invalidates the entire action
        // before input, rather than remapping an old normalized button.
        sealed class LiveFrameStamp
        {
            internal IntPtr Hwnd;
            internal int Width,Height,X,Y;
            internal uint Dpi;
            internal Func<bool> Owner;
            internal Rectangle Viewport;
            internal void RequireViewport(Rectangle current)
            {
                if(current.IsEmpty||!Viewport.IsEmpty&&Viewport!=current)
                    throw new ObservationInvalidatedException("게임 표시 영역이 관찰 후 변경됐습니다. 입력하지 않았습니다.");
                Viewport=current;
            }
            internal bool Current()
            {
                using(var scope=new PhysicalClientScope())
                {
                    ClientPoint origin;
                    return Owner()&&GetDpiForWindow(Hwnd)==Dpi&&
                        ForegroundGameClient(Hwnd,Width,Height,out origin)&&
                        origin.X==X&&origin.Y==Y;
                }
            }
            internal void Require()
            {
                if(!Current())
                {
                    bool owner=false;uint dpi=0;IntPtr foreground=GetForegroundWindow();
                    ClientPoint origin=new ClientPoint(),cursor=new ClientPoint();Rect rect;
                    bool geometry=GetClientRect(Hwnd,out rect)&&
                        rect.Right-rect.Left==Width&&rect.Bottom-rect.Top==Height&&
                        ClientToScreen(Hwnd,ref origin);
                    try{owner=Owner();}catch(Exception){}
                    try{dpi=GetDpiForWindow(Hwnd);}catch(Exception){}
                    bool sameGeometry=geometry&&origin.X==X&&origin.Y==Y;
                    bool sameDpi=dpi==Dpi;
                    string activationReason=GameActivationBlockReason();
                    bool authorizedIdle=owner&&sameDpi&&sameGeometry&&
                        activationReason=="IDLE";
                    if(ShouldReacquirePinnedGameForInput(Hwnd,foreground,
                        authorizedIdle))
                    {
                        TraceMenuInput("frame-stamp-focus-reacquire",Hwnd,
                            "foreground="+foreground.ToInt64()+
                            ";owner=true;dpi="+dpi+";origin="+origin.X+","+origin.Y+
                            ";authorizedIdle=true");
                        ActivateGameWindow(Hwnd);
                    }
                    if(Current())return;
                    try{GetCursorPos(out cursor);}catch(Exception){}
                    IntPtr hit=WindowFromPoint(cursor);
                    TraceMenuInput("frame-stamp-invalid",Hwnd,"owner="+owner+
                        ";dpi="+dpi+"/"+Dpi+";foreground="+foreground.ToInt64()+
                        ";geometry="+geometry+";origin="+origin.X+","+origin.Y+
                        ";expected="+X+","+Y+";cursor="+cursor.X+","+cursor.Y+
                        ";hit="+hit.ToInt64()+";activationReason="+activationReason+
                        ";pointerHeld="+PhysicalPointerButtonDown());
                    throw new ObservationInvalidatedException(
                        "게임 창의 위치·크기·DPI·포커스가 관찰 후 변경됐습니다. 입력 없이 화면을 다시 확인합니다.");
                }
            }
        }
        static LiveFrameStamp BeginLiveObservation(IntPtr hwnd)
        {
            ActivateGameWindow(hwnd);
            return ObserveCurrentForeground(hwnd);
        }
        // Post-launch monitoring must not activate a different window or
        // restore a minimized game. Pin the already foreground client only.
        static LiveFrameStamp ObserveCurrentForeground(IntPtr hwnd)
        {
            using(var scope=new PhysicalClientScope())
            {
                Rect rect;ClientPoint origin;uint pid;
                if(!GetClientRect(hwnd,out rect)||GetWindowThreadProcessId(hwnd,out pid)==0||pid==0)
                    throw new ObservationInvalidatedException("게임 창 관찰 경계를 확보하지 못했습니다.");
                int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
                uint dpi=GetDpiForWindow(hwnd);
                if(dpi==0||!ForegroundGameClient(hwnd,width,height,out origin))
                    throw new ObservationInvalidatedException("게임 창의 실제 화면·가림·배율을 확인하지 못했습니다.");
                return new LiveFrameStamp {Hwnd=hwnd,Width=width,Height=height,
                    X=origin.X,Y=origin.Y,Dpi=dpi,Owner=PinnedInputOwner(hwnd,pid)};
            }
        }
        // Locate the actual rendered client from its pixels. Window sizes and
        // aspect ratios are not enumerated. OCR uses a reference canvas only;
        // every semantic target is mapped back through this measured viewport.
        static bool VariedClientContent(Bitmap pixels,Rectangle area)
        {
            if(pixels==null||area.Width<320||area.Height<240)return false;
            Color center=pixels.GetPixel(area.Left+area.Width/2,area.Top+area.Height/2);
            int varied=0;
            for(int row=0;row<16;row++)for(int col=0;col<24;col++)
            {
                Color c=pixels.GetPixel(area.Left+Math.Min(area.Width-1,(int)((col+0.5)*area.Width/24)),
                    area.Top+Math.Min(area.Height-1,(int)((row+0.5)*area.Height/16)));
                if(Math.Max(Math.Abs(c.R-center.R),Math.Max(Math.Abs(c.G-center.G),Math.Abs(c.B-center.B)))>=6)varied++;
            }
            return varied>=12;
        }
        static bool DarkViewportLine(Bitmap pixels,bool horizontal,int position)
        {
            int length=horizontal?pixels.Width:pixels.Height;
            for(int i=0;i<48;i++)
            {
                int offset=Math.Min(length-1,(int)((i+0.5)*length/48));
                Color c=horizontal?pixels.GetPixel(offset,position):pixels.GetPixel(position,offset);
                if(Math.Max(c.R,Math.Max(c.G,c.B))>2)return false;
            }
            return true;
        }
        static int DarkViewportBorder(Bitmap pixels,bool horizontal,bool trailing)
        {
            int length=horizontal?pixels.Height:pixels.Width;
            int border=0;
            while(border<length*2/5&&DarkViewportLine(pixels,horizontal,
                trailing?length-1-border:border))border++;
            return border;
        }
        internal static Rectangle VerifiedViewport(int width,int height,Bitmap pixels=null)
        {
            if(!SupportedClientSize(width,height))return Rectangle.Empty;
            // Pixel-less compatibility is used only for an unchanged reference
            // shape; all other clients are measured from a fresh frame.
            if(pixels==null)return Math.Abs(width/(double)height-16.0/9.0)<=0.008?
                new Rectangle(0,0,width,height):Rectangle.Empty;
            if(pixels.Width!=width||pixels.Height!=height)return Rectangle.Empty;
            var full=new Rectangle(0,0,width,height);
            if(!HasRenderedContent(pixels))return Rectangle.Empty;
            int top=DarkViewportBorder(pixels,true,false),bottom=DarkViewportBorder(pixels,true,true);
            int left=DarkViewportBorder(pixels,false,false),right=DarkViewportBorder(pixels,false,true);
            // Trim only independently measured symmetric black borders. A dark
            // scene edge/HUD on one side is part of the client, not a letterbox.
            bool horizontal=top>=8&&bottom>=8&&Math.Abs(top-bottom)<=2;
            bool vertical=left>=8&&right>=8&&Math.Abs(left-right)<=2;
            var area=Rectangle.FromLTRB(vertical?left:0,horizontal?top:0,
                width-(vertical?right:0),height-(horizontal?bottom:0));
            // Measured borders can surround a temporarily uniform loading image.
            // This establishes geometry only; semantic menu/input proof is separate.
            return horizontal||vertical||VariedClientContent(pixels,area)?area:Rectangle.Empty;
        }
        internal static Point NormalizedPoint(Rectangle viewport,int x,int y)
        {
            if(viewport.IsEmpty||viewport.Left<0||viewport.Top<0||
                x<0||x>=1280||y<0||y>=720)
                throw new IOException("검증하지 않은 게임 화면 좌표로 클릭할 수 없습니다.");
            // Map the CENTER of each normalized pixel to a physical client
            // pixel. Math.Round(x * scale) can produce width (one pixel OUTSIDE
            // the client) at the right edge of small, even-width windows.
            int clickX=viewport.Left+(int)Math.Floor((x+0.5)*viewport.Width/1280.0);
            int clickY=viewport.Top+(int)Math.Floor((y+0.5)*viewport.Height/720.0);
            if(clickX<viewport.Left||clickX>=viewport.Right||
                clickY<viewport.Top||clickY>=viewport.Bottom)
                throw new IOException("정규화한 클릭 위치가 실제 게임 표시 영역을 벗어났습니다.");
            return new Point(clickX,clickY);
        }
        // Some real fullscreen Direct3D sessions return success from
        // PrintWindow(PW_RENDERFULLCONTENT) but give an all-black bitmap.
        // A physical-screen fallback is allowed ONLY for the foreground,
        // verified and UNOBSCURED SC2 window on one monitor. A foreground
        // game can still be covered by always-on-top browser/taskbar windows.
        // Never capture an obscured window, login dialog or another app.
        // A game window may legitimately straddle two or more monitors. The
        // old single-Screen.Contains(client) rule rejected every such window,
        // even when the physical desktop had a continuous display surface.
        // Sweep the client rectangle by monitor x-edges and require the union
        // of monitor rectangles to cover every vertical slice without a gap.
        // This operates on physical coordinates inside PhysicalClientScope.
        internal static bool MonitorUnionCovers(Rectangle client,
            IEnumerable<Rectangle> monitorBounds)
        {
            if(client.Width<=0||client.Height<=0||monitorBounds==null)return false;
            Rectangle[] screens;
            try
            {
                screens=monitorBounds.Where(m=>m.Width>0&&m.Height>0)
                    .Select(m=>Rectangle.Intersect(client,m))
                    .Where(m=>m.Width>0&&m.Height>0).ToArray();
            }
            catch(Exception){return false;}
            if(screens.Length==0)return false;
            var xEdges=new SortedSet<int>{client.Left,client.Right};
            foreach(var screen in screens)
            {xEdges.Add(screen.Left);xEdges.Add(screen.Right);}
            int[] edges=xEdges.ToArray();
            for(int i=0;i<edges.Length-1;i++)
            {
                int left=edges[i],right=edges[i+1];
                if(right<=left)continue;
                double probe=left+(right-left)/2.0;
                var spans=screens.Where(screen=>screen.Left<=probe&&screen.Right>=probe)
                    .Select(screen=>new {
                        Top=Math.Max(client.Top,screen.Top),
                        Bottom=Math.Min(client.Bottom,screen.Bottom)
                    })
                    .Where(span=>span.Bottom>span.Top)
                    .OrderBy(span=>span.Top).ThenBy(span=>span.Bottom).ToArray();
                int covered=client.Top;
                foreach(var span in spans)
                {
                    if(span.Top>covered)return false;
                    if(span.Bottom>covered)covered=span.Bottom;
                    if(covered>=client.Bottom)break;
                }
                if(covered<client.Bottom)return false;
            }
            return true;
        }
        internal static bool SafeClientGeometry(Rectangle client,
            IEnumerable<Rectangle> monitorBounds,IEnumerable<Rectangle> occluders)
        {
            if(!SupportedClientSize(client.Width,client.Height)||
                monitorBounds==null||occluders==null||
                !MonitorUnionCovers(client,monitorBounds))return false;
            try
            {
                return !occluders.Any(r=>r.Width>0&&r.Height>0&&
                    r.IntersectsWith(client));
            }
            catch(Exception){return false;}
        }
        // A restored SC2 window can have a few client pixels outside the
        // physical desktop (R83: right edge 3845 on a 3840-wide monitor).
        // Keep the complete capture guard; calculate a translation instead of
        // accepting a clipped image. Already visible spans and negative
        // coordinates remain unchanged. No resize or display change is needed.
        internal static bool TryVisibleClientTranslation(Rectangle client,
            IEnumerable<Rectangle> monitorBounds,out Point translation)
        {
            translation=Point.Empty;
            if(!SupportedClientSize(client.Width,client.Height)||monitorBounds==null)
                return false;
            var screens=monitorBounds.Where(s=>s.Width>0&&s.Height>0).ToArray();
            if(screens.Length==0)return false;
            if(MonitorUnionCovers(client,screens))return true;
            var xs=new HashSet<int>{client.Left};
            var ys=new HashSet<int>{client.Top};
            foreach(var screen in screens)
            {
                xs.Add(screen.Left);xs.Add(screen.Right-client.Width);
                ys.Add(screen.Top);ys.Add(screen.Bottom-client.Height);
            }
            long best=Int64.MaxValue;
            foreach(int x in xs)foreach(int y in ys)
            {
                var candidate=new Rectangle(x,y,client.Width,client.Height);
                if(!MonitorUnionCovers(candidate,screens))continue;
                long dx=(long)x-client.X,dy=(long)y-client.Y;
                long distance=dx*dx+dy*dy;
                if(distance>=best)continue;
                best=distance;translation=new Point((int)dx,(int)dy);
            }
            return best!=Int64.MaxValue;
        }
        static bool TryKeepAuthorizedGameClientVisible(IntPtr hwnd,uint expectedPid)
        {
            try
            {
                using(var scope=new PhysicalClientScope())
                {
                    uint pid;
                    if(expectedPid==0||GetWindowThreadProcessId(hwnd,out pid)==0||
                        pid!=expectedPid||IsIconic(hwnd)||GetForegroundWindow()!=hwnd||
                        PhysicalPointerButtonDown())return false;
                    var owner=PinnedInputOwner(hwnd,pid);
                    Rect client,window;ClientPoint origin=new ClientPoint();
                    if(!owner()||!GetClientRect(hwnd,out client)||
                        !GetWindowRect(hwnd,out window)||!ClientToScreen(hwnd,ref origin))return false;
                    int width=client.Right-client.Left,height=client.Bottom-client.Top;
                    var area=new Rectangle(origin.X,origin.Y,width,height);
                    var screens=System.Windows.Forms.Screen.AllScreens.Select(s=>s.Bounds).ToArray();
                    Point translation;
                    if(!TryVisibleClientTranslation(area,screens,out translation))return false;
                    if(translation==Point.Empty)return true;
                    uint dpi=GetDpiForWindow(hwnd);
                    // This method is reached only by explicit Hangar launch
                    // activation. Recheck identity and the physical button
                    // immediately before moving this exact game's window.
                    if(!owner()||dpi==0||PhysicalPointerButtonDown()||
                        GetForegroundWindow()!=hwnd)return false;
                    bool moved=SetWindowPos(hwnd,IntPtr.Zero,
                        window.Left+translation.X,window.Top+translation.Y,0,0,
                        0x0001|0x0004|0x0010|0x0200);
                    // NOSIZE | NOZORDER | NOACTIVATE | NOOWNERZORDER.
                    ClientPoint after=new ClientPoint();Rect current;
                    bool verified=moved&&owner()&&GetDpiForWindow(hwnd)==dpi&&
                        GetForegroundWindow()==hwnd&&!IsIconic(hwnd)&&
                        GetClientRect(hwnd,out current)&&
                        current.Right-current.Left==width&&current.Bottom-current.Top==height&&
                        ClientToScreen(hwnd,ref after)&&
                        MonitorUnionCovers(new Rectangle(after.X,after.Y,width,height),
                            System.Windows.Forms.Screen.AllScreens.Select(s=>s.Bounds));
                    TraceMenuInput("authorized-client-translation",hwnd,
                        "from="+origin.X+","+origin.Y+";delta="+translation.X+","+
                        translation.Y+";to="+after.X+","+after.Y+
                        ";sameSize=true;verified="+verified+";inputSent=false");
                    // The caller must take a fresh frame. This success grants
                    // no OCR, occlusion, target or input permission by itself.
                    return verified;
                }
            }
            catch(Exception error)
            {
                TraceMenuInput("authorized-client-translation-failed",hwnd,
                    "error="+error.GetType().Name+";inputSent=false");
                return false;
            }
        }
        // Windows Explorer may keep several 1x1 layered, hit-transparent
        // shell sentinels at virtual screen (0,0), above a fullscreen game.
        // They never own the pixel hit-test. A strict overlap check otherwise
        // rejects an entirely readable game indefinitely. Only this exact
        // shell signature is ignored; every real partial/total cover still
        // fails closed. The fallback capture masks that one corner pixel.
        internal static bool NonOccludingShellPixel(Rectangle game,
            Rectangle overlap,bool layered,bool explorer,bool gameHit)
        {
            return game.Left==0&&game.Top==0&&
                overlap.Left==0&&overlap.Top==0&&
                overlap.Width==1&&overlap.Height==1&&
                layered&&explorer&&gameHit;
        }
        internal static bool NonOccludingTransparentOverlay(Rectangle game,
            Rectangle overlap,bool layered,bool transparent,
            bool ownerVerified,bool gameHitTestsPass)
        {
            return game.Width>0&&game.Height>0&&
                overlap.Width>0&&overlap.Height>0&&
                game.IntersectsWith(overlap)&&layered&&transparent&&
                ownerVerified&&gameHitTestsPass;
        }
        internal static bool VerifiedMixdogOverlayEvidence(Rectangle game,
            Rectangle overlap,bool topmost,bool layered,bool transparent,
            bool exactTitle,bool exactClass,bool ownerPathVerified,
            bool gameHitTestsPass)
        {
            return topmost&&exactTitle&&exactClass&&ownerPathVerified&&
                NonOccludingTransparentOverlay(game,overlap,layered,
                    transparent,ownerPathVerified,gameHitTestsPass);
        }
        static bool IsShellPixelSentinel(IntPtr hwnd,IntPtr foreign,
            Rectangle game,Rectangle overlap)
        {
            if(!NonOccludingShellPixel(game,overlap,true,true,true)||
                (GetWindowLong(foreign,-20)&0x80000)==0)return false;
            try
            {
                uint owner;
                if(GetWindowThreadProcessId(foreign,out owner)==0||owner==0)
                    return false;
                using(var process=Process.GetProcessById((int)owner))
                {
                    string windows=Environment.GetEnvironmentVariable("WINDIR");
                    if(String.IsNullOrEmpty(windows)||process.HasExited||
                        !String.Equals(process.MainModule.FileName,
                            Path.Combine(windows,"explorer.exe"),
                            StringComparison.OrdinalIgnoreCase))return false;
                }
                var point=new ClientPoint{X=0,Y=0};
                IntPtr hit=WindowFromPoint(point);
                return hit!=IntPtr.Zero&&GetAncestor(hit,2)==hwnd;
            }
            catch(Exception){return false;}
        }
        static bool IsDiscordOverlayClickThrough(IntPtr hwnd,IntPtr foreign,
            Rectangle game,Rectangle overlap)
        {
            const int ExLayered=0x00080000,ExTransparent=0x00000020;
            int style=GetWindowLong(foreign,-20);
            bool layered=(style&ExLayered)!=0,transparent=(style&ExTransparent)!=0;
            if(!layered||!transparent)return false;
            try
            {
                var title=new StringBuilder(256);
                GetWindowText(foreign,title,title.Capacity);
                if(!String.Equals(title.ToString(),"Discord Overlay",
                    StringComparison.Ordinal))return false;
                uint owner;
                if(GetWindowThreadProcessId(foreign,out owner)==0||owner==0)return false;
                bool ownerVerified=false;
                using(var process=Process.GetProcessById((int)owner))
                {
                    if(process.HasExited||!String.Equals(process.ProcessName,"Discord",
                        StringComparison.OrdinalIgnoreCase))return false;
                    string path=process.MainModule.FileName;
                    ownerVerified=String.Equals(Path.GetFileName(path),"Discord.exe",
                        StringComparison.OrdinalIgnoreCase)&&
                        path.IndexOf(Path.DirectorySeparatorChar+"Discord"+
                            Path.DirectorySeparatorChar+"app-",
                            StringComparison.OrdinalIgnoreCase)>=0;
                }
                if(!ownerVerified)return false;
                // WS_EX_TRANSPARENT is not sufficient on its own. Verify that
                // real hit-tests across the complete overlap still resolve to
                // this exact SC2 HWND, so the overlay cannot steal a click.
                for(int row=0;row<6;row++)
                    for(int col=0;col<8;col++)
                    {
                        var point=new ClientPoint {
                            X=overlap.Left+(int)((col+0.5)*overlap.Width/8),
                            Y=overlap.Top+(int)((row+0.5)*overlap.Height/6)
                        };
                        IntPtr hit=WindowFromPoint(point);
                        if(hit==IntPtr.Zero||GetAncestor(hit,2)!=hwnd)return false;
                    }
                return NonOccludingTransparentOverlay(game,overlap,
                    layered,transparent,ownerVerified,true);
            }
            catch(Exception){return false;}
        }
        // NVIDIA App's CEF overlay is a full-desktop topmost surface on this
        // workstation. Its exact executable/class and layered+transparent
        // styles are not enough by themselves: verify every point in the
        // intersection resolves to the pinned SC2 HWND before treating it as
        // non-occluding. Any version/path/style/hit-test change stays blocked.
        static bool IsNvidiaOverlayClickThrough(IntPtr hwnd,IntPtr foreign,
            Rectangle game,Rectangle overlap)
        {
            const int ExTopmost=0x00000008,ExLayered=0x00080000,
                ExTransparent=0x00000020;
            int style=GetWindowLong(foreign,-20);
            if((style&(ExTopmost|ExLayered|ExTransparent))!=
                (ExTopmost|ExLayered|ExTransparent)||
                !IsWindowVisible(foreign)||IsIconic(foreign)||
                GetWindow(foreign,4)!=IntPtr.Zero)return false;
            try
            {
                var cls=new StringBuilder(128);
                if(GetClassName(foreign,cls,cls.Capacity)==0||
                    !String.Equals(cls.ToString(),"CEF-OSC-WIDGET",StringComparison.Ordinal))
                    return false;
                uint owner;
                if(GetWindowThreadProcessId(foreign,out owner)==0||owner==0)return false;
                bool exactPath=false;
                using(var process=Process.GetProcessById((int)owner))
                {
                    if(process.HasExited||!String.Equals(process.ProcessName,
                        "NVIDIA Overlay",StringComparison.OrdinalIgnoreCase))return false;
                    string expected=Path.GetFullPath(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "NVIDIA Corporation","NVIDIA App","CEF","NVIDIA Overlay.exe"));
                    string actual=Path.GetFullPath(CcmDirectLaunch.ExecutablePath(process));
                    exactPath=String.Equals(actual,expected,StringComparison.OrdinalIgnoreCase);
                }
                if(!exactPath)return false;
                int cloaked=0;
                if(DwmGetWindowAttribute(foreign,14,out cloaked,4)!=0||cloaked!=0)
                    return false;
                for(int row=0;row<8;row++)
                    for(int col=0;col<12;col++)
                    {
                        var point=new ClientPoint {
                            X=overlap.Left+(int)((col+0.5)*overlap.Width/12),
                            Y=overlap.Top+(int)((row+0.5)*overlap.Height/8)
                        };
                        IntPtr hit=WindowFromPoint(point);
                        if(hit==IntPtr.Zero||GetAncestor(hit,2)!=hwnd)return false;
                    }
                return NonOccludingTransparentOverlay(game,overlap,
                    true,true,true,true);
            }
            catch(Exception){return false;}
        }
        // Mixdog Desktop's known topmost panel overlaps the lower-right part
        // of the SC2 window on this workstation. It is safe to ignore ONLY
        // when the exact installed Mixdog executable owns the exact overlay
        // title/class, both WS_EX_LAYERED and WS_EX_TRANSPARENT are present,
        // and a full 8x6 hit-test grid across the overlap still resolves to
        // this pinned SC2 HWND. Any mismatch remains a hard occlusion block.
        static bool IsMixdogOverlayClickThrough(IntPtr hwnd,IntPtr foreign,
            Rectangle game,Rectangle overlap)
        {
            const int ExTopmost=0x00000008,ExLayered=0x00080000,
                ExTransparent=0x00000020;
            int style=GetWindowLong(foreign,-20);
            bool topmost=(style&ExTopmost)!=0;
            bool layered=(style&ExLayered)!=0;
            bool transparent=(style&ExTransparent)!=0;
            if(!topmost||!layered||!transparent)return false;
            try
            {
                var title=new StringBuilder(256);
                if(GetWindowText(foreign,title,title.Capacity)==0||
                    !String.Equals(title.ToString(),"Mixdog bot overlay",
                        StringComparison.Ordinal))return false;
                var className=new StringBuilder(128);
                if(GetClassName(foreign,className,className.Capacity)==0||
                    !String.Equals(className.ToString(),"Chrome_WidgetWin_1",
                        StringComparison.Ordinal))return false;
                uint owner;
                if(GetWindowThreadProcessId(foreign,out owner)==0||owner==0)
                    return false;
                bool ownerPathVerified=false;
                using(var process=Process.GetProcessById((int)owner))
                {
                    if(process.HasExited||!String.Equals(process.ProcessName,"Mixdog",
                        StringComparison.OrdinalIgnoreCase))return false;
                    string expected=Path.GetFullPath(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs","mixdog-desktop","Mixdog.exe"));
                    string actual=Path.GetFullPath(CcmDirectLaunch.ExecutablePath(process));
                    ownerPathVerified=String.Equals(actual,expected,
                        StringComparison.OrdinalIgnoreCase);
                }
                if(!ownerPathVerified)return false;
                for(int row=0;row<6;row++)
                    for(int col=0;col<8;col++)
                    {
                        var point=new ClientPoint {
                            X=overlap.Left+(int)((col+0.5)*overlap.Width/8),
                            Y=overlap.Top+(int)((row+0.5)*overlap.Height/6)
                        };
                        IntPtr hit=WindowFromPoint(point);
                        if(hit==IntPtr.Zero||GetAncestor(hit,2)!=hwnd)return false;
                    }
                return VerifiedMixdogOverlayEvidence(game,overlap,
                    topmost,layered,transparent,true,true,ownerPathVerified,true);
            }
            catch(Exception){return false;}
        }
        internal static bool VerifiedGameRenderProxy(string className,bool sameProcess,
            int styles,Rectangle game,Rectangle proxy,bool allHitsPinned)
        {
            const int required=0x08000000|0x00080000|0x00000020;
            return className=="D3DProxyWindow"&&sameProcess&&
                (styles&required)==required&&game.Width>0&&game.Height>0&&
                proxy==game&&allHitsPinned;
        }
        static bool IsGameRenderProxyClickThrough(IntPtr hwnd,IntPtr proxy,
            Rectangle game,Rectangle overlap)
        {
            try
            {
                var cls=new StringBuilder(128);uint gamePid,proxyPid;Rect rectangle;
                if(GetClassName(proxy,cls,cls.Capacity)==0||
                    GetWindowThreadProcessId(hwnd,out gamePid)==0||gamePid==0||
                    GetWindowThreadProcessId(proxy,out proxyPid)==0||
                    !GetWindowRect(proxy,out rectangle))return false;
                var bounds=Rectangle.FromLTRB(rectangle.Left,rectangle.Top,rectangle.Right,rectangle.Bottom);
                int styles=GetWindowLong(proxy,-20);
                if(!VerifiedGameRenderProxy(cls.ToString(),gamePid==proxyPid,styles,
                    game,bounds,true)||overlap!=game)return false;
                // Never exempt arbitrary same-process popups or debug windows.
                // The transparent render proxy must not own any sampled input.
                for(int row=0;row<8;row++)for(int col=0;col<12;col++)
                {
                    var point=new ClientPoint {X=game.Left+(int)((col+.5)*game.Width/12),
                        Y=game.Top+(int)((row+.5)*game.Height/8)};
                    IntPtr hit=WindowFromPoint(point);
                    if(hit==IntPtr.Zero||GetAncestor(hit,2)!=hwnd)return false;
                }
                return true;
            }
            catch(Exception){return false;}
        }
        static bool NoForeignWindowAbove(IntPtr hwnd,Rectangle area)
        {
            // Check all visible higher-z top-level windows. Sampling pixels
            // alone would miss a narrow popup between sample points.
            IntPtr cursor=GetWindow(hwnd,3); // GW_HWNDPREV
            int examined=0;
            while(cursor!=IntPtr.Zero&&examined++<512)
            {
                if(IsWindowVisible(cursor)&&!IsNonRenderedWindow(cursor)&&GetAncestor(cursor,2)!=hwnd)
                {
                    Rect other;
                    if(!GetWindowRect(cursor,out other))return false;
                    var bounds=Rectangle.FromLTRB(other.Left,other.Top,
                        other.Right,other.Bottom);
                    // A game viewport has a minimum safe size, but small
                    // *non-overlapping* sibling windows must not cause a
                    // false refusal. Test only the actual window overlap.
                    if(bounds.Width>0&&bounds.Height>0&&
                        bounds.IntersectsWith(area))
                    {
                        var overlap=Rectangle.Intersect(area,bounds);
                        if(!IsGameRenderProxyClickThrough(hwnd,cursor,area,overlap)&&
                    !IsShellPixelSentinel(hwnd,cursor,area,overlap)&&
                            !IsDiscordOverlayClickThrough(hwnd,cursor,area,overlap)&&
                            !IsNvidiaOverlayClickThrough(hwnd,cursor,area,overlap)&&
                            !IsMixdogOverlayClickThrough(hwnd,cursor,area,overlap))
                        {
                            uint foreignPid=0;GetWindowThreadProcessId(cursor,out foreignPid);
                            string foreignProcess="unknown",foreignClass="unknown";
                            try{using(var process=Process.GetProcessById((int)foreignPid))
                                foreignProcess=process.ProcessName;}catch(Exception){}
                            try{var name=new StringBuilder(128);
                                if(GetClassName(cursor,name,name.Capacity)>0)foreignClass=name.ToString();}
                            catch(Exception){}
                            TraceMenuInput("occlusion-zorder-block",hwnd,
                                "foreignHwnd="+cursor.ToInt64()+";foreignPid="+foreignPid+
                                ";process="+foreignProcess+";class="+foreignClass+
                                ";styles="+GetWindowLong(cursor,-20)+
                                ";bounds="+bounds.Left+","+bounds.Top+","+bounds.Width+","+bounds.Height+
                                ";overlap="+overlap.Left+","+overlap.Top+","+overlap.Width+","+overlap.Height);
                            return false;
                        }
                    }
                }
                cursor=GetWindow(cursor,3);
            }
            if(cursor!=IntPtr.Zero)return false;
            // Independent hit-test of physical client points: DWM layered
            // windows can otherwise evade conventional z-order heuristics.
            for(int row=0;row<8;row++)
                for(int col=0;col<12;col++)
                {
                    var p=new ClientPoint {
                        X=area.Left+(int)((col+0.5)*area.Width/24),
                        Y=area.Top+(int)((row+0.5)*area.Height/8)
                    };
                    IntPtr hit=WindowFromPoint(p);
                    if(hit==IntPtr.Zero||GetAncestor(hit,2)!=hwnd)
                    {
                        uint hitPid=0;if(hit!=IntPtr.Zero)GetWindowThreadProcessId(hit,out hitPid);
                        string hitProcess="unknown";
                        try{if(hitPid!=0)using(var process=Process.GetProcessById((int)hitPid))
                            hitProcess=process.ProcessName;}catch(Exception){}
                        TraceMenuInput("occlusion-hit-test-block",hwnd,
                            "point="+p.X+","+p.Y+";hit="+hit.ToInt64()+";hitPid="+hitPid+
                            ";process="+hitProcess+";ancestor="+
                            (hit==IntPtr.Zero?0:GetAncestor(hit,2).ToInt64()));
                        return false;
                    }
                }
            return true;
        }
        static bool IsNonRenderedWindow(IntPtr hwnd)
        {
            // DWM-cloaked windows can keep WS_VISIBLE and a nonempty
            // rectangle while not participating in the displayed desktop.
            // Do not infer cloaking from a title, process name or geometry.
            if(IsIconic(hwnd))return true;
            try
            {
                int cloaked;
                return DwmGetWindowAttribute(hwnd,14,out cloaked,4)==0&&cloaked!=0;
            }
            catch(DllNotFoundException){return false;}
            catch(EntryPointNotFoundException){return false;}
        }
        static bool IsExplorerTaskbar(IntPtr hwnd)
        {
            // A topmost taskbar remains above a normal HWND_TOP raise.
            // It may prevent actual capture/input; it must not prevent
            // raising the game above unrelated normal application windows.
            // This exception is ONLY for the promotion decision.
            if((GetWindowLong(hwnd,-20)&8)==0)return false;
            try
            {
                var cls=new StringBuilder(128);
                if(GetClassName(hwnd,cls,cls.Capacity)==0)return false;
                if(cls.ToString()!="Shell_TrayWnd"&&cls.ToString()!="Shell_SecondaryTrayWnd")
                    return false;
                uint pid;
                if(GetWindowThreadProcessId(hwnd,out pid)==0||pid==0)return false;
                using(var p=Process.GetProcessById((int)pid))
                {
                    string windows=Environment.GetEnvironmentVariable("WINDIR");
                    return !p.HasExited&&!String.IsNullOrEmpty(windows)&&
                        String.Equals(p.MainModule.FileName,Path.Combine(windows,"explorer.exe"),
                            StringComparison.OrdinalIgnoreCase);
                }
            }
            catch(Exception){return false;}
        }
        internal static bool CanPromoteNormalZOrderForCase20(
            bool foregroundGame,bool gameIdentityPinned,bool monitorCovered,
            bool ordinaryIndependentWindowsOnly,bool hasOverlap)
        {
            return foregroundGame&&gameIdentityPinned&&monitorCovered&&
                ordinaryIndependentWindowsOnly&&hasOverlap;
        }
        // A focus-only SetForegroundWindow call is not a guarantee of visual
        // visibility. Do NOT bypass NoForeignWindowAbove or its real hit tests.
        // Promote the *normal* game window only when every intersecting
        // higher-z window is a separate, ordinary unowned application window.
        // Any popup, topmost, layered overlay, same-game modal, login/auth
        // process, unknown owner, or incomplete enumeration remains blocked.
        static bool TryPromoteNormalGameWindow(IntPtr hwnd)
        {
            if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))return false;
            try
            {
                using(var dpiScope=new PhysicalClientScope())
                {
                    uint gamePid;
                    if(GetWindowThreadProcessId(hwnd,out gamePid)==0||gamePid==0)
                        return false;
                    using(var process=Process.GetProcessById((int)gamePid))
                    {
                        if(process.HasExited||process.MainWindowHandle!=hwnd||
                            !String.Equals(Path.GetFileName(CcmDirectLaunch.ExecutablePath(process)),
                                "SC2_x64.exe",StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    Rect client;
                    ClientPoint origin=new ClientPoint();
                    if(!GetClientRect(hwnd,out client)||!ClientToScreen(hwnd,ref origin))
                        return false;
                    int width=client.Right-client.Left,height=client.Bottom-client.Top;
                    Rectangle area=new Rectangle(origin.X,origin.Y,width,height);
                    bool covered=MonitorUnionCovers(area,
                        System.Windows.Forms.Screen.AllScreens.Select(screen=>screen.Bounds));
                    if(!covered||NoForeignWindowAbove(hwnd,area))return covered;
                    bool normalOnly=true,overlapFound=false;
                    IntPtr cursor=GetWindow(hwnd,3);
                    int examined=0;
                    while(cursor!=IntPtr.Zero&&examined++<512)
                    {
                        if(IsWindowVisible(cursor)&&!IsNonRenderedWindow(cursor)&&GetAncestor(cursor,2)!=hwnd)
                        {
                            Rect other;
                            if(!GetWindowRect(cursor,out other))
                            {normalOnly=false;break;}
                            Rectangle region=Rectangle.FromLTRB(other.Left,other.Top,
                                other.Right,other.Bottom);
                            if(region.Width>0&&region.Height>0&&region.IntersectsWith(area))
                            {
                                var overlap=Rectangle.Intersect(region,area);
                                if(IsExplorerTaskbar(cursor)||
                                    IsShellPixelSentinel(hwnd,cursor,area,overlap)||
                                    IsDiscordOverlayClickThrough(hwnd,cursor,area,overlap)||
                            IsNvidiaOverlayClickThrough(hwnd,cursor,area,overlap)||
                                    IsMixdogOverlayClickThrough(hwnd,cursor,area,overlap))
                                {
                                    cursor=GetWindow(cursor,3);
                                    continue;
                                }
                                overlapFound=true;
                                int styles=GetWindowLong(cursor,-20);
                                // WS_EX_TOPMOST | WS_EX_LAYERED, or GW_OWNER.
                                if((styles&0x00080008)!=0||
                                    GetWindow(cursor,4)!=IntPtr.Zero)
                                {normalOnly=false;break;}
                                uint otherPid;
                                if(GetWindowThreadProcessId(cursor,out otherPid)==0||
                                    otherPid==0||otherPid==gamePid)
                                {normalOnly=false;break;}
                                var title=new StringBuilder(256);
                                GetWindowText(cursor,title,title.Capacity);
                                if(String.IsNullOrWhiteSpace(title.ToString()))
                                {normalOnly=false;break;}
                                using(var p=Process.GetProcessById((int)otherPid))
                                {
                                    string name=p.ProcessName;
                                    if(p.HasExited||new[]{"Battle.net","Agent",
                                        "CampaignHangar","SC2_x64","Mixdog",
                                        "consent","CredentialUIBroker",
                                        "ApplicationFrameHost"}.Any(s=>String.Equals(name,s,
                                            StringComparison.OrdinalIgnoreCase)))
                                    {normalOnly=false;break;}
                                }
                            }
                        }
                        cursor=GetWindow(cursor,3);
                    }
                    if(cursor!=IntPtr.Zero)normalOnly=false;
                    bool allowed=CanPromoteNormalZOrderForCase20(
                        GetForegroundWindow()==hwnd,true,covered,normalOnly,overlapFound);
                    if(!allowed||!SetWindowPos(hwnd,IntPtr.Zero,0,0,0,0,
                        0x0001|0x0002|0x0010|0x0200))
                        return false; // SWP_NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER
                    ClientPoint verified;
                    return ForegroundGameClient(hwnd,width,height,out verified)&&
                        verified.X==origin.X&&verified.Y==origin.Y;
                }
            }
            catch(Exception){return false;}
        }
        static bool ForegroundGameClient(IntPtr hwnd,int width,int height,
            out ClientPoint origin)
        {
            origin=new ClientPoint();
            if(hwnd==IntPtr.Zero||IsIconic(hwnd)||GetForegroundWindow()!=hwnd)
                return false;
            try
            {
                uint processId;
                if(GetWindowThreadProcessId(hwnd,out processId)==0||processId==0)
                    return false;
                using(var process=Process.GetProcessById((int)processId))
                {
                    if(process.HasExited||process.MainWindowHandle!=hwnd||
                        !String.Equals(Path.GetFileName(CcmDirectLaunch.ExecutablePath(process)),
                            "SC2_x64.exe",StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                Rect client;
                if(!GetClientRect(hwnd,out client)||
                    client.Right-client.Left!=width||client.Bottom-client.Top!=height||
                    !ClientToScreen(hwnd,ref origin))return false;
                var physical=new Rectangle(origin.X,origin.Y,width,height);
                return SafeClientGeometry(physical,
                    System.Windows.Forms.Screen.AllScreens.Select(screen=>screen.Bounds),
                    new Rectangle[0])&&
                    NoForeignWindowAbove(hwnd,physical);
            }
            catch(Exception){return false;}
        }
        static bool PointBelongsToGameClient(IntPtr hwnd,Point point,
            ClientPoint origin,int width,int height)
        {
            if(point.X<origin.X||point.Y<origin.Y||
                point.X>=origin.X+width||point.Y>=origin.Y+height)return false;
            IntPtr hit=WindowFromPoint(new ClientPoint{X=point.X,Y=point.Y});
            return hit!=IntPtr.Zero&&GetAncestor(hit,2)==hwnd;
        }
        static bool TryCaptureForegroundGame(IntPtr hwnd,Bitmap target,int width,int height)
        {
            ClientPoint before,after;
            if(!ForegroundGameClient(hwnd,width,height,out before))return false;
            try
            {
                using(var graphics=Graphics.FromImage(target))
                    graphics.CopyFromScreen(before.X,before.Y,0,0,
                        new Size(width,height),CopyPixelOperation.SourceCopy);
                // Do not feed a possible Explorer sentinel pixel to OCR.
                if(before.X==0&&before.Y==0)
                    target.SetPixel(0,0,Color.Black);
            }
            catch(Exception){return false;}
            // Reject focus, DPI geometry, HWND or monitor changes during copy.
            return ForegroundGameClient(hwnd,width,height,out after)&&
                before.X==after.X&&before.Y==after.Y&&
                HasRenderedContent(target);
        }
        static Bitmap CaptureRaw(IntPtr hwnd,int width,int height)
        {
            var source=new Bitmap(width,height);
            bool rendered=false;
            using(var graphics=Graphics.FromImage(source))
            {
                for(int attempt=0;attempt<3;attempt++)
                {
                    graphics.Clear(Color.Black);
                    IntPtr dc=graphics.GetHdc();
                    bool success=false;
                    try{success=PrintWindow(hwnd,dc,3);}
                    finally{graphics.ReleaseHdc(dc);}
                    if(success&&HasRenderedContent(source)){rendered=true;break;}
                    if(attempt<2)Thread.Sleep(100);
                }
            }
            if(!rendered&&!TryCaptureForegroundGame(hwnd,source,width,height))
            {source.Dispose();return null;}
            return source;
        }
        // PrintWindow may return success with a black/stale Direct3D surface.
        // The current physical foreground client is the only input-eligible
        // source. Keep PrintWindow exclusively in the read-only diagnostic.
        internal static Bitmap CapturePinnedForegroundClient(string root,CcmGameSession session)
        {
            IntPtr hwnd=GameWindow(root,session);
            if(hwnd==IntPtr.Zero||GetForegroundWindow()!=hwnd||IsIconic(hwnd))return null;
            using(var scope=new PhysicalClientScope())
            {
                Rect rect;if(!GetClientRect(hwnd,out rect)||rect.Right<640||rect.Bottom<360)return null;
                var image=CaptureLiveRaw(hwnd,rect.Right,rect.Bottom);
                if(image==null)return null;
                if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(root))||GameWindow(root,session)!=hwnd)
                {image.Dispose();return null;}
                return image;
            }
        }
        static Bitmap CaptureLiveRaw(IntPtr hwnd,int width,int height)
        {
            var source=new Bitmap(width,height);
            if(TryCaptureForegroundGame(hwnd,source,width,height))return source;
            source.Dispose();return null;
        }
        static Bitmap CaptureScaled(IntPtr hwnd,int targetWidth)
        {return CaptureScaled(hwnd,targetWidth,null);}
        static Bitmap CaptureScaled(IntPtr hwnd,int targetWidth,LiveFrameStamp stamp)
        {
            if(hwnd==IntPtr.Zero||IsIconic(hwnd))return null;
            using(var dpiScope=new PhysicalClientScope())
            {
            Rect r;
            if(!GetClientRect(hwnd,out r))return null;
            int width=r.Right-r.Left,height=r.Bottom-r.Top;
            if(!SupportedClientSize(width,height))
                return null;
            ClientPoint originBefore,originAfter;
            uint dpi=GetDpiForWindow(hwnd);
            if(dpi==0)return null;
            if(stamp!=null)stamp.Require();
            if(!ForegroundGameClient(hwnd,width,height,out originBefore))
                return null;
            using(var source=CaptureLiveRaw(hwnd,width,height))
            {
                if(source==null)
                {
                    TraceMenuInput("capture-scaled-raw-rejected",hwnd,
                        "client="+width+"x"+height+";dpi="+dpi);
                    return null;
                }
                if(!ForegroundGameClient(hwnd,width,height,out originAfter)||
                    originBefore.X!=originAfter.X||originBefore.Y!=originAfter.Y||
                    GetDpiForWindow(hwnd)!=dpi)
                    return null;
                Rectangle viewport=VerifiedViewport(width,height,source);
                if(viewport.IsEmpty)
                {
                    TraceMenuInput("capture-scaled-viewport-rejected",hwnd,
                        "client="+width+"x"+height+";aspect="+
                        (width/(double)height).ToString("F5")+
                        ";rendered="+HasRenderedContent(source));
                    return null;
                }
                if(stamp!=null)stamp.RequireViewport(viewport);
                int targetHeight=targetWidth*9/16;
                var target=new Bitmap(targetWidth,targetHeight);
                CcmMenuOcr.PreserveNativeAspect(target,viewport.Size);
                using(var output=Graphics.FromImage(target))
                {
                    output.InterpolationMode=InterpolationMode.Bilinear;
                    output.DrawImage(source,new Rectangle(0,0,targetWidth,targetHeight),
                        viewport,
                        GraphicsUnit.Pixel);
                    // Check content across the frame: a valid difficulty
                    // modal dims the navigation bar and must remain readable.
                }
                if(!ForegroundGameClient(hwnd,width,height,out originAfter)||
                    originBefore.X!=originAfter.X||originBefore.Y!=originAfter.Y||
                    GetDpiForWindow(hwnd)!=dpi)
                {target.Dispose();return null;}
                return target;
            }
            }
        }
        // Read-only diagnostic fallback: ask Windows to render the pinned
        // game HWND with PrintWindow, but NEVER copy desktop pixels from an
        // obscured window. This may help inspect an overlapped window; it is
        // never an input-eligible frame or sufficient for navigation PASS.
        // A separately guarded post-request observer may compare two advancing
        // partial bars as loading-start evidence; ready/HUD/input still require
        // independently captured foreground frames.
        static Bitmap CaptureReadOnlyWindowScaled(IntPtr hwnd,int targetWidth)
        {
            if(hwnd==IntPtr.Zero||IsIconic(hwnd))return null;
            using(var dpiScope=new PhysicalClientScope())
            {
                Rect rect;
                if(!GetClientRect(hwnd,out rect))return null;
                int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
                if(!SupportedClientSize(width,height))return null;
                using(var source=CaptureRaw(hwnd,width,height))
                {
                    if(source==null)return null;
                    Rectangle viewport=VerifiedViewport(width,height,source);
                    if(viewport.IsEmpty)return null;
                    int targetHeight=targetWidth*9/16;
                    var target=new Bitmap(targetWidth,targetHeight);
                CcmMenuOcr.PreserveNativeAspect(target,viewport.Size);
                    using(var graphics=Graphics.FromImage(target))
                    {
                        graphics.InterpolationMode=InterpolationMode.Bilinear;
                        graphics.DrawImage(source,new Rectangle(0,0,targetWidth,targetHeight),
                            viewport,GraphicsUnit.Pixel);
                    }
                    if(HasRenderedContent(target))return target;
                    target.Dispose();return null;
                }
            }
        }
        // Development-only readback of the REAL, owner-validated game window.
        // There is no key or mouse input, no game process launch, no Save/Bank
        // access and no implicit fallback to a desktop screen crop. A captured
        // image still requires human visual review before an in-game PASS.
        static CcmMenuScreen ReadScreen(IntPtr hwnd)
        {return ReadScreen(hwnd,null);}
        // Direct map preflight is read-only. The PrintWindow fallback is
        // permitted ONLY when the verified foreground capture itself is
        // unavailable; an OCR result of Unknown from a valid foreground frame
        // must remain Unknown and fail closed. No image from this method is
        // ever reused for clicks, keys or live gameplay evidence.
        static CcmMenuScreen ReadDirectLaunchMenuFrame(IntPtr hwnd,
            out string captureMode,out bool foregroundCaptureSucceeded)
        {
            captureMode="FOREGROUND_PHYSICAL";
            foregroundCaptureSucceeded=false;
            try
            {
                using(var image=CaptureScaled(hwnd,2560))
                {
                    if(image!=null)
                    {
                        foregroundCaptureSucceeded=true;
                        List<CcmOcrLine> lines;
                        return ReadSemanticScreen(image,out lines);
                    }
                }
                captureMode="FOREGROUND_CAPTURE_UNAVAILABLE";
            }
            catch(ObservationInvalidatedException){throw;}
            catch(Exception error)
            {captureMode="FOREGROUND_CAPTURE_FAILED_"+error.GetType().Name;}
            try
            {
                using(var image=CaptureReadOnlyWindowScaled(hwnd,2560))
                {
                    if(image!=null)
                    {
                        captureMode="PRINTWINDOW_READ_ONLY_NO_INPUT";
                        List<CcmOcrLine> lines;
                        return ReadSemanticScreen(image,out lines);
                    }
                }
                captureMode+="_FALLBACK_UNAVAILABLE";
            }
            catch(ObservationInvalidatedException){throw;}
            catch(Exception error)
            {captureMode+="_FALLBACK_FAILED_"+error.GetType().Name;}
            return CcmMenuScreen.Unknown;
        }
        static bool TryReadOpenSaveChooserForFamily(Bitmap image,string slot,
            CcmSaveRecord selectedSave=null)
        {
            string ignored;
            return TryReadOpenSaveChooserForFamily(image,slot,selectedSave,out ignored);
        }
        static bool TryReadOpenSaveChooserForFamily(Bitmap image,string slot,
            CcmSaveRecord selectedSave,out string diagnostic)
        {
            diagnostic="image-unavailable";
            if(image==null)return false;
            var chooser=ReadSaveChooserLines(image);
            // When the caller has the user's already-validated Save record,
            // its exact filename and local modified minute are stronger
            // campaign identity than a large title partly covered by SC2's
            // modal. Avoid a second full-window OCR pass in that case.
            var menu=selectedSave==null?ReadResponsiveMenuLines(image,true):null;
            return TryReadOpenSaveChooserForFamily(chooser,menu,slot,selectedSave,
                out diagnostic);
        }
        internal static bool TryReadOpenSaveChooserForFamily(
            List<CcmOcrLine> chooser,List<CcmOcrLine> menu,string slot,
            CcmSaveRecord selectedSave,out string diagnostic)
        {
            diagnostic="chooser-controls-not-observed";
            RectangleF heading,load,cancel;
            if(!TryObserveSaveChooserControls(chooser,out heading,out load,out cancel))
                return false;
            // The native game chooser has two distinct table columns. These
            // headers, its title and its Load control distinguish it from a
            // campaign screen or an unrelated modal.
            RectangleF nameColumn,dateColumn;
            bool hasName=UniquePhysicalLabel(chooser.Where(l=>
                CcmMenuOcr.Compact(l.Text)=="이름"&&l.Bounds.Top>=150&&
                l.Bounds.Top<350&&l.Bounds.Left>=300&&l.Bounds.Right<=850),
                out nameColumn);
            bool hasDate=UniquePhysicalLabel(chooser.Where(l=>
                CcmMenuOcr.Compact(l.Text)=="날짜"&&l.Bounds.Top>=150&&
                l.Bounds.Top<350&&l.Bounds.Left>=300&&l.Bounds.Right<=850),
                out dateColumn);
            if(!hasName||!hasDate||nameColumn.Left>=dateColumn.Left)
            {diagnostic="save-table-headers-not-observed";return false;}
            if(selectedSave!=null)
            {
                if(String.IsNullOrWhiteSpace(slot)||
                    !String.Equals(selectedSave.slot,slot,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(CcmSaveMetadata.Family(selectedSave.map),slot,
                        StringComparison.OrdinalIgnoreCase)||
                    String.IsNullOrWhiteSpace(selectedSave.account)||
                    String.IsNullOrWhiteSpace(selectedSave.sha256)||
                    selectedSave.sha256.Length!=64)
                {diagnostic="selected-save-record-family-owner-or-sha-invalid";return false;}
                RectangleF row;string rowDiagnostic;
                bool matched=TrySavedGameRowTarget(chooser,selectedSave,out row,
                    out rowDiagnostic);
                diagnostic="selected-save-row="+matched+";"+rowDiagnostic;
                return matched;
            }
            // Legacy callers without an explicit Save record retain the
            // stricter visible-family-title requirement.
            bool familyTitle=CcmMenuOcr.TryCampaignFamilyTitleOnly(menu,slot);
            diagnostic="family-title-only="+familyTitle;
            return familyTitle;
        }
        internal static bool TryReadSaveChooserMenuOnly(List<CcmOcrLine> chooser,
            out string diagnostic)
        {
            diagnostic="menu-only-chooser-controls-not-observed";
            RectangleF heading,load,cancel;
            if(!TryObserveSaveChooserControls(chooser,out heading,out load,out cancel))
                return false;
            RectangleF nameColumn,dateColumn;
            bool hasName=UniquePhysicalLabel((chooser??new List<CcmOcrLine>()).Where(l=>
                CcmMenuOcr.Compact(l.Text)=="이름"&&l.Bounds.Top>=150&&
                l.Bounds.Top<350&&l.Bounds.Left>=300&&l.Bounds.Right<=850),
                out nameColumn);
            bool hasDate=UniquePhysicalLabel((chooser??new List<CcmOcrLine>()).Where(l=>
                CcmMenuOcr.Compact(l.Text)=="날짜"&&l.Bounds.Top>=150&&
                l.Bounds.Top<350&&l.Bounds.Left>=300&&l.Bounds.Right<=850),
                out dateColumn);
            if(!hasName||!hasDate||nameColumn.Left>=dateColumn.Left)
            {diagnostic="menu-only-save-table-headers-not-observed";return false;}
            diagnostic="chooser-title-load-control-name-date-columns=verified;"+
                "family-bound-to-preceding-pinned-campaign-screen";
            return true;
        }
        static CcmMenuScreen ReadScreen(IntPtr hwnd,LiveFrameStamp stamp)
        {
            // Live classification and action verification share this classifier.
            try
            {
                using(var image=CaptureScaled(hwnd,2560,stamp))
                {
                    List<CcmOcrLine> lines;
                    var state=ReadSemanticScreen(image,out lines);
                    if(stamp!=null)stamp.Require();
                    return state;
                }
            }
            catch(ObservationInvalidatedException){throw;}
            catch(Exception){return CcmMenuScreen.Unknown;}
        }
        internal static bool TryRecoverEpisodeMenuLines(Bitmap image,List<CcmOcrLine> observed,
            out List<CcmOcrLine> verified)
        {
            verified=null;
            if(image==null||observed==null||CcmMenuOcr.IsDifficulty(observed)||
                HasBlockingMenuDialog(observed)||IsProgressWarning(observed))return false;
            var headings=observed.Where(l=>CcmMenuOcr.Compact(l.Text)=="공허의유산"&&
                l.Bounds.Top>=100&&l.Bounds.Bottom<360&&l.Bounds.Height>=16).ToArray();
            if(headings.Length!=1)return false;
            string[][] headers={new[]{"프롤로그","프를로그"},new[]{"주이야기","주이마기"},new[]{"에필로그"}};
            var candidates=observed.Where(l=>l.Bounds.Top>headings[0].Bounds.Bottom+40&&
                l.Bounds.Bottom<650&&headers.Any(group=>group.Contains(CcmMenuOcr.Compact(l.Text)))).ToArray();
            if(headers.Count(group=>candidates.Any(l=>group.Contains(CcmMenuOcr.Compact(l.Text))))<2)return false;
            var combined=new List<CcmOcrLine>(observed);
            RectangleF caption,icon;
            if(!TryBackArrowFromMenu(image,combined,out caption,out icon))return false;
            // This canonical caption is grounded in the unique OCR caption AND
            // its four-edge/chevron pixel witness from this exact same bitmap.
            MergeOcrLines(combined,new List<CcmOcrLine>{new CcmOcrLine{Text="캠페인 선택으로 돌아가기",Bounds=caption}});
            if(!CcmMenuOcr.IsNavigation(combined))
            {
                var known=observed.Where(l=>l.Bounds.Top<100&&
                    new[]{"캠페인","협동전","대전","사용자지정","수집품","리플레이"}.Contains(CcmMenuOcr.Compact(l.Text))).ToArray();
                int width=Math.Min(1280,Math.Max(600,known.Length==0?600:(int)Math.Ceiling(known.Max(l=>l.Bounds.Right)+40)));
                MergeOcrLines(combined,CcmMenuOcr.ReadPanel(image,new Rectangle(0,0,width,80),4));
            }
            if(!CcmMenuOcr.IsObservedLotvEpisodeLayout(combined))
            {
                int x=Math.Max(0,(int)Math.Floor(candidates.Min(l=>l.Bounds.Left)-32));
                int y=Math.Max(100,(int)Math.Floor(candidates.Min(l=>l.Bounds.Top)-20));
                int right=Math.Min(1280,(int)Math.Ceiling(candidates.Max(l=>l.Bounds.Right)+96));
                int bottom=Math.Min(650,(int)Math.Ceiling(candidates.Max(l=>l.Bounds.Bottom)+42));
                if(right>x&&bottom>y)MergeOcrLines(combined,
                    CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,right-x,bottom-y),4));
            }
            if(!CcmMenuOcr.IsObservedLotvEpisodeLayout(combined))return false;
            verified=combined;return true;
        }
        internal static CcmMenuScreen ReadSemanticScreen(Bitmap textImage,out List<CcmOcrLine> lines)
        {return ReadSemanticScreenFromObservation(textImage,null,false,out lines);}
        internal static CcmMenuScreen ReadSemanticScreenFromObservation(Bitmap textImage,
            List<CcmOcrLine> observed,bool navigationStripAbsent,out List<CcmOcrLine> lines)
        {
            // Reuse only this exact immutable capture's OCR. No frame, window,
            // credential or authentication result survives this observation.
            lines=null;
            if(textImage==null)return CcmMenuScreen.Unknown;
            if(CcmMenuOcr.IsBattleNetLoginSurface(textImage))
            {
                lines=new List<CcmOcrLine>();
                return CcmMenuScreen.BattleNetLogin;
            }
            lines=observed==null?CcmMenuOcr.Read(textImage):new List<CcmOcrLine>(observed);
            if(CcmMenuOcr.IsDifficulty(lines)||HasBlockingMenuDialog(lines)||IsProgressWarning(lines))
                return CcmMenuScreen.Unknown;
            if(CcmMenuOcr.IsCampaignSelector(lines))return CcmMenuScreen.Selector;
            if(CcmMenuOcr.IsLotvEpisodes(lines))return CcmMenuScreen.LotvEpisodes;
            List<CcmOcrLine> recoveredEpisode;
            if(TryRecoverEpisodeMenuLines(textImage,lines,out recoveredEpisode))
            {lines=recoveredEpisode;return CcmMenuScreen.LotvEpisodes;}
            // A positively anchored three-card/fragment frame is
            // already a selector candidate. Resolve it from this
            // same image before unrelated lower-panel OCR. Avoid
            // repeatedly decoding the animated background while
            // the verified foreground can be lost.
            List<CcmOcrLine> initialSelector;
            if(CcmMenuOcr.CampaignSelectorTitleCount(lines)==3&&
                TryReadSelectorLines(textImage,lines,out initialSelector))
                return CcmMenuScreen.Selector;
            string slot;RectangleF title,continueLabel;
            if(!HasContinueOcr(lines)||!HasFamilyCompanionOcr(lines))
                lines=ReadResponsiveMenuLines(textImage,true,lines);
            if(CcmMenuOcr.IsDifficulty(lines)||HasBlockingMenuDialog(lines)||IsProgressWarning(lines))
                return CcmMenuScreen.Unknown;
            // A partial full-frame read can omit the three small
            // LotV episode captions. Reclassify the supplemented
            // observation before testing family-specific controls.
            if(CcmMenuOcr.IsLotvEpisodes(lines))return CcmMenuScreen.LotvEpisodes;
            if(CcmMenuOcr.TryCampaignFamilyScreen(lines,
                out slot,out title,out continueLabel))
            {
                bool enabled=ContinueButtonIsEnabled(textImage,continueLabel);
                switch(slot)
                {
                    case "wol":return enabled?CcmMenuScreen.Wol:CcmMenuScreen.WolNewOnly;
                    case "hots":return enabled?CcmMenuScreen.Hots:CcmMenuScreen.HotsNewOnly;
                    case "lotv":return enabled?CcmMenuScreen.Lotv:CcmMenuScreen.LotvNewOnly;
                    case "nco":return enabled?CcmMenuScreen.Nco:CcmMenuScreen.NcoNewOnly;
                }
            }
            // At 144% DPI the live LotV family page can return Continue and
            // achievements/More from the full frame while omitting the unique
            // campaign heading. Do not infer the family from those companion
            // controls alone. Recover only the bounded central title region,
            // merge it with the same-frame controls, then require the normal
            // exact family-title + Continue + companion classifier.
            if(HasContinueOcr(lines)&&HasFamilyCompanionOcr(lines))
            {
                try
                {
                    MergeOcrLines(lines,CcmMenuOcr.ReadPanel(textImage,
                        new Rectangle(180,70,920,430),2.0));
                    if(CcmMenuOcr.TryCampaignFamilyScreen(lines,
                        out slot,out title,out continueLabel))
                    {
                        bool enabled=ContinueButtonIsEnabled(textImage,continueLabel);
                        switch(slot)
                        {
                            case "wol":return enabled?CcmMenuScreen.Wol:CcmMenuScreen.WolNewOnly;
                            case "hots":return enabled?CcmMenuScreen.Hots:CcmMenuScreen.HotsNewOnly;
                            case "lotv":return enabled?CcmMenuScreen.Lotv:CcmMenuScreen.LotvNewOnly;
                            case "nco":return enabled?CcmMenuScreen.Nco:CcmMenuScreen.NcoNewOnly;
                        }
                    }
                }
                catch(Exception){}
            }
            if(CcmMenuOcr.TryCampaignFamilyIdentity(lines,out slot,out title))
            {
                // OCR did not prove Continue's text/active state.
                // Navigate between families, but never click it.
                switch(slot)
                {
                    case "wol":return CcmMenuScreen.WolNewOnly;
                    case "hots":return CcmMenuScreen.HotsNewOnly;
                    case "lotv":return CcmMenuScreen.LotvNewOnly;
                    case "nco":return CcmMenuScreen.NcoNewOnly;
                }
            }
            if(!CcmMenuOcr.IsDifficulty(lines))
            {
                int titleCount=CcmMenuOcr.CampaignSelectorTitleCount(lines);
                bool navigation=CcmMenuOcr.IsNavigation(lines);
                // The captured 1292x727 windowed Home frame
                // produced ",생매인" in full-frame OCR. The
                // independently enlarged top strip recovered
                // the exact campaign label and three other
                // navigation controls. No fuzzy label or
                // fixed click coordinate is accepted.
                if(!navigation&&titleCount==0&&!navigationStripAbsent)
                {
                    List<CcmOcrLine> top;
                    if(TryReadNavigationStrip(textImage,out top))
                    {
                        MergeOcrLines(lines,top);
                        navigation=true;
                    }
                }
                List<CcmOcrLine> selectorLines;
                if(titleCount<0)return CcmMenuScreen.Unknown;
                if((titleCount>0||navigation)&&
                    TryReadSelectorLines(textImage,lines,out selectorLines))
                    return CcmMenuScreen.Selector;
                // Incomplete evidence of a campaign page must
                // not be treated as Home and receive F2.
                RectangleF back;
                if(navigation&&titleCount==0&&
                    !CcmMenuOcr.TryCampaignBackTarget(lines,out back)&&
                    !HasBlockingMenuDialog(lines))
                    return CcmMenuScreen.Home;
            }
            return CcmMenuScreen.Unknown;
        }
        internal static bool VerifiedNavigationRow(List<CcmOcrLine> lines)
        {
            if(lines==null)return false;
            string[] names={"협동전","대전","사용자지정","수집품","리플레이"};
            var found=new List<Tuple<int,RectangleF>>();
            for(int i=0;i<names.Length;i++)
            {
                string name=names[i];RectangleF bounds;
                var matches=lines.Where(l=>CcmMenuOcr.Compact(l.Text)==name&&
                    l.Bounds.Top>=0&&l.Bounds.Bottom<100).ToArray();
                if(matches.Length==0)continue;
                if(!UniquePhysicalLabel(matches,out bounds))return false;
                found.Add(Tuple.Create(i,bounds));
            }
            if(found.Count<3)return false;
            var ordered=found.OrderBy(item=>item.Item2.Left).ToArray();
            float middle=ordered[0].Item2.Top+ordered[0].Item2.Height/2;
            for(int i=0;i<ordered.Length;i++)
            {
                var bounds=ordered[i].Item2;
                if(Math.Abs(bounds.Top+bounds.Height/2-middle)>
                    Math.Max(5,bounds.Height*.65f))return false;
                if(i>0&&(ordered[i].Item1<=ordered[i-1].Item1||
                    bounds.Left<=ordered[i-1].Item2.Right))return false;
            }
            return true;
        }
        internal static bool TryReadNavigationStrip(Bitmap image,out List<CcmOcrLine> verified)
        {
            verified=null;
            if(image==null)return false;
            foreach(var area in new[]{new Rectangle(0,0,600,70),
                new Rectangle(0,0,620,100)})
            {
                try
                {
                    var candidate=CcmMenuOcr.ReadPanel(image,area);
                    if(CcmMenuOcr.IsNavigation(candidate))
                    {verified=candidate;return true;}
                }
                catch(Exception){}
            }
            // Preserve small glyph shapes by reading overlapping bounded
            // tiles from this exact frame. A menu-only proof needs three
            // exact distinct captions in their real order and one baseline;
            // no fuzzy Campaign alias or guessed click is introduced.
            var merged=new List<CcmOcrLine>();
            for(int x=0;x<1280;x+=240)
            {
                try
                {
                    MergeOcrLines(merged,CcmMenuOcr.ReadPanel(image,
                        new Rectangle(x,0,Math.Min(320,1280-x),70),4.0));
                    if(CcmMenuOcr.IsNavigation(merged)||VerifiedNavigationRow(merged))
                    {verified=merged;return true;}
                }
                catch(Exception){}
            }
            return false;
        }
        internal static bool HasBlockingMenuDialog(List<CcmOcrLine> lines)
        {return HasBlockingMenuDialogCore(lines,true);}
        static bool HasBlockingMenuDialogCore(List<CcmOcrLine> lines,bool includeDifficulty)
        {
            if(lines==null)return false;
            var center=lines.Where(l=>l.Bounds.Left>=200&&l.Bounds.Right<=1080&&
                l.Bounds.Top>=80&&l.Bounds.Bottom<=690)
                .Select(l=>CcmMenuOcr.Compact(l.Text)).ToArray();
            // Distinguish the visible F10 menu from the dimmed Home
            // navigation beneath it. Never press F2 behind a menu/dialog.
            RectangleF chooserHeading;
            return TryObserveSaveChooserDialog(lines,out chooserHeading)||
                center.Contains("저장된게임불러오기")&&
                    center.Any(t=>t=="불러오기"||t=="취소")||
                includeDifficulty&&center.Contains("난이도선택")||
                center.Contains("메뉴")&&center.Count(t=>
                t=="설정"||t=="도움말"||t=="게임종료"||
                t=="게임으로돌아가기"||t=="접속종료")>=2||
                center.Contains("설정")&&center.Contains("확인")&&center.Contains("취소")||
                center.Any(t=>t.Contains("화면모드설정이변경"))||
                center.Any(t=>t.Contains("로그인"))&&
                    center.Any(t=>t=="확인"||t=="취소");
        }
        static CcmMenuScreen ReadLiveScreen(string gameRoot,CcmGameSession pinned,
            IntPtr hwnd,string slot,CcmSaveRecord selectedSave,
            bool userAuthorizedActivation)
        {
            // This method is intentionally a single non-blocking observation.
            // Waiting/foreground reacquisition belongs to NavigateAsync's
            // asynchronous loop; a synchronous 90-second wait here blocks the
            // Hangar UI thread and turns temporary foreground contention into
            // a false application hang.
            RequireLaunchSession(gameRoot,pinned,hwnd);
            if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                throw new ObservationInvalidatedException(
                    "고정된 SC2 창이 현재 전경이 아닙니다. 동일 탐색 요청에서 다시 관찰합니다.");
            var stamp=ObserveCurrentForeground(hwnd);
            var screen=ReadScreen(hwnd,stamp);
            if(screen==CcmMenuScreen.Unknown&&selectedSave!=null)
            {
                using(var image=CaptureScaled(hwnd,2560,stamp))
                {
                    string chooserDiagnostic;
                    if(TryReadOpenSaveChooserForFamily(image,slot,selectedSave,
                        out chooserDiagnostic))
                    {
                        stamp.Require();
                        TraceMenuInput("live-save-chooser-ready",hwnd,
                            "family="+slot+";shaPrefix="+
                            selectedSave.sha256.Substring(0,12));
                        return Expected(slot);
                    }
                }
            }
            stamp.Require();
            return screen;
        }
        static CcmMenuScreen FamilyState(CcmMenuScreen state)
        {
            return state==CcmMenuScreen.WolNewOnly?CcmMenuScreen.Wol:
                state==CcmMenuScreen.HotsNewOnly?CcmMenuScreen.Hots:
                state==CcmMenuScreen.LotvNewOnly?CcmMenuScreen.Lotv:
                state==CcmMenuScreen.NcoNewOnly?CcmMenuScreen.Nco:state;
        }
        static bool HasContinueOcr(List<CcmOcrLine> lines)
        {return lines!=null&&lines.Any(line=>{
            string value=CcmMenuOcr.Compact(line.Text);
            return value=="계속"||value=="게속";
        });}
        static bool HasFamilyCompanionOcr(List<CcmOcrLine> lines)
        {return lines!=null&&lines.Any(line=>{
            string value=CcmMenuOcr.Compact(line.Text);
            return value.Contains("도전과제")||value.Contains("더보기");
        });}
        static void MergeOcrLines(List<CcmOcrLine> target,List<CcmOcrLine> extra)
        {
            foreach(var line in extra)
            {
                string value=CcmMenuOcr.Compact(line.Text);
                float x=line.Bounds.Left+line.Bounds.Width/2f;
                float y=line.Bounds.Top+line.Bounds.Height/2f;
                bool duplicate=target.Any(existing=>{
                    if(CcmMenuOcr.Compact(existing.Text)!=value)return false;
                    float ex=existing.Bounds.Left+existing.Bounds.Width/2f;
                    float ey=existing.Bounds.Top+existing.Bounds.Height/2f;
                    return Math.Abs(ex-x)<=24&&Math.Abs(ey-y)<=24;
                });
                if(!duplicate)target.Add(line);
            }
        }
        internal static List<CcmOcrLine> ReadResponsiveMenuLines(Bitmap image,bool readLowerControls)
        {return ReadResponsiveMenuLines(image,readLowerControls,CcmMenuOcr.Read(image));}
        static List<CcmOcrLine> ReadResponsiveMenuLines(Bitmap image,bool readLowerControls,
            List<CcmOcrLine> observed)
        {
            // Reuse OCR only from this exact captured bitmap. The live frame
            // stamp and second independent physical observation remain required.
            var lines=new List<CcmOcrLine>(observed);
            if(!readLowerControls)return lines;
            // Broad, overlapping lower-viewport OCR panels improve small
            // control-label recognition when the game window is scaled. They
            // locate text; they are not fixed click coordinates.
            try{MergeOcrLines(lines,CcmMenuOcr.ReadPanel(image,
                new Rectangle(0,300,760,420)));}catch(Exception){}
            // The first panel already proves all three LotV episode cards in
            // paired real captures. The unrelated lower-right panel cannot add
            // a Continue control to that page and cost seconds per observation.
            // Keep the complete fallback for family pages and modal candidates.
            bool completeEpisodes=CcmMenuOcr.IsLotvEpisodes(lines)&&
                !CcmMenuOcr.IsDifficulty(lines)&&!HasBlockingMenuDialog(lines)&&
                !IsProgressWarning(lines);
            if(!completeEpisodes&&(!HasContinueOcr(lines)||!HasFamilyCompanionOcr(lines)))
                try{MergeOcrLines(lines,CcmMenuOcr.ReadPanel(image,
                    new Rectangle(520,300,760,420)));}catch(Exception){}
            RecoverCampaignBackCaption(image,lines);
            RecoverMoreMenuCaption(image,lines);
            return lines;
        }
        static void RecoverCampaignBackCaption(Bitmap image,List<CcmOcrLine> lines)
        {
            RectangleF existing,title;
            if(CcmMenuOcr.TryCampaignBackTarget(lines,out existing)||
                CcmMenuOcr.IsDifficulty(lines))return;
            string[] titles={"자유의날개","군단의심장","공허의유산","노바비밀작전"};
            if(!UniquePhysicalLabel(lines.Where(l=>titles.Contains(CcmMenuOcr.Compact(l.Text))),
                out title))return;
            int x=Math.Max(0,(int)Math.Floor(title.Left-80));
            int y=Math.Max(0,(int)Math.Floor(title.Top-Math.Max(100,title.Height*6)));
            int width=Math.Min(1280-x,(int)Math.Ceiling(Math.Max(320,title.Width*3)));
            int height=Math.Min(720-y,(int)Math.Ceiling(title.Top-y));
            if(width<=0||height<=0)return;
            var enlarged=CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,width,height),4.0);
            RectangleF back;
            if(CcmMenuOcr.TryCampaignBackTarget(enlarged,out back))
                lines.Add(new CcmOcrLine {Text="캠페인 선택으로 돌아가기",Bounds=back});
        }
        static void RecoverMoreMenuCaption(Bitmap image,List<CcmOcrLine> lines)
        {
            if(lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="더보기")||
                CcmMenuOcr.IsDifficulty(lines)||CcmMenuOcr.CampaignSelectorTitleCount(lines)!=1)
                return;
            RectangleF achievements,candidate;
            if(!UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="도전과제"),
                out achievements))return;
            var possible=lines.Where(l=>{
                string text=CcmMenuOcr.Compact(l.Text);
                return text.EndsWith("보기",StringComparison.Ordinal)&&text.Length<=6&&
                    text!="동영상보기"&&l.Bounds.Left>achievements.Right&&
                    l.Bounds.Left-achievements.Right<Math.Max(240,achievements.Width*5)&&
                    Math.Abs(l.Bounds.Top+l.Bounds.Height/2-
                        achievements.Top-achievements.Height/2)<12;
            });
            if(!UniquePhysicalLabel(possible,out candidate))return;
            int x=Math.Max(0,(int)Math.Floor(candidate.Left-40));
            int y=Math.Max(0,(int)Math.Floor(candidate.Top-20));
            int right=Math.Min(1280,(int)Math.Ceiling(candidate.Right+40));
            int bottom=Math.Min(720,(int)Math.Ceiling(candidate.Bottom+20));
            if(right<=x||bottom<=y)return;
            var enlarged=CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,right-x,bottom-y),4.0);
            RectangleF exact;
            if(UniquePhysicalLabel(enlarged.Where(l=>CcmMenuOcr.Compact(l.Text)=="더보기"),
                out exact)&&SamePhysicalLabel(candidate,exact))
                lines.Add(new CcmOcrLine {Text="더 보기",Bounds=exact});
        }
        // Resolve dim New Campaign text from the open More dropdown using
        // the actual More caption as the crop anchor, not a screen position.
        // Only aliases observed in real captures are accepted, and only
        // with the neighbouring Load Saved Game row in the same panel.
        static bool IsSavedGameDropdownCaption(string text)
        {
            string t=CcmMenuOcr.Compact(text);
            // The last two exact aliases are from the actual r6k230d
            // 1280x720 HotS dropdown, not general fuzzy matching.
            return t=="저장된게임불러오기"||
                // Exact same-frame 4:3 More-row observation; still requires
                // the unique anchored row and adjacent dropdown structure.
                t=="저장된계임불러오기"||t=="저-참된게임불러오기"||
                t=="äi장된게임불러오기"||t=="xf장된게임불러오기"||
                t=="xf장된개임불러오기"||t=="*l잡된개임불러오기"||
                t=="지잡된계임불러오기"||
                // Live r6k163 1275x720 capture, Korean OCR color-mask pass:
                // exact physical Save-row aliases observed immediately under
                // the New Campaign row in the real More dropdown.
                t=="지장된개임물러오기"||t=="지잡된게임불러오기";
        }
        static bool IsMoreDropdownNeighborCaption(string text)
        {
            string t=CcmMenuOcr.Compact(text);
            // Only the immediately adjacent Watch Movie row is a valid
            // structural neighbour for the Save row. The later Last Mission
            // row is also within 35 px on compact menus and must not be used
            // as a substitute when Watch Movie OCR is missing.
            return t=="동영상보기"||t=="동훤삼보기"||t=="동명보기";
        }
        internal static bool TryNewCampaignDropdown(List<CcmOcrLine> panel,
            RectangleF more,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(panel==null||more.Width<8||more.Height<6)return false;
            var candidates=panel.Where(l=>{
                string t=CcmMenuOcr.Compact(l.Text);
                return t=="새캠페인"||t=="새'냉매인"||t=="새'경매인"||
                    t=="새램떼인"||t=="새'생떼인"||
                    // Live r6k163 1275x720 dropdown after the cyan/gold
                    // OCR pass. These aliases are paired with the observed
                    // adjacent Save row; they are never accepted alone.
                    t=="세'냉매인"||t=="세'경매인";
            }).Where(l=>l.Bounds.Width>=12&&l.Bounds.Height>=6&&
                l.Bounds.Top>more.Bottom&&l.Bounds.Top-more.Bottom<65&&
                Math.Abs(l.Bounds.Left-more.Left)<35).ToArray();
            if(candidates.Length==0)return false;
            var chosen=candidates[0].Bounds;
            if(candidates.Any(c=>{
                var overlap=RectangleF.Intersect(chosen,c.Bounds);
                return overlap.Width*overlap.Height<0.75f*Math.Min(
                    chosen.Width*chosen.Height,c.Bounds.Width*c.Bounds.Height);
            }))return false;
            RectangleF neighbor;
            if(!UniquePhysicalLabel(panel.Where(l=>{
                return IsSavedGameDropdownCaption(l.Text)&&
                    l.Bounds.Top>chosen.Bottom&&l.Bounds.Top-chosen.Bottom<35&&
                    Math.Abs(l.Bounds.Left-chosen.Left)<10;
            }),out neighbor))return false;
            bounds=chosen;
            return true;
        }
        internal static void RecoverNewCampaignDropdown(Bitmap image,List<CcmOcrLine> lines)
        {
            if(lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="새캠페인"))return;
            var more=lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="더보기").ToArray();
            if(more.Length!=1)return;
            var anchor=more[0].Bounds;
            int x=Math.Max(0,(int)Math.Floor(anchor.Left-24));
            int y=Math.Max(0,(int)Math.Floor(anchor.Bottom+11));
            int width=Math.Min(1280-x,Math.Max(184,(int)Math.Ceiling(anchor.Width*5)));
            int height=Math.Min(720-y,110);
            if(width<100||height<60)return;
            RectangleF found;
            if(TryNewCampaignDropdown(lines,anchor,out found))
                lines.Add(new CcmOcrLine{Text="새 캠페인",Bounds=found});
            else
            {
                // Re-read only this anchored dropdown on the SAME immutable
                // image. Small cyan labels need a higher scale; ordinary
                // menus keep the original fast pass. Never guess a row from
                // its old screen position or from an isolated OCR alias.
                foreach(double zoom in new[]{2.0,3.0,4.0})
                {
                    var panel=CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,width,height),zoom);
                    if(TryNewCampaignDropdown(panel,anchor,out found))
                    {lines.Add(new CcmOcrLine{Text="새 캠페인",Bounds=found});break;}
                }
            }
        }
        internal static bool TrySavedGameDropdownTarget(List<CcmOcrLine> lines,
            RectangleF more,out RectangleF target)
        {
            target=RectangleF.Empty;
            RectangleF newRow;
            if(TryNewCampaignDropdown(lines,more,out newRow))
                return UniquePhysicalLabel(lines.Where(l=>{
                    return IsSavedGameDropdownCaption(l.Text)&&l.Bounds.Top>newRow.Bottom&&
                        l.Bounds.Top-newRow.Bottom<35&&
                        Math.Abs(l.Bounds.Left-newRow.Left)<10;
                }),out target);

            // The live 230d capture showed that Windows OCR can miss or
            // fragment only the dim New Campaign caption while still
            // recovering the Save row and the immediately following
            // Watch Movie row. Do not abandon that real dropdown, but do
            // not relax it to a lone Save-looking string either: require a
            // unique row physically anchored below More plus an adjacent,
            // independently recognized dropdown neighbour.
            RectangleF saveRow,neighbor;
            if(lines==null||more.Width<8||more.Height<6||
                !UniquePhysicalLabel(lines.Where(l=>IsSavedGameDropdownCaption(l.Text)&&
                    l.Bounds.Width>=18&&l.Bounds.Height>=6&&
                    l.Bounds.Top>more.Bottom&&l.Bounds.Top-more.Bottom<90&&
                    Math.Abs(l.Bounds.Left-more.Left)<35),out saveRow)||
                !UniquePhysicalLabel(lines.Where(l=>IsMoreDropdownNeighborCaption(l.Text)&&
                    l.Bounds.Width>=18&&l.Bounds.Height>=6&&
                    l.Bounds.Top>saveRow.Bottom&&l.Bounds.Top-saveRow.Bottom<35&&
                    Math.Abs(l.Bounds.Left-saveRow.Left)<12),out neighbor))return false;
            target=saveRow;
            return true;
        }
        // Only open the official chooser. Selecting a user's original save
        // or confirming Load is a different operation and requires a
        // verified selection and separately validated live dialog.
        static bool TrySavedGameMenuTarget(Bitmap image,List<CcmOcrLine> lines,
            out RectangleF more,out RectangleF target)
        {
            List<CcmOcrLine> ignored;
            return TrySavedGameMenuTarget(image,lines,out more,out target,out ignored);
        }
        static bool TrySavedGameMenuTarget(Bitmap image,List<CcmOcrLine> lines,
            out RectangleF more,out RectangleF target,out List<CcmOcrLine> panelLines)
        {
            target=RectangleF.Empty;
            panelLines=new List<CcmOcrLine>();
            if(!UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="더보기"),
                out more))return false;
            if(TrySavedGameDropdownTarget(lines,more,out target))return true;
            int x=Math.Max(0,(int)Math.Floor(more.Left-24));
            int y=Math.Max(0,(int)Math.Floor(more.Bottom+11));
            int width=Math.Min(1280-x,Math.Max(184,(int)Math.Ceiling(more.Width*5)));
            int height=Math.Min(720-y,110);
            if(width<100||height<60)return false;
            panelLines=CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,width,height));
            return TrySavedGameDropdownTarget(panelLines,more,out target)||
                TrySpatialMoreDropdownTarget(panelLines,more,out target);
        }
        internal static bool TrySpatialMoreDropdownTarget(List<CcmOcrLine> lines,
            RectangleF more,out RectangleF target)
        {
            target=RectangleF.Empty;
            if(lines==null||more.IsEmpty)return false;
            var rows=lines.Where(line=>line.Bounds.Left>=more.Left-30&&
                line.Bounds.Left<=more.Right+85&&
                line.Bounds.Top>=more.Bottom+6&&
                line.Bounds.Top<=more.Bottom+120&&
                line.Bounds.Width>=18&&line.Bounds.Height>=4)
                .OrderBy(line=>line.Bounds.Top).ToList();
            // The Korean SC2 More menu has a stable four-row order:
            // New campaign, Load saved game, Video, Story. Some Windows OCR
            // language packs return mojibake for the small cyan labels, so
            // use the spatial pattern only when all four adjacent rows are
            // present and aligned directly under the verified More control.
            for(int start=0;start+3<rows.Count;start++)
            {
                var group=rows.Skip(start).Take(4).ToArray();
                bool aligned=group.All(line=>
                    Math.Abs(line.Bounds.Left-group[0].Bounds.Left)<=28);
                bool spacing=true;
                for(int i=1;i<4;i++)
                {
                    float gap=group[i].Bounds.Top-group[i-1].Bounds.Top;
                    if(gap<12||gap>24)spacing=false;
                }
                if(!aligned||!spacing)continue;
                var save=group[1].Bounds;
                float left=Math.Max(0,more.Left-20);
                float width=Math.Min(220,Math.Max(150,more.Width+135));
                float top=Math.Max(more.Bottom+8,save.Top-5);
                target=new RectangleF(left,top,width,Math.Max(18,save.Height+12));
                return target.Bottom<=720;
            }
            return false;
        }
        // If OCR sees rows under More, it may already be open. A failed
        // recognition is not proof that More is closed. This predicate is
        // only a veto, never a click-target source.
        internal static bool HasPossibleMoreDropdown(List<CcmOcrLine> lines,RectangleF more)
        {
            if(lines==null||more.IsEmpty)return true;
            var rows=lines.Where(l=>l.Bounds.Width>=12&&l.Bounds.Height>=6&&
                l.Bounds.Top>more.Bottom&&l.Bounds.Top-more.Bottom<95&&
                Math.Abs(l.Bounds.Left-more.Left)<35&&
                l.Bounds.Right<=Math.Min(1280,more.Left+190)).ToArray();
            return rows.Any(l=>IsSavedGameDropdownCaption(l.Text))||
                rows.Any(a=>rows.Any(b=>b.Bounds.Top>a.Bounds.Bottom&&
                    b.Bounds.Top-a.Bounds.Bottom<30&&
                    Math.Abs(a.Bounds.Left-b.Bounds.Left)<12));
        }
        internal static bool IsNewCampaignMenuLabel(string value)
        {
            string text=CcmMenuOcr.Compact(value);
            if(text=="새캠페인")return true;
            // The actual SC2 5.x More-menu font is frequently OCR'd as
            // "새 '경매인" / "새 '생떼인". Accept that narrow family only
            // when the adjacent second row independently reads as the saved-
            // game Load command and the More dropdown geometry is verified.
            return text.StartsWith("새",StringComparison.Ordinal)&&
                (text.Contains("캠페인")||text.Contains("경매인")||text.Contains("경매"));
        }
        internal static bool TryFindNewCampaignDropdownItem(List<CcmOcrLine> lines,
            out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(lines==null)return false;
            RectangleF more;
            if(!UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="더보기"),
                out more)||!HasPossibleMoreDropdown(lines,more))return false;
            var rows=lines.Where(l=>l.Bounds.Width>=12&&l.Bounds.Height>=6&&
                l.Bounds.Top>more.Bottom&&l.Bounds.Top-more.Bottom<95&&
                Math.Abs(l.Bounds.Left-more.Left)<35&&
                l.Bounds.Right<=Math.Min(1280,more.Left+190))
                .OrderBy(l=>l.Bounds.Top).ToArray();
            var newRows=rows.Where(l=>IsNewCampaignMenuLabel(l.Text)).ToArray();
            if(newRows.Length==0)
            {
                var damaged=rows.Where(l=>new[]{"새병폐인","세쟁피인","새생떼인"}.Contains(
                    System.Text.RegularExpressions.Regex.Replace(CcmMenuOcr.Compact(l.Text),"[^가-힣]",""))).ToArray();
                bool twoReadings=damaged.Select(l=>l.Text).Distinct().Count()>=2;
                bool supportingRows=rows.Any(l=>CcmMenuOcr.Compact(l.Text).Contains("동영상보기"))&&
                    rows.Any(l=>CcmMenuOcr.Compact(l.Text).Contains("지난줄거리"));
                if(twoReadings&&supportingRows)newRows=damaged;
            }
            if(!UniquePhysicalLabel(newRows,out bounds))return false;
            var targetBounds=bounds;
            // The exact next row must independently look like "저장된 게임
            // 불러오기". This prevents a nearby achievement/help item or
            // ordinary campaign description from being mistaken for New.
            bool loadRow=rows.Any(l=>l.Bounds.Top>targetBounds.Bottom&&
                l.Bounds.Top-targetBounds.Bottom<30&&
                CcmMenuOcr.Compact(l.Text).Contains("불러오기")&&
                (CcmMenuOcr.Compact(l.Text).Contains("게임")||
                 CcmMenuOcr.Compact(l.Text).Contains("개임")||
                 CcmMenuOcr.Compact(l.Text).Contains("계임")));
            if(!loadRow){bounds=RectangleF.Empty;return false;}
            return true;
        }
        static bool HasNewCampaignDropdownItem(List<CcmOcrLine> lines)
        {RectangleF ignored;return TryFindNewCampaignDropdownItem(lines,out ignored);}
        internal static bool MayToggleMore(CcmContinueNavigationResult result,
            bool possibleOpen,bool dropdown)
        {return result!=null&&!result.MoreMenuInputAttempted&&!result.SaveMenuInputAttempted&&
            !possibleOpen&&!dropdown&&!result.ProgressWarningObserved;}
        internal static bool MayReobserveSaveNavigation(CcmContinueNavigationResult result)
        {
            // Re-observation may resume completed steps, but must never repeat
            // an uncertain DOWN/UP pair or a Load request. A new frame still
            // has to prove the dialog, exact owned save and selected row.
            return result!=null&&!result.ContinueClicked&&!result.ProgressWarningObserved&&
                !result.SaveLoadInputAttempted&&!result.SaveLoadInputDispatched&&
                (!result.MoreMenuInputAttempted||result.MoreMenuInputDispatched)&&
                (!result.SaveMenuInputAttempted||result.SaveMenuInputDispatched)&&
                (!result.SaveRowInputAttempted||result.SaveRowInputDispatched);
        }
        static List<CcmOcrLine> ReadSaveChooserLines(Bitmap image)
        {
            var lines=CcmMenuOcr.Read(image);
            // The chooser uses small cyan text. Whole-window OCR loses the
            // filename suffix, date digits and the Korean header glyphs. Add
            // two bounded 3x read-only panels for the title and row table;
            // their coordinates are mapped back to the same 1280x720 space.
            foreach(var area in new[]{new Rectangle(520,90,300,90),
                new Rectangle(400,180,440,430)})
            {
                foreach(var line in CcmMenuOcr.ReadPanel(image,area,3.0))
                    lines.Add(line);
            }
            return lines;
        }
        // A previous Hangar request may have opened the native Save chooser
        // before user activity safely stopped the request. Detect that exact
        // chooser passively on the pinned SC2 HWND so a retry does not toggle
        // More/Load again or mistake the modal for a campaign menu. This is a
        // read-only resume witness; OpenSavedGameMenuAsync still requires a
        // fresh foreground frame before any row or Load input.
        internal static CcmContinueNavigationResult TryResumeExistingSaveChooser(
            string gameRoot,CcmGameSession pinned,string slot,CcmSaveRecord selectedSave,
            string[] campaignMapPaths,Action verifyBeforeAction,out string diagnostic)
        {
            diagnostic="resume-not-applicable";
            if(pinned==null||selectedSave==null||String.IsNullOrWhiteSpace(slot)||
                !SaveRecordMatchesCampaign(selectedSave,slot,campaignMapPaths))
                return null;
            if(verifyBeforeAction!=null)verifyBeforeAction();
            VerifySelectedSaveSource(selectedSave);
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            if(hwnd==IntPtr.Zero)
            {diagnostic="pinned-game-window-not-found";return null;}
            RequireLaunchSession(gameRoot,pinned,hwnd);
            RectangleF firstHeading=RectangleF.Empty,firstRow=RectangleF.Empty,
                firstLoad=RectangleF.Empty;
            bool passiveReady=false;
            string lastDiagnostic="no-readonly-frame";
            for(int sample=0;sample<2;sample++)
            {
                using(var image=CaptureReadOnlyWindowScaled(hwnd,2560))
                {
                    if(image==null)
                    {diagnostic="readonly-game-window-capture-unavailable";return null;}
                    var lines=ReadSaveChooserLines(image);
                    string identityDiagnostic,rowDiagnostic;
                    bool chooser=TryReadOpenSaveChooserForFamily(lines,null,slot,
                        selectedSave,out identityDiagnostic);
                    RectangleF heading,load,cancel,row;
                    bool controls=TryObserveSaveChooserControls(lines,out heading,
                        out load,out cancel);
                    bool rowMatched=TrySavedGameRowTarget(lines,selectedSave,out row,
                        out rowDiagnostic);
                    if(!chooser||!controls||!rowMatched)
                    {
                        diagnostic="open-save-chooser-not-uniquely-matched;"+
                            identityDiagnostic+";"+rowDiagnostic;
                        return null;
                    }
                    if(sample>0&&(!SamePhysicalLabel(firstHeading,heading)||
                        !SamePhysicalLabel(firstRow,row)||
                        !SamePhysicalLabel(firstLoad,load)))
                    {
                        diagnostic="readonly-save-chooser-geometry-not-stable";
                        return null;
                    }
                    string selectionDiagnostic,loadDiagnostic;
                    bool selected=IsSaveChooserRowSelected(image,row,
                        out selectionDiagnostic);
                    bool loadEnabled=IsSaveChooserLoadEnabled(image,load,
                        out loadDiagnostic);
                    passiveReady=selected&&loadEnabled;
                    lastDiagnostic="sample="+(sample+1)+";"+identityDiagnostic+
                        ";row="+rowDiagnostic+";selected="+selected+
                        ";selection="+selectionDiagnostic+";loadEnabled="+
                        loadEnabled+";load="+loadDiagnostic+
                        ";inputEligible=false";
                    if(sample==0)
                    {
                        firstHeading=heading;firstRow=row;firstLoad=load;
                    }
                    else if(passiveReady)
                    {
                        string evidence=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            "case20-savechooser-resume-readonly-"+
                            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+".png");
                        image.Save(evidence,System.Drawing.Imaging.ImageFormat.Png);
                        TraceMenuInput("save-chooser-resume-readonly-evidence",hwnd,
                            "file="+Path.GetFileName(evidence)+";"+lastDiagnostic);
                    }
                }
                if(sample==0)Thread.Sleep(250);
            }
            if(verifyBeforeAction!=null)verifyBeforeAction();
            RequireLaunchSession(gameRoot,pinned,hwnd);
            VerifySelectedSaveSource(selectedSave);
            var result=CreateSaveChooserResumeResult(slot,pinned,hwnd,selectedSave);
            if(result==null)
            {diagnostic="resume-request-witness-invalid";return null;}
            result.LastObservedState=passiveReady?"SAVE_CHOOSER_RESUME_READY_READONLY":
                "SAVE_CHOOSER_RESUME_DETECTED_READONLY";
            diagnostic=lastDiagnostic;
            TraceMenuInput("save-chooser-resume-detected",hwnd,
                "family="+slot+";save="+Path.GetFileName(selectedSave.source)+
                ";shaPrefix="+selectedSave.sha256.Substring(0,12)+";"+diagnostic);
            return result;
        }
        internal static async Task<CcmContinueNavigationResult> OpenSavedGameMenuAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,
            Action verifyBeforeAction,CcmSaveRecord selectedSave=null,
            string[] campaignMapPaths=null)
        {
            bool menuOnly=selectedSave==null;
            if(pinned==null||result==null||!result.ReachedContinue||
                result.ContinueClicked||result.SaveMenuInputAttempted||
                result.MoreMenuInputAttempted||(!menuOnly&&(
                String.IsNullOrWhiteSpace(selectedSave.source)||
                String.IsNullOrWhiteSpace(selectedSave.sha256)||
                String.IsNullOrWhiteSpace(selectedSave.map)||
                !SaveRecordMatchesCampaign(selectedSave,result.Family,campaignMapPaths))))
                throw new IOException("저장 목록을 열기 위한 캠페인 화면을 확인하지 못했습니다.");
            result.RequestedSaveRecord=selectedSave;
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            TraceMenuInput("save-menu-entry",hwnd,"family="+result.Family+
                ";menuOnly="+menuOnly+";map="+(selectedSave==null?"":selectedSave.map)+";shaPrefix="+
                (selectedSave==null?"":selectedSave.sha256.Substring(0,Math.Min(12,selectedSave.sha256.Length))));
            long lastPassiveObservationUtcTicks=0;
            bool passiveEvidenceSaved=false;
            Action observeSaveChooserWhileWaiting=()=>{
                long now=DateTime.UtcNow.Ticks;
                if(now-lastPassiveObservationUtcTicks<TimeSpan.FromSeconds(5).Ticks)return;
                lastPassiveObservationUtcTicks=now;
                try
                {
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    using(var image=CaptureReadOnlyWindowScaled(hwnd,2560))
                    {
                        if(image==null)return;
                        var lines=ReadSaveChooserLines(image);
                        string identityDiagnostic,rowDiagnostic;
                        bool chooser=menuOnly?
                            TryReadSaveChooserMenuOnly(lines,out identityDiagnostic):
                            TryReadOpenSaveChooserForFamily(lines,null,
                                result.Family,selectedSave,out identityDiagnostic);
                        RectangleF heading,load,cancel,row=RectangleF.Empty;
                        bool controls=TryObserveSaveChooserControls(lines,out heading,
                            out load,out cancel);
                        bool rowMatched=menuOnly;
                        if(menuOnly)rowDiagnostic="menu-only-no-row-selection";
                        else rowMatched=TrySavedGameRowTarget(lines,selectedSave,
                            out row,out rowDiagnostic);
                        bool selected=false,loadEnabled=false;
                        string selectionDiagnostic="not-evaluated",
                            loadDiagnostic="not-evaluated";
                        if(chooser&&controls&&rowMatched)
                        {
                            result.SaveChooserDialogObserved=true;
                            if(!menuOnly)
                            {
                                selected=IsSaveChooserRowSelected(image,row,
                                    out selectionDiagnostic);
                                loadEnabled=IsSaveChooserLoadEnabled(image,load,
                                    out loadDiagnostic);
                            }
                            else
                            {
                                selectionDiagnostic="menu-only-no-row-selection";
                                loadDiagnostic="menu-only-load-input-forbidden";
                            }
                            if(selected&&loadEnabled&&!passiveEvidenceSaved)
                            {
                                string evidence=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                    "case20-savechooser-wait-readonly-"+
                                    DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+".png");
                                image.Save(evidence,System.Drawing.Imaging.ImageFormat.Png);
                                passiveEvidenceSaved=true;
                                TraceMenuInput("save-chooser-wait-readonly-evidence",hwnd,
                                    "file="+Path.GetFileName(evidence)+";inputEligible=false");
                            }
                        }
                        TraceMenuInput("save-chooser-readonly-while-waiting",hwnd,
                            "inputEligible=false;chooser="+chooser+";identity="+
                            identityDiagnostic+";rowMatched="+rowMatched+";row="+
                            rowDiagnostic+";selected="+selected+";selection="+
                            selectionDiagnostic+";loadEnabled="+loadEnabled+
                            ";load="+loadDiagnostic);
                    }
                }
                catch(Exception error)
                {TraceMenuInput("save-chooser-readonly-observation-error",hwnd,
                    error.GetType().Name+":"+error.Message+";inputEligible=false");}
            };
            for(int observationRecovery=0;;observationRecovery++)
            {
            if(observationRecovery>0)await Task.Delay(350);
            try
            {
                await WaitForPinnedGameForegroundAndIdleAsync(gameRoot,pinned,hwnd,
                    "save-navigation",observeSaveChooserWhileWaiting,
                    SaveNavigationIdleWaitTimeoutMilliseconds);
                bool possibleOpen=false;
                bool chooserAlreadyOpen=false;
                for(int attempt=0;attempt<8;attempt++)
                {
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    var stamp=ObserveCurrentForeground(hwnd);
                    RectangleF more,target;
                    bool dropdown;
                    var frameClock=Stopwatch.StartNew();
                    using(var image=CaptureScaled(hwnd,2560,stamp))
                    {
                        if(image==null)throw new IOException("저장 목록 버튼 화면 캡처 실패.");
                        TraceMenuInput("save-menu-frame-captured",hwnd,
                            "attempt="+(attempt+1)+";elapsedMs="+
                            frameClock.ElapsedMilliseconds+";size="+image.Width+"x"+image.Height+
                            ";stampCurrent="+stamp.Current());
                        var semanticClock=Stopwatch.StartNew();
                        List<CcmOcrLine> classified;
                        var state=ReadSemanticScreen(image,out classified);
                        TraceMenuInput("save-menu-semantic-ocr-complete",hwnd,
                            "attempt="+(attempt+1)+";elapsedMs="+
                            semanticClock.ElapsedMilliseconds+";state="+state+
                            ";lines="+classified.Count+";stampCurrent="+stamp.Current());
                        if(state==CcmMenuScreen.BattleNetLogin)
                        {
                            result.LastObservedState="BATTLE_NET_LOGIN";
                            result.FailureReason="공식 Battle.net 로그인이 필요해 저장 목록을 열지 않았습니다.";
                            TraceMenuInput("save-menu-login-required",hwnd,
                                "official-login-surface=verified;inputSent=false;saveChooserNotOpened=true");
                            return result;
                        }
                        TraceMenuInput("save-menu-observed-state",hwnd,
                            "state="+state+";familyState="+FamilyState(state)+
                            ";expected="+Expected(result.Family)+";family="+result.Family+
                            ";continue="+HasContinueOcr(classified)+
                            ";familyCompanion="+HasFamilyCompanionOcr(classified)+
                            ";ocr="+String.Join("|",classified.Where(l=>
                                CcmMenuOcr.Compact(l.Text)=="더보기"||
                                CcmMenuOcr.Compact(l.Text)=="계속"||
                                CcmMenuOcr.Compact(l.Text).Contains("자유의날개")||
                                CcmMenuOcr.Compact(l.Text).Contains("군단의심장")||
                                CcmMenuOcr.Compact(l.Text).Contains("공허의유산")||
                                CcmMenuOcr.Compact(l.Text).Contains("노바비밀작전"))
                                .Select(l=>CcmMenuOcr.Compact(l.Text)+"@"+
                                    l.Bounds.Left+","+l.Bounds.Top).ToArray()));
                        if(IsProgressWarning(classified))
                        {
                            result.ProgressWarningObserved=true;
                            result.LastObservedState="PROGRESS_WARNING";
                            result.FailureReason="진행 변경 경고를 승인하지 않았습니다.";
                            return result;
                        }
                        bool familyScreen=FamilyState(state)==Expected(result.Family);
                        List<CcmOcrLine> chooserLines=null;
                        if(!familyScreen)
                        {
                            var chooserClock=Stopwatch.StartNew();
                            chooserLines=ReadSaveChooserLines(image);
                            TraceMenuInput("save-menu-chooser-ocr-complete",hwnd,
                                "attempt="+(attempt+1)+";elapsedMs="+
                                chooserClock.ElapsedMilliseconds+";lines="+chooserLines.Count+
                                ";stampCurrent="+stamp.Current());
                        }
                        RectangleF chooserHeading,chooserLoad,chooserCancel;
                        if(chooserLines!=null&&TryObserveSaveChooserControls(chooserLines,out chooserHeading,
                            out chooserLoad,out chooserCancel))
                        {
                            // The game may already be left on the verified Save
                            // chooser from a previous observation/build. Reuse
                            // that exact dialog; never toggle More or click a
                            // guessed row merely to recreate the same screen.
                            string chooserIdentityDiagnostic;
                            bool chooserIdentity=menuOnly?
                                TryReadSaveChooserMenuOnly(chooserLines,out chooserIdentityDiagnostic):
                                TryReadOpenSaveChooserForFamily(image,result.Family,
                                    selectedSave,out chooserIdentityDiagnostic);
                            if(!chooserIdentity)
                                throw new IOException("이미 열린 저장 창에서 선택한 저장 파일의 계열·행을 확인하지 못했습니다. "+
                                    chooserIdentityDiagnostic);
                            chooserAlreadyOpen=true;dropdown=true;
                            more=RectangleF.Empty;target=RectangleF.Empty;
                            if(menuOnly)
                            {
                                result.SaveChooserDialogObserved=true;
                                result.LastObservedState="SAVE_CHOOSER_OBSERVED_WAITING_FOR_USER";
                                TraceMenuInput("save-chooser-observed-menu-only",hwnd,
                                    "family="+result.Family+";rowSelection=false;loadInput=false");
                                return result;
                            }
                        }
                        else
                        {
                            if(!familyScreen)
                                throw new IOException("저장 목록을 열기 전 캠페인 화면이 바뀌었습니다.");
                            var lines=classified;
                            if(!lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="더보기"))
                            {
                                var lowerPanelClock=Stopwatch.StartNew();
                                MergeOcrLines(lines,CcmMenuOcr.ReadPanel(image,
                                    new Rectangle(0,300,760,420),2.0));
                                TraceMenuInput("save-menu-lower-panel-ocr-complete",hwnd,
                                    "attempt="+(attempt+1)+";elapsedMs="+
                                    lowerPanelClock.ElapsedMilliseconds+";lines="+lines.Count+
                                    ";more="+lines.Any(l=>CcmMenuOcr.Compact(l.Text)=="더보기")+
                                    ";stampCurrent="+stamp.Current());
                            }
                            if(IsProgressWarning(lines))
                            {
                                result.ProgressWarningObserved=true;
                                result.LastObservedState="PROGRESS_WARNING";
                                result.FailureReason="진행 변경 경고를 승인하지 않았습니다.";
                                return result;
                            }
                            if(HasBlockingMenuDialog(lines))
                                throw new IOException("다른 안내 또는 경고창이 열려 있어 입력하지 않았습니다.");
                            List<CcmOcrLine> panelLines;
                            var targetClock=Stopwatch.StartNew();
                            dropdown=TrySavedGameMenuTarget(image,lines,out more,out target,out panelLines);
                            TraceMenuInput("save-menu-target-analysis-complete",hwnd,
                                "attempt="+(attempt+1)+";elapsedMs="+
                                targetClock.ElapsedMilliseconds+";dropdown="+dropdown+
                                ";panelLines="+panelLines.Count+";stampCurrent="+stamp.Current());
                            possibleOpen|=dropdown||!more.IsEmpty&&HasPossibleMoreDropdown(lines,more);
                            TraceMenuInput("save-menu-more-targets",hwnd,
                                "dropdown="+dropdown+";possibleOpen="+possibleOpen+
                                ";more="+more+";target="+target+
                                ";ocr="+String.Join("|",lines.Where(l=>{
                                    string value=CcmMenuOcr.Compact(l.Text);
                                    return value.Contains("저장")||value.Contains("불러오기")||
                                        value.Contains("새캠페인")||value.Contains("더보기");
                                }).Select(l=>CcmMenuOcr.Compact(l.Text)+"@"+
                                    l.Bounds.Left+","+l.Bounds.Top).ToArray())+
                                ";panelOcr="+String.Join("|",panelLines.Select(l=>
                                    CcmMenuOcr.Compact(l.Text)+"@"+l.Bounds.Left+","+l.Bounds.Top).ToArray()));
                        }
                    }
                    try{stamp.Require();}
                    catch(Exception error)
                    {
                        TraceMenuInput("save-menu-frame-invalid-after-ocr",hwnd,
                            "attempt="+(attempt+1)+";elapsedMs="+
                            frameClock.ElapsedMilliseconds+";error="+
                            error.GetType().Name+":"+error.Message+
                            ";inputDispatched=false");
                        throw;
                    }
                    if(!chooserAlreadyOpen&&more.IsEmpty)
                        throw new IOException("더 보기 버튼을 한 곳에서 확인하지 못했습니다.");
                    // A partial dropdown or previously dispatched More
                    // permits additional observations, never a second toggle.
                    if(!chooserAlreadyOpen&&!dropdown&&!MayToggleMore(result,possibleOpen,dropdown))
                    {await Task.Delay(350);continue;}
                    // A fresh frame must contain the same More and, when
                    // opened, the same two neighbouring dropdown labels.
                    LiveFrameStamp freshStamp=null;
                    RectangleF freshMore=RectangleF.Empty,freshTarget=RectangleF.Empty;
                    bool freshDropdown=chooserAlreadyOpen;
                    if(!chooserAlreadyOpen)
                    {
                        await Task.Delay(140);
                        freshStamp=ObserveCurrentForeground(hwnd);
                        using(var image=CaptureScaled(hwnd,2560,freshStamp))
                        {
                            if(image==null)throw new IOException("저장 메뉴 재확인 실패.");
                            List<CcmOcrLine> classified;
                            var state=ReadSemanticScreen(image,out classified);
                            if(IsProgressWarning(classified))
                            {
                                result.ProgressWarningObserved=true;
                                result.LastObservedState="PROGRESS_WARNING";
                                result.FailureReason="진행 변경 경고를 승인하지 않았습니다.";
                                return result;
                            }
                            if(FamilyState(state)!=Expected(result.Family))
                            {
                                TraceMenuInput("save-menu-recheck-family-mismatch",hwnd,
                                    "state="+state+";familyState="+FamilyState(state)+
                                    ";expected="+Expected(result.Family)+";family="+result.Family);
                                throw new IOException("저장 메뉴 확인 중 캠페인 화면이 바뀌었습니다. state="+state);
                            }
                            var lines=ReadResponsiveMenuLines(image,true);
                            if(IsProgressWarning(lines))
                            {
                                result.ProgressWarningObserved=true;
                                result.LastObservedState="PROGRESS_WARNING";
                                result.FailureReason="진행 변경 경고를 승인하지 않았습니다.";
                                return result;
                            }
                            if(HasBlockingMenuDialog(lines))
                                throw new IOException("안내 또는 경고창을 확인했습니다. 입력하지 않았습니다.");
                            List<CcmOcrLine> freshPanelLines;
                            freshDropdown=TrySavedGameMenuTarget(image,lines,out freshMore,out freshTarget,
                                out freshPanelLines);
                            possibleOpen|=freshDropdown||!freshMore.IsEmpty&&HasPossibleMoreDropdown(lines,freshMore);
                            TraceMenuInput("save-menu-more-recheck",hwnd,
                                "dropdown="+freshDropdown+";possibleOpen="+possibleOpen+
                                ";more="+freshMore+";target="+freshTarget+
                                ";sameMore="+SamePhysicalLabel(more,freshMore)+
                                ";ocr="+String.Join("|",lines.Where(l=>{
                                    string value=CcmMenuOcr.Compact(l.Text);
                                    return value.Contains("저장")||value.Contains("불러오기")||
                                        value.Contains("새캠페인")||value.Contains("더보기");
                                }).Select(l=>CcmMenuOcr.Compact(l.Text)+"@"+
                                    l.Bounds.Left+","+l.Bounds.Top).ToArray())+
                                ";panelOcr="+String.Join("|",freshPanelLines.Select(l=>
                                    CcmMenuOcr.Compact(l.Text)+"@"+l.Bounds.Left+","+l.Bounds.Top).ToArray()));
                        }
                    }
                    stamp.Require();if(freshStamp!=null)freshStamp.Require();
                    if(!chooserAlreadyOpen&&(dropdown!=freshDropdown||!SamePhysicalLabel(more,freshMore)||
                        dropdown&&!SamePhysicalLabel(target,freshTarget)))
                    {await Task.Delay(350);continue;}
                    if(!chooserAlreadyOpen&&!freshDropdown&&!MayToggleMore(result,possibleOpen,freshDropdown))
                    {
                        TraceMenuInput("save-menu-more-retry",hwnd,
                            "dropdown="+dropdown+";freshDropdown="+freshDropdown+
                            ";possibleOpen="+possibleOpen+";more="+more+
                            ";freshMore="+freshMore+";target="+target+
                            ";freshTarget="+freshTarget);
                        await Task.Delay(350);continue;
                    }
                    RectangleF hit=chooserAlreadyOpen?RectangleF.Empty:
                        dropdown?freshTarget:freshMore;
                    Action check=()=>{
                        if(verifyBeforeAction!=null)verifyBeforeAction();
                        RequireLaunchSession(gameRoot,pinned,hwnd);
                        if(freshStamp!=null)freshStamp.Require();
                    };
                    Action click=()=>SendClick(hwnd,(int)Math.Round(hit.Left+hit.Width/2),
                        (int)Math.Round(hit.Top+hit.Height/2),freshStamp);
                    if(dropdown)
                    {
                        if(!chooserAlreadyOpen&&!result.SaveMenuInputDispatched)
                        {
                            TraceMenuInput("save-menu-load-row-dispatch",hwnd,
                                "attempted="+result.SaveMenuInputAttempted+";target="+
                                hit.Left+","+hit.Top+","+hit.Width+","+hit.Height);
                            DispatchOneShotForCase20(ref result.SaveMenuInputAttempted,check,click);
                            result.SaveMenuInputDispatched=true;
                            TraceMenuInput("save-menu-load-row-dispatched",hwnd,
                                "more="+result.MoreMenuInputDispatched+";saveMenu=true");
                            result.LastObservedState="SAVE_CHOOSER_REQUEST_DISPATCHED";
                        }
                        else
                        {
                            TraceMenuInput("save-chooser-reused",hwnd,
                                "family="+result.Family+";no-menu-toggle=true");
                            result.LastObservedState="SAVE_CHOOSER_REUSED";
                        }
                        // Request acceptance is not evidence that the chooser
                        // opened. Observe without moving focus or selecting a
                        // row; there is no trusted live save-row identity yet.
                        RectangleF first=RectangleF.Empty,firstRow=RectangleF.Empty,
                            firstLoad=RectangleF.Empty;
                        string lastChooserDiagnostic="no-frame";
                        int saveChooserScrollAttempts=0;
                        var wait=Stopwatch.StartNew();
                        while(wait.Elapsed.TotalSeconds<90)
                        {
                            RequireLaunchSession(gameRoot,pinned,hwnd);
                            if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                            {
                                first=firstRow=firstLoad=RectangleF.Empty;
                                await WaitWithoutObservationBudgetAsync(wait,()=>
                                    WaitForPinnedGameForegroundAndIdleAsync(gameRoot,pinned,hwnd,
                                        "save-chooser",observeSaveChooserWhileWaiting,
                                        SaveNavigationIdleWaitTimeoutMilliseconds));
                                continue;
                            }
                            LiveFrameStamp observed=null;
                            try{observed=ObserveCurrentForeground(hwnd);}
                            catch(ObservationInvalidatedException){}
                            if(observed==null)
                            {first=firstRow=firstLoad=RectangleF.Empty;await Task.Delay(350);continue;}
                            RectangleF heading=RectangleF.Empty,row=RectangleF.Empty,
                                loadTarget=RectangleF.Empty,cancelTarget=RectangleF.Empty;
                            using(var image=CaptureScaled(hwnd,2560,observed))
                            {
                                if(image!=null)
                                {
                                    var lines=ReadSaveChooserLines(image);
                                    // Preserve a bounded, local diagnostic of the
                                    // actual chooser OCR. The UI truncates long save
                                    // names visually, and the filename/date columns
                                    // are read independently; without these lines a
                                    // rejected row cannot be distinguished from a
                                    // rejected dialog or a timestamp mismatch.
                                    lastChooserDiagnostic=String.Join(" || ",lines
                                        .Where(l=>l.Bounds.Top>=65&&l.Bounds.Bottom<710&&
                                            l.Bounds.Left>=380&&l.Bounds.Right<=1120)
                                        .OrderBy(l=>l.Bounds.Top).Take(48).Select(l=>
                                            "["+l.Bounds.Left.ToString("0.0")+","+
                                            l.Bounds.Top.ToString("0.0")+","+
                                            l.Bounds.Width.ToString("0.0")+","+
                                            l.Bounds.Height.ToString("0.0")+"]"+
                                            (l.Text??"").Replace("\t"," ").Replace("\r"," ").Replace("\n"," ")));
                                    if(IsProgressWarning(lines))
                                    {
                                        result.ProgressWarningObserved=true;
                                        result.LastObservedState="PROGRESS_WARNING";
                                        result.FailureReason="진행 변경 경고를 승인하지 않았습니다.";
                                        return result;
                                    }
                                    string rowMatchDiagnostic="chooser-controls-not-observed";
                                    if(TryObserveSaveChooserControls(lines,out heading,
                                        out loadTarget,out cancelTarget))
                                    {
                                        if(menuOnly)
                                        {
                                            string menuOnlyDiagnostic;
                                            if(TryReadSaveChooserMenuOnly(lines,
                                                out menuOnlyDiagnostic))
                                            {
                                                result.SaveChooserDialogObserved=true;
                                                result.LastObservedState="SAVE_CHOOSER_OBSERVED_WAITING_FOR_USER";
                                                string evidence=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                                    "case20-savechooser-menu-only-"+
                                                    DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+".png");
                                                image.Save(evidence,System.Drawing.Imaging.ImageFormat.Png);
                                                TraceMenuInput("save-chooser-observed-menu-only",hwnd,
                                                    "family="+result.Family+";evidence="+Path.GetFileName(evidence)+
                                                    ";rowSelection=false;loadInput=false;identity="+menuOnlyDiagnostic);
                                                return result;
                                            }
                                            lastChooserDiagnostic="menu-only-identity="+menuOnlyDiagnostic;
                                            first=firstRow=firstLoad=RectangleF.Empty;
                                            await Task.Delay(350);
                                            continue;
                                        }
                                        bool rowMatched=TryDispatchableSavedGameRowTarget(lines,selectedSave,
                                            out row,out rowMatchDiagnostic);
                                        if(!rowMatched)TraceMenuInput("save-row-identity-rejected",
                                            hwnd,rowMatchDiagnostic);
                                        // The native SC2 chooser opens at the newest
                                        // saves. A validated Hangar save can be below
                                        // that first viewport. Scroll only when the
                                        // independently read date column proves every
                                        // visible row is newer than the selected save;
                                        // never scroll on an OCR/identity ambiguity.
                                        string viewportDiagnostic;
                                        if(!rowMatched&&saveChooserScrollAttempts<3&&
                                            SaveChooserTargetBelowVisibleRows(lines,selectedSave,
                                                out viewportDiagnostic))
                                        {
                                            observed.Require();
                                            VerifySelectedSaveSource(selectedSave);
                                            TraceMenuInput("save-chooser-scroll-down",hwnd,
                                                "attempt="+(saveChooserScrollAttempts+1)+";"+
                                                viewportDiagnostic);
                                            SendMouseWheel(hwnd,610,450,observed,-240);
                                            saveChooserScrollAttempts++;
                                            first=firstRow=firstLoad=RectangleF.Empty;
                                            await Task.Delay(350);
                                            continue;
                                        }
                                    }
                                    lastChooserDiagnostic="dialog="+!heading.IsEmpty+
                                        ";row="+!row.IsEmpty+";load="+!loadTarget.IsEmpty+
                                        ";rowMatch="+rowMatchDiagnostic+";ocr="+lastChooserDiagnostic;
                                }
                            }
                            if(!observed.Current())heading=row=loadTarget=RectangleF.Empty;
                            if(!heading.IsEmpty&&!row.IsEmpty&&!loadTarget.IsEmpty&&
                                !first.IsEmpty&&!firstRow.IsEmpty&&!firstLoad.IsEmpty&&
                                SamePhysicalLabel(first,heading)&&
                                SamePhysicalLabel(firstRow,row)&&
                                SamePhysicalLabel(firstLoad,loadTarget))
                            {
                                result.SaveChooserDialogObserved=true;
                                TraceMenuInput("save-chooser-observed",hwnd,
                                    "heading="+heading.Left+","+heading.Top+
                                    ";row="+row.Left+","+row.Top+
                                    ";load="+loadTarget.Left+","+loadTarget.Top);
                                using(var sourcePin=PinVerifiedSelectedSaveSource(selectedSave))
                                {
                                // Re-read the complete chooser immediately before
                                // selecting the uniquely matched filename/date row.
                                var selectStamp=ObserveCurrentForeground(hwnd);
                                RectangleF selectHeading,selectRow,selectLoad,selectCancel;
                                using(var image=CaptureScaled(hwnd,2560,selectStamp))
                                {
                                    if(image==null)throw new IOException("저장 행 선택 직전 화면을 읽지 못했습니다.");
                                    var lines=ReadSaveChooserLines(image);
                                    if(IsProgressWarning(lines))
                                    {result.ProgressWarningObserved=true;return result;}
                                    string selectRowDiagnostic;
                                    bool selectRowMatched=TryDispatchableSavedGameRowTarget(lines,
                                        selectedSave,out selectRow,out selectRowDiagnostic);
                                    TraceMenuInput("save-row-selection-recheck",hwnd,
                                        "matched="+selectRowMatched+";"+selectRowDiagnostic);
                                    if(!TryObserveSaveChooserControls(lines,out selectHeading,
                                        out selectLoad,out selectCancel)||
                                        !selectRowMatched||
                                        !SamePhysicalLabel(heading,selectHeading)||
                                        !SamePhysicalLabel(row,selectRow)||
                                        !SamePhysicalLabel(loadTarget,selectLoad))
                                        throw new IOException("저장 파일명·수정 시각·불러오기 버튼이 선택 직전에 달라져 입력하지 않았습니다.");
                                }
                                selectStamp.Require();
                                if(!result.SaveRowInputDispatched)
                                {
                                    TraceMenuInput("save-row-dispatch",hwnd,
                                        "row="+selectRow.Left+","+selectRow.Top+
                                        ";shaPrefix="+selectedSave.sha256.Substring(0,Math.Min(12,selectedSave.sha256.Length)));
                                    DispatchOneShotForCase20(ref result.SaveRowInputAttempted,()=>{
                                        if(verifyBeforeAction!=null)verifyBeforeAction();
                                        RequireLaunchSession(gameRoot,pinned,hwnd);
                                        sourcePin.Require();selectStamp.Require();
                                    },()=>SendClick(hwnd,(int)Math.Round(selectRow.Left+selectRow.Width/2),
                                        (int)Math.Round(selectRow.Top+selectRow.Height/2),selectStamp,false,()=>{
                                            if(verifyBeforeAction!=null)verifyBeforeAction();
                                            RequireLaunchSession(gameRoot,pinned,hwnd);sourcePin.Require();
                                            RequireFreshSaveChooserPress(hwnd,selectStamp,selectedSave,
                                                selectHeading,selectRow,selectLoad,false);
                                        }));
                                    result.SaveRowInputDispatched=true;
                                    TraceMenuInput("save-row-dispatched",hwnd,"awaiting-selection-highlight");
                                    result.LastObservedState="SAVE_ROW_SELECTION_DISPATCHED";
                                }
                                else TraceMenuInput("save-row-reobserve",hwnd,
                                    "prior-dispatch=true;no-repeat=true;identity-reverified=true");
                                }

                                // A single click is not proof of selection. Require
                                // two stable frames with the exact row visibly
                                // highlighted before enabling the Load action.
                                RectangleF selectedFirst=RectangleF.Empty;
                                bool selected=false;
                                int selectionDiagnosticCount=0;
                                var selectedWait=Stopwatch.StartNew();
                                while(selectedWait.Elapsed.TotalSeconds<90)
                                {
                                    RequireLaunchSession(gameRoot,pinned,hwnd);
                                    if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                                    {
                                        selectedFirst=RectangleF.Empty;
                                        await WaitWithoutObservationBudgetAsync(selectedWait,()=>
                                            WaitForPinnedGameForegroundAndIdleAsync(gameRoot,pinned,hwnd,
                                                "save-selection",observeSaveChooserWhileWaiting,
                                                SaveNavigationIdleWaitTimeoutMilliseconds));
                                        continue;
                                    }
                                    var selectedStamp=ObserveCurrentForeground(hwnd);
                                    RectangleF sh=RectangleF.Empty,sr=RectangleF.Empty,
                                        sl=RectangleF.Empty,sc=RectangleF.Empty;bool highlighted=false;
                                    string selectionDiagnostic="no-frame";
                                    using(var image=CaptureScaled(hwnd,2560,selectedStamp))
                                    {
                                        if(image!=null)
                                        {
                                            var lines=ReadSaveChooserLines(image);
                                            if(IsProgressWarning(lines))
                                            {result.ProgressWarningObserved=true;result.LastObservedState="PROGRESS_WARNING";return result;}
                                            if(TryObserveSaveChooserControls(lines,out sh,out sl,out sc)&&
                                                TryDispatchableSavedGameRowTarget(lines,selectedSave,out sr,out selectionDiagnostic)&&
                                                SamePhysicalLabel(heading,sh)&&SamePhysicalLabel(row,sr)&&
                                                SamePhysicalLabel(loadTarget,sl))
                                            {
                                                string rowDiagnostic,loadDiagnostic;
                                                bool rowHighlight=IsSaveChooserRowSelected(image,sr,
                                                    out rowDiagnostic);
                                                bool loadEnabled=IsSaveChooserLoadEnabled(image,sl,
                                                    out loadDiagnostic);
                                                highlighted=rowHighlight&&loadEnabled;
                                                selectionDiagnostic="row["+rowDiagnostic+"];load["+
                                                    loadDiagnostic+"]";
                                            }
                                        }
                                    }
                                    if(!selectedStamp.Current()||!highlighted)
                                    {
                                        if(!highlighted&&selectionDiagnosticCount++<3)
                                            TraceMenuInput("save-row-selection-probe",hwnd,
                                                "row="+sr.Left+","+sr.Top+","+sr.Width+","+
                                                sr.Height+";"+selectionDiagnostic);
                                        selectedFirst=RectangleF.Empty;await Task.Delay(300);continue;
                                    }
                                    if(!selectedFirst.IsEmpty&&SamePhysicalLabel(selectedFirst,sr))
                                    {selected=true;break;}
                                    selectedFirst=sr;await Task.Delay(300);
                                }
                                if(!selected)
                                {
                                    result.LastObservedState="SAVE_ROW_SELECTION_UNVERIFIED";
                                    result.FailureReason="저장 행 클릭 후 선택 강조 표시를 두 번 확인하지 못했습니다. 불러오기 입력은 보내지 않았습니다.";
                                    return result;
                                }
                                result.SaveRowSelectedObserved=true;
                                TraceMenuInput("save-row-selected",hwnd,"two-stable-highlight-frames=true");
                                long requestTicks;
                                using(var sourcePin=PinVerifiedSelectedSaveSource(selectedSave))
                                {

                                // Final independent frame: same dialog, same row,
                                // selected highlight and one unique Load button.
                                var loadStamp=ObserveCurrentForeground(hwnd);
                                RectangleF finalLoad;
                                using(var image=CaptureScaled(hwnd,2560,loadStamp))
                                {
                                    if(image==null)throw new IOException("불러오기 최종 확인 화면을 읽지 못했습니다.");
                                    var lines=ReadSaveChooserLines(image);
                                    if(IsProgressWarning(lines))
                                    {result.ProgressWarningObserved=true;return result;}
                                    string finalDiagnostic;
                                    if(!TryVerifySelectedSaveChooserFrame(lines,image,selectedSave,
                                        heading,row,loadTarget,out finalLoad,out finalDiagnostic))
                                    {
                                        TraceMenuInput("save-row-final-selection-probe",hwnd,
                                            finalDiagnostic);
                                        throw new IOException("선택한 저장의 파일명·날짜·시간·선택 상태를 최종 확인하지 못했습니다. 게임 저장 목록에서 직접 선택해 주세요.");
                                    }
                                }
                                loadStamp.Require();sourcePin.Require();
                                requestTicks=DateTime.UtcNow.Ticks;
                                TraceMenuInput("save-load-dispatch",hwnd,
                                    "selected=true;target="+finalLoad.Left+","+finalLoad.Top);
                                DispatchOneShotForCase20(ref result.SaveLoadInputAttempted,()=>{
                                    if(verifyBeforeAction!=null)verifyBeforeAction();
                                    RequireLaunchSession(gameRoot,pinned,hwnd);
                                    sourcePin.Require();loadStamp.Require();
                                },()=>SendClick(hwnd,(int)Math.Round(finalLoad.Left+finalLoad.Width/2),
                                    (int)Math.Round(finalLoad.Top+finalLoad.Height/2),loadStamp,false,()=>{
                                        if(verifyBeforeAction!=null)verifyBeforeAction();
                                        RequireLaunchSession(gameRoot,pinned,hwnd);sourcePin.Require();
                                        RequireFreshSaveChooserPress(hwnd,loadStamp,selectedSave,
                                            heading,row,finalLoad,true);
                                    }));
                                result.SaveLoadInputDispatched=true;
                                }
                                result.DirectRequestDispatched=true;
                                TraceMenuInput("save-load-dispatched",hwnd,"request=one-shot;awaiting-mission-observation");
                                result.MissionRequestUtcTicks=requestTicks;
                                result.MissionExpectedFamily=selectedSave.slot;
                                result.MissionExpectedMap=selectedSave.map;
                                result.MissionCampaignMapPaths=campaignMapPaths;
                                PinRequestWitness(result,pinned,hwnd);
                                result.LastObservedState="SAVE_LOAD_REQUEST_DISPATCHED_NOT_YET_OBSERVED";
                                var mission=await ObserveMissionAfterRequestAsync(
                                    gameRoot,pinned,result,verifyBeforeAction);
                                TraceMenuInput("save-load-mission-result",hwnd,
                                    "state="+mission.LastObservedState+";entered="+mission.MissionEntered+
                                    ";hud="+mission.MissionHudObserved+";clock="+mission.MissionClockAdvancing+
                                    ";playable="+mission.MissionPlayableVerified+
                                    ";failure="+(mission.FailureReason??""));
                                return mission;
                            }
                            first=heading;firstRow=row;firstLoad=loadTarget;
                            await Task.Delay(350);
                        }
                        result.LastObservedState="SAVE_CHOOSER_UNVERIFIED";
                        result.FailureReason="저장 목록에서 선택한 파일명·수정 시각과 일치하는 단일 행을 확인하지 못했습니다. 입력을 반복하지 않았습니다.";
                        TraceMenuInput("save-chooser-unverified",hwnd,lastChooserDiagnostic);
                        return result;
                    }
                    TraceMenuInput("save-menu-more-dispatch",hwnd,
                        "target="+hit.Left+","+hit.Top+","+hit.Width+","+hit.Height);
                    DispatchOneShotForCase20(ref result.MoreMenuInputAttempted,check,click);
                    result.MoreMenuInputDispatched=true;
                    TraceMenuInput("save-menu-more-dispatched",hwnd,"awaiting-dropdown-observation");
                    await Task.Delay(350);
                }
                result.FailureReason="더 보기 이후 저장 목록 버튼을 확인하지 못했습니다.";
            }
            catch(ObservationInvalidatedException e)
            {
                if(!MayReobserveSaveNavigation(result))
                {result.FailureReason=e.Message;break;}
                TraceMenuInput("save-navigation-observation-retry",hwnd,
                    "recovery="+(observationRecovery+1)+
                    ";moreDispatched="+result.MoreMenuInputDispatched+
                    ";menuDispatched="+result.SaveMenuInputDispatched+
                    ";rowDispatched="+result.SaveRowInputDispatched+
                    ";loadAttempted=false;discard-stale-frame=true");
                continue;
            }
            catch(Exception e){result.FailureReason=e.Message;}
            break;
            }
            if(!result.SaveMenuInputDispatched)result.LastObservedState=
                result.SaveChooserDialogObserved?"SAVE_CHOOSER_OBSERVED_WAITING_FOR_USER_IDLE":
                result.SaveMenuInputAttempted?"SAVE_CHOOSER_REQUEST_UNCERTAIN":
                result.MoreMenuInputAttempted&&!result.MoreMenuInputDispatched?"MORE_REQUEST_UNCERTAIN":
                result.MoreMenuInputDispatched?"MORE_DISPATCHED_CHOOSER_UNVERIFIED":"SAVE_CHOOSER_BLOCKED";
            return result;
        }
        // Observation only. The known dropdown text alone must never be
        // mistaken for a chooser dialog. Actual list layout and identity
        // are still unverified; no save-row or Load target is returned.
        internal static bool TryObserveSaveChooserControls(List<CcmOcrLine> lines,
            out RectangleF heading,out RectangleF loadTarget,out RectangleF cancelTarget)
        {
            heading=RectangleF.Empty;loadTarget=RectangleF.Empty;cancelTarget=RectangleF.Empty;
            if(lines==null||IsProgressWarning(lines)||CcmMenuOcr.IsDifficulty(lines))return false;
            RectangleF title,load,cancel;
            if(!UniquePhysicalLabel(lines.Where(l=>
                (new[]{"게임불러오기","저장된게임불러오기",
                    "계임불러오기","계임물러오기"}.Contains(CcmMenuOcr.Compact(l.Text)))&&
                l.Bounds.Top>=65&&l.Bounds.Bottom<390&&
                l.Bounds.Left>=180&&l.Bounds.Right<=1100&&l.Bounds.Width>=85),out title)||
                !UniquePhysicalLabel(lines.Where(l=>
                (CcmMenuOcr.Compact(l.Text)=="불러오기"||
                 CcmMenuOcr.Compact(l.Text)=="물러오기")&&
                l.Bounds.Top>title.Bottom+60&&l.Bounds.Left>=180&&
                l.Bounds.Right<=1100&&l.Bounds.Bottom<710),out load))return false;
            bool hasCancel=UniquePhysicalLabel(lines.Where(l=>
                (CcmMenuOcr.Compact(l.Text)=="닫기"||
                 CcmMenuOcr.Compact(l.Text)=="취소")&&
                l.Bounds.Top>title.Bottom+60&&l.Bounds.Left>=180&&
                l.Bounds.Right<=1100&&l.Bounds.Bottom<710),out cancel);
            // Some game UI scales render the Close glyph too faint for OCR.
            // The exact chooser title, unique Load label and uniquely matched
            // filename/date row remain mandatory; Close is supplementary.
            if(hasCancel&&(Math.Abs(load.Top-cancel.Top)>12||load.IntersectsWith(cancel)))
                hasCancel=false;
            heading=title;loadTarget=load;
            cancelTarget=hasCancel?cancel:RectangleF.Empty;return true;
        }
        internal static bool TryObserveSaveChooserDialog(List<CcmOcrLine> lines,
            out RectangleF heading)
        {
            RectangleF load,cancel;
            return TryObserveSaveChooserControls(lines,out heading,out load,out cancel);
        }
        static string SaveChooserIdentity(string value)
        {return new string((value??"").Where(Char.IsLetterOrDigit)
            .Select(Char.ToLowerInvariant).ToArray());}
        static int SaveTokenEditDistance(string left,string right)
        {
            int[,] d=new int[left.Length+1,right.Length+1];
            for(int i=0;i<=left.Length;i++)d[i,0]=i;
            for(int j=0;j<=right.Length;j++)d[0,j]=j;
            for(int i=1;i<=left.Length;i++)for(int j=1;j<=right.Length;j++)
            {
                int cost=left[i-1]==right[j-1]?0:1;
                d[i,j]=Math.Min(Math.Min(d[i-1,j]+1,d[i,j-1]+1),d[i-1,j-1]+cost);
            }
            return d[left.Length,right.Length];
        }
        static bool SaveTokenObserved(string observed,string expected)
        {
            if(observed.Contains(expected))return true;
            int tolerance=expected.Length<=5?1:2;
            int min=Math.Max(1,expected.Length-tolerance),
                max=expected.Length+tolerance;
            for(int length=min;length<=max;length++)
                for(int i=0;i+length<=observed.Length;i++)
                    if(SaveTokenEditDistance(observed.Substring(i,length),expected)<=tolerance)
                        return true;
            return false;
        }
        static bool SaveFilenameEvidence(string observed,string stem,string family)
        {
            // Keep only ASCII OCR glyphs after correcting the repeatable
            // substitutions seen in the live Korean SC2 chooser (丕→2,
            // æ→2, 刀→0). Filename tokens are checked independently so one
            // noisy glyph cannot invalidate an otherwise unique row/date.
            string text=(observed??"").ToUpperInvariant()
                .Replace('丕','2').Replace('æ','2').Replace('刀','0');
            text=new string(text.Where(c=>(c>='A'&&c<='Z')||(c>='0'&&c<='9')).ToArray());
            var tokens=Regex.Split((stem??"").ToUpperInvariant(),"[^A-Z0-9]+")
                .Where(token=>token.Length>=3&&!token.All(Char.IsDigit)).Distinct().ToArray();
            if(tokens.Length==0)return false;
            int matched=tokens.Count(token=>SaveTokenObserved(text,token));
            string familyToken=(family??"").ToUpperInvariant();
            bool familyObserved=familyToken.Length>=3&&tokens.Contains(familyToken)&&
                SaveTokenObserved(text,familyToken);
            if(familyObserved)
            {
                // The campaign-family token plus at least one non-generic
                // filename token is sufficient only when the independent
                // local date+minute column also matches below. This covers
                // SC2's clipped CASE20_WOL_LIVE... row where OCR reads WOL and
                // LIVE correctly but corrupts CASE20 and TEST.
                var distinctive=tokens.Where(token=>token!="CASE20"&&
                    token!=familyToken).ToArray();
                int matchedDistinctive=distinctive.Count(token=>
                    SaveTokenObserved(text,token));
                return matchedDistinctive>=1&&matched>=2&&
                    matched/(double)tokens.Length>=0.4;
            }
            int required=Math.Min(3,tokens.Length);
            return matched>=required&&matched/(double)tokens.Length>=0.6;
        }
        internal static bool SaveChooserTargetBelowVisibleRows(
            List<CcmOcrLine> lines,CcmSaveRecord selected,out string diagnostic)
        {
            diagnostic="insufficient-visible-date-rows";
            if(lines==null||selected==null||selected.modifiedUtcTicks<=0)return false;
            DateTime local;
            try{local=new DateTime(selected.modifiedUtcTicks,DateTimeKind.Utc).ToLocalTime();}
            catch(ArgumentOutOfRangeException){diagnostic="invalid-selected-time";return false;}
            string expectedDate=local.ToString("yyMMdd",CultureInfo.InvariantCulture);
            string expected=expectedDate+local.ToString("HHmm",CultureInfo.InvariantCulture);
            var dateLines=lines.Where(line=>line.Bounds.Left>=640&&line.Bounds.Right<=830&&
                line.Bounds.Top>=180&&line.Bounds.Bottom<=610&&line.Bounds.Height>=6)
                .OrderBy(line=>line.Bounds.Top+line.Bounds.Height/2f).ToArray();
            var groups=new List<List<CcmOcrLine>>();
            foreach(var line in dateLines)
            {
                float center=line.Bounds.Top+line.Bounds.Height/2f;
                var group=groups.LastOrDefault(existing=>Math.Abs(
                    existing.Average(item=>item.Bounds.Top+item.Bounds.Height/2f)-center)<=12);
                if(group==null){group=new List<CcmOcrLine>();groups.Add(group);}
                group.Add(line);
            }
            var keys=new List<string>();
            foreach(var group in groups)
            {
                string key;
                if(TrySaveChooserTimestampKey(group,out key))keys.Add(key);
            }
            keys=keys.Distinct().ToList();
            if(keys.Count<2)
            {diagnostic="visibleDateRows="+keys.Count+";expected="+expected;return false;}
            bool allNewer=keys.All(key=>String.CompareOrdinal(key,expected)>0);
            diagnostic="visibleDateRows="+keys.Count+";expected="+expected+
                ";oldestVisible="+keys.Min()+";allVisibleNewer="+allNewer;
            return allNewer;
        }
        internal static bool TrySaveChooserTimestampKey(
            IEnumerable<CcmOcrLine> rowLines,out string key)
        {
            key=null;
            if(rowLines==null)return false;
            var row=rowLines.Where(line=>line!=null).OrderBy(line=>line.Bounds.Left).ToArray();
            if(row.Length==0)return false;
            string rowText=String.Join(" ",row.Select(line=>line.Text??""));
            string digits=String.Concat(row.GroupBy(line=>new string((line.Text??"")
                .Where(Char.IsDigit).ToArray()))
                .Where(group=>group.Key.Length>0)
                .Select(group=>group.OrderBy(line=>line.Bounds.Left).First())
                .OrderBy(line=>line.Bounds.Left)
                .Select(line=>new string((line.Text??"").Where(Char.IsDigit).ToArray())));
            var match=Regex.Match(digits,@"^(\d{6})(\d{3,4})$");
            if(!match.Success)return false;
            string date=match.Groups[1].Value;
            string time=match.Groups[2].Value;
            int hour,minute;
            if(time.Length==3)
            {hour=Int32.Parse(time.Substring(0,1),CultureInfo.InvariantCulture);
             minute=Int32.Parse(time.Substring(1,2),CultureInfo.InvariantCulture);}
            else
            {hour=Int32.Parse(time.Substring(0,2),CultureInfo.InvariantCulture);
             minute=Int32.Parse(time.Substring(2,2),CultureInfo.InvariantCulture);}
            if(minute>59)return false;
            bool pm=rowText.IndexOf("오후",StringComparison.Ordinal)>=0||
                rowText.IndexOf("PM",StringComparison.OrdinalIgnoreCase)>=0;
            bool am=rowText.IndexOf("오전",StringComparison.Ordinal)>=0||
                rowText.IndexOf("AM",StringComparison.OrdinalIgnoreCase)>=0;
            if(pm&&am)return false;
            if(pm||am)
            {
                if(hour<1||hour>12)return false;
                if(pm&&hour<12)hour+=12;
                if(am&&hour==12)hour=0;
            }
            else if(hour<0||hour>23||(hour>=1&&hour<=12))
            {
                // A 1..12 hour without an AM/PM marker is ambiguous. Do not
                // use it to justify scrolling a real Save chooser.
                return false;
            }
            key=date+hour.ToString("D2",CultureInfo.InvariantCulture)+
                minute.ToString("D2",CultureInfo.InvariantCulture);
            return true;
        }
        static string SaveMapIdentity(string value)
        {
            string path=(value??"").Replace('/','\\').Trim('\\');
            if(path.StartsWith("Maps\\",StringComparison.OrdinalIgnoreCase))
                path=path.Substring(5);
            if(path.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                path=path.Substring(0,path.Length-7);
            return path.Trim('\\');
        }
        internal static bool SaveRecordMatchesCampaign(CcmSaveRecord selected,
            string family,string[] campaignMapPaths)
        {
            if(selected==null||String.IsNullOrWhiteSpace(family)||
                !String.Equals(selected.slot,family,StringComparison.OrdinalIgnoreCase)||
                String.IsNullOrWhiteSpace(selected.map)||campaignMapPaths==null||
                campaignMapPaths.Length==0)return false;
            string expected=SaveMapIdentity(selected.map);
            return expected.Length>0&&campaignMapPaths.Any(path=>
                String.Equals(SaveMapIdentity(path),expected,
                    StringComparison.OrdinalIgnoreCase));
        }
        // A chooser row is actionable only when its visible filename prefix
        // AND local modified date/time evidence match the validated campaign Save.
        // A title-only match is insufficient: accounts can share filenames.
        // 2 = exact 24-hour minute, 1 = legacy noisy-period OCR evidence,
        // 0 = no matching timestamp, -1 = explicit contradictory timestamp.
        // A readable competing DATE must veto an otherwise matching OCR
        // pass just like an explicit AM/PM conflict. Match a complete date
        // and clock, not arbitrary numeric substrings inside the filename.
        static readonly Regex SaveRowDateClock=new Regex(
            @"(?<![0-9])(?:(?<year>[0-9]{2})[\s./-]+(?<month>[0-9]{2})[\s./-]+(?<day>[0-9]{2})|(?<year>[0-9]{2})(?<month>[0-9]{2})(?<day>[0-9]{2}))[\s./-]+(?<tail>.+)$");
        static int SaveRowTimestampEvidence(string raw,string date,DateTime local)
        {
            var stamp=SaveRowDateClock.Match(raw??"");
            if(!stamp.Success)return 0;
            var clock=Regex.Match(SaveChooserIdentity(stamp.Groups["tail"].Value),
                @"^(?<period>[^0-9]*)(?<time>[0-9]{3,4})$");
            if(!clock.Success)return 0;
            string period=clock.Groups["period"].Value,time=clock.Groups["time"].Value;
            int hour=Int32.Parse(time.Substring(0,time.Length-2),CultureInfo.InvariantCulture);
            int minute=Int32.Parse(time.Substring(time.Length-2),CultureInfo.InvariantCulture);
            if(minute>59||hour>23)return 0;
            string observedDate=stamp.Groups["year"].Value+stamp.Groups["month"].Value+stamp.Groups["day"].Value;
            DateTime parsedDate;
            if(!DateTime.TryParseExact("20"+observedDate,"yyyyMMdd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out parsedDate))return 0;
            if(observedDate!=date)return -1;
            bool am=period.Contains("오전")||period.Contains("am");
            bool pm=period.Contains("오후")||period.Contains("pm");
            if(am||pm)
            {
                if(am&&pm||hour<1||hour>12)return -1;
                hour=hour%12+(pm?12:0);
                return hour==local.Hour&&minute==local.Minute?2:-1;
            }
            if(hour==0||hour>=13)
                return hour==local.Hour&&minute==local.Minute?2:-1;
            // Preserve the observed Korean jamo OCR fallback only when the
            // date and the complete numeric minute match, not a substring.
            // An entirely missing period is not a proven 12-hour timestamp.
            return period.Length>0&&hour==(local.Hour+11)%12+1&&minute==local.Minute?1:0;
        }
        internal static bool TrySavedGameRowTarget(List<CcmOcrLine> lines,
            CcmSaveRecord selected,out RectangleF target)
        {
            string ignored;
            return TrySavedGameRowTarget(lines,selected,out target,out ignored);
        }
        internal static bool TrySavedGameRowTarget(List<CcmOcrLine> lines,
            CcmSaveRecord selected,out RectangleF target,out string diagnostic)
        {return TrySavedGameRowTargetCore(lines,selected,false,out target,out diagnostic);}
        internal static bool TryDispatchableSavedGameRowTarget(List<CcmOcrLine> lines,
            CcmSaveRecord selected,out RectangleF target,out string diagnostic)
        {return TrySavedGameRowTargetCore(lines,selected,true,out target,out diagnostic);}
        static bool ExactSaveFilenameEvidence(string observed,string stem,string date)
        {
            // Do not use a fuzzy or clipped filename as authorization to click.
            string raw=(observed??"").Trim();
            string pattern=@"(?<![0-9])"+date.Substring(0,2)+@"[\s./-]*"+
                date.Substring(2,2)+@"[\s./-]*"+date.Substring(4,2)+@"[\s./-]+.+$";
            var stamp=Regex.Match(raw,pattern);
            if(stamp.Success)raw=raw.Substring(0,stamp.Index).TrimEnd();
            if(raw.EndsWith(".SC2Save",StringComparison.OrdinalIgnoreCase))
                raw=raw.Substring(0,raw.Length-8);
            return String.Equals(raw,stem,StringComparison.OrdinalIgnoreCase);
        }
        static bool ConflictingReadableInlineName(CcmOcrLine other,CcmOcrLine name,string stem,
            string date,DateTime local)
        {
            if(other==null||other.Bounds.Left<400||other.Bounds.Left>=640||other.Bounds.Right<660||
                Math.Abs(other.Bounds.Top+other.Bounds.Height/2-name.Bounds.Top-name.Bounds.Height/2)>12)
                return false;
            var stamp=SaveRowDateClock.Match(other.Text??"");
            int timestamp=SaveRowTimestampEvidence(other.Text,date,local);
            if(!stamp.Success||timestamp==0)return false;
            string prefix=other.Text.Substring(0,stamp.Index).Trim();
            if(prefix.Length==0)return false; // date-only OCR
            if(prefix.EndsWith(".SC2Save",StringComparison.OrdinalIgnoreCase))
                prefix=prefix.Substring(0,prefix.Length-8);
            return timestamp<0||!String.Equals(prefix,stem,StringComparison.OrdinalIgnoreCase);
        }
        static bool TrySavedGameRowTargetCore(List<CcmOcrLine> lines,
            CcmSaveRecord selected,bool strict,out RectangleF target,out string diagnostic)
        {
            target=RectangleF.Empty;
            diagnostic="invalid-selected-save";
            if(lines==null||selected==null||String.IsNullOrWhiteSpace(selected.source)||
                selected.modifiedUtcTicks<=0||String.IsNullOrWhiteSpace(selected.sha256)||
                String.IsNullOrWhiteSpace(selected.map))return false;
            string stem=Path.GetFileNameWithoutExtension(selected.source);
            string date,time;DateTime local;
            try
            {
                local=new DateTime(selected.modifiedUtcTicks,DateTimeKind.Utc).ToLocalTime();
                date=SaveChooserIdentity(local.ToString("yyMMdd",
                    CultureInfo.InvariantCulture));
                time=SaveChooserIdentity(local.ToString("hmm",
                    CultureInfo.InvariantCulture));
            }
            catch(ArgumentOutOfRangeException){return false;}
            if(date.Length!=6||time.Length<3)
            {diagnostic="invalid-date-time date="+date+" time="+time;return false;}
            var rows=new List<CcmOcrLine>();
            var names=lines.Where(l=>l.Bounds.Left>=400&&l.Bounds.Right<=830&&
                l.Bounds.Top>=180&&l.Bounds.Bottom<=610&&l.Bounds.Height>=6&&
                (strict?ExactSaveFilenameEvidence(l.Text,stem,date):
                    SaveFilenameEvidence(l.Text,stem,selected.slot))).ToArray();
            var evidence=new List<string>();
            foreach(var name in names)
            {
                string normalized=SaveChooserIdentity(name.Text);
                var dateParts=lines.Where(l=>l.Bounds.Left>=640&&l.Bounds.Right<=830&&
                    l.Bounds.Top>=180&&l.Bounds.Bottom<=610&&l.Bounds.Height>=6&&
                    Math.Abs((l.Bounds.Top+l.Bounds.Height/2)-
                        (name.Bounds.Top+name.Bounds.Height/2))<=12).ToArray();
                // On the live 2560x1440 capture Windows OCR split the same
                // date column into "26. 11" and "27. 오후 1030" on one row.
                // Join only horizontally ordered fragments at that row's
                // exact Y band; deduplicate repeated OCR passes first.
                var distinctDateParts=dateParts.GroupBy(l=>SaveChooserIdentity(l.Text))
                    .Where(g=>g.Key.Length>0)
                    .Select(g=>g.OrderBy(l=>l.Bounds.Left).First())
                    .OrderBy(l=>l.Bounds.Left).ToArray();
                string dateIdentity=String.Concat(distinctDateParts.Select(l=>
                    SaveChooserIdentity(l.Text)));
                string dateText=String.Join(" ",distinctDateParts.Select(l=>l.Text));
                int inline=name.Bounds.Right>=660?SaveRowTimestampEvidence(name.Text,date,local):0;
                int split=SaveRowTimestampEvidence(dateText,date,local);
                var independent=dateParts.Select(l=>SaveRowTimestampEvidence(l.Text,date,local)).ToArray();
                // Multiple OCR passes for the same row must not let an
                // ambiguous match override a readable conflicting AM/PM.
                bool contradictory=inline<0||split<0||independent.Any(v=>v<0)||
                    names.Any(other=>other.Bounds.Right>=660&&
                        Math.Abs(other.Bounds.Top+other.Bounds.Height/2-name.Bounds.Top-name.Bounds.Height/2)<=12&&
                        SaveRowTimestampEvidence(other.Text,date,local)<0)||
                    strict&&lines.Any(other=>ConflictingReadableInlineName(other,name,stem,date,local));
                if(contradictory){evidence.Add("timestamp-conflict@"+name.Bounds.Top);continue;}
                int required=strict?2:1;
                if(inline>=required)
                {rows.Add(name);evidence.Add("inline:"+inline+":"+normalized+"@"+
                    name.Bounds.Left+","+name.Bounds.Top);continue;}
                var matchingParts=dateParts.Where(l=>SaveRowTimestampEvidence(l.Text,date,local)>=required).ToArray();
                if(split>=required||matchingParts.Length>0)
                {
                    var matched=matchingParts.Length>0?matchingParts:distinctDateParts;
                    RectangleF dateBounds=matched.Select(l=>l.Bounds)
                        .Aggregate(RectangleF.Union);
                    rows.Add(new CcmOcrLine {
                        Text=name.Text+" "+String.Join(" ",matched.Select(l=>l.Text)),
                        Bounds=RectangleF.Union(name.Bounds,dateBounds)});
                    evidence.Add("split:"+Math.Max(split,independent.DefaultIfEmpty(0).Max())+":"+normalized+"+"+dateIdentity+
                        "@"+name.Bounds.Left+","+name.Bounds.Top);
                }
            }
            bool unique=UniquePhysicalLabel(rows,out target);
            diagnostic="date="+date+";time="+time+";stem="+stem+
                ";nameCandidates="+names.Length+";rowCandidates="+rows.Count+
                ";unique="+unique+";evidence="+String.Join("|",evidence.Take(12));
            return unique;
        }
        internal static bool TryVerifySelectedSaveChooserFrame(List<CcmOcrLine> lines,
            Bitmap image,CcmSaveRecord selected,RectangleF heading,RectangleF row,
            RectangleF load,out RectangleF currentLoad,out string diagnostic)
        {
            currentLoad=RectangleF.Empty;diagnostic="chooser-controls-changed";
            RectangleF h,l,c,r;
            if(!TryObserveSaveChooserControls(lines,out h,out l,out c)||
                !SamePhysicalLabel(heading,h)||!SamePhysicalLabel(load,l))return false;
            if(!TryDispatchableSavedGameRowTarget(lines,selected,out r,out diagnostic)||
                !SamePhysicalLabel(row,r))return false;
            string rowDiagnostic,loadDiagnostic;
            bool highlighted=IsSaveChooserRowSelected(image,r,out rowDiagnostic);
            bool enabled=IsSaveChooserLoadEnabled(image,l,out loadDiagnostic);
            diagnostic="row["+rowDiagnostic+"];load["+loadDiagnostic+"]";
            if(!highlighted||!enabled)return false;
            currentLoad=l;return true;
        }
        // Compare the table (including competing rows), title and Load
        // control after OCR. Do not compare animated scenery outside the
        // chooser. Exact pixels are conservative: on uncertainty, no click.
        static string SaveChooserPressFingerprint(Bitmap image,RectangleF heading,RectangleF load)
        {
            if(image==null||image.Width<640||image.Height<360||
                heading.IsEmpty||load.IsEmpty)return null;
            var areas=new[]{new RectangleF(400,180,440,430),heading,load};
            using(var sha=SHA256.Create())
            {
                foreach(var area in areas)
                {
                    var padded=RectangleF.Inflate(area,6,6);
                    var bounds=Rectangle.Intersect(new Rectangle(0,0,image.Width,image.Height),
                        Rectangle.FromLTRB((int)Math.Floor(padded.Left*image.Width/1280.0),
                        (int)Math.Floor(padded.Top*image.Height/720.0),
                        (int)Math.Ceiling(padded.Right*image.Width/1280.0),
                        (int)Math.Ceiling(padded.Bottom*image.Height/720.0)));
                    if(bounds.Width<=0||bounds.Height<=0)return null;
                    var data=image.LockBits(bounds,System.Drawing.Imaging.ImageLockMode.ReadOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        byte[] row=new byte[bounds.Width*4];
                        for(int y=0;y<bounds.Height;y++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                            sha.TransformBlock(row,0,row.Length,row,0);
                        }
                    }
                    finally{image.UnlockBits(data);}
                }
                sha.TransformFinalBlock(new byte[0],0,0);
                return BitConverter.ToString(sha.Hash);
            }
        }
        internal static bool SaveChooserPressFramesMatch(Bitmap observed,Bitmap current,
            RectangleF heading,RectangleF load)
        {
            if(observed==null||current==null||observed.Size!=current.Size)return false;
            string first=SaveChooserPressFingerprint(observed,heading,load);
            return first!=null&&String.Equals(first,SaveChooserPressFingerprint(current,heading,load),
                StringComparison.Ordinal);
        }
        static void RequireFreshSaveChooserPress(IntPtr hwnd,LiveFrameStamp stamp,
            CcmSaveRecord save,RectangleF heading,RectangleF row,RectangleF load,bool requireSelected)
        {
            if(!stamp.Current())
                throw new InputNotDispatchedException("입력 직전 게임 창이 변경됐습니다.");
            using(var observed=CaptureScaled(hwnd,2560,stamp))
            {
                if(observed==null)throw new InputNotDispatchedException("입력 직전 저장 목록 화면을 읽지 못했습니다.");
                var lines=ReadSaveChooserLines(observed);
                RectangleF h,r,l,c;string diagnostic;
                bool valid=TryObserveSaveChooserControls(lines,out h,out l,out c)&&
                    TryDispatchableSavedGameRowTarget(lines,save,out r,out diagnostic)&&
                    SamePhysicalLabel(h,heading)&&SamePhysicalLabel(r,row)&&SamePhysicalLabel(l,load);
                if(requireSelected)
                    valid=valid&&TryVerifySelectedSaveChooserFrame(lines,observed,save,heading,row,load,out l,out diagnostic);
                if(!valid)
                    throw new InputNotDispatchedException("입력 직전 저장 파일명·시각·선택 상태가 달라졌습니다.");
                using(var current=CaptureScaled(hwnd,2560,stamp))
                    if(!SaveChooserPressFramesMatch(observed,current,heading,load))
                        throw new InputNotDispatchedException("OCR 확인 이후 저장 목록 내용이 바뀌어 클릭하지 않았습니다.");
                if(!stamp.Current())
                    throw new InputNotDispatchedException("저장 목록 확인 이후 게임 창이 변경됐습니다.");
            }
        }
        internal static bool IsSaveChooserRowSelected(Bitmap image,RectangleF row)
        {string diagnostic;return IsSaveChooserRowSelected(image,row,out diagnostic);}
        internal static bool IsSaveChooserRowSelected(Bitmap image,RectangleF row,
            out string diagnostic)
        {
            diagnostic="invalid-frame-or-row";
            if(image==null||row.IsEmpty||image.Width<640||image.Height<360||
                row.Left<400||row.Right>840||row.Top<190||row.Bottom>610)return false;
            float sx=image.Width/1280f,sy=image.Height/720f;
            int left=(int)Math.Ceiling((row.Left+8)*sx);
            int right=(int)Math.Floor((row.Right-8)*sx);
            // Filename/date glyphs are vertically centered in the 32px row.
            // Their OCR union center therefore anchors the row's top/bottom.
            float center=row.Top+row.Height/2f;
            int top=(int)Math.Round((center-14)*sy);
            int bottom=(int)Math.Round((center+14)*sy);
            if(right<=left||top<0||bottom>=image.Height)
            {diagnostic="invalid-sample-bounds";return false;}
            int blueFill=0,brightTop=0,brightBottom=0,total=0;
            long sumFillBlue=0,sumAdjacentBlue=0,sumFillGreen=0;
            int centerY=(int)Math.Round(center*sy);
            if(centerY<0||centerY>=image.Height)return false;
            for(int x=left;x<right;x+=Math.Max(1,(int)Math.Round(sx/2)))
            {
                Color a=image.GetPixel(x,top),b=image.GetPixel(x,bottom),
                    fill=image.GetPixel(x,centerY),
                    above=image.GetPixel(x,Math.Max(0,(int)Math.Round(centerY-18*sy))),
                    below=image.GetPixel(x,Math.Min(image.Height-1,
                        (int)Math.Round(centerY+18*sy)));
                if(a.B>=125&&a.G>=85&&a.B>a.R*1.55&&a.G>a.R*1.35)brightTop++;
                if(b.B>=125&&b.G>=85&&b.B>b.R*1.55&&b.G>b.R*1.35)brightBottom++;
                // Live SC2 uses a dark blue selected-row fill, not the bright
                // cyan edge used by the synthetic fixture. Sample the center
                // of the row as well as its edges so the actual blue selection
                // is recognized without accepting the near-black unselected rows.
                int adjacentBlue=Math.Max(above.B-above.R,below.B-below.R);
                sumFillBlue+=fill.B-fill.R;
                sumAdjacentBlue+=adjacentBlue;
                sumFillGreen+=fill.G;
                if(fill.B>=45&&fill.G>=20&&fill.B-fill.R>=30&&
                    fill.B-fill.R>=adjacentBlue+16)blueFill++;
                total++;
            }
            // The native chooser's selected-row fill is a continuous dark-blue
            // band. Its thin cyan borders are not stable under the 2560px
            // resample: OCR row bounds follow glyph centers, so the edge sample
            // can land 5-8px inside/outside the real border. Exact filename +
            // local minute + unique row identity are already verified before
            // this check. Require the blue fill itself across a broad majority;
            // dim unselected rows remain below the blue-channel floor.
            bool selected=total>=20&&blueFill>=Math.Max(12,(int)(total*.35));
            string outlineDiagnostic="not-required";
            if(!selected)selected=IsSaveChooserRowOutlineSelected(image,row,
                out outlineDiagnostic);
            diagnostic="samples="+total+";blueFill="+blueFill+";meanBlue="+
                (total==0?0:sumFillBlue/total)+";meanAdjacentBlue="+
                (total==0?0:sumAdjacentBlue/total)+";meanGreen="+
                (total==0?0:sumFillGreen/total)+";brightEdges="+
                (brightTop+brightBottom)+";outline="+outlineDiagnostic+";selected="+selected;
            return selected;
        }
        // The native selected row may have only a small interior color delta.
        // A white filename can also cover the center scanline. Keep the existing
        // fill threshold; the alternative requires TWO continuous cyan edges
        // inside this row, plus blue interior bands above and below its glyphs.
        // The narrow edge ranges exclude neighboring rows (34px pitch).
        static bool IsSaveChooserRowOutlineSelected(Bitmap image,RectangleF row,
            out string diagnostic)
        {
            diagnostic="invalid-outline";
            if(row.Height>18)return false;
            float sx=image.Width/1280f,sy=image.Height/720f;
            float center=row.Top+row.Height/2f;
            int left=(int)Math.Ceiling((row.Left+8)*sx),
                right=(int)Math.Floor((row.Right-8)*sx),
                step=Math.Max(1,(int)Math.Round(sx/2));
            int total=0,upperTint=0,lowerTint=0;
            int upperY=(int)Math.Round((center-7)*sy),
                lowerY=(int)Math.Round((center+7)*sy);
            if(right<=left||upperY<0||lowerY>=image.Height)return false;
            for(int x=left;x<right;x+=step)
            {
                Color u=image.GetPixel(x,upperY),l=image.GetPixel(x,lowerY);
                if(u.B>=45&&u.G>=20&&u.B-u.R>=30)upperTint++;
                if(l.B>=45&&l.G>=20&&l.B-l.R>=30)lowerTint++;
                total++;
            }
            int upper=0,lower=0,upperEdge=0,lowerEdge=0;
            for(int side=-1;side<=1;side+=2)
            {
                int start=(int)Math.Round((center+(side<0?-17:12))*sy),
                    end=(int)Math.Round((center+(side<0?-12:17))*sy);
                if(start<0||end>=image.Height)return false;
                for(int y=start;y<=end;y++)
                {
                    int bright=0;
                    for(int x=left;x<right;x+=step)
                    {
                        Color c=image.GetPixel(x,y);
                        if(c.B>=125&&c.G>=85&&c.B>c.R*1.55&&c.G>c.R*1.35)bright++;
                    }
                    if(side<0&&bright>upper){upper=bright;upperEdge=y;}
                    if(side>0&&bright>lower){lower=bright;lowerEdge=y;}
                }
            }
            float gap=(lowerEdge-upperEdge)/sy;
            int required=Math.Max(20,(int)Math.Ceiling(total*.80));
            bool selected=total>=25&&upper>=required&&lower>=required&&
                upperTint>=required&&lowerTint>=required&&gap>=24&&gap<=34;
            diagnostic="samples="+total+";top="+upper+";bottom="+lower+
                ";upperTint="+upperTint+";lowerTint="+lowerTint+";gap="+gap;
            return selected;
        }
        internal static bool IsSaveChooserLoadEnabled(Bitmap image,RectangleF label,
            out string diagnostic)
        {
            diagnostic="invalid-load-label";
            if(image==null||label.IsEmpty||image.Width<640||image.Height<360||
                label.Left<400||label.Right>840||label.Top<180||label.Bottom>610)
                return false;
            // The live Korean chooser disables Load with a dark neutral button
            // and enables it with a filled orange action surface. OCR returns
            // the glyph bounds, not the whole button; expand around that exact
            // observed label and sample the interior, avoiding the text and
            // thin decorative border.
            float sx=image.Width/1280f,sy=image.Height/720f;
            int left=Math.Max(0,(int)Math.Ceiling((label.Left-42)*sx));
            int right=Math.Min(image.Width,(int)Math.Floor((label.Right+42)*sx));
            int top=Math.Max(0,(int)Math.Ceiling((label.Top-2)*sy));
            int bottom=Math.Min(image.Height,(int)Math.Floor((label.Bottom+8)*sy));
            if(right<=left||bottom<=top){diagnostic="invalid-load-sample-bounds";return false;}
            int total=0,orange=0;long sumR=0,sumG=0,sumB=0;
            const int columns=16,rows=4;
            for(int row=0;row<rows;row++)
                for(int col=0;col<columns;col++)
                {
                    int x=Math.Min(right-1,left+(int)((col+.5)*(right-left)/columns));
                    int y=Math.Min(bottom-1,top+(int)((row+.5)*(bottom-top)/rows));
                    Color c=image.GetPixel(x,y);
                    sumR+=c.R;sumG+=c.G;sumB+=c.B;
                    if(c.R>=85&&c.G>=25&&c.R-c.G>=30&&c.G-c.B>=15)orange++;
                    total++;
                }
            bool enabled=total>=32&&orange>=Math.Max(10,(int)(total*.25));
            diagnostic="samples="+total+";orange="+orange+";meanRgb="+
                (total==0?0:sumR/total)+","+(total==0?0:sumG/total)+","+
                (total==0?0:sumB/total)+";enabled="+enabled;
            return enabled;
        }
        sealed class VerifiedSelectedSaveSourcePin : IDisposable
        {
            readonly CcmSaveRecord selected;
            readonly VerifiedRecycle.ParentPins parents;
            readonly FileStream input;
            readonly string identity;
            internal VerifiedSelectedSaveSourcePin(CcmSaveRecord record)
            {
                selected=record;
                CcmSaveArchive.NoLinks(record.source);
                parents=new VerifiedRecycle.ParentPins(record.source);
                try
                {
                    input=new FileStream(record.source,FileMode.Open,FileAccess.Read,FileShare.Read);
                    identity=BulkCleanup.FileIdentity(input);
                    Require();
                    string hash=Data.HashOpen(input,System.Threading.CancellationToken.None);
                    if(!String.Equals(hash,record.sha256,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("선택한 원본 저장의 SHA-256이 보관 원장과 달라 불러오기를 중단했습니다.");
                    // StormLib reads the map while this SAME file object
                    // remains pinned against write/rename/delete.
                    if(!String.Equals(CcmSaveMetadata.ReadMap(record.source),record.map,
                        StringComparison.OrdinalIgnoreCase))
                        throw new IOException("선택한 원본 저장의 내부 캠페인 맵이 보관 원장과 달라 불러오기를 중단했습니다.");
                    Require();
                }
                catch{if(input!=null)input.Dispose();parents.Dispose();throw;}
            }
            internal void Require()
            {
                parents.Verify();CcmSaveArchive.NoLinks(selected.source);
                if(input.Length!=selected.bytes||
                    File.GetLastWriteTimeUtc(selected.source).Ticks!=selected.modifiedUtcTicks||
                    BulkCleanup.FileIdentity(input)!=identity)
                    throw new IOException("선택한 원본 저장이 변경되어 불러오기를 중단했습니다.");
            }
            public void Dispose(){try{input.Dispose();}finally{parents.Dispose();}}
        }
        static VerifiedSelectedSaveSourcePin PinVerifiedSelectedSaveSource(CcmSaveRecord selected)
        {
            if(selected==null||String.IsNullOrWhiteSpace(selected.source)||
                !Path.IsPathRooted(selected.source)||selected.bytes<=0||
                selected.modifiedUtcTicks<=0||
                !Regex.IsMatch(selected.sha256??"",@"\A[0-9a-f]{64}\z"))
                throw new IOException("선택한 저장의 원본·크기·수정 시각·SHA 기록이 불완전합니다.");
            if(String.IsNullOrWhiteSpace(selected.map))
                throw new IOException("선택한 저장의 캠페인 맵 기록이 없습니다.");
            return new VerifiedSelectedSaveSourcePin(selected);
        }
        static void VerifySelectedSaveSource(CcmSaveRecord selected)
        {using(var pin=PinVerifiedSelectedSaveSource(selected))pin.Require();}
        // A real Korean difficulty dialog has four separately located rows,
        // the title above them and the Cancel control below them. Accept
        // only the exact glyph errors captured from that dialog. Neither
        // a campaign summary's existing difficulty nor a single OCR word
        // can authorize a difficulty click.
        internal static bool TryLiveDifficultyRows(List<CcmOcrLine> lines,
            out RectangleF[] rows)
        {
            return CcmMenuOcr.TryDifficultyRows(lines,true,out rows);
        }
        internal static int ObserveDifficultyIndicator(Bitmap image,RectangleF[] rows)
        {
            if(image==null||rows==null||rows.Length!=4)return -1;
            float sx=image.Width/1280f,sy=image.Height/720f;
            float gap=rows[1].Top-rows[0].Top;
            float horizontal=CcmMenuOcr.CanonicalHorizontalStretch(image);
            if(gap<35||gap>145)return -1;
            int selected=-1;
            for(int i=0;i<4;i++)
            {
                // The actual hexagonal selection fill sits to the left of
                // each label. Its center is derived from inter-row spacing,
                // and is checked independently for each of the four rows.
                float x=rows[i].Left-gap*.45f*horizontal,y=rows[i].Top+gap*.19f;
                float radius=gap*.055f;
                int left=(int)Math.Floor((x-radius*horizontal)*sx),right=(int)Math.Ceiling((x+radius*horizontal)*sx);
                int top=(int)Math.Floor((y-radius)*sy),bottom=(int)Math.Ceiling((y+radius)*sy);
                if(left<0||right>=image.Width||top<0||bottom>=image.Height)return -1;
                int bright=0,total=0;
                for(int py=top;py<=bottom;py++)for(int px=left;px<=right;px++)
                {
                    Color c=image.GetPixel(px,py);total++;
                    if(c.R>=100&&c.G>=150&&c.B>=190)bright++;
                }
                if(bright>=total*.65)
                {
                    if(selected!=-1)return -1;
                    selected=i;
                }
                else if(bright>total*.15)return -1;
            }
            return selected;
        }
        static List<CcmOcrLine> ReadVerifiedDifficultyRows(Bitmap picture,List<CcmOcrLine> lines,
            out int selected)
        {
            selected=-1;
            RectangleF[] rows;
            if(!TryLiveDifficultyRows(lines,out rows))
                throw new IOException("난이도 선택창 제목, 4개 행 및 취소 버튼의 배치를 검증하지 못했습니다.");
            selected=ObserveDifficultyIndicator(picture,rows);
            var verified=new List<CcmOcrLine>{new CcmOcrLine{Text="난이도 선택"}};
            var levels=new[]{CcmDifficulty.Easy,CcmDifficulty.Normal,CcmDifficulty.Hard,CcmDifficulty.Brutal};
            for(int i=0;i<4;i++)
                verified.Add(new CcmOcrLine{Text=CcmMenuOcr.DifficultyText(levels[i]),Bounds=rows[i]});
            return verified;
        }
        static string lastProgressWarningProbeSignature;
        static long lastProgressWarningProbeUtcTicks;
        internal static bool ContainsProgressDestructivePhrase(string compact)
        {
            if(String.IsNullOrEmpty(compact))return false;
            // Match complete destructive statements, not short substrings.
            // SC2's HotS campaign description contains "사라 케리건". The old
            // token "사라" combined with the unrelated global "캠페인" tab
            // falsely classified the ordinary campaign hub as a progress
            // reset warning (R122, 2026-11-30). Keep genuine reset/delete/
            // overwrite/loss/irreversibility language fail-closed.
            return new[]{
                "진행상황을초기화","진행상황이초기화","캠페인진행을초기화",
                "캠페인진행상황을초기화","기존진행을초기화","기존진행상황을초기화",
                "진행을초기화","진행이초기화",
                "진행상황을삭제","진행상황이삭제","캠페인진행을삭제",
                "캠페인진행상황을삭제","기존진행을삭제","기존진행상황을삭제",
                "저장데이터를삭제","저장파일을삭제","캠페인데이터를삭제",
                "진행상황을덮어","기존진행을덮어","기존진행상황을덮어",
                "저장데이터를덮어","캠페인진행을덮어",
                "진행을잃게","진행을잃습","진행상황을잃","기존진행을잃",
                "기존진행상황을잃","진행이사라집니다","진행상황이사라",
                "기존진행이사라","기존진행상황이사라","되돌릴수없",
                "복구할수없"
            }.Any(compact.Contains);
        }
        internal static bool IsProgressWarning(List<CcmOcrLine> lines)
        {
            if(lines==null)return false;
            var visible=lines.Where(l=>
                l.Bounds.Left>=200&&l.Bounds.Right<=1080&&l.Bounds.Top>=100&&
                l.Bounds.Bottom<=690).OrderBy(l=>l.Bounds.Top).Take(32).ToArray();
            string text=CcmMenuOcr.Compact(String.Join(" ",visible.Select(l=>l.Text)));
            string allText=CcmMenuOcr.Compact(String.Join(" ",lines.Select(l=>l.Text)));
            bool warning=ContainsProgressDestructivePhrase(allText);
            // The previous R127 diagnostic wrote evidence only after the
            // predicate had already returned true. A false negative therefore
            // left no trace at all, and the bounded central crop hid whether
            // the relevant OCR line was outside the accepted rectangle.
            // Record candidate text BEFORE deciding, including excluded
            // lines, but throttle identical frames to keep live logs bounded.
            try
            {
                bool candidate=(allText.Contains("진행")||allText.Contains("캠페인")||
                    allText.Contains("저장"))&&new[]{"초기화","삭제","덮어","잃게",
                    "잃습","사라","지워","되돌릴수없"}.Any(allText.Contains);
                if(candidate||warning)
                {
                    var ordered=lines.OrderBy(l=>l.Bounds.Top).ThenBy(l=>l.Bounds.Left)
                        .Take(64).ToArray();
                    string detail=String.Join(" || ",ordered.Select(l=>
                    {
                        string value=(l.Text??"").Replace("\t"," ").Replace("\r"," ").Replace("\n"," ");
                        if(value.Length>160)value=value.Substring(0,160);
                        return "["+l.Bounds.Left.ToString("0.0")+","+
                            l.Bounds.Top.ToString("0.0")+","+
                            l.Bounds.Width.ToString("0.0")+","+
                            l.Bounds.Height.ToString("0.0")+"]"+value;
                    }));
                    string signature=(warning?"1":"0")+"|"+detail;
                    long now=DateTime.UtcNow.Ticks;
                    if(!String.Equals(signature,lastProgressWarningProbeSignature,
                        StringComparison.Ordinal)||now-lastProgressWarningProbeUtcTicks>
                        TimeSpan.FromSeconds(2).Ticks)
                    {
                        lastProgressWarningProbeSignature=signature;
                        lastProgressWarningProbeUtcTicks=now;
                        string caller="unknown";
                        try
                        {
                            var frame=new System.Diagnostics.StackTrace(1,false).GetFrame(0);
                            if(frame!=null&&frame.GetMethod()!=null)caller=frame.GetMethod().Name;
                        }
                        catch(Exception){}
                        string record=DateTime.UtcNow.ToString("o")+
                            " progress-warning-probe decision="+(warning?"BLOCK":"ALLOW")+
                            " candidate="+candidate+" caller="+caller+
                            " totalLines="+lines.Count+" centralLines="+visible.Length+
                            " excludedLines="+(lines.Count-visible.Length)+
                            " centralText="+text+" allText="+allText+
                            " ocr="+detail+Environment.NewLine;
                        File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            "case20-launch-flow.log"),record,Encoding.UTF8);
                    }
                }
            }
            catch(Exception){/* Diagnostics must never weaken the warning gate. */}
            return warning;
        }
        static bool SamePhysicalLabel(RectangleF first,RectangleF second)
        {
            var intersection=RectangleF.Intersect(first,second);
            float smaller=Math.Min(first.Width*first.Height,second.Width*second.Height);
            return smaller>0&&intersection.Width*intersection.Height>=smaller*.75f&&
                Math.Abs(first.Left+first.Width/2-second.Left-second.Width/2)<=8&&
                Math.Abs(first.Top+first.Height/2-second.Top-second.Height/2)<=8;
        }
        internal static bool UniquePhysicalLabel(IEnumerable<CcmOcrLine> lines,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            var candidates=lines.Where(l=>l.Bounds.Width>=8&&l.Bounds.Height>=6&&
                l.Bounds.Left>=0&&l.Bounds.Right<=1280&&l.Bounds.Top>=0&&
                l.Bounds.Bottom<=720).ToArray();
            if(candidates.Length==0)return false;
            var first=candidates[0].Bounds;
            if(candidates.Any(l=>!SamePhysicalLabel(first,l.Bounds)))return false;
            bounds=first;return true;
        }
        internal static bool TryMissionDifficulty(List<CcmOcrLine> lines,
            out CcmDifficulty difficulty,out string observedText,out RectangleF bounds)
        {
            difficulty=CcmDifficulty.Unspecified;observedText=null;bounds=RectangleF.Empty;
            if(lines==null)return false;
            var candidates=lines.Select(line=>{
                string text=CcmMenuOcr.Compact(line.Text);
                CcmDifficulty value=text=="난이도:쉬움"?CcmDifficulty.Easy:
                    text=="난이도:보통"?CcmDifficulty.Normal:
                    text=="난이도:어려움"?CcmDifficulty.Hard:
                    text=="난이도:아주어려움"?CcmDifficulty.Brutal:
                    CcmDifficulty.Unspecified;
                return new {Line=line,Value=value};
            }).Where(x=>x.Value!=CcmDifficulty.Unspecified).ToArray();
            if(candidates.Length==0||candidates.Select(x=>x.Value).Distinct().Count()!=1||
                !UniquePhysicalLabel(candidates.Select(x=>x.Line),out bounds))return false;
            difficulty=candidates[0].Value;
            observedText=candidates[0].Line.Text;
            return true;
        }
        internal static bool MatchesRequestedMissionDifficulty(
            CcmDifficulty observed,CcmDifficulty requested)
        {
            return observed!=CcmDifficulty.Unspecified&&
                (requested==CcmDifficulty.Unspecified||observed==requested);
        }
        // Both the actual gold Confirm border and blue Cancel border must
        // be visible. A count of isolated gold pixels is not sufficient.
        static bool ButtonHorizontalBorders(Bitmap image,RectangleF label,float gap,bool gold)
        {
            if(image==null||gap<35||gap>145)return false;
            float sx=image.Width/1280f,sy=image.Height/720f;
            float cx=label.Left+label.Width/2,cy=label.Top+label.Height/2;
            float half=gap*.8f*CcmMenuOcr.CanonicalHorizontalStretch(image);
            if(cx-half<0||cx+half>=1280||cy-gap*.29f<0||cy+gap*.29f>=720)return false;
            Func<Color,bool> color=p=>gold?
                p.R>90&&p.G>45&&p.B<90&&p.R>p.B*1.65:
                p.B>110&&p.G>65&&p.B>p.R*1.45;
            for(int side=-1;side<=1;side+=2)
            {
                bool found=false;
                for(float dy=gap*.12f;dy<=gap*.29f;dy+=.5f)
                {
                    int good=0;
                    for(int i=0;i<61;i++)
                    {
                        int x=(int)((cx-half+half*2*i/60f)*sx);
                        int y=(int)((cy+side*dy)*sy);
                        if(color(image.GetPixel(x,y)))good++;
                    }
                    if(good>=45){found=true;break;}
                }
                if(!found)return false;
            }
            return true;
        }
        internal static bool DamagedShortcutCaption(string text,string caption)
        {
            string value=CcmMenuOcr.Compact(text);
            if(!value.StartsWith(caption,StringComparison.Ordinal))return false;
            string suffix=value.Substring(caption.Length);
            // The caption is intact. Only the tiny shortcut glyph/brackets
            // may be damaged; never accept another word after the caption.
            return suffix.Length>=2&&suffix.Length<=6&&
                (suffix[0]=='['||suffix[0]=='('||suffix[0]=='〔')&&
                suffix.All(c=>"o0c口미디1[]()〔〕『』".IndexOf(c)>=0);
        }
        internal static bool TryDifficultyGoldButton(Bitmap image,RectangleF[] rows,
            RectangleF cancel,out RectangleF target)
        {
            target=RectangleF.Empty;
            if(image==null||rows==null||rows.Length!=4||cancel.IsEmpty)return false;
            float gap=rows[1].Top-rows[0].Top;
            if(gap<35||gap>145)return false;
            float horizontal=CcmMenuOcr.CanonicalHorizontalStretch(image);
            int left=Math.Max(0,(int)Math.Floor(rows[0].Left-gap*horizontal));
            int right=Math.Min(1280,(int)Math.Ceiling(cancel.Left));
            int top=Math.Max(0,(int)Math.Floor(rows[3].Bottom+gap*.35f));
            int bottom=Math.Min(720,(int)Math.Ceiling(rows[3].Bottom+gap*1.6f));
            int width=right-left,height=bottom-top;if(width<=0||height<=0)return false;
            var ink=new bool[width*height];var visited=new bool[ink.Length];
            float sx=image.Width/1280f,sy=image.Height/720f;
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
            {
                Color pixel=image.GetPixel(Math.Min(image.Width-1,(int)((left+x+.5)*sx)),
                    Math.Min(image.Height-1,(int)((top+y+.5)*sy)));
                ink[y*width+x]=pixel.R>90&&pixel.G>45&&pixel.B<90&&pixel.R>pixel.B*1.65;
            }
            var queue=new int[ink.Length];var found=new List<CcmOcrLine>();
            for(int first=0;first<ink.Length;first++)
            {
                if(!ink[first]||visited[first])continue;
                int head=0,tail=0;queue[tail++]=first;visited[first]=true;
                int minX=width,maxX=-1,minY=height,maxY=-1;
                while(head<tail)
                {
                    int index=queue[head++],x=index%width,y=index/width;
                    minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                    foreach(int next in new[]{x>0?index-1:-1,x+1<width?index+1:-1,
                        y>0?index-width:-1,y+1<height?index+width:-1})
                    {
                        if(next<0||visited[next]||!ink[next])continue;
                        visited[next]=true;queue[tail++]=next;
                    }
                }
                int w=maxX-minX+1,h=maxY-minY+1;
                if(w<gap*1.4f*horizontal||w>gap*3.2f*horizontal||h<gap*.15f||h>gap*.8f)continue;
                var center=new RectangleF(left+(minX+maxX)/2f-20*horizontal,
                    top+(minY+maxY)/2f-5,40*horizontal,10);
                if(ButtonHorizontalBorders(image,center,gap,true))
                    found.Add(new CcmOcrLine {Text="observed-gold-button",Bounds=center});
            }
            return UniquePhysicalLabel(found,out target);
        }
        internal static bool TryDifficultyConfirmationTarget(Bitmap image,List<CcmOcrLine> lines,
            string slot,CcmDifficulty requested,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;RectangleF[] rows;
            if(image==null||lines==null||IsProgressWarning(lines)||
                !TryLiveDifficultyRows(lines,out rows))return false;
            int wanted=Array.IndexOf(new[]{CcmDifficulty.Easy,CcmDifficulty.Normal,
                CcmDifficulty.Hard,CcmDifficulty.Brutal},requested);
            if(wanted<0||ObserveDifficultyIndicator(image,rows)!=wanted||
                !DifficultyModalFamilyMatches(lines,slot,rows[0]))return false;
            float gap=rows[1].Top-rows[0].Top;
            Func<CcmOcrLine,bool> lower=l=>l.Bounds.Top>rows[3].Bottom&&
                l.Bounds.Top-rows[3].Bottom<gap*1.45f;
            var cancels=lines.Where(l=>(new[]{"취소","취소[c]","취소(c)","취소[디"}
                .Contains(CcmMenuOcr.Compact(l.Text))||DamagedShortcutCaption(l.Text,"취소"))&&
                lower(l)&&ButtonHorizontalBorders(image,l.Bounds,gap,false)).ToArray();
            RectangleF cancel,ok;
            // The same blue button may be read as both the bare caption
            // and caption+shortcut. Their centers differ by shortcut width.
            // Coalesce only the exact contained prefix at the same left edge;
            // separate buttons and conflicting full captions stay ambiguous.
            var fullCancels=cancels.Where(l=>CcmMenuOcr.Compact(l.Text)!="취소").ToArray();
            cancels=cancels.Where(l=>CcmMenuOcr.Compact(l.Text)!="취소"||
                !fullCancels.Any(f=>SameCancelCaptionPrefix(l.Bounds,f.Bounds,
                    CcmMenuOcr.CanonicalHorizontalStretch(image)))).ToArray();
            if(!UniquePhysicalLabel(cancels,out cancel))return false;
            // The complete family/difficulty/selection proof above identifies
            // this modal. Locate its unique actual gold button, not a guessed
            // coordinate or an OCR shortcut alias. Blue Cancel is independently
            // proved; callers still require two fresh identical target frames.
            if(!TryDifficultyGoldButton(image,rows,cancel,out ok))return false;
            float dx=cancel.Left+cancel.Width/2-ok.Left-ok.Width/2;
            float horizontal=CcmMenuOcr.CanonicalHorizontalStretch(image);
            if(dx<gap*1.5f*horizontal||dx>gap*2.8f*horizontal||Math.Abs(ok.Top-cancel.Top)>gap*.12f||
                ok.Left<rows[0].Left||cancel.Left<=ok.Right)return false;
            bounds=ok;return true;
        }
        internal static bool SameCancelCaptionPrefix(RectangleF bare,RectangleF full,float horizontal)
        {
            if(horizontal<=0||bare.Width<8||bare.Height<6||full.Width<=bare.Width||
                Math.Abs(bare.Left-full.Left)>3*horizontal||
                Math.Abs(bare.Top+bare.Height/2-full.Top-full.Height/2)>3)return false;
            var overlap=RectangleF.Intersect(bare,full);
            return overlap.Width*overlap.Height>=bare.Width*bare.Height*.90f;
        }
        static bool DifficultyModalFamilyMatches(List<CcmOcrLine> lines,string slot,RectangleF firstRow)
        {
            string family=slot=="wol"?"자유의날개":slot=="hots"?"군단의심장":
                slot=="lotv"?"공허의유산":slot=="nco"?"노바비밀작전":null;
            if(family==null||CcmMenuOcr.CampaignSelectorTitleCount(lines)!=1)return false;
            RectangleF familyBounds;
            return UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)==family),
                out familyBounds)&&familyBounds.Right<firstRow.Left;
        }
        // Historical actual SC2 loading frames show the same bottom prompt
        // above/below a completed blue or gold progress bar. This is a
        // positive screen observation, not "unknown = loading".
        internal static bool TryLoadingReadyTarget(Bitmap image,List<CcmOcrLine> lines,
            out RectangleF bounds)
        { return TryLoadingReadyTargetCore(image,lines,out bounds,false); }
        static bool TryLoadingReadyTargetCore(Bitmap image,List<CcmOcrLine> lines,
            out RectangleF bounds,bool allowPinnedNarrativeGreen)
        {
            bounds=RectangleF.Empty;
            if(image==null||lines==null||IsProgressWarning(lines)||
                HasBlockingMenuDialog(lines)||CcmMenuOcr.IsNavigation(lines))return false;
            RectangleF prompt;
            if(!UniquePhysicalLabel(lines.Where(l=>{
                string t=CcmMenuOcr.Compact(l.Text).TrimEnd('.');
                return t=="버튼을누르면계속됩니다"||t=="버든을누르면계속됩니다"||
                    allowPinnedNarrativeGreen&&new[]{"버본을누르면계속됨니다","버본을누르면계속됩니다",
                        "버튼을누르면계속됨니다","버든을누르면계속됨니다"}.Contains(t);
            }),out prompt)||prompt.Top<630||prompt.Width<80)return false;
            float cx=prompt.Left+prompt.Width/2;
            float half=prompt.Width*2.2f;
            if(cx-half<0||cx+half>=1280)return false;
            float sx=image.Width/1280f,sy=image.Height/720f;
            for(float y=prompt.Top-prompt.Height*2.4f;y<=prompt.Top-prompt.Height*.8f;y+=1)
            {
                if(y<0||y>=720)continue;
                int blue=0,gold=0,green=0;
                for(int i=0;i<101;i++)
                {
                    var c=image.GetPixel((int)((cx-half+half*2*i/100f)*sx),(int)(y*sy));
                    if(c.B>120&&c.G>65&&c.B>c.R*1.45)blue++;
                    if(c.R>100&&c.G>45&&c.B<100&&c.R>c.B*1.45)gold++;
                    if(allowPinnedNarrativeGreen&&c.G>110&&c.G>c.R*1.7&&c.G>c.B*1.25)green++;
                }
                if(blue>=85||gold>=85||green>=85){bounds=prompt;return true;}
            }
            return false;
        }
        internal sealed class LoadingProgressSample
        {
            internal RectangleF Hint;
            internal string Text;
            internal int FillPercent,ColorKind;
        }
        static bool TryNarrativeCampaignLoadingCard(List<CcmOcrLine> lines,
            out RectangleF title,out string text)
        {
            title=RectangleF.Empty;text=null;
            if(lines==null)return false;
            // Actual Nova starts place this card higher than LotV. Its fixed
            // heading is sometimes read as 비일; accept that exact OCR variant
            // only here, with a unique centered title and narrative paragraphs.
            var familyTitles=lines.Where(l=>new[]{"자유의날개","군단의심장",
                "공허의유산","노바비밀작전","노바비일작전","프롤로그","Prologue"}
                .Contains(CcmMenuOcr.Compact(l.Text))).ToArray();
            var headings=familyTitles.Where(l=>l.Bounds.Top>=95&&l.Bounds.Bottom<=265&&
                l.Bounds.Width>=60&&l.Bounds.Width<=260&&
                Math.Abs(l.Bounds.Left+l.Bounds.Width/2-640)<=35).ToArray();
            if(!UniquePhysicalLabel(headings,out title))return false;
            RectangleF narrativeHeading=title;
            if(familyTitles.Any(l=>!SamePhysicalLabel(l.Bounds,narrativeHeading))||
                lines.Count(l=>l.Bounds.Top>=narrativeHeading.Bottom+20&&
                    l.Bounds.Bottom<=narrativeHeading.Bottom+260&&
                    l.Bounds.Left>=250&&l.Bounds.Right<=1030&&l.Bounds.Width>=150&&
                    l.Bounds.Height>=8&&l.Bounds.Height<=25&&
                    CcmMenuOcr.Compact(l.Text).Length>=12)<2)return false;
            text="narrative:"+CcmMenuOcr.Compact(headings[0].Text);
            return true;
        }
        // Classification only, after a real request with an exact process/HWND
        // witness. Mod-authored headings need not be a hardcoded family name.
        internal static bool TryPinnedNarrativeLoadingCard(List<CcmOcrLine> lines,
            out RectangleF title,out string text)
        {
            title=RectangleF.Empty;text=null;
            if(lines==null || IsProgressWarning(lines) || HasBlockingMenuDialog(lines) ||
                CcmMenuOcr.IsNavigation(lines) || CcmMenuOcr.IsDifficulty(lines))return false;
            var headings=lines.Where(l=>l.Bounds.Top>=95&&l.Bounds.Bottom<=265&&
                l.Bounds.Width>=45&&l.Bounds.Width<=500&&l.Bounds.Height>=8&&l.Bounds.Height<=48&&
                Math.Abs(l.Bounds.Left+l.Bounds.Width/2-640)<=40&&
                CcmMenuOcr.Compact(l.Text).Length>=2&&CcmMenuOcr.Compact(l.Text).Length<=40).ToArray();
            foreach(var heading in headings) {
                var h=heading.Bounds;
                if(lines.Count(l=>l.Bounds.Top>=h.Bottom+20&&l.Bounds.Bottom<=h.Bottom+260&&
                    l.Bounds.Left>=250&&l.Bounds.Right<=1030&&l.Bounds.Width>=150&&
                    l.Bounds.Height>=8&&l.Bounds.Height<=25&&CcmMenuOcr.Compact(l.Text).Length>=12)<2)continue;
                if(!title.IsEmpty)return false;
                title=h;text="pinned-narrative:"+CcmMenuOcr.Compact(heading.Text);
            }
            return !title.IsEmpty;
        }
        static LoadingProgressSample ReadPinnedNarrativeTrack(Bitmap image,List<CcmOcrLine> lines)
        {
            RectangleF title;string text;
            if(image==null || !TryPinnedNarrativeLoadingCard(lines,out title,out text))return null;
            return ReadPartialLoadingTrack(image,title,text,677,697,false,true) ??
                ReadPartialLoadingTrack(image,title,text,677,697,true,true);
        }
        // A partial track is only a candidate: the observer requires two
        // separately captured matching loading cards. Full bars, ready
        // prompts, HUDs and unknown transitions are not loading-start proof.
        // No input target is derived from this classification.
        internal static LoadingProgressSample ReadLoadingProgressCandidate(
            Bitmap image,List<CcmOcrLine> lines)
        {
            if(image==null||image.Width<640||image.Height<360||lines==null||
                CcmMenuOcr.IsNavigation(lines)||CcmMenuOcr.IsDifficulty(lines)||
                IsProgressWarning(lines)||HasBlockingMenuDialog(lines)||TryMissionHud(lines))
                return null;
            if(lines.Any(l=>{
                string t=CcmMenuOcr.Compact(l.Text);
                return t.Contains("누르면계속")||t.Contains("계속됩니다");
            }))return null;
            RectangleF narrativeTitle;string narrativeText;
            if(TryNarrativeCampaignLoadingCard(lines,out narrativeTitle,out narrativeText))
                // R88b's actual partial LotV frames have this card before
                // the hint panel appears. The title is an anchor only; the
                // lower partial blue/gold track must independently match.
                return ReadPartialLoadingTrack(image,narrativeTitle,narrativeText,677,693);
            if(CcmMenuOcr.CampaignSelectorTitleCount(lines)!=0)return null;
            var hints=lines.Where(l=>l.Bounds.Top>=630&&l.Bounds.Bottom<=670&&
                l.Bounds.Width>=55&&l.Bounds.Height>=6&&l.Bounds.Height<=24&&
                l.Bounds.Left>=390&&l.Bounds.Right<=890&&
                Math.Abs(l.Bounds.Left+l.Bounds.Width/2-640)<=22&&
                CcmMenuOcr.Compact(l.Text).Length>=8).ToArray();
            RectangleF hint;
            if(!UniquePhysicalLabel(hints,out hint))return null;
            string hintText=CcmMenuOcr.Compact(hints[0].Text);
            if(hints.Any(l=>CcmMenuOcr.Compact(l.Text)!=hintText))return null;
            // Mission loading cards have narrative text above the hint, not
            // just an isolated progress-like line on an arbitrary image.
            if(!lines.Any(l=>l.Bounds.Top<300&&l.Bounds.Width>=95&&
                l.Bounds.Height>=8&&CcmMenuOcr.Compact(l.Text).Length>=12))return null;
            float sx=image.Width/1280f,sy=image.Height/720f;
            Func<float,float,Color> at=(x,y)=>image.GetPixel(
                (int)Math.Round(x*sx),(int)Math.Round(y*sy));
            float cx=hint.Left+hint.Width/2;
            // Reject a screen without the actual dark, blue-bordered hint panel.
            int border=0;
            for(int i=0;i<21;i++)
            {
                float x=cx-220+22*i;
                bool top=false,bottom=false;
                for(int d=0;d<=3;d++)
                {
                    Color a=at(x,hint.Top-8+d),b=at(x,hint.Bottom+4+d);
                    top|=a.B>=45&&a.B>a.R*1.65&&a.G>a.R*1.2;
                    bottom|=b.B>=45&&b.B>b.R*1.65&&b.G>b.R*1.2;
                }
                if(top&&bottom)border++;
            }
            if(border<14)return null;
            return ReadPartialLoadingTrack(image,hint,hintText,hint.Top+30,
                Math.Min(hint.Top+39,697));
        }
        // Save loads use the planet loading screen: no narrative title,
        // a one/two-line blue-bordered hint panel, and a partial GREEN track.
        // This alternative is eligible only after an exact pinned Save Load.
        internal static LoadingProgressSample ReadLoadingProgressForRequest(
            Bitmap image,List<CcmOcrLine> lines,bool saveLoadDispatched)
        {
            var ordinary=ReadLoadingProgressCandidate(image,lines);
            if(ordinary!=null||!saveLoadDispatched)return ordinary;
            if(image==null||image.Width<640||image.Height<360||lines==null||
                CcmMenuOcr.IsNavigation(lines)||CcmMenuOcr.IsDifficulty(lines)||
                IsProgressWarning(lines)||HasBlockingMenuDialog(lines)||TryMissionHud(lines))return null;
            // Nova's first map also uses a green track with the narrative
            // title/card. Keep this alternative inside exact-request eligibility.
            RectangleF narrativeTitle;string narrativeText;
            if(TryNarrativeCampaignLoadingCard(lines,out narrativeTitle,out narrativeText))
                return ReadPartialLoadingTrack(image,narrativeTitle,narrativeText,677,697,true);
            if(CcmMenuOcr.CampaignSelectorTitleCount(lines)!=0)return null;
            var hints=lines.Where(l=>l.Bounds.Top>=625&&l.Bounds.Bottom<=670&&
                l.Bounds.Height>=6&&l.Bounds.Height<=24&&l.Bounds.Left>=280&&
                l.Bounds.Right<=1000&&CcmMenuOcr.Compact(l.Text).Length>=4).ToArray();
            if(hints.Length<1||hints.Length>2)return null;
            RectangleF hint=hints.Select(l=>l.Bounds).Aggregate(RectangleF.Union);
            if(hint.Width<200||hint.Width>650||hint.Height>28||
                Math.Abs(hint.Left+hint.Width/2-640)>25||
                hints.Max(l=>CcmMenuOcr.Compact(l.Text).Length)<14)return null;
            float sx=image.Width/1280f,sy=image.Height/720f;
            float cx=hint.Left+hint.Width/2;
            int border=0;
            for(int i=0;i<21;i++)
            {
                int x=(int)Math.Round((cx-220+22*i)*sx);
                bool top=false,bottom=false;
                for(int d=3;d<=12;d++)
                {
                    Color a=image.GetPixel(x,(int)Math.Round((hint.Top-d)*sy)),
                        b=image.GetPixel(x,(int)Math.Round((hint.Bottom+d)*sy));
                    top|=a.B>=45&&a.B>a.R*1.65&&a.G>a.R*1.2;
                    bottom|=b.B>=45&&b.B>b.R*1.65&&b.G>b.R*1.2;
                }
                if(top&&bottom)border++;
            }
            if(border<17)return null;
            return ReadPartialLoadingTrack(image,hint,
                "save:"+String.Join("|",hints.OrderBy(l=>l.Bounds.Top)
                    .Select(l=>CcmMenuOcr.Compact(l.Text))),677,697,true);
        }
        static LoadingProgressSample ReadPartialLoadingTrack(Bitmap image,
            RectangleF anchor,string text,float firstY,float lastY,bool saveGreen=false,bool allowFull=false)
        {
            float sx=image.Width/1280f,sy=image.Height/720f;
            float cx=anchor.Left+anchor.Width/2;
            if(cx-325<0||cx+325>=1280||firstY<0||lastY>=720)return null;
            int kind=0,fill=0,streak=0;
            for(float py=firstY;py<=lastY;py++)
            {
                int[] row=new int[101];
                for(int i=0;i<row.Length;i++)
                {
                    Color c=image.GetPixel((int)Math.Round((cx-325+650*i/100f)*sx),
                        (int)Math.Round(py*sy));
                    row[i]=saveGreen?
                        (c.G>110&&c.G>c.R*1.7&&c.G>c.B*1.25?3:0):
                        c.B>120&&c.G>65&&c.B>c.R*1.45?1:
                        c.R>100&&c.G>45&&c.B<100&&c.R>c.B*1.45?2:0;
                }
                int k=row[0],end=0;
                while(end<row.Length&&row[end]==k&&k!=0)end++;
                // A visible partial fill must start at the left, end well
                // before the right, and leave a dark/unfilled tail.
                bool partial=k!=0&&end>=12&&(end<=84 || allowFull)&&
                    (end>=98&&allowFull || row.Skip(end+3).Count(v=>v==k)<=3);
                if(!partial){streak=0;continue;}
                if(k==kind&&Math.Abs(end-fill)<=3)streak++;
                else{kind=k;fill=end;streak=1;}
                if(streak>=3)return new LoadingProgressSample{
                    Hint=anchor,Text=text,FillPercent=fill,ColorKind=kind};
            }
            return null;
        }
        internal static bool LoadingProgressAdvanced(LoadingProgressSample before,
            LoadingProgressSample after)
        {
            return before!=null&&after!=null&&before.ColorKind==after.ColorKind&&
                before.Text==after.Text&&SamePhysicalLabel(before.Hint,after.Hint)&&
                after.FillPercent-before.FillPercent>=5;
        }
        internal static bool SameLoadingScreenObservedTwice(LoadingProgressSample before,
            LoadingProgressSample after)
        {
            return before!=null&&after!=null&&before.ColorKind==after.ColorKind&&
                before.Text==after.Text&&SamePhysicalLabel(before.Hint,after.Hint);
        }
        static List<CcmOcrLine> ReadMissionLines(Bitmap image)
        { return ExtendMissionLines(image,CcmMenuOcr.Read(image)); }
        static List<CcmOcrLine> ExtendMissionLines(Bitmap image,List<CcmOcrLine> lines)
        {
            if(TryMissionHud(lines)||CcmMenuOcr.IsNavigation(lines)||
                CcmMenuOcr.IsDifficulty(lines)||IsProgressWarning(lines)||HasBlockingMenuDialog(lines))
                return lines;
            RectangleF loadingTitle;string loadingText;
            if(TryNarrativeCampaignLoadingCard(lines,out loadingTitle,out loadingText))return lines;
            // Whole-frame OCR omitted every small HUD label in the recorded
            // LotV tutorial frame. Read only the two fixed HUD caption bands
            // at higher scale; the resulting labels retain physical bounds.
            // Loading cards keep their inexpensive full-frame path.
            if(lines.Any(l=>{
                string t=CcmMenuOcr.Compact(l.Text);
                return t.Contains("누르면계속")||t.Contains("계속됩니다")||
                    l.Bounds.Top>=630&&l.Bounds.Bottom<=670&&l.Bounds.Width>=300&&
                    Math.Abs(l.Bounds.Left+l.Bounds.Width/2-640)<=25;
            }))return lines;
            foreach(var area in new[]{new Rectangle(0,470,300,100),
                new Rectangle(160,495,120,60),new Rectangle(1100,480,180,130)})
                foreach(var line in CcmMenuOcr.ReadPanel(image,area,area.X==160?4.0:2.0))
                    if(!lines.Any(old=>CcmMenuOcr.Compact(old.Text)==CcmMenuOcr.Compact(line.Text)&&
                        SamePhysicalLabel(old.Bounds,line.Bounds)))lines.Add(line);
            return lines;
        }
        internal static bool TryMissionHud(List<CcmOcrLine> lines)
        {
            if(lines==null||IsProgressWarning(lines)||HasBlockingMenuDialog(lines)||
                CcmMenuOcr.IsNavigation(lines)||CcmMenuOcr.CampaignSelectorTitleCount(lines)!=0)
                return false;
            var objectives=lines.Where(l=>l.Bounds.Top<160&&l.Bounds.Left<320&&
                CcmMenuOcr.Compact(l.Text).EndsWith("주목표",StringComparison.Ordinal)).ToArray();
            // The first LotV mission initially shows the F2 tutorial instead
            // of the objective header. Its F1/F2 controls, running-clock label
            // and bottom-right menu are still distinct mission HUD evidence.
            if(objectives.Length!=1)
            {
                RectangleF f1=RectangleF.Empty,f2=RectangleF.Empty,
                    menuChrome=RectangleF.Empty,clock=RectangleF.Empty,tutorial=RectangleF.Empty;
                bool anchors=UniquePhysicalLabel(lines.Where(l=>
                    new[]{"f1","fi"}.Contains(CcmMenuOcr.Compact(l.Text))&&
                    l.Bounds.Left<100&&l.Bounds.Top>450),out f1)&&
                    // "예뉴" is the observed 1280px OCR of the actual Menu
                    // caption in the R85 HUD capture. This alias classifies
                    // HUD context only; it never authorizes a menu click.
                    UniquePhysicalLabel(lines.Where(l=>new[]{"메뉴","예뉴"}.Contains(CcmMenuOcr.Compact(l.Text))&&
                    l.Bounds.Left>900&&l.Bounds.Top>450),out menuChrome);
                if(!anchors)return false;
                bool f2Caption=UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="f2"&&
                    l.Bounds.Left<140&&l.Bounds.Top>450),out f2)&&
                    f2.Left>f1.Left&&f2.Left-f1.Left<100&&Math.Abs(f1.Top-f2.Top)<16;
                // The actual R89 tutorial flashes its F2 button: alternating
                // frames retain F1/clock/menu but omit that small caption.
                // Its distinct central F2 selection prompt is independent
                // positive HUD context, never permission to skip F2 testing.
                bool f2Tutorial=UniquePhysicalLabel(lines.Where(l=>{
                    string t=CcmMenuOcr.Compact(l.Text);
                    return l.Bounds.Top>=90&&l.Bounds.Bottom<=190&&
                        l.Bounds.Left>=350&&l.Bounds.Right<=1000&&l.Bounds.Width>=180&&
                        t.StartsWith("f2",StringComparison.Ordinal)&&t.Contains("부대")&&
                        t.Contains("유닛")&&t.Contains("선택");
                }),out tutorial);
                return (f2Caption||f2Tutorial)&&
                    UniquePhysicalLabel(lines.Where(l=>
                        Regex.IsMatch(CcmMenuOcr.Compact(l.Text),@"\A[0-9]{1,3}:[0-5][0-9]\z")&&
                        l.Bounds.Left>100&&l.Bounds.Right<320&&
                        Math.Abs(l.Bounds.Top-f1.Top)<35),out clock);
            }
            var title=objectives[0].Bounds;
            RectangleF menu;
            return lines.Any(l=>l.Bounds.Top>title.Bottom&&l.Bounds.Top-title.Bottom<80&&
                    l.Bounds.Left<350&&l.Bounds.Width>=25&&l.Bounds.Height>=6)&&
                UniquePhysicalLabel(lines.Where(l=>CcmMenuOcr.Compact(l.Text)=="메뉴"&&
                    l.Bounds.Left>800&&l.Bounds.Top>350),out menu);
        }
        internal static void DispatchOneShotForCase20(ref bool attempted,Action verify,Action dispatch)
        {
            if(attempted||verify==null||dispatch==null)
                throw new IOException("이미 시작 입력을 시도했거나 검증되지 않은 요청입니다.");
            verify();
            // A queue failure may occur after DOWN. Set before dispatch;
            // no caller may repeat this start/ready action on uncertainty.
            attempted=true;
            try {dispatch();}
            catch(InputNotDispatchedException)
            {
                // No DOWN was queued: release this reservation, not a sent
                // request. Every other failure retains the one-shot latch.
                attempted=false;throw;
            }
        }
        static int ReadMissionClock(Bitmap image,List<CcmOcrLine> lines)
        {
            if(!TryMissionHud(lines))return -1;
            // Read-only HUD crop from actual F1 / menu labels. Do not
            // interpret arbitrary resource digits as the elapsed clock.
            var anchors=lines.Where(l=>(CcmMenuOcr.Compact(l.Text)=="f1"||
                CcmMenuOcr.Compact(l.Text)=="fi")&&l.Bounds.Left<100&&
                l.Bounds.Top>350).ToArray();
            if(anchors.Length!=1)return -1;
            var anchor=anchors[0].Bounds;
            var observedClock=lines.Where(l=>l.Bounds.Left>100&&l.Bounds.Right<320&&
                Math.Abs(l.Bounds.Top-anchor.Top)<35&&
                Regex.IsMatch(CcmMenuOcr.Compact(l.Text),@"\A[0-9]{1,3}:[0-5][0-9]\z"))
                .Select(l=>CcmMenuOcr.Compact(l.Text)).Distinct().ToArray();
            if(observedClock.Length==1)
            {
                string[] clockParts=observedClock[0].Split(':');
                return Int32.Parse(clockParts[0],CultureInfo.InvariantCulture)*60+
                    Int32.Parse(clockParts[1],CultureInfo.InvariantCulture);
            }
            int x=(int)Math.Round(anchor.Left+anchor.Height*17.5f);
            int y=(int)Math.Round(anchor.Top-anchor.Height*3.2f);
            int w=(int)Math.Round(anchor.Height*12);
            int h=(int)Math.Round(anchor.Height*6.7f);
            if(x<0||y<0||x+w>1280||y+h>720||w<40||h<20)return -1;
            var detail=CcmMenuOcr.ReadPanel(image,new Rectangle(x,y,w,h));
            var values=new List<int>();
            foreach(var line in detail)
            {
                string[] parts=CcmMenuOcr.Compact(line.Text).Split(':');
                int minutes,seconds;
                if(parts.Length!=2||parts[0].Length<1||parts[0].Length>3||
                    parts[1].Length!=2||parts.Any(p=>p.Any(c=>c<'0'||c>'9'))||
                    !Int32.TryParse(parts[0],out minutes)||!Int32.TryParse(parts[1],out seconds)||
                    seconds>=60)continue;
                values.Add(minutes*60+seconds);
            }
            return values.Distinct().Count()==1?values[0]:-1;
        }
        static Rectangle MissionControlPanelBounds(Bitmap image)
        {
            if(image==null||image.Width<640||image.Height<360)return Rectangle.Empty;
            float sx=image.Width/1280f,sy=image.Height/720f;
            int left=(int)Math.Round(250*sx),top=(int)Math.Round(500*sy);
            int right=(int)Math.Round(930*sx),bottom=(int)Math.Round(710*sy);
            var bounds=Rectangle.FromLTRB(left,top,right,bottom);
            return bounds.Left>=0&&bounds.Top>=0&&bounds.Right<=image.Width&&
                bounds.Bottom<=image.Height?bounds:Rectangle.Empty;
        }
        internal static double MissionControlPanelDelta(Bitmap before,Bitmap after)
        {
            if(before==null||after==null||before.Width!=after.Width||before.Height!=after.Height)
                return 1.0;
            Rectangle region=MissionControlPanelBounds(before);
            if(region.IsEmpty)return 1.0;
            int changed=0,total=0;
            for(int y=region.Top;y<region.Bottom;y+=3)
            for(int x=region.Left;x<region.Right;x+=3)
            {
                Color a=before.GetPixel(x,y),b=after.GetPixel(x,y);
                int delta=Math.Max(Math.Abs(a.R-b.R),Math.Max(
                    Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));
                if(delta>=32)changed++;
                total++;
            }
            return total==0?1.0:(double)changed/total;
        }
        static double MissionRegionDelta(Bitmap before,Bitmap after,Rectangle region)
        {
            if(before==null||after==null||before.Size!=after.Size||
                region.Width<=0||region.Height<=0||region.Left<0||region.Top<0||
                region.Right>before.Width||region.Bottom>before.Height)return 0;
            int changed=0,total=0;
            for(int y=region.Top;y<region.Bottom;y+=2)
                for(int x=region.Left;x<region.Right;x+=2)
                {
                    Color a=before.GetPixel(x,y),b=after.GetPixel(x,y);
                    int delta=Math.Max(Math.Abs(a.R-b.R),Math.Max(
                        Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));
                    if(delta>=28)changed++;
                    total++;
                }
            return total==0?0:(double)changed/total;
        }
        internal static Point MissionMinimapMoveTarget()
        {return new Point(120,640);}
        internal static bool MissionMovementVisualEvidence(double minimapDelta,
            double battlefieldDelta)
        {return minimapDelta>=0.003&&battlefieldDelta>=0.006;}
        internal static bool CanInferSaveLoadReadyFromHudClock(bool saveLoadDispatched,
            bool loadingStartObserved,bool missionHudObserved,bool missionClockAdvancing)
        {return saveLoadDispatched&&loadingStartObserved&&missionHudObserved&&missionClockAdvancing;}
        internal static bool MissionObservationMayResume(bool foregroundMatches,
            bool minimized,string activationReason,bool pointerDown)
        {
            // The OS last-input clock is global: mouse movement on another
            // monitor does not mean this pinned foreground game lost focus.
            // Observe the already-authorized request while its HWND remains
            // foreground. Every actual input still requires a fresh frame,
            // exact target hit-test, stable cursor and released pointer.
            return foregroundMatches&&!minimized&&!pointerDown&&
                (activationReason=="IDLE"||activationReason=="RECENT_INPUT");
        }
        internal static bool PinnedGameFocusReacquireAllowed(string activationReason,
            bool pointerDown)
        {
            // A Hangar launch authorizes one pinned game request, not repeated
            // foreground theft while the user is actively working elsewhere.
            // Wait for the OS idle boundary before reacquiring this HWND.
            return activationReason=="IDLE"&&!pointerDown;
        }
        // A shared-desktop foreground/idle wait is outside the active OCR
        // observation budget. Preserve time already spent; never replay input.
        internal static async Task WaitWithoutObservationBudgetAsync(
            Stopwatch budget,Func<Task> wait)
        {
            bool wasRunning=budget.IsRunning;
            budget.Stop();
            try{await wait();}
            finally{if(wasRunning)budget.Start();}
        }
        internal const int PinnedGameIdleWaitTimeoutMilliseconds=60000;
        // A user's foreground work must never be stolen by an automatic Load.
        // Keep the already-authorized Save-navigation request pending until the
        // same pinned game HWND becomes safely foregroundable; the async wait
        // yields the Hangar UI thread and still exits if the pinned game session
        // or HWND changes. Other mission/input waits remain bounded at 60s.
        internal const int SaveNavigationIdleWaitTimeoutMilliseconds=-1;
        internal static int NavigationIdleWaitTimeoutMilliseconds(bool saveLoadRequest)
        {
            // Keep an explicitly authorized Save/Load request pinned while
            // the user is active in another app. A 60-second expiry used to
            // discard the campaign-navigation request before the dedicated
            // infinite, no-input save-navigation wait could even begin.
            return saveLoadRequest?SaveNavigationIdleWaitTimeoutMilliseconds:
                PinnedGameIdleWaitTimeoutMilliseconds;
        }
        internal static bool PinnedGameIdleWaitExpired(long elapsedMilliseconds)
        {return elapsedMilliseconds>=PinnedGameIdleWaitTimeoutMilliseconds;}
        internal static bool PinnedGameIdleWaitExpired(long elapsedMilliseconds,
            int timeoutMilliseconds)
        {return timeoutMilliseconds>=0&&elapsedMilliseconds>=timeoutMilliseconds;}
        internal static bool MissionObservationExpired(long elapsedMilliseconds)
        {return elapsedMilliseconds>=300000;}
        static string SaveGameplayEvidenceFrame(Bitmap image,string prefix)
        {
            if(image==null||String.IsNullOrWhiteSpace(prefix)||
                !Regex.IsMatch(prefix,@"\Acase20-[a-z0-9-]+\z"))
                throw new IOException("실게임 증거 캡처 이름이 올바르지 않습니다.");
            string name=prefix+"-"+DateTime.UtcNow.Ticks+".png";
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                image.Save(output,System.Drawing.Imaging.ImageFormat.Png);
            using(var input=File.OpenRead(path))
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
        }
        static string MissionControlPanelHash(Bitmap image)
        {
            Rectangle region=MissionControlPanelBounds(image);
            if(region.IsEmpty)return null;
            using(var bytes=new MemoryStream())
            using(var writer=new BinaryWriter(bytes))
            {
                for(int y=region.Top;y<region.Bottom;y+=2)
                for(int x=region.Left;x<region.Right;x+=2)
                {
                    Color c=image.GetPixel(x,y);
                    writer.Write(c.R);writer.Write(c.G);writer.Write(c.B);
                }
                writer.Flush();bytes.Position=0;
                using(var sha=SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
            }
        }
        static bool DefaultF2SelectionBinding(string documentsRoot)
        {
            try
            {
                string root=String.IsNullOrWhiteSpace(documentsRoot)?
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "StarCraft II"):Path.GetFullPath(documentsRoot);
                string[] candidates={Path.Combine(root,"Variables.txt"),
                    Path.Combine(root,"StarCraft II","Variables.txt")};
                foreach(string file in candidates)
                {
                    if(!File.Exists(file)||new FileInfo(file).Length>128*1024)continue;
                    string text=File.ReadAllText(file,Encoding.UTF8);
                    if(Regex.IsMatch(text,@"(?im)^\s*hotkeyprofile\s*=\s*0_Default\s*$"))
                        return true;
                }
                return false;
            }
            catch(Exception){return false;}
        }
        static void ObserveReadOnlyLoadingWhileWaiting(string gameRoot,
            CcmGameSession pinned,IntPtr hwnd,CcmContinueNavigationResult result,
            ref LoadingProgressSample previous)
        {
            if(result.LoadingStartObserved||result.LoadingReadyObserved||result.MissionHudObserved)
            {previous=null;return;}
            RequireLaunchSession(gameRoot,pinned,hwnd);
            if(result.MissionRequestUtcTicks<=0||DateTime.UtcNow.Ticks<result.MissionRequestUtcTicks||
                !RequestWitnessMatches(result,pinned,hwnd))
                throw new IOException("읽기 전용 로딩 관찰의 요청 소유권을 확인하지 못했습니다.");
            using(var image=CaptureReadOnlyWindowScaled(hwnd,2560))
            {
                if(image==null){previous=null;return;}
                var sample=ReadLoadingProgressForRequest(image,CcmMenuOcr.Read(image),
                    result.SaveLoadInputDispatched);
                RequireLaunchSession(gameRoot,pinned,hwnd);
                if(!RequestWitnessMatches(result,pinned,hwnd))
                    throw new IOException("읽기 전용 로딩 관찰 중 요청 창이 바뀌었습니다.");
                // A repeated cached PrintWindow image is insufficient. The
                // same positive loading card must advance by at least 5% in
                // separately captured frames after this exact pinned request.
                if(LoadingProgressAdvanced(previous,sample))
                {
                    result.LoadingStartObserved=true;result.LoadingObserved=true;
                    result.LoadingStartFromReadOnlyAdvancingFrames=true;
                    result.LastObservedState="WAITING_FOREGROUND_LOADING_PROGRESS_OBSERVED";
                    TraceMenuInput("loading-progress-readonly",hwnd,
                        previous.FillPercent+"->"+sample.FillPercent+
                        ";inputEligible=false;readyAndHudRequireForeground=true");
                }
                previous=sample;
            }
        }
        internal static async Task WaitForPointerIdleCoreAsync(Func<bool> sameSession,
            Func<bool> foregroundReady,Func<Point?> readPointer,Action verify,
            CancellationToken token,int stableMilliseconds=800)
        {
            Point? previous=null;var stable=Stopwatch.StartNew();
            await CcmForegroundPause.WaitAsync(sameSession,()=>{
                Point? now=foregroundReady()?readPointer():null;
                if(!now.HasValue||!previous.HasValue||now.Value!=previous.Value)
                {previous=now;stable.Restart();return false;}
                return stable.ElapsedMilliseconds>=stableMilliseconds;
            },verify,token);
        }
        static Task WaitForPinnedPointerIdleAsync(string gameRoot,CcmGameSession pinned,IntPtr hwnd)
        {
            return WaitForPointerIdleCoreAsync(
                ()=>CcmDirectLaunch.Same(pinned,CcmDirectLaunch.Observe(gameRoot))&&GameWindow(gameRoot,pinned)==hwnd,
                ()=>GetForegroundWindow()==hwnd&&!IsIconic(hwnd)&&!PhysicalPointerButtonDown(),
                ()=>{ClientPoint point;return GetCursorPos(out point)?(Point?)new Point(point.X,point.Y):null;},
                CcmForegroundPause.CurrentRequest,CancellationToken.None);
        }
        static async Task WaitForPinnedGameForegroundAndIdleAsync(
            string gameRoot,CcmGameSession pinned,IntPtr hwnd,string stage,
            Action observeWhileWaiting=null,
            int timeoutMilliseconds=PinnedGameIdleWaitTimeoutMilliseconds)
        {
            await CcmForegroundPause.WaitAsync(
                ()=>CcmDirectLaunch.Same(pinned,CcmDirectLaunch.Observe(gameRoot))&&GameWindow(gameRoot,pinned)==hwnd,
                ()=>GetForegroundWindow()==hwnd&&!IsIconic(hwnd)&&!PhysicalPointerButtonDown(),
                CcmForegroundPause.CurrentRequest,System.Threading.CancellationToken.None);
        }

        internal static async Task<bool> VerifyMissionPlayableControlAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,
            Action verifyBeforeAction)
        {
            if(result==null||pinned==null||!result.MissionClockAdvancing||
                result.MissionControlProbeAttempted||!AppChannel.IsDevelopment)return false;
            string docs=result.MissionTelemetryBaseline==null?null:
                result.MissionTelemetryBaseline.DocumentsRoot;
            if(!DefaultF2SelectionBinding(docs))
            {
                result.MissionControlProbeFailure="기본 F2 부대 선택 단축키를 읽기 전용 Variables.txt에서 확인하지 못했습니다.";
                return false;
            }
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            Bitmap before=null;
            try
            {
                await WaitForPinnedGameForegroundAndIdleAsync(
                    gameRoot,pinned,hwnd,"mission-f2");
                RequireLaunchSession(gameRoot,pinned,hwnd);
                if(GetForegroundWindow()!=hwnd||IsIconic(hwnd)||PhysicalPointerButtonDown())
                    throw new IOException("F2 조작 시험 전에 게임 전면·최소화·포인터 상태가 안전하지 않습니다.");
                var firstStamp=ObserveCurrentForeground(hwnd);
                using(var first=CaptureScaled(hwnd,1280,firstStamp))
                {
                    if(first==null||!TryMissionHud(ReadMissionLines(first)))
                        throw new IOException("F2 조작 시험 전에 실제 임무 HUD를 확인하지 못했습니다.");
                    await Task.Delay(260);
                    var secondStamp=ObserveCurrentForeground(hwnd);
                    using(var second=CaptureScaled(hwnd,1280,secondStamp))
                    {
                        if(second==null||!TryMissionHud(ReadMissionLines(second))||
                            MissionControlPanelDelta(first,second)>0.006)
                            throw new IOException("입력 전 선택 패널이 안정적이지 않아 F2를 보내지 않았습니다.");
                        before=(Bitmap)second.Clone();
                        result.MissionControlBeforeSha256=MissionControlPanelHash(before);
                        await WaitForPinnedGameForegroundAndIdleAsync(
                            gameRoot,pinned,hwnd,"mission-f2-dispatch");
                        var dispatchStamp=ObserveCurrentForeground(hwnd);
                        using(var dispatchFrame=CaptureScaled(hwnd,1280,dispatchStamp))
                        {
                            if(dispatchFrame==null||!TryMissionHud(ReadMissionLines(dispatchFrame))||
                                MissionControlPanelDelta(second,dispatchFrame)>0.006)
                                throw new IOException("포커스 재확보 후 F2 직전 임무 HUD/선택 패널이 바뀌어 입력을 보내지 않았습니다.");
                        }
                        dispatchStamp.Require();
                        if(verifyBeforeAction!=null)verifyBeforeAction();
                        RequireLaunchSession(gameRoot,pinned,hwnd);dispatchStamp.Require();
                        // F2 selects the army in the verified default profile;
                        // it does not issue a world command or advance mission
                        // progress. The one-shot paired key path always sends
                        // key-up and is never retried on uncertainty.
                        result.MissionControlProbeAttempted=true;
                        SendF2(hwnd,dispatchStamp);
                        result.MissionControlProbeDispatched=true;
                    }
                }
                await Task.Delay(350);
                for(int attempt=0;attempt<4;attempt++)
                {
                    await WaitForPinnedGameForegroundAndIdleAsync(
                        gameRoot,pinned,hwnd,"mission-f2-observe");
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    if(GetForegroundWindow()!=hwnd||IsIconic(hwnd)||PhysicalPointerButtonDown())
                        throw new IOException("F2 조작 시험 후 게임 창·포인터 상태가 바뀌었습니다.");
                    var postStamp=ObserveCurrentForeground(hwnd);
                    using(var post=CaptureScaled(hwnd,1280,postStamp))
                    {
                        if(post==null||!TryMissionHud(ReadMissionLines(post)))
                            throw new IOException("F2 이후에도 실제 임무 HUD가 유지되는지 확인하지 못했습니다.");
                        await Task.Delay(260);
                        var stableStamp=ObserveCurrentForeground(hwnd);
                        using(var stable=CaptureScaled(hwnd,1280,stableStamp))
                        {
                            if(stable==null||!TryMissionHud(ReadMissionLines(stable)))continue;
                            double stableDelta=MissionControlPanelDelta(post,stable);
                            double changed=MissionControlPanelDelta(before,stable);
                            if(stableDelta<=0.006&&changed>=0.018)
                            {
                                stableStamp.Require();
                                result.MissionControlAfterSha256=MissionControlPanelHash(stable);
                                result.MissionControlDeltaPercent=changed*100.0;
                                result.MissionControlProbeObserved=true;
                                result.MissionPlayableVerified=true;
                                result.MissionControlProbeFailure=null;
                                return true;
                            }
                        }
                    }
                    await Task.Delay(300);
                }
                result.MissionControlProbeFailure="F2 전송 후 안정된 임무 HUD와 선택 패널 변화를 독립적으로 확인하지 못했습니다.";
            }
            catch(Exception error)
            {
                result.MissionControlProbeFailure=error.Message;
            }
            finally{if(before!=null)before.Dispose();}
            return false;
        }
        internal static async Task<bool> VerifyMissionMovementAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,
            Action verifyBeforeAction)
        {
            if(result==null||pinned==null||!result.MissionPlayableVerified||
                result.MissionMovementAttempted||!AppChannel.IsDevelopment)return false;
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            Bitmap before=null;
            try
            {
                await WaitForPinnedGameForegroundAndIdleAsync(
                    gameRoot,pinned,hwnd,"mission-move");
                RequireLaunchSession(gameRoot,pinned,hwnd);
                var beforeStamp=ObserveCurrentForeground(hwnd);
                using(var image=CaptureScaled(hwnd,1280,beforeStamp))
                {
                    if(image==null||!TryMissionHud(ReadMissionLines(image)))
                        throw new IOException("이동 명령 전에 실제 임무 HUD를 확인하지 못했습니다.");
                    // The minimap must be visibly rendered in this same
                    // pinned frame. Target is inside its central traversable
                    // region, not over the resource/status controls.
                    var minimap=new Rectangle(8,555,176,155);
                    int minimapPixels=0;
                    for(int y=minimap.Top;y<minimap.Bottom;y+=4)
                        for(int x=minimap.Left;x<minimap.Right;x+=4)
                        {
                            Color pixel=image.GetPixel(x,y);
                            if(Math.Max(pixel.R,Math.Max(pixel.G,pixel.B))>55)minimapPixels++;
                        }
                    if(minimapPixels<20)
                        throw new IOException("미니맵에 실제 렌더링된 지형을 확인하지 못했습니다.");
                    before=(Bitmap)image.Clone();
                    result.MissionMovementBeforeSha256=SaveGameplayEvidenceFrame(
                        before,"case20-before-move");
                    result.MissionMovementBeforeCapture=Path.GetFileName(
                        Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory,
                            "case20-before-move-*.png").OrderByDescending(File.GetLastWriteTimeUtc).First());
                    beforeStamp.Require();
                }
                await WaitForPinnedGameForegroundAndIdleAsync(
                    gameRoot,pinned,hwnd,"mission-move-dispatch");
                if(verifyBeforeAction!=null)verifyBeforeAction();
                RequireLaunchSession(gameRoot,pinned,hwnd);
                var dispatchStamp=ObserveCurrentForeground(hwnd);
                using(var check=CaptureScaled(hwnd,1280,dispatchStamp))
                    if(check==null||!TryMissionHud(ReadMissionLines(check)))
                        throw new IOException("이동 명령 직전 임무 HUD가 바뀌어 입력하지 않았습니다.");
                dispatchStamp.Require();
                result.MissionMovementAttempted=true;
                Point moveTarget=MissionMinimapMoveTarget();
                if(!new Rectangle(8,555,176,155).Contains(moveTarget))
                    throw new IOException("이동 목표가 실제 미니맵 내부에 있지 않습니다.");
                TraceMenuInput("mission-minimap-move-dispatch",hwnd,
                    "target="+moveTarget.X+","+moveTarget.Y+
                    ";button=right;source=observed-minimap;one-shot=true");
                SendClick(hwnd,moveTarget.X,moveTarget.Y,dispatchStamp,true);
                result.MissionMovementDispatched=true;

                var elapsed=Stopwatch.StartNew();
                while(elapsed.Elapsed.TotalSeconds<12)
                {
                    await Task.Delay(900);
                    await WaitForPinnedGameForegroundAndIdleAsync(
                        gameRoot,pinned,hwnd,"mission-move-observe");
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    var afterStamp=ObserveCurrentForeground(hwnd);
                    using(var after=CaptureScaled(hwnd,1280,afterStamp))
                    {
                        if(after==null||!TryMissionHud(ReadMissionLines(after)))continue;
                        double minimapDelta=MissionRegionDelta(before,after,
                            new Rectangle(8,555,176,155));
                        double battlefieldDelta=MissionRegionDelta(before,after,
                            new Rectangle(190,100,1080,450));
                        if(MissionMovementVisualEvidence(minimapDelta,battlefieldDelta))
                        {
                            afterStamp.Require();
                            result.MissionMovementAfterSha256=SaveGameplayEvidenceFrame(
                                after,"case20-after-move");
                            result.MissionMovementAfterCapture=Path.GetFileName(
                                Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory,
                                    "case20-after-move-*.png").OrderByDescending(File.GetLastWriteTimeUtc).First());
                            result.MissionMovementVerified=true;
                            TraceMenuInput("mission-minimap-move-observed",hwnd,
                                "minimapDelta="+minimapDelta.ToString("0.0000")+
                                ";battlefieldDelta="+battlefieldDelta.ToString("0.0000")+
                                ";beforeSha="+result.MissionMovementBeforeSha256+
                                ";afterSha="+result.MissionMovementAfterSha256);
                            return true;
                        }
                    }
                }
                result.MissionTelemetryFailure="우클릭 이동 명령은 한 번 전송했으나 12초 안에 미니맵과 전장 양쪽의 유닛 위치 변화를 확인하지 못했습니다.";
                TraceMenuInput("mission-minimap-move-not-observed",hwnd,
                    "commandDispatched=true;timeoutSeconds=12");
            }
            catch(Exception error)
            {
                result.MissionTelemetryFailure="이동 검증: "+error.Message;
                if(result.MissionMovementAttempted)
                    TraceMenuInput("mission-minimap-move-uncertain",hwnd,error.GetType().Name+":"+error.Message);
            }
            finally{if(before!=null)before.Dispose();}
            return false;
        }
        static void ObserveMissionTelemetry(CcmContinueNavigationResult result)
        {
            if(result==null||result.MissionTelemetryBaseline==null||
                result.MissionRequestUtcTicks<=0||result.MissionIdentityVerified&&
                    result.InMissionDifficultyVerified)return;
            string reason;
            var evidence=CcmMissionTelemetry.Observe(result.MissionTelemetryBaseline,
                result.MissionRequestUtcTicks,result.MissionExpectedFamily,
                result.RequestedDifficulty,result.MissionExpectedMap,
                result.MissionCampaignMapPaths,out reason);
            result.MissionTelemetryFailure=reason;
            if(evidence==null)return;
            result.MissionIdentityVerified=evidence.IdentityVerified;
            // CampaignStats' integer is retained as raw evidence only. Until
            // its engine mapping is validated, only a stable, uniquely read
            // in-mission campaign difficulty label can prove this field.
            if(evidence.DifficultyVerified)result.InMissionDifficultyVerified=true;
            result.ObservedMissionId=evidence.MissionId;
            result.ObservedMissionMap=evidence.MapPath;
            if(evidence.DifficultyValue>=0)
                result.ObservedEngineDifficultyValue=evidence.DifficultyValue;
            result.ObservedMissionTimeSeconds=evidence.MissionTimeSeconds;
            if(!evidence.DifficultyVerified)
                result.MissionTelemetryFailure=reason;
        }
        static void RequireLaunchSession(string gameRoot,CcmGameSession pinned,IntPtr hwnd)
        {
            RequireSameGame(pinned,CcmDirectLaunch.Observe(gameRoot));
            if(GameWindow(gameRoot,pinned)!=hwnd)
                throw new IOException("임무 실행 관찰 중 게임 창이 교체됐습니다.");
        }
        internal static async Task<CcmContinueNavigationResult> ConfirmSelectedCampaignAsync(
            string gameRoot,CcmContinueNavigationResult result,CcmGameSession pinned,
            Action verifyBeforeAction,bool explicitlyAuthorized,Action verifyAfterDispatch=null)
        {
            if(result==null||pinned==null||!explicitlyAuthorized||
                !result.DifficultySelectionVerified||result.StartInputAttempted||
                result.RequestedDifficulty==CcmDifficulty.Unspecified)
                throw new IOException("새 캠페인 최종 시작 승인 또는 난이도 확인이 없습니다.");
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            while(true)
            {
            try
            {
                RectangleF first=RectangleF.Empty,last=RectangleF.Empty;
                LiveFrameStamp stamp=null;
                for(int i=0,verificationMisses=0;i<2;i++)
                {
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    await WaitForPinnedGameFocusAsync(gameRoot,pinned,hwnd,
                        CcmForegroundPause.CurrentRequest,CancellationToken.None);
                    stamp=ObserveCurrentForeground(hwnd);
                    using(var image=CaptureScaled(hwnd,2560,stamp))
                    {
                        if(image==null)throw new IOException("시작 직전 난이도 화면을 읽지 못했습니다.");
                        var lines=ReadResponsiveMenuLines(image,true);
                        if(IsProgressWarning(lines))
                        {
                            result.ProgressWarningObserved=true;
                            throw new IOException("진행 변경 경고가 확인되어 자동 승인하지 않았습니다.");
                        }
                        if(!TryDifficultyConfirmationTarget(image,lines,result.Family,
                            result.RequestedDifficulty,out last))
                        {
                            if(++verificationMisses<5)
                            {i=-1;stamp.Require();await Task.Delay(200);continue;}
                            throw new IOException("요청 계열·선택 난이도·확인/취소 버튼을 함께 검증하지 못했습니다.");
                        }
                    }
                    stamp.Require();
                    if(i==0){first=last;await Task.Delay(180);}
                    else if(!SamePhysicalLabel(first,last))
                        throw new IOException("최종 시작 버튼 위치가 바뀌었습니다.");
                }
                result.MissionRequestUtcTicks=DateTime.UtcNow.Ticks;
                DispatchOneShotForCase20(ref result.StartInputAttempted,()=>{
                    if(verifyBeforeAction!=null)verifyBeforeAction();
                    RequireLaunchSession(gameRoot,pinned,hwnd);stamp.Require();
                },()=>SendClick(hwnd,(int)Math.Round(last.Left+last.Width/2),
                    (int)Math.Round(last.Top+last.Height/2),stamp));
                result.StartInputDispatched=true;
                PinRequestWitness(result,pinned,hwnd);
                result.LastObservedState="START_INPUT_DISPATCHED_NOT_YET_OBSERVED";
                // A sent click is not entry evidence. Observe only until the
                // first loading/cinematic/map witness, never until unit motion.
                // Before the successful one-shot dispatch, retain every full
                // readiness and ownership check above. Passive observation sends
                // no more input; its caller can retain immutable selection,
                // cancellation and file-identity guards without walking all maps.
                TraceMenuInput("start-handoff-verification",hwnd,
                    "passiveGuard="+(verifyAfterDispatch!=null)+";startDispatched=true;inputGuardsPreserved=true");
                return await ObserveMissionAfterRequestAsync(gameRoot,pinned,result,
                    verifyAfterDispatch??verifyBeforeAction);
            }
            catch(Exception e)
            {
                // Before dispatch, a foreground switch is a pause. Re-read
                // both witnesses after returning; never retry an attempted click.
                if(!(e is IOException&&!result.StartInputAttempted&&
                    CcmDirectLaunch.Same(pinned,CcmDirectLaunch.Observe(gameRoot))&&
                    GameWindow(gameRoot,pinned)==hwnd&&!result.ProgressWarningObserved&&
                    (e is ObservationInvalidatedException||GetForegroundWindow()!=hwnd||!IsWindowVisible(hwnd)||IsIconic(hwnd))))
                {
                    result.FailureReason=e.Message;
                    result.LastObservedState=result.ProgressWarningObserved?"PROGRESS_WARNING":
                        result.StartInputAttempted?"START_INPUT_UNCERTAIN":"START_INPUT_BLOCKED";
                    return result;
                }
            }
            await WaitForPinnedGameFocusAsync(gameRoot,pinned,hwnd,
                CcmForegroundPause.CurrentRequest,CancellationToken.None);
            }
        }
        internal static Task<CcmContinueNavigationResult> ObserveMissionAfterRequestAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,
            Action verifyBeforeAction)
        {
            return ObserveDirectMissionReadOnlyAsync(gameRoot,pinned,result,verifyBeforeAction);
        }
        // Explicit diagnostics only. Normal launch never calls this HUD/clock observer.
        internal static async Task<CcmContinueNavigationResult> ObserveMissionAfterRequestForDiagnosticsAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,
            Action verifyBeforeAction)
        {
            if(result==null||pinned==null||
                !(result.StartInputDispatched||result.ContinueClicked||result.DirectRequestDispatched))
                throw new IOException("확인된 실행 요청과 게임 세션이 필요합니다.");
            IntPtr hwnd;
            try
            {
                hwnd=GameWindow(gameRoot,pinned);
                if(!RequestWitnessMatches(result,pinned,hwnd))
                    throw new IOException("실행 요청을 전달한 게임 창 또는 프로세스와 현재 관찰 대상이 다릅니다.");
            }
            catch(Exception error)
            {
                result.LastObservedState="REQUEST_WITNESS_INVALIDATED";
                result.FailureReason=error.Message;
                return result;
            }
            int consecutiveHud=0,previousClock=-1;
            RectangleF previousReady=RectangleF.Empty;
            CcmDifficulty previousHudDifficulty=CcmDifficulty.Unspecified;
            RectangleF previousHudDifficultyBounds=RectangleF.Empty;
            LoadingProgressSample previousLoading=null;
            LoadingProgressSample previousBackgroundLoading=null;
            LiveFrameStamp previousLoadingStamp=null;
            var elapsed=Stopwatch.StartNew();
            bool foregroundBusy=false;
            try
            {
                // User foreground contention is not a test failure. Never
                // steal focus; retain the same pinned mission request and
                // resume observation as soon as the user returns to SC2.
                // Bound the observation of this already-dispatched request.
                // Missing a loading witness must return incomplete evidence,
                // not leave the launcher busy forever on a stable HUD.
                while(!MissionObservationExpired(elapsed.ElapsedMilliseconds))
                {
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    // A competing foreground app is temporary user work, not
                    // a failed test. Wait for physical input to become idle,
                    // reacquire the pinned game HWND, then resume this same
                    // request. Never re-dispatch Start/Continue/Load here.
                    if(!MissionObservationMayResume(GetForegroundWindow()==hwnd,
                        IsIconic(hwnd),GameActivationBlockReason(),PhysicalPointerButtonDown()))
                    {
                        consecutiveHud=0;previousClock=-1;previousReady=RectangleF.Empty;
                        previousLoading=null;previousLoadingStamp=null;
                        result.LastObservedState="USER_FOREGROUND_BUSY_RETRYING";
                        if(!foregroundBusy)
                            TraceMenuInput("mission-observation-user-foreground-busy",hwnd,
                                "retry=1;reacquire-after-idle=true;elapsedSeconds="+
                                (int)elapsed.Elapsed.TotalSeconds+";fg="+
                                GetForegroundWindow().ToInt64());
                        foregroundBusy=true;
                        await WaitForPinnedGameForegroundAndIdleAsync(
                            gameRoot,pinned,hwnd,"mission-observation",()=>
                                ObserveReadOnlyLoadingWhileWaiting(gameRoot,pinned,hwnd,result,
                                    ref previousBackgroundLoading));
                        TraceMenuInput("mission-observation-user-foreground-returned",hwnd,
                            "resume=1;elapsedSeconds="+(int)elapsed.Elapsed.TotalSeconds);
                        foregroundBusy=false;
                        continue;
                    }
                    foregroundBusy=false;
                    LiveFrameStamp observation=null;
                    try { observation=ObserveCurrentForeground(hwnd); }
                    catch(ObservationInvalidatedException) {}
                    if(observation==null)
                    {
                        consecutiveHud=0;previousClock=-1;previousReady=RectangleF.Empty;
                        previousLoading=null;previousLoadingStamp=null;
                        result.LastObservedState="OBSERVATION_BLOCKED_GEOMETRY";
                        await Task.Delay(800);continue;
                    }
                    RectangleF ready=RectangleF.Empty;
                    using(var image=CaptureScaled(hwnd,2560,observation))
                    {
                        if(image==null)
                        {
                            consecutiveHud=0;previousClock=-1;previousReady=RectangleF.Empty;
                            previousLoading=null;previousLoadingStamp=null;
                            result.LastObservedState="UNOBSERVED_FRAME";
                            await Task.Delay(600);continue;
                        }
                        var lines=ReadMissionLines(image);
                        int clock=TryMissionHud(lines)?ReadMissionClock(image,lines):-1;
                        if(!observation.Current())
                        {
                            consecutiveHud=0;previousClock=-1;previousReady=RectangleF.Empty;
                            previousLoading=null;previousLoadingStamp=null;
                            result.LastObservedState="OBSERVATION_INVALIDATED";
                            await Task.Delay(600);continue;
                        }
                        RequireLaunchSession(gameRoot,pinned,hwnd);
                        if(IsProgressWarning(lines))
                        {
                            result.ProgressWarningObserved=true;
                            result.LastObservedState="PROGRESS_WARNING";
                            result.FailureReason="진행 변경 경고는 자동 승인하지 않았습니다.";
                            return result;
                        }
                        if(TryLoadingReadyTarget(image,lines,out ready))
                        {
                            result.StartDialogExited=true;result.LoadingObserved=true;
                            result.LoadingReadyObserved=true;result.LastObservedState="LOADING_READY";
                            TraceMenuInput("loading-ready",hwnd,"prompt-and-completed-bar");
                            previousLoading=null;previousLoadingStamp=null;
                            consecutiveHud=0;previousClock=-1;
                        }
                        else if(TryMissionHud(lines))
                        {
                            previousLoading=null;previousLoadingStamp=null;
                            previousReady=RectangleF.Empty;
                            result.StartDialogExited=true;result.MissionHudObserved=true;
                            result.LastObservedState="MISSION_HUD_OBSERVED";
                            if(++consecutiveHud>=2)
                            {
                                result.MissionEntered=true;
                                if(clock>=0&&previousClock>=0&&clock>previousClock&&clock-previousClock<=30)
                                    result.MissionClockAdvancing=true;
                                if(clock>=0)previousClock=clock;
                                // A saved-game Load commonly transitions directly
                                // from its loading screen into the live mission HUD;
                                // unlike a new-campaign start, it has no separate
                                // LoadingReady/Continue prompt. For this exact path,
                                // accept completion only after the same pinned Load
                                // request has an advancing loading witness, a stable
                                // mission HUD and a forward-moving mission clock.
                                // This does not relax the new-campaign gate.
                                if(CanInferSaveLoadReadyFromHudClock(result.SaveLoadInputDispatched,
                                    result.LoadingStartObserved,result.MissionHudObserved,result.MissionClockAdvancing)&&
                                    !result.LoadingReadyObserved)
                                {
                                    result.LoadingReadyObserved=true;
                                    result.LoadingReadyFromSaveHudClock=true;
                                    TraceMenuInput("save-load-ready-inferred-from-hud-clock",hwnd,
                                        "samePinnedRequest=true;loadingStart=true;hud=true;clockAdvancing=true;"+
                                        "separateContinuePrompt=false;noAdditionalInput=true");
                                }
                                // A running clock is only an entry candidate.
                                // Playability requires a one-shot, window-
                                // targeted F2 selection action and a stable
                                // visible selection-panel response. Mission
                                // identity/difficulty come from changed game
                                // telemetry, never from the request values.
                                CcmDifficulty hudDifficulty;
                                string hudDifficultyText;
                                RectangleF hudDifficultyBounds;
                                if(TryMissionDifficulty(lines,out hudDifficulty,
                                    out hudDifficultyText,out hudDifficultyBounds))
                                {
                                    if(previousHudDifficulty==hudDifficulty&&
                                        SamePhysicalLabel(previousHudDifficultyBounds,hudDifficultyBounds))
                                    {
                                        result.InMissionDifficultyVerified=MatchesRequestedMissionDifficulty(
                                            hudDifficulty,result.RequestedDifficulty);
                                        result.ObservedDifficultyText=hudDifficultyText;
                                        if(!result.InMissionDifficultyVerified)
                                            result.MissionTelemetryFailure="실제 임무 HUD 난이도="+
                                                hudDifficulty+", 요청 난이도="+result.RequestedDifficulty+"로 불일치합니다.";
                                    }
                                    previousHudDifficulty=hudDifficulty;
                                    previousHudDifficultyBounds=hudDifficultyBounds;
                                }
                                else
                                {
                                    previousHudDifficulty=CcmDifficulty.Unspecified;
                                    previousHudDifficultyBounds=RectangleF.Empty;
                                }
                                ObserveMissionTelemetry(result);
                                if(result.MissionEntryVerified)
                                {
                                    result.LastObservedState="MISSION_ENTRY_VERIFIED";
                                    result.FailureReason=null;
                                    return result;
                                }
                                if(result.MissionClockAdvancing||consecutiveHud>=6)
                                {
                                    result.LastObservedState=result.MissionClockAdvancing?
                                        "MISSION_HUD_CLOCK_ADVANCING":"MISSION_HUD_STABLE";
                                    result.FailureReason=result.MissionClockAdvancing?
                                        "임무 HUD와 진행 시계는 관측했지만 로딩 완료/HUD 진입 기준을 모두 충족하지 못했습니다. "+
                                        (result.MissionTelemetryFailure??""):
                                        "임무 HUD는 관측했지만 실제 진행 시계를 확인하지 못했습니다.";
                                    if(consecutiveHud>=6&&!result.MissionEntryVerified)
                                    {
                                        result.LastObservedState="MISSION_HUD_LOADING_WITNESS_INCOMPLETE";
                                        result.FailureReason="임무 HUD는 확인했지만 같은 요청의 로딩 시작/완료 증거가 빠져 자동 실행 PASS로 인정하지 않았습니다.";
                                        return result;
                                    }
                                }
                            }
                        }
                        else
                        {
                            consecutiveHud=0;previousClock=-1;previousReady=RectangleF.Empty;
                            var sample=result.LoadingReadyObserved?null:
                                ReadLoadingProgressForRequest(image,lines,result.SaveLoadInputDispatched);
                            if(sample!=null&&observation.Current())
                            {
                                bool repeatedLoadingFrame=previousLoadingStamp!=null&&
                                    previousLoadingStamp.Current()&&
                                    SameLoadingScreenObservedTwice(previousLoading,sample);
                                bool advanced=previousLoadingStamp!=null&&previousLoadingStamp.Current()&&
                                    LoadingProgressAdvanced(previousLoading,sample);
                                // The loading screen itself is the start
                                // witness. Do not require a 5% progress delta:
                                // a fast load may complete between two polls.
                                if(repeatedLoadingFrame)
                                {
                                    result.LoadingStartObserved=true;
                                    result.LoadingObserved=true;
                                }
                                if(advanced)
                                {
                                    result.LoadingStartObserved=true;result.LoadingObserved=true;
                                    result.StartDialogExited=true;
                                    TraceMenuInput("loading-progress",hwnd,
                                        previousLoading.FillPercent+"->"+sample.FillPercent);
                                }
                                previousLoading=sample;previousLoadingStamp=observation;
                                result.LastObservedState=advanced?"LOADING_PROGRESS_OBSERVED":"LOADING_PROGRESS_CANDIDATE";
                            }
                            else
                            {
                                previousLoading=null;previousLoadingStamp=null;
                                result.LastObservedState=CcmMenuOcr.IsDifficulty(lines)?
                                    "DIFFICULTY_DIALOG_STILL_VISIBLE":"UNVERIFIED_TRANSITION";
                            }
                        }
                    }
                    if(!ready.IsEmpty&&!result.LoadingContinueAttempted)
                    {
                        if(!previousReady.IsEmpty&&SamePhysicalLabel(previousReady,ready))
                        {
                            // Re-read the actual prompt within a pinned
                            // geometry immediately before the single click.
                            var stamp=ObserveCurrentForeground(hwnd);
                            RectangleF current;
                            bool readyReconfirmed;
                            using(var image=CaptureScaled(hwnd,2560,stamp))
                            {
                                if(image==null)throw new IOException("로딩 완료 화면 재확인 실패.");
                                var fresh=CcmMenuOcr.Read(image);
                                if(IsProgressWarning(fresh))
                                {
                                    result.ProgressWarningObserved=true;
                                    result.LastObservedState="PROGRESS_WARNING";
                                    result.FailureReason="로딩 완료 입력 전에 진행 변경 경고를 확인했습니다.";
                                    return result;
                                }
                                readyReconfirmed=TryLoadingReadyTarget(image,fresh,out current)&&
                                    SamePhysicalLabel(ready,current);
                                if(!readyReconfirmed)
                                {
                                    result.LastObservedState="LOADING_READY_RECHECK_PENDING";
                                    TraceMenuInput("loading-ready-recheck-pending",hwnd,
                                        "inputAttempted=false;freshPrompt="+current.ToString());
                                }
                            }
                            // No DOWN or key has been attempted. A changing
                            // prompt/frame can therefore be observed again
                            // within the same deadline without duplicate input.
                            if(!readyReconfirmed)
                            {previousReady=RectangleF.Empty;await Task.Delay(250);continue;}
                            DispatchOneShotForCase20(ref result.LoadingContinueAttempted,()=>{
                                if(verifyBeforeAction!=null)verifyBeforeAction();
                                RequireLaunchSession(gameRoot,pinned,hwnd);stamp.Require();
                            },()=>SendClick(hwnd,(int)Math.Round(current.Left+current.Width/2),
                                (int)Math.Round(current.Top+current.Height/2),stamp));
                            result.LoadingContinueDispatched=true;
                        }
                        previousReady=ready;
                    }
                    await Task.Delay(600);
                }
                result.LastObservedState="MISSION_OBSERVATION_TIMEOUT";
                result.FailureReason="같은 실행 요청을 5분간 관찰했지만 검증 기준을 충족하지 못했습니다. 중복 실행이나 추가 입력을 보내지 않았습니다.";
            }
            catch(Exception e){result.FailureReason=e.Message;}
            finally
            {
            }
            return result;
        }
        internal static void PinRequestWitness(CcmContinueNavigationResult result,
            CcmGameSession session,IntPtr hwnd)
        {
            if(result==null||session==null||session.Id<=0||
                session.StartedUtcTicks<=0||hwnd==IntPtr.Zero||
                String.IsNullOrWhiteSpace(session.Executable))
                throw new IOException("실행 요청의 실제 게임 창 식별 정보가 없습니다.");
            if(result.RequestWindowHandle!=0&&!RequestWitnessMatches(result,session,hwnd))
                throw new IOException("실행 요청의 고정 게임 창을 교체할 수 없습니다.");
            result.RequestWindowHandle=hwnd.ToInt64();
            result.RequestProcessId=session.Id;
            result.RequestStartedUtcTicks=session.StartedUtcTicks;
            result.RequestExecutable=session.Executable;
        }
        internal static CcmContinueNavigationResult CreateSaveChooserResumeResult(
            string slot,CcmGameSession session,IntPtr hwnd,CcmSaveRecord selectedSave)
        {
            if(String.IsNullOrWhiteSpace(slot)||session==null||hwnd==IntPtr.Zero||
                selectedSave==null)return null;
            var result=new CcmContinueNavigationResult {
                Family=slot,ReachedContinue=true,SaveChooserDialogObserved=true,
                RequestedSaveRecord=selectedSave,
                LastObservedState="SAVE_CHOOSER_RESUME_DETECTED_READONLY"
            };
            PinRequestWitness(result,session,hwnd);
            return result;
        }
        internal static bool RequestWitnessMatches(CcmContinueNavigationResult result,
            CcmGameSession session,IntPtr hwnd)
        {
            return result!=null&&session!=null&&hwnd!=IntPtr.Zero&&
                result.RequestWindowHandle==hwnd.ToInt64()&&
                result.RequestProcessId==session.Id&&session.Id>0&&
                result.RequestStartedUtcTicks==session.StartedUtcTicks&&session.StartedUtcTicks>0&&
                !String.IsNullOrWhiteSpace(result.RequestExecutable)&&
                String.Equals(result.RequestExecutable,session.Executable,StringComparison.OrdinalIgnoreCase);
        }
        internal static Task<bool> WaitForPinnedGameFocusAsync(string root,CcmGameSession session,
            IntPtr hwnd,Action verify,CancellationToken token)
        {
            return CcmForegroundPause.WaitAsync(
                ()=>CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(root))&&GameWindow(root,session)==hwnd,
                ()=>GetForegroundWindow()==hwnd&&IsWindowVisible(hwnd)&&!IsIconic(hwnd),verify,token);
        }
        internal static bool CompleteNativeStartHandoff(CcmContinueNavigationResult result,
            CcmGameSession pinned,IntPtr hwnd)
        {
            if(result==null||!result.StartInputDispatched||!result.StartInputAttempted||
                !result.DifficultySelectionVerified||result.ProgressWarningObserved||
                !RequestWitnessMatches(result,pinned,hwnd))return false;
            result.NativeStartHandoffObserved=true;result.LastObservedState="NEW_CAMPAIGN_START_HANDOFF";
            result.FailureReason=null;result.Message="게임에 새 캠페인 시작 요청을 전달했습니다.";
            return result.LaunchHandoffVerified;
        }
        internal static bool CompleteDirectLoadingHandoff(CcmContinueNavigationResult result,
            CcmGameSession pinned,IntPtr hwnd,bool loadingCard,bool loadingReady)
        {
            if(result==null||!(result.DirectRequestDispatched||result.StartInputDispatched||
                result.ContinueClicked||result.SaveLoadInputDispatched)||result.ProgressWarningObserved||
                !RequestWitnessMatches(result,pinned,hwnd)||(!loadingCard&&!loadingReady))return false;
            result.LoadingObserved=true;
            result.LoadingReadyObserved=loadingReady;
            result.LoadingHandoffObserved=true;
            result.LastObservedState="GAME_LOADING_HANDOFF";
            result.FailureReason=null;
            result.Message="게임 로딩을 확인했습니다. 격납고 화면 추적을 종료했습니다.";
            return true;
        }
        internal static bool CompleteUnconfirmedRequestHandoff(CcmContinueNavigationResult result,
            CcmGameSession pinned,IntPtr hwnd)
        {
            if(result==null||result.ProgressWarningObserved||!RequestWitnessMatches(result,pinned,hwnd)||
                (result.DirectRequestDispatched?1:0)+(result.StartInputDispatched?1:0)+
                (result.ContinueClicked?1:0)+(result.SaveLoadInputDispatched&&!result.DirectRequestDispatched?1:0)!=1||
                result.StartInputDispatched&&(!result.StartInputAttempted||!result.DifficultySelectionVerified))return false;
            result.RequestDeliveredOnly=true;
            result.LastObservedState="REQUEST_DELIVERED_LOADING_UNCONFIRMED";
            result.FailureReason=null;
            result.Message="게임에 실행 요청을 전달했습니다. 진입 화면은 게임에서 확인해 주세요.";
            return true;
        }
        internal static bool ReadLoadingReadyForPinnedRequest(Bitmap image,List<CcmOcrLine> lines,
            CcmContinueNavigationResult result,CcmGameSession pinned,IntPtr hwnd,out RectangleF bounds)
        {
            if(TryLoadingReadyTarget(image,lines,out bounds))return true;
            if(result!=null&&RequestWitnessMatches(result,pinned,hwnd)&&
                (result.DirectRequestDispatched||result.StartInputDispatched||result.SaveLoadInputDispatched)) {
                var card=ReadPinnedNarrativeTrack(image,lines);
                if(card!=null&&card.FillPercent>=98){bounds=card.Hint;return true;}
            }
            RectangleF title;string text;
            if(result==null||!RequestWitnessMatches(result,pinned,hwnd)||
                !(result.DirectRequestDispatched||result.SaveLoadInputDispatched||result.DirectSaveRequestDispatched)||
                !TryNarrativeCampaignLoadingCard(lines,out title,out text))return false;
            // This branch classifies only; it is never used as a click target.
            return TryLoadingReadyTargetCore(image,lines,out bounds,true);
        }
        internal static LoadingProgressSample ReadLoadingProgressForPinnedRequest(
            Bitmap image,List<CcmOcrLine> lines,CcmContinueNavigationResult result,CcmGameSession pinned,IntPtr hwnd)
        {
            // Direct map requests can use the same planet/green-track screen
            // as saved games. Its eligibility still requires the exact request
            // process, start time, executable and HWND witness.
            bool planet=result!=null&&RequestWitnessMatches(result,pinned,hwnd)&&
                (result.DirectRequestDispatched||result.SaveLoadInputDispatched||result.DirectSaveRequestDispatched);
            var ordinary=ReadLoadingProgressForRequest(image,lines,planet);
            return ordinary ?? (planet?ReadPinnedNarrativeTrack(image,lines):null);
        }
        internal static bool IsCinematicHandoffFrame(Bitmap image,List<CcmOcrLine> lines)
        {
            if(image==null||lines==null||IsProgressWarning(lines))return false;
            var text=lines.Select(x=>CcmMenuOcr.Compact(x.Text)).ToArray();
            if(text.Any(t=>new[]{"캠페인","협동전","대전","새캠페인","난이도선택","저장된게임불러오기"}.Contains(t)||
                new[]{"오류가발생","연결이끊어","로그인","불러올수없"}.Any(t.Contains)))return false;
            bool skip=text.Any(t=>t.Contains("건너뛰")||t.ToLowerInvariant().Contains("presstoescape")||
                t.ToLowerInvariant().Contains("pressesc")||t.ToLowerInvariant().Contains("skip"));
            int dark=0,band=0,low=255,high=0,lit=0;
            for(int x=1;x<=24;x++)foreach(int y in new[]{2,5,94,97})
            {var c=image.GetPixel(x*(image.Width-1)/25,y*(image.Height-1)/100);if(Math.Max(c.R,Math.Max(c.G,c.B))<10)dark++;band++;}
            for(int y=2;y<=7;y++)for(int x=2;x<=7;x++)
            {var c=image.GetPixel(x*(image.Width-1)/9,y*(image.Height-1)/9);int light=(c.R+c.G+c.B)/3;low=Math.Min(low,light);high=Math.Max(high,light);if(light>25)lit++;}
            return high-low>=35&&(skip||dark>=band*97/100&&lit>=12);
        }
        internal static bool IsClassSelectionSetup(List<CcmOcrLine> lines)
        {
            if(lines==null)return false;
            var labels=lines.Select(line=>CcmMenuOcr.Compact(line.Text)).ToArray();
            // BORL opens on this stationary setup screen before units exist.
            // Require its complete control group, not a generic Start label.
            return new[]{"직업숙련도","일반숙련도","시작재능"}.All(label=>labels.Contains(label))&&
                labels.Contains("시작")&&labels.Any(label=>label=="직업:"||label=="직업")&&
                labels.Any(label=>label=="난이도:"||label=="난이도");
        }
        // Normal launch stops on the first positive loading card of the
        // pinned request. No loading-finish input, HUD polling, clock OCR,
        // telemetry inspection or per-frame evidence writes run after handoff.
        internal static async Task<CcmContinueNavigationResult> ObserveDirectMissionReadOnlyAsync(
            string gameRoot,CcmGameSession pinned,CcmContinueNavigationResult result,Action verify)
        {
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            if(!RequestWitnessMatches(result,pinned,hwnd))throw new IOException("직접 실행 요청의 관찰 창이 바뀌었습니다.");
            var elapsed=Stopwatch.StartNew();int hudFrames=0,setupFrames=0,frames=0;
            try
            {
                while(elapsed.ElapsedMilliseconds<12000)
                {
                    if(verify!=null)verify();RequireLaunchSession(gameRoot,pinned,hwnd);
                    // No more input is sent after dispatch. A targeted read-only
                    // capture can finish the handoff while another app is in front.
                    using(var raw=CcmBackgroundCapture.CaptureClient(gameRoot,pinned))
                    {
                        if(raw==null){await Task.Delay(400);continue;}
                        using(var image=new Bitmap(2560,1440))
                        {
                            CcmMenuOcr.PreserveNativeAspect(image,raw.Size);
                            using(var graphics=Graphics.FromImage(image))graphics.DrawImage(raw,0,0,2560,1440);
                            var lines=CcmMenuOcr.Read(image);
                            if(frames++==0)TraceMenuInput("direct-first-rendered-frame",hwnd,
                                "elapsedMs="+elapsed.ElapsedMilliseconds+";raw="+raw.Size+";ocrLines="+lines.Count);
                            if(verify!=null)verify();RequireLaunchSession(gameRoot,pinned,hwnd);
                            if(HasBlockingMenuDialog(lines)) {
                                result.LastObservedState="GAME_DIALOG_REPORTED";
                                result.FailureReason="게임 안내창이 표시됐습니다. 게임 화면에서 확인해 주세요.";return result;
                            }
                            if(IsProgressWarning(lines))
                            {result.ProgressWarningObserved=true;result.LastObservedState="PROGRESS_WARNING";result.FailureReason="진행 변경 경고는 자동 승인하지 않았습니다.";return result;}
                            RectangleF ready;
                            bool loadingReady=ReadLoadingReadyForPinnedRequest(image,lines,result,pinned,hwnd,out ready);
                            var loading=ReadLoadingProgressForPinnedRequest(image,lines,result,pinned,hwnd);
                            if(CompleteDirectLoadingHandoff(result,pinned,hwnd,loading!=null,loadingReady))
                            {
                                TraceMenuInput("direct-loading-handoff",hwnd,"screenTrackingStopped=true;inputSent=false");
                                return result;
                            }
                            if(IsCinematicHandoffFrame(image,lines))
                            {
                                result.CinematicHandoffObserved=true;result.LastObservedState="GAME_CINEMATIC_HANDOFF";
                                result.FailureReason=null;result.Message="시네마틱 진입 확인 · 자동화 종료";
                                return result;
                            }
                            // A very fast load may already show the map. Keep
                            // the existing short fallback, without clock probes.
                            lines=ExtendMissionLines(image,lines);
                            bool setup=new[]{"직업선택","직업정보","원정선택"}.All(label=>lines.Any(line=>CcmMenuOcr.Compact(line.Text).Contains(label)))&&lines.Any(line=>new[]{"게임시작","계임시작"}.Any(label=>CcmMenuOcr.Compact(line.Text).Contains(label)));
                            bool savedTalentSetup=new[]{"재능선택","재능다시보기","재능금지"}.All(label=>lines.Any(line=>CcmMenuOcr.Compact(line.Text).Contains(label)));
                            bool savedBriefing=(result.MissionExpectedMap??"").StartsWith("campaign/tstory",StringComparison.OrdinalIgnoreCase)&&new[]{"임무시작","뒤로","보너스보상"}.All(label=>lines.Any(line=>CcmMenuOcr.Compact(line.Text).Contains(label)));
                            setup=setup||savedTalentSetup||savedBriefing||IsClassSelectionSetup(lines);
                            setupFrames=setup?setupFrames+1:0;
                            if(setupFrames>=1)
                            {
                                result.MapHandoffObserved=true;result.MissionSetupScreenObserved=true;result.LastObservedState="MAP_SETUP_SCREEN_OBSERVED";
                                result.FailureReason=null;return result;
                            }
                            hudFrames=TryMissionHud(lines)?hudFrames+1:0;
                            if(hudFrames>=1)
                            {
                                result.MapHandoffObserved=true;result.MissionEntered=true;result.MissionHudObserved=true;
                                result.LastObservedState="MISSION_HUD_OBSERVED";
                                result.FailureReason=null;return result;
                            }
                        }
                    }
                    await Task.Delay(500);
                }
                if(CompleteUnconfirmedRequestHandoff(result,pinned,hwnd)) {
                    TraceMenuInput("direct-request-observation-ended",hwnd,
                        "elapsedMs="+elapsed.ElapsedMilliseconds+";loadingVerified=false;inputSent=false");
                } else {
                    result.LastObservedState="DIRECT_MAP_OBSERVATION_TIMEOUT";
                    result.FailureReason="실행 요청 뒤 게임 세션이 바뀌었습니다. 중복 요청은 하지 않았습니다.";
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception error){result.FailureReason=error.Message;}
            return result;
        }

        internal static async Task<CcmContinueNavigationResult> ObserveDirectRequestAsync(
            string gameRoot,string slot,CcmDifficulty requested,long requestUtcTicks,
            Action verifyBeforeAction,CcmMissionTelemetrySnapshot telemetryBaseline=null,
            string expectedMap=null,string[] campaignMapPaths=null,
            CcmGameSession existingSession=null,bool directSaveRequest=false)
        {
            var result=new CcmContinueNavigationResult{
                Family=slot,RequestedDifficulty=requested,DirectRequestDispatched=true,
                DirectSaveRequestDispatched=directSaveRequest,
                MissionRequestUtcTicks=requestUtcTicks,
                MissionTelemetryBaseline=telemetryBaseline,
                MissionExpectedFamily=slot,MissionExpectedMap=expectedMap,
                MissionCampaignMapPaths=campaignMapPaths,
                LastObservedState="DIRECT_REQUEST_DISPATCHED_NOT_LOADED"
            };
            CcmGameSession pinned=existingSession;IntPtr lastWindow=IntPtr.Zero;
            string lastDirectObservationState=null;
            var directObservationElapsed=CcmActiveClock.StartNew();
            try
            {
                // Bound startup observation by elapsed time, including capture
                // work, rather than counting only 500 ms poll delays. Keep the
                // same request pinned; never resend it when rendering is slow.
                for(int i=0;directObservationElapsed.Elapsed<TimeSpan.FromMinutes(5);i++)
                {
                    var observed=CcmDirectLaunch.Observe(gameRoot);
                    if(observed!=null)
                    {
                        if(existingSession==null&&observed.StartedUtcTicks<requestUtcTicks)
                            throw new IOException("직접 실행 요청 이전의 게임 프로세스가 나타났습니다.");
                        if(pinned==null)pinned=observed;
                        else RequireSameGame(pinned,observed);
                        IntPtr hwnd=GameWindow(gameRoot,pinned);
                        result.LastObservedState=hwnd==IntPtr.Zero?"DIRECT_WAIT_GAME_WINDOW":
                            IsIconic(hwnd)?"DIRECT_WAIT_RESTORE":
                            GetForegroundWindow()!=hwnd?"DIRECT_WAIT_FOREGROUND":
                            "DIRECT_WAIT_RENDERED_CLIENT";
                        if(result.LastObservedState!=lastDirectObservationState)
                        {
                            TraceMenuInput("direct-request-observation",hwnd,
                                "attempt="+i+";state="+result.LastObservedState+
                                ";pinnedPid="+pinned.Id+";foreground="+
                                GetForegroundWindow().ToInt64());
                            lastDirectObservationState=result.LastObservedState;
                        }
                        // Once an authenticated request owns this visible
                        // session, observation sends no input and needs no
                        // foreground lease. Minimized/cold windows still wait.
                        if(hwnd!=IntPtr.Zero&&(existingSession==null||IsIconic(hwnd)))
                            await WaitForPinnedGameFocusAsync(gameRoot,pinned,hwnd,verifyBeforeAction,CancellationToken.None);
                        // A warm authenticated session already passed the
                        // pre-dispatch menu/owner check. Begin observation even
                        // if focus changes during loading; every later input
                        // still obtains a fresh foreground stamp of its own.
                        if(existingSession!=null&&hwnd!=IntPtr.Zero&&
                            IsWindowVisible(hwnd)&&!IsIconic(hwnd))
                        {
                            PinRequestWitness(result,pinned,hwnd);
                            return await ObserveDirectMissionReadOnlyAsync(
                                gameRoot,pinned,result,verifyBeforeAction);
                        }
                        if(hwnd!=IntPtr.Zero&&hwnd==lastWindow&&
                            GetForegroundWindow()==hwnd&&!IsIconic(hwnd))
                        {
                            // Wait out the initial splash HWND. Require a
                            // rendered, safe client before handing it to
                            // the post-launch observer.
                            try
                            {
                                var stamp=ObserveCurrentForeground(hwnd);
                                bool rendered;
                                using(var image=CaptureScaled(hwnd,1280,stamp))
                                    rendered=image!=null;
                                stamp.Require();
                                if(rendered&&GameWindow(gameRoot,pinned)==hwnd)
                                {
                                    PinRequestWitness(result,pinned,hwnd);
                                    return await ObserveDirectMissionReadOnlyAsync(
                                        gameRoot,pinned,result,verifyBeforeAction);
                                }
                            }
                            catch(ObservationInvalidatedException error)
                            {
                                result.LastObservedState="DIRECT_BLOCKED_GEOMETRY";
                                if(i==1||i%20==0)TraceMenuInput("direct-request-geometry-invalidated",hwnd,
                                    "attempt="+i+";error="+error.GetType().Name+
                                    ";message="+error.Message);
                            }
                        }
                        lastWindow=hwnd;
                    }
                    else
                    {
                        lastWindow=IntPtr.Zero;
                        if(pinned!=null)throw new IOException("직접 실행 후 확인했던 게임 프로세스가 종료됐습니다.");
                        result.LastObservedState="DIRECT_WAIT_PROCESS";
                    }
                    await Task.Delay(500);
                }
                result.FailureReason="직접 실행 요청 뒤 새 게임 창 및 실제 로딩을 확인하지 못했습니다.";
            }
            catch(Exception e){result.FailureReason=e.Message;}
            return result;
        }
        // OCR and viewport verification can be invalidated while a game
        // transition is rendering. Every navigation action re-reads the
        // current screen instead of trusting the previous poll's coordinates.
        // Exact selector/episode/home states cannot be substituted by a
        // different family or an unrecognized/login/mission frame.
        internal static void RequireActionScreen(CcmMenuScreen expected,
            CcmMenuScreen current,string action)
        {
            bool family=FamilyState(expected)==CcmMenuScreen.Wol||
                FamilyState(expected)==CcmMenuScreen.Hots||
                FamilyState(expected)==CcmMenuScreen.Lotv||
                FamilyState(expected)==CcmMenuScreen.Nco;
            bool safe=action=="F2"?
                expected==CcmMenuScreen.Home&&current==CcmMenuScreen.Home:
                action!=null&&action.StartsWith("click:",StringComparison.Ordinal)&&
                (family?(action=="click:73:152"?
                    FamilyState(expected)==FamilyState(current):expected==current):
                    (expected==CcmMenuScreen.Selector||expected==CcmMenuScreen.LotvEpisodes)&&
                    expected==current);
            if(!safe||current==CcmMenuScreen.Unknown)
                throw new IOException("클릭 직전 캠페인 메뉴·화면 배율 또는 게임 화면이 변경되어 자동 입력을 중단했습니다. 기대="+
                    expected+", 관측="+current+", 종류="+(action=="F2"?"F2":
                    action=="click:73:152"?"Back":"OtherClick"));
        }
        // A different application may become foreground during the OCR work
        // that produced actionState. Reacquire the game BEFORE the last screen
        // classification. A transient black/unreadable/animating frame gets a
        // short bounded read-only observation window; a recognized wrong screen never
        // retries or receives input.
        internal static void RequireStableActionScreenForCase20(
            CcmMenuScreen expected,Func<CcmMenuScreen> inspect,string action,
            Action activate=null,Action pause=null)
        {
            if(inspect==null)throw new IOException("클릭 직전 상태 관찰 함수가 없습니다.");
            if(activate!=null)activate();
            CcmMenuScreen current=inspect();
            for(int retry=0;retry<5&&current==CcmMenuScreen.Unknown;retry++)
            {
                if(pause!=null)pause();
                current=inspect();
            }
            RequireActionScreen(expected,current,action);
        }
        // Full-frame OCR can estimate the wrong text angle from the animated
        // character models and omit three of the four campaign captions.
        // Re-read the actual upper menu in two bounded panels. Every
        // accepted panel must independently prove all four ordered titles;
        // do not combine guessed coordinates with partial full-frame text.
        internal static bool TryReadSelectorLines(Bitmap image,List<CcmOcrLine> full,
            out List<CcmOcrLine> verified)
        {
            bool incomplete;
            return TryReadSelectorLinesCore(image,full,out verified,out incomplete);
        }
        // A missing OCR title is retryable, never a positive conflicting
        // screen, duplicate title, invalid four-title layout or OCR failure.
        internal static bool TryReadSelectorLinesCore(Bitmap image,List<CcmOcrLine> full,
            out List<CcmOcrLine> verified,out bool incomplete)
        {
            verified=null;
            incomplete=false;
            if(image==null||full==null)return false;
            // Even four genuine titles may remain visible beneath a modal.
            // No selector click is authorized while any blocking dialog is
            // positively recognized in this very frame.
            if(CcmMenuOcr.IsDifficulty(full)||HasBlockingMenuDialog(full)||IsProgressWarning(full)||
                CcmMenuOcr.IsLotvEpisodes(full))return false;
            int fullCount=CcmMenuOcr.CampaignSelectorTitleCount(full);
            if(fullCount<0)return false;
            if(CcmMenuOcr.IsCampaignSelector(full)){verified=full;return true;}
            // The live 16:9 selector can omit small captions against animated
            // art. Read four independently bounded card crops at higher scale
            // before the older full-width fallback. The crop positions never
            // become click targets; IsCampaignSelector and OCR bounds remain
            // the only authority for a later action.
            if(fullCount<4||Math.Abs(image.Width/(double)image.Height-16.0/9.0)<=0.025)
            {
                try
                {
                    var cardLines=CcmMenuOcr.ReadSelectorCards(image);
                    if(cardLines.Count>0)
                    {
                        int cardCount=CcmMenuOcr.CampaignSelectorTitleCount(cardLines);
                        if(CcmMenuOcr.IsCampaignSelector(cardLines))
                        {verified=cardLines;return true;}
                        if(cardCount==4)return false;
                        if(cardCount==3&&CcmMenuOcr.TryReadMissingSelectorTitle(
                            image,cardLines,out verified))return true;
                        if(fullCount==4)return false;
                        var combined=new List<CcmOcrLine>(full);
                        combined.AddRange(cardLines);
                        cardCount=CcmMenuOcr.CampaignSelectorTitleCount(combined);
                        if(cardCount==3&&CcmMenuOcr.TryReadMissingSelectorTitle(
                            image,combined,out verified))return true;
                        full=combined;fullCount=cardCount;
                    }
                }
                catch(Exception){verified=null;}
            }
            if(fullCount==4)return false; // All titles but inconsistent layout.
            string family;RectangleF title,continuation;
            if(CcmMenuOcr.TryCampaignFamilyScreen(full,out family,out title,out continuation)||
                CcmMenuOcr.TryCampaignFamilyIdentity(full,out family,out title))return false;
            Rectangle localCard;RectangleF fragment;
            bool anchored=CcmMenuOcr.TryLotvSelectorCardRegion(full,out localCard,out fragment);
            if(anchored)
            {
                try
                {
                    if(CcmMenuOcr.TryReadLotvCaptionContrast(image,full,out verified))
                        return true;
                }
                catch(Exception){return false;}
            }
            bool partialPanel=false;
            var selectorPanels=Math.Abs(image.Width/(double)image.Height-16.0/9.0)<=0.025
                ? new[]{new Rectangle(0,70,1280,140),new Rectangle(0,85,1280,90)}
                : new[]{new Rectangle(0,70,1280,140),new Rectangle(0,0,1280,240),
                    new Rectangle(0,85,1280,90),new Rectangle(0,95,1280,45)};
            foreach(var area in selectorPanels)
            {
                try
                {
                    var detail=CcmMenuOcr.ReadPanel(image,area);
                    int detailCount=CcmMenuOcr.CampaignSelectorTitleCount(detail);
                    if(detailCount<0)return false;
                    if(CcmMenuOcr.IsCampaignSelector(detail))
                    {verified=detail;return true;}
                    if(detailCount==4)return false;
                    // Actual 4K frames 229a/1 and /4: the full-frame OCR
                    // loses either every heading or only the LotV fragment.
                    // A same-image enlarged strip independently recovers
                    // all three neighbors and the exact "공허" fragment.
                    // Reuse the existing two-threshold physical caption
                    // verification on THAT observation, never the expected
                    // center as a click target.
                    Rectangle panelCard;RectangleF panelFragment;
                    if(CcmMenuOcr.TryLotvSelectorCardRegion(detail,out panelCard,out panelFragment))
                    {
                        partialPanel=true;
                        if(CcmMenuOcr.TryReadLotvCaptionContrast(image,detail,out verified))
                        {
                            // If the full-frame pass failed to read the
                            // navigation strip, corroborate the actual top
                            // menu and inspect the central region for dialogs.
                            if(!CcmMenuOcr.IsNavigation(full)&&!CcmMenuOcr.IsNavigation(detail))
                            {
                                List<CcmOcrLine> navigation;
                                if(!TryReadNavigationStrip(image,out navigation))
                                {verified=null;continue;}
                            }
                            var center=CcmMenuOcr.ReadPanel(image,new Rectangle(200,180,880,450));
                            if(CcmMenuOcr.IsDifficulty(center)||HasBlockingMenuDialog(center)||
                                IsProgressWarning(center))
                            {verified=null;return false;}
                            return true;
                        }
                    }
                }
                catch(Exception){return false;}
            }
            if(anchored)
            {
                try
                {
                    var card=CcmMenuOcr.ReadPanel(image,localCard);
                    if(CcmMenuOcr.TryCompleteLotvSelector(full,card,fragment,out verified))
                        return true;
                }
                catch(Exception){return false;}
            }
            incomplete=fullCount>0||partialPanel||CcmMenuOcr.IsNavigation(full);
            return false;
        }
        static string SelectorClickFromGame(IntPtr hwnd,string slot,LiveFrameStamp stamp)
        {
            for(int attempt=0;attempt<3;attempt++)
            {
                stamp.Require();
                using(var image=CaptureScaled(hwnd,2560,stamp))
                {
                    if(image==null)throw new ObservationInvalidatedException("캠페인 선택 화면을 다시 캡처하지 못했습니다. 클릭하지 않았습니다.");
                    RectangleF bounds;
                    var lines=CcmMenuOcr.Read(image);
                    List<CcmOcrLine> verified;bool incomplete;
                    if(!TryReadSelectorLinesCore(image,lines,out verified,out incomplete))
                    {
                        if(!incomplete||attempt==2)
                            throw new IOException("요청한 캠페인 제목을 선택 화면에서 한 곳에 정확히 확인하지 못했습니다. 불완전 인식="+incomplete);
                        Thread.Sleep(140);
                        continue;
                    }
                    if(!CcmMenuOcr.TryCampaignSelectorTarget(verified,slot,out bounds))
                        throw new IOException("요청한 캠페인 제목을 선택 화면에서 한 곳에 정확히 확인하지 못했습니다.");
                    if(bounds.Width<18||bounds.Height<8||bounds.Top<0||bounds.Bottom>520||
                        bounds.Left<0||bounds.Right>1280)
                        throw new IOException("캠페인 제목의 위치나 크기가 안전 범위를 벗어났습니다.");
                    int x=(int)Math.Round(bounds.Left+bounds.Width/2.0);
                    int y=(int)Math.Round(bounds.Top+bounds.Height/2.0);
                    if(x<0||x>=1280||y<0||y>=720)
                        throw new IOException("캠페인 선택 좌표가 기준 화면 밖에 있습니다.");
                    return "click:"+x+":"+y;
                }
            }
            throw new IOException("캠페인 제목을 다시 확인하지 못했습니다.");
        }
        // The caption "캠페인 선택으로 돌아가기" is NOT itself the clickable
        // button in the official SC2 family screen. The blue square with a
        // left chevron sits immediately to its left. Locate that icon from the
        // OCR caption geometry AND verify all four blue-frame edges in the
        // actual captured pixels. A missing or ambiguous icon refuses input.
        internal static bool TryBackArrowIconTarget(Bitmap image,
            RectangleF caption,out RectangleF icon)
        {
            icon=RectangleF.Empty;
            float horizontalStretch=CcmMenuOcr.CanonicalHorizontalStretch(image);
            if(image==null||image.Width<640||image.Height<360||
                caption.Height<6||caption.Height>60||
                caption.Left<caption.Height*1.5f*horizontalStretch||caption.Top<0||
                caption.Right>1280||caption.Bottom>720)return false;
            // Work in the native text aspect for every stencil sample,
            // then map the verified rectangle back to canonical click space.
            caption=new RectangleF(caption.X/horizontalStretch,caption.Y,
                caption.Width/horizontalStretch,caption.Height);
            float sx=image.Width/1280f*horizontalStretch,sy=image.Height/720f;
            Func<float,float,Color> pixel=(x,y)=>{
                int px=Math.Max(0,Math.Min(image.Width-1,(int)Math.Round(x*sx)));
                int py=Math.Max(0,Math.Min(image.Height-1,(int)Math.Round(y*sy)));
                return image.GetPixel(px,py);
            };
            Func<Color,bool> frame=c=>c.G>=50&&c.B>=85&&
                c.B>c.R*1.6&&c.G>c.R*1.5&&c.B>c.G*1.2;
            // A real paired physical capture has the same Back caption and
            // geometry in both states, but hovering brightens the cyan rim
            // (e.g. 157,214,254) beyond the normal G/R ratio. Accept this
            // separate palette only with a majority on ALL four edges,
            // a visible glyph and dark inner corners. Neutral gray/white
            // text and a solid cyan rectangle cannot provide that proof.
            Func<Color,bool> hoverFrame=c=>c.R>=70&&c.G>=135&&c.B>=190&&
                c.B-c.R>=65&&c.G-c.R>=35&&c.B-c.G>=25;
            float h=caption.Height;
            // Thin cyan frame lines can land between normalized samples
            // after DPI conversion or OCR's subpixel caption measurement.
            // A tolerance is permitted only perpendicular to each edge,
            // and the tolerant path requires a majority on all four edges.
            float edgeTolerance=Math.Min(0.9f,h*0.08f);
            Func<float,float,bool,bool> nearFrame=(x,y,vertical)=>
                frame(pixel(x,y))||
                frame(pixel(x+(vertical?edgeTolerance:0),y+(vertical?0:edgeTolerance)))||
                frame(pixel(x-(vertical?edgeTolerance:0),y-(vertical?0:edgeTolerance)));
            Func<float,float,bool,bool> nearHoverFrame=(x,y,vertical)=>
                hoverFrame(pixel(x,y))||
                hoverFrame(pixel(x+(vertical?edgeTolerance:0),y+(vertical?0:edgeTolerance)))||
                hoverFrame(pixel(x-(vertical?edgeTolerance:0),y-(vertical?0:edgeTolerance)));
            float predictedX=caption.Left-2.2f*h;
            float predictedY=caption.Top+caption.Height/2f;
            int best=-1;float bestX=0,bestY=0,bestRx=0,bestRy=0;
            // Live WoL captures of the same button differ by half a
            // normalized OCR pixel in caption height. Permit a slightly
            // larger relative frame, while retaining the glyph, four-edge,
            // caption-side and repeated live observation requirements.
            for(int ix=-3;ix<=3;ix++)
                for(int iy=-3;iy<=3;iy++)
                {
                    float cx=predictedX+ix*h*.14f;
                    float cy=predictedY+iy*h*.14f;
                    int glyph=0;
                    for(int dx=-2;dx<=2;dx++)
                        for(int dy=-2;dy<=2;dy++)
                        {
                            Color c=pixel(cx+dx*h*.12f,cy+dy*h*.12f);
                            if(c.R>=75&&c.G>=115&&c.B>=155)glyph++;
                        }
                    if(glyph<2)continue;
                    int darkInnerCorners=0;
                    foreach(int dx in new[]{-1,1})foreach(int dy in new[]{-1,1})
                    {
                        Color c=pixel(cx+dx*h*.52f,cy+dy*h*.52f);
                        if(c.R<75&&c.G<135&&c.B<195)darkInnerCorners++;
                    }
                    // The frame is visibly wider than it is tall in some
                    // windowed SC2 renderings. Probe only a narrow range of
                    // relative radii, never a full-screen color search. All
                    // FOUR edges and the central white chevron are required.
                    foreach(float rxRatio in new[]{0.82f,0.91f,1.00f,1.09f,1.18f,1.27f})
                        foreach(float ryRatio in new[]{0.74f,0.83f,0.92f,1.01f,1.10f,1.19f,1.28f})
                        {
                            float rx=h*rxRatio,ry=h*ryRatio;
                            int[] edges=new int[4];
                            int[] nearby=new int[4];
                            int[] hoverNearby=new int[4];
                            for(int sample=-3;sample<=3;sample++)
                            {
                                float d=sample*h*.16f;
                                if(frame(pixel(cx-rx,cy+d)))edges[0]++;
                                if(frame(pixel(cx+rx,cy+d)))edges[1]++;
                                if(frame(pixel(cx+d,cy-ry)))edges[2]++;
                                if(frame(pixel(cx+d,cy+ry)))edges[3]++;
                                if(nearFrame(cx-rx,cy+d,true))nearby[0]++;
                                if(nearFrame(cx+rx,cy+d,true))nearby[1]++;
                                if(nearFrame(cx+d,cy-ry,false))nearby[2]++;
                                if(nearFrame(cx+d,cy+ry,false))nearby[3]++;
                                if(nearHoverFrame(cx-rx,cy+d,true))hoverNearby[0]++;
                                if(nearHoverFrame(cx+rx,cy+d,true))hoverNearby[1]++;
                                if(nearHoverFrame(cx+d,cy-ry,false))hoverNearby[2]++;
                                if(nearHoverFrame(cx+d,cy+ry,false))hoverNearby[3]++;
                            }
                            bool exact=edges.All(n=>n>=2)&&edges.Sum()+glyph>=13;
                            bool tolerant=glyph>=4&&nearby.All(n=>n>=4);
                            bool hovered=glyph>=4&&darkInnerCorners>=3&&
                                hoverNearby.All(n=>n>=4);
                            if(!exact&&!tolerant&&!hovered)continue;
                            int score=exact?edges.Sum()+glyph+32:
                                (tolerant?nearby.Sum()+glyph:hoverNearby.Sum()+glyph);
                            if(score>best)
                            {best=score;bestX=cx;bestY=cy;bestRx=rx;bestRy=ry;}
                        }
                }
            if(best<13)return false;
            RectangleF target=new RectangleF(bestX-bestRx,bestY-bestRy,
                bestRx*2,bestRy*2);
            if(target.Left<0||target.Top<0||target.Right>=caption.Left||
                target.Right*horizontalStretch>1280||target.Bottom>720)return false;
            icon=new RectangleF(target.X*horizontalStretch,target.Y,
                target.Width*horizontalStretch,target.Height);
            return true;
        }
        // Whole-screen OCR may corrupt the small cyan Back caption, or
        // measure its height too narrowly for the frame verifier. Recover
        // the text with a bounded upper-menu OCR panel. A second distinct
        // caption in the full frame must still refuse the action.
        internal static bool TryBackArrowFromMenu(Bitmap image,List<CcmOcrLine> lines,
            out RectangleF caption,out RectangleF icon)
        {
            caption=RectangleF.Empty;icon=RectangleF.Empty;
            if(image==null||lines==null)return false;
            if(CcmMenuOcr.TryCampaignBackTarget(lines,out caption)&&
                TryBackArrowIconTarget(image,caption,out icon))return true;
            caption=RectangleF.Empty;icon=RectangleF.Empty;
            var combined=new List<CcmOcrLine>(lines);
            var candidates=new List<Tuple<RectangleF,RectangleF>>();
            foreach(var region in new[]{new Rectangle(0,80,420,170),
                new Rectangle(0,100,360,100),new Rectangle(0,80,600,220)})
            {
                try
                {
                    var detail=CcmMenuOcr.ReadPanel(image,region);
                    combined.AddRange(detail);
                    RectangleF local,candidate;
                    if(CcmMenuOcr.TryCampaignBackTarget(detail,out local)&&
                        TryBackArrowIconTarget(image,local,out candidate))
                        candidates.Add(Tuple.Create(local,candidate));
                }
                catch(Exception){}
            }
            RectangleF shared;
            if(candidates.Count==0||
                !CcmMenuOcr.TryCampaignBackTarget(combined,out shared))return false;
            var first=candidates[0];
            foreach(var other in candidates)
            {
                var overlap=RectangleF.Intersect(first.Item2,other.Item2);
                float area=Math.Min(first.Item2.Width*first.Item2.Height,
                    other.Item2.Width*other.Item2.Height);
                if(area<=0||overlap.Width*overlap.Height<area*.65f)return false;
            }
            caption=first.Item1;icon=first.Item2;return true;
        }
        static string StableSemanticClickFromGame(IntPtr hwnd,
            Func<List<CcmOcrLine>,Bitmap,RectangleF?> locate,string purpose,
            CcmMenuScreen expected,string actionKind,LiveFrameStamp stamp)
        {
            string first=null;
            // Every accepted observation proves both state and target from
            // the same physical frame. An unknown frame breaks the streak.
            // No extra stale-target generic classification after the last hit.
            for(int attempt=0;attempt<5;attempt++)
            {
                stamp.Require();
                string observed=null;
                using(var image=CaptureScaled(hwnd,2560,stamp))
                {
                    if(image==null)throw new ObservationInvalidatedException(purpose+" 화면을 다시 캡처하지 못했습니다.");
                    List<CcmOcrLine> lines;
                    var state=ReadSemanticScreen(image,out lines);
                    if(state!=CcmMenuScreen.Unknown)
                    {
                        RequireActionScreen(expected,state,actionKind);
                        if(HasBlockingMenuDialog(lines)||IsProgressWarning(lines))
                            throw new IOException("다른 안내창이 열려 있어 입력하지 않았습니다.");
                        RectangleF? bounds=locate(lines,image);
                        if(bounds.HasValue)
                        {
                            RectangleF rect=bounds.Value;
                            if(rect.Width<8||rect.Height<6||rect.Left<0||rect.Top<0||
                                rect.Right>1280||rect.Bottom>720)
                                throw new IOException(purpose+" 요소의 실제 위치·크기가 유효하지 않습니다.");
                            observed="click:"+(int)Math.Round(rect.Left+rect.Width/2.0)+
                                ":"+(int)Math.Round(rect.Top+rect.Height/2.0);
                        }
                    }
                }
                stamp.Require();
                if(first!=null&&observed!=null)
                    return RecheckedSelectorAction(first,observed);
                first=observed;
                if(attempt<4)Thread.Sleep(180);
            }
            throw new IOException(purpose+" 요소를 같은 화면에서 연속 두 번 확인하지 못했습니다. 입력하지 않았습니다.");
        }
        static string BackClickFromGame(IntPtr hwnd,CcmMenuScreen expected,LiveFrameStamp stamp)
        {
            return StableSemanticClickFromGame(hwnd,(lines,image)=>{
                RectangleF caption=RectangleF.Empty,icon=RectangleF.Empty;
                if(!TryBackArrowFromMenu(image,lines,out caption,out icon))return null;
                return icon;
            },"캠페인 선택으로 돌아가기",expected,"click:73:152",stamp);
        }
        // r488: the episode screen can be classified from its two outer
        // subtitles even when the small center caption was misread. Recover
        // that caption and its independent neighboring witnesses from the
        // SAME immutable frame; never reuse a target from an older capture.
        internal static bool TryLotvMainStoryTargetFromFrame(Bitmap image,
            List<CcmOcrLine> lines,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(image==null||lines==null||!CcmMenuOcr.IsLotvEpisodes(lines)||
                HasBlockingMenuDialog(lines)||IsProgressWarning(lines))return false;
            if(CcmMenuOcr.TryLotvMainStoryTarget(lines,out bounds))return true;
            var enhanced=ReadResponsiveMenuLines(image,true,lines);
            if(!CcmMenuOcr.IsLotvEpisodes(enhanced)||CcmMenuOcr.IsDifficulty(enhanced)||
                HasBlockingMenuDialog(enhanced)||IsProgressWarning(enhanced))return false;
            return CcmMenuOcr.TryLotvMainStoryTarget(enhanced,out bounds);
        }
        static string LotvMainStoryClickFromGame(IntPtr hwnd,CcmMenuScreen expected,LiveFrameStamp stamp)
        {
            return StableSemanticClickFromGame(hwnd,(lines,image)=>{
                RectangleF bounds;
                return TryLotvMainStoryTargetFromFrame(image,lines,out bounds)?
                    (RectangleF?)bounds:null;
            },"공허의 유산 주 이야기",expected,"click:333:367",stamp);
        }
        internal static string RecheckedSelectorAction(string original,string current)
        {
            if(String.IsNullOrWhiteSpace(original)||String.IsNullOrWhiteSpace(current))
                throw new IOException("캠페인 제목을 클릭 직전에 재확인하지 못했습니다.");
            var first=original.Split(':');var second=current.Split(':');
            if(first.Length!=3||second.Length!=3||first[0]!="click"||second[0]!="click")
                throw new IOException("캠페인 선택 좌표가 올바르지 않습니다.");
            int x1=Int32.Parse(first[1]),y1=Int32.Parse(first[2]);
            int x2=Int32.Parse(second[1]),y2=Int32.Parse(second[2]);
            if(Math.Abs(x1-x2)>12||Math.Abs(y1-y2)>12)
                throw new IOException("캠페인 제목 위치가 클릭 직전에 이동했습니다. 입력하지 않았습니다.");
            return current;
        }
        // Exact SC2 window only. WGC continues to observe an occluded client;
        // no desktop copy, foreground activation, input or screenshot file.
        [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",SetLastError=true)]
        static extern IntPtr DirectLoginResponsiveProbe(IntPtr window,uint message,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
        internal static IntPtr AcquireDirectLoginWindow(string gameRoot,CcmGameSession session)
        {
            // Window identity is independent of foreground and held buttons.
            // The input gate waits separately; never turn a user's click into
            // a false process/window replacement or steal focus here.
            RequireSameGame(session,CcmDirectLaunch.Observe(gameRoot));
            IntPtr hwnd=GameWindow(gameRoot,session);
            if(hwnd!=IntPtr.Zero)RequireLaunchSession(gameRoot,session,hwnd);
            return hwnd;
        }
        internal static CcmMenuScreen ReadBackgroundDirectMenu(string gameRoot,CcmGameSession session)
        {
            // Login/bootstrap callers historically receive Unknown while the
            // GPU client initializes. Geometry-wait is an authentication-menu
            // observer concern, not a failure of the login attempt itself.
            return ReadBackgroundDirectMenuCore(gameRoot,session,false);
        }
        internal static CcmMenuScreen ReadBackgroundStartupMenu(string gameRoot,CcmGameSession session,bool fullSemantic)
        {return ReadBackgroundDirectMenuCore(gameRoot,session,false,fullSemantic);}
        static CcmMenuScreen ReadBackgroundDirectMenuCore(string gameRoot,CcmGameSession session,bool requireGeometry,bool fullSemantic=true)
        {
            bool ignored;return ReadBackgroundAuthenticationObservation(gameRoot,session,requireGeometry,fullSemantic,out ignored);
        }
        static CcmMenuScreen ReadBackgroundAuthenticationObservation(string gameRoot,CcmGameSession session,bool requireGeometry,bool fullSemantic,out bool servicePending)
        {
            servicePending=false;
            using(var pixels=CcmBackgroundCapture.CaptureClient(gameRoot,session))
            {
                if(pixels==null)
                {
                    if(requireGeometry)throw new ObservationInvalidatedException("게임 화면을 다시 확인할 때까지 대기합니다.");
                    return CcmMenuScreen.Unknown;
                }
                var viewport=VerifiedViewport(pixels.Width,pixels.Height,pixels);
                if(viewport.IsEmpty)
                {
                    if(requireGeometry)throw new ObservationInvalidatedException("게임 표시 영역을 다시 확인할 때까지 대기합니다.");
                    return CcmMenuScreen.Unknown;
                }
                using(var normalized=new Bitmap(2560,1440))
                {
                    CcmMenuOcr.PreserveNativeAspect(normalized,viewport.Size);
                    using(var graphics=Graphics.FromImage(normalized))
                        graphics.DrawImage(pixels,new Rectangle(0,0,2560,1440),viewport,GraphicsUnit.Pixel);
                    // Authentication only needs a verified live navigation
                    // surface, not every campaign selector/family panel. The
                    // generic menu reader can perform several slow OCR passes.
                    CcmMenuScreen state=ReadAuthenticationConnectionFrame(normalized,fullSemantic,out servicePending);
                    if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(gameRoot)))
                        throw new IOException("SC2 배경 메뉴 관찰 중 세션이 바뀌었습니다.");
                    return state;
                }
            }
        }
        // Pure classification of one already pinned/normalized frame. The
        // startup poll may defer navigation recovery/family OCR, but never skip login or
        // blocking-dialog checks, or reuse authentication between captures.
        internal static CcmMenuScreen ReadDirectAuthenticationFrame(Bitmap normalized,bool fullSemantic)
        {
            bool ignored;return ReadAuthenticationConnectionFrame(normalized,fullSemantic,out ignored);
        }
        internal static CcmMenuScreen ReadAuthenticationConnectionFrame(Bitmap normalized,bool fullSemantic,out bool servicePending)
        {
            servicePending=false;
            if(normalized==null)return CcmMenuScreen.Unknown;
            CcmMenuScreen state;
            if(CcmMenuOcr.IsBattleNetLoginSurface(normalized))state=CcmMenuScreen.BattleNetLogin;
            else
            {
                var lines=CcmMenuOcr.Read(normalized);
                servicePending=CcmDirectLoginVisual.ServiceConnectionPending(lines);
                if(servicePending)return CcmMenuScreen.Unknown;
                bool blocked=CcmMenuOcr.IsDifficulty(lines)||HasBlockingMenuDialog(lines)||IsProgressWarning(lines);
                bool navigation=!blocked&&CcmMenuOcr.IsNavigation(lines);
                bool navigationStripAbsent=false;
                if(!blocked&&!navigation&&fullSemantic)
                {
                    List<CcmOcrLine> strip;
                    navigation=TryReadNavigationStrip(normalized,out strip);
                    navigationStripAbsent=!navigation;
                }
                // Used solely as authenticated-menu evidence. No
                // campaign navigation or click is derived from this.
                if(navigation)state=CcmMenuScreen.Home;
                else if(blocked)state=CcmMenuScreen.Unknown;
                else if(!fullSemantic)state=CcmMenuScreen.Unknown;
                else {List<CcmOcrLine> ignored;state=ReadSemanticScreenFromObservation(normalized,lines,navigationStripAbsent,out ignored);}
            }
            return state;
        }
        internal static bool IsAuthenticatedDirectMenu(CcmMenuScreen state)
        {
            return state==CcmMenuScreen.Home||state==CcmMenuScreen.Selector||
                state==CcmMenuScreen.Wol||state==CcmMenuScreen.Hots||
                state==CcmMenuScreen.Lotv||state==CcmMenuScreen.LotvEpisodes||state==CcmMenuScreen.Nco||
                state==CcmMenuScreen.WolNewOnly||state==CcmMenuScreen.HotsNewOnly||
                state==CcmMenuScreen.LotvNewOnly||state==CcmMenuScreen.NcoNewOnly;
        }
        internal static async Task RequireBackgroundAuthenticatedMenuAsync(string gameRoot,
            CcmGameSession session,Action verify,int timeoutMs=90000,Action<string> trace=null)
        {
            var clock=CcmActiveClock.StartNew();
            int confirmations=0;
            IDisposable geometryPause=null,servicePause=null;
            try {
            do
            {
                verify();
                IntPtr waitWindow=GameWindow(gameRoot,session);
                if(waitWindow!=IntPtr.Zero)await WaitForPinnedGameFocusAsync(gameRoot,session,waitWindow,verify,CancellationToken.None);
                var readClock=Stopwatch.StartNew();
                CcmMenuScreen state=CcmMenuScreen.Unknown;bool geometryUnavailable=false,servicePending=false;
                try {state=await Task.Run(()=>ReadBackgroundAuthenticationObservation(gameRoot,session,true,true,out servicePending));}
                catch(ObservationInvalidatedException)
                {
                    confirmations=0;
                    if(geometryPause==null)
                    {
                        geometryPause=CcmForegroundPause.Enter();
                        if(trace!=null)trace("direct authenticated-menu geometry-wait;input=false;deadlinePaused=true");
                    }
                    geometryUnavailable=true;
                }
                if(geometryUnavailable){await Task.Delay(500);continue;}
                if(geometryPause!=null)
                {
                    geometryPause.Dispose();geometryPause=null;
                    if(trace!=null)trace("direct authenticated-menu geometry-resumed;freshFrame=true");
                }
                if(servicePending)
                {
                    confirmations=0;
                    if(servicePause==null)
                    {
                        servicePause=CcmForegroundPause.Enter();
                        if(trace!=null)trace("direct authenticated-menu service-wait;input=false;deadlinePaused=true");
                    }
                    await Task.Delay(750);continue;
                }
                if(servicePause!=null)
                {
                    servicePause.Dispose();servicePause=null;
                    if(trace!=null)trace("direct authenticated-menu service-ready;freshFrame=true");
                }
                confirmations=IsAuthenticatedDirectMenu(state)?confirmations+1:0;
                if(trace!=null)trace("direct authenticated-menu observation state="+state+
                    ";readMs="+readClock.ElapsedMilliseconds+";confirmations="+confirmations);
                if(confirmations>=2)return;
                if(clock.ElapsedMilliseconds>=timeoutMs)break;
                await Task.Delay(750);
            }while(true);
            } finally {if(geometryPause!=null)geometryPause.Dispose();if(servicePause!=null)servicePause.Dispose();}
            throw new IOException("SC2 로그인 완료 메뉴를 배경에서 확인하지 못했습니다. 맵·저장 요청은 보내지 않았습니다. SC2에서 로그인을 마친 뒤 다시 실행해 주세요.");
        }

        internal static async Task RequireMenuForDirectAsync(string gameRoot,CcmGameSession expected,
            bool userAuthorizedForegroundActivation=false)
        {
            if(expected==null)throw new IOException("확인할 스타2 실행 정보가 없습니다.");
            IntPtr hwnd;
            using(var process=Process.GetProcessById(expected.Id))
            {
                if(process.HasExited||process.StartTime.ToUniversalTime().Ticks!=expected.StartedUtcTicks||
                    !String.Equals(CcmDirectLaunch.ExecutablePath(process),expected.Executable,StringComparison.OrdinalIgnoreCase)||
                    !CcmDirectLaunch.Same(expected,CcmDirectLaunch.Observe(gameRoot)))
                    throw new IOException("파일을 받을 스타2가 바뀌어 실행을 중단했습니다.");
                hwnd=process.MainWindowHandle;
            }
            if(hwnd==IntPtr.Zero)throw new IOException("실행 중인 스타2 창을 확인하지 못했습니다.");
            // The caller may spend exactly one foreground authorization only
            // after the user explicitly chose this direct map/save action.
            // Pin the original SC2 PID and HWND before using the stronger
            // Windows foreground helper; never activate another game window,
            // and never do so while a physical pointer button is held.
            if(userAuthorizedForegroundActivation)
            {
                TraceMenuInput("direct-launch-authorized-focus-attempt",hwnd,
                    "userAuthorized=true;expectedPid="+expected.Id+
                    ";foreground="+GetForegroundWindow().ToInt64()+
                    ";pointerHeld="+PhysicalPointerButtonDown());
                if(!TryAuthorizedForegroundWindow(hwnd,(uint)expected.Id))
                    throw new IOException("사용자가 승인한 1회 게임 창 활성화가 실패했습니다. PID/HWND 소유권 또는 포인터 상태를 확인하고 화면 입력 없이 중단했습니다.");
                if(!CcmDirectLaunch.Same(expected,CcmDirectLaunch.Observe(gameRoot)))
                    throw new IOException("1회 게임 창 활성화 중 SC2 PID·시작 시각·실행 경로가 변경됐습니다.");
                TraceMenuInput("direct-launch-authorized-focus-succeeded",hwnd,
                    "expectedPid="+expected.Id+";foreground="+GetForegroundWindow().ToInt64());
            }
            ActivateGameWindow(hwnd);
            CcmMenuScreen state=CcmMenuScreen.Unknown;
            for(int attempt=0;attempt<6;attempt++)
            {
                if(!CcmDirectLaunch.Same(expected,CcmDirectLaunch.Observe(gameRoot))||
                    GameWindow(gameRoot,expected)!=hwnd)
                    throw new IOException("게임 메뉴 관찰 중 SC2 PID·시작 시각·창 소유권이 변경됐습니다.");
                if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                    throw new IOException("메뉴 관찰 중 SC2 전면 창이 바뀌었습니다. 게임 입력 없이 중단했습니다.");
                string captureMode=null;
                bool foregroundCaptureSucceeded=false;
                state=await Task.Run(()=>ReadDirectLaunchMenuFrame(hwnd,
                    out captureMode,out foregroundCaptureSucceeded));
                TraceMenuInput("direct-launch-menu-observation",hwnd,
                    "attempt="+(attempt+1)+";capture="+captureMode+
                    ";foregroundCaptureSucceeded="+foregroundCaptureSucceeded+
                    ";state="+state+";inputSent=false;expectedPid="+expected.Id);
                if(state!=CcmMenuScreen.Unknown)return;
                if(attempt<5)await Task.Delay(300);
            }
            throw new IOException("기존 게임의 메인·캠페인 메뉴를 6회 관찰해도 확인하지 못했습니다. 임무를 저장하고 메뉴로 나온 뒤 다시 실행해 주세요.");
        }

        internal static int AdvanceDifficultyConfirmation(int previous,int requestedIndex,
            bool modalVerified,int observedIndex)
        {
            if(!modalVerified||requestedIndex<0||requestedIndex>3||
                observedIndex!=requestedIndex)return 0;
            return previous>=1?2:1;
        }

        // Pure frame-local verification, shared with archived-frame QA.
        // This method never activates a window or emits an input.
        internal static bool TryVerifyNewCampaignAction(Bitmap picture,string slot,
            CcmDifficulty requested,bool modal,string label,out RectangleF latest)
        {
            string ignored;
            return TryVerifyNewCampaignAction(picture,slot,requested,modal,label,
                out latest,out ignored);
        }
        internal static bool TryVerifyNewCampaignAction(Bitmap picture,string slot,
            CcmDifficulty requested,bool modal,string label,out RectangleF latest,
            out string diagnostic)
        {
            latest=RectangleF.Empty;
            diagnostic="";
            if(picture==null){diagnostic="capture-null";return false;}
            Func<string,List<CcmOcrLine>,string> describe=(reason,observed)=>{
                string detail=observed==null?"":String.Join(" || ",observed
                    .OrderBy(l=>l.Bounds.Top).ThenBy(l=>l.Bounds.Left).Take(40).Select(l=>
                    "["+l.Bounds.Left.ToString("0.0")+","+
                    l.Bounds.Top.ToString("0.0")+","+
                    l.Bounds.Width.ToString("0.0")+","+
                    l.Bounds.Height.ToString("0.0")+"]"+
                    CcmMenuOcr.Compact(l.Text)));
                return reason+";label="+(label??"")+";slot="+(slot??"")+";ocr="+detail;
            };
            if(modal)
            {
                var raw=ReadResponsiveMenuLines(picture,true);
                if(IsProgressWarning(raw)){diagnostic=describe("progress-warning",raw);return false;}
                if(HasBlockingMenuDialogCore(raw,false)){diagnostic=describe("blocking-modal",raw);return false;}
                RectangleF[] rows;
                if(!TryLiveDifficultyRows(raw,out rows)||
                    !DifficultyModalFamilyMatches(raw,slot,rows[0]))
                {diagnostic=describe("difficulty-rows-or-family-unverified",raw);return false;}
                int index=Array.IndexOf(new[]{CcmDifficulty.Easy,CcmDifficulty.Normal,
                    CcmDifficulty.Hard,CcmDifficulty.Brutal},requested);
                if(index<0){diagnostic=describe("difficulty-not-requested",raw);return false;}
                latest=rows[index];diagnostic="verified-difficulty-row="+requested;return true;
            }
            List<CcmOcrLine> classified;
            var semantic=ReadSemanticScreen(picture,out classified);
            if(FamilyState(semantic)!=Expected(slot))
            {diagnostic=describe("family-state="+semantic+" expected="+Expected(slot),classified);return false;}
            var fresh=ReadResponsiveMenuLines(picture,true,classified);
            if(IsProgressWarning(fresh)){diagnostic=describe("progress-warning",fresh);return false;}
            if(HasBlockingMenuDialog(fresh)){diagnostic=describe("blocking-menu-dialog",fresh);return false;}
            RecoverNewCampaignDropdown(picture,fresh);
            if(label!="더보기"&&label!="새캠페인")
            {diagnostic=describe("unexpected-label",fresh);return false;}
            if(label=="새캠페인")
            {
                if(!UniquePhysicalLabel(fresh.Where(l=>IsNewCampaignMenuLabel(l.Text)),out latest)&&
                    !TryFindNewCampaignDropdownItem(fresh,out latest))
                {diagnostic=describe("new-campaign-dropdown-row-not-verified",fresh);return false;}
            }
            else if(!UniquePhysicalLabel(fresh.Where(l=>CcmMenuOcr.Compact(l.Text)==label),out latest))
            {diagnostic=describe("label-not-unique-or-physical",fresh);return false;}
            if(label=="더보기"&&HasPossibleMoreDropdown(fresh,latest))
            {latest=RectangleF.Empty;diagnostic=describe("more-dropdown-already-open",fresh);return false;}
            diagnostic="verified-family="+semantic+";label="+label+";bounds="+
                latest.Left.ToString("0.0")+","+latest.Top.ToString("0.0")+","+
                latest.Width.ToString("0.0")+","+latest.Height.ToString("0.0");
            return true;
        }

        internal static async Task<CcmContinueNavigationResult> NewCampaignAsync(
            string gameRoot,string slot,
            CcmDifficulty requested=CcmDifficulty.Unspecified,
            Action verifyBeforeAction=null,bool userAuthorizedActivation=false)
        {
            const bool synthetic=false;
            CcmGameSession before=CcmDirectLaunch.Observe(gameRoot);
            var familyResult=await NavigateAsync(gameRoot,slot,false,
                verifyBeforeAction:verifyBeforeAction,userAuthorizedActivation:userAuthorizedActivation);
            CcmGameSession pinned=CcmDirectLaunch.Observe(gameRoot);
            if(before!=null)RequireSameGame(before,pinned);
            IntPtr hwnd=GameWindow(gameRoot,pinned);
            Func<bool,List<CcmOcrLine>> read=null;
            int selectedIndicator=-1;
            Func<int,int,bool,string,RectangleF,Task> click=async (x,y,modal,label,originalBounds)=>{
                LiveFrameStamp stamp=null;
                if(!synthetic)
                {
                    int verificationMisses=0;
                    while(true)
                    {
                    try {
                    await WaitForPinnedPointerIdleAsync(gameRoot,pinned,hwnd);
                    ClientPoint scanPointer;
                    if(!GetCursorPos(out scanPointer))continue;
                    stamp=ObserveCurrentForeground(hwnd);
                    // The real dispatch uses a SINGLE captured frame for
                    // the semantic state, warning checks and target. The
                    // synthetic callbacks below retain their existing tests.
                        RectangleF latest=RectangleF.Empty;string verification=null;
                    using(var picture=CaptureScaled(hwnd,2560,stamp))
                    {
                        if(picture==null)throw new ObservationInvalidatedException("최종 입력 직전 표시 영역을 다시 확인합니다.");
                            if(!TryVerifyNewCampaignAction(picture,slot,requested,modal,label,
                                out latest,out verification))
                            {
                                TraceMenuInput("new-campaign-action-verification-blocked",hwnd,
                                    verification??"diagnostic-unavailable");
                                // A single GPU/OCR frame can lose one caption.
                                // Reobserve without input, retaining the full
                                // semantic/warning/identity proof on every pass.
                                bool missingCaption=verification!=null&&
                                    (verification.StartsWith("label-not-unique-or-physical;",StringComparison.Ordinal)||
                                     verification.StartsWith("new-campaign-dropdown-row-not-verified;",StringComparison.Ordinal));
                                if(missingCaption&&++verificationMisses<4)
                                {stamp.Require();await Task.Delay(200);continue;}
                                throw new IOException("현재 화면의 계열·안내창·버튼을 함께 검증하지 못했습니다. 입력하지 않았습니다. · "+
                                    (verification??"diagnostic-unavailable"));
                            }
                    }
                    // A resize can move the same uniquely verified semantic
                    // button. Use this fresh frame's location and stamp rather
                    // than rejecting the request or clicking stale coordinates.
                    originalBounds=latest;
                    if(verifyBeforeAction!=null)verifyBeforeAction();
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    ClientPoint currentPointer;
                    if(!GetCursorPos(out currentPointer)||currentPointer.X!=scanPointer.X||
                        currentPointer.Y!=scanPointer.Y||!stamp.Current())continue;
                    SendClick(hwnd,(int)Math.Round(latest.Left+latest.Width/2),
                        (int)Math.Round(latest.Top+latest.Height/2),stamp);
                    return;
                    } catch(ObservationInvalidatedException) {
                        // Nothing was dispatched. Wait for an unobscured fresh
                        // frame of this same game; never replay a sent click.
                    }
                    if(verifyBeforeAction!=null)verifyBeforeAction();
                    RequireLaunchSession(gameRoot,pinned,hwnd);
                    await Task.Delay(200);
                    }
                }
                throw new InvalidOperationException("Development-only synthetic navigation is unavailable.");
            };
            read=difficulty=>{
                RequireSameGame(pinned,CcmDirectLaunch.Observe(gameRoot));
                if(GameWindow(gameRoot,pinned)!=hwnd)
                    throw new IOException("캠페인 글자 확인 중 게임 창이 바뀌었습니다.");
                var stamp=ObserveCurrentForeground(hwnd);
                using(var picture=CaptureScaled(hwnd,2560,stamp))
                {
                    if(picture==null)throw new ObservationInvalidatedException("새 캠페인 표시 영역을 다시 확인합니다.");
                    // Read the complete responsive viewport. Cropping the
                    // historical 16:9 button rectangles loses controls when
                    // SC2 reflows a 4:3, ultrawide or resized window.
                    var observedLines=ReadResponsiveMenuLines(picture,true);
                    if(IsProgressWarning(observedLines)||HasBlockingMenuDialogCore(observedLines,!difficulty))
                        throw new IOException("다른 안내 또는 진행 변경 경고창을 확인했습니다.");
                    if(difficulty)observedLines=ReadVerifiedDifficultyRows(picture,observedLines,
                        out selectedIndicator);
                    else RecoverNewCampaignDropdown(picture,observedLines);
                    stamp.Require();
                    return observedLines;
                }
            };
            Func<bool,Task<List<CcmOcrLine>>> readStable=async modal=>{
                for(;;)
                {
                    if(verifyBeforeAction!=null)verifyBeforeAction();
                    try {return await Task.Run(()=>read(modal));}
                    catch(ObservationInvalidatedException) { }
                    // A hidden/resized frame is a pending observation, not a
                    // failed difficulty confirmation. User cancellation and
                    // the pinned process identity still govern every retry.
                    if(!synthetic)RequireLaunchSession(gameRoot,pinned,hwnd);
                    using(CcmForegroundPause.Enter())await Task.Delay(350);
                }
            };
            // A newly authenticated game may render a valid family panel a
            // moment before PrintWindow / OCR can read its buttons. Reobserve
            // only the known panel; never click an unrecognized screen.
            Func<Func<List<CcmOcrLine>,bool>,Task<List<CcmOcrLine>>> findButtons=
                async matches=>{
                    for(int attempt=0;attempt<5;attempt++)
                    {
                        try
                        {
                            var observed=await readStable(false);
                            if(matches(observed))return observed;
                        }
                        catch(IOException error) {
                            /* Transient black GPU frame / OCR timeout. */
                        }
                        if(attempt<4)
                        {
                            await Task.Delay(600);
                        }
                    }
                    return new List<CcmOcrLine>();
                };
            var lines=await findButtons(observed=>observed.Any(x=>
                IsNewCampaignMenuLabel(x.Text)||CcmMenuOcr.Compact(x.Text)=="더보기")||
                HasNewCampaignDropdownItem(observed));
            RectangleF dropdownTarget=RectangleF.Empty;
            var buttons=lines.Where(x=>IsNewCampaignMenuLabel(x.Text)).ToArray();
            if(buttons.Length==0)
            {
                if(TryFindNewCampaignDropdownItem(lines,out dropdownTarget))
                    buttons=new[]{new CcmOcrLine{Text="새캠페인",Bounds=dropdownTarget}};
            }
            // SC2 5.x places New Campaign in More when progress exists.
            // Observe the actual label; never assume that the middle button
            // (Achievements on the verified client) starts a new campaign.
            if(buttons.Length==0)
            {
                var more=lines.Where(x=>CcmMenuOcr.Compact(x.Text)=="더보기").ToArray();
                if(more.Length==1&&!HasPossibleMoreDropdown(lines,more[0].Bounds)&&FamilyState(
                    ReadScreen(hwnd))==Expected(slot))
                {
                    int moreX=(int)(more[0].Bounds.Left+more[0].Bounds.Width/2);
                    int moreY=(int)(more[0].Bounds.Top+more[0].Bounds.Height/2);
                    await click(moreX,moreY,false,"더보기",more[0].Bounds);
                    await Task.Delay(700);
                    lines=await findButtons(observed=>observed.Any(x=>
                        IsNewCampaignMenuLabel(x.Text))||
                        HasNewCampaignDropdownItem(observed));
                    buttons=lines.Where(x=>IsNewCampaignMenuLabel(x.Text)).ToArray();
                    if(buttons.Length==0&&TryFindNewCampaignDropdownItem(lines,out dropdownTarget))
                        buttons=new[]{new CcmOcrLine{Text="새캠페인",Bounds=dropdownTarget}};
                }
            }
            if(buttons.Length>1)
            {
                RectangleF unique;
                if(UniquePhysicalLabel(buttons,out unique))
                    buttons=new[]{new CcmOcrLine{Text="새캠페인",Bounds=unique}};
            }
            if(buttons.Length!=1)
            {
                var moreLines=lines.Where(x=>CcmMenuOcr.Compact(x.Text)=="더보기").ToArray();
                bool moreOpen=moreLines.Length==1&&HasPossibleMoreDropdown(lines,moreLines[0].Bounds);
                string observed=String.Join(" || ",lines.OrderBy(x=>x.Bounds.Top)
                    .ThenBy(x=>x.Bounds.Left).Take(40).Select(x=>
                    "["+x.Bounds.Left.ToString("0.0")+","+x.Bounds.Top.ToString("0.0")+"]"+
                    CcmMenuOcr.Compact(x.Text)));
                TraceMenuInput("new-campaign-label-not-found",hwnd,
                    "buttonCount="+buttons.Length+" moreOpen="+moreOpen+" ocr="+observed);
                throw new IOException("새 캠페인 버튼의 글자를 확인하지 못했습니다. 게임에서 직접 선택해 주세요. · moreOpen="+
                    moreOpen+" · "+observed);
            }
            if(FamilyState(
                ReadScreen(hwnd))!=Expected(slot))
                throw new IOException("캠페인 화면이 바뀌어 새 캠페인 자동 입력을 중단했습니다.");
            var bounds=buttons[0].Bounds;
            int clickX=(int)(bounds.Left+bounds.Width/2),clickY=(int)(bounds.Top+bounds.Height/2);
            await click(clickX,clickY,false,"새캠페인",bounds);
            for(int attempt=0;attempt<12;attempt++)
            {
                await Task.Delay(600);
                try {lines=await readStable(true);}
                catch(IOException) {continue;} // No input on an unreadable frame.
                if(CcmMenuOcr.IsDifficulty(lines))
                {
                    var result=new CcmContinueNavigationResult {
                        Family=slot,NewCampaignClicked=true,ReachedDifficulty=true,
                        ContinueAvailable=familyResult.ContinueAvailable,
                        RequestedDifficulty=requested,
                        Message="새 캠페인 난이도 선택 화면을 확인했습니다. 난이도와 시작은 직접 선택해 주세요."
                    };
                    if(requested==CcmDifficulty.Unspecified)return result;
                    // Difficulty is a *selection*, not confirmation. Never
                    // click the modal's OK/Start or load a mission here.
                    var difficultyTargets=lines.Where(x=>CcmMenuOcr.IsDifficultyLabel(x.Text,requested)&&
                        x.Bounds.Width>=8&&x.Bounds.Height>=6&&
                        x.Bounds.Left>=0&&x.Bounds.Right<=1280&&
                        x.Bounds.Top>=0&&x.Bounds.Bottom<=720).ToArray();
                    if(difficultyTargets.Length!=1)
                        throw new IOException("선택한 난이도 글자를 한 곳에서 확인하지 못했습니다. 게임에서 직접 선택해 주세요.");
                    var selected=difficultyTargets[0].Bounds;
                    int centerX=(int)(selected.Left+selected.Width/2);
                    int centerY=(int)(selected.Top+selected.Height/2);
                    // OCR is checked again immediately before input. A
                    // changed/login/mission frame cannot receive a click.
                    List<CcmOcrLine> current;
                    try {current=await readStable(true);}
                    catch(IOException){throw new IOException("난이도 화면이 바뀌어 자동 입력을 중단했습니다.");}
                    if(!CcmMenuOcr.IsDifficulty(current)||
                        current.Count(x=>CcmMenuOcr.IsDifficultyLabel(x.Text,requested))!=1)
                        throw new IOException("난이도 화면을 재확인하지 못해 클릭하지 않았습니다.");
                    var confirmed=current.Single(x=>CcmMenuOcr.IsDifficultyLabel(x.Text,requested)).Bounds;
                    var overlap=RectangleF.Intersect(selected,confirmed);
                    float minArea=Math.Min(selected.Width*selected.Height,
                        confirmed.Width*confirmed.Height);
                    // A live resolution/DPI change or a different modal can
                    // move the observed label while preserving its text. In
                    // that case the old normalized click is no longer safe.
                    if(confirmed.Width<8||confirmed.Height<6||
                        confirmed.Left<0||confirmed.Right>1280||
                        confirmed.Top<0||confirmed.Bottom>720||
                        minArea<=0||overlap.Width*overlap.Height<minArea*0.70f||
                        Math.Abs(confirmed.Left+confirmed.Width/2-centerX)>12||
                        Math.Abs(confirmed.Top+confirmed.Height/2-centerY)>12)
                        throw new IOException("난이도 위치나 화면 배율이 바뀌어 클릭을 중단했습니다.");
                    await click(centerX,centerY,true,CcmMenuOcr.DifficultyText(requested),confirmed);
                    bool stillModal=false;
                    bool verifiedSelection=false;
                    int wantedIndex=Array.IndexOf(new[]{CcmDifficulty.Easy,CcmDifficulty.Normal,
                        CcmDifficulty.Hard,CcmDifficulty.Brutal},requested);
                    int consecutive=0;
                    for(int check=0;check<5;check++)
                    {
                        await Task.Delay(350);
                        try {
                            current=await readStable(true);
                            if(CcmMenuOcr.IsDifficulty(current))
                            {
                                stillModal=true;
                                consecutive=AdvanceDifficultyConfirmation(consecutive,wantedIndex,
                                    true,selectedIndicator);
                                if(consecutive>=2){verifiedSelection=true;break;}
                            }
                            else consecutive=AdvanceDifficultyConfirmation(consecutive,wantedIndex,
                                false,-1);
                        }
                        catch(IOException)
                        {
                            // Missing frames break consecutiveness. Never send another click.
                            consecutive=AdvanceDifficultyConfirmation(consecutive,wantedIndex,false,-1);
                        }
                    }
                    if(!stillModal)
                        throw new IOException("난이도 클릭 후 선택창이 유지되는지 확인하지 못했습니다. 임무 시작은 수행하지 않았습니다.");
                    if(!synthetic&&!verifiedSelection)
                        throw new IOException("난이도 입력 후 실제 선택 표시를 두 번 확인하지 못했습니다. 확인/시작은 누르지 않았습니다.");
                    result.DifficultyClicked=true;
                    result.DifficultySelectionVerified=verifiedSelection;
                    result.Message="난이도 "+CcmMenuOcr.DifficultyText(requested)+
                        (verifiedSelection?" 실제 선택 표시를 확인했습니다.":" 모의 입력 및 선택창 유지 확인.")+
                        " 확인/시작은 누르지 않았습니다.";
                    return result;
                }
            }
            throw new IOException("새 캠페인 버튼을 눌렀지만 난이도 화면은 확인하지 못했습니다. 로그인·기존 진행 확인창은 게임에서 직접 진행해 주세요.");
        }

        // PostMessage only acknowledges that Windows accepted a QUEUE item.
        // It does not prove that SC2 handled an input. In particular, a
        // failed button/key UP must never be treated as a successful click
        // or keypress: release is retried without resending DOWN, then the
        // automatic menu sequence fails closed if it stays unconfirmed.
        static bool InputContextValid(Func<bool> inspect)
        {
            try{return inspect==null||inspect();}
            catch(Exception){return false;}
        }
        // A target HWND can remain owned by the same PID while another
        // window covers it or its client origin changes. Pin both the queue
        // target and the foreground/geometry throughout the pair. Even after
        // an uncertain DOWN, attempt UP ONLY to that same pinned HWND to
        // avoid a held button, but fail the whole navigation instead of
        // treating a successful release as an observed game transition.
        internal static void QueuePairedInputForCase20(Func<uint,bool> send,
            uint down,uint up,Action pause,Func<bool> inspect=null)
        {
            if(send==null||down==up)throw new IOException("메뉴 입력 큐 구성이 올바르지 않습니다.");
            if(!InputContextValid(inspect))
                throw new InputNotDispatchedException("입력 전에 게임 창 포커스·가림·위치가 변경됐습니다. 전송하지 않았습니다.");
            bool downAccepted=false;
            Exception downError=null;
            try {downAccepted=send(down);}
            catch(Exception e) {downError=e;}
            // False is a definite refusal. An exception, however, can
            // occur after queue acceptance; release that same pinned
            // target once without repeating DOWN, then fail closed.
            if(!downAccepted&&downError==null)
                throw new IOException("메뉴 입력의 누름 요청을 전송하지 못했습니다.");
            Exception pauseError=null;
            try {if(downError==null&&pause!=null)pause();}
            catch(Exception e) {pauseError=e;}
            bool released=false;
            bool contextChanged=false;
            Exception releaseError=null;
            for(int attempt=0;attempt<3&&!released;attempt++)
            {
                if(!InputContextValid(inspect))contextChanged=true;
                try {released=send(up);}
                catch(Exception e) {releaseError=e;}
                if(!released&&attempt<2)System.Threading.Thread.Sleep(25);
            }
            if(!released)
                throw new IOException("메뉴 입력의 뗌 요청을 확인하지 못했습니다. 추가 자동 입력을 중단합니다.",releaseError);
            if(downError!=null)
                throw new IOException("누름 요청의 결과가 불확실해 뗌만 전송했습니다. 추가 입력을 중단합니다.",downError);
            if(contextChanged||!InputContextValid(inspect))
                throw new IOException("누름·뗌 메시지 사이 게임 창의 포커스·가림·위치가 바뀌었습니다. 큐 전송을 완료했지만 메뉴 이동은 미확정이며 다음 입력을 차단합니다.");
            if(pauseError!=null)
                throw new IOException("메뉴 입력 중 단계 오류가 발생했습니다. 다음 입력을 중단합니다.",pauseError);
        }
        internal static void QueueMouseInputForCase20(Func<uint,bool> send,
            Action pause,Func<bool> inspect=null,bool rightButton=false)
        {QueueMouseInputWithPressWitness(send,pause,inspect,rightButton,null);}
        internal static void QueueMouseInputWithPressWitness(Func<uint,bool> send,
            Action pause,Func<bool> inspect,bool rightButton,Action beforeDown)
        {
            if(!InputContextValid(inspect))
                throw new InputNotDispatchedException("입력 전에 게임 창 포커스·가림·위치가 바뀌어 마우스를 움직이지 않았습니다.");
            if(send==null||!send(0x200))
                throw new IOException("게임 창의 마우스 이동 요청이 수락되지 않아 클릭하지 않았습니다.");
            if(!InputContextValid(inspect))
                throw new InputNotDispatchedException("마우스 이동과 누름 사이 게임 화면이 바뀌어 클릭을 중단했습니다.");
            // The semantic witness runs after hover/move but before DOWN.
            // A rejected witness must not be mistaken for an uncertain DOWN
            // or trigger an UP message to the game.
            if(beforeDown!=null)beforeDown();
            QueuePairedInputForCase20(send,rightButton?0x204u:0x201u,
                rightButton?0x205u:0x202u,pause,inspect);
        }
        // SC2 may consult the physical pointer even when WM_MOUSEMOVE and
        // WM_LBUTTON messages are queued to its pinned HWND. Never emit a
        // global mouse button: temporarily move ONLY the cursor to a target
        // whose pixels, foreground, geometry and process owner were verified.
        // Restore the prior pointer only if the user has not moved it.
        internal static void WithPinnedCursorForCase20(Func<Point> current,
            Func<Point,bool> move,Point target,Func<bool> owner,Action dispatch,
            Func<bool> restoreAllowed=null,Func<Point,bool> restoreOriginalAllowed=null)
        {
            if(current==null||move==null||owner==null||dispatch==null)
                throw new IOException("게임 마우스 위치 검증이 올바르지 않습니다.");
            if(!InputContextValid(owner))
                throw new InputNotDispatchedException("커서를 이동하기 전 게임 포커스·소유권이 바뀌었습니다.");
            Point original=current();
            bool restoreOriginal=restoreOriginalAllowed==null||restoreOriginalAllowed(original);
            bool moved=false;
            Exception dispatchError=null;
            try
            {
                if(!move(target))
                    throw new IOException("게임 클릭 위치에 실제 커서를 놓지 못했습니다.");
                moved=true;
                if(current()!=target||!InputContextValid(owner))
                    throw new InputNotDispatchedException("커서 이동 직후 게임 위치·가림이 바뀌어 입력을 중단했습니다.");
                dispatch();
            }
            catch(Exception error){dispatchError=error;throw;}
            finally
            {
                if(moved)
                {
                    try
                    {
                    Point observed=current();
                    // Never overwrite the person's mouse movement or make an
                    // unexpected second move across a changed desktop.
                    if(observed==target)
                    {
                        // Restoring a pointer that began over another app can
                        // immediately hand foreground back to that app on
                        // systems with mouse-activation-on-hover. Keep the
                        // pointer at the verified game target in that case.
                        if(!restoreOriginal)
                        {
                            // Deliberately leave the pointer inside the game client.
                        }
                        else if(!InputContextValid(restoreAllowed))
                        {
                            if(dispatchError==null)throw new IOException("게임 입력 후 커서 복구 조건이 변경되어 다른 창의 포인터를 움직이지 않았습니다.");
                        }
                        else if(!move(original)&&dispatchError==null)
                            throw new IOException("게임 입력 후 기존 커서 위치로 돌아가지 못했습니다. 추가 입력은 중단합니다.");
                    }
                    }
                    catch(Exception)
                    {
                        // Keep the original uncertain dispatch error; never retry input.
                        if(dispatchError==null)throw;
                    }
                }
            }
        }
        static Func<bool> PinnedInputOwner(IntPtr hwnd,uint owner)
        {
            long started;
            string executable;
            try
            {
                using(var p=Process.GetProcessById((int)owner))
                {
                    if(p.HasExited||p.MainWindowHandle!=hwnd)
                        throw new IOException("게임 입력 대상 창이 변경됐습니다.");
                    started=p.StartTime.ToUniversalTime().Ticks;
                    executable=CcmDirectLaunch.ExecutablePath(p);
                }
            }
            catch(Exception error){throw new IOException("게임 창 PID·시작 시각을 고정하지 못했습니다.",error);}
            return ()=>{
                try
                {
                    uint actual;
                    if(GetWindowThreadProcessId(hwnd,out actual)==0||actual!=owner)
                        return false;
                    using(var p=Process.GetProcessById((int)owner))
                        return !p.HasExited&&p.MainWindowHandle==hwnd&&
                            p.StartTime.ToUniversalTime().Ticks==started&&
                            String.Equals(CcmDirectLaunch.ExecutablePath(p),executable,
                                StringComparison.OrdinalIgnoreCase);
                }
                catch(Exception){return false;}
            };
        }
        // Pure development QA. Only injected return values are consumed: this
        // never calls user32, opens SC2 or operates a game HWND.
        // Isolated loss-of-focus/occlusion/window-movement races, using only
        // injected observations and queue results. No user32 or game handle.
        static void SendClick(IntPtr hwnd,int x,int y)
        {SendClick(hwnd,x,y,null);}
        internal static bool ShouldReacquirePinnedGameForInput(IntPtr hwnd,
            IntPtr foreground,bool userInputIdle)
        {
            return hwnd!=IntPtr.Zero&&foreground!=hwnd&&userInputIdle;
        }
        static void SendClick(IntPtr hwnd,int x,int y,LiveFrameStamp stamp,
            bool rightButton=false,Action beforeDown=null)
        {
            // Multiple OCR passes may take seconds. A second application can
            // take foreground/z-order after the last semantic observation.
            // Reacquire only the pinned SC2 HWND immediately before dispatch;
            // still refuse if any modal or foreign window is above the target.
            if(stamp==null)ActivateGameWindow(hwnd);
            else
            {
                if(ShouldReacquirePinnedGameForInput(hwnd,GetForegroundWindow(),
                    IdleForGameActivation()))
                {
                    TraceMenuInput("input-focus-reacquire",hwnd,
                        "foreground="+GetForegroundWindow().ToInt64()+
                        ";authorizedIdle=true;reason=explicit-launch-one-shot");
                    ActivateGameWindow(hwnd);
                }
                RequirePreDispatchObservation(()=>stamp.Require());
            }
            using(var dpiScope=new PhysicalClientScope())
            {
            Rect rect;
            if(hwnd==IntPtr.Zero||!GetClientRect(hwnd,out rect))
                throw new IOException("게임 창 위치를 확인하지 못해 자동 입력을 중단했습니다.");
            int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
            ClientPoint originBefore,originAfter;
            if(!ForegroundGameClient(hwnd,width,height,out originBefore))
                throw new InputNotDispatchedException("다른 창이 게임 화면을 가리거나 게임 창 위치가 바뀌어 클릭하지 않았습니다.");
            Rectangle viewport=VerifiedViewport(width,height);
            if(viewport.IsEmpty)
                using(var current=CaptureLiveRaw(hwnd,width,height))
                    viewport=current==null?Rectangle.Empty:VerifiedViewport(width,height,current);
            if(stamp!=null)RequirePreDispatchObservation(()=>stamp.RequireViewport(viewport));
            Point click=NormalizedPoint(viewport,x,y);
            int clickX=click.X,clickY=click.Y;
            if(clickX<0||clickY<0||clickX>=width||clickY>=height||
                clickX>32767||clickY>32767)
                throw new IOException("게임 창 좌표가 비정상이라 자동 입력을 중단했습니다.");
            if(stamp!=null)RequirePreDispatchObservation(()=>stamp.Require());
            if(!ForegroundGameClient(hwnd,width,height,out originAfter)||
                originBefore.X!=originAfter.X||originBefore.Y!=originAfter.Y)
                throw new InputNotDispatchedException("입력 직전 게임 화면에 다른 창이 겹쳐 클릭을 중단했습니다.");
            IntPtr point=new IntPtr((clickY<<16)|clickX);
            uint owner=0;
            if(GetWindowThreadProcessId(hwnd,out owner)==0||owner==0)
                throw new IOException("입력 대상 게임 창의 PID를 확인하지 못했습니다.");
            Func<bool> pinnedOwner=PinnedInputOwner(hwnd,owner);
            Func<bool> context=()=>{
                ClientPoint current;
                // Sampled viewport hit-tests cannot prove the exact button
                // pixel is unobscured by a tiny or freshly appearing overlay.
                // Recheck the physical target itself before mouse move, DOWN,
                // UP and after release; any ambiguity fails closed.
                var target=new ClientPoint{
                    X=originBefore.X+clickX,Y=originBefore.Y+clickY};
                IntPtr hit=WindowFromPoint(target);
                return pinnedOwner()&&ForegroundGameClient(hwnd,width,height,out current)&&
                    current.X==originBefore.X&&current.Y==originBefore.Y&&
                    (stamp==null||GetDpiForWindow(hwnd)==stamp.Dpi)&&
                    hit!=IntPtr.Zero&&GetAncestor(hit,2)==hwnd;
            };
            Point cursorTarget=new Point(originBefore.X+clickX,originBefore.Y+clickY);
            Func<Point> cursor=()=>{
                ClientPoint observed;
                if(!GetCursorPos(out observed))
                    throw new IOException("Windows 커서의 실제 위치를 확인하지 못했습니다.");
                return new Point(observed.X,observed.Y);
            };
            Action<string> tracePointerContext=stage=>{
                Point observed=cursor();
                ClientPoint clientNow;
                bool foreground=ForegroundGameClient(hwnd,width,height,out clientNow);
                IntPtr hit=WindowFromPoint(new ClientPoint{
                    X=cursorTarget.X,Y=cursorTarget.Y});
                uint hitPid=0;
                if(hit!=IntPtr.Zero)GetWindowThreadProcessId(hit,out hitPid);
                string hitProcess="unknown";
                try{if(hitPid!=0)using(var process=Process.GetProcessById((int)hitPid))
                    hitProcess=process.ProcessName;}catch(Exception){}
                TraceMenuInput(stage,hwnd,"cursor="+observed.X+","+observed.Y+
                    ";target="+cursorTarget.X+","+cursorTarget.Y+
                    ";cursorMatches="+(observed==cursorTarget)+
                    ";foreground="+foreground+";fgHwnd="+GetForegroundWindow().ToInt64()+
                    ";clientOrigin="+(foreground?clientNow.X+","+clientNow.Y:"unknown")+
                    ";targetHit="+hit.ToInt64()+";targetHitPid="+hitPid+
                    ";targetHitProcess="+hitProcess+
                    ";targetHitRoot="+(hit==IntPtr.Zero?0:GetAncestor(hit,2).ToInt64())+
                    ";pinnedOwner="+pinnedOwner()+
                    ";dpi="+GetDpiForWindow(hwnd)+
                    ";stampDpi="+(stamp==null?0:stamp.Dpi)+
                    ";buttonDown="+PhysicalPointerButtonDown());
            };
            // The physical pointer may be read independently of the window
            // message queue by a game render frame. Do not immediately pull
            // it away while the queued release is still being processed.
            // This bounded settling interval is not proof of game delivery.
            Func<bool> cursorContext=()=>{
                bool pinnedContext=context();
                Point observed=cursor();
                bool pointerHeld=PhysicalPointerButtonDown();
                bool valid=pinnedContext&&observed==cursorTarget&&!pointerHeld;
                if(!valid)
                {
                    TraceMenuInput("mouse-context-invalid",hwnd,
                        "pinnedContext="+pinnedContext+
                        ";observed="+observed.X+","+observed.Y+
                        ";expected="+cursorTarget.X+","+cursorTarget.Y+
                        ";delta="+(observed.X-cursorTarget.X)+","+(observed.Y-cursorTarget.Y)+
                        ";pointerHeld="+pointerHeld);
                    tracePointerContext("mouse-context-recheck");
                }
                return valid;
            };
            TraceMenuInput("mouse-original-pointer",hwnd,
                "restoreWithinGame="+PointBelongsToGameClient(hwnd,cursor(),
                    originBefore,width,height));
            TraceMenuInput("mouse-target",hwnd,"clientTarget="+clickX+","+clickY);
            WithPinnedCursorForCase20(cursor,p=>SetCursorPos(p.X,p.Y),
                cursorTarget,()=>context()&&!PhysicalPointerButtonDown(),()=>{
                    tracePointerContext("mouse-after-cursor-position");
                    QueueMouseInputWithPressWitness(msg=>{
                        if(!pinnedOwner())return false;
                        bool queued=PostMessage(hwnd,msg,
                            msg==(rightButton?0x204u:0x201u)?new IntPtr(rightButton?2:1):IntPtr.Zero,point);
                        TraceMenuInput("mouse-queue",hwnd,"msg="+msg.ToString("X")+";queued="+queued);
                        if(queued&&msg==0x200)Thread.Sleep(120);
                        return queued;
                    },()=>Thread.Sleep(90),cursorContext,rightButton,beforeDown);
                    Thread.Sleep(180);
                    TraceMenuInput("mouse-release-settled",hwnd,"context="+cursorContext());
                    if(!cursorContext())
                        throw new IOException("마우스 뗌 전송 후 창 또는 커서 상태가 바뀌어 추가 입력을 중단했습니다.");
                },()=>context()&&!PhysicalPointerButtonDown(),
                p=>PointBelongsToGameClient(hwnd,p,originBefore,width,height));
            }
        }

        // Bounded wheel input for a positively identified native SC2 save
        // chooser. The caller must first prove that the selected timestamp is
        // below every visible row. Use the pinned HWND and a verified point in
        // the list; never send a global wheel event to whichever app is hovered.
        static void SendMouseWheel(IntPtr hwnd,int x,int y,LiveFrameStamp stamp,int delta)
        {
            if(hwnd==IntPtr.Zero||stamp==null||delta==0||Math.Abs(delta)>480)
                throw new IOException("저장 목록 스크롤 요청이 유효하지 않습니다.");
            if(ShouldReacquirePinnedGameForInput(hwnd,GetForegroundWindow(),
                IdleForGameActivation()))ActivateGameWindow(hwnd);
            stamp.Require();
            using(var dpiScope=new PhysicalClientScope())
            {
                Rect rect;
                if(!GetClientRect(hwnd,out rect))
                    throw new IOException("저장 목록 스크롤 전에 게임 창을 확인하지 못했습니다.");
                int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
                ClientPoint origin;
                if(!ForegroundGameClient(hwnd,width,height,out origin))
                    throw new IOException("게임 화면이 가려져 저장 목록을 스크롤하지 않았습니다.");
                Rectangle viewport=VerifiedViewport(width,height);
                if(viewport.IsEmpty)throw new IOException("저장 목록 스크롤 영역을 확인하지 못했습니다.");
                stamp.RequireViewport(viewport);
                Point client=NormalizedPoint(viewport,x,y);
                if(client.X<0||client.Y<0||client.X>=width||client.Y>=height)
                    throw new IOException("저장 목록 스크롤 좌표가 게임 창 밖입니다.");
                uint owner=0;
                if(GetWindowThreadProcessId(hwnd,out owner)==0||owner==0)
                    throw new IOException("저장 목록 스크롤 대상 PID를 확인하지 못했습니다.");
                Func<bool> pinnedOwner=PinnedInputOwner(hwnd,owner);
                ClientPoint targetClient=new ClientPoint {
                    X=origin.X+client.X,Y=origin.Y+client.Y};
                Func<bool> context=()=>{
                    ClientPoint current;
                    IntPtr hit=WindowFromPoint(targetClient);
                    return pinnedOwner()&&ForegroundGameClient(hwnd,width,height,out current)&&
                        current.X==origin.X&&current.Y==origin.Y&&
                        GetDpiForWindow(hwnd)==stamp.Dpi&&hit!=IntPtr.Zero&&
                        GetAncestor(hit,2)==hwnd;
                };
                Func<Point> cursor=()=>{
                    ClientPoint current;
                    if(!GetCursorPos(out current))
                        throw new IOException("스크롤 전 커서 위치를 확인하지 못했습니다.");
                    return new Point(current.X,current.Y);
                };
                Point target=new Point(targetClient.X,targetClient.Y);
                WithPinnedCursorForCase20(cursor,p=>SetCursorPos(p.X,p.Y),target,
                    ()=>context()&&!PhysicalPointerButtonDown(),()=>{
                        if(!context()||PhysicalPointerButtonDown())
                            throw new IOException("저장 목록 스크롤 직전 게임 화면이 바뀌었습니다.");
                        stamp.Require();
                        IntPtr wParam=new IntPtr(unchecked((int)((uint)(ushort)(short)delta<<16)));
                        IntPtr lParam=new IntPtr(unchecked((int)(((target.Y&0xffff)<<16)|(target.X&0xffff))));
                        if(!PostMessage(hwnd,0x20A,wParam,lParam))
                            throw new IOException("게임 창이 저장 목록 스크롤 요청을 수락하지 않았습니다.");
                        Thread.Sleep(220);
                        if(!context())throw new IOException("저장 목록 스크롤 후 게임 창·포커스가 바뀌었습니다.");
                    },()=>context()&&!PhysicalPointerButtonDown(),
                    p=>PointBelongsToGameClient(hwnd,p,origin,width,height));
                TraceMenuInput("save-chooser-wheel-dispatched",hwnd,
                    "delta="+delta+";client="+client.X+","+client.Y+
                    ";pinnedOwner="+pinnedOwner());
            }
        }

        static void SendF2(IntPtr hwnd)
        {SendF2(hwnd,null);}
        static void SendF2(IntPtr hwnd,LiveFrameStamp stamp)
        {
            // Use window-targeted input, not global keystrokes that might
            // reach password dialogs, another process, or another desktop.
            if(stamp==null)ActivateGameWindow(hwnd);
            else stamp.Require();
            using(var dpiScope=new PhysicalClientScope())
            {
                Rect rect;
                if(hwnd==IntPtr.Zero||!GetClientRect(hwnd,out rect))
                    throw new IOException("캠페인 메뉴 키 입력 전에 게임 창을 확인하지 못했습니다.");
                ClientPoint origin;
                int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
                if(!ForegroundGameClient(hwnd,width,height,out origin))
                    throw new IOException("게임 화면이 다른 창에 가려져 캠페인 선택 키를 전달하지 않았습니다.");
                uint owner=0;
                if(GetWindowThreadProcessId(hwnd,out owner)==0||owner==0)
                    throw new IOException("F2 입력 대상 게임 창의 PID를 확인하지 못했습니다.");
                Func<bool> pinnedOwner=PinnedInputOwner(hwnd,owner);
                Func<bool> context=()=>{
                    ClientPoint current;
                    return pinnedOwner()&&ForegroundGameClient(hwnd,width,height,out current)&&
                        current.X==origin.X&&current.Y==origin.Y&&
                        (stamp==null||GetDpiForWindow(hwnd)==stamp.Dpi);
                };
                if(stamp!=null)stamp.Require();
                QueuePairedInputForCase20(msg=>{
                    if(!pinnedOwner())return false;
                    bool queued=PostMessage(hwnd,msg,new IntPtr(113),
                        msg==0x100?new IntPtr(0x003C0001):
                        new IntPtr(unchecked((int)0xC03C0001)));
                    TraceMenuInput("f2-queue",hwnd,"msg="+msg.ToString("X")+";queued="+queued);
                    return queued;
                },0x100,0x101,()=>Thread.Sleep(80),context);
            }
        }

        static CcmMenuScreen Expected(string slot)
        {
            switch(slot)
            {
                case "wol":return CcmMenuScreen.Wol;
                case "hots":return CcmMenuScreen.Hots;
                case "lotv":return CcmMenuScreen.Lotv;
                case "nco":return CcmMenuScreen.Nco;
                default:throw new InvalidDataException("지원되지 않는 CCM 계열입니다.");
            }
        }

        static string FamilyClick(string slot)
        {
            switch(slot)
            {
                case "wol":return "click:175:318";
                case "hots":return "click:483:318";
                case "lotv":return "click:780:322";
                case "nco":return "click:1105:318";
                default:throw new InvalidDataException("지원되지 않는 CCM 계열입니다.");
            }
        }

        internal static string ObservedContinueAction(List<CcmOcrLine> lines,
            Bitmap image=null)
        {
            if(lines==null)throw new IOException("계속 버튼의 화면 인식이 비어 있습니다.");
            var options=lines.Where(x=>{
                string word=CcmMenuOcr.Compact(x.Text);
                return (word=="계속"||word=="게속")&&
                    x.Bounds.Width>=8&&x.Bounds.Height>=6&&
                    x.Bounds.Left>=0&&x.Bounds.Right<=1280&&
                    x.Bounds.Top>=0&&x.Bounds.Bottom<=720;
            }).ToArray();
            if(options.Length==0)
                throw new IOException("실제 계속 버튼 글자와 위치를 한 곳에서 확인하지 못했습니다.");
            // Windows OCR can emit overlapping Korean readings for *one*
            // rendered button (for example "계속" and "게속"). They are a
            // single target only when the physical rectangles substantially
            // overlap; two separated candidates still fail closed.
            var preferred=options.OrderByDescending(x=>
                CcmMenuOcr.Compact(x.Text)=="계속"?1:0).First();
            var bounds=preferred.Bounds;
            foreach(var alternative in options)
            {
                var overlap=RectangleF.Intersect(bounds,alternative.Bounds);
                float smaller=Math.Min(bounds.Width*bounds.Height,
                    alternative.Bounds.Width*alternative.Bounds.Height);
                if(smaller<=0||overlap.Width*overlap.Height<smaller*0.75f)
                    throw new IOException("서로 다른 위치에 계속 버튼이 인식되어 자동 클릭하지 않습니다.");
            }
            if(image!=null&&!ContinueButtonIsEnabled(image,bounds))
                throw new IOException("계속 버튼의 활성 금색 테두리를 확인하지 못했습니다. 비활성 버튼은 클릭하지 않습니다.");
            return "click:"+(int)(bounds.Left+bounds.Width/2)+
                ":"+(int)(bounds.Top+bounds.Height/2);
        }
        internal static string StableContinueAction(List<CcmOcrLine> first,
            List<CcmOcrLine> second)
        {
            var firstAction=ObservedContinueAction(first).Split(':');
            var secondAction=ObservedContinueAction(second).Split(':');
            int x1=Int32.Parse(firstAction[1]),y1=Int32.Parse(firstAction[2]);
            int x2=Int32.Parse(secondAction[1]),y2=Int32.Parse(secondAction[2]);
            if(Math.Abs(x1-x2)>12||Math.Abs(y1-y2)>12)
                throw new IOException("계속 버튼 위치가 다시 인식할 때 달라져 클릭하지 않았습니다.");
            return "click:"+x2+":"+y2;
        }
        internal static string StableContinueAction(string first,string second)
        {
            return RecheckedContinueAction(first,second);
        }
        internal static string RecheckedContinueAction(string original,string current)
        {
            if(String.IsNullOrWhiteSpace(original)||String.IsNullOrWhiteSpace(current))
                throw new IOException("계속 버튼을 클릭 직전에 재확인하지 못했습니다.");
            var first=original.Split(':');var second=current.Split(':');
            if(first.Length!=3||second.Length!=3||first[0]!="click"||second[0]!="click")
                throw new IOException("계속 버튼의 클릭 좌표가 올바르지 않습니다.");
            int x1=Int32.Parse(first[1]),y1=Int32.Parse(first[2]);
            int x2=Int32.Parse(second[1]),y2=Int32.Parse(second[2]);
            if(Math.Abs(x1-x2)>12||Math.Abs(y1-y2)>12)
                throw new IOException("계속 버튼의 위치가 클릭 직전에 이동했습니다. 입력하지 않았습니다.");
            // Use the most recent observed button center, never the old point.
            return current;
        }
        static string VerifiedContinueClickFromGame(IntPtr hwnd,string expectedSlot,
            LiveFrameStamp stamp)
        {
            string first=null;
            for(int attempt=0;attempt<4;attempt++)
            {
                stamp.Require();
                string action=null;
                using(var picture=CaptureScaled(hwnd,2560,stamp))
                {
                    if(picture==null)
                        throw new ObservationInvalidatedException("계속 버튼의 물리 화면을 읽지 못했습니다.");
                    var lines=ReadResponsiveMenuLines(picture,true);
                    string slot;RectangleF title,button;
                    if(HasBlockingMenuDialog(lines)||IsProgressWarning(lines))
                        throw new IOException("안내창이 열려 있어 계속 버튼을 누르지 않았습니다.");
                    if(CcmMenuOcr.TryCampaignFamilyScreen(lines,out slot,out title,out button))
                    {
                        if(slot!=expectedSlot)
                            throw new IOException("계속 버튼 재확인 중 다른 캠페인으로 바뀌었습니다.");
                        if(ContinueButtonIsEnabled(picture,button))
                            action=ObservedContinueAction(lines,picture);
                    }
                }
                stamp.Require();
                if(first!=null&&action!=null)return RecheckedContinueAction(first,action);
                first=action;
                if(attempt<3)Thread.Sleep(180);
            }
            throw new IOException("요청한 캠페인의 활성 계속 버튼을 연속 두 번 확인하지 못했습니다.");
        }
        internal static bool StartupForegroundWaitRequired(string state)
        {
            return state=="WAIT_FOREGROUND"||state=="WAIT_RESTORE"||
                state=="BLOCKED_GEOMETRY"||
                state!=null&&state.StartsWith("WAIT_ACTIVATION_",StringComparison.Ordinal);
        }
        internal static async Task<CcmContinueNavigationResult> NavigateAsync(
            string gameRoot,string slot,bool pressContinue,
            Action verifyBeforeAction=null,
            bool userAuthorizedActivation=false,CcmSaveRecord selectedSave=null)
        {
            CcmMenuScreen wanted=Expected(slot);
            bool saveLoadRequest=selectedSave!=null;
            IntPtr hwnd=IntPtr.Zero;
            Action<string> send=null;
            Func<CcmMenuScreen> inspect=null;
            const bool synthetic=false;
            CcmMenuScreen actionState=CcmMenuScreen.Unknown;
            CcmGameSession pinned=null;
            LiveFrameStamp actionStamp=null;
            if(send==null||inspect==null)
            {
                // Battle.net may report an SC2 process before the actual
                // game window exists. Do not mistake that startup race for
                // a login failure.
                // The first nonzero HWND may be the startup splash. It
                // actually changes to the game HWND within the same SC2 PID.
                // Only before any input, wait for the positively identified
                // authenticated menu; then pin the exact window for dispatch.
                var startup=Stopwatch.StartNew();
                IntPtr activationRequested=IntPtr.Zero;
                long nextActivationRequest=0;
                CcmMenuScreen ready=CcmMenuScreen.Unknown;
                IntPtr readyWindow=IntPtr.Zero;
                string lastStartupState=null;
                bool startupSaveChooserProbeLogged=false;
                // The first HWND for a pinned SC2 PID can be a short-lived
                // startup/splash window. A focus authorization spent on that
                // HWND must not consume the user's explicit launch consent
                // for the later, real game HWND owned by the SAME pinned PID.
                // Keep the one-shot bound to each distinct HWND; never retry
                // repeatedly against a window that has already refused focus.
                IntPtr authorizedActivationAttemptedWindow=IntPtr.Zero;
                int authorizedActivationAttempts=0;
                long nextAuthorizedActivationRetry=0;
                // The Hangar launch request is already authorized and pinned.
                // Foreground contention is not a terminal failure: continue
                // retrying this same HWND at the bounded cooldown until the
                // user releases physical input and the authenticated menu can
                // be observed. No Start/Load/SSO request is repeated here.
                // Pin the request callback too: a cancelled old request must
                // never resume merely because a new global callback exists.
                Action requireStartupRequest=CcmForegroundPause.CurrentRequest;
                using(var startupWait=new CcmForegroundPause.WaitLease())
                {
                while(true)
                {
                    if(requireStartupRequest!=null)requireStartupRequest();
                    // A classification for a previous HWND/foreground must
                    // never survive an iteration that cannot see that window.
                    ready=CcmMenuScreen.Unknown;
                    readyWindow=IntPtr.Zero;
                    string startupState="WAIT_PROCESS";
                    var observed=CcmDirectLaunch.Observe(gameRoot);
                    if(observed!=null)
                    {
                        if(pinned==null)pinned=observed;
                        else RequireSameGame(pinned,observed);
                        hwnd=GameWindow(gameRoot,pinned);
                        if(hwnd==IntPtr.Zero)startupState="WAIT_GAME_WINDOW";
                    }
                    else
                    {
                        hwnd=IntPtr.Zero;
                        if(pinned!=null)
                            throw new IOException("초기화 중 확인했던 스타2 프로세스가 종료됐습니다. 새 실행 요청이나 입력을 보내지 않았습니다.");
                    }
                    if(hwnd!=IntPtr.Zero)
                    {
                        startupState=IsIconic(hwnd)?"WAIT_RESTORE":
                            GetForegroundWindow()==hwnd?"WAIT_RENDERED_MENU":"WAIT_FOREGROUND";
                        if(hwnd!=activationRequested||startup.ElapsedMilliseconds>=nextActivationRequest)
                        {
                            activationRequested=hwnd;
                            nextActivationRequest=startup.ElapsedMilliseconds+2000;
                            if(hwnd!=authorizedActivationAttemptedWindow)
                            {
                                authorizedActivationAttemptedWindow=IntPtr.Zero;
                                authorizedActivationAttempts=0;
                                nextAuthorizedActivationRetry=0;
                            }
                            // Standard activation is advisory and never
                            // changes another process or global focus policy.
                            // An explicit Hangar launch click authorizes one
                            // initial focus request to this pinned SC2 HWND,
                            // even while that click is still recent. A held
                            // pointer, invalid input sample or ambiguous age
                            // remains a hard block; retries after a failed
                            // authorized attempt return to the normal idle gate.
                            string activationReason=GameActivationBlockReason();
                            bool authorizedAttempt=AuthorizedActivationRetryAllowed(
                                userAuthorizedActivation,authorizedActivationAttemptedWindow,hwnd,
                                authorizedActivationAttempts,startup.ElapsedMilliseconds,
                                nextAuthorizedActivationRetry,activationReason);
                            bool pointerHeld=PhysicalPointerButtonDown();
                            // A Hangar UI Automation invocation does not
                            // necessarily update the OS last-input timestamp.
                            // In that case the reason is IDLE and a plain
                            // SetForegroundWindow can be refused by Windows,
                            // even though this exact HWND was explicitly
                            // authorized by the user's DirectContinue action.
                            // Spend the same one-shot authorization through
                            // the stronger thread-input foreground helper for
                            // either IDLE or RECENT_INPUT. Never do this while
                            // a physical pointer button is held, and never
                            // retry the same HWND after the one authorized try.
                            bool authorizedFocus=authorizedAttempt&&!pointerHeld&&
                                (activationReason=="IDLE"||activationReason=="RECENT_INPUT");
                            if(authorizedFocus)
                            {
                                authorizedActivationAttemptedWindow=hwnd;
                                authorizedActivationAttempts++;
                                nextAuthorizedActivationRetry=startup.ElapsedMilliseconds+2000;
                                TraceMenuInput("startup-authorized-focus",hwnd,
                                    "reason="+activationReason+" attempted="+
                                    authorizedActivationAttemptedWindow.ToInt64()+
                                    ";attempt="+authorizedActivationAttempts+
                                    ";fg="+GetForegroundWindow().ToInt64());
                                if(!TryAuthorizedForegroundWindow(hwnd))
                                    startupState="WAIT_ACTIVATION_AUTHORIZED_FOCUS_FAILED";
                            }
                            else if(ActivationFocusAttemptAllowed(activationReason,
                                authorizedAttempt,pointerHeld))
                            {
                                if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);
                                if(GetForegroundWindow()!=hwnd)SetForegroundWindow(hwnd);
                                else if(!IsIconic(hwnd))
                                {
                                    bool promoted=TryPromoteNormalGameWindow(hwnd);
                                    TraceMenuInput("startup-zorder-promotion",hwnd,
                                        "promoted="+promoted+";activationReason="+activationReason);
                                }
                            }
                            else if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                                startupState="WAIT_ACTIVATION_"+activationReason;
                        }
                        else if(GetForegroundWindow()!=hwnd||IsIconic(hwnd))
                        {
                            string activationReason=GameActivationBlockReason();
                            if(activationReason!="IDLE")startupState="WAIT_ACTIVATION_"+activationReason;
                        }
                        if(GetForegroundWindow()==hwnd&&!IsIconic(hwnd))
                        {
                            startupState="WAIT_RENDERED_MENU";
                            try
                            {
                                var stamp=ObserveCurrentForeground(hwnd);
                                ready=ReadScreen(hwnd,stamp);
                                if(ready==CcmMenuScreen.BattleNetLogin)
                                {
                                    TraceMenuInput("startup-battlenet-login-required",hwnd,
                                        "official-login-surface=verified;inputSent=false;focusRetryDisabled=true");
                                    throw new IOException("스타크래프트 II의 공식 Battle.net 로그인 화면을 확인했습니다. 인증 화면을 보존하고 추가 입력·포커스 재시도 없이 중단했습니다. Battle.net 로그인을 마친 뒤 저장 불러오기를 다시 선택해 주세요.");
                                }
                                if(ready==CcmMenuScreen.Unknown)
                                {
                                    using(var image=CaptureScaled(hwnd,2560,stamp))
                                    {
                                        string chooserDiagnostic;
                                        if(TryReadOpenSaveChooserForFamily(image,slot,
                                            selectedSave,out chooserDiagnostic))
                                        {
                                            ready=wanted;
                                            TraceMenuInput("startup-save-chooser-ready",hwnd,
                                                "family="+slot+";chooser=verified;shaPrefix="+
                                                selectedSave.sha256.Substring(0,12));
                                        }
                                        else if(selectedSave!=null&&!startupSaveChooserProbeLogged)
                                        {
                                            TraceMenuInput("startup-save-chooser-rejected",hwnd,
                                                chooserDiagnostic);
                                            startupSaveChooserProbeLogged=true;
                                        }
                                    }
                                }
                                stamp.Require();
                                if(ready!=CcmMenuScreen.Unknown&&
                                    GameWindow(gameRoot,pinned)==hwnd)
                                {
                                    if(requireStartupRequest!=null)requireStartupRequest();
                                    readyWindow=hwnd;
                                    TraceMenuInput("startup-ready",hwnd,ready.ToString());
                                    break;
                                }
                            }
                            catch(ObservationInvalidatedException){ready=CcmMenuScreen.Unknown;startupState="BLOCKED_GEOMETRY";}
                        }
                    }
                    startupWait.Update(StartupForegroundWaitRequired(startupState));
                    if(startupState!=lastStartupState)
                    {
                        TraceMenuInput("startup-wait",hwnd,startupState);
                        lastStartupState=startupState;
                    }
                    await Task.Delay(500);
                }
                }
                if(hwnd==IntPtr.Zero||readyWindow!=hwnd||ready==CcmMenuScreen.Unknown)
                    throw new IOException("인증된 스타2 게임 세션이 종료되거나 고정 창이 바뀌었습니다. 새 실행 요청을 보내지 않았습니다. 단계="+lastStartupState);
                ObserveCurrentForeground(hwnd).Require();
                if(inspect==null)inspect=()=>{
                    RequireSameGame(pinned,CcmDirectLaunch.Observe(gameRoot));
                    if(GameWindow(gameRoot,pinned)!=hwnd)
                        throw new IOException("캠페인 메뉴를 확인하는 동안 게임 창이 교체됐습니다.");
                    return ReadLiveScreen(gameRoot,pinned,hwnd,slot,selectedSave,
                        userAuthorizedActivation);
                };
                if(send==null)
                    send=action=>{
                        RequireSameGame(pinned,CcmDirectLaunch.Observe(gameRoot));
                        if(GameWindow(gameRoot,pinned)!=hwnd)
                            throw new IOException("게임 창이 교체되어 입력하지 않았습니다.");
                        if(action=="F2"){SendF2(hwnd,actionStamp);return;}
                        if(!action.StartsWith("click:",StringComparison.Ordinal))
                            throw new InvalidOperationException("허용하지 않은 자동 입력입니다.");
                        var parts=action.Split(':');
                        if(parts.Length!=3)
                            throw new InvalidOperationException("자동 입력 좌표가 잘못됐습니다.");
                        SendClick(hwnd,Int32.Parse(parts[1]),Int32.Parse(parts[2]),actionStamp);
                    };
            }
            // In production, inspect() captures the pinned game window and
            // verifies its viewport and current menu. In isolated QA this
            // second observation is supplied by the synthetic state callback.
            var emit=send;
            send=action=>{
                {
                    // Retry only if the observation was invalidated BEFORE
                    // dispatch; a failed or uncertain DOWN/UP never retries.
                    bool dispatchStarted=false;
                    try
                    {
                        string actual=action;
                        actionStamp=!synthetic?ObserveCurrentForeground(hwnd):null;
                        if(!synthetic&&actionState==CcmMenuScreen.Selector&&
                            action!=null&&action.StartsWith("click:",StringComparison.Ordinal))
                        {
                            // Each of these two fresh observations proves the
                            // complete semantic selector, absence of a known
                            // modal and a unique title. A third generic screen
                            // OCR would only add latency and another animation
                            // frame; it cannot strengthen this exact proof.
                            actual=RecheckedSelectorAction(SelectorClickFromGame(hwnd,slot,actionStamp),
                                SelectorClickFromGame(hwnd,slot,actionStamp));
                        }
                        else if(!synthetic&&actionState==CcmMenuScreen.LotvEpisodes&&
                            action!=null&&action.StartsWith("click:",StringComparison.Ordinal))
                            actual=slot=="lotv"?LotvMainStoryClickFromGame(hwnd,actionState,actionStamp):BackClickFromGame(hwnd,actionState,actionStamp);
                        else if(!synthetic&&action=="click:73:152"&&
                            (FamilyState(actionState)==CcmMenuScreen.Wol||
                             FamilyState(actionState)==CcmMenuScreen.Hots||
                             FamilyState(actionState)==CcmMenuScreen.Lotv||
                             FamilyState(actionState)==CcmMenuScreen.Nco))
                            actual=BackClickFromGame(hwnd,actionState,actionStamp);
                        else if(!synthetic&&pressContinue&&actionState==wanted&&action=="click:151:483")
                            actual=VerifiedContinueClickFromGame(hwnd,slot,actionStamp);
                        else
                        {
                            Func<CcmMenuScreen> currentScreen=!synthetic?
                                (Func<CcmMenuScreen>)(()=>{
                                    actionStamp.Require();
                                    var state=ReadScreen(hwnd,actionStamp);
                                    actionStamp.Require();return state;
                                }):inspect;
                            RequireStableActionScreenForCase20(actionState,currentScreen,action,
                                null,!synthetic?(Action)(()=>Thread.Sleep(140)):null);
                            // No unrecognized production click may fall back to
                            // the synthetic reference coordinates.
                            if(!synthetic&&action!="F2")
                                throw new IOException("검증된 입력 대상이 없는 캠페인 조작을 차단했습니다.");
                        }
                        if(verifyBeforeAction!=null)verifyBeforeAction();
                        if(actionStamp!=null)actionStamp.Require();
                        if(!synthetic)TraceMenuInput("dispatch",hwnd,"state="+actionState+";action="+actual);
                        dispatchStarted=true;
                        emit(actual);
                        if(!synthetic)TraceMenuInput("dispatch-returned",hwnd,"transition=UNOBSERVED");
                        return;
                    }
                    catch(ObservationInvalidatedException error)
                    {
                        if(dispatchStarted||synthetic)throw;
                        // Yield to the outer async loop; never spin the UI
                        // thread while the user works in another window.
                        throw new InputNotDispatchedException(error.Message);
                    }
                    finally{actionStamp=null;}
                }
            };

            int f2Sent=0,lastKeyPoll=-1000;
            long missionRequestUtcTicks=0;
            bool selected=false,storySelected=false,backSent=false,episodeBackSent=false;
            int lastClickPoll=-1000;
            CcmMenuScreen previousPoll=CcmMenuScreen.Unknown;
            for(int poll=0;!synthetic||poll<130;poll++)
            {
                if(!synthetic)
                    await WaitForPinnedGameForegroundAndIdleAsync(
                        gameRoot,pinned,hwnd,"campaign-navigation",null,
                        NavigationIdleWaitTimeoutMilliseconds(saveLoadRequest));
                CcmMenuScreen state;
                bool observationInvalidated=false;
                try{state=inspect();}
                catch(ObservationInvalidatedException error)
                {
                    if(synthetic)throw;
                    TraceMenuInput("campaign-navigation-observation-retry",hwnd,
                        error.Message+";request-reused=true;no-input-redispatched=true");
                    state=CcmMenuScreen.Unknown;
                    observationInvalidated=true;
                }
                if(observationInvalidated){await Task.Delay(800);poll--;continue;}
                if(state==CcmMenuScreen.BattleNetLogin)
                    throw new IOException("공식 Battle.net 로그인 화면이 확인되어 자동 메뉴 입력을 보내지 않았습니다. 로그인 후 다시 이어해 주세요.");
                if(!synthetic&&(poll==0||previousPoll!=state))
                    TraceMenuInput("observed-menu",hwnd,"poll="+poll+";state="+state);
                previousPoll=state;
                actionState=state;
                InputNotDispatchedException blockedInput=null;
                try
                {
                if(FamilyState(state)==wanted)
                {
                    if(pressContinue&&state!=wanted)
                        throw new IOException("이 캠페인의 계속 버튼 활성 상태를 확인하지 못했습니다. 게임 화면에서 직접 확인해 주세요.");
                    if(pressContinue)
                    {
                        // Production input follows a uniquely identified
                        // Korean Continue label, not a guessed fixed position.
                        // Fixed reference coordinates remain synthetic-only.
                        string action;
                        action="click:151:483";
                        missionRequestUtcTicks=DateTime.UtcNow.Ticks;
                        send(action);
                    }
                    var reached=new CcmContinueNavigationResult {
                        Family=slot,ReachedContinue=true,
                        ContinueAvailable=state==wanted,
                        ContinueClicked=pressContinue,
                        MissionRequestUtcTicks=pressContinue?missionRequestUtcTicks:0,
                        Message=pressContinue?
                            "확인된 캠페인의 계속 버튼으로 실행 요청을 전달했습니다.":
                            "해당 캠페인의 계속 화면까지 안전하게 이동했습니다."
                    };
                    if(pressContinue&&!synthetic)PinRequestWitness(reached,pinned,hwnd);
                    return reached;
                }

                if(state==CcmMenuScreen.Selector)
                {
                    if(!selected)
                    {
                        send(FamilyClick(slot));
                        selected=true;
                        lastClickPoll=poll;
                    }
                    else if(poll-lastClickPoll>=11)
                        throw new IOException("캠페인 선택 클릭 후 화면 전환을 확인하지 못했습니다. 수동으로 계속해 주세요.");
                }
                else if(state==CcmMenuScreen.LotvEpisodes)
                {
                    // F2 restores the last visited campaign page on a real
                    // SC2 client, including the LotV episode picker. It does
                    // not promise to land on the four-family selector.
                    if(slot=="lotv")
                    {
                        if(!storySelected)
                        {
                            send("click:333:367");
                            storySelected=true;
                            lastClickPoll=poll;
                        }
                        else if(poll-lastClickPoll>=11)
                            throw new IOException("공유 주 이야기 화면으로 이동하지 못했습니다. 수동으로 계속해 주세요.");
                    }
                    else if(!selected&&!episodeBackSent)
                    {
                        // LotV's main story returns first to its three-episode
                        // picker, then to the four-campaign selector. Each
                        // distinct, positively observed level gets one Back.
                        send("click:73:152");episodeBackSent=true;backSent=true;lastClickPoll=poll;
                    }
                    else if(backSent&&poll-lastClickPoll>=15)
                        throw new IOException("기존 공유 선택 화면에서 돌아오지 못해 자동 입력을 중단했습니다.");
                }
                else if(FamilyState(state)==CcmMenuScreen.Wol||FamilyState(state)==CcmMenuScreen.Hots||
                    FamilyState(state)==CcmMenuScreen.Lotv||FamilyState(state)==CcmMenuScreen.Nco)
                {
                    // A remembered family after F2 is legitimate. The
                    // existing one-shot, positively rechecked Back target
                    // is safe here, just as when starting in that family.
                    if(selected)
                        throw new IOException("다른 캠페인 화면이 나타나 자동 입력을 중단했습니다.");
                    if(!backSent)
                    {
                        send("click:73:152");backSent=true;lastClickPoll=poll;
                    }
                    else if(poll-lastClickPoll>=11)
                        throw new IOException("기존 캠페인 화면에서 돌아오지 못해 입력을 중단했습니다.");
                }
                else if(state==CcmMenuScreen.Home&&
                    !selected&&!backSent)
                {
                    if(f2Sent==0)
                    {
                        // The queue accepting F2 is NOT proof SC2 processed
                        // it. Re-sending F2 while still on Home could toggle
                        // or act on a late menu. A single verified request
                        // followed by a bounded observation is fail-closed.
                        send("F2");f2Sent=1;lastKeyPoll=poll;
                    }
                    else if(poll-lastKeyPoll>=11)
                        throw new IOException("F2 입력 후 캠페인 선택 화면 전환을 확인하지 못했습니다. F2를 반복하지 않고 수동 확인을 요청합니다.");
                }
                else if(state==CcmMenuScreen.Unknown&&f2Sent>0&&
                    !selected&&!backSent&&poll-lastKeyPoll>=16)
                    throw new IOException("F2 입력 뒤 로그인·전환 중 화면을 확인할 수 없습니다. 추가 키 입력 없이 중단합니다.");
                else if(state==CcmMenuScreen.Unknown&&selected&&
                    poll-lastClickPoll>=16)
                    throw new IOException("캠페인 화면을 인식하지 못했습니다. 언어·해상도·로그인 상태를 확인해 주세요.");
                else if(state==CcmMenuScreen.Unknown&&backSent&&
                    poll-lastClickPoll>=16)
                    throw new IOException("캠페인 선택 화면으로 돌아오지 못했습니다. 직접 계속해 주세요.");

                }
                catch(InputNotDispatchedException error)
                {blockedInput=error;}
                if(blockedInput!=null)
                {
                    missionRequestUtcTicks=0;
                    if(!synthetic)
                    {
                        TraceMenuInput("campaign-navigation-pre-dispatch-wait",hwnd,
                            blockedInput.Message+";no-down-queued=true;discard-stale-action=true");
                        RequireLaunchSession(gameRoot,pinned,hwnd);
                        await WaitForPinnedGameForegroundAndIdleAsync(
                            gameRoot,pinned,hwnd,"campaign-navigation-pre-dispatch");
                        await Task.Delay(200);poll--;
                    }
                    // Reclassify the family and recompute the semantic target;
                    // no previous coordinate or action is retained.
                    continue;
                }
                await Task.Delay(700);
            }
            throw new IOException("로그인된 캠페인 메뉴를 확인하지 못했습니다. Battle.net 로그인 후 게임 화면에서 직접 이어해 주세요.");
        }
        internal static bool CanRetryNavigationObservation(bool dispatchStarted,bool synthetic,int retry)
        {return !dispatchStarted&&!synthetic&&retry>=0;}
    }

}
