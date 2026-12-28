using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CampaignHangar
{
    internal sealed class WorkWindowState
    {
        public string html { get; set; }
        public string theme { get; set; }
        public Dictionary<string,string> colors { get; set; }
        public HubEmbeddedRect rect { get; set; }
        public bool indeterminate { get; set; }
        public long workId { get; set; }
    }

    // An undecorated panel must still support ordinary Windows edge resizing
    // and moving; the thin native inset keeps hit testing outside WebView2.
    internal sealed class WorkProgressFrame : Form
    {
        const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDOWN = 0xA1;
        const int HTCLIENT = 1, HTCAPTION = 2;
        const int CornerRadiusAt96Dpi = 18;
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        internal WorkProgressFrame()
        {
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(6);
            ShowIcon = false;
            MaximizeBox = false;
            MinimizeBox = false;
        }

        // A CSS radius alone cannot remove the native square corners of this
        // independent window. Clip the actual HWND and refresh after resizing.
        void UpdateRoundedRegion()
        {
            if (IsDisposed || !IsHandleCreated || Width < 2 || Height < 2) return;
            int radius = Math.Min((int)Math.Round(CornerRadiusAt96Dpi * DeviceDpi / 96.0),
                Math.Min(Width, Height) / 2);
            using (var outline = GlassTheme.Round(new Rectangle(0, 0, Width, Height), radius))
            {
                var previous = Region;
                Region = new Region(outline);
                if (previous != null) previous.Dispose();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateRoundedRegion();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateRoundedRegion();
        }

        internal void BeginMove()
        {
            if (!IsHandleCreated || IsDisposed) return;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != WM_NCHITTEST || m.Result.ToInt64() != HTCLIENT ||
                WindowState != FormWindowState.Normal) return;
            long lparam = m.LParam.ToInt64();
            var p = PointToClient(new Point(unchecked((short)(lparam & 0xffff)),
                unchecked((short)((lparam >> 16) & 0xffff))));
            const int edge = 8;
            bool left = p.X < edge, right = p.X >= ClientSize.Width - edge;
            bool top = p.Y < edge, bottom = p.Y >= ClientSize.Height - edge;
            if (top && left) m.Result = new IntPtr(13);
            else if (top && right) m.Result = new IntPtr(14);
            else if (bottom && left) m.Result = new IntPtr(16);
            else if (bottom && right) m.Result = new IntPtr(17);
            else if (left) m.Result = new IntPtr(10);
            else if (right) m.Result = new IntPtr(11);
            else if (top) m.Result = new IntPtr(12);
            else if (bottom) m.Result = new IntPtr(15);
        }
    }

    public sealed partial class Hangar
    {
        WorkProgressFrame hubWorkWindow;
        WebView2 hubWorkWindowWeb;
        WorkWindowState hubWorkWindowState;
        long hubWorkWindowDismissedWorkId = -1;
        bool hubWorkWindowReady,hubWorkWindowClosing;
        string WorkWindowPreference {get{return Path.Combine(hubProfileRoot,"work-progress-window.json");}}

        void SaveWorkWindowGeometry()
        {
            var window=hubWorkWindow;
            if(window==null||window.IsDisposed||window.Disposing||!window.Visible||window.WindowState!=FormWindowState.Normal)return;
            try{WindowSize.Save(window,WorkWindowPreference);}
            catch(Exception error){if(!IsDisposed)status.Text="진행창 위치 저장 실패 · "+error.Message;}
        }
        void CloseHubWorkWindow()
        {
            // WebView messages, FormClosing and owner teardown can all request
            // closure during the same UI event. Close() dispatches callbacks
            // synchronously, so never dereference the mutable field *after*
            // that call. A previous release could throw NullReferenceException
            // in LiveHubMessage/work-window-hide while a close was in progress.
            if(hubWorkWindowClosing)return;
            hubWorkWindowClosing=true;
            WorkProgressFrame closing=hubWorkWindow;
            try{
                SaveWorkWindowGeometry();
                hubWorkWindow=null;hubWorkWindowWeb=null;hubWorkWindowReady=false;
                if(closing!=null&&!closing.IsDisposed){
                    closing.Close();
                    if(!closing.IsDisposed)closing.Dispose();
                }
            }finally{hubWorkWindowClosing=false;}
            if(hubWeb!=null&&!hubWeb.IsDisposed&&!hubWeb.Disposing&&hubWeb.CoreWebView2!=null)
            {
                try{hubWeb.ExecuteScriptAsync("window.UiLab&&UiLab.workWindowAttached(false)");}
                catch(ObjectDisposedException){}
                catch(InvalidOperationException){}
            }
        }
        void DismissHubWorkWindow()
        {
            // The small window may be closed without cancelling the real work.
            // Suppress only this operation's subsequent progress updates.
            if (hubWorkWindowState != null)
                hubWorkWindowDismissedWorkId = hubWorkWindowState.workId;
            CloseHubWorkWindow();
            if (hubWeb != null && !hubWeb.IsDisposed && hubWeb.CoreWebView2 != null)
                hubWeb.ExecuteScriptAsync("window.UiLab&&UiLab.dismissWorkWindow()");
        }
        // Earlier updater manifests intentionally omit progress.html because
        // this page is embedded in the EXE. WebView2 virtual-host mappings,
        // however, can fail to navigate to a resource that has no corresponding
        // on-disk file. Developer builds happen to retain that file, while
        // installed releases do not. Stage only this app-owned UI page and its
        // four local stylesheets under the writable UI profile; never write
        // into Program Files or add an unexpected member to old update ZIPs.
        string WorkPageFolder()
        {
            string bundled=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"assets","ui-hub");
            string bundledPage=Path.Combine(bundled,"progress.html");
            CcmSaveArchive.NoLinks(bundledPage);
            if(Data.CheckedAttributes(bundledPage).HasValue)
            {
                ReadWorkPageAsset(bundledPage);
                return bundled;
            }
            var assets=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            using(var embedded=typeof(Hangar).Assembly.GetManifestResourceStream("CampaignHangar.Progress"))
            {
                if(embedded==null)throw new InvalidDataException("내장 작업 진행창 HTML을 찾지 못했습니다.");
                using(var reader=new StreamReader(embedded,Encoding.UTF8,true))
                    assets.Add("progress.html",new UTF8Encoding(false).GetBytes(reader.ReadToEnd()));
            }
            foreach(string name in new[]{"ui.css","hub-features.css","ui-refinements.css","ui-usability.css"})
                assets.Add(name,ReadWorkPageAsset(Path.Combine(bundled,name)));
            var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var key=new StringBuilder();
            foreach(string name in new[]{"progress.html","ui.css","hub-features.css","ui-refinements.css","ui-usability.css"})
            {
                string sha=WorkPageHash(assets[name]);hashes.Add(name,sha);
                key.Append(name).Append(':').Append(sha).Append('\n');
            }
            string cache=Data.Under(hubProfileRoot,"work-window-page");
            string target=Data.Under(cache,"page-"+WorkPageHash(Encoding.UTF8.GetBytes(key.ToString())));
            CcmSaveArchive.NoLinks(target);
            if(!Data.CheckedAttributes(target).HasValue)
            {
                string stage=Data.Under(cache,".prepare-"+Guid.NewGuid().ToString("N"));
                Storage.InstallWorkScope scope=null;
                try
                {
                    scope=new Storage.InstallWorkScope(stage);
                    foreach(var asset in assets)
                    {
                        string path=Data.Under(stage,asset.Key);
                        scope.PrepareParent(path);
                        using(var file=BulkCleanup.CreateDownloadStaging(path))
                        {
                            bool recorded=false;
                            try
                            {
                                file.Write(asset.Value,0,asset.Value.Length);file.Flush(true);file.Position=0;
                                string actual=Data.HashOpen(file,System.Threading.CancellationToken.None);
                                if(actual!=hashes[asset.Key])throw new IOException("작업 진행창 캐시 확인값이 다릅니다.");
                                scope.RecordOpen(path,file,actual);recorded=true;
                            }
                            finally{if(!recorded)BulkCleanup.DiscardDownloadStaging(file);}
                        }
                    }
                    var proof=scope.CaptureRecordedTree();
                    scope.Dispose();
                    Storage.MoveRecordedInstallShape(proof.root,target,proof.hash,proof);
                    scope=null;
                }
                finally
                {
                    if(scope!=null)
                    {
                        try{scope.Cleanup();}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                        finally{scope.Dispose();}
                    }
                }
            }
            // Never refresh an unknown existing cache in place. It may be
            // externally edited or point at an unrelated physical file.
            using(var parents=new VerifiedRecycle.ParentPins(Data.Under(target,".cache-guard")))
            {
                int count=0;
                foreach(string path in Directory.EnumerateFileSystemEntries(Data.IoPath(target)))
                {
                    string name=Path.GetFileName(path);
                    string hash;
                    if(!hashes.TryGetValue(name,out hash)||WorkPageHash(ReadWorkPageAsset(Data.Under(target,name)))!=hash)
                        throw new IOException("작업 진행창 캐시가 변경되어 기존 자료를 보존합니다.");
                    count++;
                }
                if(count!=assets.Count)throw new IOException("작업 진행창 캐시 파일이 누락되었습니다.");
                parents.Verify();
            }
            return target;
        }
        static string WorkPageHash(byte[] bytes)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static byte[] ReadWorkPageAsset(string path)
        {
            CcmSaveArchive.NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var file=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new MemoryStream())
            {
                BulkCleanup.FileIdentity(file);
                if(file.Length>16L*1024*1024)throw new IOException("작업 진행창 캐시 크기 한도를 초과했습니다.");
                file.CopyTo(output);parents.Verify();return output.ToArray();
            }
        }
        async void ShowHubWorkWindow(string json)
        {
            if(!hubProgressActive||!CanShowHubWorkScreen())return;
            var state=Data.Json.Deserialize<WorkWindowState>(json);
            if(state==null||state.rect==null||String.IsNullOrEmpty(state.html)||
                state.html.Length>16000||state.rect.viewWidth<100||state.rect.viewHeight<100||
                state.rect.width<1||state.rect.height<1)return;
            if (state.workId == hubWorkWindowDismissedWorkId) return;
            hubWorkWindowState=state;
            if(hubWorkWindow!=null){
                if(hubWorkWindowReady&&hubWorkWindowWeb!=null&&!hubWorkWindowWeb.IsDisposed&&
                    hubWorkWindowWeb.CoreWebView2!=null)
                    hubWorkWindowWeb.CoreWebView2.PostWebMessageAsJson(json);
                return;
            }
            var window=new WorkProgressFrame {Text="커캠 격납고 · 작업 진행",AutoScaleMode=AutoScaleMode.None,
                StartPosition=FormStartPosition.Manual,MinimumSize=new Size(320,220),
                ShowInTaskbar=true,
                BackColor=GlassTheme.Background};
            hubWorkWindow=window;
            window.Icon=Icon;
            double scaleX=(double)hubWeb.ClientSize.Width/state.rect.viewWidth;
            double scaleY=(double)hubWeb.ClientSize.Height/state.rect.viewHeight;
            window.ClientSize=new Size(Math.Max(300,(int)Math.Round(state.rect.width*scaleX)),
                Math.Max(180,(int)Math.Round(state.rect.height*scaleY)));
            var origin=hubWeb.PointToScreen(new Point((int)Math.Round(state.rect.x*scaleX),
                (int)Math.Round(state.rect.y*scaleY)));
            WindowSize.Restore(window,new WindowPreference {
                left=origin.X,top=origin.Y,
                width=window.Width,height=window.Height});
            bool restoreWorkWindow=File.Exists(WorkWindowPreference);
            try{WindowSize.Restore(window,WorkWindowPreference);}
            catch(Exception error){status.Text="진행창 위치 복원 실패 · "+error.Message;}
            var web=new WebView2 {Dock=DockStyle.Fill,DefaultBackgroundColor=GlassTheme.Background};
            hubWorkWindowWeb=web;window.Controls.Add(web);
            window.ResizeEnd+=delegate{SaveWorkWindowGeometry();};
            window.FormClosing+=delegate(object sender,FormClosingEventArgs e){
                if(hubWorkWindowClosing||IsDisposed)return;
                e.Cancel=true;
                DismissHubWorkWindow();
            };
            try{
                await web.EnsureCoreWebView2Async(hubWeb.CoreWebView2.Environment);
                if(window.IsDisposed||hubWorkWindow!=window)return;
                var core=web.CoreWebView2;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.IsStatusBarEnabled=false;
                EmbeddedUi.Map(core,WorkPageFolder());
                core.AddWebResourceRequestedFilter("https://hangar-live.test/progress.html",CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested+=delegate(object sender,CoreWebView2WebResourceRequestedEventArgs e){
                    if(e.Request.Uri=="https://hangar-live.test/progress.html")
                        e.Response=core.Environment.CreateWebResourceResponse(
                            typeof(Hangar).Assembly.GetManifestResourceStream("CampaignHangar.Progress"),200,"OK",
                            "Content-Type: text/html; charset=utf-8");
                };
                core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                    if(e.Uri!="https://hangar-live.test/progress.html")e.Cancel=true;
                };
                core.FrameNavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){e.Cancel=true;};
                core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;e.Handled=true;};
                core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
                core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
                core.WebMessageReceived+=delegate(object sender,CoreWebView2WebMessageReceivedEventArgs e){
                    if(hubShuttingDown||IsDisposed||window.IsDisposed||hubWorkWindow!=window||
                        !TrustedLocalMessage(e.Source,core.Source,"/progress.html"))return;
                    string action=ReadLocalCommand(e.TryGetWebMessageAsString,32);
                    if(action==null)return;
                    if(action=="ready"){
                        hubWorkWindowReady=true;
                        core.PostWebMessageAsJson(Data.Json.Serialize(hubWorkWindowState));
                    }else if(action=="rendered"){
                        if(!window.Visible){
                            window.Show(this);
                            if(!restoreWorkWindow){
                                // Showing on another monitor finalizes the DPI-dependent window borders.
                                var clientOrigin=window.PointToScreen(Point.Empty);
                                WindowSize.Restore(window,new WindowPreference {
                                    left=window.Left+origin.X-clientOrigin.X,top=window.Top+origin.Y-clientOrigin.Y,
                                    width=window.Width,height=window.Height});
                            }
                        }
                        hubWeb.ExecuteScriptAsync("window.UiLab&&UiLab.workWindowAttached(true)");
                    }else if(action=="expand"){
                        hubWeb.ExecuteScriptAsync("window.UiLab&&UiLab.showWorkFullScreen()");
                    }else if(action=="close"){
                        DismissHubWorkWindow();
                    }else if(action=="move"){
                        window.BeginMove();
                    }else if(action=="cancel"&&hubProgressActive){
                        if(hubWorkCancellation!=null&&!hubWorkCancellation.IsCancellationRequested)hubWorkCancellation.Cancel();
                        else if(hubExternalCancel!=null)hubExternalCancel();
                    }
                };
                core.Navigate("https://hangar-live.test/progress.html");
            }catch(Exception error){
                if(window.IsDisposed||hubWorkWindow!=window)return;
                CloseHubWorkWindow();
                status.Text="별도 진행창을 열지 못했습니다 · "+error.Message;
            }
        }

    }
}
