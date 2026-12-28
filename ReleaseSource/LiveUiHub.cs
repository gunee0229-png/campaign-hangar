using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CampaignHangar
{
    // All WebView calls are made on the originating UI synchronization
    // context. One pass runs at a time; requests arriving during it share
    // one fresh trailing pass, never the already captured old snapshot.
    internal sealed class HubRefreshQueue
    {
        readonly object sync=new object();
        TaskCompletionSource<bool> pending;
        bool running;
        internal Task<bool> Request(Func<Task<bool>> refresh)
        {
            TaskCompletionSource<bool> batch;
            bool start=false;
            lock(sync)
            {
                if(pending==null)pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                batch=pending;
                if(!running){running=true;start=true;}
            }
            if(start)Drain(refresh);
            return batch.Task;
        }
        async void Drain(Func<Task<bool>> refresh)
        {
            while(true)
            {
                TaskCompletionSource<bool> batch;
                lock(sync)
                {
                    batch=pending;
                    pending=null;
                    if(batch==null){running=false;return;}
                }
                try { batch.TrySetResult(await refresh()); }
                catch(Exception error) { batch.TrySetException(error); }
            }
        }
    }
    // A fresh, read-only projection scope, never used for install/apply/delete.
    // Lazy readers are shared only within one render; exceptions remain errors.
    internal sealed class HubProjectionReads
    {
        internal readonly State Applied;
        readonly Lazy<Dictionary<string,string>> links;
        readonly Lazy<VanillaCcmState> vanilla;
        readonly Lazy<ILookup<string,DedicatedInstalled>> dedicated;
        internal HubProjectionReads(State applied,
            Func<Dictionary<string,string>> readLinks, Func<VanillaCcmState> readVanilla,
            Func<DedicatedState> readDedicated)
        {
            Applied=applied;
            links=new Lazy<Dictionary<string,string>>(readLinks);
            vanilla=new Lazy<VanillaCcmState>(readVanilla);
            dedicated=new Lazy<ILookup<string,DedicatedInstalled>>(
                ()=>readDedicated().installed.ToLookup(x=>x.id,StringComparer.Ordinal));
        }
        internal string CatalogueId(string id)
        { return Library.CatalogueIdFromSnapshot(id,links.Value); }
        internal VanillaCcmBranch Branch(string id)
        {
            return vanilla.Value.branches.FirstOrDefault(b=>
                String.Equals(b.campaign,id,StringComparison.OrdinalIgnoreCase));
        }
        internal bool DedicatedInstalled(string id)
        { return dedicated.Value[id].SingleOrDefault()!=null; }
        internal bool ApplyModePending(Campaign item, Func<Campaign,string> resolve)
        {
            if(!CampaignApplyMode.ForCcm(item))return false;
            var branches=vanilla.Value.branches;
            bool raw=branches.Any(b=>b.campaign==item.id&&b.versionKey==item.versionKey);
            if(!raw&&(Applied.active!=item.id||Applied.versionKey!=item.versionKey))return false;
            string actual=Applied.applyMode;
            if(raw)
            {
                var branch=branches.FirstOrDefault(b=>
                    String.Equals(b.campaign,item.id,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(b.versionKey,item.versionKey,StringComparison.OrdinalIgnoreCase));
                actual=branch==null?null:CampaignApplyMode.Valid(branch.applyMode)?branch.applyMode:CampaignApplyMode.Ccm;
            }
            return actual!=resolve(item);
        }
    }
    internal sealed class LiveHubEntry
    {
        public string id { get; set; }
        public string versionKey { get; set; }
        public string name { get; set; }
        public string en { get; set; }
        public string kind { get; set; }
        public string category { get; set; }
        public bool installed { get; set; }
        public bool dedicated { get; set; }
        public bool dedicatedRepair { get; set; }
        public bool dedicatedCleared {get;set;}
        public bool ccmLaunchSupported { get; set; }
        public string author { get; set; }
        public string translator { get; set; }
        public string img { get; set; }
        public string desc { get; set; }
        public string updateState { get; set; }
        public string siteVersion { get; set; }
        public string siteVersionState { get; set; }
        public string installedVersion { get; set; }
        public string activeVersion { get; set; }
        public string activeVersionKey { get; set; }
        public bool activeCampaign { get; set; }
        public bool applyModePending { get; set; }
        public double playSeconds { get; set; }
        public int missions { get; set; }
        public int clears { get; set; }
        public bool bankLinked { get; set; }
        public bool needsReview { get; set; }
        public string lastMission { get; set; }
        public string bankError { get; set; }
        public string[] completedMissions { get; set; }
    }
    internal sealed class HubEmbeddedRect
    {
        public int x { get; set; }
        public int y { get; set; }
        public int width { get; set; }
        public int height { get; set; }
        public int viewWidth { get; set; }
        public int viewHeight { get; set; }
    }
    internal sealed class HubApplyModeDraft
    {
        public string selectionMode { get; set; }
        public string global { get; set; }
        public Dictionary<string,string> slots { get; set; }
        public Dictionary<string,bool> slotCustomized { get; set; }
    }
    internal sealed class HubManageFinalRequest
    {
        public string id { get; set; }
        public string action { get; set; }
        public string versionKey { get; set; }
        public string removalKind { get; set; }
        public string siteId { get; set; }
        public bool mismatchAcknowledged { get; set; }
    }
    internal sealed class HubFreePanelRect
    {
        public int x { get; set; }
        public int y { get; set; }
        public int w { get; set; }
        public int h { get; set; }
        public bool locked { get; set; }
    }
    internal sealed class HubUserLayout
    {
        public string menu { get; set; }
        public string detail { get; set; }
        public int menuSize { get; set; }
        public int heroHeight { get; set; }
        public int detailWidth { get; set; }
        public int listHeight { get; set; }
        public int cols { get; set; }
        public int spacing { get; set; }
        public int cardHeight { get; set; }
        public string[] parts { get; set; }
        public string[] nav { get; set; }
        public string[] hiddenCampaigns { get; set; }
        public string[] actions { get; set; }
        public int? navGap { get; set; }
        public string menuShape { get; set; }
        public string presentation { get; set; }
        public string[] contactOrder { get; set; }
        public Dictionary<string,string> colors { get; set; }
        public Dictionary<string,string> texts { get; set; }
        public string[] hiddenElements { get; set; }
        public bool free { get; set; }
        public Dictionary<string,HubFreePanelRect> panels { get; set; }
        public Dictionary<string,HubQuickSize> quickSizes {get;set;}
    }
    internal sealed class HubQuickSize {public int w {get;set;}public int h {get;set;}}
    internal sealed class HubUserLayoutProfile
    {
        public string preset { get; set; }
        public HubUserLayout layout { get; set; }
        public Dictionary<string,HubUserLayout> named { get; set; }
    }
    internal sealed class HubCustomPreset
    {
        public string id { get; set; }
        public string name { get; set; }
        public string theme { get; set; }
        public HubUserLayout layout { get; set; }
        public bool shared { get; set; }
        public string created { get; set; }
    }
    internal sealed class HubCustomPresetStore
    {
        public int schema { get; set; }
        public List<HubCustomPreset> items { get; set; }
        internal MoveJournalWriter.JournalProof predecessor;
        internal string loadedPath;
    }
    internal sealed class HubCustomPresetExchange
    {
        public string format { get; set; }
        public int version { get; set; }
        public string name { get; set; }
        public string theme { get; set; }
        public HubUserLayout layout { get; set; }
    }
    internal sealed class HubDialogPalette
    {
        public string theme {get;set;}
        public Dictionary<string,string> colors {get;set;}
    }

    public sealed partial class Hangar
    {
        internal string WindowGeometryDirectory {get{return isolated?Path.GetDirectoryName(preferenceFile):
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppChannel.Profile);}}
        readonly Panel homePage = new Panel();
        TableLayoutPanel liveShellLayout;
        int liveNavRow;
        WebView2 hubWeb;
        Label hubFallback;
        Panel hubFallbackPanel;
        Button hubRetry;
        bool hubInitializing, hubReady, hubFailed;
        int hubDataRevision;
        readonly HubRefreshQueue hubRefreshQueue=new HubRefreshQueue();
        string hubProfileRoot, hubFavoritesFile, hubLayoutFile, hubHiddenCampaignsFile, hubPresetLibraryFile, hubPendingArchiveId;
        MoveJournalWriter.JournalProof hubLayoutPredecessor;
        bool hubLayoutObserved;
        MoveJournalWriter.JournalProof hubFavoritesProof,hubHiddenProof;
        bool hubFavoritesObserved,hubHiddenObserved;
        bool hubPendingArchiveReviews, hubRecommendationInFlight;
        Panel hubEmbeddedArchive;
        Form hubArchiveWindow;
        HubEmbeddedRect hubLastArchiveRect;
        bool hubArchiveOpenRequested, hubDistributionActive, hubArchiveRequestedVisible,
            hubArchiveSuspendedByIntro;
        bool hubShuttingDown;
        int hubWorkDepth;
        string hubWorkTitle;
        int hubFlowDepth;
        string hubFlowTitle;
        long hubProgressSequence;
        long hubWorkEpoch;
        long hubProgressStage;
        bool hubProgressActive;
        bool ccmPlayReadinessInFlight;
        WorkProgress hubMeasuredProgress;
        System.Threading.CancellationTokenSource hubWorkCancellation;
        Action hubExternalCancel;
        ThemeForm hubEditorWindow;
        WebView2 hubEditorWeb;
        string hubEditorState;
        bool hubEditorClosing, hubEditorReady;
        void PushHubUpdateNotice(bool force=false)
        {
            if(!hubReady||hubWeb==null||hubWeb.CoreWebView2==null)return;
            hubWeb.ExecuteScriptAsync("window.UiLab.setUpdateNotice("+
                Data.Json.Serialize(new {visible=availableAppUpdate!=null&&
                    (force||declinedAppUpdateVersion!=availableAppUpdate.version),
                    version=availableAppUpdate==null?"":availableAppUpdate.version})+")");
        }

        async void OpenHubEditor()
        {
            // --theme-preview blocks the editor by default. Explicit local
            // theme QA can open the real editor with an isolated WebView2
            // profile and synthetic layout store; no production settings.
            if (hubEditorWindow != null) { hubEditorWindow.Activate(); return; }
            if (!hubReady || hubWeb.CoreWebView2 == null) return;
            ThemeForm window = null;
            try
            {
                hubEditorWindow = new ThemeForm { Text = "커스텀 편집 · " + LiveTheme.Current.Name,
                    ClientSize = new Size(780,780), MinimumSize = new Size(480,560),
                    FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = true,
                    SizeGripStyle = SizeGripStyle.Show, ShowInTaskbar = true };
                window=hubEditorWindow;
                hubEditorWeb = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = GlassTheme.Background };
                var web=hubEditorWeb;
                hubEditorWindow.Controls.Add(hubEditorWeb);
                hubEditorWindow.FormClosing += delegate(object sender,FormClosingEventArgs e) {
                    if (hubEditorClosing || IsDisposed) return;
                    e.Cancel = true;
                    hubWeb.ExecuteScriptAsync("window.HangarFeatures.editorCommand({action:'window-close'})");
                };
                hubEditorWindow.Show(this);
                await web.EnsureCoreWebView2Async(hubWeb.CoreWebView2.Environment);
                if(window.IsDisposed||hubEditorWindow!=window)return;
                var core = web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsStatusBarEnabled = false;
                EmbeddedUi.Map(core,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"assets","ui-hub"));
                core.NavigationStarting += delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
                    if (e.Uri != "https://hangar-live.test/editor.html") e.Cancel = true;
                };
                core.FrameNavigationStarting += delegate(object sender,CoreWebView2NavigationStartingEventArgs e) { e.Cancel=true; };
                core.PermissionRequested += delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) { e.State=CoreWebView2PermissionState.Deny; };
                core.DownloadStarting += delegate(object sender,CoreWebView2DownloadStartingEventArgs e) { e.Cancel=true; e.Handled=true; };
                core.NewWindowRequested += delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
                core.WebMessageReceived += delegate(object sender,CoreWebView2WebMessageReceivedEventArgs e) {
                    if (hubShuttingDown||IsDisposed||window.IsDisposed||hubEditorWindow!=window||
                        !TrustedLocalMessage(e.Source,core.Source,"/editor.html")||
                        hubWeb==null||hubWeb.IsDisposed||hubWeb.CoreWebView2==null||
                        !IsHubDocument(hubWeb.CoreWebView2.Source)) return;
                    try
                    {
                        string raw=ReadLocalCommand(e.TryGetWebMessageAsString,4096);
                        if(raw==null)return;
                        var request = Data.Json.Deserialize<Dictionary<string,object>>(raw);
                        object action;
                        if (request == null || !request.TryGetValue("action",out action)) return;
                        if (Convert.ToString(action) == "ready") {
                            hubEditorReady = true;
                            if (hubEditorState != null) core.PostWebMessageAsJson(hubEditorState);
                            hubWeb.ExecuteScriptAsync("window.HangarFeatures.syncExternalEditor()");
                        }
                        else if (new[]{"close","choice","button","field","range","color","text","all","preset-name"}.Contains(Convert.ToString(action)))
                            hubWeb.ExecuteScriptAsync("window.HangarFeatures.editorCommand(" + Data.Json.Serialize(request) + ")");
                    }
                    catch (Exception error) { System.Diagnostics.Trace.WriteLine("Editor request: "+error.Message); }
                };
                core.Navigate("https://hangar-live.test/editor.html");
            }
            catch (Exception error) {
                if(window==null||window.IsDisposed||hubEditorWindow!=window)return;
                CloseHubEditor();Error(error);
            }
        }
        void CloseHubEditor()
        {
            hubEditorClosing = true;
            try {
                if (hubEditorWindow != null) { hubEditorWindow.Close(); hubEditorWindow.Dispose(); }
                hubEditorWindow = null; hubEditorWeb = null; hubEditorReady = false;
            }
            finally { hubEditorClosing = false; }
        }


        bool CanShowHubWorkScreen()
        {
            return AppChannel.HasThemedUi && LiveTheme.Current != LiveTheme.Classic &&
                hubReady && hubWeb != null && !hubWeb.IsDisposed &&
                hubWeb.CoreWebView2 != null && hubWeb.Visible;
        }

        void BeginHubFlow(string title, Action cancel = null)
        {
            hubFlowDepth++;
            if (hubFlowDepth == 1)
            {
                hubFlowTitle = title;
                hubExternalCancel = cancel;
                hubMeasuredProgress = new WorkProgress("작업 준비 중");
                // One logical operation may contain many ZIP, install and
                // UI-commit stages. Never carry its previous measurements
                // into a new operation.
                hubWorkEpoch++;
                hubProgressActive = true;
            }
            UpdateHubWorkState();
        }

        void FinishHubFlow()
        {
            hubFlowDepth = Math.Max(0, hubFlowDepth - 1);
            if (hubFlowDepth == 0) { hubFlowTitle = null; hubExternalCancel = null; }
            UpdateHubWorkState();
        }

        void ReportHubProgress(WorkProgress value)
        {
            if (value == null) return;
            if (!hubProgressActive && !busy && hubWorkDepth == 0 && hubFlowDepth == 0) return;
            hubMeasuredProgress = value;
            UpdateHubWorkState();
        }

        void UpdateHubWorkState()
        {
            if(ccmLaunchProgress!=null&&ccmLaunchProgress.Paused)CloseHubWorkWindow();
            bool working = busy || hubWorkDepth > 0 || hubFlowDepth > 0 || ccmLaunchProgress!=null;
            if (working && !hubProgressActive)
            {
                hubProgressActive = true;
                hubMeasuredProgress = new WorkProgress("작업 준비 중");
                hubWorkEpoch++;
            }
            if (!working)
            {
                hubProgressActive = false;
                hubMeasuredProgress = null;
                CloseHubWorkWindow();
            }
            // Keep state even while WebView2 is loading, so its first ready
            // frame can be synchronized without replaying stale percentages.
            if (!hubReady || hubWeb == null || hubWeb.IsDisposed || hubWeb.CoreWebView2 == null) return;
            try
            {
                var progress = hubWorkDepth==0&&!busy&&ccmLaunchProgress!=null?new WorkProgress(ccmLaunchProgress.Stage):hubMeasuredProgress;
                var payload = new {
                    sequence = ++hubProgressSequence,
                    workId = hubWorkEpoch,
                    active = working,
                    title = hubFlowTitle ?? hubWorkTitle ?? (ccmLaunchProgress==null?"캠페인 작업 중":ccmLaunchProgress.CampaignTitle),
                    stage = hubWorkCancellation!=null&&hubWorkCancellation.IsCancellationRequested?"중단 요청 접수 · 현재 작업을 안전하게 마무리 중":progress == null ? "작업 준비 중" : progress.stage,
                    completed = progress == null ? 0L : progress.completed,
                    total = progress == null ? 0L : progress.total,
                    bytes = progress != null && progress.bytes,
                    phaseKey = progress == null ? null : progress.phaseKey,
                    detail = progress == null ? null : progress.detail,
                    fullscreen = CanShowHubWorkScreen()&&(ccmLaunchProgress==null||!ccmLaunchProgress.Paused),
                    browse = uiLook != null && uiLook.Value.browseWhileWorking,
                    cancelable = (hubWorkCancellation != null && !hubWorkCancellation.IsCancellationRequested) ||
                        hubExternalCancel != null || (ccmLaunchProgress!=null&&!ccmLaunchProgress.CancellationRequested)
                };
                hubWeb.ExecuteScriptAsync("window.UiLab&&window.UiLab.setWorkProgress("+
                    Data.Json.Serialize(payload)+")");
            }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Hub work UI: " + error.Message); }
        }



        // This runs only from --ui-hub-scroll-check with a temporary,
        // offline storage root. It executes the same WebView2 UI as the
        // deployed archive; no real campaign/game data is opened or written.





        DedicatedClearMarks dedicatedClearMarks;
        async void ToggleDedicatedClear(Campaign item)
        {
            if(busy||hubProgressActive||distributionView.DownloadInProgress)return;
            if(item==null||!(item.kind=="dedicated"||item.kind=="external"||item.slot=="external"))return;
            try {
                dedicatedClearMarks.Toggle(item.id);installedView.Reload(catalogue);await PushLiveHubData();
                status.Text=item.name+(dedicatedClearMarks.Contains(item.id)?" · 클리어 지정":" · 클리어 지정 해제");
            }catch(Exception error){Error(error);}
        }
        void InitializeLiveHub(string profileRoot)
        {
            if (!AppChannel.HasThemedUi) return;
            hubProfileRoot = profileRoot;
            hubFavoritesFile = Path.Combine(profileRoot, "ui-hub-favorites.json");
            hubLayoutFile = Path.Combine(profileRoot, "ui-hub-layouts.json");
            hubLayoutObserved=false;hubLayoutPredecessor=null;
            hubHiddenCampaignsFile = Path.Combine(profileRoot, "ui-hub-hidden-campaigns.json");
            hubFavoritesObserved=hubHiddenObserved=false;hubFavoritesProof=hubHiddenProof=null;
            hubPresetLibraryFile = Path.Combine(profileRoot, "ui-hub-custom-presets.json");
            homePage.BackColor = GlassTheme.Background;
            homePage.Dock = DockStyle.Fill;
            homePage.Margin = Padding.Empty;
            FormClosing += delegate(object sender,FormClosingEventArgs e) {
                if (!isolated && hubEditorWindow != null && !hubEditorClosing) {
                    e.Cancel=true;
                    hubWeb.ExecuteScriptAsync("window.HangarFeatures.editorCommand({action:'close'})");
                }
            };
            FormClosed += delegate {
                CloseHubEditor(); CloseHubWorkWindow();
                if (hubArchiveWindow != null && !hubArchiveWindow.IsDisposed)
                { hubArchiveWindow.Hide(); hubArchiveWindow.Close(); }
            };
            CreateLiveHubBrowser();
            hubFallbackPanel = new Panel { Dock = DockStyle.Fill, BackColor = GlassTheme.Background };
            hubFallback = new Label { Dock = DockStyle.Fill, AutoSize = false,
                ForeColor = GlassTheme.Muted, BackColor = GlassTheme.Background,
                Font = new Font("맑은 고딕", 15, FontStyle.Bold),
                Text = "커캠 격납고 작전실을 연결하고 있습니다...\n\n연결 중에도 상단의 내 캠페인과 설정을 사용할 수 있습니다.",
                TextAlign = ContentAlignment.MiddleCenter };
            var recoveryActions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64,
                WrapContents = false, Padding = new Padding(12, 4, 0, 4) };
            hubRetry = SettingButton("작전실 다시 시도", delegate { RetryLiveHub(); });
            hubRetry.Enabled = false;
            var runtimeHelp = SettingButton("WebView2 설치 안내", delegate {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ArchiveRuntime.DownloadPage) { UseShellExecute = true }); }
                catch (Exception error) { status.Text = "공식 설치 안내 열기 실패 · " + error.Message; }
            });
            recoveryActions.Controls.Add(hubRetry);
            recoveryActions.Controls.Add(runtimeHelp);
            hubFallbackPanel.Controls.Add(hubFallback);
            hubFallbackPanel.Controls.Add(recoveryActions);
            homePage.Controls.Add(hubFallbackPanel);
            hubFallbackPanel.BringToFront();
            hubEmbeddedArchive = new Panel { Visible = false,
                BackColor = GlassTheme.Background, TabStop = false };
            // WebView2's native composition surface cannot reliably be placed
            // above another WebView2 HWND inside the same WinForms parent.
            // Use a borderless owned window precisely clipped to the themed
            // archive mount: the user still sees one integrated archive UI.
            hubArchiveWindow = new Form {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                BackColor = GlassTheme.Background, AutoScaleMode = AutoScaleMode.None,
                TopMost = false
            };
            hubEmbeddedArchive.Dock = DockStyle.Fill;
            hubArchiveWindow.Controls.Add(hubEmbeddedArchive);
            LocationChanged += delegate { PositionHubArchiveWindow(); };
            SizeChanged += delegate { PositionHubArchiveWindow(); };
            // Never dispose this owned window in FormClosing: another handler
            // may still cancel a close (notably while an update is busy).
        }
        void BeginHubShutdown()
        {
            if (hubShuttingDown) return;
            hubShuttingDown = true;
            hubArchiveRequestedVisible = false;
            hubLastArchiveRect = null;
            hubPendingArchiveId = null;
            hubPendingArchiveReviews = false;
            if (hubWeb != null && !hubWeb.IsDisposed)
            {
                try
                {
                    if (hubWeb.CoreWebView2 != null)
                        hubWeb.CoreWebView2.WebMessageReceived -= LiveHubMessage;
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        }
        bool HubArchiveAlive(Control hosted)
        {
            return !hubShuttingDown && !IsDisposed && !Disposing &&
                archiveView != null && !archiveView.IsDisposed && !archiveView.Disposing &&
                distributionView != null && !distributionView.IsDisposed && !distributionView.Disposing &&
                hubWeb != null && !hubWeb.IsDisposed && !hubWeb.Disposing &&
                hubEmbeddedArchive != null && !hubEmbeddedArchive.IsDisposed && !hubEmbeddedArchive.Disposing &&
                hubArchiveWindow != null && !hubArchiveWindow.IsDisposed && !hubArchiveWindow.Disposing &&
                (hosted == null || (!hosted.IsDisposed && !hosted.Disposing));
        }

        void PositionHubArchiveWindow()
        {
            // ArchiveView is a separate owned top-level HWND. Re-showing it
            // during apply-mode selection would cover the mode dialog again.
            // Preserve the existing archive image underneath without changing
            // its requested visibility; catch up on close.
            if(applyModeDialogOpen)return;
            if (!HubArchiveAlive(null) ||
                hubLastArchiveRect == null || hubWeb == null ||
                hubWeb.IsDisposed || homePage.IsDisposed || !homePage.IsHandleCreated) return;
            if (!Visible || !hubReady || hubFailed || hubArchiveSuspendedByIntro || WindowState == FormWindowState.Minimized ||
                LiveTheme.Current == LiveTheme.Classic || currentPage != homePage)
            { hubArchiveWindow.Hide(); return; }
            var rect = hubLastArchiveRect;
            if (rect.viewWidth < 100 || rect.viewHeight < 100) return;
            int x = hubWeb.Left + (int)Math.Round((double)rect.x * hubWeb.ClientSize.Width / rect.viewWidth);
            int y = hubWeb.Top + (int)Math.Round((double)rect.y * hubWeb.ClientSize.Height / rect.viewHeight);
            int w = (int)Math.Round((double)rect.width * hubWeb.ClientSize.Width / rect.viewWidth);
            int h = (int)Math.Round((double)rect.height * hubWeb.ClientSize.Height / rect.viewHeight);
            Rectangle bounds = Rectangle.Intersect(new Rectangle(x,y,w,h),homePage.ClientRectangle);
            if (bounds.Width < 120 || bounds.Height < 100) return;
            hubArchiveWindow.Bounds = new Rectangle(homePage.PointToScreen(bounds.Location),bounds.Size);
            if (hubArchiveRequestedVisible && !hubArchiveWindow.Visible)
                hubArchiveWindow.Show(this);
        }

        // Isolated regression for the real multi-HWND archive input bug.
        // This intentionally uses the same owned archive Form as production,
        // but does not open a website, game, Bank or user profile.

        // The original ArchiveView WebView2 is reparented into a framed
        // region INSIDE the four species' UI, never opened as a native page.
        // Ratios account for Windows DPI independently of WebView2 CSS pixels.
        async void ShowHubEmbeddedArchive(HubEmbeddedRect rect)
        {
            if (!HubArchiveAlive(null) ||
                LiveTheme.Current == LiveTheme.Classic || currentPage != homePage ||
                rect == null || rect.viewWidth < 100 || rect.viewHeight < 100 ||
                rect.width < 120 || rect.height < 120 || rect.width > 30000 ||
                rect.height > 30000) return;
            hubLastArchiveRect = rect;
            // Messages from an earlier animation frame may arrive after the
            // intro has begun. Never re-show the owned website in that period.
            if (!hubReady || hubFailed || hubArchiveSuspendedByIntro) return;
            Control hosted = hubDistributionActive ? (Control)distributionView : archiveView;
            if (!HubArchiveAlive(hosted)) return;
            try
            {
            if (hosted.Parent != hubEmbeddedArchive)
            {
                if (hosted.Parent != null) hosted.Parent.Controls.Remove(hosted);
                hubEmbeddedArchive.Controls.Add(hosted);
                hosted.Dock = DockStyle.Fill;
                if (hosted == archiveView) archiveView.SetEmbeddedInHub(true);
            }
            if (hubDistributionActive && archiveView.Parent == hubEmbeddedArchive)
                archiveView.Hide();
            if (!hubDistributionActive && distributionView.Parent == hubEmbeddedArchive)
                distributionView.Hide();
            hosted.Show();hosted.BringToFront();
            hubArchiveRequestedVisible = true;
            hubEmbeddedArchive.Show();hubEmbeddedArchive.BringToFront();
            PositionHubArchiveWindow();
            if (!HubArchiveAlive(null)) return;
            // Consume a specific campaign destination before a generic home
            // initialization. Otherwise first entry always dispatches home
            // and immediately replaces it with the campaign's deep link.
            if (!hubDistributionActive && !String.IsNullOrWhiteSpace(hubPendingArchiveId))
            {
                string id = hubPendingArchiveId; hubPendingArchiveId = null;
                bool openReviews = hubPendingArchiveReviews;hubPendingArchiveReviews=false;
                var item = FindLiveEntry(id);
                if (item != null)
                {
                    try
                    {
                        var site=ResolveHubSiteCampaign(item);
                        if (site!=null)
                        {
                            hubArchiveOpenRequested=true;
                            await archiveView.OpenCampaignAsync(site,openReviews);
                        }
                        else
                        {
                            archiveView.HomeFromHub();
                            status.Text=item.name+" · 연결된 아카이브 상세 페이지가 없습니다. 설치·관리에서 사이트 캠페인을 연결해 주세요.";
                        }
                    }
                    catch (Exception e)
                    {
                        hubArchiveOpenRequested=false;
                        if (HubArchiveAlive(null)) status.Text = "캠페인 상세 페이지 연결 실패 · " + e.Message;
                        return;
                    }
                }
            }
            if (!hubArchiveOpenRequested && !hubDistributionActive)
            {
                hubArchiveOpenRequested = true;
                try { await archiveView.OpenAsync(); }
                catch (Exception e)
                {
                    hubArchiveOpenRequested=false;
                    if (HubArchiveAlive(null)) status.Text = "아카이브 연결 실패 · " + e.Message;
                }
            }
            }
            catch (ObjectDisposedException)
            {
                // A late WebView2 rectangle is not an instruction to recreate
                // an ArchiveView already disposed during the update handoff.
                if (HubArchiveAlive(null)) status.Text = "아카이브 화면이 종료되어 다시 표시하지 않았습니다.";
            }
        }
        void HideHubEmbeddedArchive()
        {
            hubArchiveRequestedVisible = false;
            if (hubArchiveWindow != null && !hubArchiveWindow.IsDisposed)
                hubArchiveWindow.Hide();
            if (hubEmbeddedArchive != null) hubEmbeddedArchive.Hide();
        }
        // Keep the page transition itself separate from the eventual browser
        // initialization result. The latter must not replay cached geometry.
        async Task OpenHubArchiveSupportAsync(Func<Task> open,Action<HubEmbeddedRect> show)
        {
            bool replacingDistribution=hubDistributionActive;
            hubDistributionActive=false;
            hubPendingArchiveId=null;hubPendingArchiveReviews=false;
            Task pending=open();
            // The current geometry belongs to a visible archive only.
            // A fresh archive entry will provide its own rectangle.
            if(replacingDistribution&&hubArchiveRequestedVisible&&
                !hubArchiveSuspendedByIntro&&hubLastArchiveRect!=null)
                show(hubLastArchiveRect);
            await pending;
        }
        void RefreshRequestedHubArchive()
        {
            if(hubArchiveRequestedVisible&&!hubArchiveSuspendedByIntro&&hubLastArchiveRect!=null)
                ShowHubEmbeddedArchive(hubLastArchiveRect);
        }
        bool RedirectHubNativePage(Panel page)
        {
            // Existing offline WinForms regression fixtures intentionally
            // navigate the original pages; they must remain testable even
            // though real rich-mode users never enter these pages.
            if ((isolated && !online) || !hubReady || hubFailed || IsDisposed || LiveTheme.Current == LiveTheme.Classic ||
                hubWeb == null || hubWeb.IsDisposed ||
                hubWeb.CoreWebView2 == null || page == homePage) return false;
            string section = page == archivePage || page == distributionPage ? "archive" :
                page == installedPage ? "installed" :
                page == settingsPage ? "settings" : null;
            if (section == null) return false;
            try
            {
                if(currentPage!=homePage)
                {
                    // Retain the requested destination while remounting its
                    // themed host; do not push a native page into Back history.
                    bool wasGoingBack=goingBack;goingBack=true;
                    try{ShowPage(homePage);}finally{goingBack=wasGoingBack;}
                }
                hubDistributionActive = page == distributionPage;
                // Existing import/link/repair handlers still run, but they no
                // longer eject the user from the game-styled hub on completion.
                hubWeb.ExecuteScriptAsync("window.UiLab.setView(" +
                    Data.Json.Serialize(section) + ",true)");
                if (section == "archive")
                    RefreshRequestedHubArchive();
                if (page == installedPage) PushLiveHubData();
            }
            catch (Exception e)
            { status.Text = "게임풍 화면 이동 실패 · " + e.Message; }
            return true;
        }
        void RestoreHubArchiveToNative()
        {
            HideHubEmbeddedArchive();
            hubArchiveSuspendedByIntro = false;
            hubDistributionActive = false;
            if (archiveView.Parent != archivePage)
            {
                if (archiveView.Parent != null) archiveView.Parent.Controls.Remove(archiveView);
                archivePage.Controls.Add(archiveView);
                archiveView.Dock = DockStyle.Fill;
            }
            archiveView.SetEmbeddedInHub(false);archiveView.Show();
            if (distributionView.Parent != distributionPage)
            {
                if (distributionView.Parent != null) distributionView.Parent.Controls.Remove(distributionView);
                distributionPage.Controls.Add(distributionView);
                distributionView.Dock = DockStyle.Fill;
            }
            distributionView.Show();
        }

        static int HubBound(int value, int min, int max)
        { return Math.Max(min,Math.Min(max,value)); }
        static bool HubAllowed(string value, params string[] choices)
        { return choices.Contains(value); }
        static string[] HubOrder(string[] source, string[] allowed)
        {
            var unique = new List<string>();
            foreach (string value in source ?? new string[0])
                if (allowed.Contains(value) && !unique.Contains(value)) unique.Add(value);
            foreach (string value in allowed)
                if (!unique.Contains(value)) unique.Add(value);
            return unique.ToArray();
        }
        static Dictionary<string,HubFreePanelRect> CleanHubFreePanels(Dictionary<string,HubFreePanelRect> source)
        {
            var minimum = new Dictionary<string,int[]> {
                {"header",new[]{300,80}}, {"hero",new[]{260,155}},
                {"actions",new[]{245,65}}, {"toolbar",new[]{290,95}},
                {"list",new[]{250,210}}, {"detail",new[]{190,190}}
            };
            foreach (var id in new[]{"detail","wol","hots","lotv","nova","dedicated"})
                minimum["contact-"+id] = new[]{1,1};
            foreach(var id in new[]{"launchButton","installButton","screenshotButton",
                "reviewButton","recommendButton","importZipButton"})
                minimum[id]=new[]{90,40};
            var clean = new Dictionary<string,HubFreePanelRect>();
            foreach (var item in minimum)
            {
                HubFreePanelRect value;
                if (source == null || !source.TryGetValue(item.Key,out value) || value == null) continue;
                int width = HubBound(value.w,1,1000);
                int height = HubBound(value.h,1,1000);
                clean[item.Key] = new HubFreePanelRect {
                    x = HubBound(value.x,0,1000-width),y = HubBound(value.y,0,10000-height),
                    w=width,h=height,locked=value.locked
                };
            }
            return clean;
        }
        static string[] CleanHubActions(string[] source)
        {
            var supplied=(source??new string[0])
                .Select(id=>id=="favoriteButton"?"screenshotButton":id).ToArray();
            var order=HubOrder(supplied,new[] {"launchButton","installButton",
                "screenshotButton","reviewButton","recommendButton",
                "importZipButton"}).ToList();
            // When pre-existing custom layouts contain only five buttons, the
            // newly added review/recommend actions were appended after ZIP.
            // Place just those additions immediately before ZIP; preserve the
            // owner's ordering for every older action.
            bool missing=supplied.All(x=>x!="reviewButton")||
                supplied.All(x=>x!="recommendButton");
            bool oldTail=order.Count>=3&&order[order.Count-3]=="importZipButton"&&
                order[order.Count-2]=="reviewButton"&&order[order.Count-1]=="recommendButton";
            if(missing||oldTail)
            {
                order.Remove("reviewButton");order.Remove("recommendButton");
                int insert=order.IndexOf("importZipButton");
                order.Insert(insert,"reviewButton");
                order.Insert(insert+1,"recommendButton");
            }
            return order.ToArray();
        }
        static HubUserLayout CleanHubLayout(HubUserLayout source)
        {
            source = source ?? new HubUserLayout();
            string menu = HubAllowed(source.menu,"top","bottom","left","right") ? source.menu : "left";
            var nav = HubOrder(source.nav,new[] {"archive","all","wol","hots","lotv","nova","dedicated","settings","custom"}).ToList();
            // Existing saved profiles may have appended 'all' at the end.
            if (nav.IndexOf("all") > nav.IndexOf("wol")) {
                nav.Remove("all"); nav.Insert(nav.IndexOf("wol"),"all");
            }
            // Legacy profiles must also keep Nova directly below Legacy of the Void.
            if (nav.IndexOf("nova") != nav.IndexOf("lotv")+1) {
                nav.Remove("nova"); nav.Insert(nav.IndexOf("lotv")+1,"nova");
            }
            var colors = new Dictionary<string,string>();
            foreach (var key in new[] {"accent","secondary","bg","panel","panelEnd","menu","menuEnd","list","listEnd",
                "detail","detailEnd","text","titleText","mutedText","buttonText","menuIcon","iconColor",
                "borderColor","selectedColor","progressColor"}) {
                string hex;
                if (source.colors != null && source.colors.TryGetValue(key,out hex) &&
                    hex != null && System.Text.RegularExpressions.Regex.IsMatch(hex,"^#[0-9a-fA-F]{6}$"))
                    colors[key] = hex.ToLowerInvariant();
            }
            var texts=new Dictionary<string,string>();
            foreach(var key in new[]{"sectionEyebrow","heroKicker","catalogEyebrow","actionCaption","heroSideCaption"}){
                string text;
                if(source.texts!=null&&source.texts.TryGetValue(key,out text)&&text!=null)
                    texts[key]=text.Substring(0,Math.Min(120,text.Length));
            }
            var quickSizes=new Dictionary<string,HubQuickSize>();
            foreach(var key in new[]{"hero","detail","art","contactArt","contact-detail","contact-wol","contact-hots","contact-lotv","contact-nova","contact-dedicated"}){
                HubQuickSize size;
                if(source.quickSizes!=null&&source.quickSizes.TryGetValue(key,out size)&&size!=null)
                    quickSizes[key]=new HubQuickSize {w=HubBound(size.w,120,1200),h=HubBound(size.h,80,1200)};
            }
            var elements=new[]{"header","hero","actions","toolbar","list","detail","contact-detail","contact-wol",
                "contact-hots","contact-lotv","contact-nova","contact-dedicated","launchButton","installButton",
                "screenshotButton","reviewButton","recommendButton","importZipButton"};
            return new HubUserLayout {
                menu = menu,
                detail = HubAllowed(source.detail,"right","left","hidden") ? source.detail : "right",
                menuSize = HubBound(source.menuSize,(menu=="top"||menu=="bottom")?70:170,340),
                heroHeight = HubBound(source.heroHeight,145,440),
                detailWidth = HubBound(source.detailWidth,200,520),
                listHeight = HubBound(source.listHeight,260,750),
                cols = HubBound(source.cols,1,4),
                spacing = HubBound(source.spacing,5,30),
                cardHeight = HubBound(source.cardHeight,72,150),
                parts = HubOrder(source.parts,new[] {"hero","actions","catalog"}),
                nav = nav.ToArray(),
                hiddenCampaigns = (source.hiddenCampaigns ?? new string[0]).Where(k =>
                    new[] {"all","wol","hots","lotv","nova","dedicated"}.Contains(k))
                    .Distinct(StringComparer.Ordinal).ToArray(),
                actions = CleanHubActions(source.actions),
                navGap = HubBound(source.navGap ?? 5,0,18),
                menuShape = HubAllowed(source.menuShape,"auto","terran","protoss","zerg","nova") ? source.menuShape : "auto",
                presentation = HubAllowed(source.presentation,"base","focus","list","contact") ? source.presentation : "base",
                contactOrder = HubOrder(source.contactOrder,new[] {"detail","wol","hots","lotv","nova","dedicated"}),
                colors = colors,
                texts = texts,
                quickSizes=quickSizes,
                hiddenElements=(source.hiddenElements??new string[0]).Where(elements.Contains).Distinct().ToArray(),
                free = source.free,
                panels = CleanHubFreePanels(source.panels)
            };
        }
        static Dictionary<string,HubUserLayoutProfile> CleanHubProfiles(string raw)
        {
            var source = Data.Json.Deserialize<Dictionary<string,HubUserLayoutProfile>>(raw);
            if (source == null) throw new InvalidDataException("레이아웃 저장값이 비어 있습니다.");
            var clean = new Dictionary<string,HubUserLayoutProfile>();
            foreach (var id in new[] {"terran","protoss","zerg","nova"})
            {
                HubUserLayoutProfile p;
                if (!source.TryGetValue(id,out p) || p == null) continue;
                string preset = HubAllowed(p.preset,"base","wide","focus","compact","list","contact","custom")?p.preset:"custom";
                var named = new Dictionary<string,HubUserLayout>();
                if (p.named != null)
                    foreach (var item in p.named.Take(8))
                        if (!String.IsNullOrWhiteSpace(item.Key) && item.Key.Length <= 30 &&
                            item.Key != "__proto__" && item.Key != "constructor")
                            named[item.Key] = CleanHubLayout(item.Value);
                clean[id] = new HubUserLayoutProfile {
                    preset = preset, layout=CleanHubLayout(p.layout), named=named
                };
            }
            return clean;
        }
        async void SaveHubLayouts(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw) || raw.Length > 32000 || hubLayoutFile == null) return;
            bool ok = false;
            string result = "레이아웃을 저장하지 못했습니다.";
            try
            {
                var clean = CleanHubProfiles(raw);
                Directory.CreateDirectory(Path.GetDirectoryName(hubLayoutFile));
                if(!hubLayoutObserved)ReadHubLayouts();
                hubLayoutPredecessor=Library.PublishProtectedStateBytes(hubLayoutFile,
                    new UTF8Encoding(false).GetBytes(Data.Json.Serialize(clean)),hubLayoutPredecessor);
                hubLayoutObserved=true;
                status.Text = "종족별 사용자 레이아웃 저장 완료";
                result = "이 테마의 사용자 레이아웃을 저장했습니다.";
                ok = true;
            }
            catch (Exception error) {
                status.Text = "레이아웃을 저장하지 못했습니다 · " + error.Message;
                result = status.Text;
            }
            if (hubWeb != null && hubWeb.CoreWebView2 != null)
                try {
                    await hubWeb.ExecuteScriptAsync(
                        "window.HangarFeatures&&window.HangarFeatures.layoutSaved(" +
                        (ok ? "true" : "false") + "," + Data.Json.Serialize(result) + ")");
                } catch { }
        }
        string ReadHubLayouts()
        {
            MoveJournalWriter.JournalProof proof;
            byte[] bytes=Library.ReadProtectedStateBytes(hubLayoutFile,1024*1024,out proof);
            string json=bytes==null?"{}":Data.Json.Serialize(CleanHubProfiles(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')));
            hubLayoutPredecessor=proof;hubLayoutObserved=true;
            return json;
        }
        async Task PushHubLayouts()
        {
            if (hubWeb == null || hubWeb.CoreWebView2 == null) return;
            try
            {
                string json = ReadHubLayouts();
                await hubWeb.ExecuteScriptAsync(
                    "window.HangarFeatures&&window.HangarFeatures.applyHostProfiles(" + json + ")");
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Hub layouts load: " + e.Message); }
        }
        static string HubPresetName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length < 1 || name.Length > 48 || name.Any(char.IsControl))
                throw new InvalidDataException("디자인 이름은 1~48자로 입력해 주세요.");
            return name;
        }
        static string HubPresetTheme(string id)
        {
            if (!HubAllowed(id,"terran","protoss","zerg","nova"))
                throw new InvalidDataException("테란·프로토스·저그·노바 테마만 가져올 수 있습니다.");
            return id;
        }
        static HubCustomPresetExchange ReadHubPresetExchange(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw) || Encoding.UTF8.GetByteCount(raw) > 262144)
                throw new InvalidDataException("커스텀 UI 파일이 비어 있거나 256KB를 초과했습니다.");
            var input=Data.Json.Deserialize<HubCustomPresetExchange>(raw);
            if (input==null || input.format!="campaign-hangar-ui" || input.version!=1 || input.layout==null)
                throw new InvalidDataException("커캠 격납고 UI 공유 파일 형식(v1)이 아닙니다.");
            return new HubCustomPresetExchange {
                format="campaign-hangar-ui",version=1,
                name=HubPresetName(input.name),theme=HubPresetTheme(input.theme),
                layout=CleanHubLayout(input.layout)
            };
        }
        HubCustomPresetStore ReadHubPresetStore()
        {
            MoveJournalWriter.JournalProof proof;
            byte[] bytes=Library.ReadProtectedStateBytes(hubPresetLibraryFile,32L*1024*1024,out proof);
            var store=bytes!=null
                ? Data.Json.Deserialize<HubCustomPresetStore>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'))
                : new HubCustomPresetStore { schema=1,items=new List<HubCustomPreset>() };
            if (store==null || store.schema!=1 || store.items==null || store.items.Count>64)
                throw new InvalidDataException("커스텀 UI 보관함 구조가 올바르지 않습니다.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in store.items)
            {
                Guid id;
                if(item==null || !Guid.TryParse(item.id,out id) || !seen.Add(item.id) ||
                    item.layout==null || item.created==null || item.created.Length>80)
                    throw new InvalidDataException("커스텀 UI 보관함 항목이 손상됐습니다.");
                item.name=HubPresetName(item.name);
                item.theme=HubPresetTheme(item.theme);
                item.layout=CleanHubLayout(item.layout);
            }
            store.predecessor=proof;store.loadedPath=hubPresetLibraryFile;
            return store;
        }
        void SaveHubPresetStore(HubCustomPresetStore store)
        {
            if(store.items.Count>64)throw new InvalidOperationException("디자인은 최대 64개까지 보관할 수 있습니다.");
            if(!String.Equals(store.loadedPath,hubPresetLibraryFile,StringComparison.OrdinalIgnoreCase))
                throw new IOException("커스텀 UI 보관함을 다시 불러와 주세요.");
            Directory.CreateDirectory(Path.GetDirectoryName(hubPresetLibraryFile));
            store.predecessor=Library.PublishProtectedStateBytes(hubPresetLibraryFile,
                new UTF8Encoding(false).GetBytes(Data.Json.Serialize(store)),store.predecessor);
        }
        async Task PushHubPresetLibrary()
        {
            if(hubWeb==null || hubWeb.IsDisposed || hubWeb.CoreWebView2==null)return;
            try {
                var items=ReadHubPresetStore().items;
                await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.setPresetLibrary("+
                    Data.Json.Serialize(items)+")");
            }
            catch(Exception error){status.Text="커스텀 UI 보관함 읽기 실패 · "+error.Message;}
        }
        async Task HubPresetFeedback(string message)
        {
            status.Text=message;
            if(hubWeb==null || hubWeb.IsDisposed || hubWeb.CoreWebView2==null)return;
            try{await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.presetFeedback("+
                Data.Json.Serialize(message)+")");}
            catch(Exception error){System.Diagnostics.Trace.WriteLine("Preset feedback: "+error.Message);}
        }
        void ObserveHubTask(Task task,string operation)
        {
            if(task==null)return;
            task.ContinueWith(delegate(Task completed) {
                if(completed.Exception!=null)
                    System.Diagnostics.Trace.WriteLine(operation+": "+completed.Exception.GetBaseException().Message);
            },TaskContinuationOptions.OnlyOnFaulted);
        }
        IWin32Window HubPresetDialogOwner()
        {
            return hubEditorWindow!=null&&!hubEditorWindow.IsDisposed?(IWin32Window)hubEditorWindow:this;
        }
        async Task SaveHubCustomPreset(string raw)
        {
            try
            {
                var candidate=ReadHubPresetExchange(raw);
                var store=ReadHubPresetStore();
                if(store.items.Count>=64)throw new InvalidOperationException("보관함이 가득 찼습니다. 사용하지 않는 디자인을 삭제해 주세요.");
                var item=new HubCustomPreset { id=Guid.NewGuid().ToString("N"),
                    name=candidate.name,theme=candidate.theme,layout=candidate.layout,
                    created=DateTimeOffset.UtcNow.ToString("o"),shared=false };
                store.items.Insert(0,item);
                SaveHubPresetStore(store);
                await PushHubPresetLibrary();
                await HubPresetFeedback("디자인 ‘"+item.name+"’을 보관함에 저장했습니다.");
            }
            catch(Exception error){ObserveHubTask(HubPresetFeedback("디자인 저장 실패 · "+error.Message),"Preset save feedback");}
        }
        static string HubPresetFileName(string name)
        {
            var invalid=Path.GetInvalidFileNameChars();
            string cleaned=new string(name.Where(c=>!invalid.Contains(c)&&!char.IsControl(c)).ToArray()).Trim();
            if(cleaned.Length>48)cleaned=cleaned.Substring(0,48);
            return String.IsNullOrWhiteSpace(cleaned)?"CampaignHangar-UI":cleaned;
        }
        static void WriteHubPresetShare(string path, HubCustomPresetExchange candidate)
        {
            if(String.IsNullOrWhiteSpace(path)||candidate==null)
                throw new InvalidDataException("내보낼 파일과 디자인을 확인할 수 없습니다.");
            var validated=ReadHubPresetExchange(Data.Json.Serialize(candidate));
            File.WriteAllText(path,Data.Json.Serialize(validated),new UTF8Encoding(false));
        }
        async Task ExportHubCustomPreset(string raw)
        {
            try
            {
                var candidate=ReadHubPresetExchange(raw);
                using(var dialog=new SaveFileDialog {
                    Title="커스텀 UI 내보내기",Filter="커캠 격납고 UI (*.chui.json)|*.chui.json|JSON 파일 (*.json)|*.json",
                    FileName=HubPresetFileName(candidate.name)+".chui.json",AddExtension=true,OverwritePrompt=true
                })
                {
                    if(dialog.ShowDialog(HubPresetDialogOwner())!=DialogResult.OK)return;
                    WriteHubPresetShare(dialog.FileName,candidate);
                }
                await HubPresetFeedback("커스텀 UI 공유 파일을 내보냈습니다.");
            }
            catch(Exception error){ObserveHubTask(HubPresetFeedback("UI 내보내기 실패 · "+error.Message),"Preset export feedback");}
        }
        async Task ImportHubCustomPreset()
        {
            try
            {
                string path;
                using(var dialog=new OpenFileDialog {
                    Title="공유받은 커스텀 UI 불러오기",
                    Filter="커캠 격납고 UI (*.chui.json)|*.chui.json|JSON 파일 (*.json)|*.json",
                    CheckFileExists=true,Multiselect=false
                })
                {
                    if(dialog.ShowDialog(HubPresetDialogOwner())!=DialogResult.OK)return;
                    path=dialog.FileName;
                }
                await ImportHubCustomPresetFile(path);
            }
            catch(Exception error){ObserveHubTask(HubPresetFeedback("UI 불러오기 실패 · "+error.Message),"Preset import feedback");}
        }
        async Task<HubCustomPreset> ImportHubCustomPresetFile(string path)
        {
            var file=new FileInfo(path);
            if(file.Length>262144 || file.Length==0)
                throw new InvalidDataException("커스텀 UI 파일은 256KB 이하여야 합니다.");
            var candidate=ReadHubPresetExchange(File.ReadAllText(file.FullName,Encoding.UTF8));
            var store=ReadHubPresetStore();
            if(store.items.Count>=64)throw new InvalidOperationException("보관함이 가득 찼습니다.");
            var item=new HubCustomPreset {id=Guid.NewGuid().ToString("N"),
                name=candidate.name,theme=candidate.theme,layout=candidate.layout,
                created=DateTimeOffset.UtcNow.ToString("o"),shared=true};
            store.items.Insert(0,item);
            SaveHubPresetStore(store);
            // A shared file is data only: the sanitized layout has no OS path,
            // executable, campaign ID, account, or personal play-record fields.
            await PushHubPresetLibrary();
            if(hubWeb!=null&&!hubWeb.IsDisposed&&hubWeb.CoreWebView2!=null)
            {
                var applied=Data.Json.DeserializeObject(await hubWeb.ExecuteScriptAsync(
                    "window.HangarFeatures&&window.HangarFeatures.applyImportedPreset("+
                    Data.Json.Serialize(item)+")"));
                if(!(applied is bool) || !(bool)applied)
                    throw new InvalidOperationException("공유 디자인을 보관했지만 화면에 적용하지 못했습니다.");
            }
            await HubPresetFeedback("공유 디자인 ‘"+item.name+"’을 보관하고 현재 화면에 적용했습니다.");
            return item;
        }
        async Task ExportStoredHubPreset(string id)
        {
            try
            {
                var entry=ReadHubPresetStore().items.SingleOrDefault(x=>x.id==id);
                if(entry==null)throw new InvalidDataException("내보낼 디자인을 찾지 못했습니다.");
                await ExportHubCustomPreset(Data.Json.Serialize(new HubCustomPresetExchange {
                    format="campaign-hangar-ui",version=1,name=entry.name,theme=entry.theme,layout=entry.layout
                }));
            }
            catch(Exception error){ObserveHubTask(HubPresetFeedback("보관 디자인 내보내기 실패 · "+error.Message),"Stored preset export feedback");}
        }
        async Task DeleteStoredHubPreset(string id)
        {
            try
            {
                var store=ReadHubPresetStore();
                var item=store.items.SingleOrDefault(x=>x.id==id);
                if(item==null)throw new InvalidDataException("보관 디자인을 찾지 못했습니다.");
                if(!AppDialog.Confirm(HubPresetDialogOwner(),
                    "‘"+item.name+"’을 보관함에서 삭제하시겠습니까?\n현재 화면에 적용한 디자인은 유지됩니다.",
                    "커스텀 UI 보관함","보관함에서 삭제","취소"))return;
                store.items.Remove(item);
                SaveHubPresetStore(store);
                await PushHubPresetLibrary();
                await HubPresetFeedback("보관함에서 ‘"+item.name+"’을 삭제했습니다.");
            }
            catch(Exception error){ObserveHubTask(HubPresetFeedback("보관 디자인 삭제 실패 · "+error.Message),"Stored preset delete feedback");}
        }
        // Notification mutations need their own small projection. Replaying
        // host settings just to update the bell can disturb an unsaved draft.
        // The full snapshot still restores the count after document navigation.
        async void PushHubNotificationCount()
        {
            try
            {
                if (!hubReady || IsDisposed || Disposing || hubWeb == null ||
                    hubWeb.IsDisposed || hubWeb.CoreWebView2 == null) return;
                int count = notificationFeed == null ? 0 : notificationFeed.UnreadCount;
                await hubWeb.ExecuteScriptAsync("window.UiLab&&window.UiLab.showNotificationCount("+
                    count.ToString(System.Globalization.CultureInfo.InvariantCulture)+");");
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Hub notification count: "+e.Message); }
        }
        async Task PushHubHostSettings()
        {
            if (hubWeb == null || hubWeb.CoreWebView2 == null) return;
            try
            {
                var modes=applyModeStore.Load();
                Func<string,string> storedSlot=slot=>{
                    string mode;
                    return modes.slots.TryGetValue(slot,out mode)?mode:modes.global;
                };
                var data = new {
                    game = game.Text,storage=storagePath.Text,downloads=downloadPath.Text,
                    recoveryRequired=library.HasAnyTransitionRecovery,
                    bank=File.Exists(Path.Combine(hubProfileRoot,"bank-folder-selection.json"))
                        ? Data.Read<string>(Path.Combine(hubProfileRoot,"bank-folder-selection.json")) : Convert.ToString(bankFolders.SelectedItem),
                    confirm=applyConfirmation.Checked,autoApply=autoApplyAfterInstall.Checked,
                    autoLaunch=autoLaunchAfterInstall.Checked,
                    autoRemove=autoRemovePreviousVersions.Checked,
                    autoDeleteZip=autoDeleteDownloadedZip.Checked,
                    applyMode=modes.global,
                    applyModeLabel=CampaignApplyMode.Name(modes.global),
                    selectionMode=modes.selectionMode,
                    slotModes=new {
                        // The draft UI expects stable mode IDs, not localized
                        // display labels. Sending labels made pre-existing
                        // custom family Bank choices appear as the fallback
                        // and could overwrite them on an unrelated Save.
                        wol=storedSlot("wol"),
                        hots=storedSlot("hots"),
                        lotv=storedSlot("lotv"),
                        nco=storedSlot("nco")
                    },
                    slotCustomized=new {
                        wol=modes.slots.ContainsKey("wol"),
                        hots=modes.slots.ContainsKey("hots"),
                        lotv=modes.slots.ContainsKey("lotv"),
                        nco=modes.slots.ContainsKey("nco")
                    },
                    unreadNotifications=notificationFeed == null ? 0 : notificationFeed.UnreadCount
                };
                await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.showHostSettings(" +
                    Data.Json.Serialize(data) + ");window.UiLab&&window.UiLab.showNotificationCount(" +
                    data.unreadNotifications + ");");
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Hub native settings read: " + e.Message); }
        }
        async Task<string> GetPendingHubModeDraftJson()
        {
            if(hubWeb==null||hubWeb.CoreWebView2==null)return null;
            return Data.Json.Deserialize<string>(await hubWeb.ExecuteScriptAsync(
                "window.HangarFeatures&&JSON.stringify(window.HangarFeatures.getPendingModeDraft())"));
        }
        async Task<bool> SaveHubApplyModeDraft(string json,bool continueNavigation)
        {
            bool committed=false;
            Exception saveError=null;
            try
            {
                if(busy||hubProgressActive||distributionView.DownloadInProgress||applyModeDialogOpen)
                    throw new InvalidOperationException("작업 중에는 모드 적용 방식을 저장할 수 없습니다.");
                var draft=Data.Json.Deserialize<HubApplyModeDraft>(json);
                if(draft==null||draft.selectionMode!="all"&&draft.selectionMode!="custom"||
                    !CampaignApplyMode.Valid(draft.global)||draft.slots==null||draft.slotCustomized==null)
                    throw new InvalidDataException("모드 적용 방식 임시 설정을 읽을 수 없습니다.");
                applyModeStore.SetConfiguration(draft.selectionMode,draft.global,draft.slots,draft.slotCustomized);
                committed=true;
                applyModeCurrentLabel.Text="모드 적용 방식 저장 완료 · "+
                    (draft.selectionMode=="all"?"모든 캠페인 변경":"캠페인별 커스텀 변경")+
                    " · 다음 캠페인 적용부터 사용합니다.";
                status.Text="모드 적용 방식을 저장했습니다. 현재 실행 중인 모드와 게임 파일·Bank는 변경하지 않았습니다.";
                installedView.Reload(catalogue);
                if(hubReady&&hubWeb!=null&&hubWeb.CoreWebView2!=null)await PushLiveHubData();
                else await PushHubHostSettings();
                if(hubWeb!=null&&hubWeb.CoreWebView2!=null)
                    await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.modeSaveComplete(true,'모드 적용 방식 저장 완료 · 다음 캠페인 적용부터 사용합니다.');");
                if(continueNavigation&&hubWeb!=null&&hubWeb.CoreWebView2!=null)
                    await hubWeb.ExecuteScriptAsync("window.UiLab&&window.UiLab.continuePendingNavigation();");
                return true;
            }
            catch(Exception error){saveError=error;}
            // C# 5 / .NET Framework build: async UI recovery must occur
            // outside the catch block. It is safe to await after capture.
            if(committed)
            {
                // The durable preference already changed. A later UI
                // refresh error is not a failed save; never tell the user
                // the previous settings were retained or leave a false
                // "unsaved" warning when the WebView is still responsive.
                status.Text="모드 적용 방식은 저장됐습니다. 화면 갱신 중 문제가 발생해 다시 동기화합니다. "+
                    saveError.Message;
                if(hubWeb!=null&&hubWeb.CoreWebView2!=null)
                {
                    try
                    {
                        await PushHubHostSettings();
                        await hubWeb.ExecuteScriptAsync(
                            "window.HangarFeatures&&window.HangarFeatures.modeSaveComplete(true,"+
                            Data.Json.Serialize("모드 적용 방식은 저장됐습니다. 화면 갱신을 다시 시도했습니다.")+");");
                        if(continueNavigation)
                            await hubWeb.ExecuteScriptAsync(
                                "window.UiLab&&window.UiLab.continuePendingNavigation();");
                    }
                    catch(Exception updateError)
                    {
                        status.Text="모드 적용 방식 저장 완료 · 화면 동기화 실패. 설정 화면을 다시 열어 확인하세요. "+
                            updateError.Message;
                        System.Diagnostics.Trace.WriteLine("Post-commit mode UI sync: "+updateError);
                    }
                }
                return true;
            }
            status.Text="모드 적용 방식 저장 실패 · 기존 설정을 유지합니다. "+saveError.Message;
            if(hubWeb!=null&&hubWeb.CoreWebView2!=null)
            {
                try
                {
                    await hubWeb.ExecuteScriptAsync(
                        "window.HangarFeatures&&window.HangarFeatures.modeSaveComplete(false,"+
                        Data.Json.Serialize("저장하지 못했습니다. 기존 설정을 유지합니다. "+saveError.Message)+");");
                }
                catch(Exception notificationError)
                {
                    System.Diagnostics.Trace.WriteLine("Uncommitted mode UI feedback: "+notificationError);
                }
            }
            return false;
        }
        async Task ConfirmHubModeNavigation()
        {
            if(hubWeb==null||hubWeb.CoreWebView2==null)return;
            if(!AppDialog.Confirm(this,"모드 적용 방식이 아직 저장되지 않았습니다.\n\n모드 적용 방식을 저장하겠습니까?",
                "모드 적용 방식","예","아니오"))
            {
                await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.discardModeDraft();window.UiLab&&window.UiLab.continuePendingNavigation();");
                status.Text="저장하지 않은 모드 적용 방식 변경을 취소하고 화면을 이동했습니다.";
                return;
            }
            string json=await GetPendingHubModeDraftJson();
            if(String.IsNullOrWhiteSpace(json)||json=="null")
            {
                // "Yes" means save before leaving. A missing draft is a
                // failed save, never permission to discard and navigate.
                await hubWeb.ExecuteScriptAsync(
                    "window.HangarFeatures&&window.HangarFeatures.modeSaveComplete(false,'임시 설정을 읽지 못했습니다. 화면을 이동하지 않았습니다.');");
                return;
            }
            await SaveHubApplyModeDraft(json,true);
        }
        async Task StageHubGlobalApplyMode(string mode)
        {
            if(!CampaignApplyMode.Valid(mode)||busy||hubProgressActive||
                distributionView.DownloadInProgress||applyModeDialogOpen)return;
            if(mode==CampaignApplyMode.CcmFull&&applyModeStore.Global!=CampaignApplyMode.CcmFull)
            {
                if(!AppDialog.Confirm(this,
                    "이후 사용자가 적용하거나 다시 적용하는 캠페인은 CCM 방식으로 처리합니다. 기존 캠페인을 한꺼번에 재적용하지 않습니다.\n\n"+
                    "전체 CCM 방식을 적용 중일 때는 개별 모드 적용 방식을 변경할 수 없습니다.\n\n"+
                    "이 변경은 설정 화면의 저장 버튼을 누른 뒤 저장되며 다음 캠페인 적용부터 사용됩니다. 현재 게임 파일과 Bank는 수정하지 않습니다.",
                    "기본 적용 방식을 CCM으로 변경","적용","취소"))return;
            }
            if(hubWeb!=null&&hubWeb.CoreWebView2!=null)
                await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.setPendingGlobalMode("+
                    Data.Json.Serialize(mode)+");");
        }
        async Task ConfigurePendingCampaignSlotMode(string slot,string label,string selected)
        {
            if(busy||hubProgressActive||distributionView.DownloadInProgress||applyModeDialogOpen||
                !new[]{"wol","hots","lotv","nco"}.Contains(slot)||!CampaignApplyMode.Valid(selected))return;
            string currentJson=await GetPendingHubModeDraftJson();
            var currentDraft=String.IsNullOrWhiteSpace(currentJson)?null:Data.Json.Deserialize<HubApplyModeDraft>(currentJson);
            if(currentDraft==null||currentDraft.selectionMode!="custom")return;
            string stagedMode=null;
            try
            {
                using(var dialog=new CampaignFamilyApplyModeDialog(label+" · 커스텀 적용 방식",selected))
                {
                    if(await ShowApplyModeInsideHangar(dialog)!=DialogResult.OK)return;
                    if(dialog.SelectedMode==CampaignApplyMode.CcmFull&&selected!=CampaignApplyMode.CcmFull)
                    {
                        if(!AppDialog.Confirm(this,
                            "기존에 지정한 해당 계열의 개별 적용 방식보다 CCM 방식이 우선 적용됩니다.\n\n"+
                            "선택한 계열의 모든 캠페인은 CCM 방식으로 적용되며, 이 계열이 CCM 방식인 동안에는 개별 캠페인의 적용 방식을 변경할 수 없습니다.\n\n"+
                            "다른 계열과 전체 기본 적용 방식은 변경되지 않습니다. 이 선택은 설정 화면의 저장 버튼을 누른 뒤 저장되며 다음 캠페인 적용부터 사용됩니다. 현재 게임 파일과 Bank는 수정하지 않습니다.",
                            label+" · 완전 CCM 방식 적용","적용","취소"))return;
                    }
                    await hubWeb.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.setPendingSlotMode("+
                        Data.Json.Serialize(slot)+","+Data.Json.Serialize(dialog.SelectedMode)+");");
                    stagedMode=dialog.SelectedMode;
                }
                status.Text=label+" · "+CampaignApplyMode.Name(stagedMode)+
                    " 임시 선택 완료 · 설정 화면 오른쪽 위 저장 버튼을 눌러 반영하세요.";
            }
            catch(Exception error){Error(error);}
        }
        async void ActivateHubSetting(string action)
        {
            // Dispatch the real controller method, never search for a native
            // button by localized text or depend on an invisible native page.
            if (busy || hubProgressActive || distributionView.DownloadInProgress)
            {
                status.Text = "작업이 진행 중입니다. 작업 완료 후 설정을 변경해 주세요.";
                return;
            }
            try
            {
                await SyncHubDialogPalette();
                if(busy||hubProgressActive||distributionView.DownloadInProgress||
                    hubShuttingDown||IsDisposed||Disposing)return;
                switch (action)
                {
                    case "game": await PickGame(); break;
                    case "storage": await ChangeStorage(); break;
                    case "downloads": ChangeDownloads(); break;
                    case "apply-mode": ConfigureApplyMode(null); break;
                    case "slot-mode-wol": ConfigureCampaignSlotMode("wol", "자유의 날개(WoL)"); break;
                    case "slot-mode-hots": ConfigureCampaignSlotMode("hots", "군단의 심장(HotS)"); break;
                    case "slot-mode-lotv": ConfigureCampaignSlotMode("lotv", "공허의 유산(LotV)"); break;
                    case "slot-mode-nco": ConfigureCampaignSlotMode("nco", "노바 비밀 작전(Nova)"); break;
                    case "site-refresh": await RefreshSite(); break;
                    case "update-check": await CheckAppUpdate(true); break;
                    case "diagnostics": HangarDiagnostics.Open(this); break;
                    case "transition-recovery": await Recover(); break;
                    case "external-overlay-recovery": await RemoveExternalRootOverlay(); break;
                    case "history": AppDialog.Info(this,
                        jobs.Count == 0 ? "이번 실행의 기록이 없습니다." : String.Join("\n", jobs),
                        "설치·다운로드 기록"); break;
                    case "bank":
                        await ShowHubBankFolders();
                        await PushLiveHubData();
                        break;
                    case "bank-repair": await RepairBankConnection(); break;
                    case "remove-all-mods": RemoveAllManagedModes(); break;
                    case "clear-recorded-banks": ClearAllRecordedBanks(); break;
                    default: return;
                }
                if (!IsDisposed) await PushHubHostSettings();
            }
            catch (Exception error) { Error(error); }
        }
        async void SetHubApplyModeScope(string mode)
        {
            try
            {
                if(mode!="all"&&mode!="custom")
                {
                    status.Text="모드 설정 범위를 선택하세요. 기존 설정은 유지합니다.";
                    return;
                }
                if(busy||hubProgressActive||distributionView.DownloadInProgress||applyModeDialogOpen)
                {
                    status.Text="작업 중에는 모드 설정 범위를 바꿀 수 없습니다.";
                    return;
                }
                if(applyModeStore.SelectionMode==mode)
                {
                    status.Text=mode=="all"?"모든 캠페인 변경 모드가 이미 선택돼 있습니다.":
                        "캠페인별 커스텀 변경 모드가 이미 선택돼 있습니다.";
                    return;
                }
                applyModeStore.SetSelectionMode(mode);
                applyModeCurrentLabel.Text=mode=="all"?
                    "모든 캠페인 변경 모드 활성화 · 개별 설정은 비활성화됩니다.":
                    "캠페인별 커스텀 변경 모드 활성화 · 전체 설정은 비활성화됩니다.";
                status.Text=mode=="all"?
                    "모든 캠페인 변경 모드로 전환했습니다.":
                    "캠페인별 커스텀 변경 모드로 전환했습니다.";
                installedView.Reload(catalogue);
                if(hubReady&&hubWeb!=null&&hubWeb.CoreWebView2!=null)
                    await PushLiveHubData();
                if(!IsDisposed&&!Disposing)await PushHubHostSettings();
            }
            catch(Exception error)
            {
                status.Text="모드 설정 범위 전환 실패 · 기존 설정을 유지합니다. "+error.Message;
                if(!IsDisposed&&!Disposing)ObserveHubTask(PushHubHostSettings(),"Apply mode host settings recovery");
            }
        }
        async void SetHubGlobalApplyMode(string mode)
        {
            // Four choices: the first is an explicitly confirmed global Full CCM
            // override. This only writes preference state; never game/Bank data.
            try
            {
                if(!CampaignApplyMode.Valid(mode))
                {
                    status.Text="지원하지 않는 모드 적용 방식입니다. 기존 설정을 유지합니다.";
                }
                else if(busy||hubProgressActive||distributionView.DownloadInProgress||
                    applyModeDialogOpen)
                {
                    status.Text="작업 중에는 적용 방식을 변경할 수 없습니다. 기존 설정을 유지합니다.";
                }
                else if(applyModeStore.IsCustomMode)
                {
                    status.Text="캠페인별 커스텀 변경 모드가 선택되어 있습니다. 전체 변경은 비활성화됩니다.";
                }
                else
                {
                    if(applyModeStore.Global!=mode)
                    {
                        if(mode==CampaignApplyMode.CcmFull && !AppDialog.Confirm(this,
                            "이후 사용자가 적용하거나 다시 적용하는 캠페인은 CCM 방식으로 처리합니다. 기존 캠페인을 한꺼번에 재적용하지 않습니다.\n\n"+
                            "전체 CCM 방식을 적용 중일 때는 캠페인별 적용 방식을 따로 변경할 수 없습니다.\n\n"+
                            "이 변경은 다음 캠페인 적용부터 사용되며 현재 게임 파일과 Bank를 수정하지 않습니다.",
                            "기본 적용 방식을 CCM으로 변경", "적용", "취소"))
                        {
                            status.Text="전체 CCM 방식 변경을 취소했습니다. 기존 설정을 유지합니다.";
                        }
                        else
                        {
                            applyModeStore.SetGlobal(mode);
                            applyModeCurrentLabel.Text="현재 전체 적용 방식: "+
                                CampaignApplyMode.Name(applyModeStore.Global)+
                                (mode==CampaignApplyMode.CcmFull?
                                    " · 모든 캠페인별 변경이 잠겨 있습니다.":
                                    " · 캠페인별 커스텀 변경이 우선 적용됩니다.");
                            installedView.Reload(catalogue);
                            if(hubReady && hubWeb!=null && hubWeb.CoreWebView2!=null)
                            {
                                // Refresh without jumping to the top of the settings page.
                                await hubWeb.ExecuteScriptAsync(@"(function(){
                                    var panel=document.getElementById('workspace');
                                    window.__case20ModeScroll=panel?panel.scrollTop:0;
                                })()");
                                await PushLiveHubData();
                                await hubWeb.ExecuteScriptAsync(@"(function(){
                                    var panel=document.getElementById('workspace'),
                                        saved=window.__case20ModeScroll;
                                    if(panel && Number.isFinite(saved) &&
                                        window.UiLab && window.UiLab.getState().view==='settings')
                                        panel.scrollTop=saved;
                                    delete window.__case20ModeScroll;
                                })()");
                            }
                            status.Text=CampaignApplyMode.Name(applyModeStore.Global)+
                                (mode==CampaignApplyMode.CcmFull?
                                    " 전체 적용 완료 · 개별 변경 잠금 · 다음 적용부터 사용합니다.":
                                    " 저장 완료 · 다음 캠페인 적용부터 사용합니다. 현재 실행 중인 모드는 바꾸지 않습니다.");
                        }
                    }
                    else status.Text=CampaignApplyMode.Name(applyModeStore.Global)+" 방식이 이미 선택돼 있습니다.";
                }
            }
            catch(Exception error)
            {
                status.Text="모드 적용 방식 저장 실패 · 기존 설정을 유지합니다. "+error.Message;
            }
            if(!IsDisposed&&!Disposing)await PushHubHostSettings();
        }
        void ApplyHubDialogPalette(HubDialogPalette palette)
        {
            if(palette==null||palette.theme!=LiveTheme.Current.Id)return;
            var colors=CleanHubLayout(new HubUserLayout {colors=palette.colors}).colors;
            var previous=LiveTheme.Snapshot();
            LiveTheme.ApplyColors(colors);
            LiveTheme.RecolorTree(this,previous,LiveTheme.Snapshot());
            if(IsHandleCreated)GlassTheme.ApplyTitleBar(Handle);
            Invalidate(true);
        }
        async Task SyncHubDialogPalette()
        {
            if(!hubReady||hubWeb==null||hubWeb.CoreWebView2==null)return;
            string json=await hubWeb.ExecuteScriptAsync(@"(function(){
                var f=HangarFeatures,id=UiLab.getState().theme;
                return {theme:id,colors:(f.isEditing()?f.getEditingLayout():f.getLayout(id)).colors};
            })()");
            ApplyHubDialogPalette(Data.Json.Deserialize<HubDialogPalette>(json));
        }

        async Task ShowHubBankFolders()
        {
            bool reviewRequested=false;
            RefreshBankFolders(BankDocuments());
            using(var dialog=new ThemeForm {Text="뱅크 관리",ClientSize=new Size(780,470),MinimumSize=new Size(640,460)})
            {
                var grid=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(22),ColumnCount=1,RowCount=6,BackColor=Color.Transparent};
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute,36));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,50));
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute,56));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute,50));
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
                var title=new Label {Text="계정·프로필 뱅크 경로",Dock=DockStyle.Fill,ForeColor=GlassTheme.Accent,BackColor=Color.Transparent};
                var paths=new GlassChoiceField {Dock=DockStyle.Fill,
                    BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text,AccessibleName="뱅크 폴더 경로",DropDownWidth=1100};
                var hint=new Label {Text="뱅크 상시 백업: 모드 전환 직전에 소속이 확인된 뱅크를 자동 백업합니다. 완전 CCM은 제외하며 캠페인별 백업 방식이 우선합니다.\n실시간·주기적 백업이 아닙니다. 폴더 선택은 게임 파일을 옮기지 않습니다.",
                    Dock=DockStyle.Fill,ForeColor=GlassTheme.Muted,BackColor=Color.Transparent};
                var alwaysBackup=new CheckBox {Text="뱅크 상시 백업 (모드 전환 전 자동 백업)",Dock=DockStyle.Fill,
                    Checked=BankSafety.Enabled(root),AutoSize=false,ForeColor=GlassTheme.Text,BackColor=Color.Transparent,
                    Font=new Font("맑은 고딕",11,FontStyle.Bold)};
                bool changingBackup=false;
                alwaysBackup.CheckedChanged+=delegate {
                    if(changingBackup)return;
                    try {
                        BankSafety.Configure(root,alwaysBackup.Checked);
                        backupBanksOnSwitch.Checked=alwaysBackup.Checked;
                    } catch(Exception error) {
                        changingBackup=true;alwaysBackup.Checked=!alwaysBackup.Checked;changingBackup=false;
                        AppDialog.Info(dialog,"설정을 저장하지 못했습니다. 기존 값은 유지됩니다.\n"+error.Message,"뱅크 관리");
                    }
                };
                string saved=Path.Combine(hubProfileRoot,"bank-folder-selection.json");
                MoveJournalWriter.JournalProof selectionProof;
                string savedSelection=Library.ReadBoundJson<string>(saved,1024*1024,out selectionProof);
                Action<string> saveSelection=path=>{
                    try{selectionProof=Library.WriteBoundJson(saved,path,selectionProof);}
                    catch(Exception error){status.Text="뱅크 폴더 선택 저장 실패 · "+error.Message;}
                };
                Action<string> choose=delegate(string path) {
                    if(String.IsNullOrWhiteSpace(path))return;
                    if(!paths.Items.Contains(path))paths.Items.Add(path);
                    paths.SelectedIndex=paths.Items.IndexOf(path);
                };
                foreach(var item in bankFolders.Items)paths.Items.Add(item);
                if(!String.IsNullOrWhiteSpace(savedSelection))choose(savedSelection);
                if(paths.SelectedIndex<0&&paths.Items.Count>0)paths.SelectedIndex=0;
                if(paths.Items.Count==0)hint.Text="찾은 뱅크 폴더가 없습니다. 경로 선택으로 기존 Banks 폴더를 지정할 수 있습니다.";
                dialog.FormClosed+=delegate {
                    if(paths.SelectedItem!=null)saveSelection(Convert.ToString(paths.SelectedItem));
                };
                var actions=new FlowLayoutPanel {Dock=DockStyle.Fill,WrapContents=false,FlowDirection=FlowDirection.LeftToRight,BackColor=Color.Transparent};
                var find=new MetalButton {Text="다시 찾기",AutoSize=true};
                var pick=new MetalButton {Text="경로 선택",AutoSize=true};
                var open=new MetalButton {Text="폴더 열기",AutoSize=true};
                var close=new MetalButton {Text="닫기",AutoSize=true,DialogResult=DialogResult.Cancel};
                find.Click+=delegate {
                    RefreshBankFolders(BankDocuments());
                    foreach(var item in bankFolders.Items)if(!paths.Items.Contains(item))paths.Items.Add(item);
                    if(paths.SelectedIndex<0&&paths.Items.Count>0)paths.SelectedIndex=0;
                    hint.Text=bankStatus.Text;
                };
                pick.Click+=delegate {
                    using(var browser=new FolderBrowserDialog {Description="격납고에서 열 뱅크 폴더 선택",ShowNewFolderButton=false,
                        SelectedPath=Convert.ToString(paths.SelectedItem)}) {
                        if(browser.ShowDialog(dialog)!=DialogResult.OK)return;
                        choose(browser.SelectedPath);saveSelection(browser.SelectedPath);
                    }
                };
                open.Click+=delegate {
                    string path=Convert.ToString(paths.SelectedItem);
                    if(!Directory.Exists(path)){AppDialog.Info(dialog,"선택한 폴더가 없습니다. 다시 찾거나 경로를 선택해 주세요.","뱅크 폴더");return;}
                    OpenInWindowsExplorer(path);
                };
                actions.Controls.AddRange(new Control[]{find,pick,open,close});
                grid.Controls.Add(title,0,0);grid.Controls.Add(paths,0,1);
                var review=new MetalButton {Text="미연결 뱅크 정리",Dock=DockStyle.Fill,
                    AccessibleDescription="파일의 캠페인 소속 확인 및 직접 연결. 기존 파일을 자동 이동하거나 삭제하지 않습니다."};
                review.Click+=delegate {reviewRequested=true;dialog.Close();};
                grid.Controls.Add(alwaysBackup,0,2);grid.Controls.Add(hint,0,3);
                grid.Controls.Add(review,0,4);grid.Controls.Add(actions,0,5);
                dialog.Controls.Add(grid);dialog.CancelButton=close;dialog.ShowDialog(this);
            }
            if(reviewRequested && !IsDisposed) {
                await ReviewUnlinkedBanks();
                if(hubReady && !IsDisposed)await PushLiveHubData();
            }
        }

        async void OpenHubNotifications()
        {
            try
            {
                await ShowNotifications();
                if (!IsDisposed) await PushHubHostSettings();
            }
            catch (Exception error) { Error(error); }
        }

        void CreateLiveHubBrowser()
        {
            hubWeb = new WebView2 { Dock = DockStyle.Fill, Visible = false,
                AllowExternalDrop = true, DefaultBackgroundColor = GlassTheme.Background };
            homePage.Controls.Add(hubWeb);
        }
        bool IsCurrentHubAttempt(WebView2 attempt)
        {
            return !hubShuttingDown && !IsDisposed && !Disposing && attempt != null &&
                Object.ReferenceEquals(attempt, hubWeb) && !attempt.IsDisposed && !attempt.Disposing;
        }
        void FailLiveHub(WebView2 attempt, string detail)
        {
            if (!IsCurrentHubAttempt(attempt) || hubFailed) return;
            hubReady = false;
            hubInitializing = false;
            hubFailed = true;
            attempt.Hide();
            RestoreHubArchiveToNative();
            hubLastArchiveRect = null;
            hubPendingArchiveId = null;
            hubPendingArchiveReviews = false;
            hubArchiveOpenRequested = false;
            hubFallback.Text = "작전실 시각 화면을 표시할 수 없습니다.\n" + detail +
                "\n\n상단의 내 캠페인·설정에서 기존 기능을 계속 사용할 수 있습니다." +
                "\nWebView2가 필요한 기능은 설치 또는 복구 후 다시 시도해 주세요.";
            hubRetry.Enabled = true;
            hubFallbackPanel.Show();
            hubFallbackPanel.BringToFront();
            UpdateLivePageChrome();
            status.Text = "작전실 연결 실패 · 내 캠페인과 설정 이용 가능";
        }
        void RetryLiveHub()
        {
            if (!hubFailed || hubInitializing || currentPage != homePage || hubShuttingDown || IsDisposed) return;
            // Do not reuse a partially initialized controller or failed Source.
            var old = hubWeb;
            hubWeb = null;
            if (old != null)
            {
                homePage.Controls.Remove(old);
                try { old.Dispose(); }
                catch (Exception error) { System.Diagnostics.Trace.WriteLine("Failed hub disposal: " + error); }
            }
            try { CreateLiveHubBrowser(); }
            catch (Exception error)
            {
                hubFallback.Text = "작전실 재시도 실패 · " + error.Message +
                    "\n\n상단의 내 캠페인과 설정은 계속 이용할 수 있습니다.";
                return;
            }
            hubFailed = false;
            hubRetry.Enabled = false;
            hubFallback.Text = "작전실을 다시 연결하고 있습니다...\n\n상단의 내 캠페인과 설정을 사용할 수 있습니다.";
            hubFallbackPanel.BringToFront();
            EnsureLiveHub();
        }
        async Task CompleteHubNavigation(WebView2 attempt, bool success, CoreWebView2WebErrorStatus error)
        {
            if (!IsCurrentHubAttempt(attempt) || hubFailed) return;
            if (!success)
            {
                // A navigation intentionally denied by the security policy
                // must not destroy an already ready hub.
                if (hubReady && error == CoreWebView2WebErrorStatus.OperationCanceled) return;
                FailLiveHub(attempt, "작전실 UI 로딩 실패 · " + error);
                return;
            }
            if (attempt.CoreWebView2 == null || !IsHubDocument(attempt.CoreWebView2.Source))
            {
                FailLiveHub(attempt, "작전실 문서를 확인할 수 없습니다.");
                return;
            }
            // A successful HTTP navigation alone is not proof that the
            // navigation buttons and their script handlers were initialized.
            string ready = await attempt.ExecuteScriptAsync(
                "!!(window.UiLab&&window.UiLab.hostReady===true&&window.HangarFeatures)");
            if (!IsCurrentHubAttempt(attempt) || hubFailed) return;
            if (ready != "true")
            {
                FailLiveHub(attempt, "작전실 UI 초기화가 완료되지 않았습니다.");
                return;
            }
            hubInitializing = false;
            hubReady = true;
            hubFallbackPanel.Hide();
            attempt.Show();
            attempt.BringToFront();
            // Preserve the selected destination if startup completed late,
            // but restore that destination inside its original rich theme.
            if(LiveTheme.Current!=LiveTheme.Classic&&currentPage!=homePage)
                RedirectHubNativePage(currentPage);
            UpdateLivePageChrome();
            UpdateHubWorkState();
            if (!IsDisposed) await PushLiveHubData();
            if (IsCurrentHubAttempt(attempt) && hubReady)
            {
                if (currentPage == homePage) await RefreshLiveHubDock(attempt);
            }
        }
        async Task RefreshLiveHubDock(WebView2 attempt)
        {
            if (!IsCurrentHubAttempt(attempt) || !hubReady || currentPage != homePage) return;
            try { await attempt.ExecuteScriptAsync("window.HangarFeatures&&window.HangarFeatures.refreshArchiveDock()"); }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Hub archive dock refresh: " + error.Message); }
        }
        async void EnsureLiveHub()
        {
            if (!AppChannel.HasThemedUi || IsDisposed || hubWeb == null ||
                hubWeb.IsDisposed || hubShuttingDown || currentPage != homePage) return;
            if (hubReady)
            {
                var readyBrowser = hubWeb;
                await PushLiveHubData();
                await RefreshLiveHubDock(readyBrowser);
                return;
            }
            if (hubInitializing || hubFailed) return;
            hubInitializing = true;
            var attempt = hubWeb;
            try
            {
                string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "ui-hub");
                if (!File.Exists(Path.Combine(folder, "index.html")))
                    throw new FileNotFoundException("작전실의 UI 파일이 누락되었습니다.", folder);
                string preferredProfile=BrowserWorkPaths.HubPreferred(hubProfileRoot);
                string browserProfile = BrowserWorkPaths.Profile(preferredProfile);
                BrowserWorkPaths.PrepareProfile(preferredProfile,browserProfile);
                CoreWebView2Environment env;
                env = await CoreWebView2Environment.CreateAsync(null, browserProfile);
                if (!IsCurrentHubAttempt(attempt)) return;
                await attempt.EnsureCoreWebView2Async(env);
                if (!IsCurrentHubAttempt(attempt)) return;
                // WebView2 already accounts for Windows per-monitor DPI.
                // Applying 96/DpiX again made the real development window
                // microscopically small at 150% scaling (0.67x).
                // Use a consistent 100% browser zoom, like the UI previews.
                hubWeb.ZoomFactor = 1.0;
                hubWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                hubWeb.CoreWebView2.Settings.AreDevToolsEnabled = false;
                hubWeb.CoreWebView2.Settings.AreHostObjectsAllowed = false;
                hubWeb.CoreWebView2.Settings.IsStatusBarEnabled = false;
                EmbeddedUi.Map(hubWeb.CoreWebView2,folder);
                var thumbnails = Path.Combine(root, "thumbnails");
                Directory.CreateDirectory(thumbnails);
                hubWeb.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "hangar-thumbs.test", thumbnails, CoreWebView2HostResourceAccessKind.DenyCors);
                hubWeb.CoreWebView2.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
                {
                    if (!IsHubDocument(e.Uri)) e.Cancel = true;
                };
                hubWeb.CoreWebView2.FrameNavigationStarting += delegate(object sender,CoreWebView2NavigationStartingEventArgs e) { e.Cancel=true; };
                // The local control surface has no reason to request device
                // permissions, open popup browsers or download arbitrary files.
                hubWeb.CoreWebView2.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) {
                    e.State = CoreWebView2PermissionState.Deny;
                };
                hubWeb.CoreWebView2.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) {
                    e.Handled = true;
                };
                hubWeb.CoreWebView2.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) {
                    e.Cancel = true; e.Handled = true;
                };
                hubWeb.CoreWebView2.WebMessageReceived += LiveHubMessage;
                hubWeb.CoreWebView2.NavigationCompleted += async delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
                {
                    try { await CompleteHubNavigation(attempt, e.IsSuccess, e.WebErrorStatus); }
                    catch (Exception error) { FailLiveHub(attempt, error.Message); }
                };
                // Startup/theme animations are unrelated to background-work UI.
                bool intro = !isolated;
                hubWeb.Source = new Uri("https://hangar-live.test/index.html?live=1&embed=1&theme=" +
                    LiveTheme.Current.Id + "&intro=" + (intro ? "1" : "0") + "&channel=" + AppChannel.Id);
            }
            catch (Exception error)
            {
                FailLiveHub(attempt, error.Message);
            }
        }

        static string CategoryLabel(string slot, string kind)
        {
            if (kind == "dedicated" || kind == "external" || slot == "external") return "전용";
            if (slot == "hots") return "군심";
            if (slot == "lotv") return "공유";
            if (slot == "nco") return "노바";
            return "자날";
        }
        static bool HasKorean(string value)
        {
            return !String.IsNullOrWhiteSpace(value) && value.Any(c => c >= '\uac00' && c <= '\ud7a3');
        }
        string KoreanHubSummary(Campaign item)
        {
            if (HasKorean(item.summary)) return item.summary;
            // Prefer the verified Korean catalogue description when the user's
            // already-installed local metadata still contains English prose.
            var published = catalogue.FirstOrDefault(c =>
                c != null && String.Equals(c.id,item.id,StringComparison.OrdinalIgnoreCase) &&
                HasKorean(c.summary));
            if (published != null) return published.summary;
            // Read-only Korean summaries for the existing locally installed
            // English-only manifests. Preserve creator metadata and ZIP files;
            // these descriptions are display translations, not stored edits.
            var translated = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
                {"borl","로그라이트 요소를 추가한 캠페인입니다. 임무마다 여러 차례 영구 재능과 저주를 선택할 수 있으며 선택한 효과는 다음 임무에도 이어집니다."},
                {"eskr","레이너 로그 기반 병력 구성과 명령 카드를 적용하고, 부활 절차를 통일했습니다. 점막 없이 사용하는 주점과 기술실을 지원하며, 선택 조각을 없애고 특전 세 가지를 도입했습니다. 엔진 플레이 검증은 완료되지 않았습니다."},
                {"hots-legend","로그라이크 요소를 더한 군단의 심장 캠페인입니다. 임무 중 여러 차례 영구 재능과 저주를 선택할 수 있으며 선택한 효과는 이후 임무까지 이어집니다."},
                {"local-99c3caf455cae47f","자유의 날개 악몽 난이도 변형 캠페인입니다. 유닛은 히페리온에서만 생산하며, 소수의 강력한 부대를 세밀하게 조작하는 전투에 집중합니다."},
                {"mod-469567afcff63a168258cc61","자유의 날개 모든 유닛의 크기를 스타크래프트 설정집에 묘사된 크기에 맞춰 조정한 모드입니다."},
                {"mod-88480aa80edebe84fe75c512","캠페인 시작 시 조종할 유닛이 무작위로 결정되며, 선택된 유닛들을 자유의 날개 진행 중 언제든 활용할 수 있습니다."},
                {"mod-d4e53485fd80e4bd089b9661","군단의 심장 유닛 크기를 세계관 설정에 맞춰 조정했습니다. 대형 전함은 설정상 규모의 약 3분의 1 크기로 표현됩니다."},
                {"project-ued-wol-korean","UED 세력을 이용해 자유의 날개 캠페인을 진행하는 커스텀 캠페인입니다."},
                {"realscale","공허의 유산 유닛 크기와 능력치를 세계관 설정에 가깝게 조정한 변형 캠페인입니다."}
            };
            string translation;
            if (translated.TryGetValue(item.id,out translation)) return translation;
            var category = CategoryLabel(item.slot,item.kind);
            string type = item.kind == "dedicated" || item.kind == "external" ?
                "독립 실행·연결형 캠페인" : "커스텀 캠페인";
            return item.name + " · " + category + " 분류의 설치된 " + type +
                "입니다. 임무 구성과 최신 배포 설명은 아카이브 상세에서 확인할 수 있습니다.";
        }
        string LocalCover(Campaign item)
        {
            try
            {
                var url = Catalogue.ThumbnailUrl(item);
                if (!String.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    string cached;
                    using (var sha = SHA256.Create())
                        cached = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "");
                    string image = cached + "-original.png";
                    if (File.Exists(Path.Combine(root, "thumbnails", image)))
                        return "https://hangar-thumbs.test/" + image;
                    // The URL is validated to belong to the configured archive.
                    // No title-based image guessing: the artwork must belong to
                    // this exact catalogue entry.
                    return url;
                }
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Hub thumbnail fallback: " + e.Message); }
            return "assets/hangar.jpg";
        }
        List<LiveHubEntry> LiveEntries(State appliedState = null)
        {
            appliedState=appliedState??library.Current();
            var reads=new HubProjectionReads(appliedState,library.SiteLinksSnapshot,library.VanillaActive,
                ()=>dedicatedLibrary==null?new DedicatedState():dedicatedLibrary.VisibleInstallations());
            var modes=new Lazy<CampaignApplyModePreference>(applyModeStore.Load);
            Campaign appliedVersion=null;
            if(!String.IsNullOrWhiteSpace(appliedState.active))
            {
                try
                {
                    appliedVersion=library.FindVersion(appliedState.active,
                        appliedState.versionKey);
                }
                catch(Exception error)
                {
                    System.Diagnostics.Trace.WriteLine("Live hub applied-version read: "+error.Message);
                }
            }
            List<Campaign> local;
            try { local = library.ShelfCampaigns(); }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Live hub library read: " + error.Message);
                local = new List<Campaign>();
            }
            try
            {
                local.AddRange(ExternalCampaigns.VisibleForChannel(
                    externalCampaigns.All(), AppChannel.IsDevelopment));
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Live hub external campaigns: " + error.Message);
            }
            var entries = new List<LiveHubEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<Campaign,bool> add = delegate(Campaign item, bool isInstalled)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.id) ||
                    String.IsNullOrWhiteSpace(item.name) || !seen.Add(item.id)) return;
                PlayRecord record = null;
                if (activity != null)
                {
                    try { record = activity.ReadSnapshot(item.id); }
                    catch (Exception error) { System.Diagnostics.Trace.WriteLine("Hub record read: " + error.Message); }
                }
                Campaign linkedSite = null;
                if (isInstalled)
                {
                    try
                    {
                        var siteId = reads.CatalogueId(item.id);
                        if (!String.IsNullOrWhiteSpace(siteId))
                            linkedSite = catalogue.FirstOrDefault(c => c.id == siteId);
                    }
                    catch (Exception error) { System.Diagnostics.Trace.WriteLine("Hub version link: " + error.Message); }
                }
                // Dedicated entries originate directly from the current site
                // catalogue, not from the CCM owner's Library link.
                if(linkedSite==null && item.kind=="dedicated")
                    linkedSite=catalogue.FirstOrDefault(c=>
                        String.Equals(c.id,item.id,StringComparison.Ordinal));
                var vanilla = reads.Branch(item.id);
                bool isApplied=(String.Equals(appliedState.active,item.id,
                    StringComparison.Ordinal) && !String.IsNullOrWhiteSpace(item.id)) ||
                    vanilla != null;
                Campaign relevantAppliedVersion = appliedVersion;
                if (vanilla != null)
                    try {
                        relevantAppliedVersion = library.FindVersion(item.id,
                            vanilla.versionKey);
                    } catch { relevantAppliedVersion = item; }
                var versions=HubVersionFacts.Resolve(item,linkedSite,relevantAppliedVersion,
                    isInstalled,isApplied,catalogueFreshFromNetwork,online);
                var metadata = CampaignPresentation.Dedicated(item)
                    ? CampaignPresentation.Display(item, catalogue) : linkedSite ?? item;
                var labels = Catalogue.SiteKeys.Select((key,index)=>new {key,index})
                    .Where(value=>(metadata.categories??new string[0]).Contains(value.key))
                    .Select(value=>Catalogue.SiteTitles[value.index]).ToArray();
                entries.Add(new LiveHubEntry {
                    id=item.id, versionKey=item.versionKey, name=item.name, en=item.name, kind=CampaignPresentation.Dedicated(item) ? CampaignPresentation.Genre(metadata) :
                        labels.Length>0 ? String.Join(" · ",labels) : "분류 미등록",
                    category=CategoryLabel(item.slot,item.kind), installed=isInstalled,
                    dedicated=item.kind == "dedicated" || item.kind == "external" || item.slot == "external",
                    dedicatedCleared=dedicatedClearMarks!=null&&dedicatedClearMarks.Contains(item.id),
                    dedicatedRepair=item.kind=="dedicated"&&isInstalled&&dedicatedLibrary.NeedsRepair(item),
                    ccmLaunchSupported=CampaignApplyMode.ForCcm(item),
                    author=String.IsNullOrWhiteSpace(metadata.sourceAuthor) ? "제작자 미표기" : metadata.sourceAuthor,
                    translator=metadata.translator,
                    img=LocalCover(metadata), desc=KoreanHubSummary(metadata),
                    updateState=versions.updateState,siteVersion=versions.siteVersion,
                    siteVersionState=versions.siteVersionState,
                    installedVersion=versions.installedVersion,
                    activeVersion=versions.activeVersion,
                    activeVersionKey=isApplied ? vanilla != null ?
                        vanilla.versionKey : appliedState.versionKey : null,
                    activeCampaign=versions.activeCampaign,
                    applyModePending=reads.ApplyModePending(item,c=>CampaignApplyModeStore.ResolvePreference(modes.Value,c)),
                    playSeconds=record == null ? 0 : record.seconds,
                    missions=record == null ? 0 : record.missions,
                    clears=record == null ? 0 : record.clears,
                    bankLinked=record != null && !String.IsNullOrWhiteSpace(record.bankPath),
                    needsReview=record != null && record.needsReview,
                    lastMission=record == null ? null : record.lastMission,
                    bankError=record == null ? null : record.bankError,
                    completedMissions=record == null ? new string[0] : record.completed.ToArray()
                });
            };
            foreach (var c in local) add(c,true);
            foreach (var c in catalogue.Where(c => c != null))
            {
                bool installedDedicated = c.kind == "dedicated" &&
                    dedicatedLibrary != null && reads.DedicatedInstalled(c.id);
                add(c,installedDedicated);
            }
            return entries;
        }
        Task<bool> PushLiveHubData()
        {
            if (!hubReady || hubShuttingDown || IsDisposed || Disposing ||
                hubWeb == null || hubWeb.IsDisposed || hubWeb.CoreWebView2 == null)
                return Task.FromResult(false);
            return hubRefreshQueue.Request(PushLiveHubDataCore);
        }
        async Task<bool> PushLiveHubDataCore()
        {
            if (!hubReady || hubShuttingDown || IsDisposed || Disposing ||
                hubWeb == null || hubWeb.IsDisposed || hubWeb.CoreWebView2 == null) return false;
            try
            {
                // Version+campaign+activation must be one atomic UI update.
                // A slower earlier network callback must not overwrite a
                // newer selection or active-version snapshot.
                int revision=System.Threading.Interlocked.Increment(ref hubDataRevision);
                var applied = library.Current();
                var entries = LiveEntries(applied);
                var installedEntries = entries.Where(c => c.installed || c.dedicated).ToList();
                var bankHealth=BankConnectionHealth.InspectForMode(root,BankDocuments(),
                    applied.active,applied.applyMode,applied.active==lastBankApplicationCampaign?
                        lastBankApplicationWarning:null);
                Func<string,string> label = id => {
                    if (String.IsNullOrWhiteSpace(id)) return "기록 없음";
                    var match = installedEntries.FirstOrDefault(c =>
                        String.Equals(c.id,id,StringComparison.OrdinalIgnoreCase));
                    return match == null ? "등록 정보 없음 (" + id + ")" : match.name;
                };
                bankHealth.campaignId=applied.active;
                bankHealth.campaignName=String.IsNullOrWhiteSpace(applied.active)?"적용된 캠페인 없음":label(applied.active);
                var payload=new {
                    revision=revision,items=installedEntries,totalCount=entries.Count,
                    bankHealth=bankHealth,
                    activation=new {labels=library.FamilyApplicationLabels(applied),activeId=applied.active,versionKey=applied.versionKey,
                        recoveryRequired=library.HasPendingTransitionRecovery,
                        previousId=applied.previousActive,
                        activeName=applied.active==null?"적용 내역 없음":label(applied.active),
                        previousName=label(applied.previousActive)}
                };
                var accepted = Data.Json.DeserializeObject(await hubWeb.ExecuteScriptAsync(
                    "window.UiLab&&window.UiLab.setAppVersion(" +
                    Data.Json.Serialize(AppUpdate.DisplayVersion(System.Diagnostics.FileVersionInfo.GetVersionInfo(
                        Application.ExecutablePath).FileVersion)) + ");window.UiLab&&window.UiLab.setLiveSnapshot(" +
                    Data.Json.Serialize(payload) + ")"));
                if (!(accepted is bool) || !(bool)accepted)
                    throw new InvalidOperationException("작전실 캠페인 목록 반영 응답이 없습니다.");
                List<string> favorite = new List<string>();
                hubFavoritesObserved=false;
                try
                {
                    favorite=Library.ReadBoundJson<List<string>>(hubFavoritesFile,1024*1024,out hubFavoritesProof)??new List<string>();
                    hubFavoritesObserved=true;
                }
                catch (Exception e) { System.Diagnostics.Trace.WriteLine("Hub favorites read: " + e.Message); }
                await hubWeb.ExecuteScriptAsync("window.UiLab.setFavoriteIds(" +
                    Data.Json.Serialize(favorite ?? new List<string>()) + ")");
                List<string> hidden = new List<string>();
                hubHiddenObserved=false;
                try {
                    hidden=Library.ReadBoundJson<List<string>>(hubHiddenCampaignsFile,1024*1024,out hubHiddenProof)??new List<string>();
                    hubHiddenObserved=true;
                }
                catch(Exception error){System.Diagnostics.Trace.WriteLine("Hub hidden list read: "+error.Message);}
                await hubWeb.ExecuteScriptAsync("window.UiLab.setHiddenCampaignIds("+
                    Data.Json.Serialize(hidden)+")");
                await PushLiveHubPreferences();
                await PushHubLayouts();
                await PushHubHostSettings();
                await hubWeb.ExecuteScriptAsync("window.UiLab.setActivityTotals("+
                Data.Json.Serialize(new {cleared=activity.ClearedCampaigns,seconds=processTime.Seconds})+")");
                PushHubUpdateNotice();
                return true;
            }
            catch (Exception error)
            {
                status.Text = "작전실 실제 목록 갱신 실패 · " + error.Message;
                System.Diagnostics.Trace.WriteLine("Hub data refresh: " + error);
                return false;
            }
        }
        async Task<bool> RevealHubCampaign(Campaign item)
        {
            if (item == null || !AppChannel.HasThemedUi) return false;
            if (!hubReady || hubWeb == null || hubWeb.IsDisposed || hubWeb.CoreWebView2 == null)
            {
                status.Text = item.name + " 등록 완료 · 작전실을 열어 목록에서 확인해 주세요.";
                return false;
            }
            try
            {
                ReportHubProgress(new WorkProgress("등록 목록 및 대표 이미지 갱신 중"));
                if (!await PushLiveHubData())
                    throw new InvalidOperationException("등록 목록을 다시 읽지 못했습니다.");
                string category = CategoryLabel(item.slot,item.kind);
                var selected = Data.Json.DeserializeObject(await hubWeb.ExecuteScriptAsync(
                    "window.UiLab&&window.UiLab.revealCampaign(" +
                    Data.Json.Serialize(item.id)+","+Data.Json.Serialize(category)+")"));
                if (!(selected is bool) || !(bool)selected)
                    throw new InvalidOperationException("대상 캠페인 ID·카드·상세 화면을 확인하지 못했습니다.");
                return true;
            }
            catch (Exception error)
            {
                status.Text = item.name + " 등록 완료 · 자동 선택 미완료: " +
                    error.Message + " · 내 캠페인에서 확인해 주세요.";
                System.Diagnostics.Trace.WriteLine("Imported campaign selection: "+error);
                return false;
            }
        }
        async Task PushLiveHubPreferences()
        {
            if (!hubReady || hubWeb == null || hubWeb.IsDisposed ||
                hubWeb.CoreWebView2 == null || uiLook == null) return;
            try
            {
                string json = Data.Json.Serialize(new {
                    theme = LiveTheme.Current.Id,
                    browseWhileWorking = uiLook.Value.browseWhileWorking,
                    reducedMotion = uiLook.Value.reducedMotion,
                    highContrast = uiLook.Value.highContrast,
                    hideThemeButtons = uiLook.Value.hideThemeButtons,
                    hideTopSummary = uiLook.Value.hideTopSummary,
                    allCampaignsOnly = uiLook.Value.allCampaignsOnly
                });
                await hubWeb.ExecuteScriptAsync("window.UiLab.applyLivePreferences(" + json + ")");
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Hub preferences update: " + error.Message);
            }
        }
        async void SyncLiveHubTheme(LivePalette palette, bool enteringArchive = false)
        {
            if (palette == LiveTheme.Classic || !hubReady ||
                hubWeb == null || hubWeb.IsDisposed || hubWeb.CoreWebView2 == null) return;
            try
            {
                // Entering the game-styled archive from a native management
                // page must open the archive, not restore a hidden settings tab.
                // An in-WebView theme change keeps the current section.
                await hubWeb.ExecuteScriptAsync("window.UiLab.setThemeFromHost(" +
                    Data.Json.Serialize(palette.Id) + ");" +
                    (enteringArchive ? "window.UiLab.setView('archive',true);" : ""));
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Hub theme sync: " + error.Message);
            }
        }
        Campaign FindLiveEntry(string id)
        {
            if (String.IsNullOrWhiteSpace(id) || id.Length > 128) return null;
            try
            {
                var local = library.Installed(id);
                if(local!=null&&!String.Equals(local.id,id,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("보관된 캠페인 식별자가 선택과 다릅니다.");
                if (local != null) return local;
                var ext = ExternalCampaigns.VisibleForChannel(externalCampaigns.All(),AppChannel.IsDevelopment)
                    .FirstOrDefault(c => String.Equals(c.id,id,StringComparison.OrdinalIgnoreCase));
                if (ext != null) return ext;
                return catalogue.FirstOrDefault(c =>
                    String.Equals(c.id,id,StringComparison.OrdinalIgnoreCase));
            }
            catch { return null; }
        }
        async Task ShowHubPlayMessage(string message)
        {
            if(!hubReady||hubWeb==null||hubWeb.IsDisposed||hubWeb.CoreWebView2==null)return;
            try
            {
                await hubWeb.ExecuteScriptAsync(
                    "window.UiLab&&window.UiLab.showHostMessage("+Data.Json.Serialize(message)+");");
            }
            catch(Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Play feedback to WebView: "+error.Message);
            }
        }
        internal static bool ShouldShowPostPlayFeedback(bool ccmLaunchAttempted,
            bool ccmLaunchResult,bool ccmStatusChanged)
        {
            return !ccmLaunchAttempted||(!ccmLaunchResult&&ccmStatusChanged);
        }
        internal static string Case20TraceSource(string value)
        {
            Uri source;
            return Uri.TryCreate(value,UriKind.Absolute,out source)&&
                (source.Scheme=="https"||source.Scheme=="http")&&
                String.IsNullOrEmpty(source.UserInfo)?
                source.GetLeftPart(UriPartial.Authority):"<invalid-origin>";
        }
        internal static string Case20TraceCommand(string command)
        {
            if(String.IsNullOrEmpty(command))return "<empty>";
            int separator=command.IndexOf(':');
            string verb=separator<0?command:command.Substring(0,separator);
            bool safe=verb.Length>0&&verb.Length<=64&&
                verb.All(c=>c>='a'&&c<='z'||c>='0'&&c<='9'||c=='-');
            return (safe?verb:"<invalid-verb>")+";length="+command.Length;
        }
        internal static string Case20TraceLine(string message)
        {
            // Keep launch diagnostics, never turn embedded CR/LF/control
            // characters into forged records or retain unbounded payloads.
            return new string((message??"").Where(c=>!Char.IsControl(c)).Take(2048).ToArray());
        }
        static void TraceCase20Launch(string message)
        {
            try
            {
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "case20-launch-flow.log");
                File.AppendAllText(path,DateTime.UtcNow.ToString("o")+" "+Case20TraceLine(message)+
                    Environment.NewLine,Encoding.UTF8);
            }
            catch(Exception){}
        }
        async void OpenLiveEntry(string id, bool play)
        {
            await OpenLiveEntryAsync(id,play,null);
        }
        async Task OpenLiveEntryAsync(string id, bool play,string expectedVersion)
        {
            TraceCase20Launch("OpenLiveEntry enter idLength="+(id??"").Length+" play="+play+
                " progress="+hubProgressActive+" busy="+busy);
            if (busy)
            {
                status.Text="다른 캠페인 작업이 진행 중입니다. 완료 후 다시 실행해 주세요.";
                await ShowHubPlayMessage(status.Text);
                return;
            }
            var entry = FindLiveEntry(id);
            if (entry == null)
            {
                TraceCase20Launch("OpenLiveEntry entry-missing idLength="+(id??"").Length);
                status.Text = "선택한 캠페인을 찾을 수 없습니다. 목록을 새로고침해 주세요.";
                await ShowHubPlayMessage(status.Text);
                return;
            }
            if (!play) return; // Details and management live in the new HTML panel.
            Campaign installed = null;
            try { installed = library.Installed(entry.id); } catch { }
            TraceCase20Launch("OpenLiveEntry resolved name="+entry.name+" kind="+
                entry.kind+" installed="+(installed!=null));
            bool available = installed != null || entry.kind == "external" ||
                (entry.kind == "dedicated" && dedicatedLibrary.IsInstalled(entry));
            if (!available)
            {
                if (entry.kind == "dedicated")
                {
                    try { await InstallDedicated(entry); await PushLiveHubData(); }
                    catch (Exception error) { Error(error); }
                    return;
                }
                status.Text = entry.name + " · 설치되지 않았습니다. 설치·관리에서 연결해 주세요.";
                await ShowHubPlayMessage(status.Text);
                return;
            }
            // Only a user's explicit Apply/Play click calls the existing,
            // confirmation-protected native activation logic.
            string launchError=null;
            bool ccmLaunchAttempted=false,ccmLaunchResult=false,ccmLaunchFeedbackChanged=false;
            try {
                var applied=library.Current();
                var target=ResolveLiveLaunchTarget(entry,installed,applied,library.FindVersion);
                if(expectedVersion!=null && (installed==null || target.versionKey!=expectedVersion ||
                    !CampaignApplyMode.ForCcm(target)))
                    throw new InvalidOperationException("설치한 버전과 적용된 버전이 다릅니다.");
                TraceCase20Launch("OpenLiveEntry launch-version pinned id="+target.id+
                    " version="+target.version+" versionKey="+target.versionKey+
                    " active="+(applied==null?"":applied.active)+
                    " activeVersion="+(applied==null?"":applied.versionKey));
                int count=target.kind=="external"&&ExternalCampaigns.LaunchMode(target)=="episodes"
                    ? (target.episodeMaps??new string[0]).Length : target.dedicatedEpisodeCount;
                if (CampaignApplyMode.ForCcm(target))
                {
                    if(ccmPlayReadinessInFlight)
                    {
                        await ShowHubPlayMessage("실행 요청 진행 중 · "+
                            (ccmLaunchProgress==null?"이전 요청을 마치는 중":ccmLaunchProgress.Stage)+
                            " · 새 실행 요청은 보내지 않았습니다.");
                        return;
                    }
                    ccmPlayReadinessInFlight=true;
                    CcmLaunchProgress playRequest=null;
                    try
                    {
                    playRequest=BeginCcmLaunchProgress(target.name,"설치 파일을 확인하고 있습니다.");
                    if(await HandlePendingTransitionRecovery(target.name+" · 실행 방식 선택"))return;
                    // Physical readiness hashes the deployed Maps/Mods trees.
                    // Keep that potentially multi-gigabyte read off the UI
                    // thread; otherwise the explicit Play click freezes the
                    // entire Hangar while the first readiness cache is built.
                    string selectedGameRoot=game.Text;
                    TraceCase20Launch("readiness async begin id="+target.id+" version="+target.versionKey+
                        " game="+selectedGameRoot);
                    // Keep the completed-apply proof through every checkpoint
                    // in this one launch request; release at loading handoff,
                    // cancellation or failure, including failed application.
                    using(var appliedVerification=library.ReuseApplyVerificationForLaunch(target,selectedGameRoot))
                    {
                    bool ready;
                    using(playRequest==null?null:playRequest.SuspendFileWorkTimeout())
                    {
                        ready=await Task.Run(()=>CcmVersionReadyToLaunch(target,selectedGameRoot));
                        if(playRequest!=null)playRequest.RequireActive();
                        TraceCase20Launch("readiness async result="+ready+" id="+target.id);
                        if(!String.Equals(game.Text,selectedGameRoot,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("실행 전 게임 설치 경로가 바뀌어 선택한 캠페인 실행을 취소했습니다.");
                        if(!ready)throw new InvalidOperationException("적용 상태를 확인할 수 없습니다. 캠페인을 다시 적용해 주세요.");
                    }
                    if(playRequest!=null){playRequest.RequireActive();playRequest.SetStage("실행 방식을 선택해 주세요.");}
                    var preparedSelection=ShowCcmCampaignLaunchDialogOnUiThread(target);
                    if(preparedSelection==null||preparedSelection.Item1==CcmLaunchChoice.Cancel)return;
                    if(playRequest!=null)playRequest.RequireActive();
                    {
                        TraceCase20Launch("LaunchInstalledCcm dispatch id="+target.id);
                        string statusBeforeLaunch=status.Text;
                        ccmLaunchAttempted=true;
                        ccmLaunchResult=await LaunchInstalledCcmPrepared(target,preparedSelection);
                        if(playRequest!=null)playRequest.RequireActive();
                        ccmLaunchFeedbackChanged=!String.Equals(statusBeforeLaunch,status.Text,StringComparison.Ordinal);
                        TraceCase20Launch("LaunchInstalledCcm returned id="+target.id+
                            " result="+ccmLaunchResult+" statusChanged="+ccmLaunchFeedbackChanged);
                    }
                    }
                    }
                    finally {try{EndCcmLaunchProgress(playRequest);}finally{ccmPlayReadinessInFlight=false;}}
                }
                else if(target.kind=="dedicated"&&dedicatedLibrary.NeedsRepair(target))
                    await InstallDedicated(target,true);
                else if (count>1) {
                    using(var dialog=new EpisodeDialog(target.name,count,
                        target.kind=="external" ? target.episodeMaps : null)) {
                        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                        if(target.kind=="dedicated")await PlayDedicated(target,dialog.Episode);
                        else await LaunchExternal(target,false,dialog.Episode);
                    }
                }
                else await ApplyInstalled(target);
                await PushLiveHubData();
                // A CCM launch may have parked the Hangar and transferred
                // control to the pinned SC2 session. Do not post stale
                // post-launch feedback after a cancelled picker or hand-off.
                // Only surface a newly produced status when the CCM path
                // explicitly returned false; non-CCM flows keep prior feedback.
                if(ShouldShowPostPlayFeedback(ccmLaunchAttempted,ccmLaunchResult,
                    ccmLaunchFeedbackChanged))
                    await ShowHubPlayMessage(status.Text);
                else
                    TraceCase20Launch("OpenLiveEntry suppressed stale post-launch feedback id="+target.id+
                        " attempted="+ccmLaunchAttempted+" result="+ccmLaunchResult+
                        " statusChanged="+ccmLaunchFeedbackChanged);
            }
            catch(OperationCanceledException)
            {
                status.Text="실행 요청을 취소했습니다.";launchError=status.Text;
            }
            catch (Exception error)
            {
                status.Text = "캠페인을 실행하지 못했습니다 · " + error.Message;
                launchError=status.Text;
            }
            // C# 5 cannot await in catch; give visible feedback after the
            // error has been recorded, never silently swallow a failed Play.
            if(launchError!=null)await ShowHubPlayMessage(launchError);
        }

        // If the selected archive card is already the campaign currently
        // applied to the game, launch the exact applied immutable version.
        // The root installed manifest can point at a newly imported release
        // (for example a downloaded 2.3 ZIP) even while 2.1 remains active.
        // Treating that manifest as the launch target silently reapplies the
        // newer release on a Play click, which is not update consent.
        // Missing or contradictory active-version evidence fails closed.
        internal static Campaign ResolveLiveLaunchTarget(Campaign entry,
            Campaign installed,State applied,Func<string,string,Campaign> findVersion)
        {
            if(entry==null)throw new ArgumentNullException("entry");
            Campaign target=installed??entry;
            if(!CampaignApplyMode.ForCcm(target)||applied==null||
                !String.Equals(applied.active,entry.id,StringComparison.OrdinalIgnoreCase))
                return target;
            if(String.IsNullOrWhiteSpace(applied.versionKey)||findVersion==null)
                throw new InvalidDataException("현재 적용된 캠페인의 정확한 보관 버전을 확인할 수 없어 최신 버전으로 자동 전환하지 않았습니다.");
            Campaign active=findVersion(applied.active,applied.versionKey);
            if(active==null||!String.Equals(active.id,entry.id,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(active.versionKey,applied.versionKey,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("현재 적용 버전과 보관 버전의 ID가 일치하지 않아 캠페인 실행을 중단했습니다.");
            return active;
        }
        Campaign ResolveHubSiteCampaign(Campaign item)
        {
            if(item==null)return null;
            // Local installation IDs may differ from site article IDs.
            // A recommendation/review must always target a verified site ID.
            string siteId=null;
            try { siteId=library.CatalogueId(item.id); }
            catch(Exception error){System.Diagnostics.Trace.WriteLine("Hub site mapping: "+error.Message);}
            // An explicitly linked but missing site article is not permission
            // to vote for a different article with the same local install ID.
            string targetId=String.IsNullOrWhiteSpace(siteId)?item.id:siteId;
            return catalogue.FirstOrDefault(c=>c!=null &&
                String.Equals(c.id,targetId,StringComparison.OrdinalIgnoreCase));
        }
        async void OpenHubArchiveDetail(string id, bool reviews=false)
        {
            if (FindLiveEntry(id) == null) return;
            hubPendingArchiveId = id;
            hubPendingArchiveReviews = reviews;
            if (hubWeb != null && hubWeb.CoreWebView2 != null)
            {
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('archive')");
                RefreshRequestedHubArchive();
            }
        }
        async Task RecommendHubCampaign(string id)
        {
            if(hubRecommendationInFlight)return;
            hubRecommendationInFlight=true;
            bool ok=false,duplicate=false;int? count=null;
            string message="추천을 완료하지 못했습니다.";
            try
            {
                var item=FindLiveEntry(id);
                var site=ResolveHubSiteCampaign(item);
                if(site==null)
                    message="아카이브에 연결된 캠페인이 없습니다. 설치·관리에서 사이트 캠페인을 먼저 연결해 주세요.";
                else if(site.kind=="resource")
                    message="자료 항목은 추천할 수 없습니다.";
                else
                {
                    var result=await archiveView.RecommendCampaignAsync(site.id);
                    ok=result.ok;duplicate=result.duplicate;count=result.count;
                    message=ok ? "‘"+site.name+"’ 추천이 등록됐습니다." :
                        duplicate ? "각 캠페인당 하루 한 번만 추천 가능합니다." :
                        (String.IsNullOrWhiteSpace(result.error)?"추천을 저장하지 못했습니다.":result.error);
                }
            }
            catch(Exception error){message="추천 요청 실패 · "+error.Message;}
            finally
            {
                hubRecommendationInFlight=false;
            }
            status.Text=message;
            if(hubWeb!=null&&!hubWeb.IsDisposed&&hubWeb.CoreWebView2!=null)
                try{await hubWeb.ExecuteScriptAsync("window.UiLab&&window.UiLab.recommendationResult("+
                    Data.Json.Serialize(id)+","+(ok?"true":"false")+","+
                    (count.HasValue?count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture):"null")+","+
                    Data.Json.Serialize(message)+","+(duplicate?"true":"false")+")");}
                catch(Exception error){System.Diagnostics.Trace.WriteLine("Recommend UI result: "+error.Message);}
        }
        async void PerformHubManageAction(string action, string id)
        {
            if (busy || hubProgressActive || distributionView.DownloadInProgress ||
                String.IsNullOrWhiteSpace(id) || id.Length > 128) return;
            var entry = FindLiveEntry(id);
            if (entry == null) { status.Text = "선택한 캠페인을 찾을 수 없습니다."; return; }
            Campaign installed = null;
            try { installed = library.Installed(entry.id); } catch { }
            bool present = installed != null || entry.kind == "external" ||
                (entry.kind == "dedicated" && dedicatedLibrary.IsInstalled(entry));
            var target = installed ?? entry;
            try
            {
                if (action == "apply") { if (present) await ApplyInstalled(target); }
                else if (action == "install")
                {
                    if (present && target.kind == "external") EditExternal(target);
                    else if (entry.kind == "dedicated") await InstallDedicated(entry);
                    else if (present) LinkInstalled(target);
                    else OpenHubArchiveDetail(entry.id);
                }
                else if (action == "remove" && present) RemoveInstalled(target);
                else if (action == "update" && present) await OpenHubUpdate(target);
                else if (action == "versions" && present) PickVersion(target);
                else if (action == "records" && present) ShowPlayRecords(target);
                else if (action == "bank-backup" && present) await ManualBankBackup(target);
                else if (action == "apply-mode" && CampaignApplyMode.ForCcm(target))
                    ConfigureApplyMode(target);
                else if (action == "link" && present) LinkInstalled(target);
                else if (action == "link" && !present) OpenHubArchiveDetail(entry.id);
                await PushLiveHubData();
            }
            catch (Exception error) { status.Text = "캠페인 관리 기능을 열지 못했습니다 · " + error.Message; }
        }
        async Task OpenHubUpdate(Campaign installed)
        {
            if (installed == null || busy || requesting || distributionView.DownloadInProgress) return;
            status.Text=installed.name+" · 내부 아카이브에서 업데이트 확인 중";
            if (installed.kind == "external")
            {
                status.Text = "외부 캠페인 업데이트는 제작자 안내에서 확인해 주세요.";
                return;
            }
            string linkedId = null;
            try { linkedId = library.CatalogueId(installed.id); }
            catch (Exception error) { status.Text = "사이트 연결 정보 확인 실패 · " + error.Message; return; }
            if (String.IsNullOrWhiteSpace(linkedId) && installed.kind == "dedicated") linkedId = installed.id;
            var site = catalogue.FirstOrDefault(c => c != null && c.id == linkedId);
            if(site==null && !String.IsNullOrWhiteSpace(linkedId) && await RefreshSite())
                site=catalogue.FirstOrDefault(c=>c!=null && c.id==linkedId);
            if (site == null)
            {
                status.Text = "연결된 아카이브 배포 정보를 찾지 못했습니다. 사이트 연결을 확인해 주세요.";
                return;
            }
            await OpenUpdateFiles(site);
        }
        async void PushHubManageChoices(string action,string id)
        {
            if (busy || (action!="versions" && action!="remove" && action!="link") ||
                String.IsNullOrWhiteSpace(id) || id.Length>128) return;
            var item=FindLiveEntry(id);
            if(item==null)return;
            try
            {
                var installed=library.Installed(item.id);
                var target=installed??item;
                bool stored=target.kind!="dedicated" && target.kind!="external";
                var versions=stored?library.Versions(target.id).Select(v=>new {
                    versionKey=v.versionKey,
                    label=(String.IsNullOrWhiteSpace(v.version)?"버전 미표기":v.version)+
                        " · "+(String.IsNullOrWhiteSpace(v.versionKey)?"키 없음":v.versionKey.Substring(0,Math.Min(10,v.versionKey.Length)))
                }).ToArray():new object[0];
                string linkedId=null;
                try { if(installed!=null)linkedId=library.CatalogueId(target.id); }
                catch(Exception error){System.Diagnostics.Trace.WriteLine("Hub linked site: "+error.Message);}
                var recommended=action=="link"&&target.kind!="external" ?
                    new HashSet<string>(SiteMatcher.Candidates(target,catalogue).Select(c=>c.id),
                        StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var sites=action=="link"&&target.kind!="external" ? catalogue
                    .Where(c=>c!=null && c.kind!="resource" && c.kind!="dedicated")
                    .Where(c=>!String.IsNullOrWhiteSpace(c.id) && !String.IsNullOrWhiteSpace(c.name))
                    .Select(c=>new {id=c.id,name=c.name,aliases=c.aliases??new string[0],matchSlot=Catalogue.SupportsSlot(c,target.slot),
                        recommended=recommended.Contains(c.id),thumbnail=Catalogue.ThumbnailUrl(c)})
                    .OrderByDescending(c=>c.id==linkedId).ThenByDescending(c=>c.recommended)
                    .ThenByDescending(c=>c.matchSlot).ThenBy(c=>c.name).ToArray():new object[0];
                var data=new {kind=target.kind,versions=versions,sites=sites,selectedId=linkedId};
                if(hubWeb!=null && hubWeb.CoreWebView2!=null)
                    await hubWeb.ExecuteScriptAsync("window.HangarFeatures.setManageChoices("+
                        Data.Json.Serialize(action)+","+Data.Json.Serialize(data)+")");
            }
            catch(Exception error){status.Text="관리 옵션을 읽지 못했습니다 · "+error.Message;}
        }
        async void PerformHubManageFinal(string raw)
        {
            if(busy||hubProgressActive||distributionView.DownloadInProgress||
                String.IsNullOrEmpty(raw)||raw.Length>12000)return;
            try
            {
                var req=Data.Json.Deserialize<HubManageFinalRequest>(raw);
                if(req==null || String.IsNullOrWhiteSpace(req.id)||req.id.Length>128)return;
                var entry=FindLiveEntry(req.id);
                if(entry==null)return;
                var installed=library.Installed(entry.id);
                var target=installed??entry;
                if(req.action=="version-folder"||req.action=="version-apply")
                {
                    if(installed==null||String.IsNullOrWhiteSpace(req.versionKey)||
                        req.versionKey.Length>160)return;
                    var selected=library.Versions(installed.id).FirstOrDefault(v=>
                        String.Equals(v.versionKey,req.versionKey,StringComparison.Ordinal));
                    if(selected==null)return;
                    if(req.action=="version-folder")
                        OpenInWindowsExplorer(library.VersionFolder(selected));
                    else await ApplyInstalledVersion(installed,selected.versionKey);
                }
                else if(req.action=="remove-scope")
                {
                    if(target.kind=="dedicated"||target.kind=="external")
                    {
                        if(req.removalKind=="Dedicated")RemoveInstalled(target);
                    }
                    else if(installed!=null)
                    {
                        RemovalKind kind;
                        if(req.removalKind=="PreviousVersions")kind=RemovalKind.PreviousVersions;
                        else if(req.removalKind=="CampaignOnly")kind=RemovalKind.CampaignOnly;
                        else if(req.removalKind=="AllInformation")kind=RemovalKind.AllInformation;
                        else if(req.removalKind=="AllIncludingBanks")kind=RemovalKind.AllIncludingBanks;
                        else if(req.removalKind=="Reinstall")kind=RemovalKind.Reinstall;
                        else return;
                        await RemoveInstalledSelected(installed,kind);
                    }
                }
                else if(req.action=="link-site")
                {
                    if(target.kind=="external" || installed==null ||
                        String.IsNullOrWhiteSpace(req.siteId)||req.siteId.Length>128)return;
                    string approvedRoot=root,approvedVersion=installed.versionKey;
                    if(!await RefreshSite())return;
                    if(busy||hubProgressActive||distributionView.DownloadInProgress||
                        !String.Equals(root,approvedRoot,StringComparison.OrdinalIgnoreCase)||
                        hubShuttingDown||IsDisposed||Disposing)return;
                    var currentInstalled=library.Installed(req.id);
                    if(currentInstalled==null||currentInstalled.versionKey!=approvedVersion||
                        currentInstalled.slot!=installed.slot)return;
                    var site=catalogue.FirstOrDefault(c=>c!=null &&
                        c.id==req.siteId && c.kind!="resource" && c.kind!="dedicated");
                    if(site==null)return;
                    bool mismatch=!Catalogue.SupportsSlot(site,installed.slot);
                    if(mismatch&&!req.mismatchAcknowledged)return;
                    // The site picker is now in the species-themed UI. Keep
                    // the validated linker and its exact target-slot guard.
                    library.LinkSite(installed.id,site.id);
                    installedView.Reload(catalogue);
                    status.Text=installed.name+" · 사이트 연결 완료";
                }
                else return;
                await PushLiveHubData();
            }
            catch(Exception error){status.Text="관리 요청을 처리하지 못했습니다 · "+error.Message;}
        }
        async void PerformHubRecordAction(string action, string id)
        {
            if (busy || hubProgressActive || distributionView.DownloadInProgress ||
                FindLiveEntry(id)==null) return;
            try
            {
                if (action == "bank")
                {
                    string documents = isolated ? Path.Combine(root,"fixture-documents") :
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    using (var picker = new OpenFileDialog {
                        Filter="레볼라이트 완료 기록 뱅크|RLO8D26WCampaign.SC2Bank",
                        Title="완료 기록 뱅크 연결",
                        InitialDirectory=Path.Combine(documents,"StarCraft II","Accounts")
                    })
                    {
                        if (picker.ShowDialog(this)!=DialogResult.OK) return;
                        if(busy||hubProgressActive||distributionView.DownloadInProgress||
                            FindLiveEntry(id)==null)return;
                        // Existing validated reader supports this bank format only.
                        activity.LinkBank(id,picker.FileName);
                    }
                }
                else if (action == "new-run")
                {
                    var record = activity.Snapshot(id);
                    if (!record.needsReview || String.IsNullOrWhiteSpace(record.bankPath)) return;
                    // Explicit in-theme confirmation is required before this message is sent.
                    activity.ConfirmNewRun(id);
                }
                else return;
                installedView.UpdateRecordSummary();
                await PushLiveHubData();
                if (hubWeb != null && hubWeb.CoreWebView2 != null)
                    await hubWeb.ExecuteScriptAsync("window.HangarFeatures.openRecord("+
                        "window.UiLab.getCampaigns().find(function(x){return x.id==="+
                        Data.Json.Serialize(id)+";}) )");
            }
            catch (Exception error) { status.Text="플레이 기록 처리 실패 · "+error.Message; }
        }
        internal static bool IsHubDocument(string value)
        {
            return IsLocalDocument(value,"/index.html");
        }
        static bool IsLocalDocument(string value,string path)
        {
            Uri source;
            return Uri.TryCreate(value, UriKind.Absolute, out source) &&
                source.Scheme == "https" && source.Host == "hangar-live.test" && source.IsDefaultPort &&
                source.AbsolutePath == path && String.IsNullOrEmpty(source.UserInfo);
        }
        internal static bool TrustedLocalMessage(string sender,string current,string path)
        {
            if(!IsLocalDocument(sender,path)||!IsLocalDocument(current,path))return false;
            // Compare the complete URI, not Uri.Equals (which ignores fragments).
            // A delayed message from a different document is not a command.
            return String.Equals(new Uri(sender).AbsoluteUri,new Uri(current).AbsoluteUri,StringComparison.Ordinal);
        }
        internal static string ReadLocalCommand(Func<string> read,int maximum)
        {
            try
            {
                string command=read();
                return String.IsNullOrEmpty(command)||command.Length>maximum?null:command;
            }
            catch(ArgumentException){return null;}
            catch(InvalidOperationException){return null;}
            catch(System.Runtime.InteropServices.COMException){return null;}
        }
        // Navigation/read-only browsing and cancellation remain usable.
        // Persisted settings, campaign mutations and Bank repair must not
        // race a launch/installation progress window, even if busy is false.
        internal static bool HubCommandBlockedDuringWork(string command)
        {
            if(String.IsNullOrEmpty(command))return false;
            return command=="import-zip"||command=="import-drop"||
                command=="app-update-install"||command=="app-update-ignore"||
                command=="preset-import"||
                new[]{"play:","theme:","manage-action:","manage-final:",
                    "host-setting-action:","host-setting-toggle:",
                    "host-setting-save-modes:","host-setting-draft-global:",
                    "host-setting-slot-mode:","host-setting-apply-mode:",
                    "host-setting-mode-scope:","record-action:","dedicated-clear:",
                    "preset-save:","preset-delete:"}.Any(prefix=>
                        command.StartsWith(prefix,StringComparison.Ordinal));
        }
        async void LiveHubMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if(e==null)return;
            TraceCase20Launch("LiveHubMessage entered senderCore="+
                (hubWeb!=null&&hubWeb.CoreWebView2!=null&&Object.ReferenceEquals(sender,hubWeb.CoreWebView2))+
                " currentHome="+(currentPage==homePage)+" failed="+hubFailed+
                " shuttingDown="+hubShuttingDown+" disposed="+IsDisposed+
                " webDisposed="+(hubWeb==null||hubWeb.IsDisposed)+
                    " source="+(e==null?"<null>":Case20TraceSource(e.Source)));
            if (hubFailed || currentPage != homePage || hubShuttingDown || IsDisposed || Disposing || hubWeb == null || hubWeb.IsDisposed) return;
            // Only accept OS File objects from the local, host-owned game UI.
            // Arbitrary JS path strings must never become import targets.
            var core=hubWeb.CoreWebView2;
            if (core==null||!Object.ReferenceEquals(sender,core)||!TrustedLocalMessage(e.Source,core.Source,"/index.html"))
            {
                TraceCase20Launch("LiveHubMessage rejected core="+(core!=null)+
                    " senderMatch="+(core!=null&&Object.ReferenceEquals(sender,core))+
                    " trusted="+(core!=null&&TrustedLocalMessage(e.Source,core.Source,"/index.html"))+
                    " current="+(core==null?"<null>":Case20TraceSource(core.Source)));
                return;
            }
            string command=ReadLocalCommand(e.TryGetWebMessageAsString,32768);
            if(command==null)return;
            TraceCase20Launch("LiveHubMessage accepted command="+Case20TraceCommand(command));
            if(command.StartsWith("play:",StringComparison.Ordinal))
                TraceCase20Launch("WebMessage play command="+Case20TraceCommand(command)+" progress="+
                    hubProgressActive+" busy="+busy);
            if(hubProgressActive&&HubCommandBlockedDuringWork(command))
            {
                if(command.StartsWith("play:",StringComparison.Ordinal))
                    TraceCase20Launch("WebMessage play blocked by hubProgressActive");
                status.Text="진행 중인 작업을 마친 뒤 적용·설치·변경을 사용할 수 있습니다.";
                return;
            }
            try {
            if (command.StartsWith("theme:",StringComparison.Ordinal))
            {
                var theme = command.Substring(6);
                if (LiveTheme.Modes.Any(c => c.Id == theme))
                    ChangeLiveTheme(LiveTheme.Resolve(theme));
            }
            else if(command.StartsWith("native-colors:",StringComparison.Ordinal))
            {
                ApplyHubDialogPalette(Data.Json.Deserialize<HubDialogPalette>(command.Substring(14)));
            }
            else if(command.StartsWith("dedicated-clear:",StringComparison.Ordinal))ToggleDedicatedClear(FindLiveEntry(command.Substring(16)));
            else if (command.StartsWith("archive-rect:",StringComparison.Ordinal))
            {
                try { ShowHubEmbeddedArchive(Data.Json.Deserialize<HubEmbeddedRect>(command.Substring(13))); }
                catch (Exception error) { status.Text = "아카이브 화면 배치 실패 · " + error.Message; }
            }
            else if (command == "archive-hide") HideHubEmbeddedArchive();
            else if (command == "archive-suspend")
            {
                hubArchiveSuspendedByIntro = true;
                HideHubEmbeddedArchive();
            }
            else if (command == "archive-resume")
                hubArchiveSuspendedByIntro = false;
            else if (command == "archive-back") archiveView.TryGoBack();
            else if (command == "archive-home")
            {
                hubPendingArchiveId=null;hubPendingArchiveReviews=false;
                archiveView.HomeFromHub();
            }
            else if (command == "archive-support")
            {
                await OpenHubArchiveSupportAsync(archiveView.SupportFromHub,ShowHubEmbeddedArchive);
            }
            else if (command == "work-cancel")
            {
                if (!hubProgressActive) return;
                if(ccmLaunchProgress!=null)ccmLaunchProgress.RequestCancel(false);
                if (hubWorkCancellation != null && !hubWorkCancellation.IsCancellationRequested)
                    {hubWorkCancellation.Cancel();UpdateHubWorkState();}
                else if (hubWorkCancellation==null && hubExternalCancel != null) hubExternalCancel();
            }
            else if(command.StartsWith("work-window-state:",StringComparison.Ordinal))
                ShowHubWorkWindow(command.Substring("work-window-state:".Length));
            else if(command=="work-window-hide")CloseHubWorkWindow();
            else if (command == "archive-reload") archiveView.RefreshFromHub();
            else if (command == "archive-external") archiveView.ExternalFromHub();
            else if (command.StartsWith("archive-detail:",StringComparison.Ordinal))
                OpenHubArchiveDetail(command.Substring(15));
            else if (command.StartsWith("review-campaign:",StringComparison.Ordinal))
                OpenHubArchiveDetail(command.Substring("review-campaign:".Length),true);
            else if (command.StartsWith("recommend-campaign:",StringComparison.Ordinal))
                await RecommendHubCampaign(command.Substring("recommend-campaign:".Length));
            else if (command.StartsWith("layout-save:",StringComparison.Ordinal))
                SaveHubLayouts(command.Substring(12));
            else if (command=="preset-request") await PushHubPresetLibrary();
            else if (command.StartsWith("preset-save:",StringComparison.Ordinal))
                await SaveHubCustomPreset(command.Substring("preset-save:".Length));
            else if (command.StartsWith("preset-export:",StringComparison.Ordinal))
                await ExportHubCustomPreset(command.Substring("preset-export:".Length));
            else if (command=="preset-import") await ImportHubCustomPreset();
            else if (command.StartsWith("preset-export-stored:",StringComparison.Ordinal))
                await ExportStoredHubPreset(command.Substring("preset-export-stored:".Length));
            else if (command.StartsWith("preset-delete:",StringComparison.Ordinal))
                await DeleteStoredHubPreset(command.Substring("preset-delete:".Length));
            else if (command == "editor-open") OpenHubEditor();
            else if (command == "editor-close") CloseHubEditor();
            else if (command.StartsWith("editor-state:",StringComparison.Ordinal))
            {
                try {
                    hubEditorState = Data.Json.Serialize(Data.Json.DeserializeObject(command.Substring(13)));
                    if (hubEditorReady && hubEditorWeb != null && hubEditorWeb.CoreWebView2 != null)
                        hubEditorWeb.CoreWebView2.PostWebMessageAsJson(hubEditorState);
                }
                catch (Exception error) { System.Diagnostics.Trace.WriteLine("Editor state: "+error.Message); }
            }
            else if (command == "settings-request") { await PushHubHostSettings(); }
            else if (command == "host-setting-before-navigation")
                await ConfirmHubModeNavigation();
            else if (command.StartsWith("host-setting-save-modes:",StringComparison.Ordinal))
                await SaveHubApplyModeDraft(command.Substring("host-setting-save-modes:".Length),false);
            else if (command.StartsWith("host-setting-draft-global:",StringComparison.Ordinal))
                await StageHubGlobalApplyMode(command.Substring("host-setting-draft-global:".Length));
            else if (command.StartsWith("host-setting-slot-mode:",StringComparison.Ordinal))
            {
                var parts=command.Substring("host-setting-slot-mode:".Length).Split(':');
                if(parts.Length==2)
                {
                    string label=parts[0]=="wol"?"자유의 날개(WoL)":parts[0]=="hots"?"군단의 심장(HotS)":
                        parts[0]=="lotv"?"공허의 유산(LotV)":parts[0]=="nco"?"노바 비밀 작전(Nova)":null;
                    if(label!=null)await ConfigurePendingCampaignSlotMode(parts[0],label,parts[1]);
                }
            }
            else if (command.StartsWith("host-setting-apply-mode:",StringComparison.Ordinal))
                SetHubGlobalApplyMode(command.Substring("host-setting-apply-mode:".Length));
            else if (command.StartsWith("host-setting-mode-scope:",StringComparison.Ordinal))
                SetHubApplyModeScope(command.Substring("host-setting-mode-scope:".Length));
            else if (command.StartsWith("host-setting-action:",StringComparison.Ordinal))
                ActivateHubSetting(command.Substring(20));
            else if (command.StartsWith("host-setting-toggle:",StringComparison.Ordinal))
            {
                var parts = command.Substring(20).Split(':');
                if (parts.Length == 2 && (parts[1]=="0" || parts[1]=="1"))
                {
                    bool value = parts[1]=="1";
                    if (parts[0]=="confirm") applyConfirmation.Checked=value;
                    else if (parts[0]=="auto-apply") autoApplyAfterInstall.Checked=value;
                    else if (parts[0]=="auto-launch") autoLaunchAfterInstall.Checked=value;
                    else if (parts[0]=="auto-remove") autoRemovePreviousVersions.Checked=value;
                    else if (parts[0]=="auto-delete-zip") autoDeleteDownloadedZip.Checked=value;
                    await PushHubHostSettings();
                }
            }
            else if (command.StartsWith("manage-action:",StringComparison.Ordinal))
            {
                var parts = command.Substring(14).Split(new[] {':'},2);
                if (parts.Length == 2) PerformHubManageAction(parts[0],parts[1]);
            }
            else if(command.StartsWith("manage-prepare:",StringComparison.Ordinal))
            {
                var parts=command.Substring(15).Split(new[]{':'},2);
                if(parts.Length==2)PushHubManageChoices(parts[0],parts[1]);
            }
            else if(command.StartsWith("manage-final:",StringComparison.Ordinal))
                PerformHubManageFinal(command.Substring(13));
            else if (command.StartsWith("record-action:",StringComparison.Ordinal))
            {
                var parts = command.Substring(14).Split(new[] {':'},2);
                if (parts.Length == 2) PerformHubRecordAction(parts[0],parts[1]);
            }
            else if (command == "open-archive")
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('archive')");
            else if (command == "open-youtube")
            {
                try { System.Diagnostics.Process.Start("https://www.youtube.com/@deadsignalcinema"); }
                catch (Exception error) { status.Text = "유튜브 채널 열기 실패 · " + error.Message; }
            }
            else if (command == "open-screenshots")
            {
                try {
                    string folder=Path.Combine(library.CcmSaveDocuments,"StarCraft II","Screenshots");
                    if (!Directory.Exists(folder)) AppDialog.Info(this,"스타2에서 스크린샷을 저장하면 이 폴더가 생성됩니다.","스크린샷 폴더");
                    else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute=true });
                }
                catch(Exception error) { Error(error); }
            }
            else if(command=="app-update-ignore"&&availableAppUpdate!=null) {
                declinedAppUpdateVersion=availableAppUpdate.version;
            ResetOwnedArtifact.WriteJson(Path.Combine(hubProfileRoot,"ignored-app-update.json"),declinedAppUpdateVersion,"update-dismissal");
                updateOffer.Visible=false;PushHubUpdateNotice();
            }
            else if(command=="app-update-install"&&availableAppUpdate!=null&&!busy) {
                await CheckAppUpdate(true,availableAppUpdate);
            }
            else if (command == "open-notifications") OpenHubNotifications();
            else if (command == "open-installed")
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('wol')");
            else if (command == "open-dedicated")
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('dedicated')");
            else if (command == "open-nova")
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('nova')");
            else if (command == "open-settings")
                await hubWeb.ExecuteScriptAsync("window.UiLab.setView('settings')");
            else if (command.StartsWith("settings:",StringComparison.Ordinal))
            {
                if (uiLook == null) return;
                var setting = command.Substring("settings:".Length);
                if (setting == "work-browse:1") uiLook.Value.browseWhileWorking = true;
                else if (setting == "work-browse:0") uiLook.Value.browseWhileWorking = false;
                else if (setting == "motion:1") uiLook.Value.reducedMotion = true;
                else if (setting == "motion:0") uiLook.Value.reducedMotion = false;
                else if (setting == "contrast:1") uiLook.Value.highContrast = true;
                else if (setting == "contrast:0") uiLook.Value.highContrast = false;
                else if (setting == "hide-themes:1") uiLook.Value.hideThemeButtons = true;
                else if (setting == "hide-themes:0") uiLook.Value.hideThemeButtons = false;
                else if (setting == "hide-top:1") uiLook.Value.hideTopSummary = true;
                else if (setting == "hide-top:0") uiLook.Value.hideTopSummary = false;
                else if (setting == "all-campaigns-only:1") uiLook.Value.allCampaignsOnly = true;
                else if (setting == "all-campaigns-only:0") uiLook.Value.allCampaignsOnly = false;
                else return;
                uiLook.Save();
                UpdateHubWorkState();
            }
            else if (command == "import-zip") { if (!busy) ImportLocal(null); }
            else if (command == "import-drop") ReceiveLiveHubZipDrop(e);
            else if (command.StartsWith("play:",StringComparison.Ordinal))
            {
                TraceCase20Launch("WebMessage dispatch OpenLiveEntry");
                OpenLiveEntry(command.Substring(5),true);
            }
            else if (command.StartsWith("manage:",StringComparison.Ordinal)) OpenLiveEntry(command.Substring(7),false);
            else if (command.StartsWith("favorites:",StringComparison.Ordinal))
            {
                try
                {
                    var ids = Data.Json.Deserialize<List<string>>(command.Substring(10));
                    if (ids == null || ids.Count > 512) return;
                    var allowed = new HashSet<string>(LiveEntries().Select(c => c.id),StringComparer.OrdinalIgnoreCase);
                    ids = ids.Where(x => !String.IsNullOrWhiteSpace(x) && x.Length <= 128 && allowed.Contains(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if(!hubFavoritesObserved)throw new IOException("즐겨찾기 원본을 아직 확인하지 못했습니다.");
                    hubFavoritesProof=Library.WriteBoundJson(hubFavoritesFile,ids,hubFavoritesProof);
                }
                catch (Exception error) { status.Text = "작전실 즐겨찾기를 저장하지 못했습니다 · " + error.Message; }
            }
            else if (command.StartsWith("hidden-campaigns:",StringComparison.Ordinal))
            {
                try {
                    var ids=Data.Json.Deserialize<List<string>>(command.Substring("hidden-campaigns:".Length));
                    if(ids==null || ids.Count>512)throw new InvalidDataException("숨김 캠페인 목록이 너무 큽니다.");
                    ids=ids.Where(id=>!String.IsNullOrWhiteSpace(id)&&id.Length<=128&&
                        !id.Any(char.IsControl)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if(!hubHiddenObserved)throw new IOException("숨김 목록 원본을 아직 확인하지 못했습니다.");
                    hubHiddenProof=Library.WriteBoundJson(hubHiddenCampaignsFile,ids,hubHiddenProof);
                }
                catch(Exception error){ status.Text="숨김 캠페인 목록을 저장하지 못했습니다 · "+error.Message; }
            }
            } catch(Exception error) { if(!hubShuttingDown && !IsDisposed && !Disposing)Error(error); }
        }
        async void ReceiveLiveHubZipDrop(CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                if (busy || distributionView.DownloadInProgress)
                    throw new InvalidOperationException("다른 작업이 진행 중입니다. 완료 후 ZIP을 다시 드롭해 주세요.");
                var files = ZipDropTarget.WebZipFiles(e);
                status.Text = "드롭한 ZIP " + files.Length + "개를 검사하고 있습니다.";
                await ImportDropped(files);
                await PushLiveHubData();
            }
            catch (Exception error) { Error(error); }
        }
    }
}
