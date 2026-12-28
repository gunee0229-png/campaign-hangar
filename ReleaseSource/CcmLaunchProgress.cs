using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
namespace CampaignHangar
{
    // The captured request remains invalid after cancellation/completion,
    // including callbacks that resume after another request has started.
    internal sealed class CcmLaunchProgress : ThemeForm
    {
        readonly Form host;
        readonly Label phase=new Label(),elapsed=new Label();
        readonly Button cancel=new Button();
        readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer {Interval=200};
        readonly Stopwatch deadline=Stopwatch.StartNew();
        readonly int timeout;
        int phaseTimeout;
        volatile bool cancelled,completed;
        volatile string stage;
        bool paused,waitingForFocus;
        int fileWorkDepth;
        internal Action StateChanged;
        internal Func<bool> ShouldEmbed;
        internal bool Paused {get{return paused;}}
        internal string CampaignTitle;
        internal void BeginEmbedded(){var handle=Handle;pulse.Start();}
        void Changed(){if(StateChanged!=null)StateChanged();}
        internal string Stage {get{return waitingForFocus?"SC2 창으로 돌아오면 자동으로 계속합니다.":stage;}}
        internal bool CancellationRequested {get{return cancelled;}}
        protected override bool ShowWithoutActivation {get{return true;}}
        internal CcmLaunchProgress(Form owner,string campaign,string initialStage,int timeoutMilliseconds=180000)
        {
            CampaignTitle=campaign+" 실행";host=owner;timeout=timeoutMilliseconds;phaseTimeout=timeout;stage=initialStage;
            Text="캠페인 실행 진행 · "+campaign;ShowInTaskbar=false;ControlBox=false;
            StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(570,210);
            FormBorderStyle=FormBorderStyle.FixedDialog;Padding=new Padding(22);
            ClientSize=new Size(640,300);MinimumSize=new Size(560,280);Padding=new Padding(12);
            phase.Text=initialStage;phase.AccessibleName="캠페인 실행 현재 단계";
            cancel.Text="실행 취소";cancel.AccessibleName="진행 중인 캠페인 실행 취소";
            cancel.Click+=delegate {RequestCancel(false);};
            Controls.Add(WorkDialog.CreateProgressCard(phase,elapsed,new ThemeProgressBar(),cancel));
            KeyPreview=true;
            KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Escape){e.Handled=true;e.SuppressKeyPress=true;RequestCancel(false);}};
            pulse.Tick+=delegate {
                if(completed)return;
                bool modal=host!=null&&!host.IsDisposed&&host.OwnedForms.Any(f=>f!=this&&f.Visible&&f.Modal);
                bool wasPaused=paused;
                if(modal&&!paused){paused=true;deadline.Stop();Hide();}
                else if(!modal&&paused){paused=false;deadline.Restart();if(host!=null&&!host.IsDisposed&&host.WindowState!=FormWindowState.Minimized&&(ShouldEmbed==null||!ShouldEmbed()))Show(host);}
                bool focusWait=CcmForegroundPause.Waiting;
                if(waitingForFocus!=focusWait)
                {
                    waitingForFocus=focusWait;
                    phase.Text=Stage;Changed();
                }
                if(paused||waitingForFocus||fileWorkDepth>0)deadline.Stop();else deadline.Start();
                bool embedded=ShouldEmbed!=null&&ShouldEmbed();
                if(embedded&&Visible)Hide();
                if(wasPaused!=paused)Changed();
                elapsed.Text=cancelled?"확인 중인 파일 작업을 안전하게 마친 뒤 닫습니다.":
                    "현재 단계 대기 · "+deadline.Elapsed.ToString(@"mm\:ss");
                if(!paused&&!waitingForFocus&&fileWorkDepth==0&&!cancelled&&deadline.ElapsedMilliseconds>=phaseTimeout)RequestCancel(true);
            };
            Shown+=delegate {
                CcmCampaignLaunchDialog.CenterOnLaunchOwner(this,host);
                pulse.Start();
            };
            FormClosing+=delegate(object sender,FormClosingEventArgs e){
                if(!completed){cancelled=true;if(e.CloseReason!=CloseReason.FormOwnerClosing&&e.CloseReason!=CloseReason.ApplicationExitCall)e.Cancel=true;}
            };
            Disposed+=delegate {if(!completed)cancelled=true;pulse.Dispose();};
        }
        void OnUi(Action action)
        {
            if(IsDisposed)return;
            if(InvokeRequired){if(IsHandleCreated)BeginInvoke(action);}
            else action();
        }
        internal void RequireActive()
        {
            if(cancelled||completed||host!=null&&host.IsDisposed)
                throw new OperationCanceledException("실행 요청이 취소되거나 종료되어 추가 조작을 보내지 않았습니다.");
        }
        sealed class FileWorkLease : IDisposable
        {
            CcmLaunchProgress owner;
            internal FileWorkLease(CcmLaunchProgress value){owner=value;}
            public void Dispose()
            {
                var value=Interlocked.Exchange(ref owner,null);if(value==null)return;
                value.OnUi(()=>{
                    if(value.fileWorkDepth>0)value.fileWorkDepth--;
                    // Start a fresh game-response budget only after all file
                    // leases end. Cancellation/completion is never reversed.
                    if(value.fileWorkDepth==0&&!value.cancelled&&!value.completed)
                        value.deadline.Restart();
                });
            }
        }
        // A large install/hash pass is not a game response timeout. Its own
        // file progress/cancel path remains active; explicit launch Cancel
        // still invalidates this request throughout the lease.
        internal IDisposable SuspendFileWorkTimeout()
        {
            RequireActive();
            if(InvokeRequired)return (IDisposable)Invoke(new Func<IDisposable>(SuspendFileWorkTimeout));
            fileWorkDepth++;deadline.Stop();return new FileWorkLease(this);
        }
        internal void SetStage(string value) {SetStageWithTimeout(value,timeout);}
        internal void SetObservationStage(string value) {SetStageWithTimeout(value,300000);}
        void SetStageWithTimeout(string value,int milliseconds)
        {
            RequireActive();if(stage==value&&phaseTimeout==milliseconds)return;stage=value;
            OnUi(()=>{if(completed||cancelled)return;phase.Text=value;phaseTimeout=milliseconds;deadline.Restart();Changed();});
        }
        internal void RequestCancel(bool timedOut)
        {
            if(completed||cancelled)return;cancelled=true;
            stage=timedOut?"대기 시간을 초과해 자동 실행을 중단하고 있습니다.":"실행 취소를 처리하고 있습니다.";
            OnUi(()=>{phase.Text=stage;cancel.Enabled=false;Changed();});
        }
        internal void Complete()
        {
            completed=true;
            OnUi(()=>{pulse.Stop();Close();Dispose();});
        }
    }
    public sealed partial class Hangar
    {
        CcmLaunchProgress ccmLaunchProgress;
        CcmLaunchProgress BeginCcmLaunchProgress(string name,string phase)
        {
            if(isolated)return null;
            if(InvokeRequired)return (CcmLaunchProgress)Invoke(new Func<CcmLaunchProgress>(()=>BeginCcmLaunchProgress(name,phase)));
            if(ccmLaunchProgress!=null){ccmLaunchProgress.RequireActive();return ccmLaunchProgress;}
            ccmLaunchProgress=new CcmLaunchProgress(this,name,phase);
            CcmForegroundPause.CurrentRequest=ccmLaunchProgress.RequireActive;
            ccmLaunchProgress.StateChanged=UpdateHubWorkState;
            ccmLaunchProgress.ShouldEmbed=CanShowHubWorkScreen;
            if(CanShowHubWorkScreen())ccmLaunchProgress.BeginEmbedded();
            else ccmLaunchProgress.Show(this);
            UpdateHubWorkState();return ccmLaunchProgress;
        }
        void EndCcmLaunchProgress(CcmLaunchProgress request)
        {
            if(request==null)return;
            if(Object.ReferenceEquals(ccmLaunchProgress,request))
            {ccmLaunchProgress=null;CcmForegroundPause.CurrentRequest=null;}
            request.Complete();UpdateHubWorkState();
        }
    }
}
