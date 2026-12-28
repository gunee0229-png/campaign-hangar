using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CampaignHangar
{
    public enum UnlinkedBankAction { None, Link, Archive, Restore }
    internal sealed class UnlinkedBankDialog : ThemeForm
    {
        sealed class Choice
        {
            public readonly string id;
            public readonly string name;
            public Choice(Campaign campaign) { id = campaign.id; name = campaign.name; }
            public override string ToString() { return name + " [" + id + "]"; }
        }
        sealed class DisplayBank
        {
            public readonly UnlinkedBankEntry entry;
            public DisplayBank(UnlinkedBankEntry item) { entry = item; }
            public override string ToString()
            {
                return entry.relative + " · " +
                    Math.Max(1, (entry.bytes + 1023) / 1024) + "KB · " +
                    CampaignBankNames.Category(entry);
            }
        }
        readonly List<UnlinkedBankEntry> unknown;
        readonly HashSet<string> checkedBanks =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly BankCheckedListBox fileList;
        readonly TextBox filter;
        readonly Label summary;
        readonly ComboBox campaigns;
        bool refreshing;
        public UnlinkedBankAction Action { get; private set; }
        public string[] SelectedBanks { get { return checkedBanks.OrderBy(s => s).ToArray(); } }
        public string CampaignId
        {
            get { return campaigns.SelectedItem is Choice ? ((Choice)campaigns.SelectedItem).id : null; }
        }
        static MetalButton MakeButton(string caption)
        {
            return new MetalButton { Text = caption, AutoSize = true, MinimumSize = new Size(150, 46),
                Padding = new Padding(10, 6, 10, 6), Margin = new Padding(6, 2, 6, 2),
                BackColor=GlassTheme.Background,ForeColor=GlassTheme.Text };
        }
        public UnlinkedBankDialog(IEnumerable<UnlinkedBankEntry> unlinked,
            IEnumerable<Campaign> installed)
        {
            unknown = unlinked.OrderBy(x => x.relative, StringComparer.OrdinalIgnoreCase).ToList();
            Text = "미연결 Bank 수동 관리";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1120, 780);
            MinimumSize = new Size(900, 635);
            Font = new Font("맑은 고딕", 10.5f);
            FormBorderStyle=FormBorderStyle.None;
            BackColor=GlassTheme.Background;
            ShowIcon=false;ShowInTaskbar=false;KeyPreview=true;
            GlassTheme.RoundWindow(this,18);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22),
                BackColor=GlassTheme.Background,ColumnCount = 1, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,58));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,97));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,57));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,74));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,70));
            Controls.Add(layout);
            var header=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,
                BackColor=Color.Transparent};
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,52));
            var heading=new Label {Dock=DockStyle.Fill,ForeColor=GlassTheme.Accent,
                TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("맑은 고딕",16,FontStyle.Bold),
                Text="◆  미연결 Bank 수동 관리"};
            header.Controls.Add(heading,0,0);
            var closeTop=new MetalButton {IconName="close",Dock=DockStyle.Fill,
                AccessibleName="수동 Bank 연결 창 닫기",DialogResult=DialogResult.Cancel};
            header.Controls.Add(closeTop,1,0);
            layout.Controls.Add(header,0,0);
            var hint = new Label { Dock = DockStyle.Fill,
                TextAlign=ContentAlignment.MiddleLeft,
                Padding=new Padding(14,8,14,7),BackColor=GlassTheme.Field,
                ForeColor=GlassTheme.Text,
                Text = "미연결 = 불필요한 Bank가 아닙니다. 자동 전환은 이 창을 띄우지 않습니다.\n" +
                    "블리자드 기본 진행 파일은 제외했습니다. 목록은 기본 선택 0개이며 소유 캠페인이 확인된 항목만 연결하세요.\n" +
                    "체크·드래그·전체 선택은 파일을 바꾸지 않습니다. 보관을 실행할 때는 검증 ZIP부터 생성합니다." };
            layout.Controls.Add(hint, 0, 1);
            var find = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
                WrapContents = false, FlowDirection = FlowDirection.LeftToRight,
                BackColor=GlassTheme.Background,Padding=new Padding(0,7,0,0)};
            filter = new TextBox { Width = 550, Margin = new Padding(0, 6, 12, 0),
                BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text,BorderStyle=BorderStyle.FixedSingle };
            filter.AccessibleName = "뱅크 경로/이름 필터";
            filter.TextChanged += delegate { Rebuild(); };
            summary = new Label { AutoSize = true, ForeColor=GlassTheme.Muted,
                Margin = new Padding(0, 10, 0, 0) };
            find.Controls.Add(filter);
            find.Controls.Add(summary);
            layout.Controls.Add(find, 0, 2);
            var selecting=new FlowLayoutPanel {Dock=DockStyle.Fill,
                FlowDirection=FlowDirection.LeftToRight,WrapContents=false,
                BackColor=GlassTheme.Background,Padding=new Padding(0,3,0,3)};
            var selectAll=MakeButton("표시 항목 전체 선택");
            var clearAll=MakeButton("표시 항목 전체 해제");
            selectAll.MinimumSize=new Size(198,44);
            clearAll.MinimumSize=new Size(198,44);
            selectAll.Click+=delegate {fileList.CheckAllVisible(true);};
            clearAll.Click+=delegate {fileList.CheckAllVisible(false);};
            selecting.Controls.Add(selectAll);selecting.Controls.Add(clearAll);
            selecting.Controls.Add(new Label {Text="드래그/Shift+클릭: 범위 체크 · Ctrl+A: 전체 선택",
                ForeColor=GlassTheme.Muted,AutoSize=true,
                Margin=new Padding(14,13,0,0)});
            layout.Controls.Add(selecting,0,3);
            fileList = new BankCheckedListBox {Dock=DockStyle.Fill};
            fileList.AccessibleName = "미연결 뱅크 개별 선택 목록";
            fileList.ItemCheck += delegate(object sender, ItemCheckEventArgs e) {
                if (refreshing || e.Index < 0 || e.Index >= fileList.Items.Count) return;
                var item = (DisplayBank)fileList.Items[e.Index];
                if (e.NewValue == CheckState.Checked) checkedBanks.Add(item.entry.relative);
                else checkedBanks.Remove(item.entry.relative);
                BeginInvoke(new Action(RefreshSummary));
            };
            layout.Controls.Add(fileList, 0, 4);
            var linking = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
                WrapContents = true, FlowDirection = FlowDirection.LeftToRight,
                BackColor=GlassTheme.Background,Margin = new Padding(0, 12, 0, 4) };
            linking.Controls.Add(new Label { Text = "선택한 뱅크를 연결할 설치 캠페인:",
                AutoSize = true,ForeColor=GlassTheme.Text,Margin = new Padding(0, 12, 10, 0) });
            campaigns = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 360, Margin = new Padding(0, 5, 10, 0),
                BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text,
                FlatStyle=FlatStyle.Flat };
            var campaignPicker=new MetalButton {Width=360,Height=43,
                Margin=new Padding(0,5,10,0),AccessibleName="Bank 소유 캠페인 선택",
                Font=new Font("맑은 고딕",10.2f)};
            foreach (var item in installed.Where(c => c != null &&
                !String.IsNullOrWhiteSpace(c.id)).GroupBy(c => c.id)
                .Select(g => g.First()).OrderBy(c => c.name))
                campaigns.Items.Add(new Choice(item));
            if (campaigns.Items.Count > 0) campaigns.SelectedIndex = 0;
            GlassTheme.BindChoiceButton(campaigns,campaignPicker);
            linking.Controls.Add(campaigns);
            linking.Controls.Add(campaignPicker);
            var link = MakeButton("선택한 뱅크 연결");
            link.Enabled = campaigns.Items.Count > 0;
            link.Click += delegate { Choose(UnlinkedBankAction.Link); };
            linking.Controls.Add(link);
            layout.Controls.Add(linking, 0, 5);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
                WrapContents = true, FlowDirection = FlowDirection.LeftToRight };
            var archive = MakeButton("선택 파일 안전 보관");
            archive.Click += delegate { Choose(UnlinkedBankAction.Archive); };
            var restore = MakeButton("기존 보관본 복원");
            restore.Click += delegate { Action = UnlinkedBankAction.Restore;
                DialogResult = DialogResult.OK; Close(); };
            var close = MakeButton("닫기");
            close.DialogResult = DialogResult.Cancel;
            actions.BackColor=GlassTheme.Background;
            actions.Controls.Add(archive);
            actions.Controls.Add(restore);
            actions.Controls.Add(close);
            AcceptButton = link;
            CancelButton = close;
            layout.Controls.Add(actions, 0, 6);
            Rebuild();
        }
        void Choose(UnlinkedBankAction action)
        {
            if (checkedBanks.Count == 0)
            {
                AppDialog.Info(this, "연결하거나 보관할 Bank를 선택해 주세요.",
                    "미연결 Bank 선택");
                return;
            }
            if (checkedBanks.Count > 2000)
            {
                AppDialog.Info(this, "한 번에 최대 2000개까지만 선택할 수 있습니다.",
                    "Bank 선택 개수 확인");
                return;
            }
            Action = action;
            DialogResult = DialogResult.OK;
            Close();
        }
        void RefreshSummary()
        {
            summary.Text = "전체 " + unknown.Count + "개 · 표시 " + fileList.Items.Count +
                "개 · 체크 " + checkedBanks.Count + "개";
        }
        void Rebuild()
        {
            if (fileList == null) return;
            refreshing = true;
            try
            {
                fileList.BeginUpdate();
                fileList.Items.Clear();
                string keyword = filter.Text.Trim();
                foreach (var item in unknown.Where(x =>
                    keyword.Length == 0 ||
                    x.relative.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    .Take(1000))
                {
                    var displayed = new DisplayBank(item);
                    fileList.Items.Add(displayed, checkedBanks.Contains(item.relative));
                }
            }
            finally
            {
                fileList.EndUpdate();
                refreshing = false;
            }
            RefreshSummary();
        }
    }
}
