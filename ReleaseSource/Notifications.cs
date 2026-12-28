using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed class HangarNotice
    {
        public string key, kind, campaignId, title, summary, version;
        public bool unread, newCampaign, versionUpdate;
        public long createdUtcTicks;
        public override string ToString() { return title; }
    }
    public sealed class NoticeState
    {
        public bool initialized;
        public Dictionary<string,long> firstSeenUtcTicks = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> snapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<HangarNotice> items = new List<HangarNotice>();
    }
    public sealed class NotificationFeed
    {
        readonly string path;
        NoticeState state;
        MoveJournalWriter.JournalProof stateProof;
        public IList<HangarNotice> Items { get { return state.items.Where(VisibleNotice).ToList().AsReadOnly(); } }
        public int UnreadCount { get { return state.items.Count(item => item.unread && VisibleNotice(item)); } }
        public NotificationFeed(string path, IEnumerable<Campaign> baseline)
        {
            this.path = path;
            state=Library.ReadBoundJson<NoticeState>(path,16L*1024*1024,out stateProof);
            if (stateProof!=null)
            {
                if (state == null || state.snapshots == null || state.versions == null || state.items == null ||
                    state.items.Any(item => item == null || String.IsNullOrEmpty(item.key) ||
                        (item.kind != "site" && item.kind != "app")) ||
                    state.items.Select(item => item.key).Distinct().Count() != state.items.Count)
                    throw new InvalidDataException("알림 기록 형식을 확인해 주세요.");
                state.snapshots = new Dictionary<string, string>(state.snapshots, StringComparer.OrdinalIgnoreCase);
                state.versions = new Dictionary<string, string>(state.versions, StringComparer.OrdinalIgnoreCase);
                // Old snapshots were opaque metadata hashes. Use the cached catalogue
                // as a version baseline without turning old metadata edits into updates.
                foreach (var item in baseline)
                    if (state.snapshots.ContainsKey(item.id) && !state.versions.ContainsKey(item.id))
                        state.versions[item.id] = item.version ?? "";
            }
            else
            {
                state = new NoticeState();
                var source = baseline.ToList();
                state.initialized = source.Count > 0;
                foreach (var item in source)
                {
                    state.snapshots[item.id] = item.version ?? "";
                    state.versions[item.id] = item.version ?? "";
                }
            }
            bool migrated=false;
            if(state.firstSeenUtcTicks==null){state.firstSeenUtcTicks=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);migrated=true;}
            long legacyTime=File.Exists(path)?Math.Min(DateTime.UtcNow.Ticks,File.GetLastWriteTimeUtc(path).Ticks):DateTime.UtcNow.Ticks;
            foreach(var notice in state.items)
            {
                string key=notice.key+"|"+(notice.version??"");long known;
                if(notice.createdUtcTicks<=0){notice.createdUtcTicks=state.firstSeenUtcTicks.TryGetValue(key,out known)?known:legacyTime;migrated=true;}
                if(!state.firstSeenUtcTicks.ContainsKey(key)){state.firstSeenUtcTicks[key]=notice.createdUtcTicks;migrated=true;}
            }
            if(migrated)Save(state);
        }
        internal static bool Expired(HangarNotice item,long now)
        {return item!=null&&item.createdUtcTicks>0&&now>=item.createdUtcTicks&&now-item.createdUtcTicks>=TimeSpan.FromDays(7).Ticks;}
        public static bool VisibleNotice(HangarNotice item)
        { return item!=null&&!Expired(item,DateTime.UtcNow.Ticks)&&(item.kind == "app" || item.newCampaign || item.versionUpdate); }
        NoticeState Copy()
        {
            var copy = Data.Json.Deserialize<NoticeState>(Data.Json.Serialize(state));
            copy.snapshots = new Dictionary<string, string>(copy.snapshots, StringComparer.OrdinalIgnoreCase);
            copy.versions = new Dictionary<string, string>(copy.versions, StringComparer.OrdinalIgnoreCase);
            return copy;
        }
        void Save(NoticeState next)
        {
            next.items = next.items.Where(item=>!Expired(item,DateTime.UtcNow.Ticks)).Take(100).ToList();
            stateProof=ResetOwnedArtifact.WriteBoundJson(path,next,"notice",stateProof);
            state = next;
        }
        static void Put(NoticeState next, HangarNotice item)
        {
            string identity=item.key+"|"+(item.version??"");long first;
            if(!next.firstSeenUtcTicks.TryGetValue(identity,out first))
                next.firstSeenUtcTicks[identity]=first=DateTime.UtcNow.Ticks;
            item.createdUtcTicks=first;
            next.items.RemoveAll(old => old.key == item.key);
            next.items.Insert(0, item);
        }
        public static string Short(string text, int limit)
        {
            string value = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return value.Length <= limit ? value : value.Substring(0, limit - 1) + "…";
        }
        public static string DisplaySummary(HangarNotice item)
        {
            string text = item.summary ?? "";
            string prefix = (item.version ?? "") + " · ";
            if (!String.IsNullOrWhiteSpace(item.version) && text.StartsWith(prefix, StringComparison.Ordinal))
                text = text.Substring(prefix.Length);
            foreach (string suffix in new[] { " · 눌러서 상세 보기", " · 눌러서 업데이트 확인" })
                if (text.EndsWith(suffix, StringComparison.Ordinal)) text = text.Substring(0, text.Length - suffix.Length);
            return item.kind=="app" ? UserFacingAppNotes(text) : item.versionUpdate ? PatchNotesOnly(text) : text.Trim();
        }
        // Never turn internal build/QA logs into public release claims. Only
        // surface release-supplied player-facing changes; do not fabricate any.
        public static string UserFacingAppNotes(string notes)
        {
            if(String.IsNullOrWhiteSpace(notes))return "사용자 변경 내역이 등록되지 않았습니다.";
            var lines=Regex.Split(notes, @"\r?\n|(?<=\.)\s*;\s*")
                .Select(s=>Regex.Replace(s, @"^\s*(?:[-*•]|\d+[.)])\s*", "").Trim())
                .Where(s=>s.Length>0)
                .Where(s=>!Regex.IsMatch(s,
                    @"\b(?:CASE\s*\d+|SHA[- ]?256|fixture|regression|dev(?:elopment)?\b|QA\b|CI\b|commit\b|build\b|compiler|hotfix-test|internal\b|git\b|pass\b|debug\b|manifest\b|checksum\b|trace\b|script\b|API\b|patch[_-]?file)\b|테스트\s*(?:완료|통과|용)|개발\s*(?:용|내부|중)|빌드\s*(?:완료|번호)|내부\s*(?:작업|구조|로직|개선)",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                .Where(s=>!Regex.IsMatch(s,@"^[A-Za-z]:\\|[/\\][^ ]+\.(?:cs|js|json|exe|dll)\b"))
                .Select(s=>Regex.Replace(s,@"\s+"," ").Trim())
                .Where(s=>s.Length>=8)
                .Take(3).ToArray();
            return lines.Length==0?"사용자 변경 내역이 등록되지 않았습니다.":
                Short(String.Join(" · ",lines),220);
        }
        public static string PatchNotesOnly(string source)
        {
            string text = (source ?? "").Trim();
            if (text.Length == 0) return "변경 내역이 제공되지 않았습니다.";
            // Catalogue update notes may include an automated deployment log
            // before the actual changelog. Keep the changelog, never the log.
            var heading = Regex.Match(text,
                @"(?:변경\s*사항|변경\s*내용|패치\s*내역|패치\s*노트|업데이트\s*내용)\s*[:：]\s*",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (heading.Success) text = text.Substring(heading.Index + heading.Length);
            else if (Regex.IsMatch(text, @"^\s*(?:\d+\s*)?자동\s*확인\s*\(", RegexOptions.CultureInvariant) ||
                     text.Contains("배포 자료에서") || text.Contains("새 버전의 배포 파일을 반영했습니다"))
                return "변경 내역이 제공되지 않았습니다.";
            text = Regex.Replace(text, @"\s+", " ").Trim().TrimStart('·', '-', ' ', ':', '：').Trim();
            return text.Length == 0 ? "변경 내역이 제공되지 않았습니다." : text;
        }
        public void ObserveSite(IEnumerable<Campaign> source)
        {
            var next = Copy();
            var snapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in source)
            {
                string previous;
                bool existed = state.snapshots.ContainsKey(item.id);
                bool changed = state.versions.TryGetValue(item.id, out previous) &&
                    !String.IsNullOrWhiteSpace(previous) && !String.IsNullOrWhiteSpace(item.version) &&
                    !Catalogue.SameVersion(previous, item.version);
                snapshots.Add(item.id, item.version ?? "");
                versions.Add(item.id, item.version ?? "");
                if (state.initialized && (!existed || changed))
                {
                    string reason = !existed ? "새로운 모드" : "모드 업데이트";
                    string description = !existed ? item.summary : PatchNotesOnly(item.updateNote);
                    Put(next, new HangarNotice {
                        key = "site:" + item.id.ToLowerInvariant(), kind = "site", campaignId = item.id,
                        newCampaign = !existed, versionUpdate = existed,
                        version = item.version, unread = true, title = reason + " · " + item.name,
                        summary = String.IsNullOrWhiteSpace(description) ?
                            (!existed ? "새로운 모드가 등록됐습니다." : "변경 내역이 제공되지 않았습니다.") : Short(description, 220)
                    });
                }
            }
            next.snapshots = snapshots; next.versions = versions; next.initialized = true;
            next.items.RemoveAll(item => item.kind == "site" && !snapshots.ContainsKey(item.campaignId));
            Save(next);
        }
        public void ObserveApp(AppRelease release)
        {
            var next = Copy();
            bool newer = release != null && AppUpdate.IsNewer(release);
            string key = newer ? "app:" + release.version : null;
            next.items.RemoveAll(item => item.kind == "app" && item.key != key);
            if (newer && !next.items.Any(item => item.key == key))
                Put(next, new HangarNotice {
                    key = key, kind = "app", version = release.version, unread = true,
                    title = "격납고 업데이트",
                    summary = UserFacingAppNotes(release.notes)
                });
            Save(next);
        }
        public bool IsNewCampaign(string id)
        {
            return state.items.Any(item => item.kind == "site" && item.newCampaign && item.unread && VisibleNotice(item) &&
                String.Equals(item.campaignId, id, StringComparison.OrdinalIgnoreCase));
        }
        public void MarkCampaignViewed(string id)
        {
            if (!state.items.Any(item => item.kind == "site" && item.unread &&
                String.Equals(item.campaignId, id, StringComparison.OrdinalIgnoreCase))) return;
            var next = Copy();
            foreach (var item in next.items.Where(item => item.kind == "site" &&
                String.Equals(item.campaignId, id, StringComparison.OrdinalIgnoreCase))) item.unread = false;
            Save(next);
        }
        public void MarkViewed()
        {
            if (UnreadCount == 0) return;
            var next = Copy();
            foreach (var item in next.items) item.unread = false;
            Save(next);
        }
    }
    public sealed class NotificationButton : MetalButton
    {
        int unread;
        public int UnreadCount
        {
            get { return unread; }
            set { unread = value; AccessibleName = "알림 · 읽지 않은 소식 " + value + "개"; Invalidate(); }
        }
        public NotificationButton()
        {
            Text = ""; Size = new Size(52, 48); AccessibleName = "알림 · 읽지 않은 소식 0개";
            Cursor = Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int x = (Width - 22) / 2, y = (Height - 26) / 2;
            using (var pen = new Pen(Enabled ? GlassTheme.Text : GlassTheme.Muted, 2))
            using (var shape = new GraphicsPath())
            {
                shape.AddArc(x + 3, y + 4, 16, 16, 180, 180);
                shape.AddLine(x + 19, y + 12, x + 19, y + 19);
                shape.AddLine(x + 19, y + 19, x + 22, y + 22);
                shape.AddLine(x + 22, y + 22, x, y + 22);
                shape.AddLine(x, y + 22, x + 3, y + 19);
                shape.CloseFigure();
                e.Graphics.DrawPath(pen, shape);
                e.Graphics.DrawArc(pen, x + 8, y + 21, 6, 5, 0, 180);
                e.Graphics.DrawLine(pen, x + 11, y + 1, x + 11, y + 4);
            }
            if (unread > 0)
                using (var red = new SolidBrush(Color.FromArgb(240, 65, 70)))
                    e.Graphics.FillEllipse(red, Width - 18, 6, 10, 10);
        }
    }
    public sealed class NotificationDialog : ThemeForm
    {
        readonly ListBox list = new ListBox();
        readonly Label empty = new Label();
        readonly List<HangarNotice> items;
        readonly MetalButton[] tabs = new MetalButton[3];
        readonly Font small;
        readonly Func<string, System.Threading.Tasks.Task<Image>> thumbnailLoader;
        readonly Dictionary<string, Bitmap> thumbnailCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly string[] titles = { "새로운 모드", "모드 업데이트", "격납고 업데이트" };
        int category;
        bool filling;
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public HangarNotice SelectedNotice { get; private set; }
        public NotificationDialog(IEnumerable<HangarNotice> source) : this(source,null) {}
        public NotificationDialog(IEnumerable<HangarNotice> source,
            Func<string, System.Threading.Tasks.Task<Image>> thumbnailLoader,bool ownsThumbnails=false)
        {
            Text = "새 소식"; ClientSize = new Size(720, 510); MinimumSize = new Size(540, 350);
            small = new Font(Font.FontFamily, 10f);
            Disposed += delegate { small.Dispose(); };
            items = source.Where(NotificationFeed.VisibleNotice).ToList();
            this.thumbnailLoader = thumbnailLoader;
            Disposed += delegate { foreach(var thumb in thumbnailCache.Values)thumb.Dispose(); thumbnailCache.Clear(); };
            Shown += async delegate {
                if(this.thumbnailLoader==null)return;
                foreach(var id in items.Where(x=>x.kind=="site" && !String.IsNullOrWhiteSpace(x.campaignId))
                    .Select(x=>x.campaignId).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if(IsDisposed||Disposing)break;
                    Image loaded=null;
                    try {
                        loaded=await this.thumbnailLoader(id);
                        if(loaded==null || IsDisposed || Disposing)continue;
                        Bitmap previous;
                        var copy=ThumbnailStore.CopyForDisplay(loaded,new Size(224,148));
                        if(thumbnailCache.TryGetValue(id,out previous))previous.Dispose();
                        thumbnailCache[id]=copy;
                        list.Invalidate();
                    } catch(Exception error) { System.Diagnostics.Trace.WriteLine("Notice thumbnail: "+error.Message); }
                    finally { if(ownsThumbnails&&loaded!=null)loaded.Dispose(); }
                }
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(20) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            var categories = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            for (int i = 0; i < tabs.Length; i++)
            {
                int selected = i;
                categories.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
                tabs[i] = new MetalButton { Text = titles[i], Dock = DockStyle.Fill, Margin = new Padding(2, 0, 2, 6), TabIndex = i,
                    Appearance = ButtonAppearance.Tab, Font = new Font("맑은 고딕", 11.25f, FontStyle.Bold),
                    CanvasColor = GlassTheme.Background, AccessibleName = titles[i] };
                var tab = tabs[i];
                tab.Disposed += delegate { tab.Font.Dispose(); };
                tabs[i].Click += delegate { category = selected; Fill(); };
                categories.Controls.Add(tabs[i], i, 0);
            }
            layout.Controls.Add(categories, 0, 0);
            list.Dock = DockStyle.Fill; list.BackColor = GlassTheme.Field; list.ForeColor = GlassTheme.Text;
            list.Font = Font; list.BorderStyle = BorderStyle.None; list.DrawMode = DrawMode.OwnerDrawVariable;
            list.IntegralHeight = false;
            list.MeasureItem += delegate(object sender, MeasureItemEventArgs e) {
                if (e.Index < 0 || e.Index >= list.Items.Count) return;
                int title, version, summary;
                var item=(HangarNotice)list.Items[e.Index];
                e.ItemHeight = ItemHeight(e.Graphics,item,TextWidth()-(item.kind=="site"?94:12),
                    out title,out version,out summary);
            };
            list.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                if (e.Index < 0 || e.Index >= list.Items.Count) return;
                var item = (HangarNotice)list.Items[e.Index];
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? GlassTheme.Surface :
                    e.Index%2==0 ? GlassTheme.Field : GlassTheme.Background))
                    e.Graphics.FillRectangle(fill, e.Bounds);
                // Only campaign announcements have a campaign thumbnail.
                // Hangar app release notes are full-width text, without a
                // fictitious "Hangar" cover or a blank image slot.
                if(item.kind=="site")
                {
                    var thumbRect=new Rectangle(e.Bounds.X+12,e.Bounds.Y+13,74,49);
                    Bitmap cover;
                    if(!String.IsNullOrWhiteSpace(item.campaignId) &&
                        thumbnailCache.TryGetValue(item.campaignId,out cover))
                        e.Graphics.DrawImage(cover,thumbRect);
                    else {
                        using(var shade=new SolidBrush(GlassTheme.Surface))e.Graphics.FillRectangle(shade,thumbRect);
                        using(var mark=new Font(Font.FontFamily,8,FontStyle.Bold))
                            TextRenderer.DrawText(e.Graphics,"캠페인",mark,thumbRect,
                                GlassTheme.Accent,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                    }
                    using(var stroke=new Pen(Color.FromArgb(112,GlassTheme.Accent)))
                        e.Graphics.DrawRectangle(stroke,thumbRect);
                }
                int title, version, summary, width=TextWidth()-(item.kind=="site"?94:12);
                ItemHeight(e.Graphics, item, width, out title, out version, out summary);
                int y = e.Bounds.Y + 10;
                int textX=e.Bounds.X+(item.kind=="site"?98:16);
                TextRenderer.DrawText(e.Graphics, item.title ?? "", Font, new Rectangle(textX, y, width, title),
                    item.unread ? GlassTheme.Accent : GlassTheme.Text, Flags);
                y += title + 6;
                if (version > 0)
                {
                    TextRenderer.DrawText(e.Graphics, "버전: " + item.version, small, new Rectangle(textX, y, width, version), GlassTheme.Text, Flags);
                    y += version + 6;
                }
                if (summary > 0)
                    TextRenderer.DrawText(e.Graphics, NotificationFeed.DisplaySummary(item), small,
                        new Rectangle(textX, y, width, summary), GlassTheme.Muted, Flags);
                // A separator between each independent update is essential at
                // both the default and larger user-selected font sizes.
                using(var rule=new Pen(Color.FromArgb(105,GlassTheme.Muted)))
                    e.Graphics.DrawLine(rule,e.Bounds.Left+12,e.Bounds.Bottom-1,e.Bounds.Right-12,e.Bounds.Bottom-1);
                e.DrawFocusRectangle();
            };
            list.SizeChanged += delegate { Fill(); };
            list.MouseClick += delegate(object sender, MouseEventArgs e) {
                int index = list.IndexFromPoint(e.Location);
                if (index >= 0) Choose(index);
            };
            list.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && list.SelectedIndex >= 0) { e.Handled = true; Choose(list.SelectedIndex); }
            };
            var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            empty.Dock = DockStyle.Fill; empty.ForeColor = GlassTheme.Muted; empty.TextAlign = ContentAlignment.MiddleCenter;
            body.Controls.Add(list); body.Controls.Add(empty); layout.Controls.Add(body, 0, 1);
            var close = new MetalButton { Text = "닫기", Dock = DockStyle.Right, Width = 110, DialogResult = DialogResult.Cancel };
            layout.Controls.Add(close, 0, 2); CancelButton = close;
            // This dialog originally had a native Windows title bar.  Keep its
            // current tabs, content and buttons while restoring that frame.
            Controls.Add(layout);
            int tabWidth = tabs.Max(tab => TextRenderer.MeasureText(tab.Text, tab.Font).Width + tab.Padding.Horizontal + 24);
            MinimumSize = new Size(Math.Max(MinimumSize.Width, tabWidth * 3 + 48), MinimumSize.Height);
            category = items.Count == 0 ? 0 : Category(items[0]);
            Fill();
        }
        static int Category(HangarNotice item) { return item.kind == "app" ? 2 : item.newCampaign ? 0 : 1; }
        int TextWidth() { return Math.Max(1, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 24); }
        int ItemHeight(Graphics graphics, HangarNotice item, int width, out int title, out int version, out int summary)
        {
            width=Math.Max(80,width);
            title = TextRenderer.MeasureText(graphics, item.title ?? "", Font, new Size(width, Int32.MaxValue), Flags).Height + 2;
            version = String.IsNullOrWhiteSpace(item.version) ? 0 :
                TextRenderer.MeasureText(graphics, "버전: " + item.version, small, new Size(width, Int32.MaxValue), Flags).Height + 2;
            string text = NotificationFeed.DisplaySummary(item);
            summary = text.Length == 0 ? 0 : TextRenderer.MeasureText(graphics, text, small, new Size(width, Int32.MaxValue), Flags).Height + 2;
            return Math.Max(80,10 + title + 6 + (version > 0 ? version + 6 : 0) + summary + 18);
        }
        void Fill()
        {
            if (filling) return;
            filling = true;
            try
            {
                string selected = list.SelectedItem == null ? null : ((HangarNotice)list.SelectedItem).key;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    list.Items.AddRange(items.Where(item => Category(item) == category).ToArray());
                    for (int i = 0; i < list.Items.Count; i++)
                        if (((HangarNotice)list.Items[i]).key == selected) list.SelectedIndex = i;
                    if (list.SelectedIndex < 0 && list.Items.Count > 0) list.SelectedIndex = 0;
                }
                finally { list.EndUpdate(); }
                list.AccessibleName = titles[category] + " 소식";
                list.Visible = list.Items.Count > 0;
                empty.Text = titles[category] + " 소식이 없습니다."; empty.Visible = list.Items.Count == 0;
                foreach (var tab in tabs) { tab.Primary = tab == tabs[category]; tab.Invalidate(); }
            }
            finally { filling = false; }
        }
        void Choose(int index)
        {
            SelectedNotice = (HangarNotice)list.Items[index]; DialogResult = DialogResult.OK;
        }
    }
}
