using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CampaignHangar
{
    internal sealed class ArchiveRecommendationResult
    {
        public bool ok { get; set; }
        public bool duplicate { get; set; }
        public int? count { get; set; }
        public string error { get; set; }
    }
    public sealed class ArchiveView : UserControl
    {
        readonly WebView2 web = new WebView2();
        readonly Label message = new Label();
        readonly Button setup = new MetalButton();
        readonly ToolTip tips = new ToolTip { InitialDelay = 350, ReshowDelay = 100, AutoPopDelay = 5000 };
        readonly FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 6, 0, 0) };
        TableLayoutPanel archiveLayout;
        readonly string profile;
        internal CoreWebView2 ActiveCleanupBrowser {get{return IsDisposed||web.IsDisposed?null:web.CoreWebView2;}}
        readonly bool online;
        readonly Func<string, string, Task<bool>> requestDownload;
        readonly Func<string[], Task> importDropped;
        readonly Func<string> dedicatedClientState;
        bool routing;
        bool embeddedInHub;
        ulong latestNavigation;
        Task initialization;
        string startupArchiveTarget=Data.Site;
        // Development-only synthetic browser startup fixture. The actual
        // public navigation methods are exercised without showing a window,
        // loading a real page, or touching the user's WebView profile.
        bool ArchiveBrowserReady
        {
            get {
                return web.CoreWebView2 != null;
            }
        }
        void NavigateArchiveTarget(string url)
        {
            if(IsDisposed)return;
            if(web.CoreWebView2!=null)
                web.CoreWebView2.Navigate(url);
        }
        readonly Stopwatch navigationWatch=new Stopwatch();
        internal long LastNavigationMilliseconds { get; private set; }
        public ArchiveView(string root, bool online, Func<string, string, Task<bool>> requestDownload = null, Func<string> dedicatedClientState = null, Func<string[], Task> importDropped = null)
        {
            this.online = online; this.requestDownload = requestDownload; profile = Path.Combine(root, "archive-browser");
            this.dedicatedClientState = dedicatedClientState;
            this.importDropped = importDropped;
            Dock = DockStyle.Fill; BackColor = GlassTheme.Background;
            var layout = archiveLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            toolbar.Controls.Add(ActionButton("뒤로", "back", delegate { if (web.CoreWebView2 != null && web.CanGoBack) web.GoBack(); }));
            toolbar.Controls.Add(ActionButton("홈", "home", delegate { HomeFromHub(); }));
            toolbar.Controls.Add(ActionButton("새로고침", "refresh", delegate { RefreshFromHub(); }));
            toolbar.Controls.Add(ActionButton("브라우저로 열기", "external", delegate { OpenExternal(web.Source == null ? Data.Site : web.Source.AbsoluteUri); }));
            Disposed += delegate { tips.Dispose(); };
            setup.Text = "WebView2 설치"; setup.Size = new Size(180, 42); setup.Visible = false;
            setup.Click += async delegate
            {
                setup.Enabled = false;
                try
                {
                    if (await ArchiveRuntime.InstallAsync(this)) { initialization = null; await OpenAsync(); }
                }
                catch (Exception error) { message.Text = "설치 실패: " + error.Message; }
                finally { setup.Enabled = true; }
            };
            toolbar.Controls.Add(setup); layout.Controls.Add(toolbar, 0, 0);
            var content = new Panel { Dock = DockStyle.Fill, BackColor = GlassTheme.Background };
            // The host owns local ZIP imports. A scoped DOM drop handler passes
            // OS File objects to the same importer, rather than navigating to ZIPs.
            web.AllowExternalDrop = importDropped != null;
            web.Dock = DockStyle.Fill; web.DefaultBackgroundColor = GlassTheme.Background; web.Visible = false;
            message.Dock = DockStyle.Fill; message.TextAlign = ContentAlignment.MiddleCenter; message.ForeColor = GlassTheme.Muted;
            message.Font = new Font("맑은 고딕", 12); message.Text = "아카이브를 불러오는 중입니다.";
            content.Controls.Add(web); content.Controls.Add(message); layout.Controls.Add(content, 0, 1);
            Controls.Add(layout);
        }
        Button ActionButton(string text, string icon, EventHandler action)
        {
            var button = new MetalButton { Text = text, AccessibleName = text, AccessibleRole = AccessibleRole.PushButton,
                IconName = icon, Size = new Size(48, 48), Margin = new Padding(0, 0, 10, 0) };
            tips.SetToolTip(button, text);
            button.Click += action; return button;
        }
        public static bool InternalUrl(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.Host == new Uri(Data.Site).Host && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo);
        }
        internal static bool TrustedArchiveMessage(string sender,string current)
        {
            return InternalUrl(sender)&&InternalUrl(current)&&
                String.Equals(new Uri(sender).AbsoluteUri,new Uri(current).AbsoluteUri,StringComparison.Ordinal);
        }
        static void OpenExternal(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo)) return;
            Process.Start(uri.AbsoluteUri);
        }
        void ExternalLink(string value, bool userInitiated)
        {
            Uri uri;
            if (!userInitiated || !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo)) return;
            if (AppDialog.Confirm(this, uri.AbsoluteUri +
                "\n\n이 외부 링크를 기본 브라우저로 열까요?",
                "외부 사이트", "브라우저로 열기", "취소")) OpenExternal(value);
        }
        async void RouteDistribution(string value, bool userInitiated)
        {
            try
            {
                await RouteArchiveLinkAsync(value,userInitiated,
                    web.Source==null?null:web.Source.AbsoluteUri,
                    async delegate {
                        string json=await web.ExecuteScriptAsync("document.querySelector('#detail-dialog[open] [data-save-campaign]')?.getAttribute('data-save-campaign') || null");
                        return Data.Json.Deserialize<string>(json);
                    },ExternalLink,RefreshDedicatedState);
            }
            catch (Exception error) { if(!IsDisposed)AppDialog.Info(this, "배포 자료를 연결하지 못했습니다.\n" + error.Message, "배포 연결 실패"); }
        }
        internal static bool RequiresManagedArchiveLink(string value)
        {
            string action,id;
            return Hangar.DedicatedAction(value,out action,out id) ||
                (DistributionPolicy.Https(value) &&
                    (Data.DirectZip(value)||DistributionPolicy.DrivePage(value)));
        }
        async Task RouteArchiveLinkAsync(string value,bool userInitiated,string source,
            Func<Task<string>> readCampaignId,Action<string,bool> external,Func<Task> refreshDedicated)
        {
            Uri target;
            if(IsDisposed||!userInitiated||routing||!InternalUrl(source)||
                !Uri.TryCreate(value,UriKind.Absolute,out target)||
                target.Scheme!="https"||!String.IsNullOrEmpty(target.UserInfo))return;
            routing=true;
            try
            {
                if(!RequiresManagedArchiveLink(value))
                {
                    // General web links must not wait for a DOM round trip,
                    // catalogue refresh, or dedicated-install state scan.
                    // Yield out of the WebView2 event callback before the
                    // existing external-link confirmation opens a modal.
                    await Task.Yield();
                    if(!IsDisposed)external(value,true);
                    return;
                }
                string campaignId=await readCampaignId();
                if(IsDisposed)return;
                if(requestDownload==null||!await requestDownload(value,campaignId))external(value,true);
                if(!IsDisposed)await refreshDedicated();
            }
            finally { routing = false; }
        }
        // Exercise the exact navigation routing method used by the actual
        // WebView2 events, but hold the installer callback behind a synthetic
        // catalogue-refresh gate. No live browser, dialogs or URLs are opened.
        async Task RefreshDedicatedState()
        {
            if (dedicatedClientState == null || web.CoreWebView2 == null || web.Source == null || !InternalUrl(web.Source.AbsoluteUri)) return;
            string state = dedicatedClientState().Replace("<", "\\u003c");
            await web.ExecuteScriptAsync("window.SC2DedicatedClient={installerVersion:" + DedicatedLibrary.InstallerVersion +
                ",installed:" + state + "};window.SC2RefreshDedicatedActions?.();");
        }
        public Task OpenAsync()
        {
            // Retry a failed environment startup, but never initialize a live
            // browser twice or attach its navigation handlers a second time.
            if(CanStartArchiveInitialization())
                initialization=InitializeAsync();
            return initialization;
        }
        bool CanStartArchiveInitialization()
        {
            return initialization==null||
                (!ArchiveBrowserReady&&(initialization.IsFaulted||initialization.IsCanceled));
        }
        async Task OpenArchiveTargetAsync(string url)
        {
            if(IsDisposed)return;
            if(!InternalUrl(url))throw new InvalidDataException("Invalid archive destination.");
            // The initial navigation is selected at dispatch time, not before
            // asynchronous WebView setup. All startup callers share one task.
            // Explicit page requests replace the destination; a generic
            // OpenAsync merely ensures the browser exists and never resets it.
            startupArchiveTarget=url;
            if(CanStartArchiveInitialization())
            {
                await OpenAsync();
                return;
            }
            var pending=initialization;
            if(!pending.IsCompleted)
            {
                await pending;
                return;
            }
            await pending;
            if(!IsDisposed&&ArchiveBrowserReady)NavigateArchiveTarget(url);
        }
        public bool TryGoBack()
        {
            if (web.CoreWebView2 == null || !web.CanGoBack) return false;
            web.GoBack(); return true;
        }
        // A single existing archive browser is reused inside the rich UI.
        // Native optimization mode can restore the original toolbar unchanged.
        internal void SetEmbeddedInHub(bool embedded)
        {
            if (archiveLayout == null) return;
            embeddedInHub = embedded;
            archiveLayout.RowStyles[0].Height = embedded ? 0 : 58;
            toolbar.Visible = !embedded;
            archiveLayout.PerformLayout();
            SyncEmbeddedSkipNavigation();
        }
        async void SyncEmbeddedSkipNavigation()
        {
            if (web.CoreWebView2 == null) return;
            try
            {
                // The archive site has a focus-only <a class="skip" href="#main">
                // link. Suppress it only in the embedded game-themed surface:
                // a persistent CSS rule also covers late DOM updates and
                // navigation. Remove the rule again in optimized/native mode
                // so the original website retains keyboard accessibility.
                await web.ExecuteScriptAsync(@"(function(embedded){
                    var id='campaign-hangar-embedded-skip-style';
                    var style=document.getElementById(id);
                    if(!embedded){if(style)style.remove();return;}
                    if(!style){
                      style=document.createElement('style');style.id=id;
                      style.textContent=`a.skip[href='#main'],a.skip[href^='#main-']{display:none!important;visibility:hidden!important;}`;
                      (document.head||document.documentElement).appendChild(style);
                    }
                })("+(embeddedInHub?"true":"false")+")");
            }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Embedded archive skip-link state: " + error.Message); }
        }
        internal async void HomeFromHub()
        {
            try{await OpenArchiveTargetAsync(Data.Site);}
            catch(Exception error){
                if(!IsDisposed){
                    message.Text="아카이브 초기화 실패: "+error.Message;
                    message.Visible=true;message.BringToFront();
                }
            }
        }
        internal Task SupportFromHub()
        {
            return OpenArchiveTargetAsync(Data.Site+"/support.html");
        }
        internal async void RefreshFromHub()
        {
            if (IsDisposed) return;
            try
            {
                if (web.CoreWebView2 == null) { await OpenAsync(); return; }
                if (initialization != null) await initialization;
                if (!IsDisposed && web.CoreWebView2 != null) web.Reload();
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    message.Text = "아카이브 초기화 실패: " + error.Message +
                        "\n위의 ‘브라우저로 열기’로 사이트를 볼 수 있습니다.";
                    message.Visible = true;
                    message.BringToFront();
                }
            }
        }
        internal void ExternalFromHub()
        {
            OpenExternal(web.Source == null ? Data.Site : web.Source.AbsoluteUri);
        }
        async Task InitializeAsync()
        {
            if (!online) { message.Text = "격리 UI 검사에서는 웹사이트를 열지 않습니다."; return; }
            if (!ArchiveRuntime.Installed())
            {
                setup.Visible = true; message.Text = "WebView2가 설치되지 않았습니다.\n위의 설치 버튼을 누르면 동의 후 Microsoft 공식 설치를 진행합니다.\n다른 캠페인 기능은 그대로 사용할 수 있습니다."; return;
            }
            try
            {
                BrowserWorkPaths.PrepareProfile(profile,profile);
                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                if (IsDisposed) return;
                await web.EnsureCoreWebView2Async(environment);
                web.CoreWebView2.Settings.AreHostObjectsAllowed = false;
                web.CoreWebView2.Settings.IsWebMessageEnabled = importDropped != null;
                web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                // Hide the Chromium hover URL at the bottom left without
                // intercepting anchor navigation, downloads, or back history.
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                if (importDropped != null)
                {
                    web.CoreWebView2.WebMessageReceived += async delegate(object sender, CoreWebView2WebMessageReceivedEventArgs e)
                    {
                        if (IsDisposed||web.IsDisposed||web.CoreWebView2==null||
                            !TrustedArchiveMessage(e.Source,web.CoreWebView2.Source)) return;
                        try
                        {
                            if (e.TryGetWebMessageAsString() != "import-drop") return;
                            await importDropped(ZipDropTarget.WebZipFiles(e));
                        }
                        catch (Exception error)
                        {
                            AppDialog.Info(this, "ZIP 가져오기 실패: " + error.Message, "파일 드롭 확인");
                        }
                    };
                    await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
                        (function(){
                          if(window!==window.top||location.origin!=="+Data.Json.Serialize(Data.Site)+@"||window.__hangarZipDrop)return;window.__hangarZipDrop=true;
                          var cue=null;
                          function isFiles(e){return !!(e.dataTransfer&&Array.prototype.indexOf.call(e.dataTransfer.types||[],'Files')>=0);}
                          function show(){
                            if(!cue){cue=document.createElement('div');cue.id='hangar-zip-drop-cue';
                              cue.style.cssText='position:fixed;inset:12px;z-index:2147483647;pointer-events:none;display:grid;place-items:center;background:rgba(5,16,28,.86);border:3px dashed #5cc7e8;border-radius:12px;color:white;font:bold 22px system-ui,sans-serif;text-align:center';
                              cue.textContent='캠페인 ZIP 설치 · 파일을 놓아주세요';document.documentElement.appendChild(cue);}
                            cue.style.display='grid';
                          }
                          function hide(){if(cue)cue.style.display='none';}
                          document.addEventListener('dragenter',function(e){if(isFiles(e)){e.preventDefault();show();}},true);
                          document.addEventListener('dragover',function(e){if(isFiles(e)){e.preventDefault();e.dataTransfer.dropEffect='copy';show();}},true);
                          document.addEventListener('dragleave',function(e){if(isFiles(e)&&!e.relatedTarget)hide();},true);
                          document.addEventListener('drop',function(e){
                            if(!e.isTrusted||!isFiles(e))return;e.preventDefault();e.stopImmediatePropagation();hide();
                            var dropped=Array.prototype.slice.call(e.dataTransfer.files||[]);
                            if(window.chrome&&chrome.webview&&chrome.webview.postMessageWithAdditionalObjects)
                              chrome.webview.postMessageWithAdditionalObjects('import-drop',dropped);
                          },true);
                        })();");
                }
                web.CoreWebView2.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) { e.State = CoreWebView2PermissionState.Deny; };
                web.CoreWebView2.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
                {
                    string action, id;
                    if (Hangar.DedicatedAction(e.Uri, out action, out id) || !InternalUrl(e.Uri) || Data.DirectZip(e.Uri))
                    { e.Cancel = true; RouteDistribution(e.Uri, e.IsUserInitiated); }
                    else {
                        latestNavigation = e.NavigationId;navigationWatch.Restart();
                        if(!web.Visible){message.Text="아카이브 서버 응답을 기다리는 중입니다. 화면 이동은 바로 사용할 수 있습니다.";message.Visible=true;}
                    }
                };
                web.CoreWebView2.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
                {
                    e.Handled = true;
                    string action, id;
                    if (Hangar.DedicatedAction(e.Uri, out action, out id)) RouteDistribution(e.Uri, e.IsUserInitiated);
                    else if (InternalUrl(e.Uri) && !Data.DirectZip(e.Uri)) web.CoreWebView2.Navigate(e.Uri);
                    else RouteDistribution(e.Uri, e.IsUserInitiated);
                };
                web.CoreWebView2.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e)
                {
                    e.Cancel = true; AppDialog.Info(this,
                        "이 다운로드는 앱의 자동 설치 지원 대상이 아닙니다.\n‘브라우저로 열기’에서 ZIP을 받은 뒤 ‘내 캠페인 → ZIP 가져오기’를 사용해 주세요.",
                        "지원되지 않는 다운로드");
                };
                web.CoreWebView2.DOMContentLoaded += async delegate(object sender, CoreWebView2DOMContentLoadedEventArgs e)
                {
                    if (e.NavigationId != latestNavigation) return;
                    LastNavigationMilliseconds=navigationWatch.ElapsedMilliseconds;
                    Trace.WriteLine("Archive DOM ready: "+LastNavigationMilliseconds+"ms");
                    ShowContent();
                    SyncEmbeddedSkipNavigation();
                    await RefreshDedicatedState();
                };
                web.CoreWebView2.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
                {
                    if (e.NavigationId != latestNavigation) return;
                    if (e.IsSuccess) { ShowContent(); SyncEmbeddedSkipNavigation(); }
                    else { message.Visible = true; message.Text = "아카이브를 열지 못했습니다: " + e.WebErrorStatus + "\n인터넷 연결을 확인하고 새로고침해 주세요."; message.BringToFront(); }
                };
                NavigateArchiveTarget(startupArchiveTarget);
            }
            catch (Exception error)
            {
                message.Text = "아카이브 초기화 실패: " + error.Message + "\n위의 ‘브라우저로 열기’로 사이트를 볼 수 있습니다.";
                throw;
            }
        }
        internal static string CampaignReviewUrl(Campaign item)
        {
            string url=Catalogue.DetailUrl(item);
            int hash=url.IndexOf('#');
            return url.Insert(hash<0?url.Length:hash,"&view=reviews");
        }
        public async Task OpenCampaignAsync(Campaign item, bool reviews = false)
        {
            // campaigns.html supports this deep link itself: it opens the
            // matching campaign, loads reviews and scrolls to the writing form.
            string url = reviews?CampaignReviewUrl(item):Catalogue.DetailUrl(item);
            await OpenArchiveTargetAsync(url);
        }
        async Task<string> AwaitBrowserAsyncResult(string promiseExpression)
        {
            if(web.CoreWebView2==null)throw new InvalidOperationException("아카이브 브라우저가 준비되지 않았습니다.");
            // WebView2.ExecuteScriptAsync does NOT await a JavaScript Promise:
            // an async IIFE returned "{}" instantly, falsely reporting an
            // unsuccessful vote even if the server had saved it. Attach an
            // in-page completion callback and poll only its settled result.
            // The expression (including any POST) is invoked EXACTLY ONCE.
            string token=Guid.NewGuid().ToString("N");
            string start=@"(function(){
                var key=RESULT_KEY;
                var bag=window.__hangarAsyncResponses||(window.__hangarAsyncResponses=Object.create(null));
                if(bag[key])return false;
                bag[key]={done:false};
                Promise.resolve(PROMISE_EXPRESSION).then(function(value){
                    bag[key]={done:true,value:value};
                },function(error){
                    bag[key]={done:true,value:{ok:false,error:String(error&&error.message||error)}};
                });
                return true;
            })()".Replace("RESULT_KEY",Data.Json.Serialize(token))
                .Replace("PROMISE_EXPRESSION",promiseExpression);
            var started=await web.ExecuteScriptAsync(start);
            if(!String.Equals(started,"true",StringComparison.Ordinal))
                throw new InvalidOperationException("추천 요청을 시작하지 못했습니다.");
            for(int attempt=0;attempt<250;attempt++)
            {
                string read=@"(function(){
                    var bag=window.__hangarAsyncResponses;
                    var item=bag&&bag[RESULT_KEY];
                    if(!item||!item.done)return null;
                    delete bag[RESULT_KEY];
                    return item.value;
                })()".Replace("RESULT_KEY",Data.Json.Serialize(token));
                string value=await web.ExecuteScriptAsync(read);
                if(!String.IsNullOrWhiteSpace(value)&&value!="null")
                    return value;
                await Task.Delay(100);
            }
            throw new TimeoutException("추천 응답을 확인하지 못했습니다. 다시 누르기 전에 아카이브의 오늘 추천 여부를 확인해 주세요.");
        }
        internal async Task<ArchiveRecommendationResult> RecommendCampaignAsync(string siteId, bool refreshOnSuccess = true)
        {
            if(!online) return new ArchiveRecommendationResult {ok=false,error="격리 검증에서는 실제 추천을 등록하지 않습니다."};
            if(String.IsNullOrWhiteSpace(siteId)||siteId.Length>128)
                throw new ArgumentException("추천할 사이트 캠페인을 확인할 수 없습니다.", "siteId");
            await OpenAsync();
            // Do not use a separate HTTP client: recommendation rate limits
            // depend on the actual archive browser's origin/session.
            bool ready=false;
            for(int i=0;i<40;i++) {
                if(web.CoreWebView2!=null && web.Source!=null && InternalUrl(web.Source.AbsoluteUri)) {
                    try {
                        var origin=Data.Json.Deserialize<string>(await web.ExecuteScriptAsync("location.origin"));
                        ready=String.Equals(origin,Data.Site,StringComparison.OrdinalIgnoreCase);
                    }catch(Exception e){Trace.WriteLine("Archive recommendation readiness: "+e.Message);}
                }
                if(ready)break;
                await Task.Delay(150);
            }
            if(!ready)throw new InvalidOperationException("아카이브 연결을 확인하지 못했습니다. 연결 후 다시 시도해 주세요.");
            var script=@"(async function(){
                try {
                    // The archive applies a per-campaign KST daily limit. Query
                    // its same-session record first so a second click can show
                    // the precise one-per-day message without sending a vote.
                    try {
                        var status=await fetch('/api/recommendations',{
                            credentials:'same-origin',signal:AbortSignal.timeout(8000)
                        });
                        if(status.ok){
                            var current=await status.json();
                            var day=new Date(Date.now()+9*3600000).toISOString().slice(0,10);
                            if(current.day===day&&Array.isArray(current.voted)&&
                               current.voted.includes(SITE_CAMPAIGN_ID))
                                return {ok:false,duplicate:true,
                                    error:'각 캠페인당 하루 한 번만 추천 가능합니다.'};
                        }
                    }catch(readError){
                        // POST still has the authoritative duplicate guard.
                    }
                    var response=await fetch('/api/recommendations',{
                        method:'POST',credentials:'same-origin',
                        headers:{'Content-Type':'application/json'},
                        body:JSON.stringify({campaignId:SITE_CAMPAIGN_ID}),
                        signal:AbortSignal.timeout(10000)
                    });
                    var payload=await response.json();
                    if(!response.ok){
                        var message=String(payload.error||'추천을 저장하지 못했습니다.');
                        return {ok:false,duplicate:/하루|이미.+추천|중복|한 번/.test(message),error:message};
                    }
                    return {ok:true,count:typeof payload.count==='number'?payload.count:null,error:null};
                } catch(error) {
                    return {ok:false,error:String(error&&error.message||'추천 연결에 실패했습니다.')};
                }
            })()".Replace("SITE_CAMPAIGN_ID",Data.Json.Serialize(siteId));
            string value=await AwaitBrowserAsyncResult(script);
            var result=Data.Json.Deserialize<ArchiveRecommendationResult>(value);
            if(result==null)throw new IOException("아카이브 추천 응답을 읽을 수 없습니다.");
            if(result.ok && refreshOnSuccess) {
                // The archive's own counters/rate-limit UI read their state
                // during page load; refresh those after a confirmed server vote.
                web.Reload();
            }
            return result;
        }
        void ShowContent()
        {
            message.Visible = false; web.Visible = true; web.BringToFront();
            SyncEmbeddedSkipNavigation();
        }
        internal async Task<string> GetDedicatedActionHrefAsync(string action)
        {
            if (action != "install" && action != "play") throw new ArgumentOutOfRangeException("action");
            string script = "(function(){var box=document.querySelector('#detail-dialog[open] [data-dedicated-actions]');" +
                "var a=box&&box.querySelector('a[href*=\\\"action=" + action + "\\\"]');" +
                "if(!a)return null;var r=a.getBoundingClientRect();if(r.width<=0||r.height<=0)return null;" +
                "return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2,href:a.getAttribute('href')});})()";
            string payload = Data.Json.Deserialize<string>(await web.ExecuteScriptAsync(script));
            if (String.IsNullOrEmpty(payload)) throw new InvalidOperationException("Dedicated action link is not visible: " + action);
            var point = Data.Json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(payload);
            double x = Convert.ToDouble(point["x"], CultureInfo.InvariantCulture);
            double y = Convert.ToDouble(point["y"], CultureInfo.InvariantCulture);
            string href = Convert.ToString(point["href"], CultureInfo.InvariantCulture);
            if (x < 0 || y < 0 || String.IsNullOrEmpty(href))
                throw new InvalidOperationException("Dedicated action link has invalid hit-test geometry or URL.");
            return href;
        }
        internal async Task CaptureDedicatedContent(string directory)
        {
            var screenshot = Data.Json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{\"format\":\"png\"}"));
            File.WriteAllBytes(Path.Combine(directory, "native-content.png"), Convert.FromBase64String((string)screenshot["data"]));
        }
    }
}
