using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CampaignHangar
{
    public sealed class DistributionView : UserControl
    {
        readonly WebView2 web = new WebView2();
        readonly Label status = new Label();
        readonly ProgressBar downloadProgress = new ProgressBar();
        readonly string profile, downloads;
        internal CoreWebView2 ActiveCleanupBrowser {get{return IsDisposed||web.IsDisposed?null:web.CoreWebView2;}}
        readonly Func<string> downloadDirectory;
        readonly Func<Campaign,string,BulkCleanup.DownloadOwner,Task<bool>> completedDownloadImport;
        readonly Action returnArchive;
        readonly Action<Campaign> importLocal;
        readonly Action<string,Action> beginWork;
        readonly Action<WorkProgress> reportWork;
        readonly Action finishWork;
        readonly Func<bool> useFullscreen;
        Campaign campaign;
        string distributionUrl;
        CoreWebView2DownloadOperation activeDownload;
        Action cancelDownload;
        bool startingDownload,finishingDownload,importingDownload;
        Task initialization;
        public bool DownloadInProgress { get { return activeDownload != null||startingDownload||finishingDownload; } }
        internal bool DownloadOrImportInProgress {get{return DownloadInProgress||importingDownload;}}
        public bool TryGoBack()
        {
            if (web.CoreWebView2 == null || !web.CanGoBack) return false;
            web.GoBack(); return true;
        }
        internal DistributionView(string profileRoot, string storageRoot, Func<Campaign,string,BulkCleanup.DownloadOwner,Task<bool>> completedDownloadImport,
            Action returnArchive, Action<Campaign> importLocal, Func<string> downloadDirectory = null,
            Action<string,Action> beginWork = null, Action<WorkProgress> reportWork = null,
            Action finishWork = null, Func<bool> useFullscreen = null)
        {
            this.downloadDirectory = downloadDirectory;
            this.returnArchive = returnArchive; this.importLocal = importLocal;
            this.completedDownloadImport=completedDownloadImport;
            this.beginWork = beginWork; this.reportWork = reportWork;
            this.finishWork = finishWork; this.useFullscreen = useFullscreen;
            profile = Path.Combine(profileRoot, "distribution-browser"); downloads = Path.Combine(storageRoot, "downloads");
            Dock = DockStyle.Fill; BackColor = GlassTheme.Background;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            toolbar.Controls.Add(Button("아카이브로", delegate { this.returnArchive(); }));
            toolbar.Controls.Add(Button("받은 ZIP 가져오기", delegate { if (campaign != null) this.importLocal(campaign); }));
            toolbar.Controls.Add(Button("브라우저로 열기", delegate { if (DistributionPolicy.Https(distributionUrl)) Process.Start(distributionUrl); }));
            toolbar.Controls.Add(Button("다운로드 취소", delegate { if (cancelDownload != null) cancelDownload(); }));
            status.Dock = DockStyle.Fill; status.ForeColor = GlassTheme.Muted; status.Font = new Font("맑은 고딕", 10);
            web.Dock = DockStyle.Fill; web.DefaultBackgroundColor = GlassTheme.Background;
            downloadProgress.Dock = DockStyle.Fill; downloadProgress.Visible = false;
            layout.Controls.Add(toolbar, 0, 0); layout.Controls.Add(status, 0, 1);
            layout.Controls.Add(downloadProgress, 0, 2); layout.Controls.Add(web, 0, 3); Controls.Add(layout);
        }
        static Button Button(string text, EventHandler handler)
        {
            var button = new MetalButton { Text = text, AutoSize = true, Height = 44, Font = new Font("맑은 고딕", 10, FontStyle.Bold), Margin = new Padding(0, 4, 10, 0) };
            button.Click += handler; return button;
        }
        public async Task OpenAsync(Campaign target, string url)
        {
            bool official = OriginalTranslatorSource.AllowedBrowserUrl(target, url);
            if (!DistributionPolicy.DrivePage(url) && !official)
                throw new InvalidOperationException("앱 안에서 지원하는 원 배포처가 아닙니다.");
            if (DownloadOrImportInProgress) throw new InvalidOperationException("진행 중인 다운로드나 설치를 먼저 마쳐 주세요.");
            if (initialization == null) initialization = InitializeAsync();
            await initialization;
            campaign = target; distributionUrl = url;
            status.Text = official
                ? target.name + " · 제작자/번역자의 공식 배포처에서 ZIP을 받습니다. 검증 일치 시 격납고에서 직접 설치합니다.\n접근 제한은 우회하지 않으며, 기존 설치·Bank·Save를 임의로 교체하지 않습니다."
                : target.name + " · 배포처에서 ZIP을 선택해 다운로드하세요.\n로그인·접근 제한이 있으면 브라우저로 받은 뒤 ‘받은 ZIP 가져오기’를 사용하세요.";
            web.CoreWebView2.Navigate(url);
        }
        async Task InitializeAsync()
        {
            BrowserWorkPaths.PrepareProfile(profile,profile);
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            await web.EnsureCoreWebView2Async(environment);
            web.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            web.CoreWebView2.Settings.IsWebMessageEnabled = false;
            web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            web.CoreWebView2.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) { e.State = CoreWebView2PermissionState.Deny; };
            web.CoreWebView2.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
            {
                if (!DistributionPolicy.DrivePage(e.Uri) &&
                    !OriginalTranslatorSource.AllowedBrowserUrl(campaign, e.Uri))
                { e.Cancel = true; status.Text = "이 배포처 이동은 앱 안에서 지원하지 않습니다. 브라우저로 열기 또는 ZIP 가져오기를 사용하세요."; }
            };
            web.CoreWebView2.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
            {
                e.Handled = true;
                if (e.IsUserInitiated && DistributionPolicy.DrivePage(e.Uri)) web.CoreWebView2.Navigate(e.Uri);
                else status.Text = "새 창이 필요하면 ‘브라우저로 열기’를 사용하세요.";
            };
            web.CoreWebView2.DownloadStarting += StartDownload;
            web.CoreWebView2.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                if (!e.IsSuccess) status.Text = "배포처를 열지 못했습니다: " + e.WebErrorStatus + "\n접근 제한을 우회하지 않습니다. 브라우저로 받거나 ZIP을 가져와 주세요.";
            };
        }
        void StartDownload(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            e.Cancel = true;
            var operation = e.DownloadOperation;
            string filename = Path.GetFileName(e.ResultFilePath);
            // Direct download navigation may not change WebView2.Source before
            // DownloadStarting fires. The trusted Forge URL is matched exactly.
            string pageUrl = web.Source == null ? distributionUrl : web.Source.AbsoluteUri;
            bool official = campaign != null &&
                OriginalTranslatorSource.ExpectedDownload(campaign, pageUrl, operation.Uri, filename);
            if (campaign == null || DownloadOrImportInProgress ||
                (!DistributionPolicy.DriveDownload(pageUrl, operation.Uri, filename) && !official) ||
                operation.TotalBytesToReceive > DistributionPolicy.MaximumBytes)
            { status.Text = "등록된 드라이브 배포처의 ZIP만 받을 수 있습니다. 파일 크기 상한은 4GiB입니다."; return; }
            var context = campaign;
            startingDownload=true;
            bool approved;
            try{approved=AppDialog.Confirm(this, context.name + "\n" + filename +
                (official ? "\n\n번역자 공식 배포 ZIP을 받은 뒤 한국어 게임 파일 해시를 검증하고 전용 캠페인으로 설치합니다.\n다른 내용의 파일과 충돌하면 설치하지 않고 확인을 요청합니다. Bank·Save는 보존합니다."
                          : "\n\n이 ZIP을 받고 검증 후 캠페인 보관소에 등록할까요?\n설치 후 적용과 실행은 환경 설정을 따릅니다."),
                "배포 ZIP 받기", "ZIP 다운로드", "취소");}
            finally{startingDownload=false;}
            if(!approved||campaign!=context||IsDisposed||Disposing)return;
            string folder = Path.Combine(downloadDirectory == null ? downloads : downloadDirectory(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            string partial = Path.Combine(folder, "release.zip.partial"), complete = Path.Combine(folder, "release.zip");
            e.ResultFilePath = partial; e.Handled = true; e.Cancel = false; activeDownload = operation;
            bool stopRequested=false,handling=false;
            int resumes=0;
            Action stop=()=>{stopRequested=true;operation.Cancel();};
            cancelDownload=stop;
            downloadProgress.Visible = true; downloadProgress.Style = ProgressBarStyle.Marquee;
            if (beginWork != null) beginWork(context.name + " · 배포 ZIP 다운로드",stop);
            WorkDialog progressWindow = null;
            if (useFullscreen == null || !useFullscreen())
            {
                progressWindow = new WorkDialog(context.name + " · ZIP 다운로드", stop);
                progressWindow.Show(FindForm());
            }
            EventHandler<object> progress = null, changed = null;
            progress = delegate
            {
                if (operation.BytesReceived > DistributionPolicy.MaximumBytes) { status.Text = "4GiB 상한을 초과해 다운로드를 취소했습니다."; stop(); }
                else
                {
                    ulong total = operation.TotalBytesToReceive.GetValueOrDefault();
                    downloadProgress.Style = total > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
                    if (total > 0) downloadProgress.Value = (int)Math.Min(100, operation.BytesReceived * 100.0 / total);
                    status.Text = context.name + " · " + (operation.BytesReceived / 1048576) + " MB 받음" +
                        (total > 0 ? " / " + (total / 1048576) + " MB" : " · 전체 크기 확인 중");
                    var measured = new WorkProgress("배포 ZIP 다운로드 중",
                        (long)operation.BytesReceived,(long)total,true);
                    if (reportWork != null) reportWork(measured);
                    if (progressWindow != null && !progressWindow.IsDisposed)
                        progressWindow.UpdateProgress(measured);
                }
            };
            changed = async delegate
            {
                if (operation.State == CoreWebView2DownloadState.InProgress||handling) return;
                handling=true;
                try
                {
                // Only WebView2's own supported continuation of a transient
                // network interruption; never retry explicit cancel, policy,
                // certificate, security, or content errors.
                while(!stopRequested&&!IsDisposed&&!Disposing&&
                    operation.State==CoreWebView2DownloadState.Interrupted&&
                    CanResumeDownload(operation.InterruptReason,resumes,operation.CanResume))
                {
                    resumes++;
                    try{operation.Resume();}
                    catch(Exception){break;}
                    status.Text=context.name+" · 중단된 다운로드 다시 연결 중";
                    await Task.Delay(500);
                }
                if(operation.State==CoreWebView2DownloadState.InProgress)return;
                operation.BytesReceivedChanged -= progress; operation.StateChanged -= changed;
                cancelDownload=null;
                downloadProgress.Visible = false;
                if (progressWindow != null && !progressWindow.IsDisposed) progressWindow.Finish();
                try
                {
                if (stopRequested||operation.State != CoreWebView2DownloadState.Completed)
                { status.Text = "다운로드 미완료 · " + operation.InterruptReason + "\n부분 파일은 보존했으며 설치하지 않았습니다."; return; }
                try
                {
                    status.Text = context.name + " · ZIP 검증·등록 중…";
                    long received=checked((long)operation.BytesReceived);
                    long declared=checked((long)operation.TotalBytesToReceive.GetValueOrDefault());
                    var source=official?OriginalTranslatorSource.For(context):null;
                    if(source!=null&&source.VerifiedBytes>0&&declared>0&&declared!=source.VerifiedBytes)
                        throw new InvalidDataException("공식 ZIP의 다운로드 크기가 다릅니다.");
                    bool registered=await CompleteBrowserDownload(context,partial,complete,received,
                        source!=null&&source.VerifiedBytes>0?source.VerifiedBytes:declared,
                        source==null?null:source.VerifiedSha256);
                    status.Text = !registered?"ZIP은 보존했습니다. 설치 또는 등록을 완료하지 않았습니다.":
                        official ? context.name + " · 공식 원본 검증·설치 완료" :
                        context.name + " · 보관소 등록 완료";
                }
                catch (Exception error)
                {
                    status.Text = "등록 실패 · " + error.Message + "\n다운로드 원본은 보존했습니다.";
                    AppDialog.Info(this, status.Text, "다운로드 완료 · 보관소 등록 실패");
                }
                }
                finally {activeDownload=null;if (finishWork != null) finishWork(); }
                }
                finally{handling=false;}
            };
            operation.BytesReceivedChanged += progress; operation.StateChanged += changed;
        }
        internal async Task<bool> CompleteBrowserDownload(Campaign context,string partial,string complete,
            long received,long expected,string sha)
        {
            finishingDownload=true;
            activeDownload=null;
            BulkCleanup.DownloadOwner receipt;
            try
            {
                receipt=await Task.Run(()=>Data.PublishCompletedBrowserZip(partial,complete,received,
                    expected,sha,System.Threading.CancellationToken.None));
            }
            finally {finishingDownload=false;}
            importingDownload=true;
            try {return await completedDownloadImport(context,complete,receipt);}
            finally {importingDownload=false;}
        }
        internal static bool CanResumeDownload(CoreWebView2DownloadInterruptReason reason,int attempts,bool canResume)
        {
            return canResume&&attempts>=0&&attempts<2&&
                (reason==CoreWebView2DownloadInterruptReason.NetworkFailed||
                reason==CoreWebView2DownloadInterruptReason.NetworkTimeout||
                reason==CoreWebView2DownloadInterruptReason.NetworkDisconnected||
                reason==CoreWebView2DownloadInterruptReason.NetworkServerDown);
        }
    }
}
