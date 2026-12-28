using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CampaignHangar
{
    public static class TwoAndTwoApplyMode
    {
        public const string None = "none";
        public const string New = "new";
        public const string Resume = "resume";
        public const string NoBulkBankMove = "no-bulk-bank-move";
        public static bool IsValid(string value)
        {
            return value == None || value == New || value == Resume ||
                value == NoBulkBankMove;
        }
        public static bool IsManaged(string value)
        {
            return value == New || value == Resume;
        }
    }
    public sealed class TwoAndTwoApplyPreference
    {
        public int version { get; set; }
        // User's next application choice (new is one-shot).
        public string nextMode { get; set; }
        // The last ACTUALLY applied mode is separate from a pending settings choice.
        public string appliedMode { get; set; }
        public bool hideRepeatWarning { get; set; }
        internal MoveJournalWriter.JournalProof predecessor;
        internal string boundPath;
    }
    public static class TwoAndTwoApplyOptions
    {
        public static string FileName(string root)
        {
            return Data.Under(root, "iiandii-application-options.json");
        }
        public static TwoAndTwoApplyPreference Default()
        {
            return new TwoAndTwoApplyPreference {
                version = 1, nextMode = TwoAndTwoApplyMode.None,
                appliedMode = TwoAndTwoApplyMode.None, hideRepeatWarning = false
            };
        }
        public static TwoAndTwoApplyPreference Load(string root)
        {
            string file = FileName(root);
            MoveJournalWriter.JournalProof proof;
            var state=Library.ReadBoundJson<TwoAndTwoApplyPreference>(file,1024*1024,out proof)??Default();
            if(state==null || state.version!=1 ||
                !TwoAndTwoApplyMode.IsValid(state.nextMode) ||
                !TwoAndTwoApplyMode.IsValid(state.appliedMode))
                throw new InvalidDataException("II&II 저장·적용 방식 설정이 올바르지 않습니다. 원본을 보존하고 설정을 확인하세요.");
            state.predecessor=proof;state.boundPath=file;return state;
        }
        public static bool ShowFirstChoice(TwoAndTwoApplyPreference state)
        {
            return state.nextMode == TwoAndTwoApplyMode.None;
        }
        public static bool ShowRepeatWarning(TwoAndTwoApplyPreference state)
        {
            return TwoAndTwoApplyMode.IsManaged(state.nextMode) && !state.hideRepeatWarning;
        }
        public static bool UseGeneralConfirmation(TwoAndTwoApplyPreference state,
            bool firstChoiceShown)
        {
            return state.nextMode == TwoAndTwoApplyMode.NoBulkBankMove && !firstChoiceShown;
        }
        public static bool UsesManagedBanks(TwoAndTwoApplyPreference state)
        {
            return TwoAndTwoApplyMode.IsManaged(state.nextMode);
        }
        // A managed II&II choice is not consent to an unreviewed bulk plan.
        // The ordinary Begin path rechecks the actual plan before any move.
        internal static string ManagedBankPlanMessage(BankSwitchPreview plan)
        {
            if(plan==null||plan.toCampaign!="two-and-two")
                throw new ArgumentException("투투 뱅크 이동 계획을 확인할 수 없습니다.");
            return "II&II 관리형 적용은 다른 캠페인의 뱅크도 별도 보관합니다.\n\n"+
                "현재 뱅크: "+plan.totalCount+"개\n"+
                "별도 보관: "+plan.moveCount+"개 (소속 미확인 "+plan.unknownCount+"개 포함 가능)\n"+
                "원위치 복원: "+plan.restoreCount+"개\n"+
                "원작 캠페인 보호: "+plan.blizzardProtectedCount+"개\n"+
                "이동 후 예상 현재 뱅크: "+plan.remainingAfter+"개\n"+
                (plan.unavailableCount>0?"외부 보관 등 확인 불가: "+plan.unavailableCount+"개 (변경하지 않음)\n":"")+
                "\n게임이 완전히 종료된 상태에서 전체 Banks ZIP 백업 및 SHA-256 확인 후에만 이동합니다. "+
                "계획이 변경되거나 복원에 실패하면 관리형 적용을 중단합니다. 기존 충돌 파일을 임의로 덮어쓰지 않습니다.\n\n"+
                "위 계획을 확인했을 때만 백업 후 보관·복원을 선택하세요. 취소하면 이 계획을 실행하지 않습니다.";
        }
        internal static string ManagedBankFailure(BankSwitchPreview plan,bool moved,string warning)
        {
            if(plan==null)
                return String.IsNullOrWhiteSpace(warning)?"뱅크 이동 계획을 확인하지 못했습니다.":warning;
            if(!String.IsNullOrWhiteSpace(warning))return warning;
            if(plan.HasChanges&&!moved)return "확인한 뱅크 보관·복원 계획이 실행되지 않았습니다.";
            return null;
        }
        public static bool WasAppliedWithoutBulkMoves(TwoAndTwoApplyPreference state)
        {
            return state.appliedMode == TwoAndTwoApplyMode.NoBulkBankMove;
        }
        // A user's "previously played" answer is not proof of existing
        // progress. Accept explicitly owned, readable current Banks or
        // SHA-verified stored Banks awaiting the normal managed restore.
        // No ownership guessing, unresolved transaction, or conflict is allowed.
        public static bool HasVerifiedResumeBank(string storage,string documents)
        {
            if(BankPlacement.HasPending(storage))return false;
            var audit=UnlinkedBanks.AuditConnection(storage,documents,"two-and-two");
            return audit.recorded>0 &&
                audit.invalid==0 && audit.missing==0 &&
                audit.unreadable==0 && audit.duplicate==0 &&
                audit.available+audit.stashed==audit.recorded;
        }
        public static bool SkipBulkOnTransition(string from,string to,
            TwoAndTwoApplyPreference state,bool targetRequestedNoBulk)
        {
            return (to=="two-and-two" && targetRequestedNoBulk) ||
                (from=="two-and-two" && WasAppliedWithoutBulkMoves(state));
        }
        public static TwoAndTwoApplyPreference Choose(TwoAndTwoApplyPreference old,
            string selected)
        {
            if(old==null || !TwoAndTwoApplyMode.IsValid(selected) ||
                selected==TwoAndTwoApplyMode.None)
                throw new ArgumentException("II&II 적용 방식 선택이 없습니다.");
            return new TwoAndTwoApplyPreference { version=1,nextMode=selected,
                appliedMode=old.appliedMode,hideRepeatWarning=false,
                predecessor=old.predecessor,boundPath=old.boundPath };
        }
        public static TwoAndTwoApplyPreference Applied(
            TwoAndTwoApplyPreference requested,string selected,bool hideReminder)
        {
            if(requested==null || !TwoAndTwoApplyMode.IsValid(selected) ||
                selected==TwoAndTwoApplyMode.None)
                throw new ArgumentException("확정할 II&II 적용 방식이 없습니다.");
            return new TwoAndTwoApplyPreference {
                version=1,
                // One-time Bank isolation selection, NOT an in-game New Game
                // command. Reapply with existing current Banks next time.
                nextMode=selected==TwoAndTwoApplyMode.New ?
                    TwoAndTwoApplyMode.Resume : selected,
                appliedMode=selected,
                hideRepeatWarning=hideReminder,
                predecessor=requested.predecessor,boundPath=requested.boundPath
            };
        }
        internal static void RequireCurrent(string root,TwoAndTwoApplyPreference state)
        {
            string file=FileName(root);
            if(state==null||(state.boundPath!=null&&!String.Equals(state.boundPath,file,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("II&II preference belongs to another storage.");
            Library.RequireOptionalStateProof(file,state.predecessor);
        }
        public static void Save(string root,TwoAndTwoApplyPreference state)
        {
            if(state==null || state.version!=1 ||
                !TwoAndTwoApplyMode.IsValid(state.nextMode) ||
                !TwoAndTwoApplyMode.IsValid(state.appliedMode))
                throw new InvalidDataException("II&II 적용 방식이 유효하지 않습니다.");
            RequireCurrent(root,state);
            state.predecessor=Library.WriteBoundJson(FileName(root),state,state.predecessor);
            state.boundPath=FileName(root);
        }
    }
    // Step 1: Bank backup choice. Step 2 (only if backup selected): whether
    // the player has EVER played II&II, not the previously active CCM.
    // This is deliberate user choice even when generic warnings are disabled.
    public sealed class TwoAndTwoBackupChoiceDialog : ThemeForm
    {
        readonly MetalButton noBackup, withBackup, cancel;
        public bool UseBankBackup { get; private set; }

        static Label LabelText(string value,float size,FontStyle weight,Color color)
        {
            return new Label {
                Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false,AutoEllipsis=false,
                BackColor=Color.Transparent,Text=value,Font=new Font("맑은 고딕",size,weight),
                ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,
                Margin=Padding.Empty,Padding=new Padding(9,5,9,5)
            };
        }
        static Size MeasureBankText(Control control,int width,TextFormatFlags flags)
        {
            using(var graphics=control.CreateGraphics()) {
                var measured=TextRenderer.MeasureText(graphics,control.Text,control.Font,
                    new Size(Math.Max(1,width),Int32.MaxValue),flags);
                return measured;
            }
        }
        public TwoAndTwoBackupChoiceDialog()
        {
            Text="II&II 뱅크 백업 방식 선택";
            ClientSize=new Size(800,530);MinimumSize=new Size(320,220);
            ShowIcon=false;ShowInTaskbar=false;KeyPreview=true;
            FormBorderStyle=FormBorderStyle.None;BackColor=GlassTheme.Background;
            StartPosition=FormStartPosition.CenterParent;
            GlassTheme.RoundWindow(this,18);
            var footer=new Panel {Dock=DockStyle.Bottom,Height=68,
                BackColor=Color.Transparent,Padding=new Padding(16,8,16,12)};
            cancel=new MetalButton {Text="취소",DialogResult=DialogResult.Cancel,
                AccessibleName="투투 적용 취소",Dock=DockStyle.Right,Width=140,
                Margin=Padding.Empty};
            footer.Controls.Add(cancel);
            var body=new Panel {Name="twoAndTwoBankTextScroll",Dock=DockStyle.Fill,
                AutoScroll=true,BackColor=Color.Transparent,Padding=new Padding(16,12,16,8)};
            var layout=new TableLayoutPanel {Name="twoAndTwoBankTextLayout",Dock=DockStyle.Top,
                AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                RowCount=4,ColumnCount=1,BackColor=Color.Transparent,Margin=Padding.Empty};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<4;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading=LabelText("◆  투투(II&II) Bank 적용 방식",16,FontStyle.Bold,GlassTheme.Accent);
            heading.Name="twoAndTwoBankHeading";layout.Controls.Add(heading,0,0);
            var intro=LabelText("투투 Bank 백업 방식을 선택하세요.",10.7f,FontStyle.Bold,GlassTheme.Text);
            intro.Name="twoAndTwoBankIntro";intro.Margin=new Padding(0,6,0,6);
            layout.Controls.Add(intro,0,1);
            noBackup=new MetalButton {Text="뱅크 백업 없이 진행",
                AccessibleName="뱅크 백업 없이 진행",Dock=DockStyle.Fill,WrapText=true,
                Font=new Font("맑은 고딕",10.8f,FontStyle.Bold),Margin=Padding.Empty};
            withBackup=new MetalButton {Text="뱅크 백업 적용",
                AccessibleName="뱅크 백업 적용",Primary=true,Dock=DockStyle.Fill,WrapText=true,
                Font=new Font("맑은 고딕",11,FontStyle.Bold),Margin=Padding.Empty};
            var noText=LabelText("제작자 권장사항 아님. 모드 플레이 중 오류가 날 수 있음",
                9.65f,FontStyle.Regular,GlassTheme.Text);noText.Name="twoAndTwoNoBankDescription";
            var yesText=LabelText("제작자 권장사항. 모든 SC2 Bank를 백업하므로 투투 적용 중 다른 아케이드·협동전 등을 플레이하려면 투투 적용을 해제할 것",
                9.5f,FontStyle.Regular,GlassTheme.Text);yesText.Name="twoAndTwoBankDescription";
            Func<MetalButton,Label,TableLayoutPanel> card=(button,description)=>{
                var panel=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,
                    AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=2,
                    BackColor=GlassTheme.Field,Padding=new Padding(10),Margin=new Padding(0,6,0,6)};
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                // Opaque card text avoids transparent-label sibling repaint erasing glyphs.
                description.BackColor=GlassTheme.Field;
                panel.Controls.Add(button,0,0);panel.Controls.Add(description,0,1);return panel;
            };
            var noLine=card(noBackup,noText);var yesLine=card(withBackup,yesText);
            layout.Controls.Add(noLine,0,2);layout.Controls.Add(yesLine,0,3);
            body.Controls.Add(layout);Controls.Add(body);Controls.Add(footer);
            bool reflowing=false;
            Action reflow=delegate {
                if(reflowing||body.ClientSize.Width<1)return;reflowing=true;
                try {
                    int width=Math.Max(100,body.ClientSize.Width-body.Padding.Horizontal-
                        SystemInformation.VerticalScrollBarWidth);
                    layout.Width=width;
                    heading.MaximumSize=intro.MaximumSize=new Size(width,0);
                    noText.MaximumSize=yesText.MaximumSize=new Size(Math.Max(80,width-20),0);
                    footer.Height=Math.Max(68,MeasureBankText(cancel,cancel.Width-18,TextFormatFlags.NoPrefix).Height+32);
                    layout.PerformLayout();noLine.PerformLayout();yesLine.PerformLayout();
                    noBackup.MinimumSize=new Size(0,Math.Max(48,MeasureBankText(noBackup,noBackup.ClientSize.Width-18,
                        TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+20));
                    withBackup.MinimumSize=new Size(0,Math.Max(48,MeasureBankText(withBackup,withBackup.ClientSize.Width-18,
                        TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+20));
                    layout.PerformLayout();
                    // Native Label preferred height can round down at large
                    // font/DPI sizes. Reserve measured wrapped text plus padding.
                    foreach(var label in new[]{heading,intro,noText,yesText})
                    {
                        int textWidth=Math.Max(1,label.ClientSize.Width-label.Padding.Horizontal);
                        int textHeight=MeasureBankText(label,textWidth,TextFormatFlags.WordBreak|
                            TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix).Height;
                        label.MinimumSize=new Size(0,textHeight+label.Padding.Vertical+4);
                    }
                    layout.PerformLayout();
                } finally {reflowing=false;}
            };
            Layout+=delegate {reflow();};
            body.ClientSizeChanged+=delegate {reflow();};
            foreach(var label in new[]{heading,intro,noText,yesText})label.FontChanged+=delegate {reflow();};
            noBackup.FontChanged+=delegate {reflow();};withBackup.FontChanged+=delegate {reflow();};
            noBackup.SizeChanged+=delegate {reflow();};withBackup.SizeChanged+=delegate {reflow();};
            cancel.FontChanged+=delegate {reflow();};
            noBackup.Click+=delegate {UseBankBackup=false;DialogResult=DialogResult.OK;};
            withBackup.Click+=delegate {UseBankBackup=true;DialogResult=DialogResult.OK;};
            AcceptButton=cancel;CancelButton=cancel;
            Shown+=delegate {
                if(Owner!=null) {
                    var work=Screen.FromControl(Owner).WorkingArea;
                    MinimumSize=new Size(Math.Min(320,work.Width),Math.Min(220,work.Height));
                    var desired=new Size(Math.Min(800,Math.Max(320,Owner.Width-32)),530);
                    Bounds=AppDialog.VisibleDialogBounds(Owner.Bounds,desired,work);
                }
                reflow();cancel.Focus();
            };
            reflow();
        }
    }

    // Step 2: only shown after the player explicitly chose Bank backup.
    public sealed class TwoAndTwoApplicationDialog : ThemeForm
    {
        readonly bool introduction;
        readonly MetalButton cancelButton;
        readonly MetalButton[] options;
        readonly GlassCheckBox suppressRepeat;
        public string SelectedMode { get; private set; }
        public bool DoNotShowRepeatWarning
        {
            get { return !introduction && suppressRepeat.Checked; }
        }
        static Label TextLabel(string value,float size,FontStyle weight,
            Color color,ContentAlignment align)
        {
            return new Label {
                Text=value,AutoSize=false,TextAlign=align,Dock=DockStyle.Fill,
                BackColor=Color.Transparent,ForeColor=color,
                Font=new Font("맑은 고딕",size,weight),Margin=Padding.Empty
            };
        }
        public TwoAndTwoApplicationDialog(bool first)
        {
            introduction=first;
            SelectedMode=TwoAndTwoApplyMode.None;
            Text=first?"투투 플레이 기록 선택":"투투 적용 안내";
            ClientSize=first?new Size(900,420):new Size(650,315);
            MinimumSize=Size;
            MaximumSize=Size;
            Padding=new Padding(20);
            ShowInTaskbar=false;ShowIcon=false;KeyPreview=true;
            FormBorderStyle=FormBorderStyle.None;
            BackColor=GlassTheme.Background;
            GlassTheme.RoundWindow(this,18);
            var root=new TableLayoutPanel { Dock=DockStyle.Fill,
                ColumnCount=1,RowCount=3,Margin=Padding.Empty,
                BackColor=Color.Transparent };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute,56));
            root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute,73));
            Controls.Add(root);
            var header=new TableLayoutPanel { Dock=DockStyle.Fill,
                ColumnCount=2,RowCount=1,Margin=Padding.Empty,
                BackColor=Color.Transparent };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,44));
            header.Controls.Add(TextLabel("◆  "+Text,16,FontStyle.Bold,
                GlassTheme.Accent,ContentAlignment.MiddleLeft),0,0);
            var close=new MetalButton {Text="",IconName="close",
                DialogResult=DialogResult.Cancel,AccessibleName="II&II 적용 취소",
                Dock=DockStyle.Fill,Margin=new Padding(6,5,0,7)};
            header.Controls.Add(close,1,0);
            root.Controls.Add(header,0,0);
            var panel=new MetalPanel { Dock=DockStyle.Fill,
                Margin=new Padding(0,6,0,0),Padding=new Padding(21),
                BackColor=GlassTheme.Surface };
            root.Controls.Add(panel,0,1);
            var content=new TableLayoutPanel { Dock=DockStyle.Fill,
                ColumnCount=1,RowCount=first?3:1,
                BackColor=Color.Transparent,Margin=Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            panel.Controls.Add(content);
            var notice=TextLabel(
                first ? "투투를 이전에 플레이한 적이 있나요?" :
                    "투투 적용 중 다른 아케이드·협동전 등을 플레이하려면\n투투 적용을 먼저 해제하세요.",
                first?11.25f:11f,FontStyle.Bold,GlassTheme.Text,
                ContentAlignment.MiddleLeft);
            notice.Padding=new Padding(12,5,12,5);
            notice.BackColor=GlassTheme.Field;
            if(first)
            {
                content.RowStyles.Add(new RowStyle(SizeType.Absolute,50));
                content.Controls.Add(notice,0,0);
                options=new MetalButton[2];
                string[] names={
                    "처음 플레이","이전 플레이 기록 있음"
                };
                string[] details={
                    "처음 시작. 투투 진입 후 새 Bank 확인",
                    "이 선택만으로 기록 존재가 증명되지는 않습니다. 적용 전 Bank 상태를 확인합니다."
                };
                string[] choices={
                    TwoAndTwoApplyMode.New,TwoAndTwoApplyMode.Resume
                };
                for(int i=0;i<2;i++)
                {
                    content.RowStyles.Add(new RowStyle(SizeType.Absolute,76));
                    var line=new TableLayoutPanel { Dock=DockStyle.Fill,
                        ColumnCount=2,RowCount=1,Margin=new Padding(0,0,0,7),
                        BackColor=GlassTheme.Field,Padding=new Padding(10,6,12,6) };
                    line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,310));
                    line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                    var action=new MetalButton {
                        Text=names[i],Primary=(i==1),Dock=DockStyle.Fill,
                        Font=new Font("맑은 고딕",11,FontStyle.Bold),
                        AccessibleName=names[i],Margin=new Padding(0,1,13,1)
                    };
                    string picked=choices[i];
                    action.Click+=delegate { SelectedMode=picked;DialogResult=DialogResult.OK; };
                    options[i]=action;
                    line.Controls.Add(action,0,0);
                    var description=TextLabel(details[i],9.75f,
                        FontStyle.Regular,GlassTheme.Text,ContentAlignment.MiddleLeft);
                    line.Controls.Add(description,1,0);
                    content.Controls.Add(line,0,i+1);
                }
            }
            else
            {
                content.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                content.Controls.Add(notice,0,0);
                options=new MetalButton[1];
            }
            var footer=new TableLayoutPanel { Dock=DockStyle.Fill,
                ColumnCount=3,RowCount=1,BackColor=Color.Transparent,
                Margin=Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));
            root.Controls.Add(footer,0,2);
            suppressRepeat=new GlassCheckBox {
                Text="다시 보지 않기",AutoSize=false,Dock=DockStyle.Fill,
                Font=new Font("맑은 고딕",10),AccessibleName="II&II 반복 안내 다시 보지 않기",
                Visible=!first,Margin=new Padding(4,13,4,0)
            };
            footer.Controls.Add(suppressRepeat,0,0);
            cancelButton=new MetalButton {
                Text="취소",DialogResult=DialogResult.Cancel,Dock=DockStyle.Fill,
                Margin=new Padding(6,13,8,8),AccessibleName="적용 취소"
            };
            footer.Controls.Add(cancelButton,1,0);
            if(!first)
            {
                var accept=new MetalButton {
                    Text="II&II 적용",Primary=true,Dock=DockStyle.Fill,
                    Margin=new Padding(0,13,0,8),AccessibleName="II&II 적용"
                };
                accept.Click+=delegate {
                    SelectedMode=TwoAndTwoApplyMode.Resume;DialogResult=DialogResult.OK;
                };
                options[0]=accept;
                footer.Controls.Add(accept,2,0);
            }
            CancelButton=cancelButton;
            AcceptButton=cancelButton;
            Shown+=delegate {cancelButton.Focus();};
        }
    }
}
