using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CampaignHangar
{
    // CASE20: The creator download page remains inside Hangar. The user clicks
    // the original publisher's ZIP link, then Hangar checks every pinned ZIP
    // and returns the folder for its existing Korean patch install pipeline.
    // Browser navigation alone never installs anything.
    internal sealed class AuthorOriginalBrowser : ThemeForm
    {
        readonly Campaign item;
        readonly AuthorSourcePlan plan;
        readonly string folder, profile, preferredProfile;
        readonly WebView2 browser = new WebView2();
        readonly Label notice = new Label();
        readonly Label kicker = new Label();
        readonly FlowLayoutPanel requiredFiles = new FlowLayoutPanel();
        readonly ThemeProgressBar progress = new ThemeProgressBar();
        readonly TableLayoutPanel layout = new TableLayoutPanel();
        readonly MetalButton recoveryBrowser = new MetalButton();
        readonly MetalButton recoveryFolder = new MetalButton();
        readonly HashSet<string> verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource googleDownloadStop = new CancellationTokenSource();
        CoreWebView2DownloadOperation active;
        bool checking;
        internal string SelectedFolder { get; private set; }

        internal AuthorOriginalBrowser(Campaign item, AuthorSourcePlan plan, string storage)
        {
            if (item == null || plan == null || plan.originalZips == null || plan.originalZips.Count == 0)
                throw new ArgumentException("공식 다운로드 정보가 올바르지 않습니다.");
            this.item = item;
            this.plan = plan;
            string id = Regex.Replace(item.id ?? "", "[^a-zA-Z0-9_-]", "");
            if (String.IsNullOrWhiteSpace(id)) throw new InvalidDataException("캠페인 정보가 올바르지 않습니다.");
            folder = BrowserWorkPaths.NewDownloadFolder(storage, plan);
            preferredProfile=Data.Under(storage,"author-browser-profile");
            profile = BrowserWorkPaths.Profile(preferredProfile);

            Text = item.name + " · 공식 다운로드";
            ClientSize = new Size(1110, 800);
            MinimumSize = new Size(850, 620);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Padding = new Padding(14);
            BackColor = GlassTheme.Background;
            ForeColor = GlassTheme.Text;
            Font = new Font("맑은 고딕", 10f);

            layout.Dock = DockStyle.Fill;
            layout.Tag = TextLayout.ManualRows;
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.Padding = Padding.Empty;
            layout.BackColor = Color.Transparent;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 135));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,
                Math.Min(144, 18 + plan.originalZips.Count * 30)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var hero = new MetalPanel {
                Dock = DockStyle.Fill, Padding = new Padding(20, 9, 18, 8),
                Margin = new Padding(0, 0, 0, 4)
            };
            var heroText = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                BackColor = Color.Transparent, Margin = Padding.Empty, Tag = TextLayout.ManualRows
            };
            heroText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 25, 33, 34 })
                heroText.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            kicker.Text = "공식 배포처  /  " + item.name + "  /  ZIP " +
                (NewTimeCombinedSource.Applies(plan) ? 2 : plan.originalZips.Count) + "개";
            kicker.Dock = DockStyle.Fill;
            kicker.BackColor = Color.Transparent;
            kicker.ForeColor = GlassTheme.Muted;
            kicker.Font = new Font("맑은 고딕", 8.5f, FontStyle.Bold);
            kicker.TextAlign = ContentAlignment.MiddleLeft;
            var primary = new Label {
                Text = "다운로드만 직접 받으시면 됩니다",
                Dock = DockStyle.Fill, BackColor = Color.Transparent,
                ForeColor = GlassTheme.Accent, Font = new Font("맑은 고딕", 12f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            var promise = new Label {
                Text = "설치는 격납고가 자동으로 진행합니다",
                Dock = DockStyle.Fill, BackColor = Color.Transparent,
                ForeColor = GlassTheme.Text, Font = new Font("맑은 고딕", 11f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            heroText.Controls.Add(kicker, 0, 0);
            heroText.Controls.Add(primary, 0, 1);
            heroText.Controls.Add(promise, 0, 2);
            hero.Controls.Add(heroText);
            // Korean font metrics and DPI vary by PC. Size every banner row
            // from its actual rendered text instead of fixed pixel guesses.
            Action fitHeader = delegate {
                if (IsDisposed || layout.IsDisposed || heroText.IsDisposed) return;
                int usableWidth = Math.Max(250, ClientSize.Width - Padding.Horizontal -
                    hero.Padding.Horizontal - 24);
                var lines = new[] { kicker, primary, promise };
                int sum = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    Label label = lines[i];
                    Size measured = TextRenderer.MeasureText(label.Text, label.Font,
                        new Size(usableWidth, 4096),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    int height = Math.Max(label.Font.Height, measured.Height) + 9;
                    if (Math.Abs(heroText.RowStyles[i].Height - height) > 0.5f)
                        heroText.RowStyles[i].Height = height;
                    sum += height;
                }
                float bannerHeight = Math.Max(126, sum + hero.Padding.Vertical +
                    hero.Margin.Vertical + 14);
                if (Math.Abs(layout.RowStyles[0].Height - bannerHeight) > 0.5f)
                    layout.RowStyles[0].Height = bannerHeight;
            };
            // Normally show only the creator's actual download page. A compact
            // status strip appears only when downloading or when an error occurs.
            notice.Text = "";
            notice.Dock = DockStyle.Fill;
            notice.ForeColor = GlassTheme.Muted;
            notice.BackColor = Color.Transparent;
            notice.Font = new Font("맑은 고딕", 9f);
            notice.TextAlign = ContentAlignment.MiddleLeft;
            notice.Padding = new Padding(12, 0, 0, 0);
            notice.Visible = false;
            var recoveryBar = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                BackColor = Color.Transparent, Margin = Padding.Empty
            };
            recoveryBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            recoveryBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 171));
            recoveryBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            recoveryBrowser.Text = "브라우저로 받기";
            recoveryFolder.Text = "저장 폴더 선택";
            foreach (var action in new[] { recoveryBrowser, recoveryFolder })
            {
                action.Dock = DockStyle.Fill;
                action.Margin = new Padding(4, 5, 4, 5);
                action.Font = new Font("맑은 고딕", 9f, FontStyle.Bold);
                action.Visible = false;
                action.Cursor = Cursors.Hand;
            }
            recoveryBrowser.Click += delegate {
                try { System.Diagnostics.Process.Start(LandingPage(item, plan)); }
                catch (Exception) { ShowNotice("브라우저를 열지 못했습니다. 다시 시도해 주세요.", true); }
            };
            recoveryFolder.Click += delegate {
                using (var chooser = new HangarFolderDialog(
                    "받은 ZIP 폴더 선택",
                    (NewTimeCombinedSource.Applies(plan)
                        ? "Iron Will 캠페인 ZIP과 제작자 모드 통합 ZIP이 모두 있는 폴더를 선택하세요."
                        : "다운로드한 ZIP 파일 " + plan.originalZips.Count +
                            "개가 모두 있는 폴더를 선택하세요.") +
                        " ZIP 파일 자체를 선택하지 않습니다.",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads"))
                {
                    if (chooser.ShowDialog(this) != DialogResult.OK) return;
                    if (!SiteAuthorSource.FolderHasExpectedOriginals(plan, chooser.SelectedPath))
                    {
                        ShowNotice("필요한 ZIP 파일이 모두 있는 폴더를 선택해 주세요.", true);
                        return;
                    }
                    SelectedFolder = chooser.SelectedPath;
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
            recoveryBar.Controls.Add(notice, 0, 0);
            recoveryBar.Controls.Add(recoveryBrowser, 1, 0);
            recoveryBar.Controls.Add(recoveryFolder, 2, 0);
            progress.Dock = DockStyle.Fill;
            progress.BackColor = GlassTheme.Background;
            progress.Visible = false;
            browser.Dock = DockStyle.Fill;
            browser.DefaultBackgroundColor = GlassTheme.Background;
            var webFrame = new MetalPanel {
                Dock = DockStyle.Fill, Padding = new Padding(5),
                Margin = Padding.Empty
            };
            webFrame.Controls.Add(browser);
            requiredFiles.Dock = DockStyle.Fill;
            requiredFiles.AutoScroll = true;
            requiredFiles.FlowDirection = FlowDirection.TopDown;
            requiredFiles.WrapContents = false;
            requiredFiles.Padding = new Padding(10, 2, 10, 2);
            requiredFiles.BackColor = GlassTheme.Background;
            UpdateFileGuide();
            layout.Controls.Add(hero, 0, 0);
            layout.Controls.Add(requiredFiles, 0, 1);
            layout.Controls.Add(recoveryBar, 0, 2);
            layout.Controls.Add(progress, 0, 3);
            layout.Controls.Add(webFrame, 0, 4);
            Controls.Add(layout);
            Resize += delegate { fitHeader(); ShowNotice(notice.Text, recoveryBrowser.Visible); };
            Shown += async delegate {
                fitHeader();
                await InitializeAsync();
                StartCombinedModsIfAvailable();
            };
            FormClosing += delegate {
                googleDownloadStop.Cancel();
                if (active != null && active.State == CoreWebView2DownloadState.InProgress)
                    active.Cancel();
            };
        }

        // The original creator provided a one-file Google Drive copy of both
        // NewTime MOD parts. Download it automatically while the user selects
        // only the separate Iron Will campaign ZIP from the publisher page.
        // Old three-ZIP publisher links remain usable if Google is unavailable.
        void StartCombinedModsIfAvailable()
        {
            if (!NewTimeCombinedSource.Applies(plan) || IsDisposed) return;
            ShowNotice("모드 파일 자동 다운로드 중 · 캠페인 ZIP 다운로드 링크를 눌러 주세요.");
            Task.Run(() => NewTimeCombinedSource.DownloadPinned(folder, (current, total) => {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                int percent = (int)Math.Min(100, current * 100.0 / total);
                try
                {
                    BeginInvoke(new Action(delegate {
                        if (!IsDisposed && !Disposing)
                            ShowNotice("모드 자동 다운로드 " + percent + "% · 캠페인 ZIP 링크를 눌러 주세요.");
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }, googleDownloadStop.Token)).ContinueWith(task => {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(delegate {
                        if (IsDisposed || Disposing) return;
                        if (task.Status == TaskStatus.RanToCompletion &&
                            NewTimeCombinedSource.HasCompleteAlternatives(plan, folder))
                        {
                            foreach (var source in plan.originalZips.Where(NewTimeCombinedSource.IsReplacedSource))
                                verified.Add(source.name);
                        }
                        else if (task.Status == TaskStatus.RanToCompletion)
                        {
                            // The campaign ZIP may not have been downloaded
                            // yet. Still mark only the two pinned MOD parts.
                            foreach (var source in plan.originalZips.Where(NewTimeCombinedSource.IsReplacedSource))
                                verified.Add(source.name);
                        }
                        else if (!googleDownloadStop.IsCancellationRequested)
                        {
                            kicker.Text = "공식 배포처  /  " + item.name + "  /  ZIP 3개";
                            ShowNotice("모드 자동 다운로드가 안 됐습니다. 공식 사이트에서 모드 ZIP 두 개를 직접 받아 주세요.");
                            return;
                        }
                        UpdateFileGuide();
                        if (verified.Count == plan.originalZips.Count)
                        {
                            SelectedFolder = folder;
                            DialogResult = DialogResult.OK;
                            Close();
                        }
                        else
                            ShowNotice("모드 다운로드 완료 · 캠페인 ZIP 다운로드 링크를 눌러 주세요.");
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            });
        }

        void ShowNotice(string message, bool fallback = false)
        {
            if (IsDisposed || Disposing || layout.IsDisposed) return;
            notice.Text = message ?? "";
            bool visible = !String.IsNullOrWhiteSpace(message);
            notice.Visible = visible;
            recoveryBrowser.Visible = fallback;
            recoveryFolder.Visible = fallback;
            int width = Math.Max(160, ClientSize.Width - Padding.Horizontal -
                (fallback ? 375 : 24));
            int measured = visible ? TextRenderer.MeasureText(notice.Text, notice.Font,
                new Size(width, 4096), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height : 0;
            layout.RowStyles[2].Height = visible ? Math.Max(fallback ? 56 : 36, measured + 18) : 0;
            layout.PerformLayout();
        }

        void ShowProgress(bool visible)
        {
            if (IsDisposed || Disposing || layout.IsDisposed) return;
            progress.Visible = visible;
            layout.RowStyles[3].Height = visible ? 14 : 0;
            layout.PerformLayout();
        }

        internal static string RequiredFileName(AuthorZipSource source)
        {
            Uri uri;
            if (source != null && Uri.TryCreate(source.url, UriKind.Absolute, out uri))
            {
                string name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (SiteAuthorSource.OriginalNames(source).Contains(name, StringComparer.OrdinalIgnoreCase))
                    return name;
            }
            return Regex.Replace(source == null ? "" : source.name ?? "", "^[0-9]{4,12}_", "");
        }
        void UpdateFileGuide()
        {
            if (IsDisposed || requiredFiles.IsDisposed) return;
            foreach (Control old in requiredFiles.Controls.Cast<Control>().ToArray()) old.Dispose();
            requiredFiles.Controls.Clear();
            foreach (var original in plan.originalZips)
            {
                var source = original;
                bool done = verified.Contains(source.name);
                string size = (source.bytes / 1000000.0).ToString("0.0") + " MB";
                var link = new LinkLabel {
                    AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 12, 4),
                    Text = (done ? "확인 완료 · " : "받을 파일 · ") + RequiredFileName(source) + " · " + size,
                    LinkColor = done ? GlassTheme.Muted : GlassTheme.Accent,
                    ActiveLinkColor = GlassTheme.Text, Tag = source, Enabled = !done
                };
                link.LinkClicked += delegate {
                    if (browser.CoreWebView2 == null || active != null || checking) return;
                    string page = source.url;
                    if (CurseForgeFileId(page) > 0) page = page.Substring(0, page.Length - "/download".Length);
                    if (AllowedNavigation(page)) browser.CoreWebView2.Navigate(page);
                };
                requiredFiles.Controls.Add(link);
            }
        }

        internal static string LandingPage(Campaign item, AuthorSourcePlan plan)
        {
            if (item != null && plan != null && plan.originalZips != null &&
                plan.originalZips.Any(x => x != null &&
                    String.Equals(x.url, "https://playlifeforce.com/Campaign_Download.zip",
                        StringComparison.OrdinalIgnoreCase)) &&
                new Uri(item.officialPublisherPage).Host.Equals("playlifeforce.com", StringComparison.OrdinalIgnoreCase))
                return "https://playlifeforce.com/download/";
            if (item != null && plan != null && plan.originalZips != null &&
                plan.originalZips.Count == 3 &&
                plan.originalZips.All(x => x != null && CurseForgeFileId(x.url) > 0) &&
                !String.IsNullOrWhiteSpace(item.officialPublisherPage) &&
                String.Equals(new Uri(item.officialPublisherPage).Host,
                    "www.curseforge.com", StringComparison.OrdinalIgnoreCase) &&
                new Uri(item.officialPublisherPage).AbsolutePath
                    .StartsWith("/sc2/maps/starcraft-2-new-time", StringComparison.OrdinalIgnoreCase))
                return "https://www.curseforge.com/sc2/maps/starcraft-2-new-time/files/all";
            return item.officialPublisherPage;
        }

        static long CurseForgeFileId(string url)
        {
            Uri source;
            if (!Uri.TryCreate(url, UriKind.Absolute, out source) ||
                !String.Equals(source.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(source.Host, "www.curseforge.com", StringComparison.OrdinalIgnoreCase))
                return -1;
            var match = Regex.Match(source.AbsolutePath,
                "^/sc2/maps/[a-z0-9-]+/files/([0-9]+)/download$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            long id;
            return match.Success && long.TryParse(match.Groups[1].Value, out id) ? id : -1;
        }
        static long ForgeCdnFileId(Uri url)
        {
            if (url == null || url.Scheme != "https" || !url.IsDefaultPort ||
                !String.IsNullOrWhiteSpace(url.UserInfo) ||
                !(url.Host.Equals("edge.forgecdn.net", StringComparison.OrdinalIgnoreCase) ||
                  url.Host.Equals("mediafilez.forgecdn.net", StringComparison.OrdinalIgnoreCase) ||
                  url.Host.Equals("mediafiles.forgecdn.net", StringComparison.OrdinalIgnoreCase)))
                return -1;
            var match = Regex.Match(url.AbsolutePath,
                "^/files/([0-9]+)/([0-9]{1,3})/[^/]+[.]zip$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            long high, low;
            if (!match.Success || !long.TryParse(match.Groups[1].Value, out high) ||
                !long.TryParse(match.Groups[2].Value, out low) || high > 999999999)
                return -1;
            return high * 1000 + low;
        }
        static bool PublisherDownloadFilename(AuthorZipSource source, Uri publisher,
            string suggestedName)
        {
            Uri original;
            return source != null &&
                Uri.TryCreate(source.url, UriKind.Absolute, out original) &&
                original.Host.Equals(publisher.Host, StringComparison.OrdinalIgnoreCase) &&
                original.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(Path.GetFileName(Uri.UnescapeDataString(original.AbsolutePath)),
                    suggestedName, StringComparison.OrdinalIgnoreCase);
        }
        internal static AuthorZipSource MatchDownload(AuthorSourcePlan plan, string requestedUrl,
            string suggestedName, string publisherPage)
        {
            if (plan == null || plan.originalZips == null || String.IsNullOrWhiteSpace(requestedUrl) ||
                !DistributionPolicy.Https(requestedUrl)) return null;
            Uri uri = new Uri(requestedUrl);
            if (!uri.IsDefaultPort || !String.IsNullOrEmpty(uri.UserInfo)) return null;
            var direct = plan.originalZips.SingleOrDefault(x => x != null &&
                String.Equals(x.url, requestedUrl, StringComparison.OrdinalIgnoreCase));
            if (direct != null) return direct;
            long forgeId = ForgeCdnFileId(uri);
            if (forgeId >= 0)
            {
                var pinned = plan.originalZips.Where(x =>
                    x != null && CurseForgeFileId(x.url) == forgeId).ToArray();
                return pinned.Length == 1 ? pinned[0] : null;
            }
            // A redirect may change the final ZIP URL. Restrict fallback matching
            // to a named file on its trusted publisher or Forge CDN, then still
            // require exact byte count + full hash before accepting the ZIP.
            Uri publisher;
            if (!Uri.TryCreate(publisherPage, UriKind.Absolute, out publisher)) return null;
            bool trusted = String.Equals(uri.Host, publisher.Host, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(uri.Host, "mediafilez.forgecdn.net", StringComparison.OrdinalIgnoreCase);
            if (!trusted) return null;
            // LifeForce's author publishes Campaign_Download.zip, while
            // CASE15's immutable source receipt uses a versioned local name.
            // Match the exact publisher URL's ZIP basename without forcing
            // the user to rename the downloaded original. The pinned byte
            // count and digest are still mandatory before acceptance.
            var matches = plan.originalZips.Where(x => x != null &&
                (String.Equals(x.name, suggestedName, StringComparison.OrdinalIgnoreCase) ||
                 PublisherDownloadFilename(x, publisher, suggestedName))).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        bool AllowedNavigation(string url)
        {
            if (!DistributionPolicy.Https(url)) return false;
            var uri = new Uri(url);
            if (!uri.IsDefaultPort || !String.IsNullOrWhiteSpace(uri.UserInfo)) return false;
            var official = new Uri(item.officialPublisherPage);
            if (String.Equals(uri.Host, official.Host, StringComparison.OrdinalIgnoreCase)) return true;
            return MatchDownload(plan, url, Path.GetFileName(uri.AbsolutePath),
                item.officialPublisherPage) != null;
        }

        async Task InitializeAsync()
        {
            try
            {
                BrowserWorkPaths.PrepareProfile(preferredProfile,profile);
                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                if (IsDisposed) return;
                await browser.EnsureCoreWebView2Async(environment);
                browser.CoreWebView2.Settings.AreHostObjectsAllowed = false;
                browser.CoreWebView2.Settings.IsWebMessageEnabled = false;
                browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                browser.CoreWebView2.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) {
                    e.State = CoreWebView2PermissionState.Deny;
                };
                browser.CoreWebView2.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) {
                    if (!AllowedNavigation(e.Uri)) {
                        e.Cancel = true;
                        ShowNotice("공식 사이트가 아닌 페이지는 열 수 없습니다. 공식 다운로드 링크를 이용해 주세요.");
                    }
                };
                browser.CoreWebView2.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) {
                    e.Handled = true;
                    if (e.IsUserInitiated && AllowedNavigation(e.Uri)) browser.CoreWebView2.Navigate(e.Uri);
                };
                browser.CoreWebView2.DownloadStarting += DownloadStarting;
                browser.CoreWebView2.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e) {
                    if (!e.IsSuccess && active == null)
                        ShowNotice("공식 사이트를 열지 못했습니다. 브라우저로 다운로드한 뒤 폴더를 선택할 수 있습니다.", true);
                };
                browser.CoreWebView2.Navigate(LandingPage(item, plan));
            }
            catch (Exception error) {
                Console.Error.WriteLine("AUTHOR_BROWSER_INIT_FAILED: " + error);
                ShowNotice("공식 사이트를 열지 못했습니다. 브라우저로 다운로드한 뒤 폴더를 선택할 수 있습니다.", true);
            }
        }

        internal static string OriginalDownloadName(AuthorZipSource source, string suggested,
            string disposition, string requestedUrl)
        {
            var names = SiteAuthorSource.OriginalNames(source).ToArray();
            string headerName = null;
            if (!String.IsNullOrWhiteSpace(disposition))
                try { headerName = new System.Net.Mime.ContentDisposition(disposition).FileName; }
                catch (FormatException) { }
            if (names.Contains(headerName, StringComparer.OrdinalIgnoreCase)) return headerName;
            Uri requested;
            if (Uri.TryCreate(requestedUrl, UriKind.Absolute, out requested))
            {
                string fromUrl = Path.GetFileName(Uri.UnescapeDataString(requested.AbsolutePath));
                if (names.Contains(fromUrl, StringComparer.OrdinalIgnoreCase)) return fromUrl;
            }
            if (names.Contains(suggested, StringComparer.OrdinalIgnoreCase)) return suggested;
            // WebView2 may append a counter for an existing default Downloads
            // entry before we redirect this download into its fresh folder.
            string withoutCounter = Regex.Replace(suggested ?? "", " \\([0-9]+\\)(?=[.]zip$)", "",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return names.Contains(withoutCounter, StringComparer.OrdinalIgnoreCase) ? withoutCounter : null;
        }

        internal const int OriginalPartialNameLength = 50;
        internal static string OriginalPartialPath(string root)
        {
            return Data.Under(root, ".original-" + Guid.NewGuid().ToString("N") + ".partial");
        }

        internal static void PublishOriginalDownload(string part, string complete,
            long received, AuthorZipSource source, CancellationToken cancellation)
        {
            if (source == null || source.bytes <= 0 ||
                !Regex.IsMatch(source.sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("공식 ZIP 검증 정보가 올바르지 않습니다.");
            Data.PublishCompletedBrowserZip(part, complete, received,
                source.bytes, source.sha256, cancellation);
        }

        void DownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            e.Cancel = true;
            var operation = e.DownloadOperation;
            string suggested = Path.GetFileName(e.ResultFilePath);
            var source = MatchDownload(plan, operation.Uri, suggested, item.officialPublisherPage);
            if (source == null)
            {
                ShowNotice("필요한 ZIP이 아닙니다. 공식 다운로드 링크를 눌러 주세요.");
                return;
            }
            if (active != null || checking || verified.Contains(source.name))
            {
                ShowNotice("이미 다운로드 중이거나 확인을 마친 ZIP입니다.");
                return;
            }
            string originalName = OriginalDownloadName(source, suggested,
                operation.ContentDisposition, operation.Uri);
            Console.WriteLine("AUTHOR_BROWSER_DOWNLOAD_START: publisherName=" + originalName);
            if (originalName == null) {
                ShowNotice("공식 ZIP의 파일명이 설치 정보와 다릅니다. 관리자에게 문의해 주세요.", true);
                return;
            }
            string part, complete;
            try {
                part = OriginalPartialPath(folder);
                complete = Data.Under(folder, originalName);
                CcmSaveArchive.NoLinks(part);
                CcmSaveArchive.NoLinks(complete);
                if (Data.CheckedAttributes(part).HasValue || Data.CheckedAttributes(complete).HasValue) {
                    ShowNotice("같은 ZIP을 이미 받았습니다. 다른 ZIP 다운로드 링크를 확인해 주세요.");
                    return;
                }
            }
            catch (Exception) {
                ShowNotice("안전한 ZIP 저장 위치를 확인할 수 없습니다.", true);
                return;
            }
            e.ResultFilePath = part;
            e.Handled = true;
            e.Cancel = false;
            active = operation;
            ShowProgress(true);
            progress.Style = ProgressBarStyle.Marquee;
            ShowNotice(NewTimeCombinedSource.Applies(plan) &&
                !NewTimeCombinedSource.IsReplacedSource(source) ?
                "캠페인 ZIP 다운로드 중 · 설치는 자동으로 진행됩니다." :
                "ZIP 다운로드 중 · " + (verified.Count + 1) + "/" + plan.originalZips.Count);
            EventHandler<object> onProgress = null, onState = null;
            onProgress = delegate {
                if (IsDisposed || Disposing) return;
                if (operation.BytesReceived > DistributionPolicy.MaximumBytes ||
                    operation.BytesReceived > source.bytes) {
                    operation.Cancel();
                    ShowNotice("파일 크기가 너무 큽니다. 설치를 중단했습니다.");
                    return;
                }
                ulong total = operation.TotalBytesToReceive.GetValueOrDefault();
                progress.Style = total > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
                if (total > 0) progress.Value = (int)Math.Min(100, operation.BytesReceived * 100.0 / total);
            };
            onState = async delegate {
                if (operation.State == CoreWebView2DownloadState.InProgress) return;
                operation.BytesReceivedChanged -= onProgress;
                operation.StateChanged -= onState;
                if (IsDisposed || Disposing) return;
                active = null;
                ShowProgress(false);
                if (operation.State != CoreWebView2DownloadState.Completed) {
                    string reason = operation.InterruptReason.ToString();
                    Console.Error.WriteLine("AUTHOR_BROWSER_DOWNLOAD_INTERRUPTED: reason=" + reason +
                        " bytes=" + operation.BytesReceived + " pathLength=" + part.Length);
                    bool blocked = reason.IndexOf("Virus", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        reason.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        reason.IndexOf("Blocked", StringComparison.OrdinalIgnoreCase) >= 0;
                    ShowNotice(blocked ? "보안 검사에서 다운로드가 차단됐습니다. 보호 기록의 파일명과 탐지명을 확인해 주세요." :
                        "다운로드를 완료하지 못했습니다. 다시 시도하거나 받은 ZIP 폴더를 선택해 주세요.", true);
                    // The browser owns its staging file. Do not delete by path
                    // after interruption; a fresh unique path permits retry.
                    return;
                }
                checking = true;
                ShowNotice("다운로드 완료 · 받은 파일을 확인하고 있습니다.");
                try
                {
                    long received = checked((long)operation.BytesReceived);
                    var cancellation = googleDownloadStop.Token;
                    await Task.Run(() => PublishOriginalDownload(part, complete,
                        received, source, cancellation));
                    if (IsDisposed || Disposing || cancellation.IsCancellationRequested) return;
                    Console.WriteLine("AUTHOR_BROWSER_VERIFIED: file=" + originalName +
                        " bytes=" + source.bytes + " sha256=" + source.sha256 +
                        " originalNamePreserved=true");
                    verified.Add(source.name);
                    UpdateFileGuide();
                    if (verified.Count == plan.originalZips.Count) {
                        SelectedFolder = folder;
                        DialogResult = DialogResult.OK;
                        Close();
                        return;
                    }
                    if (NewTimeCombinedSource.Applies(plan) &&
                        !NewTimeCombinedSource.IsReplacedSource(source))
                        ShowNotice("캠페인 ZIP 다운로드 완료 · 모드 파일을 받는 중입니다.");
                    else
                        ShowNotice("ZIP " + verified.Count + "/" + plan.originalZips.Count +
                            "개 완료 · 나머지 ZIP 다운로드 링크를 눌러 주세요.");
                    // CurseForge leaves the user on its "Downloading..." page.
                    // Return to the creator's actual files list so the next
                    // required ZIP can be selected without extra navigation.
                    if (plan.originalZips.Count > 1 && !IsDisposed &&
                        browser.CoreWebView2 != null &&
                        String.Equals(new Uri(item.officialPublisherPage).Host,
                            "www.curseforge.com", StringComparison.OrdinalIgnoreCase))
                        browser.CoreWebView2.Navigate(LandingPage(item, plan));
                }
                catch (InvalidDataException) {
                    if (!IsDisposed && !Disposing)
                        ShowNotice("받은 ZIP이 필요한 버전과 다릅니다. 공식 링크에서 다시 받아 주세요.");
                }
                catch (Exception) {
                    if (!IsDisposed && !Disposing)
                        ShowNotice("ZIP 파일 확인에 실패했습니다. 다시 다운로드해 주세요.");
                }
                finally { checking = false; }
            };
            operation.BytesReceivedChanged += onProgress;
            operation.StateChanged += onState;
        }
    }
}

