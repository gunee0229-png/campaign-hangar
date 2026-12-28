using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CampaignHangar
{
    // Shared owner-drawn checklist for both manual Bank ownership screens.
    // Click toggles one row; hold the left mouse button and drag to apply
    // that same checked/unchecked state to a contiguous range. Ctrl+A/D
    // selects/clears the visible list without changing ownership on disk.
    internal sealed class BankCheckedListBox : CheckedListBox
    {
        bool dragging;
        bool dragChecked;
        int dragAnchor=-1,dragLast=-1,selectionAnchor=-1;
        internal BankCheckedListBox()
        {
            CheckOnClick=true;
            IntegralHeight=false;
            DrawMode=DrawMode.OwnerDrawFixed;
            ItemHeight=35;
            BorderStyle=BorderStyle.None;
            HorizontalScrollbar=true;
            BackColor=GlassTheme.Field;
            ForeColor=GlassTheme.Text;
            Font=new Font("맑은 고딕",10.2f);
            SetStyle(ControlStyles.OptimizedDoubleBuffer,true);
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if(e.Index<0 || e.Index>=Items.Count)return;
            bool selected=(e.State & DrawItemState.Selected)!=0;
            bool on=GetItemChecked(e.Index);
            var rect=e.Bounds;
            using(var fill=new SolidBrush(selected?
                Color.FromArgb(40,61,83):GlassTheme.Field))
                e.Graphics.FillRectangle(fill,rect);
            var square=new Rectangle(rect.X+10,rect.Y+(rect.Height-19)/2,19,19);
            using(var fill=new SolidBrush(on?GlassTheme.Accent:
                Color.FromArgb(30,39,56)))
            using(var pen=new Pen(on?GlassTheme.Accent:
                Color.FromArgb(101,118,145)))
            {
                e.Graphics.FillRectangle(fill,square);
                e.Graphics.DrawRectangle(pen,square);
            }
            if(on)
                using(var pen=new Pen(GlassTheme.Background,2f))
                {
                    e.Graphics.DrawLine(pen,square.X+4,square.Y+9,
                        square.X+8,square.Y+13);
                    e.Graphics.DrawLine(pen,square.X+8,square.Y+13,
                        square.X+15,square.Y+5);
                }
            TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,
                new Rectangle(rect.X+43,rect.Y+1,
                    Math.Max(20,rect.Width-50),rect.Height-2),
                GlassTheme.Text,TextFormatFlags.Left|
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
                TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            if((e.State & DrawItemState.Focus)!=0)
                ControlPaint.DrawFocusRectangle(e.Graphics,
                    Rectangle.Inflate(rect,-3,-2));
        }
        void MarkRange(int start,int end,bool check)
        {
            if(start<0 || end<0 || Items.Count==0)return;
            int first=Math.Max(0,Math.Min(start,end));
            int last=Math.Min(Items.Count-1,Math.Max(start,end));
            for(int index=first;index<=last;index++)
                if(GetItemChecked(index)!=check)SetItemChecked(index,check);
        }
        internal void CheckAllVisible(bool check)
        {
            BeginUpdate();
            try {MarkRange(0,Items.Count-1,check);}
            finally {EndUpdate();}
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            int index=e.Button==MouseButtons.Left?IndexFromPoint(e.Location):-1;
            bool shift=(ModifierKeys & Keys.Shift)==Keys.Shift;
            if(index>=0)
            {
                dragging=true;dragChecked=!GetItemChecked(index);
                dragAnchor=shift && selectionAnchor>=0?selectionAnchor:index;
                dragLast=index;
                if(!shift)selectionAnchor=index;
            }
            base.OnMouseDown(e);
            if(dragging)MarkRange(dragAnchor,dragLast,dragChecked);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(!dragging || (e.Button&MouseButtons.Left)==0)return;
            int index=IndexFromPoint(e.Location);
            if(index>=0 && index!=dragLast)
            {
                dragLast=index;
                MarkRange(dragAnchor,dragLast,dragChecked);
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if(dragging && e.Button==MouseButtons.Left)
            {
                int index=IndexFromPoint(e.Location);
                if(index>=0)dragLast=index;
                MarkRange(dragAnchor,dragLast,dragChecked);
                dragging=false;
            }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.Control && e.KeyCode==Keys.A)
            {
                CheckAllVisible(true);e.Handled=true;e.SuppressKeyPress=true;return;
            }
            if(e.Control && e.KeyCode==Keys.D)
            {
                CheckAllVisible(false);e.Handled=true;e.SuppressKeyPress=true;return;
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>
    /// Explicit manual owner registration only. Neither select-all nor drag
    /// itself modifies any Bank file or writes an ownership record.
    /// </summary>
    internal sealed class OutgoingBankOwnerDialog : ThemeForm
    {
        readonly BankCheckedListBox files;
        readonly List<UnlinkedBankEntry> candidates;
        readonly MetalButton accept;
        readonly Label countLabel;
        public string[] SelectedBanks
        {
            get
            {
                return files.CheckedItems.Cast<UnlinkedBankEntry>()
                    .Select(x=>x.relative).ToArray();
            }
        }
        internal OutgoingBankOwnerDialog(string campaign,
            IEnumerable<UnlinkedBankEntry> entries)
        {
            candidates=entries.OrderBy(x=>x.relative,
                StringComparer.OrdinalIgnoreCase).ToList();
            Text="Bank 수동 연결 · "+campaign;
            StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(1060,680);
            MinimumSize=new Size(880,550);
            FormBorderStyle=FormBorderStyle.None;
            BackColor=GlassTheme.Background;
            ShowInTaskbar=false;ShowIcon=false;KeyPreview=true;
            GlassTheme.RoundWindow(this,18);
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(22),
                ColumnCount=1,RowCount=5,BackColor=GlassTheme.Background};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,105));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,58));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,70));
            Controls.Add(layout);
            var header=new TableLayoutPanel {Dock=DockStyle.Fill,
                ColumnCount=2,BackColor=Color.Transparent};
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,50));
            header.Controls.Add(new Label {Text="◆  Bank 수동 소유권 연결 · "+campaign,
                Dock=DockStyle.Fill,ForeColor=GlassTheme.Accent,
                Font=new Font("맑은 고딕",16,FontStyle.Bold),
                TextAlign=ContentAlignment.MiddleLeft},0,0);
            var close=new MetalButton {IconName="close",DialogResult=DialogResult.Cancel,
                AccessibleName="Bank 수동 연결 취소",Dock=DockStyle.Fill};
            header.Controls.Add(close,1,0);
            layout.Controls.Add(header,0,0);
            layout.Controls.Add(new Label {Dock=DockStyle.Fill,
                Text="이 창은 파일 소유권을 직접 지정하는 수동 관리 화면입니다. 캠페인 변경 시 자동으로 연결하지 않습니다.\n"+
                     "파일명만으로 소유 캠페인이 확인되지는 않습니다. 실제 진행 파일이라고 확인한 항목만 체크하세요.\n"+
                     "선택만으로 파일이 바뀌지 않으며, 연결을 확정해도 Bank 파일은 이동·삭제하지 않습니다.",
                Font=new Font("맑은 고딕",10.5f),ForeColor=GlassTheme.Text,
                BackColor=GlassTheme.Field,Padding=new Padding(14,7,14,5),
                TextAlign=ContentAlignment.MiddleLeft},0,1);
            var tools=new FlowLayoutPanel {Dock=DockStyle.Fill,
                FlowDirection=FlowDirection.LeftToRight,WrapContents=false,
                BackColor=GlassTheme.Background,Padding=new Padding(0,4,0,4)};
            var selectAll=new MetalButton {Text="전체 선택",MinimumSize=new Size(150,43),
                AccessibleName="표시된 Bank 모두 체크",Margin=new Padding(0,0,8,0)};
            var clearAll=new MetalButton {Text="전체 해제",MinimumSize=new Size(150,43),
                AccessibleName="표시된 Bank 모두 체크 해제",Margin=new Padding(0,0,18,0)};
            countLabel=new Label {ForeColor=GlassTheme.Muted,
                AutoSize=true,Margin=new Padding(0,11,0,0),
                Text="전체 "+candidates.Count+"개 · 선택 0개 · 드래그로 범위 체크 가능"};
            tools.Controls.Add(selectAll);tools.Controls.Add(clearAll);
            tools.Controls.Add(countLabel);layout.Controls.Add(tools,0,2);
            files=new BankCheckedListBox {Dock=DockStyle.Fill,
                AccessibleName="확인되지 않은 Bank 소유권 수동 체크 목록"};
            files.DisplayMember="relative";
            foreach(var entry in candidates) files.Items.Add(entry,false);
            layout.Controls.Add(files,0,3);
            selectAll.Click+=delegate {files.CheckAllVisible(true);};
            clearAll.Click+=delegate {files.CheckAllVisible(false);};
            var actions=new FlowLayoutPanel {Dock=DockStyle.Fill,
                FlowDirection=FlowDirection.RightToLeft,WrapContents=false,
                BackColor=GlassTheme.Background,Padding=new Padding(0,12,0,0)};
            accept=new MetalButton {MinimumSize=new Size(220,48),
                Text="선택한 Bank 연결",Enabled=false,Primary=true,
                AccessibleName="선택한 Bank 연결 확정"};
            var skip=new MetalButton {MinimumSize=new Size(170,48),
                Text="닫기",DialogResult=DialogResult.Cancel};
            files.ItemCheck += (s,e)=>{
                int updated=files.CheckedItems.Count+
                    (e.NewValue==CheckState.Checked ? 1 :
                    e.CurrentValue==CheckState.Checked ? -1 : 0);
                accept.Enabled=updated>0;
                countLabel.Text="전체 "+candidates.Count+"개 · 선택 "+updated+
                    "개 · 드래그로 범위 체크 가능";
            };
            accept.Click += (s,e)=>{
                if(SelectedBanks.Length==0)return;
                DialogResult=DialogResult.OK;
                Close();
            };
            actions.Controls.Add(skip);
            actions.Controls.Add(accept);
            layout.Controls.Add(actions,0,4);
            AcceptButton=skip;
            CancelButton=skip;
        }
    }
}
