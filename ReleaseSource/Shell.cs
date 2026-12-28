using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed partial class Hangar : Form
    {
        internal static ProcessStartInfo FolderStartInfo(string folder)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!Path.IsPathRooted(windows)) throw new DirectoryNotFoundException("Windows 폴더를 찾을 수 없습니다.");
            return new ProcessStartInfo(Path.Combine(windows, "explorer.exe"), "\"" + folder + "\"")
                { UseShellExecute = false };
        }

        static void OpenInWindowsExplorer(string folder)
        {
            using (Process.Start(FolderStartInfo(folder))) { }
        }

        readonly Library library;
        readonly ExternalCampaigns externalCampaigns;
        readonly ActivityStore activity;
        readonly ProcessTimeStore processTime;
        readonly BankAutoConnect bankAutoConnect;
        readonly DedicatedLibrary dedicatedLibrary;
        readonly System.Windows.Forms.Timer activityTimer = new System.Windows.Forms.Timer { Interval = 10000 };
        bool activityPolling;
        readonly CampaignMissionGuard.ActivityProbe activityMissionProbe = new CampaignMissionGuard.ActivityProbe();
        // Expensive Bank ownership discovery is throttled separately from the light activity heartbeat.
        double nextBankAutoConnectPoll;
        string bankSaveObservedProcess;
        string externalSession, externalProcess;
        string[] externalMissionMaps;
        // Bank ownership, optional backup and stash errors never represent a
        // failed CCM deployment. Keep a separate status for the current apply.
        string bankPreflightWarning, lastBankApplicationWarning, lastBankApplicationCampaign;
        // A mandatory Bank issue offers one bounded in-app safe retry.
        bool bankApplyRecoveryRetrying;
        string bankApplyRetryTwoAndTwoChoice;
        Action refreshApplyModeScope;
        // Development-only injected callback for isolated auto-retry GUI QA.
        double externalPendingUntil;
        readonly string root;
        readonly string preferenceFile, downloadPreferenceFile;
        readonly bool isolated, online;
        readonly TextBox game = new TextBox(), storagePath = new TextBox(), downloadPath = new TextBox();
        string downloadsRoot;
        readonly Label status = new Label();
        readonly UiLookStore uiLook;
        readonly HangarCommandDeck commandDeck;
        readonly Panel modeHeader = new Panel();
        Control optimizedNavigationHeader;
        UiCinematicBoot bootOverlay;
        readonly NotificationButton notifications = new NotificationButton();
        readonly MetalButton optimizedSupportButton = new MetalButton();
        protected override bool ShowWithoutActivation
        {
            get {
                return base.ShowWithoutActivation;
            }
        }
        NotificationFeed notificationFeed;
        readonly FlowLayoutPanel navigation = Flow();
        readonly Panel screen = new Panel(), archivePage = new Panel(), installedPage = new Panel(), settingsPage = new Panel(), distributionPage = new Panel();
        readonly ArchiveView archiveView;
        readonly DistributionView distributionView;
        readonly InstalledView installedView;
        readonly ThumbnailStore thumbnails;
        readonly Func<Campaign, Size, Task<Image>> loadThumbnail;
        readonly Func<Campaign, string, Task> openDistribution;
        readonly ZipDropTarget zipDrop;
        readonly TableLayoutPanel settings, pathSettings;
        readonly Button refresh;
        readonly List<string> jobs = new List<string>();
        readonly List<MetalButton> maintenanceButtons = new List<MetalButton>();
        readonly List<Control> conflictingControls = new List<Control>();
        readonly Dictionary<Control, bool> busyControlStates = new Dictionary<Control, bool>();
        readonly Label noticesText = new Label();
        readonly CheckBox applyConfirmation = new CheckBox();
        readonly CheckBox autoApplyAfterInstall = new CheckBox();
        readonly CheckBox autoLaunchAfterInstall = new CheckBox();
        readonly CheckBox autoRemovePreviousVersions = new CheckBox();
        readonly CheckBox autoDeleteDownloadedZip = new CheckBox();
        readonly CheckBox backupBanksOnSwitch = new CheckBox();
        readonly CheckBox autoConnectBanks = new CheckBox();
        readonly CheckBox backupOnApplyRemove = new CheckBox();
        readonly GlassChoiceField bankFolders = new GlassChoiceField();
        readonly Label bankStatus = ContentLabel("", 9.75f);
        MetalButton openBankFolder;
        readonly string applyPreferenceFile;
        readonly CampaignApplyModeStore applyModeStore;
        readonly Label applyModeCurrentLabel = ContentLabel("", 10f);
        List<Campaign> catalogue = new List<Campaign>();
        // A cached catalogue remains useful for names/covers, but it must
        // never masquerade as a freshly checked "site latest version".
        bool catalogueFreshFromNetwork;
        Campaign pendingSite;
        Task<bool> refreshing;
        bool busy, requesting, deferredCatalogue;
        // Mode selection is manual only (environment settings). Never
        // interrupt a new or returning player at startup.
        bool applyModeDialogOpen;
        bool settingsLayoutDirty = true;
        int settingsMeasuredWidth = -1;
        bool checkingAppUpdate, appUpdateInProgress, appUpdateExitApproved;
        AppRelease availableAppUpdate;
        string declinedAppUpdateVersion;
        readonly Panel updateOffer = new Panel();
        readonly Label updateOfferVersion = new Label(), updateOfferNotes = new Label();
        readonly MetalButton updateOfferInstall = new MetalButton(), updateOfferDecline = new MetalButton();
        readonly System.Windows.Forms.Timer appUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
        readonly System.Windows.Forms.Timer siteNewsTimer = new System.Windows.Forms.Timer { Interval = 15 * 60 * 1000 };
        readonly Stack<Panel> pageHistory = new Stack<Panel>();
        Panel currentPage;
        bool goingBack;
        public bool ReloadRequested { get; private set; }
        internal FactoryResetRequest PendingDataReset { get; private set; }

        static FlowLayoutPanel Flow()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, BackColor = Color.Transparent };
        }
        static TableLayoutPanel Table(int columns, int rows)
        {
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = Padding.Empty, BackColor = Color.Transparent };
            if (columns == 1) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (rows == 1) table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return table;
        }
        public Hangar(string developmentRoot = null, Func<Campaign, Task<Image>> imageLoader = null, bool online = true,
            Func<Campaign, string, Task> distributionOpener = null, bool followIsolatedPreference = false)
        {
            this.online = online; isolated = developmentRoot != null;
            string isolatedProfile=isolated?developmentRoot+"-profile":null;
            string selectedRoot=developmentRoot;
            if(followIsolatedPreference)
            {
                throw new IOException("Isolated reset fixture unavailable in release.");
            }
            AutoScaleMode = AutoScaleMode.None; Text = "커캠 격납고" + (AppChannel.IsDevelopment ? " [개발판]" : "") + " · SC2 캠페인 아카이브";
            MinimumSize = new Size(980, 760); Size = new Size(1320, 940); StartPosition = FormStartPosition.CenterScreen;
            BackColor = GlassTheme.Background; ForeColor = GlassTheme.Text; Font = new Font("맑은 고딕", 12.5f); DoubleBuffered = true;
            root = selectedRoot ?? Storage.Resolve(Storage.PreferenceFile); library = new Library(root);
            if(!isolated)
            {
                library.ConfirmVanillaPreservation=path=>(bool)Invoke(new Func<bool>(()=>AppDialog.Confirm(this,
                    "문제가 있는 파일을 따로 보관하고 선택한 작업을 계속할까요?\n\n"+path+
                    "\n\n이후 작업을 취소해도 분리한 파일은 남습니다. 위치는 작업 내역에서 확인하세요.","파일 따로 보관","보관 후 계속","취소")));
                library.VanillaPreserved=folder=>BeginInvoke(new Action(()=>AddJob("변경된 CCM 파일 보관: "+folder)));
            }
            dedicatedClearMarks=new DedicatedClearMarks(root);
            library.CcmSaveDocuments=isolated?Path.Combine(library.Root,"fixture-documents"):
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if(isolated)
            {
                CcmSaveArchive.NoLinks(library.CcmSaveDocuments);
                Directory.CreateDirectory(library.CcmSaveDocuments);
            }
            // Load the visual identity *before* native pages are constructed,
            // so native actions keep their handlers and repaint in the skin.
            string profileRoot = isolated ? isolatedProfile :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppChannel.Profile);
            if (AppChannel.HasThemedUi)
            {
                uiLook = new UiLookStore(Path.Combine(profileRoot, "ui-theme.json"));
                LiveTheme.Select(LiveTheme.Resolve(uiLook.Value.theme));
                BackColor = GlassTheme.Background;
                ForeColor = GlassTheme.Text;
            }
            externalCampaigns = new ExternalCampaigns(root);
            activity = ActivityStore.OpenForStartup(root,
                question => MessageBox.Show(question, "플레이 기록 복구 · 선택 필요",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes,
                message => MessageBox.Show(message, "플레이 기록 복구 결과", MessageBoxButtons.OK, MessageBoxIcon.Information));
            processTime = ProcessTimeStore.OpenForStartup(root, activity.TotalSeconds,
                question => MessageBox.Show(question, "실행시간 기록 복구 · 선택 필요",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes,
                message => MessageBox.Show(message, "실행시간 기록 복구 결과", MessageBoxButtons.OK, MessageBoxIcon.Information));
            bankAutoConnect = new BankAutoConnect(root,library.CcmSaveDocuments);
            // This warning cannot protect players who launch SC2 externally,
            // so it must never promise that a quarantined Bank is playable.
            Shown += delegate {
                if(!isolated && BankPlaySafety.HasUnresolvedMove(root))
                    EnsureBankPlaySafe();
            };
            dedicatedLibrary = new DedicatedLibrary(root);
            dedicatedLibrary.TransitionDocuments=library.CcmSaveDocuments;
            if(isolated)dedicatedLibrary.IsolatedUiDocuments=library.CcmSaveDocuments;
            preferenceFile = isolated ? Path.Combine(isolatedProfile, "storage.json") : Storage.PreferenceFile;
            downloadPreferenceFile = isolated ? Path.Combine(isolatedProfile, "downloads.json") : Storage.DownloadPreferenceFile;
            downloadsRoot = isolated && !File.Exists(preferenceFile) ? Path.Combine(root, "downloads")
                : Storage.ResolveDownloads(downloadPreferenceFile, preferenceFile);
            // A previous version could have selected Downloads inside the
            // protected game installation.  Keep that configured path intact,
            // but do not prevent the entire launcher from opening when Windows
            // denies access. The user can change it explicitly in Settings.
            string downloadAccessProblem = null;
            try { Directory.CreateDirectory(downloadsRoot); }
            catch (UnauthorizedAccessException error) { downloadAccessProblem = error.Message; }
            catch (IOException error) { downloadAccessProblem = error.Message; }
            if (downloadAccessProblem != null)
                Load += delegate { status.Text = "ZIP 다운로드 폴더 접근 불가 · 경로 설정에서 기존 위치와 권한을 확인하세요. " + downloadAccessProblem; };
            thumbnails = new ThumbnailStore(Path.Combine(root, "thumbnails"));
            Func<Campaign,Size,Task<Image>> normalThumbnail=async (item,size)=>{
                if(imageLoader!=null)return ThumbnailStore.CopyForDisplay(await imageLoader(item),size);
                return await thumbnails.Get(item,size);
            };
            loadThumbnail = (item,size) => {
                if (item.kind == "external") return Task.FromResult(ExternalCover(item,size));
                // A verified ZIP may include its own original thumbnail. Prefer
                // the packaged file over a potentially stale website placeholder.
                if ((item.thumbnail ?? "").StartsWith(@"packages\", StringComparison.OrdinalIgnoreCase))
                {
                    string local = Data.Under(root, item.thumbnail);
                    if (File.Exists(local)) return Task.FromResult(ExternalCover(item,size));
                }
                if (item.kind == "dedicated" && !String.IsNullOrWhiteSpace(item.id))
                {
                    string cover = Data.Under(root, @"dedicated-artwork\" + item.id + ".png");
                    if (File.Exists(cover)) return Task.FromResult(ExternalCover(new Campaign {
                        thumbnail = @"dedicated-artwork\" + item.id + ".png" },size));
                }
                return normalThumbnail(item,size);
            };
            applyPreferenceFile = Path.Combine(profileRoot, "apply.json");
            applyModeStore = new CampaignApplyModeStore(profileRoot);
            string windowPreference = Path.Combine(profileRoot, "window.json");
            Load += delegate { try { WindowSize.Restore(this, windowPreference); } catch (Exception error) { status.Text = "창 크기 복원 실패 · " + error.Message; } };
            archiveView = new ArchiveView(profileRoot, online, DownloadFromArchive, DedicatedClientState, ImportDropped);
            distributionView = new DistributionView(profileRoot, root, RegisterCompletedBrowserDownload,
                delegate { ShowPage(archivePage); }, ImportLocal, () => downloadsRoot,
                (title,cancel) => BeginHubFlow(title,cancel), progress => ReportHubProgress(progress),
                () => FinishHubFlow(), () => CanShowHubWorkScreen());
            openDistribution = distributionOpener ?? OpenRegisteredDistribution;
            installedView = new InstalledView(library, null, ApplyInstalled,
                delegate { ImportLocal(pendingSite); }, PickVersion, LinkInstalled, UpdateInstalled, RemoveInstalled, OpenSiteInformation,
                () => ExternalCampaigns.VisibleForChannel(externalCampaigns.All(), AppChannel.IsDevelopment),
                delegate { EditExternal(null); }, EditExternal, ShowPlayRecords, activity.Summary,
                async delegate { await RestoreBaseCampaign(); }, async item => { await LaunchExternal(item, true); },
                (item, episode) => item.kind == "dedicated" ? PlayDedicated(item, episode) : LaunchExternal(item, false, episode),
                dedicatedLibrary.IsInstalled, dedicatedLibrary.NeedsUpdate, dedicatedLibrary.Version,
                item => notificationFeed != null && notificationFeed.IsNewCampaign(item.id), MarkCampaignViewed,
                async item => { await InstallDedicated(item); }, dedicatedLibrary.VoiceLabel, OpenCreator, dedicatedLibrary.NeedsRepair,
                id => activity.Snapshot(id).seconds,
                async item => { await ManualBankBackup(item); },
                item => ConfigureApplyMode(item),
                item => CampaignApplyMode.Name(applyModeStore.Resolve(item)) +
                    (applyModeStore.IsCustomMode&&applyModeStore.IsSlotLocked(item.slot)?
                        " · 계열 CCM 고정":
                     applyModeStore.IsCustomMode&&applyModeStore.IsOverride(item.id)?
                        " · 캠페인별 지정":
                     applyModeStore.IsCustomMode&&applyModeStore.IsSlotOverride(item.slot)?
                        " · 계열 설정":" · 전체 설정"),
                RequiresApplyModeChange,loadThumbnail,item=>OpenLiveEntry(item.id,true),dedicatedClearMarks.Contains,ToggleDedicatedClear);
            if (AppChannel.HasThemedUi)
                installedView.SetOptimizedScrolling(LiveTheme.Current == LiveTheme.Classic);
            archivePage.Controls.Add(archiveView); distributionPage.Controls.Add(distributionView); installedPage.Controls.Add(installedView);
            if (AppChannel.HasThemedUi) InitializeLiveHub(profileRoot);
            string assets = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets"), icon = Path.Combine(assets, "archive.ico");
            if (File.Exists(icon)) Icon = new Icon(icon);
            var layout = Table(1, AppChannel.HasThemedUi ? 3 : 2);
            layout.Padding = new Padding(30, 0, 30, 14);
            int navigationRow = AppChannel.HasThemedUi ? 1 : 0;
            int contentRow = AppChannel.HasThemedUi ? 2 : 1;
            liveShellLayout = layout;
            liveNavRow = navigationRow;
            if (AppChannel.HasThemedUi) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, AppChannel.HasThemedUi && LiveTheme.Current != LiveTheme.Classic ? 0 : 74));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);
            if (AppChannel.HasThemedUi)
            {
                commandDeck = new HangarCommandDeck(ChangeLiveTheme,
                    delegate { ShowPage(homePage); },
                    delegate { ShowPage(archivePage); },
                    delegate { ShowPage(installedPage); },
                    delegate { ShowPage(installedPage); installedView.SelectSlot("nco"); },
                    delegate { if (!busy && !distributionView.DownloadInProgress) ImportLocal(null);
                        else status.Text = "진행 중인 작업을 마친 뒤 ZIP 가져오기를 사용해 주세요."; },
                    delegate { StartLiveIntro(true); });
                modeHeader.Dock = DockStyle.Fill;
                commandDeck.Dock = DockStyle.Fill;
                modeHeader.Controls.Add(commandDeck);
                layout.Controls.Add(modeHeader, 0, 0);
                commandDeck.RefreshSkin();
            }
            navigation.Padding = new Padding(0, 14, 0, 0);
            navigation.Controls.Add(Button("아카이브", delegate { ShowPage(archivePage); }));
            navigation.Controls.Add(Button("내 캠페인", delegate { ShowPage(installedPage); }));
            navigation.Controls.Add(Button("설정", delegate { ShowPage(settingsPage); }));
            foreach (MetalButton button in navigation.Controls) button.Appearance = ButtonAppearance.Navigation;
            var header = Table(5, 1);
            optimizedNavigationHeader=header;
            header.Visible=!AppChannel.HasThemedUi||LiveTheme.Current==LiveTheme.Classic; header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 410)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            bool fittingNavigation = false;
            Action fitNavigation = delegate
            {
                    if (fittingNavigation || (AppChannel.HasThemedUi && LiveTheme.Current != LiveTheme.Classic)) return;
                fittingNavigation = true;
                try
                {
                    int width = navigation.Padding.Horizontal, height = 0;
                    foreach (Control button in navigation.Controls)
                    {
                        button.Size = button.GetPreferredSize(Size.Empty);
                        width += button.Width + button.Margin.Horizontal;
                        height = Math.Max(height, button.Height + button.Margin.Vertical);
                    }
                    if (header.ColumnStyles[0].Width != width) header.ColumnStyles[0].Width = width;
                    float rowHeight = Math.Max(74, height + navigation.Padding.Vertical + 8);
                    if (layout.RowStyles[navigationRow].Height != rowHeight)
                        layout.RowStyles[navigationRow].Height = rowHeight;
                }
                finally { fittingNavigation = false; }
            };
            header.Layout += delegate { fitNavigation(); };
            foreach (Control button in navigation.Controls)
            {
                button.FontChanged += delegate { fitNavigation(); }; button.TextChanged += delegate { fitNavigation(); };
                button.HandleCreated += delegate { fitNavigation(); };
            }
            status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleRight; status.Font = new Font(Font.FontFamily, 10);
            status.ForeColor = GlassTheme.Muted; status.AutoEllipsis = true;
            header.Controls.Add(navigation, 0, 0); header.Controls.Add(status, 1, 0);
            layout.Controls.Add(header, 0, navigationRow);
            var youtube = new MetalButton { Name="optimizedYoutubeButton", Text = "", AccessibleName = "DEAD SIGNAL CINEMA 유튜브 채널 열기",
                Size = new Size(52, 48), Anchor = AnchorStyles.Right, Margin = new Padding(6, 0, 0, 0), Cursor = Cursors.Hand };
            var youtubeImage = new Bitmap(30, 30);
            using (var graphics = Graphics.FromImage(youtubeImage))
            {
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var bounds = new Rectangle(0, 4, 30, 22);
                using (var shape = GlassTheme.Round(bounds, 6))
                using (var red = new SolidBrush(Color.FromArgb(220, 35, 35))) graphics.FillPath(red, shape);
                using (var white = new SolidBrush(Color.White))
                    graphics.FillPolygon(white, new[] { new Point(bounds.X + 12, bounds.Y + 6), new Point(bounds.X + 12, bounds.Y + 16), new Point(bounds.X + 21, bounds.Y + 11) });
            }
            youtube.LeadingIcon = youtubeImage;
            youtube.Disposed += delegate { youtubeImage.Dispose(); };
            youtube.Click += delegate {
                Process.Start("https://www.youtube.com/@deadsignalcinema");
            };
            header.Controls.Add(youtube, 2, 0);
            notifications.Name="optimizedNotificationsButton";
            notifications.Size=youtube.Size;
            notifications.Anchor = AnchorStyles.Right; notifications.Margin = new Padding(6, 0, 0, 0);
            notifications.Click += async delegate {
                await ShowNotifications();
            };
            header.Controls.Add(notifications, 3, 0);
            optimizedSupportButton.Name="optimizedSupportButton";
            optimizedSupportButton.Text="";
            optimizedSupportButton.IconName="support";
            optimizedSupportButton.AccessibleName="모더·후원 탭 열기";
            optimizedSupportButton.AccessibleDescription="아카이브의 모더·후원 페이지로 이동합니다.";
            optimizedSupportButton.Anchor=AnchorStyles.Right;
            optimizedSupportButton.Margin=youtube.Margin;
            optimizedSupportButton.Size=youtube.Size;
            optimizedSupportButton.Font=new Font("맑은 고딕",10,FontStyle.Bold);
            optimizedSupportButton.Click+=async delegate {await OpenOptimizedSupport();};
            header.Controls.Add(optimizedSupportButton,4,0);
            screen.Dock = DockStyle.Fill; layout.Controls.Add(screen, 0, contentRow);
            foreach (Panel page in Pages()) { page.Dock = DockStyle.Fill; page.BackColor = GlassTheme.Background; screen.Controls.Add(page); }

            settings = Table(1, AppChannel.HasThemedUi ? 7 : 5);
            settings.Padding = new Padding(0, 16, 0, 12);
            settings.AutoSize = false;
            for (int i = 0; i < settings.RowCount; i++) settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var settingsTitle = SurfaceTable(1, 2);
            settingsTitle.Margin = new Padding(0, 0, 0, 20);
            settingsTitle.Controls.Add(ContentLabel("설정", 17.25f, true), 0, 0);
            settingsTitle.Controls.Add(ContentLabel("경로, 캠페인 적용 방식, 앱 관리 기능을 설정합니다.", 9.75f), 0, 1);
            settings.Controls.Add(settingsTitle, 0, 0);
            var pathsGroup = Group("경로 설정", "게임 위치와 파일을 보관하는 위치를 한곳에서 확인합니다.");
            pathSettings = SurfaceTable(1, 4);
            pathSettings.Margin = new Padding(0, 12, 0, 0);
            pathsGroup.Controls.Add(pathSettings, 0, 2); settings.Controls.Add(pathsGroup.Parent, 0, 1);
            var paths = PathSettingRow(pathSettings, 0, "게임 경로", "스타크래프트 II");
            game.ReadOnly = true; game.BackColor = GlassTheme.Field; game.ForeColor = ForeColor;
            game.Text = Storage.ResolveGame(preferenceFile, library.Current().gameRoot) ?? "게임 경로 미설정";
            var gameField = new GlassSearchField(game) { Dock = DockStyle.Fill, MinimumSize = new Size(0, 52), Margin = new Padding(0, 0, 12, 0) };
            var pickGame = SettingButton("경로 선택", async delegate { await PickGame(); });
            conflictingControls.Add(pickGame);
            paths.Controls.Add(PathFieldLine(gameField, pickGame), 0, 0);
            paths.Controls.Add(PathHint("StarCraft II.exe가 있는 폴더를 선택하세요."), 0, 1);
            var restoreGame = SettingButton("기본 캠페인 되돌리기", async delegate {
                if (!busy) await RestoreBaseCampaign();
            });
            conflictingControls.Add(restoreGame);
            var maintenance = Group("업데이트 · 기록 · 복구", "필요할 때 실행하는 관리 기능입니다.");
            var tools = SurfaceTable(2, 9); tools.Margin = new Padding(0, 10, 0, 0);
            tools.ColumnStyles.Clear(); tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            refresh = SettingButton("사이트 목록 새로고침", async delegate { await RefreshSite(); }); tools.Controls.Add(refresh, 0, 0);
            tools.Controls.Add(SettingButton("앱 업데이트 확인", async delegate { await CheckAppUpdate(true); }), 0, 1);
            tools.Controls.Add(SettingButton("설치·다운로드 기록", delegate { AppDialog.Info(this, jobs.Count == 0 ? "이번 실행의 기록이 없습니다." : String.Join("\n", jobs), "이번 실행의 기록"); }), 0, 2);
            tools.Controls.Add(SettingButton("실패한 전환 복구", async delegate { await Recover(); }), 0, 3);
            tools.Controls.Add(SettingButton("설치 상태 점검·자가 복구", async delegate { await InspectAndRepairActive(); }), 0, 4);
            tools.Controls.Add(SettingButton("뱅크 백업 확인·누락 복원", async delegate { await ManageBankSnapshots(); }), 0, 5);
            tools.Controls.Add(restoreGame, 0, 6);
            tools.Controls.Add(SettingButton("외부 연동 번역 복구·제거", async delegate { try{await RemoveExternalRootOverlay();}catch(Exception error){Error(error);} }), 0, 7);
            tools.Controls.Add(SettingButton("오류 진단 및 제보", delegate { HangarDiagnostics.Open(this); }), 0, 8);
            string[] descriptions = { "사이트의 신규 캠페인과 버전 정보를 다시 확인합니다.", "현재 앱 v" + AppUpdate.DisplayVersion(AppUpdate.Current.ToString()) + " · 새 버전을 확인하고 동의 후 설치합니다.", "이번 실행의 기록을 봅니다.", "중단된 파일 전환의 복구 기록을 재생합니다.", "metadata.txt 누락·외부 변경 등으로 전환·삭제가 막혔을 때 보관본을 확인하고 안전 복구합니다. 변경된 파일은 별도 백업합니다.", "전환 전에 저장한 뱅크 스냅샷을 확인합니다. 빠진 파일만 복원하고 이미 존재하는 다른 내용은 덮어쓰지 않습니다.", "격납고가 적용한 파일만 적용 전 백업으로 되돌립니다. ZIP·뱅크·세이브는 유지합니다.", "외부 연동 번역 파일의 적용 기록과 원본을 검증하여 이전 상태로 복구합니다.", "개인 경로와 계정 정보를 제외한 진단 결과를 복사합니다." };
            for (int i = 0; i < descriptions.Length; i++)
            {
                var description = ContentLabel(descriptions[i], 9.75f);
                description.Anchor = AnchorStyles.Left | AnchorStyles.Right; description.TextAlign = ContentAlignment.MiddleLeft;
                description.Margin = new Padding(0, i == 0 ? 0 : 12, 0, i == descriptions.Length - 1 ? 0 : 12);
                tools.Controls.Add(description, 1, i);
                var button = tools.GetControlFromPosition(0, i);
                button.AutoSize = false; button.MinimumSize = new Size(250, 50); button.Anchor = AnchorStyles.Left;
                maintenanceButtons.Add((MetalButton)button);
                ((Button)button).TextAlign = ContentAlignment.MiddleLeft;
                button.Margin = new Padding(0, i == 0 ? 0 : 12, 24, i == descriptions.Length - 1 ? 0 : 12);
            }
            bool sizingTools = false;
            Action sizeTools = delegate {
                if (sizingTools) return;
                sizingTools = true;
                try
                {
                    var sizes = maintenanceButtons.Select(button => button.GetPreferredSize(Size.Empty)).ToList();
                    var largest = new Size(Math.Max(250, sizes.Max(s => s.Width)), Math.Max(50, sizes.Max(s => s.Height)));
                    foreach (var button in maintenanceButtons) button.Size = largest;
                }
                finally { sizingTools = false; }
            };
            foreach (var button in maintenanceButtons)
            {
                button.FontChanged += delegate { sizeTools(); }; button.HandleCreated += delegate { sizeTools(); };
                button.TextChanged += delegate { sizeTools(); };
            }
            conflictingControls.AddRange(new Control[] { refresh, tools.GetControlFromPosition(0, 1), tools.GetControlFromPosition(0, 3), tools.GetControlFromPosition(0, 4), tools.GetControlFromPosition(0, 5), tools.GetControlFromPosition(0, 7) });
            sizeTools();
            tools.CellPaint += delegate(object sender, TableLayoutCellPaintEventArgs e)
            {
                if (e.Row > 0) using (var pen = new Pen(Color.FromArgb(23, 255, 255, 255)))
                    e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Top, e.CellBounds.Right, e.CellBounds.Top);
            };
            maintenance.Controls.Add(tools, 0, 2); settings.Controls.Add(maintenance.Parent, 0, 3);
            var storage = PathSettingRow(pathSettings, 2, "캠페인 보관소", "파일 백업 위치");
            storagePath.Text = root; storagePath.ReadOnly = true; storagePath.AccessibleName = "현재 캠페인 저장소 경로"; storagePath.BackColor = GlassTheme.Field; storagePath.ForeColor = ForeColor;
            var storageField = new GlassSearchField(storagePath) { Dock = DockStyle.Fill, MinimumSize = new Size(0, 52), Margin = new Padding(0, 0, 12, 0) };
            var changeStorage = SettingButton("보관소 경로 변경", async delegate { await ChangeStorage(); });
            conflictingControls.Add(changeStorage);
            var openStorage = SettingButton("폴더 열기", delegate { OpenInWindowsExplorer(root); });
            storage.Controls.Add(PathFieldLine(storageField, changeStorage, openStorage), 0, 0);
            storage.Controls.Add(PathHint("StarCraft II 게임 폴더 안이나 그 하위 폴더로 지정하지 마세요.", true), 0, 1);
            var downloadGroup = PathSettingRow(pathSettings, 1, "다운로드 경로", "받은 ZIP 파일");
            downloadPath.Text = downloadsRoot; downloadPath.ReadOnly = true; downloadPath.AccessibleName = "ZIP 다운로드 경로";
            downloadPath.BackColor = GlassTheme.Field; downloadPath.ForeColor = ForeColor;
            var downloadField = new GlassSearchField(downloadPath) { Dock = DockStyle.Fill, MinimumSize = new Size(0, 52), Margin = new Padding(0, 0, 12, 0) };
            var changeDownloads = SettingButton("다운로드 경로 변경", delegate { ChangeDownloads(); });
            conflictingControls.Add(changeDownloads);
            var openDownloads = SettingButton("폴더 열기", delegate { Directory.CreateDirectory(downloadsRoot); OpenInWindowsExplorer(downloadsRoot); });
            downloadGroup.Controls.Add(PathFieldLine(downloadField, changeDownloads, openDownloads), 0, 0);
            downloadGroup.Controls.Add(PathHint("ZIP만 저장합니다. 경로를 바꿔도 캠페인 보관소와 백업은 이동하지 않습니다."), 0, 1);
            var applyOptions = Group("캠페인 적용", "설치 후 적용 여부와 확인창, 이전 버전 정리를 설정합니다.");
            applyConfirmation.Text = "캠페인 적용 전 확인창 표시";
            applyConfirmation.ForeColor = GlassTheme.Text; applyConfirmation.BackColor = Color.Transparent;
            applyConfirmation.AutoSize = true; applyConfirmation.Dock = DockStyle.Fill;
            applyConfirmation.Margin = new Padding(0, 16, 0, 0);
            MoveJournalWriter.JournalProof applyPreferenceProof;
            var applyPreference=ApplyPreference.Load(applyPreferenceFile,out applyPreferenceProof);
            applyConfirmation.Checked = applyPreference.showConfirmation;
            autoApplyAfterInstall.Text = "설치 후 바로 적용";
            autoApplyAfterInstall.ForeColor = GlassTheme.Text;
            autoApplyAfterInstall.BackColor = Color.Transparent;
            autoApplyAfterInstall.AutoSize = true; autoApplyAfterInstall.Dock = DockStyle.Fill;
            autoApplyAfterInstall.Margin = new Padding(0, 16, 0, 0);
            autoApplyAfterInstall.Checked = applyPreference.autoApplyAfterInstall;
            autoLaunchAfterInstall.Checked = autoApplyAfterInstall.Checked && applyPreference.autoLaunchAfterInstall;
            autoRemovePreviousVersions.Text = "적용 성공 후 이전 버전 자동 정리";
            autoRemovePreviousVersions.ForeColor = GlassTheme.Text; autoRemovePreviousVersions.BackColor = Color.Transparent;
            autoRemovePreviousVersions.AutoSize = true; autoRemovePreviousVersions.Dock = DockStyle.Fill;
            autoRemovePreviousVersions.Margin = new Padding(0, 16, 0, 0);
            autoRemovePreviousVersions.Checked = applyPreference.autoRemovePreviousVersions;
            autoDeleteDownloadedZip.Text = "설치 후 ZIP 자동 삭제";
            autoDeleteDownloadedZip.ForeColor = GlassTheme.Text; autoDeleteDownloadedZip.BackColor = Color.Transparent;
            autoDeleteDownloadedZip.AutoSize = true; autoDeleteDownloadedZip.Dock = DockStyle.Fill;
            autoDeleteDownloadedZip.Margin = new Padding(0, 16, 0, 0);
            autoDeleteDownloadedZip.Checked = applyPreference.autoDeleteDownloadedZip;
            conflictingControls.AddRange(new Control[] { applyConfirmation, autoApplyAfterInstall, autoLaunchAfterInstall, autoRemovePreviousVersions, autoDeleteDownloadedZip });
            bool savingApplyOption = false;
            EventHandler saveApplyOption = delegate(object sender, EventArgs e) {
                if (savingApplyOption) return;
                var changed = (CheckBox)sender;
                bool apply = autoApplyAfterInstall.Checked || (changed == autoLaunchAfterInstall && autoLaunchAfterInstall.Checked);
                bool launch = apply && autoLaunchAfterInstall.Checked;
                try { applyPreferenceProof=ApplyPreference.Save(applyPreferenceFile, new ApplyPreference {
                    showConfirmation = applyConfirmation.Checked,
                    autoApplyAfterInstall = apply,
                    autoLaunchAfterInstall = launch,
                    autoRemovePreviousVersions = autoRemovePreviousVersions.Checked,
                    autoDeleteDownloadedZip = autoDeleteDownloadedZip.Checked },applyPreferenceProof); }
                catch (Exception error)
                {
                    savingApplyOption = true; changed.Checked = !changed.Checked; savingApplyOption = false;
                    Error(error);
                    return;
                }
                savingApplyOption = true;
                autoApplyAfterInstall.Checked = apply;
                autoLaunchAfterInstall.Checked = launch;
                savingApplyOption = false;
            };
            applyConfirmation.CheckedChanged += saveApplyOption;
            autoApplyAfterInstall.CheckedChanged += saveApplyOption;
            autoLaunchAfterInstall.CheckedChanged += saveApplyOption;
            autoRemovePreviousVersions.CheckedChanged += saveApplyOption;
            autoDeleteDownloadedZip.CheckedChanged += saveApplyOption;
            applyOptions.RowCount = 8;
            for (int i = 0; i < 5; i++) applyOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            autoLaunchAfterInstall.Text = "설치 및 적용 후 바로 실행";
            autoLaunchAfterInstall.AutoSize = true;
            autoLaunchAfterInstall.ForeColor = GlassTheme.Text;
            autoLaunchAfterInstall.Margin = autoApplyAfterInstall.Margin;
            var installActions = new FlowLayoutPanel { AutoSize=true, Dock=DockStyle.Top, WrapContents=false, Margin=Padding.Empty };
            installActions.Controls.AddRange(new Control[]{autoApplyAfterInstall,autoLaunchAfterInstall});
            applyOptions.Controls.Add(installActions, 0, 2);
            var autoApplyDescription = ContentLabel("ZIP 가져오기·아카이브 다운로드 후 등록에 성공하면 캠페인 적용까지 진행합니다. 게임이 실행 중이면 안전을 위해 적용하지 않습니다.", 9.75f);
            autoApplyDescription.Margin = new Padding(28, 6, 0, 0);
            applyOptions.Controls.Add(autoApplyDescription, 0, 3);
            applyOptions.Controls.Add(applyConfirmation, 0, 4);
            var confirmationDescription = ContentLabel("체크하면 캠페인을 종료하고 게임 메뉴로 나왔는지 확인합니다. 해제하면 경고창 없이 바로 적용합니다.", 9.75f);
            confirmationDescription.Margin = new Padding(28, 6, 0, 0); applyOptions.Controls.Add(confirmationDescription, 0, 5);
            applyOptions.Controls.Add(autoRemovePreviousVersions, 0, 6);
            var cleanupDescription = ContentLabel("체크하면 적용 성공 후 같은 캠페인의 이전 보관 버전만 휴지통으로 보냅니다.\n최신·현재 적용 버전, 다운로드 ZIP·뱅크·세이브는 유지합니다.", 9.75f);
            cleanupDescription.Margin = new Padding(28, 8, 0, 0);
            applyOptions.Controls.Add(cleanupDescription, 0, 7);
            applyOptions.Controls.Add(autoDeleteDownloadedZip, 0, 8);
            var zipCleanupDescription = ContentLabel("격납고가 직접 다운로드한 ZIP만 등록 완료 후 소유권과 SHA-256을 다시 확인해 삭제합니다. 외부에서 가져온 ZIP, 실패·취소한 ZIP 및 수정된 ZIP은 보존합니다.", 9.75f);
            zipCleanupDescription.Margin = new Padding(28, 7, 0, 0);
            applyOptions.Controls.Add(zipCleanupDescription, 0, 9);
            applyOptions.RowCount = 18;
            applyOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            applyOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            backupBanksOnSwitch.Text = "모드 전환 전에 연결 뱅크 자동 백업 (완전 CCM 제외)";
            backupBanksOnSwitch.ForeColor = GlassTheme.Text;
            backupBanksOnSwitch.BackColor = Color.Transparent;
            backupBanksOnSwitch.AutoSize = true;
            backupBanksOnSwitch.Dock = DockStyle.Fill;
            backupBanksOnSwitch.Margin = new Padding(0, 16, 0, 0);
            backupBanksOnSwitch.Checked = BankSafety.Enabled(root);
            bool adjustingBankOption = false;
            backupBanksOnSwitch.CheckedChanged += delegate {
                if (adjustingBankOption) return;
                try { BankSafety.Configure(root, backupBanksOnSwitch.Checked); }
                catch (Exception error)
                {
                    adjustingBankOption = true;
                    backupBanksOnSwitch.Checked = !backupBanksOnSwitch.Checked;
                    adjustingBankOption = false;
                    Error(error);
                }
            };
            conflictingControls.Add(backupBanksOnSwitch);
            applyOptions.Controls.Add(backupBanksOnSwitch, 0, 10);
            var bankBackupDescription = ContentLabel("CCM에 직접 연결된 뱅크만 SHA-256 검증해 백업합니다.\n" +
                "기본·논CCM·미연결 제외(0개면 건너뜀). 원본 이동·삭제 및 자동 격리 없음.", 9.75f);
            bankBackupDescription.Margin = new Padding(28, 8, 0, 0);
            applyOptions.Controls.Add(bankBackupDescription, 0, 11);
            autoConnectBanks.Text = "캠페인 실행 중 신규·변경 뱅크 자동 연결 (기본 켜짐)";
            autoConnectBanks.ForeColor = GlassTheme.Text;
            autoConnectBanks.BackColor = Color.Transparent;
            autoConnectBanks.AutoSize = true;
            autoConnectBanks.Dock = DockStyle.Fill;
            autoConnectBanks.Margin = new Padding(0, 14, 0, 0);
            autoConnectBanks.Checked = BankAutoLinkOptions.Enabled(root);
            bool adjustingAutoConnect = false;
            autoConnectBanks.CheckedChanged += delegate {
                if (adjustingAutoConnect) return;
                try { BankAutoLinkOptions.Configure(root, autoConnectBanks.Checked); }
                catch (Exception error) {
                    adjustingAutoConnect = true; autoConnectBanks.Checked = !autoConnectBanks.Checked;
                    adjustingAutoConnect = false; Error(error);
                }
            };
            conflictingControls.Add(autoConnectBanks);
            applyOptions.Controls.Add(autoConnectBanks, 0, 12);
            var autoConnectHelp = ContentLabel(
                "실제 임무 맵/모드가 열렸을 때 두 차례 안정적으로 확인된 전용 뱅크만 연결합니다. " +
                "기본 스타2·아케이드 추정·소속 불명 파일은 자동 연결하거나 이동하지 않습니다. " +
                "뱅크 자동 백업은 별도 옵션이며 기본 꺼짐입니다.", 9.75f);
            autoConnectHelp.Margin = new Padding(28, 7, 0, 0);
            applyOptions.Controls.Add(autoConnectHelp, 0, 13);
            backupOnApplyRemove.Text = "캠페인 적용·해제 때만 연결 뱅크 1회 백업 (전체 자동 백업과 독립)";
            backupOnApplyRemove.ForeColor=GlassTheme.Text;
            backupOnApplyRemove.BackColor=Color.Transparent;
            backupOnApplyRemove.AutoSize=true;
            backupOnApplyRemove.Dock=DockStyle.Fill;
            backupOnApplyRemove.Margin=new Padding(0,14,0,0);
            backupOnApplyRemove.Checked=BankOneShotBackup.Enabled(root);
            bool adjustingOneShot=false;
            backupOnApplyRemove.CheckedChanged += delegate {
                if (adjustingOneShot) return;
                try { BankOneShotBackup.Configure(root,backupOnApplyRemove.Checked); }
                catch(Exception error) {
                    adjustingOneShot=true;backupOnApplyRemove.Checked=!backupOnApplyRemove.Checked;
                    adjustingOneShot=false;Error(error);
                }
            };
            conflictingControls.Add(backupOnApplyRemove);
            applyOptions.Controls.Add(backupOnApplyRemove,0,14);
            var oneShotHelp=ContentLabel(
                "자동 백업 설정이 꺼져 있어도 캠페인을 적용하거나 해제할 때 한 번만 SHA-256 백업을 생성합니다. " +
                "이는 뱅크를 이동하는 정리 기능과 별개입니다.",9.75f);
            oneShotHelp.Margin=new Padding(28,7,0,0);
            applyOptions.Controls.Add(oneShotHelp,0,15);
            Action refreshModeScope=null;
            var modeScopeGroup=Group("모드 설정 범위 전환","모든 캠페인 변경과 캠페인별 커스텀 변경 중 하나만 선택합니다. 선택하지 않은 쪽은 비활성화됩니다.");
            var modeScopeButtons=SurfaceTable(1,2);
            modeScopeButtons.Margin=new Padding(0,12,0,0);
            var allScopeButton=SettingButton("모든 캠페인 변경",delegate{
                applyModeStore.SetSelectionMode("all");
                refreshModeScope();
            });
            var customScopeButton=SettingButton("캠페인별 커스텀 변경",delegate{
                applyModeStore.SetSelectionMode("custom");
                refreshModeScope();
            });
            allScopeButton.Dock=DockStyle.Fill;allScopeButton.MinimumSize=new Size(0,44);
            customScopeButton.Dock=DockStyle.Fill;customScopeButton.MinimumSize=new Size(0,44);
            modeScopeButtons.Controls.Add(allScopeButton,0,0);
            modeScopeButtons.Controls.Add(customScopeButton,0,1);
            modeScopeGroup.Controls.Add(modeScopeButtons,0,2);
            conflictingControls.Add(allScopeButton);conflictingControls.Add(customScopeButton);
            var applyModeChange = SettingButton("전체 적용 방식 선택", delegate {
                ConfigureApplyMode(null);
            });
            applyModeChange.Margin = new Padding(0, 14, 0, 0);
            applyModeChange.MinimumSize = new Size(245, 46);
            applyModeChange.Anchor = AnchorStyles.Left;
            conflictingControls.Add(applyModeChange);
            applyOptions.RowCount = 22;


            applyModeCurrentLabel.Dock = DockStyle.Fill;
            applyModeCurrentLabel.Margin = new Padding(28, 7, 0, 12);
            applyModeCurrentLabel.Text = "현재 전체 적용 방식: " +
                CampaignApplyMode.Name(applyModeStore.Global) +
                (applyModeStore.IsCustomMode?
                    " · 캠페인별 커스텀 변경 모드가 활성화되어 있습니다.":
                    " · 모든 캠페인 변경 모드가 활성화되어 있습니다.");

            var slotModeGroup = Group("캠페인별 커스텀 변경", "자날·군심·공유·노바 각각 네 가지 적용 방식 중 하나를 선택합니다. 모든 캠페인 변경 모드에서는 이 항목이 비활성화됩니다.");
            var slotModeButtons = SurfaceTable(2, 2);
            slotModeButtons.Margin = new Padding(0, 12, 0, 0);
            string[] slotIds = { "wol", "hots", "lotv", "nco" };
            string[] slotNames = { "자유의 날개(WoL)", "군단의 심장(HotS)", "공허의 유산(LotV)", "노바 비밀 작전(Nova)" };
            string[] slotButtonTexts = { "자날(WoL) · 적용 방식", "군심(HotS) · 적용 방식", "공유(LotV) · 적용 방식", "노바(Nova) · 적용 방식" };
            for (int i = 0; i < slotIds.Length; i++)
            {
                string slot = slotIds[i], label = slotNames[i];
                var button = SettingButton(slotButtonTexts[i], delegate { ConfigureCampaignSlotMode(slot, label); });
                button.AccessibleName = label + " · 적용 방식 설정";
                button.MinimumSize = new Size(0, 48); button.Dock = DockStyle.Fill;
                button.Margin = new Padding(0, 5, 10, 5);
                slotModeButtons.Controls.Add(button, i % 2, i / 2);
                conflictingControls.Add(button);
            }
            slotModeGroup.Controls.Add(slotModeButtons, 0, 2);
            applyOptions.RowCount = 22;
            applyOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            applyOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            refreshModeScope=delegate{
                bool custom=applyModeStore.IsCustomMode;
                bool available=!busy&&!distributionView.DownloadInProgress;
                allScopeButton.Primary=!custom;
                customScopeButton.Primary=custom;
                allScopeButton.Enabled=available;
                customScopeButton.Enabled=available;
                applyModeChange.Enabled=available&&!custom;
                foreach(Control button in slotModeButtons.Controls)button.Enabled=available&&custom;
                applyModeCurrentLabel.Text="현재 전체 적용 방식: "+CampaignApplyMode.Name(applyModeStore.Global)+
                    (custom?" · 캠페인별 커스텀 변경 모드":" · 모든 캠페인 변경 모드");
            };
            refreshApplyModeScope=refreshModeScope;
            refreshModeScope();
            var modeSection=Group("모드 적용 방식","1. 적용 범위를 선택하고 2. 해당 범위의 적용 방식을 설정합니다.");
            modeSection.Parent.Name="campaignModeSettingsGroup";
            var modeSections=SurfaceTable(1,4);modeSections.AutoSize=true;modeSections.Dock=DockStyle.Fill;
            modeSections.Controls.Add(modeScopeGroup.Parent,0,0);modeSections.Controls.Add(applyModeChange,0,1);
            modeSections.Controls.Add(applyModeCurrentLabel,0,2);modeSections.Controls.Add(slotModeGroup.Parent,0,3);
            modeSection.Controls.Add(modeSections,0,2);applyOptions.Controls.Add(modeSection.Parent,0,16);
            applyOptions.RowCount=17;while(applyOptions.RowStyles.Count>17)applyOptions.RowStyles.RemoveAt(applyOptions.RowStyles.Count-1);
            settings.Controls.Add(applyOptions.Parent, 0, 2);
            var banks = PathSettingRow(pathSettings, 3, "뱅크 폴더", "");
            bankFolders.AccessibleName = "열 뱅크 폴더";
            bankFolders.Dock = DockStyle.Fill; bankFolders.MinimumSize = new Size(0, 52);
            bankFolders.Margin = new Padding(0, 0, 12, 0);
            bankFolders.DropDownWidth = 850; bankFolders.Enabled = false;
            var findBankFolder = SettingButton("폴더 찾기", delegate {
                try { RefreshBankFolders(BankDocuments()); }
                catch (Exception error) { bankStatus.Text = "뱅크 폴더를 확인하지 못했습니다. 접근 권한을 확인하세요."; Error(error); }
            });
            openBankFolder = SettingButton("뱅크 폴더 열기", delegate {
                try {
                    string path = bankFolders.SelectedItem as string;
                    if (path == null || !Directory.Exists(path))
                        throw new IOException("선택한 뱅크 폴더가 없습니다. 폴더 찾기를 다시 눌러 주세요.");
                    OpenInWindowsExplorer(path);
                }
                catch (Exception error) { Error(error); }
            });
            openBankFolder.Enabled = false;
            banks.Controls.Add(PathFieldLine(bankFolders, findBankFolder, openBankFolder), 0, 0);
            var organizeUnlinked = SettingButton("미연결 뱅크 정리", async delegate {
                await ReviewUnlinkedBanks();
            });
            organizeUnlinked.Anchor = AnchorStyles.Left;
            organizeUnlinked.Margin = new Padding(0, 9, 0, 4);
            banks.Controls.Add(organizeUnlinked, 0, 1);
            conflictingControls.Add(organizeUnlinked);
            var observeBanks = SettingButton("뱅크 변경 관찰 · 후보 확인", async delegate {
                await ReviewBankObservation();
            });
            observeBanks.Anchor = AnchorStyles.Left;
            observeBanks.Margin = new Padding(0, 9, 0, 4);
            banks.Controls.Add(observeBanks, 0, 2);
            conflictingControls.Add(observeBanks);
            banks.Controls.Add(PathHint("CCM 소속을 직접 확인한 뱅크만 CCM과 연결하세요. 기본 스타2·논CCM·미연결 파일은 자동 백업 대상에서 제외합니다. 수동 미연결 정리는 별도 확인이 필요합니다."), 0, 3);
            bankStatus.Margin = new Padding(0, 8, 0, 0); banks.Controls.Add(bankStatus, 0, 4);
            bankStatus.Visible = false;
            var recoverBankSwitch=SettingButton("중단된 뱅크 보관·이동 복구", async delegate {
                if(busy)return;
                try {
                    if(BankPlacement.HasPendingRepair(root))
                    {
                        await RepairBankConnection();return;
                    }
                    if(!BankPlacement.HasPending(root)) {
                        AppDialog.Info(this,"복구할 미완료 이동 기록이 없습니다. 기존 뱅크는 그대로입니다.",
                            "뱅크 보관 복구");return;
                    }
                    if(!AppDialog.Confirm(this,
                        "미완료 뱅크 이동 manifest를 역순으로 검증하며 원래 폴더로 되돌립니다. "+
                        "동일 파일이 새로 생성돼 내용이 달라졌다면 덮어쓰지 않고 중단합니다. "+
                        "게임과 실행 전환기를 먼저 모두 종료해 주세요.",
                        "뱅크 이동 원상복구","검증 후 복구","취소"))return;
                    var action=BankQuarantineRecovery.Recover(root,BankDocuments(),
                        Path.Combine(root,"transaction"),library.Current().active);
                    lastBankApplicationWarning=null;
                    lastBankApplicationCampaign=null;
                    if(hubReady)await PushLiveHubData();
                    AppDialog.Info(this,action=="finalized"?
                        "현재 게임 적용 상태와 뱅크 보관본을 확인해 "+
                        "기록을 확정했습니다. 게임 모드는 변경하지 않았습니다.":
                        "검증된 파일만 뱅크 원위치로 되돌렸습니다. "+
                        "현재 적용 중인 게임 모드는 그대로 유지됩니다. "+
                        "충돌 파일을 덮어쓰지 않았으며 전체 ZIP 백업도 유지했습니다.",
                        "뱅크 복구 완료");
                }
                catch(Exception error){ Error(error); }
            });
            recoverBankSwitch.Anchor=AnchorStyles.Left;
            recoverBankSwitch.Margin=new Padding(0,9,0,4);
            banks.Controls.Add(recoverBankSwitch,0,5);
            conflictingControls.Add(recoverBankSwitch);
            var preserveCollision=SettingButton("충돌한 새 뱅크 별도 보관 후 복구", async delegate {
                if(busy)return;
                try
                {
                    string approvedRoot=root,approvedDocs=BankDocuments();
                    var approvedState=library.Current();
                    bool pending=BankPlacement.HasPending(approvedRoot);
                    var candidate=pending ?
                        BankConflictPreservation.FindSingleConflict(approvedRoot,approvedDocs) :
                        BankConflictPreservation.FindSingleStoredConflict(approvedRoot,approvedDocs);
                    if(!AppDialog.Confirm(this,
                        "실제 복구 충돌이 확인됐습니다. 아래 새로운 진행 파일을 "+
                        "덮어쓰지 않고 격납고의 별도 보관소에 SHA-256 검증 사본으로 "+
                        "보관한 뒤, 기존 진행 뱅크를 원래 위치로 복원합니다.\n\n"+
                        "현재 경로: "+candidate.path+
                        "\n현재 내용 SHA-256: "+candidate.currentSha+
                        "\n기존 복구본 SHA-256: "+candidate.expectedSha+
                        "\n\n둘을 자동 병합하지 않으며, 어느 쪽 진행이 최신인지는 "+
                        "판단하지 않습니다. 실행 중인 스타2를 모두 종료해야 합니다. "+
                        "별도 사본이 검증되지 않으면 원본을 이동하지 않습니다.",
                        "실제 세이브 파일 충돌 1건 · 별도 보존",
                        "별도 보관 후 복구","취소"))return;
                    if(busy||distributionView.DownloadInProgress||
                        !String.Equals(root,approvedRoot,StringComparison.OrdinalIgnoreCase)||
                        !String.Equals(BankDocuments(),approvedDocs,StringComparison.OrdinalIgnoreCase)||
                        !Data.SameState(library.Current(),approvedState))
                        throw new IOException("승인 후 적용 상태 또는 보관 위치가 변경됐습니다. 다시 확인해 주세요.");
                    var result=pending ?
                        BankConflictPreservation.PreserveAndRecover(approvedRoot,approvedDocs,
                            Path.Combine(approvedRoot,"transaction"),approvedState.active,candidate) :
                        BankConflictPreservation.PreserveStoredConflict(approvedRoot,approvedDocs,
                            Path.Combine(approvedRoot,"transaction"),candidate);
                    lastBankApplicationWarning=null;
                    lastBankApplicationCampaign=null;
                    if(hubReady)await PushLiveHubData();
                    AppDialog.Info(this,"서로 다른 진행 데이터를 모두 보존했습니다. "+
                        "충돌한 새 파일: "+result.archivedBank+
                        "\n보관 확인 기록: "+result.manifest+
                        "\n기존 뱅크 처리: "+result.restored+
                        "\n\n게임 파일과 캠페인 설정은 변경하지 않았습니다.",
                        "뱅크 충돌 복구 완료");
                }
                catch(Exception error){ Error(error); }
            });
            preserveCollision.Anchor=AnchorStyles.Left;
            preserveCollision.Margin=new Padding(0,9,0,4);
            banks.Controls.Add(preserveCollision,0,6);
            conflictingControls.Add(preserveCollision);
            bankStatus.TextChanged += delegate { bankStatus.Visible = !String.IsNullOrWhiteSpace(bankStatus.Text); };
            if (AppChannel.HasThemedUi && uiLook != null)
            {
                var looks = Group("게임 UI 디자인", "테마와 작업 진행 표시 방식을 설정합니다.");
                var lookButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
                    BackColor = Color.Transparent, WrapContents = true, Margin = new Padding(0, 10, 0, 0) };
                foreach (var palette in LiveTheme.Modes)
                {
                    // Classic still works internally; do not expose it as a UI-edit choice.
                    if (palette == LiveTheme.Classic) continue;
                    var choice = palette;
                    var button = SettingButton(choice.Name + " UI", delegate { ChangeLiveTheme(choice); });
                    button.MinimumSize = new Size(128, 49);
                    button.Margin = new Padding(0, 0, 10, 7);
                    button.AutoSize = true;
                    lookButtons.Controls.Add(button);
                }
                var workBrowseCheck = new CheckBox { AutoSize = true, Checked = uiLook.Value.browseWhileWorking,
                    Text = "작업 진행 박스만 표시 (해제: 전체 화면)", ForeColor = GlassTheme.Text,
                    BackColor = Color.Transparent, Margin = new Padding(15, 12, 0, 0),
                    Font = new Font("맑은 고딕", 10, FontStyle.Bold) };
                workBrowseCheck.CheckedChanged += async delegate {
                    uiLook.Value.browseWhileWorking = workBrowseCheck.Checked;
                    uiLook.Save();
                    await PushLiveHubPreferences();
                    UpdateHubWorkState();
                };
                lookButtons.Controls.Add(workBrowseCheck);
                var replay = SettingButton("시작 연출 다시 보기", delegate { StartLiveIntro(true); });
                replay.Margin = new Padding(0, 0, 10, 7);
                lookButtons.Controls.Add(replay);
                looks.Controls.Add(lookButtons, 0, 2);
                settings.Controls.Add(looks.Parent, 0, 4);
                // Native settings already belong to optimization mode.
                // The themed settings retain their switch back to this mode.

            }
            noticesText.Text = "커캠 격납고 v" + AppUpdate.DisplayVersion(AppUpdate.Current.ToString()) + " · " + AppChannel.Label + "\nCCM © 2022 7thAce / GiantGrantGames\n오픈소스 고지: THIRD-PARTY-NOTICES.txt · WebView2-LICENSE.txt";
            noticesText.Font = new Font(Font.FontFamily, 9, FontStyle.Regular);
            noticesText.ForeColor = GlassTheme.Muted; noticesText.BackColor = Color.Transparent;
            noticesText.AutoSize = true; noticesText.Dock = DockStyle.Top; noticesText.TextAlign = ContentAlignment.MiddleRight;
            noticesText.Margin = new Padding(0, 8, 0, 0);
            settings.Controls.Add(noticesText, 0, AppChannel.HasThemedUi ? 6 : 4);
            settingsPage.Controls.Add(new DarkScrollPanel(settings, compositeChildren: true) { Dock = DockStyle.Fill });
            BuildUpdateOffer();
            foreach (Control control in Descendants(settings).Concat(new Control[] { settings }))
            {
                control.TextChanged += delegate { settingsLayoutDirty = true; };
                control.FontChanged += delegate { settingsLayoutDirty = true; };
            }
            string cached = Path.Combine(root, "catalogue.js");
            if (!File.Exists(cached)) cached = Path.Combine(assets, "catalogue.js");
            try { if (File.Exists(cached)) catalogue = Data.ParseCatalogue(File.ReadAllText(cached)); }
            catch (Exception error) { status.Text = "저장된 목록 확인 필요 · " + error.Message; }
            try {
                notificationFeed = new NotificationFeed(Path.Combine(profileRoot, "notifications.json"), catalogue);
                notifications.UnreadCount = notificationFeed.UnreadCount;
            }
            catch (Exception error) { notifications.Enabled = false; status.Text = "알림 기록 확인 필요 · " + error.Message; }
            AutoLinkExisting();
            ShowPage(AppChannel.HasThemedUi && LiveTheme.Current != LiveTheme.Classic ?
                homePage : archivePage);
            Shown += async delegate
            {
                // A missing SC2 installation needs guidance; this is NOT the
                // first-run mode selection (which remains disabled).
                // Prompt before the archive sibling HWND initializes so the
                // native dialog cannot be covered by its WebView2 window.
                if (isolated) return;
                try { await PromptForMissingGamePathOnStartup(); await RetryAutoDownloadedZipCleanup(); }
                catch (Exception error)
                {
                    if (!IsDisposed) ShowGamePathFailure(game.Text, error);
                }
            };
            Shown += delegate
            {
                // Offline isolated WinForms regression checks must not start
                // WebView2 or let its deferred startup override native page
                // navigation midway through narrow/wide settings inspection.
                if (isolated && !online) return;
                if (AppChannel.HasThemedUi && LiveTheme.Current != LiveTheme.Classic)
                    BeginInvoke(new Action(EnsureLiveHub));
                else BeginInvoke(new Action(EnterArchive));
            };
            // The saved default remains Conflict (existing Hangar behavior).
            // No automatic mode-selection prompt on first or later launches.
            // The global mode is changed only through the settings action.
            if (online && !isolated)
            {
                Shown += async delegate { appUpdateTimer.Start(); siteNewsTimer.Start(); await CheckAppUpdate(false); };
                appUpdateTimer.Tick += async delegate { await CheckAppUpdate(false); };
                siteNewsTimer.Tick += async delegate {
                    if (busy || appUpdateInProgress) return;
                    string gameRoot = game.Text;
                    bool gameRunning;
                    try { gameRunning = await Task.Run(() => !String.IsNullOrWhiteSpace(ExternalCampaigns.GameProcess(gameRoot))); }
                    catch { return; } // If game state is uncertain, defer the periodic catalogue/disk refresh.
                    if (!gameRunning && !busy && !appUpdateInProgress) await RefreshSite();
                };
            }
            Disposed += delegate { appUpdateTimer.Dispose(); siteNewsTimer.Dispose(); };
            if (!isolated)
            {
                Shown += async delegate { activityTimer.Start(); await PollActivity(); };
                activityTimer.Tick += async delegate { await PollActivity(); };
            }
            Disposed += delegate { thumbnails.Dispose(); activityTimer.Dispose(); activity.Flush(); processTime.Flush(); };
            zipDrop = new ZipDropTarget(installedView, delegate {
                return (currentPage == installedPage || currentPage == archivePage ||
                    currentPage == settingsPage || (AppChannel.HasThemedUi && currentPage == homePage)) &&
                    !busy && !distributionView.DownloadInProgress;
            }, ImportDropped);
            // Use the existing checked ZIP import, including the optional
            // post-install Apply flow, from every normal launcher page.
            zipDrop.AddSurface(archivePage);
            zipDrop.AddSurface(settingsPage);
            if (AppChannel.HasThemedUi) zipDrop.AddSurface(homePage);
            zipDrop.AddSurface(this, false); zipDrop.AddSurface(navigation); zipDrop.AddSurface(status);
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                // Keep the window alive while downloading/verifying an update,
                // but let it exit after the separate updater has acknowledged
                // readiness. Otherwise its 120s parent wait never completes.
                if (!appUpdateExitApproved && (busy || distributionView.DownloadOrImportInProgress))
                { e.Cancel = true; status.Text = "작업을 마치거나 배포처의 다운로드 취소를 눌러 주세요."; }
            };
            // Approved reset already captured the old geometry. Do not
            // republish a fresh preference after confirmation just to close.
            FormClosed += delegate { if(PendingDataReset==null)WindowSize.Save(this, windowPreference); thumbnails.Dispose(); };
            var backMouse = new BackMouseFilter(this, GoBack);
            Application.AddMessageFilter(backMouse);
            FormClosed += delegate { Application.RemoveMessageFilter(backMouse); };
            if (AppChannel.HasThemedUi)
            {
                LiveTheme.RecolorTree(this, LiveTheme.Classic, LiveTheme.Current);
                // The theme option now controls real work/loading animation;
                // do not play a timer-based fake boot when no work is underway.
            }
        }
        IEnumerable<Panel> Pages()
        {
            // Page ownership follows the enabled UI, in both release channels.
            return AppChannel.HasThemedUi
                ? new[] { homePage, archivePage, installedPage, settingsPage, distributionPage }
                : new[] { archivePage, installedPage, settingsPage, distributionPage };
        }
        Label Label(string text, float size)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, ForeColor = GlassTheme.Muted, BackColor = Color.Transparent, AutoEllipsis = false,
                Font = new Font(Font.FontFamily, size, size > 12.5f ? FontStyle.Bold : FontStyle.Regular), TextAlign = ContentAlignment.MiddleLeft };
        }
        Button Button(string text, EventHandler handler)
        {
            var button = new MetalButton { Text = text, AutoSize = true, Height = 44, MinimumSize = new Size(100, 44), Margin = new Padding(3),
                Font = new Font(Font.FontFamily, 12.5f, FontStyle.Bold) };
            button.Click += handler; return button;
        }
        void RefreshBankFolders(string documents)
        {
            if(isolated&&!String.Equals(Path.GetFullPath(documents),Path.GetFullPath(BankDocuments()),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Isolated Bank inventory cannot use another Documents root.");
            string previous = bankFolders.SelectedItem as string;
            bankFolders.Items.Clear(); bankFolders.Enabled = false; openBankFolder.Enabled = false;
            string[] paths = Storage.BankDirectories(documents);
            bankFolders.Items.AddRange(paths);
            if (paths.Length > 0)
            {
                bankFolders.SelectedIndex = Math.Max(0, Array.IndexOf(paths, previous));
                bankFolders.Enabled = true; openBankFolder.Enabled = true;
            }
            bankStatus.Text = paths.Length == 0
                ? "생성된 뱅크 폴더가 없습니다. 게임에서 뱅크가 저장된 뒤 다시 찾아 주세요."
                : paths.Length + "개 폴더를 찾았습니다. 계정·프로필 경로를 선택한 뒤 여세요.";
        }
        Image ExternalCover(Campaign item,Size maximum)
        {
            string key = item.thumbnail ?? "";
            if (key.Length > 0)
            {
                string path = Path.IsPathRooted(key) ? key : Data.Under(root, key);
                using (var original = Image.FromFile(path)) return ThumbnailStore.CopyForDisplay(original,maximum);
            }
            else
            {
                using(var bitmap = new Bitmap(960, 540))
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var icon = ExternalCampaigns.MapIcon())
                    {
                        graphics.Clear(Color.FromArgb(15, 21, 33));
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        graphics.DrawImage(icon, new Rectangle(380, 150, 200, 200));
                        TextRenderer.DrawText(graphics, "전용 캠페인", Font, new Rectangle(100, 380, 760, 60),
                            GlassTheme.Text, TextFormatFlags.HorizontalCenter);
                    }
                    return ThumbnailStore.CopyForDisplay(bitmap,maximum);
                }
            }
        }
        void EditExternal(Campaign item) { EditExternal(item, null); }
        void EditExternal(Campaign item, string suggestedName)
        {
            if (busy) return;
            try
            {
                using (var dialog = new ExternalCampaignDialog(item, game.Text, suggestedName))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        var saved = externalCampaigns.Save(item == null ? null : item.id, dialog.CampaignName,
                            dialog.LauncherMap, dialog.Cover, game.Text, dialog.InstallationMode, dialog.LaunchMode, dialog.LauncherExecutable, dialog.EpisodeMaps);
                        installedView.Reveal(catalogue, saved);
                        status.Text = "실행 바로가기 연결 완료 · 다운로드·설치나 게임 파일 변경은 하지 않았습니다.";
                    }
            }
            catch (Exception error) { Error(error); }
        }
        void ShowPlayRecords(Campaign item)
        {
            if (busy) return;
            using (var dialog = new RecordsDialog(activity, item,
                isolated ? Path.Combine(root, "fixture-documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                library.CatalogueId(item.id) == "revolite"))
                dialog.ShowDialog(this);
            installedView.UpdateRecordSummary();
        }
        async Task PollActivity()
        {
            if (busy || activityPolling || IsDisposed || String.IsNullOrWhiteSpace(game.Text)) return;
            activityPolling = true;
            string gameRoot = game.Text;
            try
            {
                string process = await Task.Run(() => ExternalCampaigns.GameProcess(gameRoot));
                if (IsDisposed || busy) return;
                State current = await Task.Run(() => library.Current());
                if (IsDisposed || busy) return;
                string observedBank = externalSession ?? current.active;
                if(process!=null)bankSaveObservedProcess=process;
                else if(bankSaveObservedProcess!=null) {
                    string exitedBankSaveProcess=bankSaveObservedProcess;
                    bankSaveObservedProcess=null; // once per observed game exit
                    if(externalSession==null && !String.IsNullOrWhiteSpace(current.active) &&
                        !String.IsNullOrWhiteSpace(current.versionKey)) {
                        try {
                            int connected=await Task.Run(()=> {
                                var item=library.FindVersion(current.active,current.versionKey);
                                if(item==null || !CampaignApplyMode.ForCcm(item))return 0;
                                CcmSaveArchive.ObserveHubGameExit(root,library.CcmSaveDocuments,item,exitedBankSaveProcess);
                                var previous=new HashSet<string>(CcmSaveArchive.Latest(root,item,
                                    library.CcmSaveDocuments).Where(x=>x.observedDuringApplication).Select(x=>x.sha256),StringComparer.OrdinalIgnoreCase);
                                library.CaptureCcmSaves(item);
                                return BankAutoConnect.ConnectAfterObservedSave(root,library.CcmSaveDocuments,
                                    current,item,previous,()=> {
                                        var fresh=library.Current();
                                        return fresh.active==current.active && fresh.versionKey==current.versionKey &&
                                            String.Equals(fresh.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase);
                                    });
                            });
                            if(connected>0 && !IsDisposed) {
                                status.Text="검증된 저장 기준 뱅크 "+connected+"개 연결·보관 갱신 · 이전 원본 유지";
                                if(hubReady)await PushLiveHubData();
                            }
                        }catch(Exception bankError) {
                            if(!IsDisposed)status.Text="저장·뱅크 자동 확인 보류 · 사용은 계속 가능합니다 · "+bankError.Message;
                        }
                    }
                }

                if (externalSession != null)
                {
                    if (process != null && externalProcess == null) externalProcess = process;
                    else if (externalProcess != null && externalProcess != process) { externalSession = null; externalProcess = null; externalMissionMaps = null; }
                    else if (externalProcess == null && (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency >= externalPendingUntil)
                    { externalSession = null; externalMissionMaps = null; status.Text = "게임 실행을 2분 동안 확인하지 못해 기록 대기를 종료했습니다. 설치 자료와 시작 맵을 확인해 주세요."; }
                }
                // Detect actual map/mod use, not just the existence of SC2_x64.
                // No evidence = no time. Unknown external map transitions pause
                // counting rather than inflating the total with menu time.
                CampaignMissionGuard.Evidence mission = null;
                if (process != null)
                {
                    string activeExternal = externalSession;
                    string[] maps = externalMissionMaps;
                    mission = await Task.Run(() => activeExternal == null
                        ? activityMissionProbe.Observe(current,(double)Stopwatch.GetTimestamp()/Stopwatch.Frequency)
                        : CampaignMissionGuard.DetectExternalMaps(gameRoot, maps));
                }
                if (IsDisposed || busy) return;
                // A loaded CCM mod is not proof that the player is inside
                // this CCM. Standalone, co-op and Arcade missions can run
                // while the CCM remains applied. Bank linking therefore
                // requires an actual SC2-owned CCM .SC2Map handle.
                CampaignMissionGuard.Evidence bankMission=null;
                if(process!=null && externalSession==null)
                {
                    bankMission=CampaignMissionGuard.IsCampaignMapPath(
                        mission==null?null:mission.relativePath) ? mission :
                        null;
                }
                if(IsDisposed || busy)return;
                string confirmedBankMap=BankMissionGate.Allows(current,process,
                    externalSession,bankMission) ? bankMission.relativePath : null;
                string id = MissionPlaytimeGate.CountableWithLegacyNonCcm(process, externalSession, current.active, mission);
                double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                processTime.Observe(process, now);
                // The tracker only records metadata. It never mutates an SC2Bank.
                // Isolated QA uses fixture-documents rather than real accounts.
                try {
                    // The 10-second heartbeat is not permission to scan storage.
                    // Only a confirmed CCM map may trigger Bank discovery, and that
                    // relatively expensive scan is limited to one pass every 30 seconds.
                    if (process == null || confirmedBankMap == null) {
                        bankAutoConnect.Suspend();
                        nextBankAutoConnectPoll = 0;
                    }
                    else if (now >= nextBankAutoConnectPoll) {
                        nextBankAutoConnectPoll = now + 30.0;
                        // BankMissionGate already proves this exact map belongs to
                        // current.active. Passing only that ID avoids Library.All()
                        // (all installed manifests) on every activity tick.
                        int connected = await Task.Run(() => {
                            bankAutoConnect.ConfigureCampaignForMap(current,confirmedBankMap);
                            return bankAutoConnect.Poll(
                            process, current.active, true,
                            new[] { current.active }, confirmedBankMap,
                            () => {
                            try
                            {
                                if(externalSession!=null ||
                                    !String.Equals(ExternalCampaigns.GameProcess(gameRoot),
                                        process,StringComparison.Ordinal))return false;
                                var fresh=CampaignMissionGuard.Revalidate(current,bankMission);
                                return BankMissionGate.Allows(current,process,null,fresh) &&
                                    String.Equals(fresh.relativePath,confirmedBankMap,
                                        StringComparison.OrdinalIgnoreCase);
                            }
                            catch(Exception) { return false; }
                        }); });
                    if (connected > 0 && !IsDisposed)
                        status.Text = "캠페인 뱅크 " + connected + "개 신규 자동 연결 · 파일은 그대로 유지";
                    if(bankAutoConnect.NeedsReview>0 && !IsDisposed)
                        status.Text="소속 미확인 새 뱅크 "+bankAutoConnect.NeedsReview+
                            "개 발견 · 자동 연결하지 않았습니다. "+
                            "설정 → 미연결 뱅크 정리에서 파일을 개별 확인하세요.";
                    if(connected>0 && hubReady && !IsDisposed)
                        await PushLiveHubData();
                    }
                }
                catch(Exception bankError) {
                    if (!IsDisposed)
                        status.Text = "뱅크 자동 연결 보류(파일 변경 없음) · " + bankError.Message;
                }
                await Task.Run(() => {
                    activity.ObserveTime(id, id == null ? null : process, now);
                    // A Bank is useful only while a countable mission is active.
                    // Menus, loading screens and an idle Hangar must not reread it.
                    if (process != null && id != null && observedBank != null)
                        activity.PollBank(observedBank);
                });
                if (!IsDisposed) {
                    installedView.UpdateRecordSummary();
                    if(hubReady&&hubWeb!=null&&hubWeb.CoreWebView2!=null)
                    {
                        var record = observedBank == null ? null : activity.Snapshot(observedBank);
                        await hubWeb.ExecuteScriptAsync("window.UiLab.setActivityTotals("+
                            Data.Json.Serialize(new { cleared=activity.ClearedCampaigns, seconds=processTime.Seconds,
                                campaignActivity=record == null ? null : new {
                                    id=observedBank, playSeconds=record.seconds, missions=record.missions,
                                    clears=record.clears, bankLinked=!String.IsNullOrWhiteSpace(record.bankPath),
                                    needsReview=record.needsReview, lastMission=record.lastMission,
                                    bankError=record.bankError, completedMissions=record.completed.ToArray()
                                } })+")");
                    }
                }
            }
            catch (Exception error)
            {
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                if (!IsDisposed) status.Text = "플레이 기록 확인 필요 · " + error.Message;
            }
            finally { activityPolling = false; }
        }
        async Task<bool> RestoreBaseCampaign()
        {
            if (busy || distributionView.DownloadInProgress) return false;
            if (await HandlePendingTransitionRecovery("적용 해제")) return false;
            try
            {
                if (library.IsVanillaCcmActive)
                {
                    bool fullCcm = library.IsVanillaCcmFullActive;
                    if (!AppDialog.Confirm(this,
                        (fullCcm ? "완전 CCM 방식으로 복사한 캠페인 파일을 원본 CCM 방식대로 해제합니다. " :
                            "CCM+격납고 호환 방식으로 복사한 캠페인 파일을 기존 호환 방식대로 해제합니다. ") +
                        "겹쳐 있던 다른 모드 파일까지 복구하는 기능은 아닙니다. " +
                         (fullCcm ? "뱅크 백업·이동·복원을 하지 않습니다." :
                            "기존 CCM+격납고 호환 방식과 동일하게 Bank 자동 이동은 하지 않습니다."),
                        fullCcm ? "완전 CCM 방식 적용 해제" : "CCM+격납고 호환 적용 해제", "해제", "취소")) return false;
                    SetBusy(true);
                    try
                    {
                        await RunWork(fullCcm ? "완전 CCM 방식 적용 해제" : "CCM+격납고 호환 적용 해제", progress => {
                            if(fullCcm)library.RestoreVanillaCcm((BankSwitchPreview)null,skipBankManagement:true);
                            else {
                                string warning=BackupConfiguredOutgoing(library.Current(),null,null,
                                    game.Text,progress);
                                library.RestoreVanillaCcmCompatibility();
                                lastBankApplicationWarning=warning;
                                lastBankApplicationCampaign=null;
                            }
                            return true;
                        });
                        installedView.Reload(catalogue);
                        status.Text = fullCcm ? "완전 CCM 방식 적용 해제 완료" : "CCM+격납고 호환 적용 해제 완료";
                        if (hubReady) await PushLiveHubData();
                        return true;
                    }
                    finally { SetBusy(false); }
                }
                if (library.Current().active == null)
                {
                    library.RestoreBase();
                    externalSession = null; externalProcess = null;
                    status.Text = "되돌릴 격납고 적용이 없습니다. 외부 런처가 바꾼 파일은 복원하지 않습니다."; return true;
                }
                State retire=null;
                if (!await EnsureActiveCcmReady("이전 적용 기록을 해제합니다. 확인할 수 있는 원본만 되돌립니다.","적용 기록 해제",s=>retire=s)) return false;
                if(retire!=null)
                {
                    SetBusy(true);
                    try
                    {
                        await RunWork("적용 기록 해제",progress=>{library.DiscardBrokenApplication(retire,progress);return true;});
                        installedView.Reload(catalogue);
                        status.Text="이전 적용 기록을 해제했습니다. 확인할 수 없는 원본은 복원하지 않았습니다.";
                        if(hubReady)await PushLiveHubData();
                        return true;
                    }
                    finally { SetBusy(false); }
                }
                if (!AppDialog.Confirm(this, "격납고가 적용한 파일을 적용 전 백업 상태로 되돌립니다.\n순정 파일을 새로 설치하는 기능은 아닙니다.\n보관 모드·ZIP·뱅크·세이브·플레이 기록은 유지합니다.\n외부 런처·CCM이 바꾼 미등록 파일은 복원 대상이 아닙니다.",
                    "기본 캠페인 되돌리기", "기본 캠페인 되돌리기")) return false;
                bool cancelled=false;
                bool fileOnly=library.Current().applyMode==CampaignApplyMode.Conflict;
                if(fileOnly)bankPreflightWarning=null;
                var bankPlan=fileOnly?null:PrepareBankSwitch(null,out cancelled);
                if(cancelled)return false;
                SetBusy(true);
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                await RunWork("기본 캠페인 되돌리기", progress => {
                    BankSwitchJournal moved=null;
                    string bankWarning=bankPreflightWarning;
                    try {
                        string moveWarning;
                        bool fullCheckpointTaken=false;
                        if(fileOnly)moveWarning=BackupConfiguredOutgoing(library.Current(),
                            null,null,game.Text,progress);
                        else moved=TryOptionalBankMovement(bankPlan,null,game.Text,false,
                            progress,out moveWarning,out fullCheckpointTaken);
                        if(moveWarning!=null)bankWarning=moveWarning;
                        if(moved==null && bankWarning!=null)
                        {
                            string required=BankHandoffSafety.RequiredRestorationError(
                                root,BankDocuments(),bankPlan,null,false,bankWarning);
                            if(required!=null)bankWarning=required;
                        }
                        library.BackupThisTransition=moved==null&&!fullCheckpointTaken?
                            (bankWarning!=null?(bool?)false:
                                BankOneShotBackup.Enabled(root)?(bool?)true:null):false;
                        library.BankSidecarsPaused=bankWarning!=null ||
                            BankPlacement.HasPending(root) && moved==null;
                        library.BankPauseReason=bankWarning;
                        library.BankSidecarsOptional=true;
                        library.SkipBankSidecarsThisTransition=fileOnly;
                        try {library.RestoreBase(progress);}
                        finally {
                            library.BankSidecarsOptional=false;
                            library.SkipBankSidecarsThisTransition=false;
                            library.BankSidecarsPaused=false;
                            library.BankPauseReason=null;
                        }
                        if(library.LastBankWarning!=null)bankWarning=library.LastBankWarning;
                        if(moved!=null)
                            try {BankPlacement.CompleteDeployment(root,BankDocuments(),
                                moved,library.Current().active);}
                            catch(Exception bankError){bankWarning=bankError.Message;}
                        lastBankApplicationWarning=bankWarning;
                        lastBankApplicationCampaign=library.Current().active;
                        return true;
                    }
                    catch {
                        if(moved!=null && library.Current().active==moved.fromCampaign)
                            BankPlacement.Rollback(root,BankDocuments());
                        throw;
                    }
                });
                externalSession = null; externalProcess = null; installedView.Reload(catalogue);
                status.Text = "기본 캠페인 되돌리기 완료 · 적용 전 백업 상태로 복원했습니다." +
                    (library.LastBankSnapshot == null ? "" : " · 뱅크 별도 백업 완료") +
                    (bankPlan != null && bankPlan.unavailableCount > 0 ?
                        " · 개인 보관 등으로 이동된 뱅크 "+bankPlan.unavailableCount+
                        "개는 복원하지 못했습니다. 보관 위치를 확인하세요." : "") +
                    (lastBankApplicationWarning==null?"":" · 뱅크 처리만 보류됨")+
                    " 외부 런처 변경은 제외입니다.";
                if(lastBankApplicationWarning!=null)
                    AddJob("기본 캠페인 복원은 완료 · 뱅크만 보류됨: "+
                        lastBankApplicationWarning);
                if(hubReady)await PushLiveHubData();
                NotifyPendingBankPlayRisk();
                return true;
            }
            catch (Exception error) { Error(error); return false; }
            finally { SetBusy(false); }
        }
        bool EnsureBankPlaySafe()
        {
            if(!BankPlaySafety.HasUnresolvedMove(root))return true;
            if(!isolated) {
                try {
                    string repaired=BankQuarantineRecovery.RecoverAutomatically(root,BankDocuments(),
                        Path.Combine(root,"transaction"),library.Current().active);
                    if(!BankPlaySafety.HasUnresolvedMove(root)) {
                        status.Text="뱅크 중단 기록 자동 복구 완료 · 기존 진행 원본 검증";
                        AddJob("뱅크 자동 복구 완료: "+repaired);
                        return true;
                    }
                } catch(Exception error) {
                    AddJob("뱅크 자동 복구 보류 · 원본 유지: "+error.Message);
                }
            }
            status.Text="뱅크 자동 복구 대기 · 적용·게임 실행은 계속 이용할 수 있습니다. 기존 파일은 유지합니다.";
            AddJob("Bank 복구 보류 · 게임 실행 허용 · 기존 진행 연결은 별도 확인 필요");
            return true;
        }
        void NotifyPendingBankPlayRisk()
        {
            if(!BankPlaySafety.HasUnresolvedMove(root))return;
            status.Text="모드 파일 적용 완료 · 뱅크 이동 복구 미완료 · "+
                "기존 뱅크 연결은 별도 확인 필요 · 게임 실행은 계속 이용 가능합니다.";
            AddJob("모드 파일만 적용 완료 · 뱅크 이동 미완료. 게임 실행 전 복구 필요.");
            AddJob("Bank 상태 안내만 유지 · 적용과 실행은 계속 이용 가능");
        }
        Task<bool> LaunchExternal(Campaign item, bool openAuthorLauncher = false, int episode = 0)
        {
            if (busy || distributionView.DownloadInProgress) return Task.FromResult(false);
            // External/author launchers are not the active managed CCM.
            // A pending managed CCM Bank journal is not sufficient evidence
            // to refuse these independent launch routes.
            try
            {
                bool author = openAuthorLauncher || ExternalCampaigns.LaunchMode(item) == "author-launcher";
                string directMission = null;
                if (!openAuthorLauncher && episode == 0 && OdysseyMissionDialog.Supports(item, game.Text))
                {
                    using (var chooser = new OdysseyMissionDialog(game.Text))
                    {
                        if (chooser.ShowDialog(this) != DialogResult.OK) return Task.FromResult(false);
                        directMission = chooser.SelectedMap;
                    }
                }
                // A direct mission bypasses the SC2 engine's potentially
                // failing GameSetNextMap handoff. It never patches the map.
                var start = directMission != null
                    ? ExternalCampaigns.LaunchInfo(new Campaign {
                        kind = "external", launchMode = "map", launcherMap = directMission }, game.Text)
                    : openAuthorLauncher ? ExternalCampaigns.AuthorLauncherInfo(item) :
                        ExternalCampaigns.LaunchInfo(item, game.Text, episode);
                ExternalCampaigns.RequireGameClosed(game.Text);
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                using (var process = Process.Start(start))
                    if (process == null) throw new IOException("실행 요청을 시작하지 못했습니다.");
                if (author)
                {
                    externalSession = null; externalProcess = null; externalMissionMaps = null;
                    status.Text = "제작자 런처 열기 요청 완료 · 설치·업데이트·게임 실행은 해당 런처에서 진행하세요. 런처 경유 시간은 자동 기록하지 않습니다.";
                    return Task.FromResult(true);
                }
                externalSession = item.id; externalProcess = null;
                externalMissionMaps = directMission != null ? new[] { directMission } :
                    ExternalCampaigns.LaunchMode(item) == "episodes"
                        ? (item.episodeMaps ?? new string[0]).Where(m => !String.IsNullOrWhiteSpace(m)).ToArray()
                        : new[] { item.launcherMap };
                externalPendingUntil = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency + 120;
                status.Text = "전용 캠페인 실행 요청 완료 · " + item.name +
                    (directMission == null ? episode == 0 ? "" : " · 에피소드 " + episode :
                        " · 임무 직접 실행: " + Path.GetFileNameWithoutExtension(directMission)) +
                    " · 게임 실행 확인 후 시간을 기록합니다.";
                return Task.FromResult(true);
            }
            catch (Exception error) { externalSession = null; externalProcess = null; externalMissionMaps = null; Error(error); return Task.FromResult(false); }
        }
        TableLayoutPanel Group(string title, string description)
        {
            var panel = new MetalPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(24), Margin = new Padding(0, 0, 0, 16) };
            var table = SurfaceTable(1, 3); panel.Controls.Add(table);

            Color accent = title == "경로 설정" ? Color.FromArgb(86, 169, 248) :
                title == "캠페인 적용" ? Color.FromArgb(34, 221, 203) : Color.FromArgb(246, 187, 112);
            var bar = new Panel { Dock = DockStyle.Top, Height = 100, Margin = new Padding(0, 0, 0, 12),
                BackColor = Color.Transparent, AccessibleName = title + " 구역" };
            bar.Paint += delegate(object sender, PaintEventArgs e) {
                if (bar.Width < 4 || bar.Height < 4) return;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var rect = new Rectangle(1, 1, bar.Width - 3, bar.Height - 3);
                using (var path = GlassTheme.Round(rect, 12))
                using (var fill = new System.Drawing.Drawing2D.LinearGradientBrush(rect,
                    Color.FromArgb(48, 63, 89), Color.FromArgb(23, 32, 50), 0f))
                using (var edge = new Pen(Color.FromArgb(105, accent)))
                using (var stripe = new SolidBrush(accent))
                {
                    e.Graphics.FillPath(fill, path); e.Graphics.DrawPath(edge, path);
                    var state = e.Graphics.Save(); e.Graphics.SetClip(path);
                    e.Graphics.FillRectangle(stripe, rect.Left, rect.Top, 5, rect.Height);
                    e.Graphics.Restore(state);
                }
            };
            var copy = SurfaceTable(1, 2); copy.Dock = DockStyle.Fill;
            copy.Padding = new Padding(24, 9, 19, 9);
            copy.RowStyles[0] = new RowStyle(SizeType.Absolute, 41);
            // Group descriptions are not all one line. Let the text row size
            // itself and grow the header to its measured height instead of
            // clipping longer campaign-mode guidance at a fixed 32 pixels.
            copy.RowStyles[1] = new RowStyle(SizeType.AutoSize);
            var heading = ContentLabel(title, 12f, true); heading.ForeColor = Color.White;
            heading.TextAlign = ContentAlignment.MiddleLeft;
            copy.Controls.Add(heading, 0, 0);
            var subheading = ContentLabel(description, 9.25f);
            subheading.ForeColor = Color.FromArgb(205, 217, 234);
            subheading.TextAlign = ContentAlignment.MiddleLeft;
            copy.Controls.Add(subheading, 0, 1);
            Action fitHeader = delegate {
                int width = Math.Max(1, bar.ClientSize.Width - copy.Padding.Horizontal - subheading.Margin.Horizontal);
                int textHeight = TextLayout.Measure(subheading, description, width).Height + subheading.Padding.Vertical;
                int required = Math.Max(100, copy.Padding.Vertical + 41 + textHeight);
                if (bar.Height != required) bar.Height = required;
            };
            bar.SizeChanged += delegate { fitHeader(); };
            table.SizeChanged += delegate { fitHeader(); };
            bar.Controls.Add(copy);
            table.Controls.Add(bar, 0, 0);
            fitHeader();
            return table;
        }
        static TableLayoutPanel SurfaceTable(int columns, int rows)
        {
            var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = columns, RowCount = rows, Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Color.Transparent };
            for (int i = 0; i < columns; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < rows; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return table;
        }
        static TableLayoutPanel PathSettingRow(TableLayoutPanel parent, int index, string title, string subtitle)
        {
            var row = SurfaceTable(2, 1); row.Padding = new Padding(0, 18, 0, 18);
            row.ColumnStyles.Clear(); row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var caption = SurfaceTable(1, String.IsNullOrEmpty(subtitle) ? 1 : 2); caption.Margin = new Padding(0, 8, 20, 0);
            caption.Controls.Add(ContentLabel(title, 11.25f, true), 0, 0);
            if (!String.IsNullOrEmpty(subtitle))
            {
                var detail = ContentLabel(subtitle, 9); detail.Margin = new Padding(0, 4, 0, 0); caption.Controls.Add(detail, 0, 1);
            }
            var body = SurfaceTable(1, 4);
            row.Controls.Add(caption, 0, 0); row.Controls.Add(body, 1, 0);
            row.Paint += delegate(object sender, PaintEventArgs e) {
                using (var pen = new Pen(Color.FromArgb(30, Color.White))) e.Graphics.DrawLine(pen, 0, 0, row.Width, 0);
            };
            parent.Controls.Add(row, 0, index);
            return body;
        }
        static TableLayoutPanel PathFieldLine(Control field, params Control[] actions)
        {
            var line = SurfaceTable(actions.Length + 1, 1);
            line.ColumnStyles.Clear(); line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.RowStyles[0] = new RowStyle(SizeType.Absolute, 52);
            line.Controls.Add(field, 0, 0);
            for (int i = 0; i < actions.Length; i++)
            {
                line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); line.Controls.Add(actions[i], i + 1, 0);
            }
            return line;
        }
        static Label PathHint(string text, bool warning = false)
        {
            var label = ContentLabel(text, 9.75f); label.Margin = new Padding(0, 8, 0, 0);
            if (warning) label.ForeColor = Color.FromArgb(255, 223, 173);
            return label;
        }
        static Label ContentLabel(string text, float size, bool bold = false)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
                Font = new Font("맑은 고딕", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = bold ? GlassTheme.Text : GlassTheme.Muted, BackColor = Color.Transparent };
        }
        static MetalButton SettingButton(string text, EventHandler click)
        {
            var button = new MetalButton { Text = text, AutoSize = true, MinimumSize = new Size(110, 50),
                BlendWithSurface = true, Font = new Font("맑은 고딕", 11.25f, FontStyle.Bold), Margin = new Padding(0, 0, 10, 0) };
            button.Click += click; return button;
        }
        void UpdateLivePageChrome()
        {
            if (!AppChannel.HasThemedUi || liveShellLayout == null || currentPage == null) return;
            // Only a successfully loaded hub can replace the native navigation.
            bool immersive = currentPage == homePage && hubReady;
            liveShellLayout.Padding = immersive ? Padding.Empty : new Padding(30, 0, 30, 14);
            screen.Margin = immersive ? Padding.Empty : new Padding(3);
            homePage.Margin = Padding.Empty;
            liveShellLayout.RowStyles[0].Height = immersive || LiveTheme.Current == LiveTheme.Classic ? 0 : 132;
            // Archive-through-Support native navigation belongs to optimized
            // mode only. Rich themes retain their own titlebar and sidebar.
            bool optimized=LiveTheme.Current==LiveTheme.Classic;
            liveShellLayout.RowStyles[liveNavRow].Height=optimized?74:0;
            if(optimizedNavigationHeader!=null)optimizedNavigationHeader.Visible=optimized;
            if(commandDeck!=null)commandDeck.Visible=!immersive&&!optimized;
            liveShellLayout.PerformLayout();
        }
        void ShowPage(Panel page)
        {
            // The native WinForms pages belong to the optimized mode. When a
            // themed archive owns the viewport, retain that UI and expose the
            // requested destination as its corresponding in-theme section.
            if (AppChannel.HasThemedUi && RedirectHubNativePage(page)) return;
            if (currentPage != null && currentPage != page && !goingBack) pageHistory.Push(currentPage);
            bool changingSettings = currentPage != page && (currentPage == settingsPage || page == settingsPage);
            currentPage = page;
            UpdateLivePageChrome();
            if (page == installedPage && !busy) installedView.Reload(catalogue);
            bool openingSettings = page == settingsPage && !settingsPage.Visible;
            var settingsViewport = (DarkScrollPanel)settings.Parent;
            var settingsControls = changingSettings
                ? new Control[] { settings }.Concat(Descendants(settings)).ToArray() : new Control[0];
            foreach (Control control in settingsControls) control.SuspendLayout();
            try
            {
                screen.SuspendLayout();
                foreach (Panel other in Pages()) other.Visible = other == page;
                page.BringToFront();
                int selected = page == homePage ? -1 : page == installedPage ? 1 : page == settingsPage ? 2 : 0;
                for (int i = 0; i < navigation.Controls.Count; i++) { ((MetalButton)navigation.Controls[i]).Primary = i == selected; navigation.Controls[i].Invalidate(); }
                screen.ResumeLayout(true);
            }
            finally
            {
                bool measureSettings = openingSettings && (settingsLayoutDirty ||
                    settingsMeasuredWidth != Math.Max(1, settingsViewport.ClientSize.Width -
                        settingsViewport.Controls.OfType<DarkScrollBar>().Single().Width - 4));
                foreach (Control control in settingsControls.Reverse()) control.ResumeLayout(measureSettings);
                if (openingSettings)
                {
                    if (measureSettings) settings.PerformLayout();
                    settingsViewport.ArrangeContent(); settingsLayoutDirty = false;
                    settingsMeasuredWidth = settings.Width;
                }
            }
            if (page == archivePage && IsHandleCreated) EnterArchive();
            if (AppChannel.HasThemedUi && page == homePage && IsHandleCreated) EnsureLiveHub();
        }
        async void GoBack()
        {
            // Windows delivers XBUTTON1 to the native owner, while WebView2
            // may consume the HTML mouse event before it reaches JavaScript.
            // Route the same physical Back button through the active themed
            // navigation first; native archive and other pages retain their
            // original history behavior below.
            if (AppChannel.HasThemedUi && currentPage == homePage &&
                hubReady && hubWeb != null && !hubWeb.IsDisposed && hubWeb.CoreWebView2 != null)
            {
                try
                {
                    var handled = await hubWeb.ExecuteScriptAsync(
                        "window.UiLab && window.UiLab.navigateBack()");
                    if (handled == "true") return;
                }
                catch (Exception error)
                { System.Diagnostics.Trace.WriteLine("Hub mouse back: " + error.Message); }
            }
            if (currentPage == archivePage && archiveView.TryGoBack()) return;
            if (currentPage == distributionPage && distributionView.TryGoBack()) return;
            if (pageHistory.Count == 0) return;
            goingBack = true;
            try { ShowPage(pageHistory.Pop()); }
            finally { goingBack = false; }
        }
        async void EnterArchive()
        {
            try { await archiveView.OpenAsync(); await RefreshSite(); }
            catch (Exception error) { Error(error); }
        }
        async Task OpenOptimizedSupport()
        {
            try
            {
                ShowPage(archivePage);
                // Isolated QA verifies navigation and handler binding without
                // starting a real browser or opening external links.
                await archiveView.SupportFromHub();
            }
            catch(Exception error) { Error(error); }
        }
        async Task<bool> RefreshSite()
        {
            if (busy) return false;
            if (!online) { catalogueFreshFromNetwork=false; status.Text = "격리 예시 · 저장된 목록"; return true; }
            if (refreshing != null) return await refreshing;
            refreshing = LoadCatalogue();
            try { return await refreshing; }
            finally { refreshing = null; }
        }
        async Task<bool> LoadCatalogue()
        {
            status.Text = "사이트 목록 확인 중…"; refresh.Enabled = false;
            try
            {
                string cacheError=null;
                var next = await Task.Run(() => {
                    var fresh=Data.FetchCatalogue();
                    cacheError=Data.SaveCatalogueCache(Path.Combine(root,"catalogue.js"),fresh);
                    return fresh;
                });
                catalogue = next;
                catalogueFreshFromNetwork=true;
                if (notificationFeed != null)
                {
                    notificationFeed.ObserveSite(next);
                    RefreshNotificationBadges();
                }
                if (busy) deferredCatalogue = true;
                else AutoLinkExisting();
                if (!busy) status.Text = cacheError==null
                    ? "사이트 연결됨 · " + DateTime.Now.ToString("HH:mm") + " 확인 · " + catalogue.Count + "개 항목"
                    : "최신 목록 사용 중 · 오프라인 목록 저장 실패: "+cacheError;
                try
                {
                    await Task.Run(() => dedicatedLibrary.RefreshUpdateInfo(next, System.Threading.CancellationToken.None));
                    if (busy) deferredCatalogue = true;
                    else if (installedPage.Visible) installedView.Reload(catalogue);
                }
                catch (Exception error) {
                    if (!busy) {
                        if (installedPage.Visible) installedView.Reload(catalogue);
                        status.Text = "전용 캠페인 업데이트 확인 실패 · " + error.Message;
                    }
                }
                if(hubReady)await PushLiveHubData();
                return true;
            }
            catch (Exception error) {
                catalogueFreshFromNetwork=false;
                status.Text = "목록 갱신 실패 · 저장된 목록 유지 · " + error.Message;
            }
            finally { refresh.Enabled = !busy; }
            // C# cannot await inside a catch block. Re-publish the stale
            // catalogue state after leaving the handler, without showing
            // cached versions as newly refreshed site data.
            if(hubReady)await PushLiveHubData();
            return false;
        }
        async Task<bool> DownloadFromArchive(string url, string campaignId)
        {
            // External navigation is not an install operation. Guard against
            // accidental callers that would otherwise refresh the whole site.
            if(!ArchiveView.RequiresManagedArchiveLink(url))return false;
            if (busy || requesting || distributionView.DownloadInProgress) { status.Text = "진행 중인 작업을 먼저 마쳐 주세요."; return true; }
            requesting = true;
            try
            {
                bool fresh = await RefreshSite();
                string action, dedicatedId; int episode;
                if (DedicatedAction(url, out action, out dedicatedId, out episode))
                {
                    var campaign = catalogue.SingleOrDefault(c => c.id == dedicatedId && c.kind == "dedicated");
                    if (campaign == null) throw new InvalidOperationException("아카이브에 등록된 전용 캠페인이 아닙니다.");
                    if (!fresh && action != "play") throw new InvalidOperationException("사이트 목록을 갱신한 뒤 설치해 주세요.");
                    if (action == "play") await PlayDedicated(campaign, episode);
                    else await InstallDedicated(campaign);
                    return true;
                }
                var item = DistributionPolicy.Resolve(catalogue, url, campaignId);
                if (item == null)
                {
                    if(fresh&&String.IsNullOrEmpty(campaignId))return false;
                    AppDialog.Info(this,fresh
                        ? "현재 캠페인의 배포 주소와 일치하지 않습니다. 아카이브를 새로 고친 뒤 다시 선택해 주세요."
                        : "최신 목록을 불러오지 못했고 저장된 목록에서도 배포 주소를 확인할 수 없습니다. 연결을 확인한 뒤 다시 시도해 주세요.",
                        "배포 주소 확인 필요");
                    return true;
                }
                if (!fresh && !AppDialog.Confirm(this,
                    "사이트 목록을 갱신하지 못했습니다.\n저장된 목록의 배포 자료로 계속할까요?",
                    "저장된 목록 사용", "저장된 자료 사용", "취소")) return true;
                pendingSite = item;
                if (Data.DirectZip(url)) await DownloadDirect(item, url);
                else if (DistributionPolicy.DrivePage(url)) { ShowPage(distributionPage); await distributionView.OpenAsync(item, url); }
                else status.Text = item.name + " · 외부 배포처에서 받은 뒤 ‘내 캠페인 → ZIP 가져오기’로 등록하세요.";
                return Data.DirectZip(url) || DistributionPolicy.DrivePage(url);
            }
            catch (Exception error) { Error(error); return true; }
            finally { requesting = false; }
        }
        void SetBusy(bool value)
        {
            if (busy == value) return;
            busy = value; installedView.SetBusy(value);
            UpdateHubWorkState();
            if (value)
            {
                foreach (var control in conflictingControls)
                {
                    busyControlStates[control] = control.Enabled;
                    control.Enabled = false;
                }
            }
            else
            {
                foreach (var pair in busyControlStates) pair.Key.Enabled = pair.Value;
                busyControlStates.Clear();
                refresh.Enabled = refreshing == null;
                if (deferredCatalogue)
                {
                    deferredCatalogue = false; AutoLinkExisting(); installedView.Reload(catalogue);
                }
            }
        }
        Task<DialogResult> ShowApplyModeInsideHangar(Form dialog)
        {
            if(applyModeDialogOpen)
                throw new InvalidOperationException("An apply-mode dialog is already open.");
            applyModeDialogOpen=true;
            var result=new TaskCompletionSource<DialogResult>();
            // The ArchiveView lives in a different owned native window. A
            // ShowDialog(main) used to disable the Hangar, beep on clicks and
            // still left the archive WebView active above the mode dialog.
            // Keep the real main UI visible, block its controls quietly, and
            // use exactly one modeless owned (but modal-like) utility window.
            var underlying=Controls.Cast<Control>()
                .ToDictionary(control=>control,control=>control.Enabled);
            Form archive=hubArchiveWindow;
            bool archiveEnabled=archive!=null&&!archive.IsDisposed&&archive.Enabled;
            bool cleaning=false;
            bool clamping=false;
            var preferred=new Size(Math.Min(760,dialog.Width),Math.Min(720,dialog.Height));
            dialog.ShowInTaskbar=false;
            dialog.FormBorderStyle=FormBorderStyle.FixedDialog;
            dialog.StartPosition=FormStartPosition.Manual;
            dialog.MinimizeBox=false;
            dialog.MaximizeBox=false;
            dialog.MinimumSize=Size.Empty;
            dialog.MaximumSize=Size.Empty;
            Action clamp=delegate {
                if(clamping||IsDisposed||dialog.IsDisposed||
                    WindowState==FormWindowState.Minimized)return;
                clamping=true;
                try {
                    Rectangle available=RectangleToScreen(ClientRectangle);
                    int margin=available.Width>=1000?28:10;
                    int vertical=available.Height>=850?24:8;
                    int width=Math.Max(1,Math.Min(preferred.Width,
                        available.Width-2*margin));
                    int height=Math.Max(1,Math.Min(preferred.Height,
                        available.Height-2*vertical));
                    if(dialog.Size!=new Size(width,height))
                        dialog.Size=new Size(width,height);
                    int x=Math.Max(available.Left+margin,
                        Math.Min(dialog.Left,available.Right-margin-width));
                    int y=Math.Max(available.Top+vertical,
                        Math.Min(dialog.Top,available.Bottom-vertical-height));
                    if(dialog.Location!=new Point(x,y))
                        dialog.Location=new Point(x,y);
                } finally {clamping=false;}
            };
            Action center=delegate {
                if(IsDisposed||dialog.IsDisposed||
                    WindowState==FormWindowState.Minimized)return;
                Rectangle available=RectangleToScreen(ClientRectangle);
                dialog.Location=new Point(
                    available.Left+(available.Width-dialog.Width)/2,
                    available.Top+(available.Height-dialog.Height)/2);
                clamp();
            };
            EventHandler mainMoved=delegate{center();};
            EventHandler childMoved=delegate{clamp();};
            Action restore=delegate {
                if(cleaning)return;
                cleaning=true;
                applyModeDialogOpen=false;
                Move-=mainMoved;
                SizeChanged-=mainMoved;
                dialog.LocationChanged-=childMoved;
                dialog.SizeChanged-=childMoved;
                foreach(var pair in underlying)
                    if(!pair.Key.IsDisposed)pair.Key.Enabled=pair.Value;
                if(archive!=null&&!archive.IsDisposed)archive.Enabled=archiveEnabled;
                if(!IsDisposed&&!Disposing)PositionHubArchiveWindow();
            };
            dialog.FormClosed+=delegate {
                DialogResult answer=dialog.DialogResult==DialogResult.OK
                    ?DialogResult.OK:DialogResult.Cancel;
                restore();
                result.TrySetResult(answer);
                if(!IsDisposed&&!Disposing&&IsHandleCreated)Activate();
            };
            try {
                // Disabling controls does not hide or replace their UI.
                foreach(var pair in underlying)
                    if(pair.Value&&!pair.Key.IsDisposed)pair.Key.Enabled=false;
                if(archive!=null&&!archive.IsDisposed)archive.Enabled=false;
                dialog.Size=preferred;
                center();
                Move+=mainMoved;
                SizeChanged+=mainMoved;
                dialog.LocationChanged+=childMoved;
                dialog.SizeChanged+=childMoved;
                dialog.Shown+=delegate {
                    if(!dialog.IsDisposed){clamp();dialog.BringToFront();dialog.Activate();}
                };
                dialog.Show(this);
                dialog.BringToFront();
                dialog.Activate();
            }
            catch {
                restore();
                throw;
            }
            return result.Task;
        }
        async Task<T> RunWork<T>(string title, Func<Action<WorkProgress>, T> action,
            System.Threading.CancellationTokenSource cancellation = null)
        {
            hubWorkDepth++;
            hubWorkTitle=title;
            hubWorkCancellation=cancellation;
            hubMeasuredProgress = new WorkProgress(title);
            var stageEpoch = ++hubProgressStage;
            WorkDialog dialog=null;
            WorkProgressDispatch reporter=null;
            try
            {
                UpdateHubWorkState();
                dialog=new WorkDialog(title,cancellation==null?null:new Action(cancellation.Cancel));
                var uiPost=new Progress<Action>(callback=>callback());
                reporter=new WorkProgressDispatch(callback=>((IProgress<Action>)uiPost).Report(callback),value=>{
                    if (stageEpoch != hubProgressStage) return;
                    if (!dialog.IsDisposed) dialog.UpdateProgress(value);
                    ReportHubProgress(value);
                });
                bool fullScreen = CanShowHubWorkScreen();
                if (!fullScreen) dialog.Show(this);
                // Permit the themed fullscreen layer to paint before the
                // background work begins. Do not synthesize progress.
                if (fullScreen) await Task.Delay(45);
                T result = await Task.Run(() => action(reporter.Report));
                // A committed install cannot be undone by a late click:
                // the cancellable worker itself must throw before commit.
                return result;
            }
            finally
            {
                ++hubProgressStage;
                try
                {
                    if(reporter!=null)reporter.Dispose();
                    if(dialog!=null)
                        try{dialog.Finish();}
                        finally{dialog.Dispose();}
                }
                finally
                {
                    hubWorkDepth=Math.Max(0,hubWorkDepth-1);
                    if(hubWorkDepth==0)hubWorkTitle=null;
                    if(hubWorkDepth==0)hubWorkCancellation=null;
                    // An import/activation flow may continue through several
                    // measured phases. Never leave the previous phase's 100%
                    // on screen while preparing its next operation.
                    if (hubFlowDepth>0) hubMeasuredProgress=new WorkProgress("다음 작업 단계 준비 중");
                    UpdateHubWorkState();
                }
            }
        }
        void AddJob(string text)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => AddJob(text))); return; }
            jobs.Insert(0, DateTime.Now.ToString("HH:mm") + " · " + text);
        }
        string AutoDownloadedZipOwnersPath
        { get { return Path.Combine(root, "auto-downloaded-zip-owners.json"); } }
        async Task CompleteDownloadedImport(BulkCleanup.DownloadOwner receipt,Campaign imported)
        {
            if(receipt==null||imported==null)return;
            bool autoDelete=autoDeleteDownloadedZip.Checked;
            try
            {
                await RunWork("다운로드 완료·등록 증거 확인",p=>{
                    BulkCleanup.RegisterCompletedImport(library,receipt,imported);
                    if(autoDelete&&BulkCleanup.TryRemoveImportedZip(library,downloadsRoot,imported,receipt.path))
                        AddJob(imported.name+" · 격납고 다운로드 ZIP 자동 삭제 완료");
                    return true;
                });
            }
            catch(Exception error){AddJob(imported.name+" · 다운로드 ZIP 보존: "+error.Message);}
        }
        async Task<BulkCleanup.DownloadOwner> CaptureDownloadForCleanup(string path,string origin)
        {
            try{return await RunWork("완료 다운로드 확인",p=>BulkCleanup.CaptureCompletedDownload(downloadsRoot,path,origin));}
            catch(Exception error)
            {
                // Unsupported file identity/volume or a changed file must
                // disable cleanup, not prevent ordinary ZIP registration.
                AddJob("다운로드 ZIP 자동 정리 제외 · "+error.Message);
                return null;
            }
        }
        void TryDeleteAutoDownloadedZip(Campaign imported, string path)
        {
            if (!autoDeleteDownloadedZip.Checked || imported == null || String.IsNullOrWhiteSpace(path)) return;
            try
            {
                if(BulkCleanup.TryRemoveImportedZip(library,downloadsRoot,imported,path))
                    AddJob(imported.name + " · 격납고 다운로드 ZIP 자동 삭제 완료");
            }
            catch (Exception error)
            {
                AddJob(imported.name + " · 다운로드 ZIP 자동 삭제 보류: " + error.Message);
                System.Diagnostics.Trace.WriteLine("Auto downloaded ZIP cleanup: " + error);
            }
        }
        void ReplayAutoDownloadedZipCleanup(Action<WorkProgress> progress = null)
        {
            if (!autoDeleteDownloadedZip.Checked || !File.Exists(AutoDownloadedZipOwnersPath)) return;
            var owners = Data.Read<List<BulkCleanup.DownloadOwner>>(AutoDownloadedZipOwnersPath);
            foreach (var owner in owners.ToArray())
            {
                try
                {
                    if(owner==null||owner.schema!=2)continue;
                    var imported = library.Versions(owner.campaignId).FirstOrDefault(x => x.versionKey == owner.sha256);
                    if (imported == null || !File.Exists(owner.path)) continue;
                    if (progress != null) progress(new WorkProgress("완료된 설치의 다운로드 ZIP 확인 · " + imported.name));
                    TryDeleteAutoDownloadedZip(imported, owner.path);
                }
                catch (Exception error) { AddJob("보류된 ZIP 보존 · " + error.Message); }
            }
        }
        async Task RetryAutoDownloadedZipCleanup()
        {
            if (busy || !autoDeleteDownloadedZip.Checked || !File.Exists(AutoDownloadedZipOwnersPath)) return;
            SetBusy(true);
            try { await RunWork("완료된 다운로드 ZIP 정리", p => { ReplayAutoDownloadedZipCleanup(p); return true; }); }
            catch (Exception error) { AddJob("다운로드 ZIP 정리 재시도 보류 · " + error.Message); }
            finally { SetBusy(false); }
        }
        async Task DownloadDirect(Campaign item, string url)
        {
            string applyNotice = autoLaunchAfterInstall.Checked
                ? "설치 후 자동으로 적용하고, 적용에 성공하면 캠페인 실행창을 엽니다."
                : autoApplyAfterInstall.Checked
                ? "등록에 성공하면 캠페인 적용도 이어서 진행합니다. 기존 적용 확인창 설정을 따릅니다."
                : "게임 적용은 설치 후 별도로 진행합니다.";
            if (!AppDialog.Confirm(this, item.name + "\n사이트 버전: " + item.version +
                "\n\n배포 ZIP을 받고 검증 후 보관소에 등록합니다.\n" + applyNotice +
                "\n원본 배포 파일의 공식 서명·해시 인증은 제공하지 않습니다.",
                "캠페인 받기", "다운로드", "취소")) return;
            BeginHubFlow(item.name + " · 다운로드 및 등록");
            try
            {
            string output = Path.Combine(downloadsRoot, Guid.NewGuid().ToString("N"), item.id + ".zip");
            SetBusy(true); AddJob(item.name + " 다운로드 시작"); status.Text = item.name + " 다운로드 중…";
            Campaign imported = null;
            try
            {
                BulkCleanup.DownloadOwner receipt;
                using (var downloadCancellation = new System.Threading.CancellationTokenSource())
                    receipt=await RunWork("캠페인 다운로드", progress =>
                        Data.DownloadZipVerified(url,output,progress,downloadCancellation.Token,true),downloadCancellation);
                output=receipt.path;
                imported = await ImportWithZipChoice(item,output,receipt);
            }
            catch (OperationCanceledException)
            {
                AddJob(item.name + " 다운로드 취소 · 등록하지 않음");
                status.Text = item.name + " 다운로드를 중단했습니다. 완료되지 않은 ZIP은 설치하지 않았습니다.";
            }
            catch (Exception error) { AddJob(item.name + " 미완료 · " + error.Message); Error(error); }
            finally { SetBusy(false); }
            if (imported != null) await ApplyAfterImport(imported);
            if (imported != null) await RevealHubCampaign(imported);
            }
            finally { FinishHubFlow(); }
        }
        bool OfferAnotherZip(Exception error,string zip)
        {
            string detail=error.Message;
            if(!(error is Data.ZipMemberFailure))
                detail+="\n\n선택한 ZIP: "+zip+"\n저장 장치에서 오류가 발생했습니다. 다른 드라이브에 새로 받은 ZIP을 사용하거나 디스크 상태를 확인하세요.";
            AddJob(detail);
            status.Text="설치 중단 · 원본 ZIP 보존";
            return AppDialog.Confirm(this,detail+"\n\n다른 ZIP을 선택할까요?","설치 파일 확인","다른 ZIP 선택","취소");
        }
        async Task<Campaign> ImportWithZipChoice(Campaign site,string zip,BulkCleanup.DownloadOwner receipt)
        {
            if(library.HasUnreviewedApplyIntent||library.HasPendingVanillaOperation)
            {
                SetBusy(false);
                try {if(await HandlePendingTransitionRecovery(Path.GetFileName(zip)+" · 설치"))return null;}
                finally {SetBusy(true);}
            }
            while(true)
            {
                try
                {
                    var imported=await ImportPackage(site,zip,receipt);
                    await CompleteDownloadedImport(receipt,imported);
                    return imported;
                }
                catch(IOException error)
                {
                    if(isolated||(!(error is Data.ZipMemberFailure)&&!Data.IsCrcError(error)))throw;
                    if(!OfferAnotherZip(error,zip))return null;
                    using(var file=new OpenFileDialog{Title="정상 CCM ZIP 선택",Filter="ZIP 파일 (*.zip)|*.zip",CheckFileExists=true})
                    {
                        if(file.ShowDialog(this)!=DialogResult.OK)return null;
                        zip=file.FileName;
                        receipt=null;
                    }
                }
            }
        }
        async Task<Campaign> ImportPackage(Campaign site, string zip,BulkCleanup.DownloadOwner completedDownload=null)
        {
            CcmSaveArchive.NoLinks(zip);
            // Keep the exact archive inspected by the UI pinned through
            // the metadata/slot confirmation and duplicate-registration
            // path as well as the ordinary import path.
            using(var zipParents=new VerifiedRecycle.ParentPins(zip))
            using(var approvedZip=new Data.PinnedImportZip(zip))
            {
            if(completedDownload!=null)approvedZip.RequireReceipt(completedDownload);
            Campaign automatic = null;
            // The source and all parent directories remain pinned through
            // confirmation. Do not add a full extra multi-GiB hash pass here.
            var nativeSlots = await RunWork("기본 캠페인 구성 확인", progress => Library.NativeSlotChoices(zip));
            string preferredSlot=null;
            if(nativeSlots.Length>1)
            {
                var matching=site==null?new string[0]:nativeSlots.Where(slot=>Catalogue.SupportsSlot(site,slot)).ToArray();
                if(matching.Length==1)preferredSlot=matching[0];
                else
                {
                    using(var choices=new NativeCampaignSlotDialog(nativeSlots))
                    {
                        if(choices.ShowDialog(this)!=DialogResult.OK)return null;
                        preferredSlot=choices.SelectedSlot;
                    }
                    if(String.IsNullOrEmpty(preferredSlot))return null;
                }
            }
            var metadata = await RunWork("ZIP 정보 확인", progress => Library.InspectZipMetadata(zip,preferredSlot));
            bool mismatchConfirmed = false;
            bool separateMetadata = false;
            if (site == null)
            {
                site = library.LinkedSite(metadata, catalogue);
                if (site == null)
                {
                    automatic = library.MatchSiteMetadata(metadata, catalogue);
                    site = automatic;
                    var candidates = SiteMatcher.Candidates(metadata, catalogue);
                    separateMetadata = site == null && candidates.Count > 0 &&
                        candidates.All(candidate => !library.AcceptsSiteMetadata(metadata, candidate));
                    bool existingMetadata = library.All().Any(c => SiteMatcher.SameMetadata(c, metadata));
                    if (site == null && !separateMetadata && !existingMetadata &&
                        !ChooseSite(null, true, out site, out mismatchConfirmed, metadata.slot, candidates)) return null;
                }
            }
            if (site != null && !library.AcceptsSiteMetadata(metadata, site))
            { site = null; automatic = null; separateMetadata = true; }
            if (site != null && !Catalogue.SupportsSlot(site, metadata.slot) && !mismatchConfirmed)
            {
                if (!SitePicker.ConfirmSlotMismatch(this, site, metadata.slot)) return null;
                mismatchConfirmed = true;
            }
            Campaign existing=null;
            Campaign imported = await RunWork("캠페인 검증·등록", progress => {
                zipParents.Verify();
                string hash = approvedZip.Digest(completedDownload, (completed,total) => {
                    if (completed == 0 || completed == total || completed % (8L*1024*1024) == 0)
                        progress(new WorkProgress("ZIP 확인값 계산 중", completed, total, true));
                });
                metadata.versionKey=hash;
                existing = library.All().SelectMany(c => library.Versions(c.id)).FirstOrDefault(c => c.versionKey == hash);
                if (existing != null)return existing;
                return library.ImportPinnedMetadata(zip,metadata,site,mismatchConfirmed,approvedZip,progress);
            });
            if(existing!=null)
            {
                State retire=null;
                {
                    var active=library.Current();
                    bool applied=active.active==existing.id&&active.versionKey==existing.versionKey;
                    if(applied&&!library.IsVanillaCcmActive)
                    {
                        SetBusy(false);
                        try
                        {
                            if(!await EnsureActiveCcmReady(existing.name+" · "+existing.version+
                                "\n이 ZIP을 검증한 뒤 적용을 해제하고 설치 파일을 교체할까요?",
                                "다시 설치",s=>retire=s,true))return null;
                        }
                        finally {SetBusy(true);}
                    }
                    if(retire==null&&!AppDialog.Confirm(this,existing.name+" · "+existing.version+
                        "\n같은 버전이 보관돼 있습니다. 이 ZIP으로 설치 파일을 다시 구성할까요?"+
                        "\n적용 중인 버전은 해제됩니다. 기존 설치는 교체가 끝난 뒤 휴지통으로 보냅니다.",
                        "같은 버전 발견","다시 설치","취소"))return null;
                }
                imported=await RunWork("ZIP 검증 후 재설치",progress=>{
                    zipParents.Verify();
                    return library.ReinstallVerified(existing,zip,progress,retire,approvedZip);
                });
                if(site!=null&&library.AcceptsSiteMetadata(imported,site)&&library.CatalogueId(imported.id)!=site.id)
                    library.LinkSite(imported.id,site.id);
            }
            installedView.Reveal(catalogue, imported); ShowPage(installedPage); pendingSite = null;
            AddJob(imported.name + " 보관소 등록 완료");
            status.Text = separateMetadata ? "ZIP 제목·제작자가 달라 별도 모드로 등록했습니다. 기존 버전과 합치지 않았습니다." :
                automatic == null ? (autoApplyAfterInstall.Checked ? "보관소 등록 완료 · 캠페인 적용 확인 중…" :
                    "등록 완료 · 캠페인 적용은 별도입니다.") : "자동 사이트 연결: " + automatic.name + " · 다르면 관리에서 변경하세요.";
            return imported;
            }
        }
        async Task ApplyAfterImport(Campaign imported)
        {
            if (!autoApplyAfterInstall.Checked || imported == null || imported.kind == "external" ||
                imported.kind == "dedicated") return;
            // This is deliberately the same checked application path as the
            // manual button: it preserves backups, in-game safeguards and the
            // existing confirmation / don't-ask-again setting.
            AddJob(imported.name + " 설치 후 자동 적용 시작");
            // An in-flight apply may lose launch consent, never gain it.
            bool launchRequested = autoLaunchAfterInstall.Checked;
            if (!await ApplyInstalledVersion(imported, imported.versionKey))
            {
                AddJob(imported.name + " 보관소 등록 완료 · 자동 적용 미완료");
                if (!busy && library.Current().active != imported.id)
                    status.Text = imported.name + " 등록 완료 · 자동 적용은 취소되었거나 실패했습니다. 내 캠페인에서 다시 적용할 수 있습니다.";
            }
            else
            {
                AddJob(imported.name + " 설치 후 자동 적용 완료");
                if (launchRequested && autoApplyAfterInstall.Checked && autoLaunchAfterInstall.Checked && CampaignApplyMode.ForCcm(imported))
                    await OpenLiveEntryAsync(imported.id,true,imported.versionKey);
            }
        }
        bool shelfNoticeShown;
        void AutoLinkExisting()
        {
            // One manifest snapshot and one site-links read for the whole pass.
            // The previous per-package AutoLink loop rescanned Library.All() repeatedly.
            try { library.AutoLinkLocalPackages(catalogue); }
            catch(Exception error){
                if(!(error is InvalidDataException||error is IOException||error is ArgumentException||
                     error is InvalidOperationException||error is FormatException||error is OverflowException||
                     error is UnauthorizedAccessException))throw;
                // Do not run a linking transaction on an incomplete inventory.
                library.ShelfCampaigns();
                if(library.ShelfWarning==null)throw;
                status.Text=library.ShelfWarning;
                if(!isolated&&!shelfNoticeShown){
                    shelfNoticeShown=true;
                    MessageBox.Show(library.ShelfWarning+"\n자동 연결은 보류했습니다. 해당 기록을 백업한 뒤 복구해 주세요.",
                        "캠페인 기록 확인",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
            }
        }
        Task<bool> RegisterDownloaded(Campaign site,string zip)
        {return RegisterDownloadedCore(site,zip,null);}
        Task<bool> RegisterCompletedBrowserDownload(Campaign site,string zip,BulkCleanup.DownloadOwner receipt)
        {return RegisterDownloadedCore(site,zip,receipt);}
        async Task<bool> RegisterDownloadedCore(Campaign site,string zip,BulkCleanup.DownloadOwner receipt)
        {
            if (OriginalTranslatorSource.For(site) != null)
            {
                if(receipt==null)return await InstallOriginalTranslatorZip(site,zip);
                CcmSaveArchive.NoLinks(zip);
                using(var parents=new VerifiedRecycle.ParentPins(zip))
                using(var pin=new FileStream(Data.IoPath(zip),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    Data.RequireCompletedDownloadIdentity(pin,zip,receipt);
                    Data.RequireCompletedDownloadSha(receipt,await RunWork("공식 ZIP 완료 확인",p=>Data.HashOpen(pin,System.Threading.CancellationToken.None)));
                    parents.Verify();
                    return await InstallOriginalTranslatorZip(site,zip);
                }
            }
            if (busy) throw new InvalidOperationException("다른 설치가 진행 중입니다. 받은 ZIP을 나중에 가져와 주세요.");
            BeginHubFlow((site == null ? Path.GetFileNameWithoutExtension(zip) : site.name) + " · ZIP 등록");
            try
            {
            SetBusy(true);
            Campaign imported = null;
            try
            {
                imported = await ImportWithZipChoice(site,zip,receipt);
            }
            finally { SetBusy(false); }
            if (imported != null) await ApplyAfterImport(imported);
            if (imported != null) await RevealHubCampaign(imported);
            return imported!=null;
            }
            finally { FinishHubFlow(); }
        }
        async void ImportLocal(Campaign hint)
        {
            if (busy || distributionView.DownloadInProgress) return;
            try
            {
                using (var file = new OpenFileDialog { Filter = "캠페인 ZIP (*.zip)|*.zip", Title = "캠페인 ZIP 선택" })
                {
                    if (file.ShowDialog(this) != DialogResult.OK) return;
                    if (OriginalTranslatorSource.For(hint) != null)
                    {
                        await InstallOriginalTranslatorZip(hint, file.FileName);
                        return;
                    }
                    await RefreshSite();
                    await ImportZipFile(file.FileName, hint);
                }
            }
            catch (Exception error) { Error(error); }
        }
        async Task ImportZipFile(string path, Campaign hint)
        {
            if (!File.Exists(path) || !String.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("실제 ZIP 파일을 선택해 주세요.");
            BeginHubFlow(Path.GetFileNameWithoutExtension(path) + " · ZIP 확인");
            try
            {
            // The first progress frame must be painted before ZIP inspection,
            // which can be synchronous for unindexed local archives.
            if (CanShowHubWorkScreen()) await Task.Delay(45);
            var externalRoots=await RunWork("외부 연동형 ZIP 확인", progress => LocalDeltaImport.PreviewExternalRoots(path));
            if(externalRoots!=null)
            {
                await ImportExternalRootOverlay(path,externalRoots);
                return;
            }
            var localDelta=await RunWork("한국어 델타 형식 확인", progress => LocalDeltaImport.Inspect(path));
            if(localDelta!=null)
            {
                await ImportLocalDelta(localDelta);
                return;
            }
            // ZIP probes may scan gigabytes of archives; never block the
            // WinForms/WebView2 input thread before the first loading frame.
            bool standalone = await RunWork("ZIP 패키지 형식 확인", progress => {
                progress(new WorkProgress("CCM 메타데이터 검사 중"));
                return Library.MissingCcmMetadata(path);
            });
            if (standalone)
            {
                // "Launcher" is often a .SC2Map (not an EXE). Inspect archive
                // structure first, without invoking CCM or running a creator EXE.
                var package = await RunWork("전용 ZIP 구조 분석", progress => {
                    progress(new WorkProgress("시작 맵·Launcher·모드 검사 중"));
                    return StandaloneZip.Inspect(path);
                });
                if (package.Choices.Count != 0)
                {
                    StandaloneZipChoice selected = StandaloneZip.PreferredChoice(package);
                    if (selected == null || package.OtherMapChoices.Count>0)
                    {
                        using (var choices = new StandaloneChoiceDialog(package))
                        {
                            if (choices.ShowDialog(this) != DialogResult.OK) return;
                            selected = choices.Selected;
                        }
                    }
                    // A localized/modified installation may have different
                    // SC2Map and SC2Mod bytes. Detect *all* conflicts before
                    // copying anything; do not fall into the old IO exception
                    // after the user has already approved the import.
                    string inspectionGame = game.Text;
                    if(selected!=null&&selected.Kind!="author-launcher"&&StandaloneZip.CanReviewMapLayout(package))
                        using(var layout=new StandaloneMapLayoutDialog(package))
                            if(layout.ShowDialog(this)!=DialogResult.OK)return;
                    var conflicts = selected.Kind == "author-launcher" ? null :
                        await RunWork("설치 파일 충돌 확인", progress => {
                            progress(new WorkProgress("기존 맵·모드 비교 중"));
                            return StandaloneConflicts.Inspect(package, inspectionGame);
                        });
                    if (conflicts != null && conflicts.HasConflict)
                    {
                        if (!AppDialog.Confirm(this, conflicts.Summary(package.Name),
                            "다른 설치본 발견", "제거 후 설치", "닫기")) return;
                        if (busy) throw new InvalidOperationException("다른 설치가 진행 중입니다.");
                        SetBusy(true);
                        try
                        {
                            var replaced = await RunWork("기존 맵·모드 백업·새 ZIP 설치", progress =>
                                StandaloneConflicts.Replace(package, selected,
                                    root, game.Text, externalCampaigns, progress));
                            installedView.Reveal(catalogue, replaced.Campaign);
                            await RevealHubCampaign(replaced.Campaign);
                            status.Text = "전용 캠페인 맵·모드 교체 완료 · 이전 설치본 백업: " + replaced.PreviousBackup;
                            AddJob(replaced.Campaign.name + " 기존 맵·모드 백업 후 새 ZIP 설치");
                            NoteStandaloneCleanup(replaced);
                        }
                        finally { SetBusy(false); }
                        return;
                    }
                    if (selected == null || !AppDialog.Confirm(this, StandaloneZip.Summary(package, selected),
                        "전용 캠페인 자동 인식", "설치·연결")) return;
                    if (busy) throw new InvalidOperationException("다른 설치가 진행 중입니다.");
                    SetBusy(true);
                    try
                    {
                        var result = await RunWork("전용 캠페인 ZIP 설치·연결", progress =>
                            StandaloneZip.Install(package, selected, root, game.Text, externalCampaigns, progress));
                        installedView.Reveal(catalogue, result.Campaign);
                        await RevealHubCampaign(result.Campaign);
                        status.Text = result.AlreadyLinked ? "이미 연결된 전용 캠페인을 열었습니다. 중복 설치하지 않았습니다." :
                            "전용 ZIP 자동 인식·연결 완료 · " + selected.Title +
                            " · 제작자 EXE는 자동 실행하지 않았습니다.";
                        AddJob(result.Campaign.name + (result.AlreadyLinked ? " 기존 연결 확인" : " 전용 ZIP 자동 설치·연결"));
                        NoteStandaloneCleanup(result);
                    }
                    finally { SetBusy(false); }
                    return;
                }
                if (package.GameFiles.Count > 0 && package.GameFiles.All(f => !f.IsMap))
                {
                    // Some creator campaigns distribute Maps.zip and Mods.zip
                    // separately. Install a verified mods-only companion
                    // without fabricating a campaign launcher or card.
                    string inspectionGame = game.Text;
                    var conflicts = await RunWork("모드 설치 충돌 확인", progress => {
                        progress(new WorkProgress("기존 모드 비교 중"));
                        return StandaloneConflicts.Inspect(package, inspectionGame);
                    });
                    string title = conflicts.HasConflict ? "기존 모드 발견" : "전용 캠페인 모드 ZIP";
                    string summary = conflicts.HasConflict ?
                        conflicts.Summary(package.Name) :
                        package.Name + "에는 게임 모드 관련 파일 " + package.GameFiles.Count +
                        "개가 있습니다.\n\n게임 Mods 폴더에 설치합니다. 기존 파일은 백업하고, " +
                        "원본 ZIP·Bank·세이브는 변경하지 않습니다.\n시작 맵 ZIP은 별도로 연결해야 합니다.";
                    if (!AppDialog.Confirm(this, summary, title,
                        conflicts.HasConflict ? "제거 후 설치" : "모드 설치", "닫기")) return;
                    if (busy) throw new InvalidOperationException("다른 설치가 진행 중입니다.");
                    SetBusy(true);
                    try
                    {
                        var installedMods = await RunWork("전용 캠페인 모드 설치", progress =>
                            StandaloneConflicts.Replace(package, null, root, game.Text, externalCampaigns, progress));
                        status.Text = "모드 ZIP 설치 완료 · 이전 모드 백업: " + installedMods.PreviousBackup +
                            " · 시작 맵은 별도로 연결해 주세요.";
                        AddJob(package.Name + " 모드 설치 완료 · 기존 파일 백업 유지");
                        NoteStandaloneCleanup(installedMods);
                    }
                    finally { SetBusy(false); }
                    return;
                }
                if (AppDialog.Confirm(this,
                    (package.GameFiles.Count==0 ?
                        "이 ZIP에는 실행할 맵·모드가 없습니다. 번역 패치나 추가 자료는 제작자 원본 캠페인과 함께 사용해야 합니다.\n\n" :
                        "이 ZIP에는 실행할 시작 맵·제작자 Launcher가 없습니다. 제작자 원본 구성을 확인해 주세요.\n\n") +
                    "이미 설치한 .SC2Map 또는 제작자 .exe를 직접 연결하시겠습니까?\n" +
                    "원본 ZIP·게임 파일·뱅크·세이브는 변경하지 않습니다.",
                    "비CCM ZIP 연결", "연결 설정"))
                    EditExternal(null, Path.GetFileNameWithoutExtension(path));
                return;
            }
            await RegisterDownloaded(hint, path);
            }
            finally { FinishHubFlow(); }
        }
        async Task ImportExternalRootOverlay(string delta,string preview)
        {
            if(busy)throw new InvalidOperationException("다른 설치가 진행 중입니다.");
            if(ExternalRootOverlay.HasRecord(root))
            {
                await RemoveExternalRootOverlay();
                return;
            }
            if(!File.Exists(Path.Combine(game.Text,"StarCraft II.exe")))
                throw new InvalidOperationException("설정에서 스타2 게임 폴더를 먼저 선택해 주세요.");
            if(!AppDialog.Confirm(this,preview,"외부 연동형 번역 ZIP","원본 선택"))return;
            string source,ap;
            using(var picker=new OpenFileDialog{Filter="제작자 원본 ZIP (*.zip)|*.zip",Title="검토된 제작자 원본 ZIP 선택"})
            {
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                source=picker.FileName;
            }
            using(var picker=new FolderBrowserDialog{Description="설치된 Archipelago 런타임 폴더를 선택하세요 (worlds/sc2 폴더가 있는 위치).",ShowNewFolderButton=false})
            {
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                ap=picker.SelectedPath;
            }
            string gameRoot=game.Text;
            SetBusy(true);
            try
            {
                var review=await RunWork("외부 연동 원본 버전·설치 경로 확인",progress=>
                    ExternalRootOverlay.Inspect(source,delta,root,ap,gameRoot));
                if(!AppDialog.Confirm(this,review.Summary,"외부 연동 번역 적용","적용"))return;
                using(var cancellation=new System.Threading.CancellationTokenSource())
                    await RunWork("외부 연동 번역 파일 적용",progress=>{
                        ExternalRootOverlay.Apply(review,root,cancellation.Token);return true;
                    },cancellation);
                status.Text="외부 연동 번역 적용 완료 · 제작자 프로그램은 자동 실행하지 않았습니다.";
                AddJob("외부 연동 번역 적용 완료");
            }
            finally{SetBusy(false);}
        }
        async Task RemoveExternalRootOverlay()
        {
            if(busy)throw new InvalidOperationException("다른 설치가 진행 중입니다.");
            if(!ExternalRootOverlay.HasRecord(root))
            {
                AppDialog.Info(this,"복구하거나 제거할 외부 연동 번역 기록이 없습니다.","외부 연동 번역");
                return;
            }
            var removal=ExternalRootOverlay.InspectRemoval(root);
            if(!AppDialog.Confirm(this,removal.Summary+"\n\n외부 런처와 게임을 먼저 닫아 주세요.","외부 연동 번역 복구·제거","원본 복구"))return;
            SetBusy(true);
            try
            {
                await RunWork("외부 연동 번역 원본 복구",progress=>{ExternalRootOverlay.RemoveReviewed(root,removal);return true;});
                status.Text="외부 연동 번역 제거 및 원본 복구 완료";
                AddJob("외부 연동 번역 원본 복구 완료");
            }
            finally{SetBusy(false);}
        }
        async Task ImportLocalDelta(LocalDeltaImport.Plan plan)
        {
            if(busy)throw new InvalidOperationException("다른 설치가 진행 중입니다.");
            if(!File.Exists(Path.Combine(game.Text,"StarCraft II.exe")))
                throw new InvalidOperationException("설정에서 스타2 게임 폴더를 먼저 선택해 주세요.");
            string sources=String.Join("\n",plan.Sources.Take(12));
            if(plan.Sources.Length>12)sources+="\n외 "+(plan.Sources.Length-12)+"개";
            if(!AppDialog.Confirm(this,plan.Name+"\n\n원본 맵·모드 "+plan.OriginalCount+"개 / 번역 항목 "+plan.ChangeCount+"개\n"+
                "필요한 제작자 원본:\n"+sources+"\n\n원본 ZIP 또는 개별 맵·모드를 선택하세요. 파일의 SHA-256을 검증하고 한국어를 적용합니다. 원본 및 번역 ZIP은 변경하지 않으며 공개 배포하지 않습니다.",
                "한국어 델타 직접 가져오기","원본 선택"))return;
            var originals=new List<string>();
            do
            {
                using(var picker=new OpenFileDialog{Filter="제작자 원본 (*.zip;*.SC2Map;*.SC2Mod)|*.zip;*.SC2Map;*.SC2Mod",Multiselect=true,Title="제작자 원본 ZIP 또는 맵·모드 선택"})
                {
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    originals.AddRange(picker.FileNames);
                }
            }while(AppDialog.Confirm(this,"현재 원본 파일 "+originals.Distinct(StringComparer.OrdinalIgnoreCase).Count()+"개를 선택했습니다. 다른 폴더에 있는 원본 파일도 추가하시겠습니까?","제작자 원본 선택","추가 선택","검증 시작"));
            Campaign managed=null;
            SetBusy(true);
            try
            {
                using(var cancellation=new System.Threading.CancellationTokenSource())
                using(var prepared=await RunWork("원본 검증 및 한국어 직접 적용",progress=>
                    LocalDeltaImport.Prepare(plan,originals,root,progress,cancellation.Token),cancellation))
                {
                    var package=prepared.Package;
                    if(prepared.NativeSlots.Length>0)
                    {
                        string slot=prepared.NativeSlots.Length==1?prepared.NativeSlots[0]:null;
                        if(slot==null)
                        {
                            using(var slots=new NativeCampaignSlotDialog(prepared.NativeSlots))
                            {
                                if(slots.ShowDialog(this)!=DialogResult.OK)return;
                                slot=slots.SelectedSlot;
                            }
                        }
                        if(slot==null||!AppDialog.Confirm(this,package.Name+"\n\n기본 캠페인 맵·모드 "+package.GameFiles.Count+
                            "개를 격납고 보관소에 등록합니다. 기본 캠페인 적용·복원 기능을 사용하며 원본 ZIP은 변경하지 않습니다.",
                            "기본 캠페인 델타 등록","등록"))return;
                        cancellation.Token.ThrowIfCancellationRequested();
                        managed=await RunWork("기본 캠페인 델타 검증·등록",progress=>
                            library.ImportPreparedLocalDelta(prepared,slot,progress));
                        installedView.Reveal(catalogue,managed);
                        AddJob(managed.name+" 기본 캠페인 델타 등록 완료");
                        status.Text="기본 캠페인 델타 등록 완료 · 원본 ZIP 유지";
                    }
                    else
                    {
                    if(package.Choices.Count==0)throw new InvalidDataException("시작 맵이 없는 델타는 아직 직접 연결할 수 없습니다.");
                    var selected=StandaloneZip.PreferredChoice(package);
                    if(selected==null||package.OtherMapChoices.Count>0)
                    {
                        using(var choices=new StandaloneChoiceDialog(package))
                        {
                            if(choices.ShowDialog(this)!=DialogResult.OK)return;
                            selected=choices.Selected;
                        }
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    if(StandaloneZip.CanReviewMapLayout(package))
                        using(var layout=new StandaloneMapLayoutDialog(package))
                            if(layout.ShowDialog(this)!=DialogResult.OK)return;
                    string installationGame=game.Text;
                    var conflicts=await RunWork("기존 설치 파일 확인",progress=>StandaloneConflicts.Inspect(package,installationGame));
                    StandaloneZipResult result;
                    if(conflicts.HasConflict)
                    {
                        if(!AppDialog.Confirm(this,conflicts.Summary(package.Name),"다른 설치본 발견","제거 후 설치","닫기"))return;
                        result=await RunWork("한국어 델타 설치 및 연결",progress=>StandaloneConflicts.Replace(package,selected,root,installationGame,externalCampaigns,progress));
                    }
                    else
                    {
                        if(!AppDialog.Confirm(this,StandaloneZip.Summary(package,selected),"한국어 델타 설치 확인","설치·연결"))return;
                        result=await RunWork("한국어 델타 설치 및 연결",progress=>StandaloneZip.Install(package,selected,root,installationGame,externalCampaigns,progress));
                    }
                    installedView.Reveal(catalogue,result.Campaign);
                    await RevealHubCampaign(result.Campaign);
                    status.Text="한국어 델타 직접 적용·연결 완료 · 원본 ZIP 유지";
                    AddJob(result.Campaign.name+" 한국어 델타 직접 적용");
                    NoteStandaloneCleanup(result);
                    }
                }
            }
            finally{SetBusy(false);}
            if(managed!=null)
            {
                await ApplyAfterImport(managed);
                await RevealHubCampaign(managed);
            }
        }
        async Task ImportDropped(string[] files)
        {
            foreach (string file in files)
            {
                try { await ImportZipFile(file, null); }
                catch (Exception error) { Error(error); }
            }
            // The themed campaign list is a separate WebView2. A successful
            // import or an interrupted/cancelled dialog must refresh its truth.
            if (AppChannel.HasThemedUi) await PushLiveHubData();
        }
        void NoteStandaloneCleanup(StandaloneZipResult result)
        {
            if(result==null||result.CleanupWarnings==null||result.CleanupWarnings.Count==0)return;
            status.Text+=" · 정리하지 못한 임시 파일이 있습니다";
            foreach(string path in result.CleanupWarnings)
                AddJob("설치 완료 · 임시 파일 일부 보존: "+path);
        }
        bool ChooseSite(Campaign hint, bool allowUnlinked, out Campaign selected, out bool mismatchConfirmed,
            string requiredSlot = null, IEnumerable<Campaign> recommendations = null)
        {
            selected = null; mismatchConfirmed = false;
            using (var dialog = new SitePicker(catalogue, null, hint, allowUnlinked, requiredSlot, recommendations,loadThumbnail))
            {
                var result = dialog.ShowDialog(this);
                if (result == DialogResult.Retry) return ChooseSite(hint, allowUnlinked, out selected, out mismatchConfirmed, requiredSlot);
                if (result != DialogResult.OK) return false;
                selected = dialog.Selected; mismatchConfirmed = dialog.SlotMismatchConfirmed; return allowUnlinked || selected != null;
            }
        }
        async void LinkInstalled(Campaign installed)
        {
            if (busy) return;
            if (installed.kind == "external") { EditExternal(installed); return; }
            try
            {
                await RefreshSite(); Campaign site; bool mismatchConfirmed;
                var hint = catalogue.FirstOrDefault(c => c.id == library.CatalogueId(installed.id));
                if (!ChooseSite(hint, false, out site, out mismatchConfirmed, installed.slot, SiteMatcher.Candidates(installed, catalogue))) return;
                if (!Catalogue.SupportsSlot(site, installed.slot) && !mismatchConfirmed)
                    throw new InvalidOperationException("설치 자료와 사이트 캠페인의 적용 대상이 다릅니다.");
                library.LinkSite(installed.id, site.id); installedView.Reload(catalogue); status.Text = "사이트 연결 완료 · 파일과 현재 적용 상태는 그대로 유지했습니다.";
            }
            catch (Exception error) { Error(error); }
        }
        async void UpdateInstalled(Campaign installed)
        {
            if (installed.kind == "dedicated") { await InstallDedicated(installed); return; }
            try { await OpenInstalledDistribution(installed); }
            catch (Exception error) { Error(error); }
        }
        async void OpenSiteInformation(Campaign installed)
        {
            if (installed.kind == "external")
            {
                AppDialog.Info(this, installed.name + "\n설치 방식: " + ExternalCampaigns.InstallationName(installed) +
                    "\n실행 방식: " + ExternalCampaigns.LaunchName(installed) +
                    "\n시작 맵: " + (installed.launcherMap ?? "사용 안 함") + "\n제작자 런처: " + (installed.launcherExecutable ?? "연결 안 됨") +
                    "\n격납고는 연결한 대상만 엽니다. 설치·업데이트는 제작자 안내를 따르세요." +
                    "\n연결을 열어도 현재 적용한 CCM은 유지합니다. 외부 런처가 바꾼 파일은 격납고에서 복원하지 않습니다.", "외부 연결 정보"); return;
            }
            try
            {
                var site = catalogue.FirstOrDefault(c => c.id == library.CatalogueId(installed.id));
                if (site == null) { status.Text = "사이트 캠페인을 먼저 연결해 주세요."; return; }
                ShowPage(archivePage); await archiveView.OpenCampaignAsync(site);
            }
            catch (Exception error) { Error(error); }
        }
        async Task OpenInstalledDistribution(Campaign installed)
        {
            if (busy || requesting || distributionView.DownloadInProgress) { status.Text = "진행 중인 작업을 먼저 마쳐 주세요."; return; }
            requesting = true;
            try
            {
                string linked=library.CatalogueId(installed.id);
                var site = catalogue.FirstOrDefault(c => c.id == linked);
                if (site==null && await RefreshSite())
                    site=catalogue.FirstOrDefault(c=>c.id==linked);
                if (site == null) { status.Text = "관리의 ‘사이트 캠페인 연결’을 먼저 선택해 주세요."; return; }
                await OpenUpdateFiles(site);
            }
            finally { requesting = false; }
        }
        async Task OpenUpdateFiles(Campaign site)
        {
            var links=DistributionPolicy.Links(site);
            if(links.Count==0){ShowPage(archivePage);if(!isolated)await archiveView.OpenCampaignAsync(site);return;}
            string url=links[0].url;
            if(links.Count>1){
                using(var picker=new DistributionLinkPicker(site,links)){
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    url=picker.SelectedUrl;
                }
            }
            await openDistribution(site,url);
            status.Text=site.name+" · 배포 파일 페이지";
        }
        async Task OpenRegisteredDistribution(Campaign site, string url)
        {
            if (DistributionPolicy.DrivePage(url)) { ShowPage(distributionPage); await distributionView.OpenAsync(site, url); }
            else if (Data.DirectZip(url)) await DownloadDirect(site, url);
            else if (DistributionPolicy.Https(url)) System.Diagnostics.Process.Start(url);
        }
        bool dataResetInProgress;
        async void RemoveAllManagedModes()
        {
            if (busy || distributionView.DownloadInProgress) return;
            try
            {
                BulkCleanupKind kind;
                using(var chooser=new BulkCleanupDialog(()=>BulkCleanupJournal.RecoveryHistoryText(root,preferenceFile)))
                {
                    if(chooser.ShowDialog(this)!=DialogResult.OK)return;
                    kind=chooser.Kind;
                }
                string selectedGame=game.Text,selectedDownloads=downloadsRoot;
                dataResetInProgress=kind==BulkCleanupKind.ResetData;
                SetBusy(true);
                try
                {
                    if(refreshing!=null)await refreshing;
                    var unfinished=BulkCleanupJournal.ReviewReports(root,preferenceFile);
                    if(unfinished.Count>0&&!AppDialog.Confirm(this,
                        "이전에 완료되지 않은 정리 기록이 있습니다. 먼저 기록과 실제 보관 상태를 확인하세요.\n"+
                        String.Join("\n",unfinished.Take(6))+
                        "\n\n이전 계획은 자동 재실행하지 않습니다. 현재 상태를 다시 조사하여 새 정리 대상을 확인할까요?",
                        "미완료 정리 기록","현재 상태 다시 확인","취소"))return;
                    var plan=await RunWork("정리 대상 확인",p=>BulkCleanup.Prepare(library,dedicatedLibrary,selectedGame,selectedDownloads,kind,p));
                    if(kind==BulkCleanupKind.ResetData)
                    {
                        string profile=isolated?Path.GetDirectoryName(preferenceFile):
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppChannel.Profile);
                        plan.Reset=await RunWork("초기화 소유권·보호 자료 확인",p=>
                            new FactoryResetRequest(root,profile,preferenceFile,downloadPreferenceFile,selectedGame,isolated));
                    }
                    string title=BulkCleanupDialog.TitleFor(kind);
                    if(!AppDialog.Confirm(this,plan.Preview(),title,
                        kind==BulkCleanupKind.ResetData?"확인 후 초기화":"확인 후 정리","취소"))return;
                    if(kind==BulkCleanupKind.ResetData&&!AppDialog.Confirm(this,
                        "일반판·개발판이 공유하는 게임/보관소/다운로드 경로와 확인된 공용 로그인·준비 설정도 초기화됩니다.\n"+
                        "게임 원본·사용자 Bank·Save·복구 백업 및 소유권 미확인 자료는 보존합니다. 이동된 Bank가 남으면 초기화를 중단합니다.\n"+
                        "기존 보관소와 보호 설정의 위치를 복구 기록에 남기며, 물리 삭제하지 않은 자료가 남습니다.\n\n"+
                        "초기화한 격납고를 다시 열겠습니까?","격납고 초기화 · 마지막 확인","초기화 실행","취소"))return;
                    var result=await RunWork(title,p=>BulkCleanup.Execute(library,dedicatedLibrary,plan,p));
                    if(kind==BulkCleanupKind.ResetData)
                    {
                        await CloseForDataReset(plan.Reset,result);
                        return;
                    }
                    installedView.Reload(catalogue);
                    if(hubReady)await PushLiveHubData();
                    status.Text=title+" 완료";
                    AppDialog.Info(this,String.Join("\n",result)+"\n\n원본 게임·사용자 Bank·Save·복구 자료는 유지합니다.",
                        kind==BulkCleanupKind.AllMods?"전체 모드 정리 결과":title+" 결과");
                }
                finally { dataResetInProgress=false;if(!IsDisposed)SetBusy(false); }
            }
            catch (Exception error) { Error(error); }
        }
        async Task CloseForDataReset(FactoryResetRequest reset,List<string> result)
        {
            bool timerWasEnabled=activityTimer.Enabled;
            bool handedOff=false;
            Exception failure=null;
            try
            {
                var archiveCore=archiveView.ActiveCleanupBrowser;
                var distributionCore=distributionView.ActiveCleanupBrowser;
                var hubCore=hubWeb==null||hubWeb.IsDisposed?null:hubWeb.CoreWebView2;
                await reset.ClearActiveBrowserCaches(archiveCore,distributionCore,hubCore);
                activityTimer.Stop();
                AppDialog.Info(this,String.Join("\n",result)+"\n\n모드 정리 완료. 창을 닫은 뒤 승인된 설정·캐시를 정리 또는 보호 보관하고 새 빈 보관소로 연결합니다.",
                    "격납고 초기화 준비 완료");
                reset.CaptureGuiBrowserProcesses(archiveCore,distributionCore,hubCore);
                archiveCore=null;distributionCore=null;hubCore=null;
                PendingDataReset=reset;
                SetBusy(false);
                Close();
                handedOff=IsDisposed||Disposing;
            }
            catch(Exception error){failure=error;}
            finally
            {
                if(!handedOff)
                {
                    PendingDataReset=null;
                    try{reset.CancelGuiClose(failure);}
                    catch(Exception logError){if(failure==null)failure=logError;else failure=new AggregateException(failure,logError);}
                    if(!IsDisposed&&!Disposing)
                    {
                        if(timerWasEnabled)activityTimer.Start();
                        else activityTimer.Stop();
                    }
                }
            }
            if(handedOff)return;
            if(IsDisposed||Disposing)
                throw new IOException("초기화 인계 실패. 복구 기록을 확인하세요.",failure);
            // Earlier mode/ZIP cleanup is already durable. Refresh the live
            // view; do not claim rollback or replay an interrupted request.
            installedView.Reload(catalogue);
            if(hubReady)await PushLiveHubData();
            SetBusy(false);
            status.Text="초기화 보류 · 기존 연결 유지";
            AppDialog.Info(this,"초기화를 보류했습니다. 기존 보관소 연결은 유지됩니다. 이미 끝난 모드·ZIP 정리는 되돌리지 않았습니다.\n복구 기록: "+
                reset.Journal.ReportPath+(failure==null?"\n창 종료가 취소되었습니다.":"\n"+failure.Message),"초기화 보류");
        }
        async void ClearAllRecordedBanks()
        {
            if (busy || distributionView.DownloadInProgress) return;
            try
            {
                string docs = isolated ? Path.Combine(root, "fixture-documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                var review = await RunWork("기록된 모든 뱅크 조사", p => UnlinkedBanks.ReviewRecorded(root, docs));
                if (review.missing.Count > 0) throw new IOException("기록된 뱅크의 위치를 확인할 수 없어 정리를 시작하지 않았습니다.\n" +
                    String.Join("\n", review.missing.Take(10)));
                if (review.copies.Count == 0)
                {
                    AppDialog.Info(this, "정리할 기록 뱅크가 없습니다.\n기본 SC2 뱅크·소유권 불명 파일은 보존했습니다.", "기록된 모든 뱅크 정리");
                    return;
                }
                string detail = "기록된 뱅크를 백업한 후 현재 위치에서 정리합니다.\n\n실제 Banks 폴더 " +
                    review.copies.Count(x => x.location == "live") + "개 · 격납고 보관본 " + review.copies.Count(x => x.location == "stash") +
                    "개\n총 " + review.copies.Count + "개 파일 / " + review.copies.Sum(x => x.bytes).ToString("N0") +
                    "바이트\n\n각 파일의 원래 위치·소유권·SHA-256을 복구본에 기록합니다.\n같은 이름의 실제 뱅크와 보관본도 각각 보존합니다.\n" +
                    "기본 SC2 뱅크·소유권 불명 파일·Save는 유지합니다.\n\n게임 실행 중이거나 파일이 변경/점유 중이면 중단합니다.\n" +
                    "복구는 뱅크 관리의 보관본 복원에서 진행할 수 있습니다.";
                if (!AppDialog.Confirm(this, detail, "기록된 모든 뱅크 정리", "백업 후 전체 정리", "취소")) return;
                SetBusy(true);
                try
                {
                    string selectedGame = game.Text;
                    string archive = await RunWork("전체 뱅크 백업·정리", p => UnlinkedBanks.ArchiveRecorded(root, docs, selectedGame, p));
                    var verified = UnlinkedBanks.VerifyArchive(archive);
                    status.Text = "기록된 모든 뱅크 정리 완료 · 복구본 검증 완료";
                    AppDialog.Info(this, "실제/보관 뱅크 " + verified.recorded.review.copies.Count + "개 정리 완료\n\n복구본:\n" +
                        archive + "\n\n뱅크 관리에서 원래 위치로 복원할 수 있습니다.", "전체 뱅크 정리 완료");
                }
                finally { SetBusy(false); }
            }
            catch (Exception error)
            {
                status.Text = "기록된 뱅크 정리 중단 · 원본과 복구 기록 보존";
                Error(error);
            }
        }
        async void RemoveInstalled(Campaign installed)
        {
            if (busy) return;
            if (installed.kind == "dedicated")
            {
                if (!AppDialog.Confirm(this, installed.name + " 캠페인을 제거하시겠습니까?\n\n격납고가 설치한 전용 캠페인 파일만 제거합니다.\n다른 캠페인이 함께 쓰는 파일과 뱅크·세이브·원본 백업은 보존합니다.",
                    "전용 캠페인 설치 제거", "제거")) return;
                SetBusy(true);
                try
                {
                    string selectedGame = game.Text;
                    bool recoveryRemoval = false;
                    Func<Action<WorkProgress>, bool> remove = progress => {
                        using (DedicatedLibrary.ApproveRepair(root, selectedGame, installed.id, recoveryRemoval))
                        {
                            dedicatedLibrary.Uninstall(installed.id, selectedGame, progress);
                            return true;
                        }
                    };
                    try { await RunWork("전용 캠페인 설치 제거", remove); }
                    catch (DedicatedDamageException damage)
                    {
                        if (!AppDialog.Confirm(this, damage.Message +
                            "\n\n선택한 캠페인만 안전하게 제거합니다. 누락 파일은 이미 없는 것으로 처리하고, 외부 변경 파일을 검증된 백업에 보존한 뒤 필요한 원본만 복원합니다." +
                            "\n다른 캠페인이 같이 쓰는 동일한 파일, 원본 ZIP, Bank, Save는 보존합니다." +
                            "\n복구 자료를 확인할 수 없거나 권한이 없으면 중단합니다.",
                            "전용 캠페인 · 안전 제거", "변경 파일 백업 후 제거", "취소")) return;
                        recoveryRemoval = true;
                    }
                    if (recoveryRemoval) await RunWork("전용 캠페인 손상 상태 안전 제거", remove);
                    installedView.Reload(catalogue); status.Text = "전용 캠페인 설치 제거 완료";
                    if (recoveryRemoval) AppDialog.Info(this,
                        "선택한 캠페인의 설치를 제거했습니다. 다시 설치할 수 있습니다.\n공용 파일은 남은 캠페인의 소유권을 유지합니다." +
                        "\n변경 파일 및 복구 기록: " + Path.Combine(root, "dedicated") +
                        "\ncompleted-* 폴더의 repair-8808.json 및 before 폴더를 보존하세요.",
                        "안전 제거 완료");
                }
                catch (Exception error) { Error(error); }
                finally { SetBusy(false); }
                // The web request can return while this async event is still
                // removing files. Publish the completed state after that work.
                if (hubReady) await PushLiveHubData();
                return;
            }
            if (installed.kind == "external")
            {
                if (!AppDialog.Confirm(this, installed.name + " 캠페인 연결을 제거하시겠습니까?\n\n설치 목록의 연결만 제거합니다.\n제작자 런처·시작 맵·뱅크·세이브·플레이 기록은 보존합니다.",
                    "전용 캠페인 설치 제거", "목록에서 제거")) return;
                externalCampaigns.Forget(installed.id); installedView.Reload(catalogue); return;
            }
            using (var dialog = new RemovalDialog(installed, library.Versions(installed.id).Count))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await RemoveInstalledSelected(installed,dialog.Kind);
            }
        }
        // Both optimized/native and themed manage screens share exactly the
        // same guarded file-removal implementation. A requested scope never
        // bypasses cancellation, ZIP preview or active-version confirmation.
        async Task RemoveInstalledSelected(Campaign installed, RemovalKind kind)
        {
            if(busy || installed==null || installed.kind=="dedicated" || installed.kind=="external")return;
            if(kind==RemovalKind.Reinstall)
            { await ReinstallInstalled(installed); return; }
            bool pendingRemoval=library.HasAnyTransitionRecovery;
            if(await HandlePendingTransitionRecovery(installed.name+" · 선택한 범위 삭제",true))return;
            if(pendingRemoval&&!Data.SameState(library.Installed(installed.id),installed))
            {AppDialog.Info(this,"정리 중 설치 버전이 변경되었습니다. 삭제할 버전을 다시 선택하세요.","삭제 대상 변경");return;}
            var active = library.Current();
            State retire=null;
            if (!library.IsVanillaCcmActive && kind != RemovalKind.PreviousVersions && active.active == installed.id &&
                (kind!=RemovalKind.CampaignOnly||active.versionKey==installed.versionKey||
                 library.FindVersion(active.active,active.versionKey)==null) &&
                !await EnsureActiveCcmReady("이전 적용 기록을 해제하고 선택한 삭제 작업을 계속할까요?\n"+installed.name,
                    "삭제 계속",s=>retire=s)) return;
            SetBusy(true);
            try
            {
                List<RegisteredZip> zips = null;
                bool includingBanks=kind==RemovalKind.AllIncludingBanks;
                CampaignBankRemovalPlan bankRemoval=null;
                if (kind == RemovalKind.AllInformation || includingBanks)
                {
                    using (var cancellation = new System.Threading.CancellationTokenSource())
                    {
                        try
                        {
                            zips = await RunWork("삭제할 ZIP 확인", progress => library.RemovalZips(installed.id,
                                new[] { downloadsRoot, Path.Combine(Storage.LegacyRoot, "downloads") }.Distinct(StringComparer.OrdinalIgnoreCase),
                                progress, cancellation.Token), cancellation);
                        }
                        catch (OperationCanceledException)
                        {
                            status.Text = "삭제할 ZIP 확인을 중단했습니다. 파일은 삭제하지 않았습니다.";
                            return;
                        }
                    }
                    string details=library.RemovalSummary(installed.id,zips);
                    if(includingBanks)
                    {
                        string docs=isolated ? Path.Combine(root,"fixture-documents") :
                            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        // Read-only inventory before any copy/deletion. Actual
                        // staging starts after a separate explicit warning.
                        var audit=UnlinkedBanks.AuditConnection(root,docs,installed.id);
                        if(audit.invalid>0||audit.stashed>0||audit.missing>0||
                            audit.duplicate>0||audit.unreadable>0||audit.recorded!=audit.available)
                            throw new InvalidOperationException(
                                "연결 뱅크 중 소유권·복구 상태가 불명확한 파일이 있습니다. 삭제하지 않았습니다.");
                        var owned=UnlinkedBanks.Linked(root,docs,new[]{installed.id});
                        details+="\n\n뱅크 포함 삭제: "+owned.Count+"개 / "+
                            owned.Sum(x=>x.bytes).ToString("N0")+"바이트";
                        foreach(var entry in owned.Take(12))
                            details+="\n"+entry.path+" / "+entry.bytes.ToString("N0")+"바이트 / SHA-256 "+
                                Data.Hash(entry.path);
                        if(owned.Count>12)details+="\n외 "+(owned.Count-12)+"개";
                        details+="\n삭제 전 별도 복구본을 보관합니다. 다른 캠페인 뱅크는 제외됩니다.";
                    }
                    using (var warning = new RemovalWarning(details,includingBanks))
                        if (warning.ShowDialog(this) != DialogResult.OK) return;
                    if(includingBanks)
                    {
                        if(!AppDialog.Confirm(this,installed.name+
                            "에 직접 연결된 뱅크만 포함해 제거합니다.\n\n삭제 후 복구본은 격납고 보관소에 남습니다.\n다른 캠페인과 소유 불명 Bank·세이브는 제거하지 않습니다.\n\n계속하시겠습니까?",
                            "뱅크 포함 삭제 · 마지막 확인","복구본 생성 후 삭제","취소"))return;
                        string docs=isolated ? Path.Combine(root,"fixture-documents") :
                            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        bankRemoval=await RunWork("뱅크 삭제 전 복구본 검증",progress=>
                            UnlinkedBanks.PrepareCampaignRemoval(root,docs,installed.id,
                                CcmBankScope.InstalledCcmIds(library)));
                    }
                }
                else if (retire==null && kind == RemovalKind.CampaignOnly && library.Current().active == installed.id &&
                    library.Current().versionKey == installed.versionKey)
                    if (!AppDialog.Confirm(this, "게임 메뉴로 나온 뒤 삭제하세요.\n선택한 버전의 적용을 해제하고 삭제합니다.\n이전 버전·ZIP·뱅크·세이브는 유지합니다.",
                        "적용 중인 버전 삭제", "해제 후 삭제")) return;
                await RunWork("캠페인 정리", progress => {
                    if(retire!=null)library.DiscardBrokenApplication(retire,progress);
                    library.Remove(installed.id,installed.versionKey,
                        includingBanks?RemovalKind.AllInformation:kind,
                        kind==RemovalKind.AllInformation||includingBanks,zips,progress);
                    if(includingBanks)UnlinkedBanks.FinishCampaignRemoval(root,bankRemoval);
                    return true;
                });
                installedView.Reload(catalogue);
                status.Text = includingBanks ? "캠페인과 명시 연결 뱅크 제거 완료 · 별도 뱅크 복구본 유지 · 다른 캠페인 및 세이브 유지" :
                    kind == RemovalKind.AllInformation ? "전체 보관 버전·확인된 ZIP·연결 정보 삭제 완료 · 뱅크·세이브 유지" :
                    kind == RemovalKind.PreviousVersions ? "이전 버전 삭제 완료 · 선택·최신·적용 버전과 ZIP 유지" :
                    "선택한 버전 삭제 완료 · 다른 버전·ZIP·뱅크·세이브 유지";
            }
            catch (Exception error) { Error(error); }
            finally { SetBusy(false); }
        }
        async Task ReinstallInstalled(Campaign installed,bool selectNewZip=false)
        {
            if(busy||distributionView.DownloadInProgress||installed==null)return;
            string zip=null;
            while(true)
            {
            zip=null;
            try
            {
                if(await HandlePendingTransitionRecovery(installed.name+" · 재설치",true))return;
                State retire=null;
                zip=!selectNewZip?library.ReinstallZipCandidate(installed):null;
                if(zip==null||!AppDialog.Confirm(this,"확인된 원본 ZIP 후보:\n"+zip+
                    "\n\nZIP을 검증한 뒤 기존 설치를 교체합니다. 다른 위치의 ZIP도 선택할 수 있습니다.",
                    "재설치 원본 선택","이 ZIP 사용","다른 ZIP 선택"))
                {
                    using(var file=new OpenFileDialog{Title="다시 설치할 ZIP 또는 새 버전 ZIP 선택",Filter="ZIP 파일 (*.zip)|*.zip",CheckFileExists=true,Multiselect=false})
                    {
                        if(file.ShowDialog(this)!=DialogResult.OK)return;
                        zip=file.FileName;
                    }
                    {
                        string digest;
                        SetBusy(true);
                        try { digest=await RunWork("선택한 ZIP 확인",progress=>Data.Hash(zip)); }
                        finally { SetBusy(false); }
                        if(!String.Equals(digest,installed.versionKey,StringComparison.OrdinalIgnoreCase))
                        {
                            if(await HandlePendingTransitionRecovery(installed.name+" · 새 ZIP 설치",true))return;
                            await ImportZipFile(zip,catalogue.FirstOrDefault(c=>c.id==library.CatalogueId(installed.id)));
                            return;
                        }
                    }
                }
                string question=installed.name+" · "+installed.version+"\n"+zip+
                    "\n\nZIP을 검증하고 적용을 해제한 뒤 설치 파일을 교체합니다. 기존 설치는 교체가 끝난 뒤 휴지통으로 보냅니다."+
                    "\n뱅크·세이브·다른 버전·사이트 연결은 유지합니다. 게임을 종료한 뒤 계속하세요.";
                if(!library.IsVanillaCcmActive&&library.Current().active==installed.id&&
                    !await EnsureActiveCcmReady(question,"재설치",s=>retire=s,true))return;
                if(retire==null&&!AppDialog.Confirm(this,question,"캠페인 재설치","재설치","취소"))return;
                SetBusy(true);
                try
                {
                    var selected=installed;
                    var item=await RunWork("캠페인 검증 후 재설치",progress=>library.ReinstallFromZip(selected,zip,progress,retire));
                    installedView.Reveal(catalogue,item);
                    status.Text=item.name+" · 재설치 완료 · 적용은 별도";
                    AppDialog.Info(this,"기존 설치를 삭제하고 다시 설치했습니다.\n뱅크·세이브·원본 ZIP은 보존했습니다. 이제 다시 적용할 수 있습니다.","재설치 완료");
                    if(hubReady)await PushLiveHubData();
                    return;
                }
                finally{SetBusy(false);}
            }
            catch(OperationCanceledException){status.Text="재설치를 중단했습니다. 다시 시도할 수 있습니다.";return;}
            catch(Exception error)
            {
                if(!isolated&&zip!=null&&(error is Data.ZipMemberFailure||Data.IsCrcError(error)))
                {
                    if(!OfferAnotherZip(error,zip))return;
                    selectNewZip=true;
                }
                else {AppDialog.Info(this,error.Message,"재설치 중단 · 원본 ZIP 보존");return;}
            }
            }
        }
        async void PickVersion(Campaign installed)
        {
            if (busy) return;
            var versions = library.Versions(installed.id);
            if (versions.Count == 0) return;
            using (var dialog = new VersionManagementDialog(installed, versions, selected =>
            {
                try { OpenInWindowsExplorer(library.VersionFolder(selected)); }
                catch (Exception error) { Error(error); }
            }))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) await ApplyInstalledVersion(installed, dialog.SelectedVersion.versionKey);
            }
        }
        Task<bool> ApplyInstalled(Campaign item)
        {
            if (item.kind == "dedicated")
                return !dedicatedLibrary.IsInstalled(item) || dedicatedLibrary.NeedsRepair(item)
                    ? InstallDedicated(item) : PlayDedicated(item);
            if (item.kind == "external") return LaunchExternal(item);
            return ApplyInstalledVersion(item, item.versionKey);
        }
        public static bool DedicatedAction(string url, out string action, out string id)
        {
            int episode;
            return DedicatedAction(url, out action, out id, out episode);
        }
        public static bool DedicatedAction(string url, out string action, out string id, out int episode)
        {
            action = id = null;
            episode = 0;
            if (!ArchiveView.InternalUrl(url)) return false;
            var match = System.Text.RegularExpressions.Regex.Match(url,
                "^" + System.Text.RegularExpressions.Regex.Escape(Data.Site) + "/hangar.html[?]action=(install|play)&campaign=([a-z0-9][a-z0-9-]{0,99})(?:&episode=([1-3]))?$");
            if (!match.Success) return false;
            action = match.Groups[1].Value; id = match.Groups[2].Value;
            if (match.Groups[3].Success)
            {
                if (action != "play") return false;
                episode = Int32.Parse(match.Groups[3].Value);
            }
            return true;
        }
        internal static AppDialog DedicatedConflictDialog(Campaign item, DedicatedConflict conflict, string action)
        {
            string message = "현재 사용 중인 캠페인 모드: " + conflict.campaignName +
                "\n" + action + "할 전용 캠페인: " + item.name +
                "\n\n두 캠페인이 같은 파일을 사용합니다.\n겹치는 파일: " + conflict.path +
                "\n\n현재 캠페인 모드의 적용을 해제하고 계속 진행할까요?" +
                (action == "실행" ? "\n해제 후 전용 캠페인 파일을 다시 받아 검증·설치한 뒤 실행합니다." : "") +
                "\n받아둔 모드 파일과 저장한 진행 상황은 삭제하지 않습니다.";
            return new AppDialog("현재 캠페인 모드와 파일이 겹칩니다", message, "예", "아니오")
                { ClientSize = new Size(680, 560), MinimumSize = new Size(560, 460) };
        }
        bool ConfirmDedicatedConflict(Campaign item, DedicatedConflict conflict, string action)
        {
            return (bool)Invoke(new Func<bool>(delegate {
                using (var dialog = DedicatedConflictDialog(item, conflict, action))
                    return dialog.ShowDialog(this) == DialogResult.OK;
            }));
        }
        internal static AppDialog DedicatedInstallRemovalDialog(Campaign item, IReadOnlyList<DedicatedConflict> conflicts)
        {
            string blockers = String.Join("\n", conflicts.GroupBy(c=>c.campaignId,StringComparer.Ordinal)
                .Select(group=>"• "+group.First().campaignName+" — "+group.Count()+"개 충돌 파일\n"+
                    String.Join("\n",group.Select(c=>"   "+c.path))));
            string message = "설치할 캠페인: " + item.name +
                "\n\n다음 전용 캠페인이 동일한 경로에 다른 파일을 사용하여 설치가 막혔습니다.\n" +
                blockers +
                "\n\n위 캠페인을 설치 제거해 미설치 상태로 바꾸고 계속할까요?" +
                "\n원본 ZIP, Bank, Save, 기록 및 다른 캠페인이 공유하는 파일은 보존합니다." +
                "\n새 캠페인 파일은 먼저 검증합니다. 이후 설치가 실패하면 제거한 캠페인은 미설치 상태로 남을 수 있습니다.";
            return new AppDialog("전용 캠페인 설치 충돌", message, "기존 캠페인 설치 제거 후 계속", "취소")
                { ClientSize = new Size(750, 590), MinimumSize = new Size(640, 480) };
        }
        bool ConfirmDedicatedInstallRemoval(Campaign item, IReadOnlyList<DedicatedConflict> conflicts)
        {
            return (bool)Invoke(new Func<bool>(delegate {
                using (var dialog = DedicatedInstallRemovalDialog(item, conflicts))
                    return dialog.ShowDialog(this) == DialogResult.OK;
            }));
        }
        string SelectOfficialOriginalZipFolder(Campaign item, AuthorSourcePlan plan)
        {
            return (string)Invoke(new Func<string>(delegate {
                // The browser stays in Hangar. Only the exact creator ZIP(s)
                // captured from an explicit user click can satisfy this gate.
                // Folder selection is a fallback, not the normal install path.
                using (var dialog = new AuthorOriginalBrowser(item, plan, root))
                {
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedFolder : null;
                }
            }));
        }
        internal void ShowOfficial403Demo()
        {
            var item = new Campaign {
                id = "case20-v89-403-demo", kind = "dedicated", name = "LifeForce (403 UI demo)",
                officialPublisherPage = "https://playlifeforce.com/"
            };
            var plan = new AuthorSourcePlan { originalZips = new List<AuthorZipSource> {
                new AuthorZipSource { name = "Campaign_Download.zip",
                    url = "https://playlifeforce.com/Campaign_Download.zip", bytes = 187440669,
                    sha256 = "d98ebab24a017e814c2dcb010a3b3a55f0f19d3aacc53dcfde8ffd58b9d994bc" }
            } };
            // Live browser/ZIP capture QA, never installs into the game. The
            // source hash is from an existing read-only original sample.
            SelectOfficialOriginalZipFolder(item, plan);
            Close();
        }
        void OpenCreator(Campaign item)
        {
            if (DistributionPolicy.Https(item.creatorUrl)) Process.Start(item.creatorUrl);
        }
        bool ConfirmDedicatedRepair(Campaign item)
        {
            return AppDialog.Confirm(this, item.name +
                "\n\n선택한 전용 캠페인의 누락·변경 파일을 검증된 설치 자료로 복구합니다." +
                "\n외부 변경 파일은 덮어쓰기 전에 SHA-256을 확인한 별도 복구 백업에 보존합니다." +
                "\n공용 파일은 동일한 검증본으로만 복구하며 다른 캠페인, 원본 ZIP, Bank, Save는 보존합니다." +
                "\n스타크래프트 II를 종료한 상태에서 진행하세요.",
                "전용 캠페인 복구·재설치", "백업 후 복구", "취소");
        }
        async Task<bool> InstallDedicated(Campaign item, bool forceRepair = false)
        {
            if (busy || distributionView.DownloadInProgress) return false;
            bool approvedRepair = false;
            try
            {
                approvedRepair = forceRepair || dedicatedLibrary.NeedsRepair(item);
                if (approvedRepair && !ConfirmDedicatedRepair(item)) return false;
                if (SiteAuthorSource.HasContract(item))
                {
                    SiteAuthorSource.Validate(item);
                    if (!AppDialog.Confirm(this, item.name +
                        "\n\n제작자 공식 다운로드 파일에 한국어 패치를 적용한 뒤 격납고가 설치합니다." +
                        "\n공식 출처: " + item.officialPublisherPage +
                        "\n\n다운로드만 직접 받으면 되고, 설치는 격납고가 자동으로 진행합니다." +
                        "\n받은 ZIP은 압축을 풀거나 이름을 변경하지 마세요." +
                        "\n기존 게임 진행 기록과 다른 설치 파일은 보존합니다.",
                        "공식 원본 + 한국어 패치 설치", "설치", "취소")) return false;
                    SetBusy(true);
                    using (var cancellation = new System.Threading.CancellationTokenSource())
                    {
                        string selectedGame = game.Text;
                        await RunWork("공식 원본 + 한국어 패치 설치", progress => {
                            using (DedicatedLibrary.ApproveRepair(root, selectedGame, item.id, approvedRepair))
                                SiteAuthorSource.Install(item, selectedGame, root, progress, cancellation.Token,
                                    conflict => ConfirmDedicatedConflict(item, conflict, "설치"),
                                    conflicts => ConfirmDedicatedInstallRemoval(item, conflicts),
                                    plan => SelectOfficialOriginalZipFolder(item, plan));
                            return true;
                        }, cancellation);
                    }
                    installedView.Reveal(catalogue, item);
                    status.Text = item.name + " · 공식 원본 + 한국어 패치 설치 완료. 실행을 눌러 시작하세요.";
                    return true;
                }
                var originalSource = OriginalTranslatorSource.For(item);
                if (originalSource != null)
                {
                    bool direct = !String.IsNullOrEmpty(originalSource.VerifiedSha256);
                    if (!AppDialog.Confirm(this, item.name +
                        "\n\n원작자 또는 번역자의 공식 배포 ZIP을 원래 배포처에서 받으며 재배포하지 않습니다." +
                        "\n공식 출처: " + originalSource.PublisherPage +
                        "\n\n받은 파일을 확인하고 설치합니다. 기존 게임 진행 기록은 그대로 보존합니다.",
                        "공식 배포처에서 설치", "계속", "취소")) return false;
                    if (direct) return await InstallOriginalTranslatorDirect(item, originalSource, approvedRepair);
                    ShowPage(distributionPage);
                    await distributionView.OpenAsync(item, originalSource.DownloadPage);
                    return false;
                }
                if (!DedicatedLibrary.Ready(item)) throw new InvalidOperationException("검증된 한글 완성본이 아직 준비되지 않았습니다.");
                var selected = item;
                if (DedicatedLibrary.HasVoiceOptions(item))
                    using (var dialog = new DedicatedVoiceDialog(dedicatedLibrary.Voice(item) == "en", dedicatedLibrary.IsInstalled(item)))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                        selected = DedicatedLibrary.VoiceVariant(item, dialog.English);
                    }
                SetBusy(true);
                using (var cancellation = new System.Threading.CancellationTokenSource())
                {
                    string selectedGame = game.Text;
                    await RunWork("전용 캠페인 설치", progress => {
                        using (DedicatedLibrary.ApproveRepair(root, selectedGame, item.id, approvedRepair))
                            dedicatedLibrary.Install(selected, selectedGame, progress, cancellation.Token,
                                conflict => ConfirmDedicatedConflict(item, conflict, "설치"),
                                conflicts => ConfirmDedicatedInstallRemoval(item, conflicts));
                        return true;
                    }, cancellation);
                }
                installedView.Reveal(catalogue, item);
                status.Text = "전용 캠페인 설치 완료 · " + item.name + " · 실행을 눌러 시작하세요.";
                return true;
            }
            catch (OperationCanceledException) { status.Text = "전용 캠페인 설치를 중단했습니다. 기존 설치는 보존했습니다."; return false; }
            catch (DedicatedDamageException damage)
            {
                if (approvedRepair) { Error(damage); return false; }
            }
            catch (Exception error) { Error(error); return false; }
            finally { SetBusy(false); installedView.Reload(catalogue); }
            return await InstallDedicated(item, true);
        }
        async Task<bool> InstallOriginalTranslatorZip(Campaign item, string zip, bool forceRepair = false)
        {
            if (busy) throw new InvalidOperationException("다른 설치가 진행 중입니다. 다운로드 완료 후 다시 시도해 주세요.");
            if (OriginalTranslatorSource.For(item) == null)
                throw new InvalidOperationException("공식 원 배포처 설치 대상이 아닙니다.");
            if (!File.Exists(zip) || !String.Equals(Path.GetExtension(zip), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("번역자 공식 ZIP 파일을 선택해 주세요.");
            bool approvedRepair = forceRepair || dedicatedLibrary.NeedsRepair(item);
            if (approvedRepair && !ConfirmDedicatedRepair(item)) return false;
            SetBusy(true);
            try
            {
                string selectedGame = game.Text;
                using (var cancellation = new System.Threading.CancellationTokenSource())
                    await RunWork("원 배포 ZIP 대조·설치", progress => {
                        using (DedicatedLibrary.ApproveRepair(root, selectedGame, item.id, approvedRepair))
                            dedicatedLibrary.InstallOfficialTranslatorZip(item, zip, selectedGame, progress, cancellation.Token,
                                conflict => ConfirmDedicatedConflict(item, conflict, "설치"),
                                conflicts => ConfirmDedicatedInstallRemoval(item, conflicts));
                        return true;
                    }, cancellation);
                installedView.Reveal(catalogue, item);
                status.Text = item.name + " · 원 배포 ZIP 확인·설치 완료. 실행을 눌러 시작하세요.";
                return true;
            }
            catch (DedicatedDamageException damage)
            {
                if (approvedRepair) { Error(damage); return false; }
            }
            finally { SetBusy(false); installedView.Reload(catalogue); }
            return await InstallOriginalTranslatorZip(item, zip, true);
        }
        async Task<bool> InstallOriginalTranslatorDirect(Campaign item, OriginalTranslatorSource source, bool approvedRepair = false)
        {
            if (busy || distributionView.DownloadInProgress)
                throw new InvalidOperationException("다른 다운로드·설치가 진행 중입니다.");
            if (source == null || String.IsNullOrEmpty(source.VerifiedSha256) ||
                !File.Exists(Path.Combine(game.Text ?? "", "StarCraft II.exe")))
                throw new InvalidOperationException("검증된 공식 ZIP과 스타크래프트 II 게임 폴더를 먼저 확인해 주세요.");
            // Never download gigabytes while the game is running: installation
            // will require the same closed-game gate.
            ExternalCampaigns.RequireGameClosed(game.Text);
            // Cache by publisher-verified SHA, not by catalogue title. Reinstall
            // never redownloads gigabytes when the exact official ZIP survives.
            // The original archive bytes and filename remain unchanged.
            string directory = Path.Combine(downloadsRoot, "official-translator-cache", source.VerifiedSha256);
            Directory.CreateDirectory(directory);
            string complete = Path.Combine(directory, source.FileName);
            SetBusy(true);
            try
            {
                string selectedGame = game.Text;
                using (var cancellation = new System.Threading.CancellationTokenSource())
                    await RunWork("제작자 원본 다운로드·전용 설치", progress => {
                        if (File.Exists(complete))
                        {
                            if (new FileInfo(complete).Length != source.VerifiedBytes ||
                                Data.Hash(complete, cancellation.Token) != source.VerifiedSha256)
                                throw new InvalidDataException("기존 공식 ZIP 캐시의 크기 또는 SHA-256이 다릅니다. 기존 파일을 덮어쓰지 않습니다: " + complete);
                            if (progress != null) progress(new WorkProgress("이미 받은 공식 ZIP 재사용", source.VerifiedBytes,
                                source.VerifiedBytes, true));
                        }
                        else
                        {
                            DedicatedLibrary.Download(source.DownloadPage, complete,
                                source.VerifiedBytes, source.VerifiedSha256, progress, cancellation.Token);
                        }
                        using (DedicatedLibrary.ApproveRepair(root, selectedGame, item.id, approvedRepair))
                            dedicatedLibrary.InstallOfficialTranslatorZip(item, complete, selectedGame, progress,
                                cancellation.Token, conflict => ConfirmDedicatedConflict(item, conflict, "설치"),
                                conflicts => ConfirmDedicatedInstallRemoval(item, conflicts));
                        return true;
                    }, cancellation);
                installedView.Reveal(catalogue, item);
                status.Text = item.name + " · 공식 ZIP 검증·설치 완료. 원본 ZIP은 다운로드 폴더에 보존했습니다.";
                return true;
            }
            catch (Exception)
            {
                status.Text = File.Exists(complete)
                    ? "공식 ZIP은 보존했습니다. 설치가 완료되지 않았습니다: " + directory
                    : "공식 파일 다운로드 또는 설치 중단 · 미완료 다운로드는 정리했습니다.";
                throw;
            }
            finally
            {
                if (!File.Exists(complete) && Directory.Exists(directory) &&
                    !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory, false);
                SetBusy(false); installedView.Reload(catalogue);
            }
        }
        async Task<bool> PlayDedicated(Campaign item, int episode = 0)
        {
            if (busy || distributionView.DownloadInProgress) return false;
            // Dedicated maps are not the managed CCM transition which owns
            // the pending Bank journal; preserve independent launch support.
            // A legacy Odyssey install still points to the act subfolders.
            // Reinstall into the corrected shared folder before attempting a
            // launcher that would fail to resolve its sibling mission maps.
            if (dedicatedLibrary.NeedsRepair(item)) return await InstallDedicated(item);
            try
            {
                ExternalCampaigns.RequireGameClosed(game.Text);
                SetBusy(true);
                string selectedGame = game.Text;
                var start = await RunWork("전용 캠페인 실행 파일 확인", progress => {
                    return dedicatedLibrary.LaunchInfo(item, selectedGame, episode,
                        conflict => ConfirmDedicatedConflict(item, conflict, "실행"), progress);
                });
                using (var process = Process.Start(start))
                    if (process == null) throw new IOException("스타2 실행 요청을 시작하지 못했습니다.");
                externalSession = item.id; externalProcess = null;
                externalPendingUntil = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency + 120;
                status.Text = "전용 캠페인 실행 요청 완료 · " + item.name;
                return true;
            }
            catch (OperationCanceledException) { status.Text = "전용 캠페인 실행을 취소했습니다."; return false; }
            catch (DedicatedDamageException) { }
            catch (Exception error) { Error(error); return false; }
            finally { SetBusy(false); installedView.Reload(catalogue); }
            return await InstallDedicated(item, true);
        }
        string DedicatedClientState()
        {
            return dedicatedLibrary.ArchiveClientState(catalogue);
        }
        // Existing deployed CCM selection: preserve the old Hangar-compatible
        // path, including selected-package-only dependency handling and no
        // automatic Bank movement/restoration.

        string[] ConfirmForeignVanillaMods(Campaign item,string versionKey,IEnumerable<string> dependencies)
        {
            var paths=library.PreviewForeignVanillaMods(item.id,game.Text,versionKey,dependencies);
            if(paths.Length==0)return paths;
            string names=String.Join("\n",paths.Take(6).Select(p=>"• "+Path.GetFileName(p)))+
                (paths.Length>6?"\n외 "+(paths.Length-6)+"개":"");
            bool approved=AppDialog.Confirm(this,
                "기존 모드 "+paths.Length+"개가 새 캠페인의 설치 위치와 겹칩니다.\n\n"+names+
                "\n\n백업 후 적용을 선택하면 기존 모드 원본을 보존하고 SHA-256으로 확인한 뒤 새 캠페인을 적용합니다."+
                "\nCCM 방식을 해제할 때 보존한 모드를 자동으로 돌려놓습니다. 게임·Bank·Save는 삭제하지 않습니다."+
                "\n백업에 실패하거나 취소하면 적용하지 않습니다.",
                "기존 모드 백업 후 적용","백업 후 적용","취소");
            if(!approved){status.Text="캠페인 적용 취소 · 기존 모드를 유지했습니다.";return null;}
            return paths;
        }

        Task<bool> ConfirmCcmModeSwitch(Campaign item,string versionKey,Action<State> approve)
        {
            return EnsureActiveCcmReady("이전 적용 기록을 해제하고 선택한 CCM 방식으로 새로 적용할까요?\n"+
                item.name+" · "+(library.FindVersion(item.id,versionKey)??item).version+
                "\n새 적용에 실패해도 이전 기록은 해제된 상태로 남습니다.","해제 후 새로 적용",approve);
        }
        async Task<bool> ApplyVanillaCcmVersion(Campaign item, string versionKey,
            bool confirmationAlreadyGiven = false
            )
        {
            if (busy) return false;
            if (!File.Exists(Path.Combine(game.Text, "StarCraft II.exe")))
            {
                ShowPage(settingsPage);
                status.Text = "게임 경로를 먼저 선택해 주세요.";
                return false;
            }
            State retire=null;
            if(!library.IsVanillaCcmActive&&!await ConfirmCcmModeSwitch(item,versionKey,s=>retire=s))return false;
            if (retire==null && applyConfirmation.Checked && !confirmationAlreadyGiven)
                using (var confirmation = new ApplyConfirmation(item, game.Text))
                {
                    if (confirmation.ShowDialog(this) != DialogResult.OK) return false;
                    if (confirmation.DoNotAskAgain) applyConfirmation.Checked = false;
                }
            string[] foreignMods;
            try {foreignMods=ConfirmForeignVanillaMods(item,versionKey,new[]{item.id});}
            catch(Exception error){Error(error);return false;}
            if(foreignMods==null)return false;
            bool removePrevious = autoRemovePreviousVersions.Checked;
            Exception crcFailure;
            SetBusy(true);
            try
            {
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                string selectedGame = game.Text;
                await RunWork("CCM+격납고 호환 적용", progress => {
                    library.LastCcmSaveBackup=null;
                    if(retire!=null)library.DiscardBrokenApplication(retire,progress);
                    var before=library.Current();
                    string warning=retire!=null||before.active==item.id&&before.versionKey==versionKey&&
                        before.applyMode==CampaignApplyMode.Ccm?null:
                        BackupConfiguredOutgoing(before,item.id,CampaignApplyMode.Ccm,selectedGame,progress);
                    library.ActivateVanillaCcmCompatibility(item.id, selectedGame, versionKey,foreignMods,progress);
                    lastBankApplicationWarning=warning;
                    lastBankApplicationCampaign=before.active;
                    return true;
                });
                string cleanupError = await CleanupPreviousVersionsAfterApply(item, versionKey, removePrevious);
                installedView.Reload(catalogue);
                status.Text = "CCM+격납고 호환 적용 완료 · " + item.name +
                    ((library.LastCcmSaveBackup??"").StartsWith("저장 자동 보관 보류",StringComparison.Ordinal)
                        ? " · 저장 백업 보류 (원본 유지)" : " · 기존 CCM 적용·복구 흐름을 유지했습니다.") +
                    (cleanupError == null ? "" : " · 이전 버전 자동 삭제 실패");
                if (cleanupError != null)
                {
                    AddJob("CCM+격납고 호환 적용 완료 · 이전 버전 자동 삭제 실패: " + cleanupError);
                    AppDialog.Info(this, "CCM+격납고 호환 적용은 완료했습니다.\n이전 보관 버전을 모두 정리하지 못했습니다.\n\n" + cleanupError,
                        "이전 버전 자동 삭제 실패");
                }
                if (hubReady) await PushLiveHubData();
                return true;
            }
            catch (Exception error)
            {
                if(!Data.IsCrcError(error)){Error(error);return false;}
                crcFailure=error;
            }
            finally { SetBusy(false); }
            return await OfferOriginalCcmRecovery(item,versionKey,crcFailure);
        }
        async Task<bool> ApplyFullCcmVersion(Campaign item, string versionKey,
            bool confirmationAlreadyGiven = false
            )
        {
            if (busy) return false;
            if (!File.Exists(Path.Combine(game.Text, "StarCraft II.exe")))
            {
                ShowPage(settingsPage);
                status.Text = "게임 경로를 먼저 선택해 주세요.";
                return false;
            }
            State retire=null;
            if(!library.IsVanillaCcmActive&&!await ConfirmCcmModeSwitch(item,versionKey,s=>retire=s))return false;
            if (retire==null && applyConfirmation.Checked && !confirmationAlreadyGiven)
                using (var confirmation = new ApplyConfirmation(item, game.Text))
                {
                    if (confirmation.ShowDialog(this) != DialogResult.OK) return false;
                    if (confirmation.DoNotAskAgain) applyConfirmation.Checked = false;
                }
            var dependencyCampaignIds=applyModeStore.CcmDependencyCampaignIds(null,item);
            string[] foreignMods;
            try {foreignMods=ConfirmForeignVanillaMods(item,versionKey,dependencyCampaignIds);}
            catch(Exception error){Error(error);return false;}
            if(foreignMods==null)return false;
            // Full CCM is a fast file-only application: no Bank preview,
            // checkpoint, move or restoration, even with backup opt-ins.
            bankPreflightWarning=null;
            BankSwitchPreview bankPlan=null;
            // The selected campaign alone uses the newly saved mode.
            // Existing other families stay deployed until explicitly applied.
            bool removePrevious = autoRemovePreviousVersions.Checked;
            Exception crcFailure;
            SetBusy(true);
            try
            {
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                string selectedGame = game.Text;
                await RunWork("완전 CCM 방식 적용", progress => {
                    if(retire!=null)library.DiscardBrokenApplication(retire,progress);
                    library.BankSidecarsPaused=true;
                    library.BankPauseReason=null;
                    try {
                    library.ActivateVanillaCcm(item.id, selectedGame, versionKey,
                        bankPlan,dependencyCampaignIds,foreignMods,progress);
                    } finally {library.BankSidecarsPaused=false;library.BankPauseReason=null;}
                    lastBankApplicationWarning=null;
                    lastBankApplicationCampaign=library.Current().active;
                    return true;
                });
                string cleanupError = await CleanupPreviousVersionsAfterApply(item, versionKey, removePrevious);
                installedView.Reload(catalogue);
                status.Text = "완전 CCM 방식 적용 완료 · " + item.name +
                    " · 원본 CCM처럼 캠페인 폴더를 비우고 보관본을 복사했습니다. " +
                    "뱅크 백업·이동·복원은 수행하지 않았습니다."+
                    (bankPreflightWarning==null?"":" · 뱅크 연결/복구는 보류 · 게임 실행 가능")+
                    (cleanupError == null ? "" : " · 이전 버전 자동 삭제 실패");
                if(bankPreflightWarning!=null)AddJob(bankPreflightWarning);
                if (cleanupError != null)
                {
                    AddJob("CCM 적용 완료 · 이전 버전 자동 삭제 실패: " + cleanupError);
                    AppDialog.Info(this, "CCM 적용은 완료했습니다.\n이전 보관 버전을 모두 정리하지 못했습니다.\n\n" + cleanupError,
                        "이전 버전 자동 삭제 실패");
                }
                if (hubReady) await PushLiveHubData();
                return true;
            }
            catch (Exception error)
            {
                if(!Data.IsCrcError(error)){Error(error);return false;}
                crcFailure=error;
            }
            finally { SetBusy(false); }
            return await OfferOriginalCcmRecovery(item,versionKey,crcFailure);
        }
        BankSwitchPreview PrepareVanillaCcmBankSwitch(out bool cancelled)
        {
            cancelled=false;bankPreflightWarning=null;
            try {
                if(BankPlacement.HasPending(root))
                    BankQuarantineRecovery.RecoverAutomatically(root,BankDocuments(),
                        Path.Combine(root,"transaction"),library.Current().active);
                var preview=library.PreviewVanillaCcmBanks(game.Text,false);
                if(preview.unavailableCount>0) {
                    bankPreflightWarning=BankPlacement.UnavailableGuidance(preview,root,BankDocuments());
                    return null;
                }
                return preview;
            } catch(Exception error) {
                if(error is OperationCanceledException || error is OutOfMemoryException)throw;
                bankPreflightWarning="뱅크 자동 복구 보류 · 원본 유지 · 캠페인 적용 계속: "+error.Message;
                return null;
            }
        }
        async Task<bool> ApplyCollisionOnlyVersion(Campaign item, string versionKey
            , bool recoveryRetry = false,State approvedReplacement=null)
        {
            if (busy) return false;
            if (!File.Exists(Path.Combine(game.Text, "StarCraft II.exe")))
            {
                ShowPage(settingsPage);
                status.Text = "게임 경로를 먼저 선택해 주세요.";
                return false;
            }
            var beforeApply = library.Current();
            bool verifiedMenu = false;
            if (!String.IsNullOrWhiteSpace(beforeApply.active) &&
                (beforeApply.active != item.id || beforeApply.versionKey != versionKey))
            {
                try { CampaignMissionGuard.RefuseIfConfirmed(beforeApply); }
                catch (CampaignMissionGuard.ActiveMissionException mission)
                {
                    AppDialog.Info(this, mission.Message, "진행 중인 캠페인 전환 불가");
                    return false;
                }
                catch (CampaignMissionGuard.AmbiguousMissionException uncertain)
                {
                    verifiedMenu = AppDialog.Confirm(this, uncertain.Message,
                        "진행 중인 캠페인 전환 불가",
                        "캠페인 선택 화면 확인 · 계속", "전환 취소");
                    if (!verifiedMenu) return false;
                }
            }
            State replaceBroken=null;
            if (!library.IsVanillaCcmActive && !await ConfirmCcmApplication(item,versionKey,s=>replaceBroken=s,approvedReplacement)) return false;
            if (replaceBroken==null && !library.IsVanillaCcmActive && beforeApply.active == item.id &&
                beforeApply.versionKey == versionKey &&
                beforeApply.applyMode == CampaignApplyMode.Conflict &&
                String.Equals(beforeApply.gameRoot,game.Text,StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "이미 적용된 버전입니다 · " + item.name;
                return true;
            }
            // A closed game is not consent to replace the selected CCM.
            // The user's explicit "confirm before applying" preference must
            // be respected even when no SC2 process is running.
            if (replaceBroken==null && applyConfirmation.Checked)
                using (var confirmation = new ApplyConfirmation(item, game.Text))
                {
                    if (confirmation.ShowDialog(this) != DialogResult.OK) return false;
                    if (confirmation.DoNotAskAgain) applyConfirmation.Checked = false;
                }
            bool removePrevious = autoRemovePreviousVersions.Checked;
            Exception applyError = null;
            SetBusy(true);
            try
            {
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                await RunWork("모드·맵 충돌방지 방식 적용", progress => {
                    string backupWarning=replaceBroken!=null?null:BackupConfiguredOutgoing(beforeApply,item.id,
                        CampaignApplyMode.Conflict,game.Text,progress);
                    // The existing hashed moving-deployment engine is used;
                    // No Bank placement or custody mutation. An explicitly
                    // requested read-only backup was taken before applying.
                    library.SkipBankSidecarsThisTransition = true;
                    library.BankSidecarsOptional = true;
                    library.SelectedApplyModeForTransition = CampaignApplyMode.Conflict;
                    library.VerifiedMenuForNextActivation = verifiedMenu;
                    try { library.Activate(item.id, game.Text, true, versionKey, progress,replaceBroken); }
                    finally {
                        library.SkipBankSidecarsThisTransition = false;
                        library.BankSidecarsOptional = false;
                        library.SelectedApplyModeForTransition = null;
                    }
                    lastBankApplicationWarning=backupWarning;
                    lastBankApplicationCampaign=beforeApply.active;
                    return true;
                });
                string cleanupError = await CleanupPreviousVersionsAfterApply(item, versionKey, removePrevious);
                installedView.Reload(catalogue);
                status.Text = "모드·맵 충돌방지 방식 적용 완료 · " + item.name +
                    (cleanupError == null ? "" : " · 이전 버전 자동 삭제 실패");
                if (cleanupError != null)
                {
                    AddJob("모드·맵 충돌방지 적용 완료 · 이전 버전 자동 삭제 실패: " + cleanupError);
                    AppDialog.Info(this, "모드·맵 충돌방지 방식 적용은 완료했습니다.\n이전 보관 버전을 모두 정리하지 못했습니다.\n\n" + cleanupError,
                        "이전 버전 자동 삭제 실패");
                }
                if (hubReady) await PushLiveHubData();
                return true;
            }
            catch (Exception error)
            {
                applyError = error;
            }
            finally { SetBusy(false); }
            if(recoveryRetry){Error(applyError);return false;}
            return await OfferOriginalCcmRecovery(item, versionKey, applyError);
        }
        async Task<string> CleanupPreviousVersionsAfterApply(Campaign item, string versionKey, bool enabled)
        {
            if (!enabled) return null;
            try
            {
                await RunWork("이전 보관 버전 자동 삭제", progress => {
                    library.Remove(item.id, versionKey, RemovalKind.PreviousVersions);
                    return true;
                });
                return null;
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine("Previous-version auto cleanup failed: " + error);
                return error.Message;
            }
        }
        async Task<bool> ApplyInstalledVersionCore(Campaign item, string versionKey
            , bool recoveryRetry = false)
        {
            if (busy) return false;
            State approvedReplacement=null;
            if(library.HasPendingTransitionRecovery)
            {
                var pendingItem=library.FindVersion(item.id,versionKey)??item;
                var mode=applyModeStore.Resolve(item);
                bool managed=mode==CampaignApplyMode.Conflict||mode==CampaignApplyMode.ConflictBank;
                if(await HandlePendingTransitionRecovery(pendingItem.name+" · "+pendingItem.version+" 적용\n"+game.Text,false,
                    managed?(Action<State>)(state=>approvedReplacement=state):null))return false;
            }
            if (!File.Exists(Path.Combine(game.Text, "StarCraft II.exe"))) { ShowPage(settingsPage); status.Text = "게임 경로를 먼저 선택해 주세요."; return false; }
            string applyMode = applyModeStore.Resolve(item);
            if (applyMode == CampaignApplyMode.CcmFull)
                return await ApplyFullCcmVersion(item, versionKey);
            if (applyMode == CampaignApplyMode.Ccm)
                return await ApplyVanillaCcmVersion(item, versionKey);
            if (applyMode == CampaignApplyMode.Conflict)
                return await ApplyCollisionOnlyVersion(item, versionKey, recoveryRetry,approvedReplacement);
            // The mission preflight must precede the II&II selector, any Bank
            // ownership review and any game/Bank write. Loose maps can expose
            // only a mod lock; that is ambiguous, not proof of a safe menu.
            bool verifiedMenu=false;
            var beforeApply=library.Current();
            if(!String.IsNullOrWhiteSpace(beforeApply.active) &&
                (beforeApply.active!=item.id || beforeApply.versionKey!=versionKey))
            {
                try { CampaignMissionGuard.RefuseIfConfirmed(beforeApply); }
                catch(CampaignMissionGuard.ActiveMissionException mission)
                {
                    AppDialog.Info(this,mission.Message,"진행 중인 캠페인 전환 불가");
                    return false;
                }
                catch(CampaignMissionGuard.AmbiguousMissionException uncertain)
                {
                    verifiedMenu=AppDialog.Confirm(this,uncertain.Message,
                        "진행 중인 캠페인 전환 불가",
                        "캠페인 선택 화면 확인 · 계속","전환 취소");
                    if(!verifiedMenu)return false;
                    // A real map lock NEVER becomes an allowed transition.
                    try { CampaignMissionGuard.RefuseIfConfirmed(beforeApply,true); }
                    catch(CampaignMissionGuard.ActiveMissionException mission)
                    {
                        AppDialog.Info(this,mission.Message,"진행 중인 캠페인 전환 불가");
                        return false;
                    }
                }
            }
            // Inspect BEFORE any replacement or "already applied" success
            // message. An externally reset CCM directory must lead to a
            // verified user-approved repair, not a dead-end failure dialog.
            State replaceBroken=null;
            if (!library.IsVanillaCcmActive && !await ConfirmCcmApplication(item,versionKey,s=>replaceBroken=s,approvedReplacement)) return false;
            var selected = library.FindVersion(item.id, versionKey) ?? item;
            var applied = library.Current();
            bool isTwoAndTwo=selected.id=="two-and-two";
            TwoAndTwoApplyPreference iiState=null;
            string iiChosen=TwoAndTwoApplyMode.None;
            if(isTwoAndTwo)
            {
                iiState=TwoAndTwoApplyOptions.Load(root);
                // A change made in Settings cannot silently rewrite the Bank
                // layout of an already running II&II install.
                if(applied.active=="two-and-two" &&
                    iiState.appliedMode!=TwoAndTwoApplyMode.None &&
                    iiState.nextMode!=iiState.appliedMode &&
                    !(iiState.appliedMode==TwoAndTwoApplyMode.New &&
                      iiState.nextMode==TwoAndTwoApplyMode.Resume))
                {
                    AppDialog.Info(this,
                        "II&II 적용 방식 변경을 준비했습니다. 현재 적용 중인 II&II를 먼저 해제한 뒤 다시 적용하면 새 방식이 반영됩니다.\n"+
                        "기존 게임 파일과 뱅크는 변경하지 않았습니다.","II&II 적용 방식 변경 대기");
                    return false;
                }
            }
            if (replaceBroken==null && !library.IsVanillaCcmActive && applied.active==item.id &&
                applied.applyMode==CampaignApplyMode.ConflictBank &&
                !BankPlacement.HasPending(root) && applied.versionKey==selected.versionKey &&
                String.Equals(applied.gameRoot,game.Text,StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "이미 적용된 버전입니다 · " + selected.name;
                NotifyPendingBankPlayRisk();
                return true;
            }
            if(isTwoAndTwo)
            {
                // Reuse the player's choice only within an automatic retry of
                // the SAME apply. Never repeat both dialogs or choose a new
                // history mode on their behalf. Different Bank content still
                // triggers a fresh explicit conflict confirmation.
                if(bankApplyRecoveryRetrying &&
                    !String.IsNullOrWhiteSpace(bankApplyRetryTwoAndTwoChoice))
                    iiChosen=bankApplyRetryTwoAndTwoChoice;
                else using(var backup=new TwoAndTwoBackupChoiceDialog())
                {
                    if(backup.ShowDialog(this)!=DialogResult.OK)return false;
                    if(!backup.UseBankBackup)
                        iiChosen=TwoAndTwoApplyMode.NoBulkBankMove;
                    else using(var history=new TwoAndTwoApplicationDialog(true))
                    {
                        if(history.ShowDialog(this)!=DialogResult.OK)return false;
                        iiChosen=history.SelectedMode;
                        if(iiChosen==TwoAndTwoApplyMode.Resume &&
                            !VerifyTwoAndTwoResumeBank())return false;
                    }
                }
                bankApplyRetryTwoAndTwoChoice=iiChosen;
            }
            // Confirmation is a saved user preference, not a substitute for
            // the separate game-process and Bank guards.
            if(replaceBroken==null && !isTwoAndTwo && applyConfirmation.Checked)
                using (var confirmation = new ApplyConfirmation(selected, game.Text))
                {
                    if (confirmation.ShowDialog(this) != DialogResult.OK) return false;
                    if (confirmation.DoNotAskAgain) applyConfirmation.Checked = false;
                }
            bool cancelled=false;
            var bankPlan=replaceBroken!=null&&!isTwoAndTwo?null:PrepareBankSwitch(selected.id,out cancelled,
                isTwoAndTwo && iiChosen==TwoAndTwoApplyMode.New,
                isTwoAndTwo && iiChosen==TwoAndTwoApplyMode.NoBulkBankMove,
                verifiedMenu);
            if(cancelled)return false;
            bool managedTwoAndTwo=isTwoAndTwo&&TwoAndTwoApplyMode.IsManaged(iiChosen);
            // Do not treat an unavailable mandatory preflight as a successful
            // optional snapshot. In particular, a verified stash alone is not
            // a playable resume state.
            if(managedTwoAndTwo&&bankPlan==null)
            {
                string reason=TwoAndTwoApplyOptions.ManagedBankFailure(bankPlan,false,bankPreflightWarning);
                status.Text="투투 관리형 적용 보류 · 기존 진행 기록 보호";
                AppDialog.Info(this,reason+"\n\n캠페인을 적용하지 않았습니다. 게임을 정상 종료하고 뱅크 관리에서 복원 상태를 확인한 뒤 다시 시도하세요.",
                    "투투 필수 뱅크 복원 확인");
                return false;
            }
            // An explicit "without Bank backup" choice must not be overridden
            // by the global automatic/one-shot Bank backup preference.
            bool explicitNoBankBackup =
                (isTwoAndTwo && iiChosen==TwoAndTwoApplyMode.NoBulkBankMove) ||
                (!isTwoAndTwo && applied.active=="two-and-two" &&
                 TwoAndTwoApplyOptions.WasAppliedWithoutBulkMoves(
                     TwoAndTwoApplyOptions.Load(root)));
            string target = game.Text;
            bool removePrevious = autoRemovePreviousVersions.Checked;
            Exception applyError = null;
            SetBusy(true);
            try
            {
                library.VerifiedMenuForNextActivation=verifiedMenu;
                activity.ObserveTime(null, null, (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
                await RunWork("캠페인 백업·적용", progress => {
                    BankSwitchJournal moved=null;
                    string bankWarning=bankPreflightWarning;
                    try {
                        string moveWarning;
                        bool fullCheckpointTaken;
                        if(isTwoAndTwo)TwoAndTwoApplyOptions.RequireCurrent(root,iiState);
                        moved=TryOptionalBankMovement(bankPlan,selected.id,target,
                            isTwoAndTwo,progress,out moveWarning,out fullCheckpointTaken,!explicitNoBankBackup);
                        if(moveWarning!=null)bankWarning=moveWarning;
                        // Same-campaign version reapplication has no placement
                        // plan, but the explicit full backup choice still applies.
                        if(managedTwoAndTwo)
                        {
                            string mandatory=TwoAndTwoApplyOptions.ManagedBankFailure(bankPlan,moved!=null,bankWarning);
                            if(mandatory!=null)
                                throw new IOException("모드 적용 전 필수 뱅크 복구가 필요합니다. "+mandatory);
                        }
                        if(moved==null && bankWarning!=null)
                        {
                            string required=BankHandoffSafety.RequiredRestorationError(
                                root,BankDocuments(),bankPlan,selected.id,
                                isTwoAndTwo && TwoAndTwoApplyMode.IsManaged(iiChosen),
                                bankWarning);
                            if(required!=null)bankWarning=required;
                        }
                        library.BackupThisTransition=explicitNoBankBackup||fullCheckpointTaken?(bool?)false:moved==null?
                            (bankWarning!=null?(bool?)false:(bool?)true):false;
                        library.SkipBankSidecarsThisTransition=explicitNoBankBackup;
                        library.BankSidecarsPaused=bankWarning!=null ||
                            BankPlacement.HasPending(root) && moved==null;
                        library.BankPauseReason=bankWarning;
                        library.BankSidecarsOptional=true;
                        library.SelectedApplyModeForTransition=CampaignApplyMode.ConflictBank;
                        try {library.Activate(item.id,target,true,versionKey,progress,replaceBroken);}
                        finally {
                            library.BankSidecarsOptional=false;
                            library.BankSidecarsPaused=false;
                            library.BankPauseReason=null;
                            library.SkipBankSidecarsThisTransition=false;
                            library.SelectedApplyModeForTransition=null;
                        }
                        if(library.LastBankWarning!=null)bankWarning=library.LastBankWarning;
                        if(moved!=null)
                            try {BankPlacement.CompleteDeployment(root,BankDocuments(),
                                moved,library.Current().active);}
                            catch(Exception bankError){bankWarning=bankError.Message;}
                        lastBankApplicationWarning=bankWarning;
                        lastBankApplicationCampaign=library.Current().active;
                        return true;
                    }
                    catch {
                        if(moved!=null && library.Current().active==moved.fromCampaign)
                            BankPlacement.Rollback(root,BankDocuments());
                        throw;
                    }
                });
                if(isTwoAndTwo)
                {
                    try
                    {
                        // Write only after the game transition and Bank
                        // transaction commit both succeeded.
                        var saved=TwoAndTwoApplyOptions.Applied(iiState,iiChosen,false);
                        TwoAndTwoApplyOptions.Save(root,saved);
                    }
                    catch(Exception prefError)
                    {
                        AddJob("II&II 적용 완료 · 적용 방식 기록 저장 실패: "+
                            prefError.Message);
                        AppDialog.Info(this,
                            "II&II 적용은 완료됐지만 선택한 방식의 설정을 저장하지 못했습니다. "+
                            "다음 적용 때 다시 선택할 수 있습니다.\n"+prefError.Message,
                            "II&II 설정 저장 확인");
                    }
                }
                string cleanupError = await CleanupPreviousVersionsAfterApply(item, versionKey, removePrevious);
                installedView.Reload(catalogue);
                status.Text = "캠페인 적용 완료 · " + item.name +
                    (library.LastBankSnapshot == null ? "" : " · 뱅크 별도 백업 완료") +
                    (bankPlan != null && bankPlan.unavailableCount > 0 ?
                        " · 외부 보관된 뱅크 "+bankPlan.unavailableCount+
                        "개는 이동하지 않았습니다(원본 보관 기록 유지)" : "") +
                    (cleanupError == null ? "" : " · 이전 버전 자동 삭제 실패")+
                    (lastBankApplicationWarning==null ? "" :
                        " · 뱅크 연결·백업만 보류(모드 적용 정상)") +
                    (explicitNoBankBackup ? " · 요청대로 Bank 백업 없이 적용" : "");
                if(lastBankApplicationWarning!=null)
                    AddJob("모드 적용 완료 · 뱅크 작업만 보류: "+
                        lastBankApplicationWarning);
                if(hubReady)await PushLiveHubData();
                NotifyPendingBankPlayRisk();
                if (cleanupError != null)
                {
                    AddJob("캠페인 적용 완료 · 이전 버전 자동 삭제 실패: " + cleanupError);
                    AppDialog.Info(this, "캠페인 적용은 완료했습니다.\n이전 보관 버전을 모두 정리하지 못했습니다.\n\n" + cleanupError,
                        "이전 버전 자동 삭제 실패");
                }
                // Missing optional publisher notes are not an install or Bank
                // error. Do not show a warning-looking modal after success.
                // The LotV entry point is non-blocking launch guidance.
                if(selected.id=="two-and-two")
                {
                    status.Text += " · 시작 위치: 공허의 유산(LotV)";
                    AddJob("II&II 적용 완료 · 공허의 유산(LotV) 캠페인에서 시작하세요.");
                }
                return true;
            }
            catch (Exception error)
            {
                if(HandleMandatoryBankApplyFailure(error,item,versionKey))
                    return false;
                applyError = error;
            }
            finally {
                library.VerifiedMenuForNextActivation=false;
                SetBusy(false);
                if(!bankApplyRecoveryRetrying)
                    bankApplyRetryTwoAndTwoChoice=null;
            }
            if(recoveryRetry){Error(applyError);return false;}
            return await OfferOriginalCcmRecovery(item, versionKey, applyError);
        }
        bool HandleMandatoryBankApplyFailure(Exception error,Campaign item,
            string versionKey
            )
        {
            if(error==null || !(error is IOException) ||
               !error.Message.StartsWith("모드 적용 전 필수 뱅크 복구",StringComparison.Ordinal))
                return false;
            // Never reinterpret a failed required restoration as permission
            // to skip a Bank, and never deploy files on partial state.
            AddJob("Bank 안전 적용 자동 검사 보류 · "+error.Message);
            Console.Error.WriteLine("BANK HANDOFF SAFETY HOLD: "+error);
            status.Text="진행 기록 보호 중 · 안전 복원 확인 후 적용합니다";
            if(IsDisposed)return true;
            if(bankApplyRecoveryRetrying)
            {
                bool openTools=AppDialog.Confirm(this,
                    "앱이 자동으로 다시 검사했지만 Bank 복원을 완료하지 못했습니다. "+
                    "캠페인과 저장 기록은 그대로 보호했습니다.\n\n"+
                    "[복구 도구 열기]로 바로 이동해 복구할 수 있습니다. "+
                    "실제 진행 값이 다른 Bank는 사용자 동의 없이 덮어쓰지 않습니다.",
                    "Bank 안전 복구 확인","복구 도구 열기","현재 상태 유지");
                if(openTools && !IsDisposed)ShowPage(settingsPage);
                return true;
            }
            // A failed safe Bank handoff is rechecked automatically ONCE.
            // Defer until ApplyInstalledVersion clears busy in its finally.
            // A genuinely different-progress collision still needs fresh
            // explicit consent from PrepareBankSwitch on this new attempt.
            bankApplyRecoveryRetrying=true;
            try
            {
                BeginInvoke(new Action(async delegate {
                    try {
                        if(!IsDisposed) {
                                await ApplyInstalledVersion(item,versionKey);
                        }
                    }
                    finally {
                        bankApplyRecoveryRetrying=false;
                        bankApplyRetryTwoAndTwoChoice=null;
                    }
                }));
                AddJob("Bank 안전 복구 자동 재검사 1회 진행 · 재시도 버튼 없이 검증");
            }
            catch
            {
                bankApplyRecoveryRetrying=false;
                throw;
            }
            return true;
        }
        string BankDocuments()
        {
            return library.CcmSaveDocuments;
        }
        // Bank work is an optional companion to the primary game deployment.
        // If a preflight, ZIP backup or move fails, attempt a safe rollback.
        // Even if rollback is incomplete, keep the pending Bank journal intact,
        // quarantine ALL further Bank work and apply only the game files.
        BankSwitchJournal TryOptionalBankMovement(BankSwitchPreview plan,
            string toCampaign,string target,bool twoAndTwoBackup,
            Action<WorkProgress> progress,out string warning,out bool fullCheckpointTaken,bool forceBankBackup=false)
        {
            warning=null;fullCheckpointTaken=false;
            if(BankPlaySafety.HasUnresolvedMove(root))
            {
                warning="중단된 뱅크 이동 기록이 있어 뱅크 작업을 격리했습니다. "+
                    "게임 모드 파일만 적용합니다. 설정에서 뱅크 이동 복구를 확인하세요.";
                return null;
            }
            if(plan==null)return null;
            string docs=BankDocuments();
            try
            {
                var current=library.Current();
                bool fullChoice=BankTransitionBackup.Resolve(root,current.active,
                    current.applyMode)==BankTransitionBackup.Full;
                if(plan.HasChanges)
                {
                    if(!fullChoice&&current.applyMode!=CampaignApplyMode.CcmFull&&
                        (forceBankBackup||BankTransitionBackup.Resolve(root,current.active,current.applyMode)!=null) &&
                        !String.IsNullOrWhiteSpace(current.active))
                        BankSafety.Take(root,docs,target,library.Current().active,
                            toCampaign,progress
                            ,new[]{library.Current().active});
                    var moved=BankPlacement.Begin(root,docs,target,plan);
                if(moved!=null)BankPlacement.Commit(root,docs,moved
                    ,true);
                    return moved;
                }
                // II&II's managed mode retains its separate full-account ZIP.
                if(twoAndTwoBackup||fullChoice)
                    fullCheckpointTaken=BankPlacement.BackupAll(root,docs,target).Count>0;
                return null;
            }
            catch(Exception bankError)
            {
                if(BankPlacement.HasPending(root))
                {
                    try {BankPlacement.Rollback(root,docs);}
                    catch(Exception rollbackError)
                    {
                        // The copy and the recovery journal MUST stay on disk.
                        // Do not block an otherwise safe CCM game-file switch.
                        warning="뱅크 이동·원상복구 미완료(원본 및 복구 기록 보존): "+
                            rollbackError.Message+
                            " · 뱅크는 더 이상 건드리지 않고 모드만 적용합니다.";
                        return null;
                    }
                }
                if(bankError is OperationCanceledException ||
                    bankError is OutOfMemoryException)throw;
                warning=bankError.Message;
                return null;
            }
        }
        string BackupConfiguredOutgoing(State before,string to,string toMode,string target,
            Action<WorkProgress> progress)
        {
            try {
                if(before!=null)
                    BankTransitionBackup.TakeConfigured(root,BankDocuments(),target,
                        before.active,to,before.applyMode,toMode,progress);
                return null;
            }
            catch(Exception error) {
                if(error is OperationCanceledException||error is OutOfMemoryException)throw;
                return "모드 전환 전 뱅크 백업 보류 · "+error.Message;
            }
        }
        bool RequiresApplyModeChange(Campaign item)
        {
            if (!CampaignApplyMode.ForCcm(item)) return false;
            var applied = library.Current();
            bool raw = library.IsVanillaCcmApplied(item);
            if (!raw && (applied.active != item.id || applied.versionKey != item.versionKey))
                return false;
            string actual = raw ? library.VanillaApplyMode(item) : applied.applyMode;
            return actual != applyModeStore.Resolve(item);
        }
        async void ConfigureApplyMode(Campaign item)
        {
            if(item!=null&&item.id=="two-and-two"){ConfigureTwoAndTwoBankMode();return;}
            if (busy || distributionView.DownloadInProgress) return;
            // Do not offer CCM switching for the independent dedicated
            // installer, external launch links, or archive resources.
            if (item != null && !CampaignApplyMode.ForCcm(item)) return;
            if (item != null && applyModeStore.IsSlotLocked(item.slot))
            {
                status.Text = !applyModeStore.IsCustomMode ?
                    "전체 CCM 방식이 적용 중이므로 캠페인별 변경이 잠겨 있습니다. 설정에서 전체 적용 방식을 먼저 변경하세요." :
                    "이 계열은 CCM 방식으로 잠겨 있습니다. 환경 설정 → 캠페인별 커스텀 변경에서 변경하세요.";
                if(AppDialog.Confirm(this,status.Text+"\n\n환경 설정에서 계열 적용 방식을 변경할 수 있습니다.",
                    "계열 적용 방식 설정 필요","환경 설정 열기","취소"))ShowPage(settingsPage);
                return;
            }
            try
            {
                bool campaignSpecific = item != null;
                string current = campaignSpecific
                    ? applyModeStore.IsOverride(item.id) ? applyModeStore.Resolve(item) : null
                    : applyModeStore.Global;
                string inheritedMode=campaignSpecific
                    ? applyModeStore.ResolveSlot(item.slot) : applyModeStore.Global;
                bool inheritedFromFamily=campaignSpecific&&applyModeStore.IsCustomMode&&applyModeStore.IsSlotOverride(item.slot);
                using (var dialog = new CampaignApplyModeDialog(
                    campaignSpecific ? item.name + " · 적용 방식 변경" : "전체 모드 적용 방식 변경",
                    current, campaignSpecific, inheritedMode, !campaignSpecific,inheritedFromFamily))
                {
                    if (await ShowApplyModeInsideHangar(dialog) != DialogResult.OK) return;
                    if (!campaignSpecific && dialog.SelectedMode==CampaignApplyMode.CcmFull &&
                        applyModeStore.Global!=CampaignApplyMode.CcmFull &&
                        !AppDialog.Confirm(this,
                            "기존에 캠페인별로 지정한 적용 방식과 자날·군심·공유·노바의 커스텀 설정이 모두 CCM 방식으로 바뀝니다.\n\n"+
                            "전체 CCM 방식을 적용 중일 때는 개별 모드 적용 방식을 변경할 수 없습니다.\n\n"+
                            "현재 게임 파일과 Bank는 수정하지 않습니다. 다음 캠페인 적용부터 사용됩니다.",
                            "전체 캠페인을 CCM 방식으로 변경", "적용", "취소"))return;
                    if (campaignSpecific)
                    {
                        if(!applyModeStore.IsCustomMode&&dialog.SelectedMode!=null&&
                            dialog.SelectedMode!=applyModeStore.Global&&
                            !AppDialog.Confirm(this,
                                "선택한 캠페인만 적용 방식을 변경하도록 개별 설정으로 전환합니다.\n\n"+
                                "다른 캠페인은 현재 전체 적용 방식을 유지합니다. 기존에 사용하지 않던 개별 설정은 보존하며 이번에 자동으로 적용하지 않습니다.\n\n"+
                                "게임 파일과 Bank는 변경하지 않습니다. 다음 적용부터 사용합니다.",
                                "이 캠페인 적용 방식 변경","이 캠페인만 변경","취소"))return;
                        applyModeStore.SetCampaignFromMenu(item, dialog.SelectedMode);
                    }
                    else
                        applyModeStore.SetGlobal(dialog.SelectedMode);
                    if(refreshApplyModeScope!=null)refreshApplyModeScope();
                }
                applyModeCurrentLabel.Text = "현재 전체 적용 방식: " +
                    CampaignApplyMode.Name(applyModeStore.Global) +
                    (applyModeStore.Global==CampaignApplyMode.CcmFull?
                        " · 개별 변경이 잠겨 있습니다.":
                        " · 캠페인별 커스텀 설정이 우선 적용됩니다.");
                string resolved = campaignSpecific ? applyModeStore.Resolve(item) : applyModeStore.Global;
                status.Text = (campaignSpecific ? item.name + " · " : "전체 캠페인 · ") +
                    CampaignApplyMode.Name(resolved) +
                    " 저장 완료 · 다음 적용부터 사용합니다. 현재 실행 중인 모드는 바꾸지 않습니다.";
                installedView.Reload(catalogue);
                if (hubReady) await PushLiveHubData();
            }
            catch (Exception error) { Error(error); }
        }
        async void ConfigureCampaignSlotMode(string slot, string label)
        {
            if (busy || distributionView.DownloadInProgress || applyModeDialogOpen) return;
            if (!applyModeStore.IsCustomMode)
            {
                status.Text="모든 캠페인 변경 모드가 선택되어 있습니다. 먼저 캠페인별 커스텀 변경으로 전환하세요.";
                return;
            }
            try
            {
                string selected = applyModeStore.IsSlotOverride(slot)
                    ? applyModeStore.ResolveSlot(slot) : applyModeStore.Global;
                using (var dialog = new CampaignFamilyApplyModeDialog(
                    label + " · 커스텀 적용 방식", selected))
                {
                    if (await ShowApplyModeInsideHangar(dialog) != DialogResult.OK) return;
                    applyModeStore.SetSlotMode(slot, dialog.SelectedMode);
                }
                applyModeCurrentLabel.Text = "캠페인별 커스텀 적용 방식 저장 완료 · 이 계열의 설정은 여기에서 변경할 수 있습니다.";
                status.Text = label + " · " + CampaignApplyMode.Name(applyModeStore.ResolveSlot(slot)) +
                    (applyModeStore.IsSlotLocked(slot) ? " · 완전 CCM 계열 고정" : " · 계열별 적용 설정") +
                    " 저장 완료 · 다음 적용부터 사용합니다.";
                installedView.Reload(catalogue);
                if (hubReady) await PushLiveHubData();
            }
            catch (Exception error) { Error(error); }
        }
        void ConfigureTwoAndTwoBankMode()
        {
            if(busy)return;
            try
            {
                var state=TwoAndTwoApplyOptions.Load(root);
                string selected=TwoAndTwoApplyMode.None;
                using(var backup=new TwoAndTwoBackupChoiceDialog())
                {
                    if(backup.ShowDialog(this)!=DialogResult.OK)return;
                    if(!backup.UseBankBackup) selected=TwoAndTwoApplyMode.NoBulkBankMove;
                    else using(var history=new TwoAndTwoApplicationDialog(true))
                    {
                        if(history.ShowDialog(this)!=DialogResult.OK)return;
                        selected=history.SelectedMode;
                        if(selected==TwoAndTwoApplyMode.Resume &&
                           !VerifyTwoAndTwoResumeBank())return;
                    }
                    var changed=TwoAndTwoApplyOptions.Choose(state,selected);
                    TwoAndTwoApplyOptions.Save(root,changed);
                    if(library.Current().active=="two-and-two")
                        AppDialog.Info(this,
                            "적용 방식이 저장됐습니다. 현재 II&II는 그대로 유지됩니다.\n"+
                            "II&II를 먼저 해제한 뒤 다시 적용하면 새 방식으로 전환합니다.",
                            "II&II 적용 방식 저장");
                    else
                        status.Text="II&II 적용 방식 저장 완료 · 다음 II&II 적용 때 선택한 방법을 사용합니다.";
                }
            }
            catch(Exception error){Error(error);}
        }
        bool VerifyTwoAndTwoResumeBank()
        {
            string docs=BankDocuments();
            try
            {
                if(TwoAndTwoApplyOptions.HasVerifiedResumeBank(root,docs))return true;
                AppDialog.Info(this,
                    "이전 투투 플레이 기록을 확인할 수 없습니다.\n\n"+
                    "‘이전 플레이 기록 있음’은 사용자 선택일 뿐, 실제 저장 기록이 있다는 증거가 아닙니다. "+
                    "투투 소유로 연결된 현재 뱅크 또는 SHA 검증된 보관본을 확인하지 못했습니다.\n\n"+
                    "설정 → 뱅크 관리에서 연결·보관 상태를 확인하고 다시 적용하세요. "+
                    "새로 시작하려는 경우에만 처음 플레이를 선택하세요. 저장 파일은 변경하지 않았습니다.",
                    "투투 이전 기록 확인 필요");
                return false;
            }
            catch(Exception error)
            {
                AppDialog.Info(this,"뱅크 기록을 읽는 중 검증을 완료하지 못했습니다.\n"+
                    error.Message+"\n기존 뱅크는 변경하지 않았습니다.",
                    "투투 이전 기록 확인 실패");
                return false;
            }
        }
        BankSwitchPreview PrepareBankSwitch(string toCampaign,out bool cancelled,
            bool freshTwoAndTwo=false,bool noBulkForTwoAndTwo=false,
            bool verifiedMenu=false)
        {
            cancelled = true;
            bankPreflightWarning=null;
            string from = library.Current().active;
            // Confirmed in-progress mission is a real application blocker,
            // before any ownership metadata or Bank file is touched. An SC2
            // process parked at the menu is NOT itself mission evidence.
            try { CampaignMissionGuard.RefuseIfConfirmed(library.Current(),verifiedMenu); }
            catch(CampaignMissionGuard.ActiveMissionException activeMission)
            {
                AppDialog.Info(this,activeMission.Message,"진행 중인 캠페인 전환 불가");
                return null;
            }
            catch(CampaignMissionGuard.AmbiguousMissionException uncertain)
            {
                AppDialog.Info(this,uncertain.Message,"진행 중인 캠페인 전환 불가");
                return null;
            }
            if(BankPlacement.HasPending(root))
            {
                // A failed old deployment is a repairable state, not an
                // excuse to apply another CCM without restoring its Bank.
                try
                {
                    string outcome=BankQuarantineRecovery.Recover(root,BankDocuments(),
                        Path.Combine(root,"transaction"),from);
                    if(outcome=="rolledback"||outcome=="finalized")
                    {
                        lastBankApplicationWarning=null;
                        lastBankApplicationCampaign=null;
                        AddJob("미완료 뱅크 전환 자동 복구 완료 ("+outcome+
                            ") · 실제 파일 해시 확인 후 정상 전환 재시도");
                    }
                }
                catch(Exception error)
                {
                    bankPreflightWarning="뱅크 자동 복구 보류 · 원본 유지: "+error.Message;
                    cancelled=false;return null;
                }
                if(BankPlacement.HasPending(root)) {
                    bankPreflightWarning="뱅크 복구 대기 · 뱅크 이동 없이 캠페인 파일만 적용합니다.";
                    cancelled=false;return null;
                }
            }
            // No-bulk mode is explicitly the old CCM behavior: tracking and
            // separately configured snapshots remain, but NO mass Bank move.
            // Last-applied mode (not a pending settings choice) controls exit.
            if((from=="two-and-two" || toCampaign=="two-and-two") &&
                TwoAndTwoApplyOptions.SkipBulkOnTransition(from,toCampaign,
                    TwoAndTwoApplyOptions.Load(root),noBulkForTwoAndTwo))
            {
                cancelled=false;
                return null;
            }
            if(String.Equals(from,toCampaign,StringComparison.Ordinal) &&
                !library.IsVanillaCcmActive &&
                library.Current().applyMode==CampaignApplyMode.ConflictBank) {
                cancelled=false; return null;
            }
            // NEVER force the manual Bank-owner dialog during a campaign
            // transition. Already linked files are moved/restored by the
            // verified BankPlacement journal. Unknown files remain untouched.
            // The user may explicitly open Settings > 미연결 뱅크 수동 관리;
            // repeated switch-time classification incorrectly conflated
            // II&II history with unrelated outgoing CCM ownership.
            BankSwitchPreview preview;
            try {preview=BankPlacement.Preview(root,BankDocuments(),game.Text,from,toCampaign,freshTwoAndTwo);}
            catch(BankRestoreConflictException collision)
            {
                bankPreflightWarning="진행이 다른 뱅크 충돌 · 두 원본 유지 · 뱅크 이동 없이 적용: "+collision.Message;
                cancelled=false;return null;
            }
            catch(Exception error) {
                bankPreflightWarning="뱅크 사전 점검 보류: "+error.Message;
                cancelled=false;
                return null;
            }
            if(!preview.HasChanges && toCampaign!="two-and-two")
            { cancelled=false;return preview; }
            string message=
                "게임·실행 전환기가 완전히 종료된 경우에만 뱅크를 이동합니다.\n"+
                "적용 전에 찾은 모든 계정·지역의 Banks 폴더를 통째로 ZIP 백업하고 SHA-256을 검사합니다. "+
                "백업이 실패하면 어느 뱅크도 이동하지 않습니다.\n\n"+
                "별도 보관: "+preview.moveCount+"개 / 원위치 복원: "+preview.restoreCount+
                "개 / 원작 스타2 캠페인 진행 보호: "+preview.blizzardProtectedCount+"개\n"+
                (toCampaign=="two-and-two" ?
                    "캠페인·아케이드 등 미등록 뱅크도 전체 백업 후 보관: "+
                    preview.unknownCount+"개\n" :
                    "소속 미확인(자동 이동 안 함): "+preview.unknownCount+"개\n")+
                "이동 후 예상 현재 Banks: "+preview.remainingAfter+"개\n\n"+
                String.Join("\n",preview.examples.Take(9))+
                (preview.examples.Length>9?"\n그 외 "+(preview.examples.Length-9)+"개":"")+
                (preview.remainingAfter>50?
                    "\n\n파일이 50개를 초과합니다. 개수만으로 저장 실패를 확정할 수 없으며, 실제 저장 실패가 확인되면 뱅크 정리 여부를 검토하세요.":"")+
                "\n\n기존 파일과 이름이 충돌하면 덮어쓰지 않고 전환을 취소합니다. "+
                "이동 기록으로 실패 시 원래 위치를 복원합니다. "+
                "기본 스타2·소속 미확인 파일은 원래 위치에 남습니다.";
            if(toCampaign=="two-and-two")
                message="II&II 적용 후 공허의 유산(LotV) 캠페인에서 시작하세요. "+
                    "패치노트는 원본 배포 안내에서 확인하세요.\n\n"+message;
            // Ordinary SHA-/logical-equivalent Bank duplicates are resolved
            // by the verified journal without unnecessary confirmation.
            // An actually different progress Bank still triggers the explicit
            // BankRestoreConflictException consent dialog above.
            if(preview.HasChanges)
            {
                try { ExternalCampaigns.RequireAllBankGameProcessesClosed(); }
                catch(Exception error) {
                    bankPreflightWarning="게임 실행 중 뱅크 이동만 생략: "+error.Message;
                    cancelled=false;return null;
                }
                // The detailed bulk plan is mandatory for managed II&II,
                // even when ordinary optional confirmations are disabled.
                // Existing no-bulk paths return before reaching this point.
                if(toCampaign=="two-and-two" &&
                    !AppDialog.Confirm(this,TwoAndTwoApplyOptions.ManagedBankPlanMessage(preview),
                        "투투 뱅크 보관·복원 확인","백업 후 보관·복원","취소"))
                    return null;
            }
            cancelled=false;
            return preview;
        }
        void OfferOutgoingBankOwnerReview(string from)
        {
            var ids=CcmBankScope.InstalledCcmIds(library);
            if(!ids.Contains(from,StringComparer.Ordinal))return;
            var candidates=UnlinkedBanks.AutoLinkCandidates(root,BankDocuments(),from)
                .Where(bank=>String.IsNullOrWhiteSpace(bank.campaignId))
                .OrderBy(bank=>bank.relative,StringComparer.OrdinalIgnoreCase)
                .ToList();
            if(candidates.Count==0)return;
            if(candidates.Count>24)
            {
                AddJob("기존 캠페인 뱅크 후보 "+candidates.Count+
                    "개 발견 · 다수 파일의 소유권을 일괄 확정하지 않습니다. "+
                    "설정에서 개별 연결을 검토하세요.");
                return;
            }
            string[] approved;
            using(var review=new OutgoingBankOwnerDialog(from,candidates))
            {
                if(review.ShowDialog(this)!=DialogResult.OK)return;
                approved=review.SelectedBanks;
            }
            if(approved.Length==0)return;
            UnlinkedBanks.Connect(root,BankDocuments(),
                approved,from,ids);
            AddJob("기존 뱅크 "+approved.Length+
                "개 소유권 연결 완료 · 원본 파일은 아직 이동하지 않았습니다.");
        }
        internal static bool HasUsableStarCraftIIPath(string selectedGame, out Exception failure)
        {
            return Storage.HasGameExecutable(selectedGame, out failure);
        }
        internal async Task PromptForMissingGamePathOnStartup()
        {
            if (IsDisposed || Disposing) return;
            Exception failure;
            bool ready = HasUsableStarCraftIIPath(game.Text, out failure);
            if (ready) return; // Never interrupt a user with a valid path.
            if (failure != null && (Storage.IsAccessFailure(failure) ||
                AppUpdate.SecurityBlockMessage(failure) != null))
                ShowGamePathFailure(game.Text, failure);
            if (IsDisposed || Disposing) return;
            // An existing usable path returned above without touching discovery.
            // A discovered path is only a picker suggestion until the user confirms.
            string[] candidates;
                candidates=Storage.DiscoverGameLocations();
            string suggested = candidates.Length == 1 ? candidates[0] : null;
            string discovery = suggested == null
                ? (candidates.Length > 1 ? "\n\n여러 설치 후보가 있습니다. 사용할 게임 설치 위치를 직접 선택해 주세요." : "")
                : "\n\n설치 후보를 찾았습니다: " + suggested +
                    "\n선택창에서 실행 파일을 확인한 뒤 지정해 주세요.";
            if (!AppDialog.Confirm(this,
                "스2 경로 설정해주세요.\n\n스타크래프트 II 설치 경로가 확인되지 않습니다. " +
                "게임 설치 폴더의 StarCraft II.exe를 선택해 주세요." + discovery + "\n\n" +
                "기존 캠페인 보관소, ZIP 다운로드, Bank 및 모드 파일은 변경하지 않습니다.\n" +
                "지금 지정하지 않아도 목록을 볼 수 있지만 설치·적용에 앞서 게임 경로가 필요합니다.",
                "스타크래프트 II 경로 설정", "게임 경로 선택", "나중에")) return;
                await PickGame(suggested);
        }
        async Task PickGame(string suggested = null)
        {
            if (busy || distributionView.DownloadInProgress) return;
            try
            {
                using (var file = new OpenFileDialog { Filter = "StarCraft II.exe|StarCraft II.exe", Title = "게임 실행 파일 선택" })
                {
                    Exception error;
                    string initial = HasUsableStarCraftIIPath(game.Text, out error) ? game.Text : suggested;
                    if (String.IsNullOrWhiteSpace(initial) && !isolated)
                    {
                        var candidates = Storage.DiscoverGameLocations();
                        if (candidates.Length == 1) initial = candidates[0];
                    }
                    if (!String.IsNullOrWhiteSpace(initial))
                    {
                        file.InitialDirectory = initial;
                        file.FileName = "StarCraft II.exe";
                    }
                    if (file.ShowDialog(this) == DialogResult.OK) await SelectGamePath(Path.GetDirectoryName(file.FileName));
                }
            }
            catch (Exception error) { ShowGamePathFailure(game.Text, error); }
        }
        void ShowGamePathFailure(string selectedGame, Exception error)
        {
            string securityBlock = AppUpdate.SecurityBlockMessage(error);
            bool denied = Storage.IsAccessFailure(error);
            string message = securityBlock != null ?
                "보안 프로그램이 게임 실행 파일에 대한 접근을 차단했습니다.\n" +
                "Windows 보안 또는 사용 중인 백신의 보호 기록에서 탐지명과 파일명을 확인해 주세요.\n" +
                "원인이 확인되기 전에는 실시간 감시를 끄거나 검사 예외를 만들지 마세요.\n" +
                "Battle.net의 검사 및 복구로 공식 파일을 확인하고, 차단 내역을 기록하세요.\n\n" +
                "게임 경로: " + selectedGame + "\n오류: " + error.Message +
                "\n기존 경로·캠페인·ZIP 파일은 변경하지 않았습니다." : denied
                ? "게임 경로: " + selectedGame + "\n오류: " + error.Message + "\n\n" +
                    Storage.AccessDeniedGuidance(root, downloadsRoot)
                : Storage.GamePathFailureGuidance(selectedGame, root, downloadsRoot, error);
            status.Text = denied ? "게임 경로 지정 실패 · 폴더 접근 거부" : "게임 경로 지정 실패 · " + error.Message;
            Console.Error.WriteLine("Game path selection failed: " + error);
            if (!IsDisposed)
                AppDialog.Info(this, message, securityBlock != null ? "게임 경로 지정 실패 · 보안 프로그램 차단" :
                    denied ? "게임 경로 지정 실패 · 관리자 권한 확인" : "게임 경로 지정 실패");
        }
        async Task SelectGamePath(string selectedGame)
        {
            if (busy || distributionView.DownloadInProgress) return;
            string destination = null, selectedDownloads = null;
            try
            {
                // Game selection used to move the entire library to a sibling
                // of StarCraft II and create Downloads inside its game folder.
                // Both are commonly protected under Program Files, and moving
                // a live library can fail due to file locks or antivirus scans.
                destination = root;
                selectedDownloads = downloadsRoot;
                if (!AppDialog.Confirm(this, "게임 폴더: " + selectedGame + "\n보관소(그대로 유지): " + destination +
                    "\n다운로드(그대로 유지): " + selectedDownloads +
                    "\n\n게임 경로만 등록합니다. 보관소를 이동하거나 게임 폴더에 다운로드 폴더를 생성하지 않습니다." +
                    "\n원한다면 설정의 '보관소 경로 변경' 또는 '다운로드 경로 변경'을 따로 사용하세요." +
                    "\n프로그램 파일 설치 경로에 맵을 적용할 때는 Windows 권한 승인이 필요할 수 있습니다.",
                    "게임 경로·보관소 설정", "설정 적용")) return;
                SetBusy(true);
                if (refreshing != null) await refreshing;
                await RunWork("게임 실행 경로 설정", progress => {
                    Storage.ConnectGameOnly(root, selectedGame, preferenceFile, downloadPreferenceFile, downloadsRoot);
                    return true;
                });
                game.Text = Storage.ResolveGame(preferenceFile, null);
                storagePath.Text = Storage.Resolve(preferenceFile);
                downloadPath.Text = Storage.ResolveDownloads(downloadPreferenceFile, preferenceFile);
                SetBusy(false);
                AppDialog.Info(this, "보관소: " + storagePath.Text + "\n다운로드: " + downloadPath.Text +
                    "\n보관소와 ZIP은 이동하거나 삭제하지 않았습니다." +
                    "\n설정을 반영하기 위해 앱 화면을 다시 엽니다.", "설정 완료");
                ReloadRequested = true; Close();
            }
            catch (Exception error) { ShowGamePathFailure(selectedGame, error); }
            finally { if (!IsDisposed) SetBusy(false); }
        }
        async Task ChangeStorage()
        {
            if (busy || distributionView.DownloadInProgress) return;
            if (!AppDialog.Confirm(this, Storage.RelocationWarning +
                "\n\n기존 보관소를 선택하면 파일 이동 없이 연결합니다.\n빈 폴더를 선택하면 현재 보관소를 이동합니다.\n다운로드 ZIP 위치는 변경하지 않습니다.",
                "보관소 변경 주의", "계속 · 폴더 선택")) return;
            if (isolated) { AppDialog.Info(this, "격리 미리보기에서는 실제 저장소를 변경하지 않습니다.", "보관소 변경"); return; }
            using (var picker = new HangarFolderDialog("캠페인 보관소",
                "기존 보관소는 연결만 합니다. 빈 폴더를 선택하면 안전 확인 후 이동합니다.",root))
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string target = picker.SelectedPath;
                if (Directory.Exists(Path.Combine(target, "packages")))
                {
                    if (!AppDialog.Confirm(this, target + "\n\n기존 캠페인 목록을 확인한 뒤 이 보관소에 연결합니다." +
                        "\n현재·선택한 보관소의 파일을 이동하거나 합치지 않습니다.\n다운로드 ZIP 위치는 유지합니다.",
                        "기존 보관소 연결", "연결")) return;
                    SetBusy(true);
                    try
                    {
                        if (refreshing != null) await refreshing;
                        int count = await Task.Run(() => Storage.ConnectExisting(root, target, preferenceFile));
                        SetBusy(false);
                        AppDialog.Info(this, count + "개 캠페인을 인식했습니다.\n파일 이동 없이 연결했습니다.\n" + target, "보관소 연결 완료");
                        ReloadRequested = true; Close();
                    }
                    catch (Exception error) { Error(error); }
                    finally { if (!IsDisposed) SetBusy(false); }
                    return;
                }
                if (!AppDialog.Confirm(this, target +
                    "\n\n" + Storage.RelocationDescription(root, target) + "\n다운로드 ZIP 위치는 유지합니다.",
                    "새 보관소 확인", "이동 후 변경")) return;
                SetBusy(true);
                try
                {
                    if (refreshing != null) await refreshing;
                    var result = await RunWork("보관소 이동", progress => Storage.Relocate(root, target, preferenceFile, progress));
                    SetBusy(false);
                    if(result.warning==null)
                        AppDialog.Info(this,"보관소 이동 완료.\n"+target,"보관소 변경 완료");
                    else
                        AppDialog.Info(this,result.warning+"\n\n현재 연결: "+Storage.Resolve(preferenceFile),"보관소 이동 확인 필요");
                    ReloadRequested = true; Close();
                }
                catch (Exception error)
                {
                    Error(error);
                    if(Storage.HasPendingRelocation(preferenceFile)){ReloadRequested=true;Close();}
                }
                finally { if (!IsDisposed) SetBusy(false); }
            }
        }
        void ChangeDownloads()
        {
            if (busy || distributionView.DownloadInProgress) { AppDialog.Info(this, "진행 중인 작업이 끝난 뒤 변경하세요.", "다운로드 경로"); return; }
            if (isolated) { AppDialog.Info(this, "격리 미리보기에서는 다운로드 경로를 변경하지 않습니다.", "다운로드 경로"); return; }
            using (var picker = new HangarFolderDialog("ZIP 다운로드 경로",
                "새 ZIP을 저장할 폴더를 선택하세요. 기존 ZIP과 백업은 이동하지 않습니다.",downloadsRoot))
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Storage.SelectDownloads(picker.SelectedPath, downloadPreferenceFile, preferenceFile);
                    downloadsRoot = Storage.ResolveDownloads(downloadPreferenceFile, preferenceFile); downloadPath.Text = downloadsRoot;
                    status.Text = "ZIP 다운로드 위치 변경 완료 · 기존 ZIP·교체용 보관소·백업은 유지됩니다.";
                }
                catch (Exception error) { Error(error); }
            }
        }
        bool transitionRecoveryInFlight;
        async Task<bool> HandlePendingTransitionRecovery(string action,bool includeDedicated=false,Action<State> approveReplacement=null)
        {
            if(!(includeDedicated?library.HasAnyTransitionRecovery:library.HasPendingTransitionRecovery))return false;
            if(busy||distributionView.DownloadInProgress||transitionRecoveryInFlight)return true;
            bool settled=false;
            transitionRecoveryInFlight=true;
            try
            {
                if(ExternalRootOverlay.HasUnsettledRecord(root))
                {
                    await RemoveExternalRootOverlay();
                    if(ExternalRootOverlay.HasUnsettledRecord(root))return true;
                    if(!library.HasAnyTransitionRecovery)return false;
                }
                Exception failure=null;
                try {await RecoverCore(action,()=>settled=true);}
                catch(OperationCanceledException){return true;}
                catch(Exception error){failure=error;}
                if(failure!=null)
                {
                    if(!library.HasPendingTransitionRecovery)throw new IOException(failure.Message,failure);
                    string selectedGame=game.Text;
                    var prior=approveReplacement==null||library.IsVanillaCcmActive?null:library.Current();
                    SetBusy(true);
                    try
                    {
                        var folder=await Task.Run(()=>library.SeparateInterruptedCcm(selectedGame,path=>
                            (bool)Invoke(new Func<bool>(()=>AppDialog.Confirm(this,
                                "이전 작업을 정리하지 못했습니다.\n"+failure.Message+
                                "\n\n이전 기록과 남은 파일을 아래 폴더에 따로 보관하고 계속할까요?\n"+path+
                                (prior==null?"":"\n이전 적용 파일이 없거나 변경된 경우 복구하지 않고 선택한 버전으로 교체합니다.")+
                                "\n\n게임 폴더에 이전 파일이 남을 수 있습니다. 이전 작업은 자동 복구되지 않습니다.\n계속할 작업: "+action,
                                "이전 기록을 분리하고 계속할까요?","기록 분리 후 계속","취소")))));
                        if(folder==null){status.Text="작업 취소 · 이전 기록 유지";return true;}
                        AddJob("미완료 CCM 기록 보관: "+folder);
                        if(prior!=null&&game.Text==selectedGame)approveReplacement(prior);
                        settled=true;
                    }
                    finally {SetBusy(false);}
                }
            }
            catch(Exception error){Error(error);return true;}
            finally {transitionRecoveryInFlight=false;}
            if(!IsDisposed&&!Disposing)
            {
                installedView.Reload(catalogue);
                if(hubReady)await PushLiveHubData();
            }
            return !settled||IsDisposed||Disposing||library.HasAnyTransitionRecovery;
        }
        async Task Recover()
        {
            if(busy||distributionView.DownloadInProgress||transitionRecoveryInFlight)return;
            transitionRecoveryInFlight=true;
            bool stopped=false;
            try { await RecoverCore(stopped:()=>stopped=true); }
            catch(Exception error) { Error(error); }
            finally { transitionRecoveryInFlight=false; }
            if(stopped&&!IsDisposed&&!Disposing)await OfferStoppedReinstall();
            if(!IsDisposed&&!Disposing)
            {
                installedView.Reload(catalogue);
                if(hubReady)await PushLiveHubData();
            }
        }
        async Task RecoverCore(string action=null,Action completed=null,Action stopped=null)
        {
            if (busy || distributionView.DownloadInProgress) return;
            if(ExternalRootOverlay.HasUnsettledRecord(root))
            {await RemoveExternalRootOverlay();return;}
            if (!library.HasAnyTransitionRecovery)
            {
                if(!String.IsNullOrWhiteSpace(library.Current().active)&&!library.IsVanillaCcmActive)
                { await InspectAndRepairActive(); return; }
                if (OfferDedicatedRepairList()) return;
                AppDialog.Info(this, "복구할 미완료 전환이 없습니다.", "전환 복구"); return;
            }
            if (!AppDialog.Confirm(this, (action==null?"":action+"\n\n")+"게임을 종료한 상태에서 미완료 CCM 전환과 전용 캠페인 설치를 정리합니다.\n변경·충돌 파일은 따로 보관하고 검증된 원본을 되돌립니다. 진행 기록은 유지합니다.\n"+
                (action==null?"캠페인을 자동으로 재설치하거나 실행하지 않습니다.":"이전 버전이 없으면 적용 시작 기록은 따로 보관합니다. 정리가 끝나면 위 작업을 계속할까요?"),
                action==null?"전환 복구":"중단된 작업 정리",action==null?"이전 상태 복구":"정리 후 계속")) return;
            using(var cancel=new System.Threading.CancellationTokenSource())
            {
            SetBusy(true);
            Exception recoveryError = null;
            try
            {
                string backup = await RunWork("이전 적용 상태 복구", progress => {
                    using(TransitionIoProgress.Enter(progress))
                    {
                    TransitionIoProgress.Mark("실행 중인 게임 및 복구 기록 확인 중");
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    library.RecoverCancelable(false,cancel.Token);
                    TransitionIoProgress.Mark("전용 캠페인 전환 복구 중");
                    cancel.Token.ThrowIfCancellationRequested();dedicatedLibrary.Recover();
                    // The UI has just received explicit user confirmation.
                    // Unknown crash history can be archived only if exact
                    // active game/Mod and Bank/Save recovery preconditions
                    // pass. Otherwise remain blocked with the original marker.
                    if(library.HasUnreviewedApplyIntent)
                    {
                        TransitionIoProgress.Mark("복구된 적용 상태와 진행 기록 최종 검증 중");
                        if(action==null)library.ReviewWithStop(cancel.Token);
                        else library.SettleSelectedIntent(cancel.Token);
                    }
                    if(library.HasAnyTransitionRecovery)
                        throw new IOException("복구 대기 기록이 남아 있습니다. 완료로 표시하지 않고 원본을 보존합니다.");
                    return String.Join("\n",new[]{library.LastMoveRecoveryBackup,library.LastVanillaRecoveryBackup,
                        library.LastActiveRecoveryBackup}.Where(p=>!String.IsNullOrWhiteSpace(p)));
                    }
                },cancel);
                installedView.Reload(catalogue);
                status.Text = action==null?"이전 적용 상태 복구 완료":"중단된 작업 정리 완료";
                if(!cancel.IsCancellationRequested&&completed!=null)completed();
                if (!String.IsNullOrWhiteSpace(backup))
                    AppDialog.Info(this, status.Text+"\n\n따로 보관한 파일·기록: " + backup,status.Text);
            }
            catch (VanillaRecoveryManualRequiredException manual)
            {
                if(action!=null)recoveryError=manual;
                else ShowVanillaManualRecovery(manual);
            }
            catch (Exception error) { recoveryError = error; }
            try
            {
                if (recoveryError != null)
                {
                    // The first pass remains fast and strict. A user-approved
                    // second pass must cover BOTH transaction engines, not
                    // just vanilla CCM or one localized error string.
                    bool canRetryPreserving = !cancel.IsCancellationRequested && !(recoveryError is OperationCanceledException) &&
                        (Directory.Exists(Path.Combine(root, "transaction")) || library.HasPendingVanillaOperation);
                    if (canRetryPreserving)
                    {
                        try
                        {
                            string backup = await RunWork("변경 파일 보존 후 CCM 전환 복구", progress => {
                                using(TransitionIoProgress.Enter(progress))
                                {
                                    TransitionIoProgress.Mark("변경 파일 보존 후 복구 중");
                                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                                    library.RecoverCancelable(true,cancel.Token);
                                    string result=library.LastMoveRecoveryBackup;
                                    TransitionIoProgress.Mark("전용 캠페인 전환 복구 중");
                                    cancel.Token.ThrowIfCancellationRequested();dedicatedLibrary.Recover();
                                    if(library.HasUnreviewedApplyIntent)
                                    {
                                        TransitionIoProgress.Mark("복구 상태 최종 검증 중");
                                        if(action==null)library.ReviewWithStop(cancel.Token);
                                        else library.SettleSelectedIntent(cancel.Token);
                                    }
                                    return String.Join("\n",new[]{result,library.LastVanillaRecoveryBackup,
                                        library.LastActiveRecoveryBackup}.Where(p=>!String.IsNullOrWhiteSpace(p)).Distinct());
                                }
                            },cancel);
                            if(library.HasAnyTransitionRecovery)
                                throw new IOException("복구 대기 기록이 남아 있습니다. 원본을 보존합니다.");
                            installedView.Reload(catalogue);
                            status.Text = "변경 파일 보존 후 이전 상태 복구 완료";
                            if(!cancel.IsCancellationRequested&&completed!=null)completed();
                            if (!String.IsNullOrWhiteSpace(backup))
                                AppDialog.Info(this, "이전 상태 복구가 완료됐습니다. 변경된 파일과 손상된 스냅샷은 삭제하지 않고 별도 보관했습니다.\n\n복구 백업: " + backup,
                                    "안전 복구 완료");
                        }
                        catch (VanillaRecoveryManualRequiredException manual) { if(action!=null)throw;ShowVanillaManualRecovery(manual); }
                        catch (OperationCanceledException) { cancel.Cancel(); }
                        catch (Exception retryError) { if(!cancel.IsCancellationRequested){if(action!=null)throw;Error(retryError,true);} }
                    }
                    else if(recoveryError is OperationCanceledException)cancel.Cancel();
                    else if(!cancel.IsCancellationRequested)
                    {
                        if(action!=null)throw new IOException(recoveryError.Message,recoveryError);
                        Error(recoveryError,true);
                    }
                }
            }
            finally { SetBusy(false); }
            if(cancel.IsCancellationRequested&&library.HasAnyTransitionRecovery){
                status.Text="복구 중단 · 진행 기록 보존";
                if(stopped!=null)stopped();
            }
            }
        }
        async Task OfferStoppedReinstall()
        {
            var choices=library.ReadCampaigns().Where(c=>c.kind!="dedicated"&&c.kind!="external")
                .OrderBy(c=>c.name).ToList();
            if(choices.Count==0){AppDialog.Info(this,"보관 중인 일반 캠페인이 없습니다. 전용 캠페인은 설치 목록의 복구·재설치를 사용하세요.","복구 중단");return;}
            using(var dialog=new Form{Text="복구 중단 · 진행 기록 보존",Icon=Icon,ShowInTaskbar=false,
                StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,
                FormBorderStyle=FormBorderStyle.FixedDialog,BackColor=GlassTheme.Background,ForeColor=GlassTheme.Text,
                AutoScaleMode=AutoScaleMode.Font,Font=new Font("Malgun Gothic",10),ClientSize=new Size(560,212)}){
                var prompt=new Label{Text="다시 설치할 캠페인을 선택하세요. 원본 또는 새 버전 ZIP을 선택할 수 있습니다.\n나중에 설치 목록에서도 삭제 후 재설치를 선택할 수 있습니다.",Bounds=new Rectangle(20,16,522,56)};
                var box=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Bounds=new Rectangle(20,80,520,38),DropDownWidth=660};
                foreach(var item in choices)box.Items.Add(item.name+"  ·  "+item.version+"  ("+item.id+")");
                var next=SettingButton("삭제 후 재설치…",delegate{dialog.DialogResult=DialogResult.OK;});
                next.Location=new Point(202,143);next.Enabled=false;
                box.SelectedIndexChanged+=delegate{next.Enabled=box.SelectedIndex>=0;};
                var close=SettingButton("나중에",delegate{dialog.DialogResult=DialogResult.Cancel;});
                close.Location=new Point(425,143);dialog.CancelButton=close;
                dialog.Controls.AddRange(new Control[]{prompt,box,next,close});
                if(dialog.ShowDialog(this)==DialogResult.OK&&box.SelectedIndex>=0)
                    await ReinstallInstalled(choices[box.SelectedIndex]);
            }
        }
        void ShowVanillaManualRecovery(VanillaRecoveryManualRequiredException manual)
        {
            status.Text = "수동 복구 필요 · " + manual.TargetPath;
            AppDialog.Info(this, manual.Message, "수동 복구 필요");
            if (!String.IsNullOrWhiteSpace(manual.BundlePath) &&
                AppDialog.Confirm(this, "수동 복구 자료 폴더를 열까요?\n\n" + manual.BundlePath,
                    "수동 복구 자료", "폴더 열기"))
            {
                try { OpenInWindowsExplorer(manual.BundlePath); }
                catch (Exception error) { Error(error); }
            }
        }
        internal bool TryReuseActiveCcmPreflightProof()
        {
            try
            {
                var current=library.Current();
                if(current==null||String.IsNullOrWhiteSpace(current.active)||
                    String.IsNullOrWhiteSpace(current.versionKey)||
                    String.IsNullOrWhiteSpace(current.gameRoot))return false;
                var item=library.FindVersion(current.active,current.versionKey);
                return item!=null&&CcmVersionReadyToLaunch(item,current.gameRoot,true);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return false;}
        }
        Task<bool> ConfirmCcmApplication(Campaign item,string versionKey,Action<State> approve,State approvedReplacement)
        {
            var selected=library.FindVersion(item.id,versionKey)??item;
            return EnsureActiveCcmReady("이전 적용 기록 대신 아래 버전을 새로 적용할까요?\n"+
                selected.name+" · "+selected.version+"\n"+game.Text+
                "\n적용에 성공하면 이 버전을 현재 버전으로 기록합니다.","새 버전 적용",approve,false,approvedReplacement);
        }
        async Task<bool> EnsureActiveCcmReady(string action,string button,Action<State> approve,bool deferCrc=false,State approvedReplacement=null)
        {
            if (busy || distributionView.DownloadInProgress) return false;
            if (await HandlePendingTransitionRecovery(action)) return false;
            var current=library.Current();
            if (String.IsNullOrWhiteSpace(current.active)) return true;
            ActiveRepairInspection inspection;
            Data.CrcReadFailure unreadable=null;
            SetBusy(true);
            status.Text = "적용 중인 CCM 파일 상태 확인 중 · 파일을 변경하지 않습니다.";
            try { inspection = await Task.Run(() => TryReuseActiveCcmPreflightProof()?
                null:library.InspectActiveRepair()); }
            catch (Exception error)
            {
                if(!Data.IsCrcError(error)){Error(error);return false;}
                if(Library.IsManagedCrcFile(current,error as Data.CrcReadFailure))unreadable=(Data.CrcReadFailure)error;
                inspection=new ActiveRepairInspection{blockedReason=error.Message};
            }
            finally { SetBusy(false); }
            if(inspection==null)return true; // Reused advisory proof; apply still verifies bytes.
            if (inspection.IssueCount==0 && String.IsNullOrWhiteSpace(inspection.blockedReason))return true;
            if(library.HasPendingTransitionRecovery)return false;
            if(approvedReplacement!=null&&unreadable==null&&Data.SameState(current,approvedReplacement))
            {approve(current);return true;}
            string reason=inspection.blockedReason??("이전 적용 파일 누락 "+inspection.missing.Count+"개 · 변경 "+inspection.changed.Count+"개");
            if(unreadable!=null)reason+="\n이 파일은 게임 폴더에 Hangar-CRC-…​.damaged로 따로 보관합니다. 이후 작업을 취소해도 분리한 파일은 남습니다.";
            if(!AppDialog.Confirm(this,reason+"\n\n"+action+
                "\n\n이전 버전 복구는 건너뜁니다. 확인할 수 없는 파일은 남을 수 있습니다.",
                "이전 적용 기록을 사용하지 않고 계속할까요?",button,"취소"))return false;
            if(deferCrc)current.approvedCrc=unreadable;
            else if(unreadable!=null)
            {
                SetBusy(true);
                try { AddJob("CRC 파일 분리: "+await Task.Run(()=>library.SetAsideCrcFile(current,unreadable))); }
                catch(Exception error){Error(error);return false;}
                finally {SetBusy(false);}
            }
            approve(current);
            return true;
        }
        bool bankRepairInFlight;
        sealed class BankRepairSelection
        {
            internal string file,storage,documents,game;
            internal State active;
        }
        BankRepairSelection bankRepairSelection;
        async Task RepairBankConnection()
        {
            if(bankRepairInFlight||busy||distributionView.DownloadInProgress)return;
            bankRepairInFlight=true;
            try
            {
                bool retry;
                do
                {
                    Exception failure=null;retry=false;
                    try {retry=await RepairBankConnectionCore();}
                    catch(Exception error)
                    {
                        if(error is OutOfMemoryException||error is OperationCanceledException)throw;
                        failure=error;
                    }
                    if(failure!=null)
                    {
                        status.Text="뱅크 복구 미완료";
                        string kind=BankRepairGuidance.Kind(failure);
                        string problemPath=kind=="integrity"||kind=="disk-full"||kind=="access"?
                            Path.Combine(root,"bank-stash","state.json"):null;
                        var canChoose=await FindExactBackupSelection();
                        retry=ShowBankRepairHelp("자동 복구를 완료하지 못했습니다.",failure.Message,
                            BankRepairGuidance.Advice(kind),problemPath,canChoose);
                    }
                    if(hubReady)await PushLiveHubData();
                }while(retry&&!busy&&!distributionView.DownloadInProgress&&!IsDisposed);
            }
            finally{bankRepairInFlight=false;bankRepairSelection=null;}
        }
        async Task<BankRepairSelection> FindExactBackupSelection()
        {
            try
            {
                if(isolated||busy||distributionView.DownloadInProgress)return null;
                var choice=new BankRepairSelection{storage=root,documents=BankDocuments(),game=game.Text,active=library.Current()};
                if(choice.active==null)return null;
                bool hasTarget=await BankRepairStage("복구 파일 선택 가능 여부 확인",progress=>
                    BankPlacement.HasExactRepairTarget(choice.storage,choice.documents,choice.active.active));
                return hasTarget&&BankRepairStillCurrent(choice.active,choice.storage,choice.documents,choice.game)?choice:null;
            }
            catch(Exception error)
            {
                if(error is OutOfMemoryException||error is OperationCanceledException)throw;
                return null; // The help dialog must still open for malformed metadata.
            }
        }
        bool ShowBankRepairHelp(string summary,string details,string advice,string sample,BankRepairSelection selectionContext=null)
        {
            // One obvious retry action, and useful local tools without leaving
            // the current screen. No automatic ACL changes, process kill or
            // deletion of unresolved evidence.
            string message=summary+"\n\n"+advice+"\n\n"+details+
                "\n\n현재 파일과 복구 자료를 임의로 삭제하거나 덮어쓰지 않습니다.";
            AppDialog dialog=null;
            Action openFolder=()=>{
                try
                {
                    string folder=String.IsNullOrWhiteSpace(sample)?Path.Combine(BankDocuments(),"StarCraft II","Accounts"):Path.GetDirectoryName(sample);
                    while(!String.IsNullOrWhiteSpace(folder)&&!Directory.Exists(folder))folder=Path.GetDirectoryName(folder);
                    if(String.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))folder=root;
                    if(Directory.Exists(folder))OpenInWindowsExplorer(folder);
                    else AppDialog.Info(dialog,"해당 폴더를 찾을 수 없습니다.","폴더 확인");
                }
                catch(Exception error){AppDialog.Info(dialog,error.Message,"폴더 열기 실패");}
            };
            Action chooseBackup=selectionContext==null?null:(Action)(()=>{
                using(var picker=new OpenFileDialog{Title="기존 뱅크 복구 파일 선택 (기록된 SHA 일치 필요)",
                    Filter="뱅크 파일 (*.SC2Bank;*.bank)|*.SC2Bank;*.bank|모든 파일 (*.*)|*.*",
                    CheckFileExists=true,Multiselect=false,RestoreDirectory=true,ValidateNames=true})
                {
                    if(picker.ShowDialog(dialog)!=DialogResult.OK)return;
                    selectionContext.file=picker.FileName;bankRepairSelection=selectionContext;
                    dialog.DialogResult=DialogResult.OK;dialog.Close();
                }
            });
            Action copyDiagnosis=()=>{
                try{Clipboard.SetText(message);}catch(Exception error){AppDialog.Info(dialog,error.Message,"진단 복사 실패");}
            };
            using(dialog=AppDialog.CreateBankRepairHelp(message,openFolder,chooseBackup,copyDiagnosis))
            {
                return dialog.ShowDialog(this)==DialogResult.OK;
            }
        }
        async Task<T> BankRepairStage<T>(string title,Func<Action<WorkProgress>,T> work)
        {
            SetBusy(true);
            try{return await RunWork(title,work);}
            finally{SetBusy(false);}
        }
        bool BankRepairStillCurrent(State approved,string storage,string docs,string target)
        {
            var now=library.Current();
            return now!=null&&approved!=null&&String.Equals(root,storage,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(BankDocuments(),docs,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(game.Text,target,StringComparison.OrdinalIgnoreCase)&&
                now.active==approved.active&&now.versionKey==approved.versionKey&&now.applyMode==approved.applyMode&&
                String.Equals(now.gameRoot,approved.gameRoot,StringComparison.OrdinalIgnoreCase);
        }
        async Task<bool> RepairBankConnectionCore()
        {
            if(busy||distributionView.DownloadInProgress)return false;
            var active=library.Current();
            if(active==null)throw new IOException("현재 적용 상태를 확인하지 못했습니다.");
            string storage=root,docs=BankDocuments(),target=game.Text;
            var selection=bankRepairSelection;bankRepairSelection=null;
            if(selection!=null&&!BankRepairStillCurrent(selection.active,selection.storage,selection.documents,selection.game))
                throw new IOException("복구 파일 선택 후 적용 상태 또는 뱅크 위치가 바뀌었습니다. 다시 선택하세요.");
            string previousWarning=active.active==lastBankApplicationCampaign?lastBankApplicationWarning:null;
            var health=await BankRepairStage("뱅크 연결 상태 다시 검사",progress=>
                BankConnectionHealth.InspectForMode(storage,docs,active.active,active.applyMode,
                    previousWarning));
            if(health.state!="error"&&!library.HasAnyTransitionRecovery)
            {
                AppDialog.Info(this,"현재 상태: "+health.label+"\n\n"+health.description,"뱅크 검사 결과");
                return false;
            }
            if(isolated){AppDialog.Info(this,"격리 미리보기에서는 실제 뱅크를 복구하지 않습니다.","뱅크 복구");return false;}
            var completed=new List<string>();
            Action requireCurrent=()=>{
                if(!BankRepairStillCurrent(active,storage,docs,target))
                    throw new IOException("복구 요청 후 적용 상태 또는 뱅크 위치가 바뀌었습니다.");
            };
            // A game-file transaction must settle before independent Bank work.
            if(library.HasAnyTransitionRecovery)
            {
                await Recover();
                if(library.HasAnyTransitionRecovery||!BankRepairStillCurrent(active,storage,docs,target))
                    return ShowBankRepairHelp("전환 복구를 먼저 완료해야 합니다.",health.description,
                        "전환 복구 결과를 확인하고 '다시 검사'를 누르면 현재 적용된 캠페인부터 다시 검사합니다.",null);
                completed.Add("게임 전환 복구");
            }
            if(BankPlacement.HasGameRecoveryBoundary(storage))
                return ShowBankRepairHelp("다른 복구 기록이 남아 있습니다.",health.description,
                    "전환 기록과 검증 자료를 유지했습니다. 진행 중인 전환을 종료하고 다시 검사하세요.",null);
            if(UnlinkedBanks.HasPendingRecordedCleanup(storage))
            {
                var approvedCleanup=await BankRepairStage("중단된 정리 복구 기록 확인",progress=>
                    MoveJournalWriter.ReadProof(Path.Combine(storage,"recorded-bank-cleanup-pending.json")));
                if(!AppDialog.Confirm(this,"중단된 전체 뱅크 정리를 확인했습니다. 기록된 복구본에서 검증된 원래 위치로 복원합니다. "+
                    "현재 파일과 내용이 다르면 중단하며 다른 진행을 덮어쓰지 않습니다.","중단된 뱅크 정리 복구","복구 실행","취소"))return false;
                requireCurrent();
                int n=await BankRepairStage("중단된 전체 뱅크 정리 복구",progress=>{
                    return UnlinkedBanks.RecoverPendingRecordedCleanup(storage,docs,target,approvedCleanup);
                });
                completed.Add("정리 복원 "+n+"개");
            }
            requireCurrent();
            if(BankPlacement.HasPending(storage))
            {
                Exception moveFailure=null;
                string moveStatus=null;
                try
                {
                    moveStatus=await BankRepairStage("중단된 뱅크 이동 복구",progress=>{
                        using(var gate=CcmTransitionGate.Enter(storage,target,true))
                        {
                            var now=library.Current();
                            if(now.active!=active.active||now.versionKey!=active.versionKey||now.applyMode!=active.applyMode||
                                !String.Equals(now.gameRoot,active.gameRoot,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("복구 요청 후 적용 상태가 바뀌었습니다.");
                            string value=BankQuarantineRecovery.RecoverAutomatically(storage,docs,Path.Combine(storage,"transaction"),active.active);
                            if(!BankPlacement.HasPending(storage))gate.MarkVerifiedCommit();
                            return value;
                        }
                    });
                    if(!BankPlacement.HasPending(storage))completed.Add("중단된 이동 복구");
                    else moveFailure=new IOException("자동 확정할 수 없는 미완료 이동 기록이 남았습니다: "+moveStatus);
                }
                catch(Exception original){moveFailure=original;}
                if(moveFailure!=null)
                {
                    if(moveStatus=="deployment-owner-mismatch"||moveStatus=="game-recovery-pending")
                        return ShowBankRepairHelp("다른 캠페인의 전환 기록이 남아 있습니다.",health.description,
                            "현재 적용과 이전 전환의 소유 관계를 확정할 수 없어 자동으로 진행 파일을 이동하지 않습니다. 전환 복구를 먼저 확인하세요.",null);
                    // Only the exact, independently verified single conflict
                    // can be handled by this legacy recovery operation.
                    BankConflictPreservation.Candidate collision=null;
                    try{collision=await BankRepairStage("충돌한 이동 기록 확인",progress=>
                        BankConflictPreservation.FindSingleConflict(storage,docs));}
                    catch(Exception){throw moveFailure;}
                    requireCurrent();
                    if(!AppDialog.Confirm(this,"중단된 이동에서 서로 다른 진행 파일이 확인됐습니다.\n\n"+
                        Path.GetFileName(collision.path)+"\n현재 파일 SHA: "+collision.currentSha+
                        "\n기존 복구본 SHA: "+collision.expectedSha+
                        "\n\n현재 파일을 별도 검증 보관하고 기존 전환 기록을 복구합니다. 두 버전 모두 보존합니다.",
                        "진행 충돌 확인","두 파일 보존 후 복구","취소"))return false;
                    await BankRepairStage("충돌 보존 후 이동 복구",progress=>
                        BankConflictPreservation.PreserveAndRecover(storage,docs,Path.Combine(storage,"transaction"),active.active,collision,active));
                    completed.Add("이동 충돌 보존 복구");
                }
            }
            requireCurrent();
            if(BankPlacement.HasPendingRepair(storage))
            {
                int resumed=0;
                BankPlacement.BankRepairLiveConflict conflict=null;
                try{resumed=await BankRepairStage("중단된 뱅크 복원 재개",progress=>
                    BankPlacement.RestoreMissingLinkedCopies(storage,docs,target,active.active,active.versionKey,active.applyMode));}
                catch(BankPlacement.BankRepairLiveConflictException e){conflict=e.Conflict;}
                if(conflict!=null)
                {
                    requireCurrent();
                    if(!AppDialog.Confirm(this,"복원 위치에 다른 진행 파일이 생겼습니다.\n\n"+
                        Path.GetFileName(conflict.relative)+"\n현재 진행을 유지하고 두 버전을 검증 보관합니다.",
                        "중단된 복원 충돌","현재 진행 유지","취소"))return false;
                    resumed+=await BankRepairStage("현재 진행 보존 및 복원 기록 확정",progress=>
                        BankPlacement.ResolvePendingRepairKeepingLive(storage,docs,target,active.active,active.versionKey,active.applyMode,conflict));
                }
                completed.Add("중단된 복원 "+resumed+"개");
            }
            if(BankPlaySafety.HasUnresolvedMove(storage))
                return ShowBankRepairHelp("완료되지 않은 뱅크 복구가 남았습니다.",health.description,
                    "원본과 복구 기록을 보존했습니다. 문제 위치를 확인하고 다시 검사하세요.",null);
            requireCurrent();
            // Exact ledger hash has priority over filename/date guesses.
            string chosenBackup=selection==null?null:selection.file;
            int exact=await BankRepairStage("누락·손상 보관본의 동일 SHA 복구",progress=>
                BankPlacement.RepairExactStashCopies(storage,docs,target,active,chosenBackup));
            if(exact>0)completed.Add("보관본 복구 "+exact+"개");
            var audit=await BankRepairStage("복구 가능한 뱅크 확인",progress=>
                UnlinkedBanks.AuditRepairConnection(storage,docs,active.active));
            if(audit.duplicate>0)
            {
                requireCurrent();
                int n=await BankRepairStage("현재 진행 유지 및 충돌 일괄 해결",progress=>
                    BankPlacement.ReconcileCommittedConflictsKeepingLive(storage,docs,target,active));
                if(n>0)completed.Add("충돌 정리 "+n+"개");
                audit=await BankRepairStage("충돌 정리 결과 확인",progress=>UnlinkedBanks.AuditRepairConnection(storage,docs,active.active));
            }
            if(audit.stashed>0&&BankTransitionBackup.Supports(storage,active.active,active.applyMode))
            {
                requireCurrent();
                int n=await BankRepairStage("검증된 누락 뱅크 복원",progress=>
                    BankPlacement.RestoreMissingLinkedCopies(storage,docs,target,active.active,active.versionKey,active.applyMode));
                if(n>0)completed.Add("원위치 복원 "+n+"개");
                audit=await BankRepairStage("복원 결과 확인",progress=>UnlinkedBanks.AuditRepairConnection(storage,docs,active.active));
            }
            if(audit.invalid>0)
            {
                var invalid=await BankRepairStage("잘못된 연결 기록 확인",progress=>
                    UnlinkedBanks.InvalidLinksSafeToDetach(storage,docs,active.active));
                requireCurrent();
                if(invalid.Length>0&&AppDialog.Confirm(this,
                    "기본 뱅크 또는 다른 캠페인 이름으로 확정된 잘못된 연결 "+invalid.Length+"개를 찾았습니다.\n\n"+
                    String.Join("\n",invalid.Take(6).Select(Path.GetFileName))+
                    "\n\n파일과 보관본은 유지하고 잘못된 연결 기록만 해제합니다. 이전 원장도 보존합니다. 다른 캠페인에 임의 연결하지 않습니다.",
                    "잘못된 뱅크 연결","연결 기록만 정리","취소"))
                {
                    int n=await BankRepairStage("잘못된 연결 기록 정리",progress=>
                        UnlinkedBanks.DetachVerifiedInvalidLinks(storage,docs,target,active,invalid));
                    completed.Add("잘못된 연결 "+n+"개");
                    audit=await BankRepairStage("연결 정리 결과 확인",progress=>UnlinkedBanks.AuditRepairConnection(storage,docs,active.active));
                }
            }
            if(audit.missing>0&&active.applyMode!=CampaignApplyMode.CcmFull)
            {
                var plan=await BankRepairStage("현재 캠페인의 누락 파일이 있는 백업 찾기",progress=>
                    BankSafety.FindMissingCampaignSnapshot(storage,docs,active.active));
                requireCurrent();
                if(plan!=null&&AppDialog.Confirm(this,"검증된 백업에서 현재 캠페인의 누락 뱅크 "+plan.files.Length+
                    "개를 찾았습니다.\n백업 시각: "+plan.createdUtc+"\n\n"+
                    String.Join("\n",plan.files.Take(6).Select(x=>Path.GetFileName(x.relative)))+
                    "\n\n백업 시각이 실제 진행 순서를 보장하지는 않습니다. 이 백업의 누락 파일만 복원하며 기존 파일은 덮어쓰지 않습니다.",
                    "누락 뱅크 백업 발견","이 백업 복원","취소"))
                {
                    int n=await BankRepairStage("선택한 현재 캠페인 뱅크 복원",progress=>
                        BankSafety.RestoreApprovedMissingCampaignSnapshot(storage,docs,target,active,plan));
                    completed.Add("백업 복원 "+n+"개");
                    audit=await BankRepairStage("백업 복원 결과 확인",progress=>UnlinkedBanks.AuditRepairConnection(storage,docs,active.active));
                }
            }
            requireCurrent();
            var after=await BankRepairStage("최종 뱅크 상태 확인",progress=>BankConnectionHealth.InspectForMode(storage,docs,active.active,active.applyMode));
            if(after.state!="error")
            {
                // A previous optional-job warning is not a persistent live
                // failure after fresh state inspection; its job log remains.
                if(!String.IsNullOrWhiteSpace(lastBankApplicationWarning)&&lastBankApplicationCampaign==active.active)
                    completed.Add("이전 작업 경고 재검사");
                lastBankApplicationWarning=null;lastBankApplicationCampaign=null;
                if(hubReady)await PushLiveHubData();
                AppDialog.Info(this,(completed.Count==0?"다시 검사 완료":String.Join(" · ",completed))+
                    "\n\n현재 상태: "+after.label+"\n"+after.description,"뱅크 오류 해결 결과");
                return false;
            }
            string advice=audit.missing>0?"누락된 원본과 동일한 검증 보관본을 찾지 못했습니다. 관련 폴더에서 기존 파일 또는 개인 백업을 찾아 복사한 뒤 다시 검사하세요.":
                audit.invalid>0?"소유권이 충돌하거나 확인되지 않은 연결은 자동 변경하지 않았습니다. 현재 캠페인의 파일이 맞는지 확인하세요.":
                audit.unreadable>0?"파일이 비어 있거나 폴더·읽기 오류·사용 중 상태일 수 있습니다. 관련 파일을 열고 있는 프로그램을 닫고 기존 보관본을 확인한 뒤 다시 검사하세요.":
                audit.duplicate>0?"검증되지 않은 진행 파일의 충돌은 남겨 두었습니다. 두 원본이 정상적인 뱅크인지 확인하세요.":
                "검증된 복구에 필요한 기록을 확인하지 못했습니다. 관련 폴더를 확인한 뒤 다시 검사하세요.";
            var exactSelection=await FindExactBackupSelection();
            return ShowBankRepairHelp(completed.Count==0?"자동 복구 가능한 항목을 찾지 못했습니다.":String.Join(" · ",completed)+" · 일부 오류 남음",
                after.description,advice,audit.sampleMissing??audit.sampleInvalid??audit.sampleUnreadable??audit.sampleDuplicate,
                exactSelection);
        }
        async Task ManualBankBackup(Campaign item)
        {
            if (busy || item == null || distributionView.DownloadInProgress) return;
            var applied=library.Current();
            if(!CampaignApplyMode.ForCcm(item)||
                applyModeStore.Resolve(item)==CampaignApplyMode.CcmFull||
                applied.active==item.id&&applied.applyMode==CampaignApplyMode.CcmFull)
            {
                AppDialog.Info(this,"완전 CCM 또는 격납고 소유권 범위 밖의 캠페인은 뱅크 백업을 지원하지 않습니다.",
                    "뱅크 백업 미지원");return;
            }
            if(BankPlaySafety.HasUnresolvedMove(root))
            {
                AppDialog.Info(this,
                    "중단된 뱅크 이동 기록이 있어 소유권과 현재 위치가 불확실합니다. "+
                    "이번에는 백업하지 않습니다. 모드는 정상적으로 적용할 수 있습니다. "+
                    "설정에서 뱅크 이동 복구를 먼저 확인하세요.","뱅크 수동 백업 보류");
                return;
            }
            // Both native and web-hub right-click menus arrive here. The
            // choice changes only the scope of the existing read-only backup.
            bool? fullBackup=null;
            bool clearChoice=false;
            string previousChoice=BankTransitionBackup.Selected(root,item.id);
            using(var choice=new AppDialog("뱅크 백업 방식 선택",
                "일반 백업\n선택한 CCM에 연결된 뱅크만 SHA-256으로 검증하여 보관합니다. 동일한 데이터는 중복 저장하지 않습니다.\n\n"+
                "투투식 백업\n모든 스타크래프트 II 계정·프로필의 Banks 폴더 전체를 ZIP으로 백업하고 SHA-256으로 검증합니다. 다른 캠페인, 아케이드, 협동전의 뱅크도 포함됩니다.\n\n"+
                "선택한 방식은 이 캠페인의 다음 모드 전환 전 자동 백업에도 적용됩니다. "+
                (previousChoice==null?"":"현재 개별 설정: "+(previousChoice==BankTransitionBackup.Full?"투투식 백업":"일반 백업")+".\n")+
                "두 방식 모두 원본을 이동·변경·삭제하지 않습니다. 게임을 완전히 종료한 후 백업하세요.",
                "일반 백업","투투식 백업"))
            {
                choice.ClientSize=new Size(760,470);
                choice.KeepOpenForActions(
                    ()=>{fullBackup=false;choice.DialogResult=DialogResult.OK;},
                    ()=>{fullBackup=true;choice.DialogResult=DialogResult.OK;});
                if(previousChoice!=null)choice.AddAuxiliaryAction("개별 설정 해제",()=>{
                    clearChoice=true;choice.DialogResult=DialogResult.OK;});
                choice.AcceptButton=null; // Enter must not implicitly choose a backup scope.
                choice.Shown+=delegate {var close=choice.CancelButton as Control;if(close!=null)close.Focus();};
                if(choice.ShowDialog(this)!=DialogResult.OK)return;
            }
            if(clearChoice){
                BankTransitionBackup.Select(root,item.id,null);
                if(hubReady)await PushLiveHubData();
                return;
            }
            if(!fullBackup.HasValue)return;
            BankTransitionBackup.Select(root,item.id,fullBackup.Value?
                BankTransitionBackup.Full:BankTransitionBackup.Normal);
            if(fullBackup.Value)
            {
                await ManualFullBankBackup();
                return;
            }
            if (item.kind == "external" || item.kind == "dedicated" || item.kind == "resource")
            {
                AppDialog.Info(this, "CCM에 직접 연결된 뱅크만 안전 백업합니다. " +
                    "논CCM·전용캠페인은 자동 소유권 범위 밖이므로 별도 백업을 진행하지 않습니다.",
                    "뱅크 수동 백업"); return;
            }
            string docs = isolated ? Path.Combine(root,"fixture-documents") :
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            try
            {
                var owned = CcmBankScope.Linked(root,docs,new[] {item.id});
                if (owned.Count == 0)
                {
                    AppDialog.Info(this,"연결이 확인된 "+item.name+" 뱅크가 아직 없습니다. " +
                        "실제 임무 중 생성·변경된 전용 뱅크를 확인하거나 미연결 뱅크 정리에서 먼저 연결하세요. " +
                        "원본은 변경하지 않았습니다.","뱅크 백업 대상 없음");
                    return;
                }
                if (!AppDialog.Confirm(this, item.name+" 연결 뱅크 "+owned.Count+
                    "개를 SHA-256 검증 후 별도 보관소에 복사합니다. " +
                    "상시 자동 백업이 꺼져 있어도 이 수동 백업은 가능합니다. " +
                    "원본 파일은 이동·변경·삭제하지 않습니다.","캠페인 뱅크 수동 백업",
                    "지금 백업", "취소")) return;
                SetBusy(true);
                string snapshot = await RunWork("선택 캠페인 뱅크 백업", progress =>
                    BankSafety.Take(root,docs,game.Text,item.id,item.id,progress,
                        new[] {item.id}));
                if (String.IsNullOrWhiteSpace(snapshot))
                    throw new IOException("확인된 연결 뱅크가 없어 백업을 만들지 않았습니다.");
                BankSafety.Verify(snapshot);
                AppDialog.Info(this,item.name+" · 연결 뱅크 "+owned.Count+
                    "개 백업 완료\n"+snapshot,"뱅크 백업 완료");
            }
            catch(Exception error) { Error(error); }
            finally { SetBusy(false); }
        }
        async Task ManualFullBankBackup()
        {
            string docs = isolated ? Path.Combine(root,"fixture-documents") :
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string selectedGame=game.Text;
            try
            {
                SetBusy(true);
                var archives=await RunWork("투투식 전체 뱅크 백업", progress => {
                    progress(new WorkProgress("모든 계정의 Banks 폴더 ZIP 백업 및 SHA-256 검증 중"));
                    return BankPlacement.BackupAll(root,docs,selectedGame);
                });
                if(archives.Count==0)
                    AppDialog.Info(this,"백업할 Banks 폴더가 없습니다. 원본은 변경하지 않았습니다.","뱅크 백업 대상 없음");
                else
                    AppDialog.Info(this,"모든 계정·프로필 Banks 폴더 ZIP "+archives.Count+
                        "개 백업 및 SHA-256 검증 완료\n\n보관 위치: "+Path.GetDirectoryName(archives[0])+
                        "\n\n원본은 이동·변경·삭제하지 않았습니다.","뱅크 백업 완료");
            }
            catch(Exception error) { Error(error); }
            finally { SetBusy(false); }
        }
        async Task ManageBankSnapshots()
        {
            if (busy || distributionView.DownloadInProgress) return;
            string latest = BankSafety.Latest(root);
            if (latest == null)
            {
                try
                {
                    string documents = BankDocuments();
                    var inventory = await RunWork("기존 뱅크 수·용량 읽기 전용 점검", progress =>
                        BankSafety.Inspect(root, documents, game.Text,
                            CcmBankScope.InstalledCcmIds(library)));
                    AppDialog.Info(this, "CCM 연결 뱅크가 있는 프로필 " + inventory.profiles +
                        "개 · CCM 연결 파일 " + inventory.files + "개 · 총 " +
                        (inventory.bytes / (1024 * 1024)) + "MB\n" +
                        "보관소 사용 가능 " + (inventory.freeBytes / (1024 * 1024)) +
                        "MB\n\n아직 CCM 전용 백업이 없습니다. 연결 기록이 없는 뱅크는 자동 백업하지 않습니다.\n" +
                        "이후에는 SHA-256이 같은 데이터는 중복 저장하지 않습니다.\n" +
                        "원본은 이동·삭제하지 않으며, 자동 백업을 켜도 CCM 연결 파일만 대상입니다.",
                        "CCM 연결 뱅크 현황 · 읽기 전용");
                }
                catch (Exception error) { Error(error); }
                return;
            }
            string file;
            using (var picker = new OpenFileDialog {
                Title = "확인할 격납고 뱅크 백업 기록(snapshot.json) 선택",
                Filter = "격납고 뱅크 백업 기록 (snapshot.json)|snapshot.json",
                InitialDirectory = latest,
                CheckFileExists = true
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                file = picker.FileName;
            }
            string folder = Path.GetDirectoryName(file);
            try
            {
                var snapshot = await RunWork("뱅크 백업 SHA-256 검증", progress => {
                    BankSafety.Verify(folder);
                    return BankSafety.Read(folder);
                });
                bool olderAllBanksSnapshot = snapshot.scope != "linked-ccm-only-v1";
                if (olderAllBanksSnapshot && !AppDialog.Confirm(this,
                    "선택한 보관본은 CCM 전용으로 범위를 제한하기 이전 형식입니다.\n" +
                    "기본 스타2·논CCM 뱅크가 함께 포함되어 있을 수 있습니다.\n\n" +
                    "이전 기록의 복원 호환성은 유지하지만, 새로운 CCM 전용 자동 백업 범위에는 포함하지 않습니다.\n" +
                    "명시적으로 이전 보관본을 복원할 때만 계속 진행하세요.",
                    "과거 전체 Banks 백업 · 별도 확인", "과거 보관본 검토", "취소")) return;
                if (!AppDialog.Confirm(this,
                    "백업: " + folder + "\n범위: " +
                    (olderAllBanksSnapshot ? "과거 전체 Banks (명시적 수동 복원)" :
                        "명시적으로 연결된 CCM 뱅크만") +
                    "\n전환: " + snapshot.fromCampaign + " → " +
                    snapshot.toCampaign + "\n계정별 뱅크 폴더 " + snapshot.bankDirectories.Count +
                    "개 · 파일 " + snapshot.files.Count + "개\n" +
                    (snapshot.pooled ? "이번에 추가 저장한 데이터 " +
                        (snapshot.newlyStoredBytes / 1024) + "KB · 중복 저장 생략 " +
                        snapshot.reusedFiles + "개\n" : "") + "\n" +
                    "빠진 뱅크 파일만 다시 복사합니다. 기존 파일 내용이 다르면 " +
                    "덮어쓰지 않고 전부 중단합니다.\n게임이 종료돼 있어야 합니다. 복원하시겠습니까?",
                    "뱅크 백업 검증 완료", "누락된 뱅크만 복원", "취소")) return;
                SetBusy(true);
                string documents = BankDocuments();
                int restored = await RunWork("누락된 뱅크 안전 복원", progress =>
                    BankSafety.RestoreMissing(root, documents, game.Text, folder));
                AppDialog.Info(this, "누락된 뱅크 " + restored + "개 복원 완료.\n" +
                    "기존에 있던 파일은 변경하거나 삭제하지 않았습니다. 원본 백업도 유지합니다.",
                    "뱅크 복원 결과");
            }
            catch (Exception error) { Error(error); }
            finally { SetBusy(false); }
        }
        bool OfferDedicatedRepairList()
        {
            // No active CCM is required to diagnose an independent install.
            var damaged = catalogue.Where(c => c.kind == "dedicated" && dedicatedLibrary.NeedsRepair(c)).ToList();
            if (damaged.Count == 0) return false;
            if (AppDialog.Confirm(this,
                "전용 캠페인 설치 상태에 문제가 있는 항목: " + damaged.Count + "개\n\n" +
                String.Join("\n", damaged.Take(12).Select(c => c.name)) +
                "\n\n전용 캠페인 목록에서 '복구·재설치' 또는 '설치 제거'를 선택하세요. 공유 파일은 다른 설치에도 영향을 줄 수 있습니다.",
                "전용 캠페인 상태 점검", "전용 캠페인 열기", "닫기"))
            {
                ShowPage(installedPage);
                installedView.Reveal(catalogue, damaged[0]);
            }
            return true;
        }
        async Task<bool> InspectAndRepairActive(ActiveRepairInspection initial = null)
        {
            if (busy || distributionView.DownloadInProgress) return false;
            if (isolated)
            {
                AppDialog.Info(this, "격리 UI 미리보기에서는 실제 게임 파일을 점검·수정하지 않습니다.", "설치 상태 자가 복구");
                return false;
            }
            ActiveRepairInspection inspection = initial;
            if (inspection == null)
            {
                SetBusy(true);
                try { inspection = await Task.Run(() => library.InspectActiveRepair()); }
                catch (Exception error) { Error(error); return false; }
                finally { SetBusy(false); }
            }
            if (!inspection.canRepair)
            {
                if(!String.IsNullOrWhiteSpace(inspection.campaign)&&!String.IsNullOrWhiteSpace(inspection.blockedReason)&&
                    !library.HasAnyTransitionRecovery&&!library.IsVanillaCcmActive)
                {
                    var current=library.Current();
                    var selected=library.Installed(current.active);
                    if(selected!=null&&AppDialog.Confirm(this,inspection.blockedReason+
                        "\n\n설치한 버전으로 다시 적용할 수 있습니다.\n"+selected.name+" · "+selected.version,
                        "적용 버전 다시 선택","적용 진행","취소"))
                        return await ApplyInstalledVersion(selected,selected.versionKey);
                    if(selected==null&&AppDialog.Confirm(this,inspection.blockedReason+"\n\n새로 설치할 캠페인 ZIP을 선택할까요?",
                        "새 캠페인 설치","ZIP 선택","취소"))ImportLocal(null);
                    return false;
                }
                if (inspection.IssueCount == 0 && OfferDedicatedRepairList()) return false;
                AppDialog.Info(this, inspection.blockedReason ??
                    "격납고가 적용한 CCM 파일에서 누락·변경을 발견하지 못했습니다.\n현재 문제는 설치 상태 검증 이외의 원인일 수 있습니다.",
                    "설치 상태 점검 결과");
                return inspection.IssueCount == 0 && String.IsNullOrWhiteSpace(inspection.blockedReason);
            }
            string[] examples = inspection.missing.Select(p => "누락: " + p)
                .Concat(inspection.changed.Select(p => "변경: " + p)).Take(10).ToArray();
            string details = String.Join("\n", examples);
            if (inspection.IssueCount > examples.Length)
                details += "\n그 외 " + (inspection.IssueCount - examples.Length) + "개";
            if (!AppDialog.Confirm(this,
                "적용 중인 CCM: " + inspection.campaign +
                "\n파일 누락 " + inspection.missing.Count + "건 · 외부 변경 " + inspection.changed.Count + "건" +
                "\n\n" + details +
                "\n\n보관된 원본 ZIP 자료의 SHA-256이 일치할 때만 복구합니다." +
                "\n기존 파일·사용자 변경 내용은 캠페인 보관소의 별도 복구 백업에 보존합니다." +
                "\n다른 캠페인·Bank·Save·ZIP은 건드리지 않습니다." +
                "\n스타크래프트 II를 종료한 상태에서만 진행할 수 있습니다.",
                "설치 상태 자가 복구", "변경 파일 백업 후 복구")) return false;
            SetBusy(true);
            try
            {
                string backup = await RunWork("설치 상태 자가 복구",
                    progress => library.RepairActiveFiles());
                var verified = await Task.Run(() => library.InspectActiveRepair());
                if (verified.IssueCount != 0 || !String.IsNullOrWhiteSpace(verified.blockedReason))
                    throw new IOException("복구 직후 적용 파일 재검증을 통과하지 못했습니다. 기존 백업을 보존하고 작업을 중단합니다.");
                installedView.Reload(catalogue);
                status.Text = "자가 복구 완료 · 누락·변경된 적용 파일을 검증된 보관 자료로 복구했습니다.";
                AppDialog.Info(this, "누락·변경된 파일을 복구했습니다.\n다시 캠페인을 적용하거나 삭제할 수 있습니다." +
                    "\n\n외부에서 변경했던 내용의 복구 백업:\n" + backup +
                    "\n\n문제가 반복되면 해당 백업을 보존하고 설치된 다른 프로그램의 파일 변경을 확인하세요.",
                    "설치 상태 복구 완료");
                return true;
            }
            catch (Exception error) { Error(error); return false; }
            finally { SetBusy(false); }
        }
        // The persisted notification feed is the source of truth for both
        // native optimization mode and the themed HTML sidebar.
        void RefreshNotificationBadges()
        {
            notifications.UnreadCount = notificationFeed == null ? 0 : notificationFeed.UnreadCount;
            PushHubNotificationCount();
        }
        void MarkCampaignViewed(Campaign item)
        {
            if (notificationFeed == null) return;
            try { notificationFeed.MarkCampaignViewed(item.id); RefreshNotificationBadges(); }
            catch (Exception error) { status.Text = "읽음 상태 저장 실패 · " + error.Message; }
        }
        void BuildUpdateOffer()
        {
            // In-app update choice: never create a separate modal/OS window and
            // never automatically download a release found in the background.
            updateOffer.Size = new Size(342, 206);
            updateOffer.BackColor = GlassTheme.Surface;
            updateOffer.Padding = new Padding(18);
            updateOffer.Visible = false;
            updateOffer.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            updateOffer.AccessibleName = "격납고 업데이트 설치 선택";
            updateOffer.Paint += delegate(object sender, PaintEventArgs e) {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = GlassTheme.Round(new Rectangle(1, 1, updateOffer.Width - 3, updateOffer.Height - 3), 18))
                using (var border = new Pen(GlassTheme.Accent, 1.5f))
                    e.Graphics.DrawPath(border, path);
            };
            updateOffer.SizeChanged += delegate {
                using (var shape = GlassTheme.Round(new Rectangle(0, 0, updateOffer.Width, updateOffer.Height), 18))
                {
                    var old = updateOffer.Region;
                    updateOffer.Region = new Region(shape);
                    if (old != null) old.Dispose();
                }
            };
            var heading = new Label { Text = "격납고 업데이트", Location = new Point(18, 12),
                Size = new Size(306, 30), ForeColor = GlassTheme.Text,
                Font = new Font("맑은 고딕", 12f, FontStyle.Bold),
                BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft };
            updateOfferVersion.Location = new Point(18, 44); updateOfferVersion.Size = new Size(306, 24);
            updateOfferVersion.Font = new Font("맑은 고딕", 10.25f, FontStyle.Bold);
            updateOfferVersion.ForeColor = GlassTheme.Accent; updateOfferVersion.BackColor = Color.Transparent;
            updateOfferNotes.Location = new Point(18, 72); updateOfferNotes.Size = new Size(306, 54);
            updateOfferNotes.ForeColor = GlassTheme.Muted; updateOfferNotes.BackColor = Color.Transparent;
            updateOfferNotes.Font = new Font("맑은 고딕", 9.5f);
            updateOfferInstall.Text = "설치"; updateOfferInstall.Primary = true;
            updateOfferDecline.Text = "안 함";
            foreach (var button in new[] { updateOfferInstall, updateOfferDecline })
            {
                button.Size = new Size(146, 42);
                button.Font = new Font("맑은 고딕", 10.75f, FontStyle.Bold);
                button.CanvasColor = GlassTheme.Surface;
            }
            updateOfferInstall.Location = new Point(18, 148);
            updateOfferDecline.Location = new Point(178, 148);
            updateOfferInstall.Click += async delegate {
                if (availableAppUpdate == null || checkingAppUpdate || appUpdateInProgress || busy) return;
                var release = availableAppUpdate;
                updateOffer.Visible = false;
                await CheckAppUpdate(true, release);
            };
            updateOfferDecline.Click += delegate {
                declinedAppUpdateVersion = availableAppUpdate == null ? null : availableAppUpdate.version;
            if(hubProfileRoot!=null)ResetOwnedArtifact.WriteJson(Path.Combine(hubProfileRoot,"ignored-app-update.json"),declinedAppUpdateVersion,"update-dismissal");
                updateOffer.Visible = false;
                PushHubUpdateNotice();
            };
            updateOffer.Controls.Add(heading);
            updateOffer.Controls.Add(updateOfferVersion);
            updateOffer.Controls.Add(updateOfferNotes);
            updateOffer.Controls.Add(updateOfferInstall);
            updateOffer.Controls.Add(updateOfferDecline);
            settingsPage.Controls.Add(updateOffer);
            Action position = delegate {
                updateOffer.Left = Math.Max(12, settingsPage.ClientSize.Width - updateOffer.Width - 24);
                updateOffer.Top = 20;
            };
            settingsPage.SizeChanged += delegate { position(); };
            position();
            updateOffer.BringToFront();
        }
        void ShowUpdateOffer(AppRelease release, bool manual)
        {
            availableAppUpdate = release;
            if(hubProfileRoot!=null&&declinedAppUpdateVersion==null&&File.Exists(Path.Combine(hubProfileRoot,"ignored-app-update.json")))
                declinedAppUpdateVersion=Data.Read<string>(Path.Combine(hubProfileRoot,"ignored-app-update.json"));
            if (!manual && declinedAppUpdateVersion == release.version) return;
            updateOfferVersion.Text = "v" + AppUpdate.DisplayVersion(AppUpdate.Current.ToString()) + "  →  v" + AppUpdate.DisplayVersion(release.version);
            updateOfferNotes.Text = String.IsNullOrWhiteSpace(release.notes)
                ? "새 버전을 설치하시겠습니까?" :
                NotificationFeed.Short(release.notes, 140);
            updateOffer.Visible = true;
            updateOffer.BringToFront();
            if (manual) ShowPage(settingsPage);
            if(hubReady) {
                if(manual) PushHubUpdateNotice(true);
                else PushHubUpdateNotice();
            }
        }
        async Task ShowNotifications()
        {
            if (notificationFeed == null) return;
            try
            {
                using (var dialog = new NotificationDialog(notificationFeed.Items,
                    id => { var campaign=catalogue.FirstOrDefault(x=>String.Equals(x.id,id,StringComparison.OrdinalIgnoreCase));
                        return campaign==null?Task.FromResult<Image>(null):loadThumbnail(campaign,new Size(224,148)); },true))
                {
                    dialog.Shown += delegate {
                        try { notificationFeed.MarkViewed(); RefreshNotificationBadges(); installedView.RefreshBadges(); }
                        catch (Exception error) { status.Text = "알림 읽음 상태 저장 실패 · " + error.Message; }
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedNotice == null) return;
                    if (dialog.SelectedNotice.kind == "app") { await CheckAppUpdate(true); return; }
                    var site = catalogue.FirstOrDefault(item => String.Equals(item.id, dialog.SelectedNotice.campaignId, StringComparison.OrdinalIgnoreCase));
                    if (site == null) { AppDialog.Info(this, "현재 사이트 목록에서 이 캠페인을 찾을 수 없습니다.", "새 소식"); return; }
                    ShowPage(archivePage); await archiveView.OpenCampaignAsync(site);
                }
            }
            catch (Exception error) { Error(error); }
        }
        async Task CheckAppUpdate(bool manual, AppRelease approved = null)
        {
            bool updateOwnsControls = false;
            if (checkingAppUpdate || appUpdateInProgress) return;
            if (isolated || !online)
            {
                if (manual) AppDialog.Info(this, "격리 검증에서는 앱 업데이트 통신·설치를 진행하지 않습니다.", "앱 업데이트");
                return;
            }
            if (busy) { if (manual) AppDialog.Info(this, "진행 중인 작업이 끝난 뒤 다시 확인하세요.", "앱 업데이트"); return; }
            checkingAppUpdate = true;
            status.Text = "앱 업데이트 확인 중 · 결과를 확인하고 있습니다.";
            status.Refresh();
            try
            {
                var release = approved ?? await Task.Run(() =>
                    AppUpdate.Check());
                if (IsDisposed || busy) return;
                if (notificationFeed != null)
                {
                    notificationFeed.ObserveApp(release);
                    RefreshNotificationBadges();
                }
                if (!AppUpdate.IsNewer(release))
                {
                    availableAppUpdate = null;
                    updateOffer.Visible = false;
                    PushHubUpdateNotice();
                if (manual) AppDialog.Info(this, "현재 최신 앱 버전입니다. v" + AppUpdate.DisplayVersion(AppUpdate.Current.ToString()), "앱 업데이트");
                    return;
                }
                if (approved == null) { ShowUpdateOffer(release, manual); return; }
                if (isolated) throw new InvalidOperationException("격리 알림 시험에서는 업데이트 설치를 진행하지 않습니다.");
                // An open editor can contain uncommitted user changes. Do not
                // force-close it as part of the updater's process handoff.
                if (hubEditorWindow != null && !hubEditorWindow.IsDisposed)
                    throw new InvalidOperationException("열려 있는 커스텀 편집창의 변경사항을 저장하거나 취소하고 닫은 뒤 업데이트해 주세요.");
                appUpdateInProgress = true; updateOwnsControls = true; SetBusy(true); Enabled = false;
                string workspace = Path.Combine(Path.GetTempPath(), "hangar-app-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(workspace);
                string zip = Path.Combine(workspace, "release.zip");
                status.Text = "앱 업데이트 다운로드·무결성 확인 중";
                await Task.Run(() => AppUpdate.Download(release, zip));
                // Validate every entry and the executable version before asking the old app to exit.
                await Task.Run(() => AppUpdate.Extract(release, zip, Path.Combine(workspace, "preflight")));
                File.WriteAllText(Path.Combine(workspace, "release.json"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(release));
                string helper = Path.Combine(workspace, "CampaignHangarUpdater.exe");
                File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CampaignHangarUpdater.exe"), helper, false);
                using (var current = Process.GetCurrentProcess())
                using (var updater = Process.Start(new ProcessStartInfo(helper, current.Id + " \"" +
                    AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + "\" " + current.StartTime.ToUniversalTime().Ticks)
                    { UseShellExecute = false, WorkingDirectory = workspace }))
                {
                    bool ready = await Task.Run(() => {
                        for (int i = 0; i < 100; i++)
                        {
                            if (File.Exists(Path.Combine(workspace, "ready"))) return true;
                            if (updater.HasExited) return false;
                            System.Threading.Thread.Sleep(100);
                        }
                        return false;
                    });
                    if (!ready) throw new IOException("업데이트 프로그램의 시작을 확인하지 못했습니다. 기존 앱은 종료하지 않습니다.");
                }
                // The updater is now waiting for this process to exit. Do not
                // let the busy guard cancel Close(), and release optional
                // editor windows before the handoff starts.
                appUpdateExitApproved = true;
                Enabled = true;
                Close();
                if (!IsDisposed) throw new IOException("업데이트를 위해 기존 격납고를 종료하지 못했습니다.");
            }
            catch (Exception error)
            {
                var network = error as System.Net.WebException;
                var response = network == null ? null : network.Response as System.Net.HttpWebResponse;
                string message = response != null && response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "아직 공개된 앱 업데이트가 없습니다. 현재 앱은 계속 사용할 수 있습니다."
                    : "앱 업데이트 확인·설치를 완료하지 못했습니다. 현재 앱은 계속 사용할 수 있습니다.\n" + error.Message;
                if (manual || appUpdateInProgress) HangarDiagnostics.Note(error,true);
                if (manual || appUpdateInProgress) AppDialog.Info(this, message, "앱 업데이트");
                else status.Text = "앱 업데이트 확인 보류 · 설정에서 다시 확인할 수 있습니다.";
                if (response != null) response.Dispose();
            }
            finally
            {
                checkingAppUpdate = false; appUpdateInProgress = false; appUpdateExitApproved = false;
                if (!IsDisposed && updateOwnsControls) { Enabled = true; SetBusy(false); }
            }
        }
        void Error(Exception error)
        {Error(error,false);}
        void Error(Exception error,bool explicitRecoveryFailure)
        {
            HangarDiagnostics.Note(error,false);
            // Previously only the localized error.Message appeared. A
            // sporadic "개체 참조" dialog contained no stack or failing
            // operation, making it impossible to distinguish UI races from
            // file/permission faults. Keep a bounded *local-only* diagnostic
            // with the original stack and current call site. Never upload it.
            string message = error == null ? "알 수 없는 오류" : error.Message;
            bool accessProblem = Storage.IsAccessFailure(error);
            bool dedicatedDamage = error is DedicatedDamageException;
            bool managedFilesChanged = !accessProblem && !dedicatedDamage &&
                (message.Contains("외부에서 변경") || message.Contains("이전 활성 파일"));
            if (Data.IsCrcError(error))
                message+="\n\n저장 장치에서 데이터를 읽지 못했습니다. ZIP을 다시 받아 다른 드라이브에서 설치하거나 디스크 상태를 확인하세요.";
            else if (accessProblem)
                message = message + "\n\n" + Storage.AccessDeniedGuidance(root, downloadsRoot);
            else if (dedicatedDamage)
                message += "\n\n전용 캠페인 목록에서 복구·재설치 또는 설치 제거를 선택하세요. CCM 전환 복구 대상이 아닙니다.";
            else if (managedFilesChanged)
                message += "\n\n원래 파일을 무작정 삭제하지 마세요. 누락·변경 파일을 진단하고, 동의하면 사용자 변경본을 별도 백업한 후 복구할 수 있습니다.";
            try
            {
                string folder = isolated ? Path.Combine(root, "qa-diagnostics") :
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppChannel.Profile, "logs");
                string log = ResetOwnedArtifact.WriteErrorReport(folder, DateTime.Now.ToString("o") + "\n" +
                    new System.Diagnostics.StackTrace(1, true) + "\n" +
                    (error == null ? "(no exception)" : error.ToString()) + "\n\n");
                Console.Error.WriteLine("HANGAR ERROR LOG: " + log + "\n" + error);
            }
            catch (IOException) { Console.Error.WriteLine(error); }
            catch (UnauthorizedAccessException) { Console.Error.WriteLine(error); }
            if (!IsDisposed) status.Text = "작업 미완료 · " + message;
            if (IsDisposed) return;
            if(explicitRecoveryFailure)
            {
                AppDialog.Info(this,"자동 복구를 끝내지 못했습니다. 파일과 복구 기록은 보존했습니다.\n\n"+
                    message+"\n\n복구 보관소: "+root,"전환 복구 상세 진단");
                return;
            }
            if (managedFilesChanged && !isolated)
            {
                bool pendingRecovery = Directory.Exists(Path.Combine(root, "transaction")) ||
                    library.HasPendingVanillaOperation ||
                    Directory.Exists(Path.Combine(root, "dedicated", "transaction"));
                if (pendingRecovery)
                    AppDialog.Info(this, message + "\n\n미완료 전환 복구 기록이 남아 있어 일반 설치 상태 자가 복구를 실행하지 않았습니다. " +
                        "설정의 '실패한 전환 복구'에서 변경 파일 보존 후 복구를 시도하거나, 안내된 수동 복구 자료로 직접 복원한 뒤 다시 시도하세요.",
                        "전환 복구 필요");
                else if (AppDialog.Confirm(this, message, "작업 미완료 · 관리 파일 변경 감지", "지금 상태 점검·복구"))
                    BeginInvoke(new Action(async delegate { await InspectAndRepairActive(); }));
            }
            else AppDialog.Info(this, message,
                accessProblem ? "폴더 접근 실패 · 관리자 권한 확인" : "작업 미완료");
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            // Only tear down the WebView/embedded archive after every handler
            // agrees to close. A canceled close used to dispose the owned
            // archive window, then a late archive-rect message raised JIT.
            if (!e.Cancel) BeginHubShutdown();
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); GlassTheme.ApplyTitleBar(Handle); }
        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Descendants(child)) yield return descendant;
            }
        }
    }
}
