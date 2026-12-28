using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace CampaignHangar
{
    internal enum BulkCleanupKind { ZipOnly, InactiveMods, AllMods, ResetData }

    // Scope selection is separate from the final, scope-specific confirmation.
    internal sealed class BulkCleanupDialog : ThemeForm
    {
        internal BulkCleanupKind Kind { get; private set; }
        internal static string TitleFor(BulkCleanupKind kind)
        {
            switch(kind)
            {
                case BulkCleanupKind.ZipOnly: return "ZIP만 삭제";
                case BulkCleanupKind.InactiveMods: return "적용 안 된 모드 삭제";
                case BulkCleanupKind.AllMods: return "모든 모드 삭제";
                case BulkCleanupKind.ResetData: return "격납고 모든 데이터 초기화";
                default: throw new ArgumentOutOfRangeException("kind");
            }
        }
        internal BulkCleanupDialog(Func<string> recoveryHistory=null)
        {
            Text="설치된 모든 모드 정리"; ClientSize=new Size(1040,740);
            MinimumSize=new Size(860,660); StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false; MinimizeBox=false; MaximizeBox=false;
            var surface=new Panel { Dock=DockStyle.Fill,Padding=new Padding(24),BackColor=GlassTheme.Background };
            var layout=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,BackColor=GlassTheme.Background };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,76));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
            var header=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty,BackColor=GlassTheme.Background};
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute,39));
            header.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            header.Controls.Add(new Label {Text="정리할 범위를 선택하세요",Dock=DockStyle.Fill,Margin=Padding.Empty,
                Font=new Font("맑은 고딕",29,FontStyle.Bold,GraphicsUnit.Pixel),ForeColor=GlassTheme.Text,TextAlign=ContentAlignment.MiddleLeft},0,0);
            header.Controls.Add(new Label {Text="필요한 항목만 정리할 수 있습니다.",Dock=DockStyle.Fill,Margin=Padding.Empty,
                Font=new Font("맑은 고딕",19,FontStyle.Regular,GraphicsUnit.Pixel),ForeColor=GlassTheme.Muted,TextAlign=ContentAlignment.TopLeft},0,1);
            layout.Controls.Add(header,0,0);
            var content=new TableLayoutPanel {ColumnCount=2,RowCount=2,BackColor=GlassTheme.Background,
                Margin=Padding.Empty,Padding=Padding.Empty,GrowStyle=TableLayoutPanelGrowStyle.FixedSize};
            for(int i=0;i<2;i++){
                content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                content.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            }
            string[] details={
                "격납고에서 받은 ZIP만 정리\n설치된 모드 유지",
                "적용하지 않은 보관 버전 정리\n현재 적용 모드·공유 모드 유지",
                "모드 적용 해제 및 보관본 삭제\nZIP·플레이 기록 유지",
                "모드·ZIP·설정·기록·캐시 정리\n원본·복구 자료 보호"
            };
            var kinds=new[]{BulkCleanupKind.ZipOnly,BulkCleanupKind.InactiveMods,BulkCleanupKind.AllMods,BulkCleanupKind.ResetData};
            for(int i=0;i<kinds.Length;i++)
            {
                var kind=kinds[i];
                var button=new BulkCleanupTile(kind,TitleFor(kind),details[i]) {
                    Dock=DockStyle.Fill,TabIndex=i,Margin=new Padding(i%2==0?0:7,i/2==0?0:7,i%2==0?7:0,i/2==0?7:0)};
                button.Click+=delegate {Kind=kind;DialogResult=DialogResult.OK;};
                content.Controls.Add(button,i%2,i/2);
            }
            var scroll=new Panel {Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty,BackColor=GlassTheme.Background};
            bool arranging=false;
            Action arrange=delegate {
                if(arranging)return;
                arranging=true;
                try {
                    // Use a fitted grid on normal displays. Only genuinely
                    // undersized work areas need scrollable overflow.
                    if(scroll.Width>=760&&scroll.Height>=380)
                    {
                        scroll.AutoScrollMinSize=Size.Empty;
                        scroll.AutoScroll=false;
                        content.Dock=DockStyle.Fill;
                    }
                    else
                    {
                        content.Dock=DockStyle.None;
                        content.Location=Point.Empty;
                        content.Size=new Size(Math.Max(760,scroll.Width-SystemInformation.VerticalScrollBarWidth),
                            Math.Max(380,scroll.Height-SystemInformation.HorizontalScrollBarHeight));
                        scroll.AutoScrollMinSize=content.Size;
                        scroll.AutoScroll=true;
                    }
                } finally {arranging=false;}
            };
            scroll.Controls.Add(content);layout.Controls.Add(scroll,0,1);scroll.SizeChanged+=delegate{arrange();};
            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=recoveryHistory==null?2:3,RowCount=1,Margin=Padding.Empty,Padding=new Padding(0,14,0,0)};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            if(recoveryHistory!=null)footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,152));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,112));
            footer.Controls.Add(new Label {Text="선택 후 삭제 대상을 다시 확인합니다.",Dock=DockStyle.Fill,Margin=Padding.Empty,
                Font=new Font("맑은 고딕",18,FontStyle.Regular,GraphicsUnit.Pixel),ForeColor=GlassTheme.Muted,TextAlign=ContentAlignment.MiddleLeft},0,0);
            var cancel=new MetalButton {Text="취소",DialogResult=DialogResult.Cancel,Dock=DockStyle.Fill,Margin=Padding.Empty,TabIndex=0,
                Font=new Font("맑은 고딕",19,FontStyle.Bold,GraphicsUnit.Pixel)};
            if(recoveryHistory!=null)
            {
                var history=new MetalButton {Text="복구 기록",AccessibleName="정리 복구 기록 보기",Dock=DockStyle.Fill,
                    Margin=new Padding(0,0,8,0),Font=new Font("맑은 고딕",19,FontStyle.Bold,GraphicsUnit.Pixel)};
                history.Click+=delegate {
                    try {
                        string message=recoveryHistory();
                        if(AppDialog.Confirm(this,message,"정리 복구 기록","기록 복사","닫기"))Clipboard.SetText(message);
                    }
                    catch(Exception error){AppDialog.Info(this,"복구 기록을 확인하지 못했습니다.\n"+error.Message,"복구 기록");}
                };
                footer.Controls.Add(history,1,0);
            }
            footer.Controls.Add(cancel,footer.ColumnCount-1,0);layout.Controls.Add(footer,0,2);
            CancelButton=cancel;AcceptButton=cancel;
            surface.Controls.Add(layout);Controls.Add(surface);
            Shown+=delegate {arrange();cancel.Focus();};
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var work=Screen.FromControl(Owner??this).WorkingArea;
            MinimumSize=new Size(Math.Min(MinimumSize.Width,work.Width),Math.Min(MinimumSize.Height,work.Height));
            Bounds=AppDialog.VisibleDialogBounds(Owner==null?work:Owner.Bounds,Size,work);
        }
    }

    // Each card is one native button: the icon, title, and description share
    // the same hit area, keyboard activation, and accessible action name.
    internal sealed class BulkCleanupTile : Button
    {
        readonly BulkCleanupKind kind;
        readonly string description;
        readonly Font heading=new Font("맑은 고딕",28,FontStyle.Bold,GraphicsUnit.Pixel);
        readonly Font compactHeading=new Font("맑은 고딕",22,FontStyle.Bold,GraphicsUnit.Pixel);
        readonly Font body=new Font("맑은 고딕",20,FontStyle.Regular,GraphicsUnit.Pixel);
        bool hover,pressed;
        const TextFormatFlags CopyFlags=TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
        internal BulkCleanupTile(BulkCleanupKind kind,string title,string description)
        {
            this.kind=kind;this.description=description;
            Text=title;AccessibleName=title;AccessibleDescription=description;AccessibleRole=AccessibleRole.PushButton;
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;UseVisualStyleBackColor=false;
            BackColor=GlassTheme.Background;ForeColor=GlassTheme.Text;Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        static Color Mix(Color a,Color b,int amount)
        {
            return Color.FromArgb((a.R*(100-amount)+b.R*amount)/100,(a.G*(100-amount)+b.G*amount)/100,(a.B*(100-amount)+b.B*amount)/100);
        }
        Font HeadingFont
        {
            get {return Width<440?compactHeading:heading;}
        }
        Rectangle TitleBounds
        {
            get {
                int pad=Width<400?19:26,top=Height<215?64:88;
                int w=Math.Max(1,Width-pad*2);
                int h=TextRenderer.MeasureText(Text,HeadingFont,new Size(w,Int32.MaxValue),CopyFlags).Height;
                return new Rectangle(pad,top,w,h+3);
            }
        }
        Rectangle DescriptionBounds
        {
            get {var t=TitleBounds;int top=t.Bottom+9;return new Rectangle(t.X,top,t.Width,Math.Max(1,Height-top-14));}
        }
        internal bool CopyFits()
        {
            var b=DescriptionBounds;
            return Width>=280&&Height>=150&&
                TextRenderer.MeasureText(description,body,new Size(b.Width,Int32.MaxValue),CopyFlags).Height<=b.Height;
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hover=false;pressed=false;Invalidate();base.OnMouseLeave(e);}
        protected override void OnMouseDown(MouseEventArgs e){pressed=e.Button==MouseButtons.Left;Invalidate();base.OnMouseDown(e);}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            if(Width<2||Height<2)return;
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(GlassTheme.Background);
            bool warning=kind==BulkCleanupKind.ResetData;
            Color accent=warning?Color.FromArgb(255,127,125):GlassTheme.Accent;
            Color fill=Mix(GlassTheme.Field,accent,pressed?18:hover?11:warning?6:2);
            var bounds=new Rectangle(1,1,Width-3,Height-3);
            using(var shape=GlassTheme.Round(bounds,12))
            using(var brush=new SolidBrush(fill))
            using(var edge=new Pen(Mix(GlassTheme.Field,accent,hover||Focused?80:warning?50:28),hover||Focused?2f:1f))
            {g.FillPath(brush,shape);g.DrawPath(edge,shape);}
            int pad=Width<400?19:26,iconTop=Height<215?13:20,iconSize=Height<215?40:52;
            var iconBox=new Rectangle(pad,iconTop,iconSize,iconSize);
            using(var shape=GlassTheme.Round(iconBox,9))
            using(var brush=new SolidBrush(Mix(fill,accent,19)))g.FillPath(brush,shape);
            DrawGlyph(g,Rectangle.Inflate(iconBox,-7,-7),accent);
            using(var pen=new Pen(Mix(GlassTheme.Muted,accent,hover?90:20),1.8f))
            {
                pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;
                int x=Width-pad-12,y=iconBox.Y+iconBox.Height/2;
                g.DrawLine(pen,x-4,y,x+8,y);g.DrawLines(pen,new[]{new Point(x+3,y-5),new Point(x+8,y),new Point(x+3,y+5)});
            }
            TextRenderer.DrawText(g,Text,HeadingFont,TitleBounds,GlassTheme.Text,CopyFlags);
            TextRenderer.DrawText(g,description,body,DescriptionBounds,GlassTheme.Muted,CopyFlags);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(bounds,-5,-5),GlassTheme.Text,fill);
        }
        void DrawGlyph(Graphics g,Rectangle target,Color ink)
        {
            var saved=g.Save();
            try {
                g.TranslateTransform(target.X,target.Y);g.ScaleTransform(target.Width/24f,target.Height/24f);
                using(var p=new Pen(ink,1.7f)) {
                    p.StartCap=LineCap.Round;p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
                    switch(kind) {
                        case BulkCleanupKind.ZipOnly:
                            g.DrawLines(p,new[]{new Point(6,2),new Point(14,2),new Point(19,7),new Point(19,22),new Point(5,22),new Point(5,2),new Point(6,2)});
                            g.DrawLines(p,new[]{new Point(14,2),new Point(14,7),new Point(19,7)});
                            for(int n=0;n<4;n++)g.DrawLine(p,10+(n%2)*2,5+n*3,12+(n%2)*2,5+n*3);
                            g.DrawRectangle(p,10,17,4,3);break;
                        case BulkCleanupKind.InactiveMods:
                            g.DrawLines(p,new[]{new Point(2,6),new Point(2,20),new Point(22,20),new Point(22,8),new Point(12,8),new Point(9,5),new Point(2,5),new Point(2,6)});
                            g.DrawLine(p,9,14,15,14);break;
                        case BulkCleanupKind.AllMods:
                            g.DrawLine(p,3,6,21,6);
                            g.DrawLines(p,new[]{new Point(8,6),new Point(8,3),new Point(16,3),new Point(16,6)});
                            g.DrawLines(p,new[]{new Point(5,6),new Point(6,21),new Point(18,21),new Point(19,6)});
                            g.DrawLine(p,10,10,10,17);g.DrawLine(p,14,10,14,17);break;
                        case BulkCleanupKind.ResetData:
                            g.DrawArc(p,3,3,18,18,38,291);
                            g.DrawLines(p,new[]{new Point(22,3),new Point(22,9),new Point(16,9)});break;
                    }
                }
            } finally {g.Restore(saved);}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){heading.Dispose();compactHeading.Dispose();body.Dispose();}
            base.Dispose(disposing);
        }
    }

    internal sealed class BulkCleanupPlan
    {
        internal BulkCleanupKind Kind;
        internal string State,Game,Downloads;
        internal List<Campaign> Archives=new List<Campaign>();
        internal List<RegisteredZip> Zips=new List<RegisteredZip>();
        internal Dictionary<string,BulkCleanup.DownloadOwner> ApprovedZipOwners=new Dictionary<string,BulkCleanup.DownloadOwner>(StringComparer.OrdinalIgnoreCase);
        internal MoveJournalWriter.JournalProof ZipOwnersProof;
        internal List<string> PreservedZips=new List<string>();
        internal List<DedicatedRetainedArtifact> DedicatedRetained=new List<DedicatedRetainedArtifact>();
        internal ManagedCleanupInventory Installed;
        internal FactoryResetRequest Reset;
        internal string Preview()
        {
            string scope=BulkCleanupDialog.TitleFor(Kind);
            string text=scope+" — 삭제 범위를 확인하세요.\n\n";
            if(Installed!=null)
                text+="적용된 CCM "+Installed.ccmBranches+"개 · 전용 모드 "+Installed.dedicatedCampaigns+"개\n게임 원본을 복원하고 소유권이 확인되지 않은 파일 "+Installed.unowned.Count+"개는 보존합니다.\n";
            if(Kind!=BulkCleanupKind.ZipOnly)
            {
                text+="보관 버전 "+Archives.Count+"개 정리\n";
                foreach(var item in Archives.Take(10))text+=" · "+item.name+" "+item.version+"\n";
                if(Archives.Count>10)text+=" · 외 "+(Archives.Count-10)+"개\n";
                if(DedicatedRetained.Count>0)
                    text+="전용 모드 보호 자료 "+DedicatedRetained.Count+"개 항목 확인\n"+
                        String.Join("\n",DedicatedRetained.GroupBy(x=>x.category).Select(g=>" · "+g.Key+" "+g.Count()+"개"))+"\n";
            }
            if(Kind==BulkCleanupKind.ZipOnly||Kind==BulkCleanupKind.ResetData)
            {
                text+="격납고 다운로드 ZIP "+Zips.Count+"개 · "+Zips.Sum(x=>x.bytes??0).ToString("N0")+"바이트\n";
                foreach(var zip in Zips.Take(8))text+=" · "+zip.path+"\n";
                if(Zips.Count>8)text+=" · 외 "+(Zips.Count-8)+"개\n";
                if(PreservedZips.Count>0)text+="변경·위치·소유권 확인이 안 된 ZIP 기록 "+PreservedZips.Count+"개는 보존합니다.\n";
                text+="실제 다운로드 완료·보관소 등록·파일 식별 정보가 모두 확인된 ZIP만 삭제합니다. 직접 가져온 원본과 이전 소유권 기록은 보존합니다.\n";
            }
            if(Kind==BulkCleanupKind.ZipOnly)text+="\n모드, 적용 상태, 설정, 플레이 기록은 유지합니다.";
            if(Kind==BulkCleanupKind.InactiveMods)text+="\n적용된 버전과 현재 공유 의존 모드, 전용 설치, ZIP, 설정은 유지합니다.";
            if(Kind==BulkCleanupKind.AllMods)text+="\nZIP, 직접 연결한 외부 캠페인, 설정과 플레이 기록은 유지합니다.";
            if(Kind==BulkCleanupKind.ResetData)
                text+="\n"+Reset.Preview();
            return text+"\n\n실제 사용자 Bank·Save, 원본 게임 파일과 원본 복구 백업은 보호합니다.\n확인된 모드·ZIP은 휴지통으로 이동합니다. 초기화의 보호 설정·캐시는 별도 보관합니다. 실패하거나 확인할 수 없는 자료는 보존합니다.";
        }
    }

    internal sealed class DedicatedRetainedArtifact
    {
        public string path {get;set;}
        public string category {get;set;}
        public string reason {get;set;}
        public long? bytes {get;set;}
    }
    public sealed partial class DedicatedLibrary
    {
        // Only the exact generated SCMR variant is a candidate. An independent
        // ZIP recorded during successful verified installation must still
        // contain its bytes. Never use a URL, filename, or manifest alone.
        internal sealed class VariantCacheOwner
        {
            public int schema {get;set;}
            public string cachePath {get;set;}
            public string sha256 {get;set;}
            public long bytes {get;set;}
            public string fileIdentity {get;set;}
        }
        internal sealed class VariantArchiveDonor
        {
            public int schema {get;set;}
            public string variantSha256 {get;set;}
            public long variantBytes {get;set;}
            public string archivePath {get;set;}
            public string archiveSha256 {get;set;}
            public long archiveBytes {get;set;}
            public string archiveIdentity {get;set;}
            public string entry {get;set;}
        }
        internal sealed class VariantCleanupTarget
        {
            public VariantCacheOwner owner {get;set;}
            public VariantArchiveDonor donor {get;set;}
        }
        static readonly byte[] VariantReceiptEntropy=Encoding.UTF8.GetBytes("CampaignHangar.DedicatedVariantCleanup.v1");
        static bool VariantHash(string value)
        {return value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[a-f0-9]{64}\z");}
        static bool VariantId(string value)
        {return value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[A-F0-9]{8}(:[A-F0-9]{8}){4}\z");}
        static bool VariantExpectedFailure(Exception error)
        {
            return error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||
                error is ArgumentException||error is InvalidOperationException||error is NotSupportedException||
                error is System.Security.Cryptography.CryptographicException||error is System.Security.SecurityException;
        }
        static string VariantFull(string path){return Path.GetFullPath(path).TrimEnd('\\');}
        static bool VariantSame(string a,string b)
        {return !String.IsNullOrWhiteSpace(a)&&!String.IsNullOrWhiteSpace(b)&&String.Equals(VariantFull(a),VariantFull(b),StringComparison.OrdinalIgnoreCase);}
        static bool VariantUnder(string folder,string path)
        {return VariantSame(folder,path)||VariantFull(path).StartsWith(VariantFull(folder)+"\\",StringComparison.OrdinalIgnoreCase);}
        static System.Web.Script.Serialization.JavaScriptSerializer VariantSerializer()
        {return new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=12};}
        string VariantReceiptFolder{get{return Data.Under(root,"variant-cleanup-receipts");}}
        string VariantReceiptPath(VariantCacheOwner owner,string kind)
        {
            if(!VariantHash(owner.sha256)||!VariantId(owner.fileIdentity)||(kind!="owner"&&kind!="donor"))
                throw new InvalidDataException("Invalid variant receipt key.");
            return Data.Under(VariantReceiptFolder,kind+"-"+owner.sha256+"-"+CcmReadinessProof.Digest(owner.fileIdentity).ToLowerInvariant()+".bin");
        }
        void WriteVariantReceipt<T>(string path,T value)
        {
            CcmSaveArchive.NoLinks(VariantReceiptFolder);Directory.CreateDirectory(VariantReceiptFolder);
            CcmSaveArchive.NoLinks(path);
            if(Data.CheckedAttributes(path).HasValue)return; // never overwrite a receipt
            byte[] plain=Encoding.UTF8.GetBytes(VariantSerializer().Serialize(value));
            byte[] cipher=System.Security.Cryptography.ProtectedData.Protect(plain,VariantReceiptEntropy,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            if(cipher.Length>32768)throw new IOException("Variant receipt too large.");
            using(var f=new FileStream(Data.IoPath(path),FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {f.Write(cipher,0,cipher.Length);f.Flush(true);}
        }
        T ReadVariantReceipt<T>(string path) where T:class
        {
            CcmSaveArchive.NoLinks(path);
            using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length<16||f.Length>32768)return null;
                byte[] cipher=new byte[(int)f.Length];int offset=0;
                while(offset<cipher.Length){int count=f.Read(cipher,offset,cipher.Length-offset);if(count==0)return null;offset+=count;}
                byte[] plain=System.Security.Cryptography.ProtectedData.Unprotect(cipher,VariantReceiptEntropy,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return VariantSerializer().Deserialize<T>(new UTF8Encoding(false,true).GetString(plain));
            }
        }
        VariantCacheOwner CaptureNewVariantOwner(string destination,string hash,FileStream created)
        {
            try
            {
                if(!VariantHash(hash)||!VariantSame(destination,VariantBackup(hash))||created.Length<4||
                    created.Length>2L*1024*1024*1024)return null;
                return new VariantCacheOwner{schema=1,cachePath=VariantFull(destination),sha256=hash,
                    bytes=created.Length,fileIdentity=BulkCleanup.FileIdentity(created)};
            }
            catch(Exception error){if(!VariantExpectedFailure(error))throw;return null;}
        }
        void TryRecordVariantOwner(VariantCacheOwner owner)
        {
            if(owner==null)return;
            try
            {
                CcmSaveArchive.NoLinks(owner.cachePath);
                using(var f=new FileStream(Data.IoPath(owner.cachePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(f.Length!=owner.bytes||BulkCleanup.FileIdentity(f)!=owner.fileIdentity)return;
                    WriteVariantReceipt(VariantReceiptPath(owner,"owner"),owner);
                }
            }
            catch(Exception error){if(!VariantExpectedFailure(error))throw;System.Diagnostics.Trace.WriteLine("Variant ownership not recorded: "+error.GetType().Name);}
        }
        VariantCacheOwner ReadVariantOwner(string hash,FileStream opened)
        {
            var key=new VariantCacheOwner{sha256=hash,fileIdentity=BulkCleanup.FileIdentity(opened)};
            var owner=ReadVariantReceipt<VariantCacheOwner>(VariantReceiptPath(key,"owner"));
            if(owner==null||owner.schema!=1||owner.sha256!=hash||owner.fileIdentity!=key.fileIdentity||
                owner.bytes!=opened.Length||owner.bytes<4||owner.bytes>2L*1024*1024*1024||
                !VariantSame(owner.cachePath,VariantBackup(hash)))return null;
            return owner;
        }
        bool ValidVariantDonor(VariantArchiveDonor donor,VariantCacheOwner owner)
        {
            if(donor==null||donor.schema!=1||donor.variantSha256!=owner.sha256||donor.variantBytes!=owner.bytes||
                !VariantHash(donor.archiveSha256)||!VariantId(donor.archiveIdentity)||donor.archiveBytes<1||
                donor.archiveBytes>DistributionPolicy.MaximumBytes||String.IsNullOrWhiteSpace(donor.archivePath)||
                !Path.IsPathRooted(donor.archivePath)||!String.Equals(Path.GetExtension(donor.archivePath),".zip",StringComparison.OrdinalIgnoreCase)||
                VariantUnder(Data.Under(root,"variants"),donor.archivePath)||VariantUnder(VariantReceiptFolder,donor.archivePath)||
                String.IsNullOrWhiteSpace(donor.entry)||donor.entry.Length>4096)return false;
            ArchiveEntry(donor.entry);
            return true;
        }
        VariantArchiveDonor CaptureVariantArchiveDonor(FileStream verifiedArchive,string path,DedicatedBundle bundle,string entry,DedicatedFile file)
        {
            try
            {
                CcmSaveArchive.NoLinks(path);
                var donor=new VariantArchiveDonor{schema=1,variantSha256=file.sha256,variantBytes=file.bytes,
                    archivePath=VariantFull(path),archiveSha256=bundle.sha256,archiveBytes=bundle.bytes,
                    archiveIdentity=BulkCleanup.FileIdentity(verifiedArchive),entry=entry};
                return ValidVariantDonor(donor,new VariantCacheOwner{sha256=file.sha256,bytes=file.bytes})?donor:null;
            }
            catch(Exception error){if(!VariantExpectedFailure(error))throw;return null;}
        }
        void TryRecordVariantDonor(VariantArchiveDonor donor)
        {
            try
            {
                if(Data.CheckedAttributes(transaction).HasValue)return;
                string path=VariantBackup(donor.variantSha256);CcmSaveArchive.NoLinks(path);
                using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var owner=ReadVariantOwner(donor.variantSha256,f);
                    if(owner==null||!ValidVariantDonor(donor,owner))return;
                    // The archive was pinned while its whole SHA and the
                    // exact member were validated by InstallPrepared.
                    WriteVariantReceipt(VariantReceiptPath(owner,"donor"),donor);
                }
            }
            catch(Exception error){if(!VariantExpectedFailure(error))throw;System.Diagnostics.Trace.WriteLine("Variant donor not recorded: "+error.GetType().Name);}
        }
        FileStream OpenVerifiedVariantDonor(VariantArchiveDonor donor,VariantCacheOwner owner)
        {
            if(!ValidVariantDonor(donor,owner))throw new IOException("Invalid independent variant archive proof.");
            CcmSaveArchive.NoLinks(donor.archivePath);
            var f=new FileStream(Data.IoPath(donor.archivePath),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan);
            try
            {
                BulkCleanup.VerifyArtifact(f,donor.archiveBytes,donor.archiveSha256,donor.archiveIdentity);
                f.Position=0;
                using(var zip=new System.IO.Compression.ZipArchive(f,System.IO.Compression.ZipArchiveMode.Read,true))
                {
                    if(zip.Entries.Count>100000)throw new IOException("Variant archive has too many entries.");
                    var matches=zip.Entries.Where(e=>String.Equals(e.FullName,donor.entry,StringComparison.Ordinal)).Take(2).ToArray();
                    if(matches.Length!=1||matches[0].Length!=owner.bytes)throw new IOException("Independent variant entry missing or ambiguous.");
                    using(var member=matches[0].Open())
                    using(var digest=System.Security.Cryptography.SHA256.Create())
                    {
                        byte[] buffer=new byte[1024*1024];long total=0;int read;
                        while((read=member.Read(buffer,0,buffer.Length))>0)
                        {
                            total+=read;if(total>owner.bytes)throw new IOException("Variant entry length exceeded.");
                            digest.TransformBlock(buffer,0,read,buffer,0);
                        }
                        digest.TransformFinalBlock(new byte[0],0,0);
                        if(total!=owner.bytes||BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant()!=owner.sha256)
                            throw new IOException("Independent variant entry differs.");
                    }
                }
                return f; // keep the independent source pinned until recycle completes
            }
            catch{f.Dispose();throw;}
        }
        internal List<VariantCleanupTarget> ScanDisposableVariants()
        {
            var result=new List<VariantCleanupTarget>();
            string folder=Data.Under(root,"variants");CcmSaveArchive.NoLinks(folder);
            if(!Directory.Exists(folder)||Data.CheckedAttributes(transaction).HasValue)return result;
            var entries=Data.Entries(folder).Take(1025).ToArray();
            if(entries.Length>1024)return result;
            foreach(var entry in entries.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
            {
                string name=Path.GetFileName(entry);
                if(!name.EndsWith(".SC2Mod",StringComparison.Ordinal)||!VariantHash(Path.GetFileNameWithoutExtension(name)))continue;
                string hash=Path.GetFileNameWithoutExtension(name),path=VariantBackup(hash);
                try
                {
                    CcmSaveArchive.NoLinks(path);
                    using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        var owner=ReadVariantOwner(hash,f);if(owner==null)continue;
                        var donor=ReadVariantReceipt<VariantArchiveDonor>(VariantReceiptPath(owner,"donor"));
                        if(donor==null)continue;
                        BulkCleanup.VerifyArtifact(f,owner.bytes,owner.sha256,owner.fileIdentity);
                        using(var verified=OpenVerifiedVariantDonor(donor,owner))
                            result.Add(new VariantCleanupTarget{owner=owner,donor=donor});
                    }
                }
                catch(Exception error){if(!VariantExpectedFailure(error))throw;}
            }
            return result;
        }
        internal void RecycleDisposableVariant(VariantCleanupTarget approved,BulkCleanupJournal journal)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var state=Current();
            if(Data.CheckedAttributes(transaction).HasValue||state.installed.Count!=0||!String.IsNullOrEmpty(state.activeVariantId))
                throw new IOException("전용 설치 또는 복구가 남아 변형 보관본을 유지합니다.");
            if(approved==null||approved.owner==null||!VariantHash(approved.owner.sha256))
                throw new IOException("Invalid variant approval.");
            var owner=approved.owner;string path=VariantBackup(owner.sha256);
            CcmSaveArchive.NoLinks(path);
            using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var current=ReadVariantOwner(owner.sha256,f);
                if(!Data.SameState(owner,current)||!Data.SameState(approved.donor,ReadVariantReceipt<VariantArchiveDonor>(VariantReceiptPath(owner,"donor"))))
                    throw new IOException("전용 변형 생성·복구 증거가 변경되었습니다.");
                BulkCleanup.VerifyArtifact(f,owner.bytes,owner.sha256,owner.fileIdentity);
            }
            using(var donor=OpenVerifiedVariantDonor(approved.donor,owner))
            {
                BulkCleanup.RecycleVerifiedArtifact(path,owner.bytes,owner.sha256,owner.fileIdentity,journal,"dedicated-variant");
                journal.Record("dedicated-variant-removed",new {owner,approved.donor});
            }
        }
        // Names classify retention, never authorize deletion. A shared
        // variant can be the only remaining recovery copy of an older build.
        internal List<DedicatedRetainedArtifact> BulkRetainedArtifacts()
        {
            var result=new List<DedicatedRetainedArtifact>();
            CcmSaveArchive.NoLinks(root);
            if(!Data.CheckedAttributes(root).HasValue)return result;
            Action<string,string,string> retain=(path,category,reason)=>{
                CcmSaveArchive.NoLinks(path);
                var a=Data.CheckedAttributes(path);
                if(!a.HasValue)throw new IOException("전용 보관 자료가 조사 중 변경되었습니다: "+path);
                result.Add(new DedicatedRetainedArtifact {path=path,category=category,reason=reason,
                    bytes=(a.Value&FileAttributes.Directory)==0?(long?)new FileInfo(Data.IoPath(path)).Length:null});
            };
            foreach(var entry in Data.Entries(root).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
            {
                string name=Path.GetFileName(entry),path=Data.Under(root,name);
                CcmSaveArchive.NoLinks(path);
                var a=Data.CheckedAttributes(path);
                if(!a.HasValue)throw new IOException("전용 보관 자료가 조사 중 변경되었습니다: "+path);
                bool directory=(a.Value&FileAttributes.Directory)!=0;
                if(directory&&String.Equals(name,"variants",StringComparison.OrdinalIgnoreCase))
                {
                    var children=Data.Entries(path).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
                    if(children.Count==0)retain(path,"공용 변형 보관소","공용 모드 복구 경로");
                    foreach(var child in children)
                    {
                        string safe=Data.Under(path,Path.GetFileName(child));
                        var attrs=Data.CheckedAttributes(safe);
                        bool variant=attrs.HasValue&&(attrs.Value&FileAttributes.Directory)==0&&
                            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(safe),@"\A[0-9a-fA-F]{64}\.SC2Mod\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        retain(safe,variant?"공용 변형 보관본":"미확인 변형 폴더 자료",
                            variant?"이전 캠페인 복구에 사용될 수 있음; 파일명만으로 폐기 승인하지 않음":"소유권 확인되지 않음");
                    }
                }
                else if(directory&&String.Equals(name,"variant-cleanup-receipts",StringComparison.OrdinalIgnoreCase))
                    retain(path,"변형 생성·복구 증거","검증된 보관본의 독립 ZIP 복원 증거; 역사 영수증 유지");
                else if(directory&&String.Equals(name,"originals",StringComparison.OrdinalIgnoreCase))
                    retain(path,"원본 복구 백업","기존 게임 파일 복구 자료");
                else if(directory&&(String.Equals(name,"transaction",StringComparison.OrdinalIgnoreCase)||
                    System.Text.RegularExpressions.Regex.IsMatch(name,@"\A(completed|recovered)-[0-9a-fA-F]{32}\z")))
                    retain(path,"설치·복구 기록","확정/복구 저널과 사용자 보호 백업");
                else if(directory&&System.Text.RegularExpressions.Regex.IsMatch(name,@"\A(prepare|stage|download|check|original-source-verify)-[0-9a-fA-F]{32}\z"))
                    retain(path,"미확인 작업 자료","중단된 작업 또는 원본 다운로드일 수 있음; 별도 증거 필요");
                else if(!directory&&String.Equals(name,"installed.json",StringComparison.OrdinalIgnoreCase))
                    retain(path,"전용 설치 원장","설치·원본 복구 상태 유지");
                else retain(path,"미확인 자료","소유권 확인되지 않음");
            }
            return result;
        }
    }

    // An append-only receipt is evidence, never a replay command. Record the
    // approved scope before the first mutation and flush every step boundary.
    internal sealed class BulkCleanupJournal
    {
        const long MaximumBytes=16L*1024*1024;
        internal readonly string ReportPath;
        readonly object sync=new object();
        string lastIdentity,lastSha,lastStage;
        long lastLength;
        BulkCleanupJournal(string path){ReportPath=path;}
        static void CheckJournalPath(string path)
        {
            for(string p=Path.GetFullPath(path);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
                Data.CheckedAttributes(p);
        }
        static bool Terminal(string stage){return stage=="complete"||stage=="failed";}
        internal static string StorageFolder(string storage)
        {return Data.Under(storage,"cleanup-reports/bulk-operations");}
        internal static string ResetFolder(string preference)
        {return Data.Under(Path.GetDirectoryName(preference),"cleanup-recovery");}
        internal static BulkCleanupJournal Begin(string directory,object plan)
        {
            CheckJournalPath(directory);Directory.CreateDirectory(Data.IoPath(directory));
            string path=Data.Under(directory,"cleanup-"+Guid.NewGuid().ToString("N")+".jsonl");
            var journal=new BulkCleanupJournal(path);
            journal.Write("begin",plan,true);
            return journal;
        }
        void Write(string stage,object detail,bool create)
        {
            lock(sync)
            {
                if(String.IsNullOrWhiteSpace(stage)||(create?stage!="begin":stage=="begin"||lastStage==null||Terminal(lastStage)))
                    throw new IOException("이미 종료되었거나 유효하지 않은 정리 작업 기록입니다.");
                CheckJournalPath(ReportPath);
                byte[] bytes=new UTF8Encoding(false,true).GetBytes(Data.Json.Serialize(new {
                    schema=1,utc=DateTime.UtcNow.ToString("o"),stage=stage,detail=detail})+"\n");
                if(bytes.LongLength>MaximumBytes-lastLength)
                    throw new IOException("정리 작업 기록 크기 한도를 초과했습니다. 기존 기록을 보존합니다.");
                // Pin the actual open file throughout verification and append.
                // A new name, identical copy, hard link, edited prefix or
                // partial tail is not the live receipt this operation created.
                using(var f=new FileStream(Data.IoPath(ReportPath),create?FileMode.CreateNew:FileMode.Open,
                    FileAccess.ReadWrite,FileShare.Read,4096,FileOptions.WriteThrough))
                {
                    string identity=BulkCleanup.FileIdentity(f);
                    if(!create&&(f.Length!=lastLength||identity!=lastIdentity||
                        Data.HashOpen(f,System.Threading.CancellationToken.None)!=lastSha))
                        throw new IOException("정리 작업 기록이 변경되었습니다. 기존 파일을 덮어쓰거나 추가 기록하지 않습니다.");
                    f.Seek(0,SeekOrigin.End);f.Write(bytes,0,bytes.Length);f.Flush(true);
                    f.Position=0;
                    string digest=Data.HashOpen(f,System.Threading.CancellationToken.None);
                    lastIdentity=identity;lastLength=f.Length;lastSha=digest;lastStage=stage;
                }
            }
        }
        internal void Record(string stage,object detail=null){Write(stage,detail,false);}
        internal static bool Completed(string path)
        {
            try {
                CheckJournalPath(path);
                using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    BulkCleanup.FileIdentity(f);
                    if(f.Length==0||f.Length>MaximumBytes)return false;
                    f.Position=f.Length-1;if(f.ReadByte()!=10)return false;f.Position=0;
                    using(var reader=new StreamReader(f,new UTF8Encoding(false,true)))
                    {
                        string line,first=null,last=null;
                        while((line=reader.ReadLine())!=null)
                        {
                            var row=Data.Json.Deserialize<Dictionary<string,object>>(line);
                            object s,v;
                            if(row==null||!row.TryGetValue("schema",out v)||Convert.ToInt32(v)!=1||
                                !row.TryGetValue("stage",out s)||!(s is string))return false;
                            if(String.IsNullOrWhiteSpace((string)s))return false;
                            if(first==null)first=(string)s;
                            else if(Terminal(last)||(string)s=="begin")return false;
                            last=(string)s;
                        }
                        return first=="begin"&&last=="complete";
                    }
                }
            }catch{return false;}
        }
        static string[] Reports(string directory)
        {
            CheckJournalPath(directory);
            var attributes=Data.CheckedAttributes(directory);
            if(!attributes.HasValue)return new string[0];
            if((attributes.Value&FileAttributes.Directory)==0)throw new IOException("정리 복구 기록 폴더를 읽을 수 없습니다.");
            // Include malformed directory-shaped entries as unresolved;
            // never silently discard them from the recovery view.
            return Directory.GetFileSystemEntries(Data.IoPath(directory),"cleanup-*.jsonl",SearchOption.TopDirectoryOnly).Select(Data.DisplayPath).ToArray();
        }
        internal static List<string> Incomplete(string directory)
        {
            return Reports(directory)
                .Where(p=>!Completed(p)).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToList();
        }
        internal static List<string> ReviewReports(string storage,string preference)
        {
            return Incomplete(StorageFolder(storage)).Concat(Incomplete(ResetFolder(preference)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        static string DisplayValue(Dictionary<string,object> row,string key)
        {
            object value;
            if(row==null||!row.TryGetValue(key,out value)||!(value is string))return "확인 필요";
            var s=(string)value;
            if(String.IsNullOrWhiteSpace(s)||s.Length>4096||s.Any(Char.IsControl))return "확인 필요";
            return s;
        }
        static Dictionary<string,object> Nested(Dictionary<string,object> row,string key)
        {
            object value;
            return row!=null&&row.TryGetValue(key,out value)?value as Dictionary<string,object>:null;
        }
        static string StageDescription(string stage)
        {
            switch(stage)
            {
                case "begin": return "정리 승인";
                case "restore-before": return "원본 복원 시작";
                case "restore-result": return "원본 복원 결과";
                case "archive-before": return "보관 모드 정리 시작";
                case "archive-after": return "보관 모드 정리 확인";
                case "zip-before": return "ZIP 정리 시작";
                case "zip-stage-before": return "ZIP 보호 이동 준비";
                case "zip-stage-after": return "ZIP 보호 이동 확인";
                case "zip-recycle-before": return "ZIP 휴지통 이동 시작";
                case "zip-after": return "ZIP 정리 확인";
                case "dedicated-preserved-after": return "전용 보호 자료 확인";
                case "dedicated-variant-stage-before": return "전용 변형 보호 이동 준비";
                case "dedicated-variant-stage-after": return "전용 변형 보호 이동 확인";
                case "dedicated-variant-recycle-before": return "전용 변형 휴지통 이동 시작";
                case "dedicated-variant-removed": return "독립 ZIP 복원이 검증된 전용 변형 정리";
                case "dedicated-variant-preserved": return "변경·복구 증거 미확인 전용 변형 보존";
                case "await-profile-close": return "프로필 종료 대기";
                case "gui-close-requested": return "격납고 창 종료 요청";
                case "gui-disposed": return "격납고 창 리소스 해제";
                case "gui-profile-released": return "브라우저 프로필 종료 확인";
                case "gui-close-cancelled": return "창 종료 취소 · 기존 연결 유지";
                case "gui-handoff-failed": return "초기화 인계 실패 · 기존 연결 유지";
                case "profile-plan": return "설정 보호 목록 확정";
                case "retain-before": return "설정 보호 이동 시작 (완료 기록 없음)";
                case "retain-after": return "설정 보호 이동 확인";
                case "readiness-stage-before": return "준비 검증 캐시 보호 이동 준비";
                case "readiness-stage-after": return "준비 검증 캐시 보호 이동 확인";
                case "readiness-recycle-before": return "준비 검증 캐시 휴지통 이동 시작";
                case "readiness-removed": return "준비 검증 캐시 정리 확인";
                case "readiness-preserved": return "변경된 준비 검증 캐시 보존";
                case "browser-cache-before": return "WebView 디스크 캐시 정리 시작";
                case "browser-cache-after": return "WebView 디스크 캐시 API 완료";
                case "browser-cache-preserved": return "미확인·비활성 브라우저 프로필 보존";
                case "browser-generation-before": return "새 브라우저 프로필 세대 게시 준비";
                case "browser-generation-after": return "새 브라우저 프로필 세대 게시 확인";
                case "thumbnail-stage-before": return "썸네일 보호 이동 준비";
                case "thumbnail-stage-after": return "썸네일 보호 이동 확인";
                case "thumbnail-recycle-before": return "썸네일 휴지통 이동 시작";
                case "thumbnail-removed": return "썸네일 정리 확인";
                case "thumbnail-preserved": return "변경·미확인 썸네일 보존";
                case "generated-data-stage-before": return "생성 설정·기록 보호 이동 준비";
                case "generated-data-stage-after": return "생성 설정·기록 보호 이동 확인";
                case "generated-data-recycle-before": return "생성 설정·기록 휴지통 이동 시작";
                case "generated-data-removed": return "생성 설정·기록 정리 확인";
                case "generated-data-preserved": return "변경·미확인 생성물 보존";
                case "new-storage-before": return "새 보관소 준비";
                case "old-preference-before": return "기존 설정 백업 시작";
                case "old-preference-after": return "기존 설정 백업 확인";
                case "publish-before": return "새 연결 게시 준비";
                case "publish-temp-ready": return "새 연결 임시 설정 확인 (게시 확인 전)";
                case "publish-after": return "새 연결 게시 확인";
                case "complete": return "정리 완료 기록";
                case "failed": return "오류로 중단";
                default: return "기타 기록 단계";
            }
        }
        static string ResetRecordDescription(string path,string currentStorage)
        {
            // This is an informational receipt, not a source of executable
            // paths. Never open, restore, delete or launch a path from JSON.
            var prefix=new StringBuilder();
            prefix.AppendLine(Completed(path)?"[완료 기록]":"[중단 또는 확인 필요]");
            prefix.AppendLine("복구 기록: "+path);
            try
            {
                CheckJournalPath(path);
                using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    BulkCleanup.FileIdentity(f);
                    if(f.Length==0||f.Length>MaximumBytes)throw new IOException("복구 기록 크기가 올바르지 않습니다.");
                    f.Position=f.Length-1;bool terminated=f.ReadByte()==10;f.Position=0;
                    using(var reader=new StreamReader(f,new UTF8Encoding(false,true)))
                    {
                        var row=Data.Json.Deserialize<Dictionary<string,object>>(reader.ReadLine());
                        object schema;
                        if(row==null||!row.TryGetValue("schema",out schema)||Convert.ToInt32(schema)!=1||
                            DisplayValue(row,"stage")!="begin")throw new IOException("복구 기록 첫 단계가 올바르지 않습니다.");
                        var detail=Nested(row,"detail");
                        var reset=Nested(detail,"reset");
                        if(DisplayValue(detail,"kind")!="ResetData"||reset==null)
                            throw new IOException("초기화 계획을 읽을 수 없습니다.");
                        prefix.AppendLine("기록 시각(UTC): "+DisplayValue(row,"utc"));
                        string oldStorage=DisplayValue(reset,"oldStorage"),newStorage=DisplayValue(reset,"newStorage");
                        prefix.AppendLine("이전 보관소: "+oldStorage);
                        prefix.AppendLine("새 보관소: "+newStorage);
                        prefix.AppendLine("보호 설정·캐시: "+DisplayValue(reset,"retainedProfile"));
                        // Compare only the already resolved current storage
                        // against recorded text. Do not follow journal paths.
                        string current=(currentStorage??"").TrimEnd('\\');
                        bool oldMatch=oldStorage!="확인 필요"&&String.Equals(current,oldStorage.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
                        bool newMatch=newStorage!="확인 필요"&&String.Equals(current,newStorage.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
                        prefix.AppendLine("현재 연결: "+(oldMatch&&!newMatch?"이전 보관소":newMatch&&!oldMatch?"새 보관소":"다른 보관소 또는 확인 필요"));
                        string last="begin",line;
                        bool invalid=!terminated;
                        while((line=reader.ReadLine())!=null)
                        {
                            if(!terminated&&reader.EndOfStream){invalid=true;break;}
                            try
                            {
                                var step=Data.Json.Deserialize<Dictionary<string,object>>(line);
                                object version;
                                string stage=DisplayValue(step,"stage");
                                if(step==null||!step.TryGetValue("schema",out version)||Convert.ToInt32(version)!=1||
                                    String.IsNullOrWhiteSpace(stage)||stage=="확인 필요"||stage=="begin"||Terminal(last))
                                {invalid=true;break;}
                                last=stage;
                            }
                            catch {invalid=true;break;}
                        }
                        prefix.AppendLine("마지막 확인 기록: "+StageDescription(last));
                        if(invalid)prefix.AppendLine("끝 기록이 불완전합니다. 실제 파일 상태를 별도로 확인하세요.");
                        else if(last!="complete")prefix.AppendLine("기록 이후 파일 작업이 수행됐을 수 있습니다. 같은 정리를 자동으로 다시 실행하지 않습니다.");
                    }
                }
            }
            catch {prefix.AppendLine("초기화 계획을 확인할 수 없습니다. 원본 기록을 보존하고 직접 확인하세요.");}
            return prefix.ToString().TrimEnd();
        }
        internal static string RecoveryHistoryText(string storage,string preference)
        {
            string directory=ResetFolder(preference);
            var reports=Reports(directory);
            var recent=reports.OrderByDescending(p=>File.GetLastWriteTimeUtc(Data.IoPath(p))).ThenBy(p=>p,StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
            var message=new StringBuilder("초기화 후에도 이전 보관소와 보호 설정의 위치를 확인할 수 있습니다.\n"+
                "기록은 당시 작업 결과이며 현재 파일 상태를 보증하지 않습니다. 이 화면에서는 복원이나 삭제를 실행하지 않습니다.\n\n");
            message.AppendLine("초기화 복구 기록 폴더: "+directory);
            if(recent.Length==0)message.AppendLine("초기화 복구 기록이 없습니다.");
            foreach(string path in recent)message.Append("\n").AppendLine(ResetRecordDescription(path,storage));
            if(reports.Length>recent.Length)message.AppendLine("\n최근 "+recent.Length+"개 표시 / 전체 "+reports.Length+"개. 나머지는 위 기록 폴더에 보존되어 있습니다.");
            var incomplete=Incomplete(StorageFolder(storage));
            if(incomplete.Count>0)
            {
                message.AppendLine("\n현재 보관소의 미완료 정리 기록 "+incomplete.Count+"개:");
                foreach(var path in incomplete.Take(6))message.AppendLine(path);
                if(incomplete.Count>6)message.AppendLine("전체 기록 폴더: "+StorageFolder(storage));
            }
            return message.ToString();
        }
    }

    public sealed partial class Library
    {
        // Includes raw CCM packages whose shared dependencies are still
        // installed, even if their campaign branch is no longer selected.
        internal HashSet<string> BulkAppliedKeys()
        {
            var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var s=Current();
            if(!String.IsNullOrWhiteSpace(s.active)&&!String.IsNullOrWhiteSpace(s.versionKey))result.Add(s.active+"/"+s.versionKey);
            if(IsVanillaCcmActive)
            {
                var v=VanillaActive();
                foreach(var b in v.branches)result.Add(b.campaign+"/"+b.versionKey);
                foreach(var key in v.installedVersions)result.Add(key);
                foreach(var d in v.maps.Concat(v.dependencies))result.Add(d.campaign+"/"+d.versionKey);
            }
            return result;
        }
        internal List<Campaign> BulkArchives(bool inactiveOnly)
        {
            var keep=inactiveOnly?BulkAppliedKeys():new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list=new List<Campaign>();
            foreach(var selected in All())
            {
                if(selected==null)throw new InvalidDataException("캠페인 보관 기록이 손상되었습니다.");
                var versions=Versions(selected.id);
                if(versions.Count==0||versions.Any(v=>v==null||v.id!=selected.id)||
                    !versions.Any(v=>v.versionKey==selected.versionKey)||versions.Select(v=>v.versionKey).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=versions.Count)
                    throw new InvalidDataException("캠페인 보관 버전 기록이 일치하지 않습니다: "+selected.id);
                list.AddRange(versions.Where(v=>!keep.Contains(v.id+"/"+v.versionKey)));
            }
            return list.OrderBy(v=>v.id,StringComparer.Ordinal).ThenBy(v=>v.versionKey,StringComparer.Ordinal).ToList();
        }
        static void RequirePackageInventory(string package,IEnumerable<string> approved)
        {
            var top=Data.Entries(package).Select(Path.GetFileName).ToArray();
            if(top.Length!=2||!new HashSet<string>(top,StringComparer.OrdinalIgnoreCase).SetEquals(new[]{"manifest.json","versions"}))
                throw new IOException("캠페인 폴더에 소유권이 불명확한 자료가 있습니다: "+Path.GetFileName(package));
            var children=Data.Entries(Data.Under(package,"versions")).Select(Path.GetFileName).ToArray();
            var expected=new HashSet<string>(approved,StringComparer.OrdinalIgnoreCase);
            if(children.Length!=expected.Count||!expected.SetEquals(children))
                throw new IOException("보관 버전 목록이 변경되었습니다. 삭제할 버전을 다시 확인하세요.");
        }
        internal void VerifyBulkArchiveTargets(IList<Campaign> targets,Storage.InstallShapeProof proof=null,bool metadataOnly=false,bool wholePackage=false)
        {
            int completed=0;
            foreach(var group in targets.GroupBy(v=>v.id,StringComparer.Ordinal))
            {
                foreach(var v in group)
                {
                    var current=FindVersion(v.id,v.versionKey);
                    if(current==null||!Data.SameState(current,v))throw new IOException("확인 이후 보관 버전이 변경됐습니다: "+v.id);
                    string folder=Data.Under(packages,Id(current.id)+"\\versions\\"+Id(current.versionKey));
                    if(metadataOnly)
                    {
                        if(Storage.InstallDirectoryIdentity(folder)==null)
                            throw new IOException("보관 버전 폴더가 없습니다: "+v.id);
                    }
                    else
                    {
                        if(proof==null)CheckRemovalTree(folder);
                        VerifyStoredVersionForRemoval(current,folder,proof);
                    }
                    TransitionIoProgress.Step(++completed,targets.Count,current.name);
                }
                if(wholePackage||Directory.GetDirectories(Data.IoPath(Data.Under(packages,Id(group.Key)+"\\versions")))
                    .Count(p=>File.Exists(Path.Combine(p,"manifest.json")))==group.Count())
                {
                    // Last-version removal recycles the whole package folder.
                    // Never include arbitrary files beside its own manifests.
                    string package=Data.Under(packages,Id(group.Key));
                    if(proof==null&&!metadataOnly)CheckRemovalTree(package);
                    RequirePackageInventory(package,group.Select(v=>v.versionKey));
                }
            }
        }
        internal void ForgetBulkZip(string path,string hash)
        {
            if(File.Exists(Data.IoPath(path)))throw new IOException("ZIP이 아직 남아 있어 등록 기록을 유지합니다.");
            string records=Path.Combine(Root,"source-zips.json");
            MoveJournalWriter.JournalProof proof;
            var sources=SourceZipsBound(out proof);
            if(proof==null)return;
            int removed=sources.RemoveAll(s=>String.Equals(s.path,path,StringComparison.OrdinalIgnoreCase)&&String.Equals(s.hash,hash,StringComparison.OrdinalIgnoreCase));
            if(removed>0)WriteBoundJson(records,sources,proof);
        }
        internal Campaign VerifyImportedDownload(BulkCleanup.DownloadOwner owner,bool verifyPayload)
        {
            if(owner==null||owner.schema!=2||(owner.origin!="direct-completed"&&owner.origin!="browser-completed")||
                String.IsNullOrWhiteSpace(owner.campaignId)||owner.importedVersion!=owner.sha256||owner.bytes<=0)
                throw new IOException("다운로드 완료 및 등록 증거가 없습니다. 기존 ZIP을 보존합니다.");
            var item=FindVersion(owner.campaignId,owner.importedVersion);
            if(item==null||String.IsNullOrWhiteSpace(item.payloadManifestHash))
                throw new IOException("독립 검증 가능한 보관 버전이 없습니다. ZIP을 보존합니다.");
            var rows=SourceZips().Where(s=>String.Equals(s.path,owner.path,StringComparison.OrdinalIgnoreCase)).ToList();
            if(rows.Count!=1||rows[0].campaignId!=owner.campaignId||rows[0].hash!=owner.sha256||rows[0].bytes!=owner.bytes)
                throw new IOException("등록 ZIP의 원본 연결 기록이 일치하지 않습니다.");
            if(rows[0].protectedInput)
                throw new IOException("사용자 한국어 델타 ZIP은 다운로드 정리 대상이 아닙니다.");
            string folder=Data.Under(packages,Id(item.id)+"\\versions\\"+Id(item.versionKey));
            string payload=Data.Under(folder,"payload-manifest.json");
            if(!File.Exists(payload)||Data.Hash(payload)!=item.payloadManifestHash)
                throw new IOException("보관본 무결성 기록이 없거나 변경되었습니다.");
            if(verifyPayload){CheckRemovalTree(folder);VerifyStoredVersionForRemoval(item,folder);}
            return item;
        }
    }

    internal static class BulkCleanup
    {
        internal sealed class DownloadOwner
        {
            public string campaignId {get;set;} public string path {get;set;}
            public string sha256 {get;set;} public string createdUtc {get;set;}
            public int schema {get;set;} public string origin {get;set;}
            public string importedVersion {get;set;} public long bytes {get;set;}
            public string fileIdentity {get;set;}
            // Ephemeral proof from this download only. Do not trust a
            // persisted timestamp as a completed-download authorization.
            internal string contentStamp;
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct DownloadFileInfo
        {
            internal uint attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME creation,access,write;
            internal uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out DownloadFileInfo information);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
            uint creation,uint flags,IntPtr template);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,int informationClass,
            IntPtr information,uint size);
        static IOException NativeFailure(string message)
        {
            return new IOException(message,new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        }
        internal static FileStream OpenZipForRename(string path)
        {
            // GENERIC_READ | DELETE, no sharing, OPEN_EXISTING, open the
            // reparse point itself so identity validation can reject it.
            var handle=CreateFileW(Data.IoPath(path),0x80010000u,0,IntPtr.Zero,3,0x08200000u,IntPtr.Zero);
            if(handle.IsInvalid){var error=NativeFailure("ZIP 독점 검증·이동 권한을 확보하지 못했습니다.");handle.Dispose();throw error;}
            try{return new FileStream(handle,FileAccess.Read,1024*1024,false);}
            catch{handle.Dispose();throw;}
        }
        internal static FileStream CreateDownloadStaging(string path,int bufferSize=1024*1024)
        {
            // CREATE_NEW, GENERIC_READ|GENERIC_WRITE|DELETE, exclusive.
            // The same object is written, verified, then renamed or deleted.
            var handle=CreateFileW(Data.IoPath(path),0xc0010000u,0,IntPtr.Zero,1,0x08200000u,IntPtr.Zero);
            if(handle.IsInvalid){var error=NativeFailure("다운로드 임시 파일을 생성하지 못했습니다.");handle.Dispose();throw error;}
            try{return new FileStream(handle,FileAccess.ReadWrite,bufferSize,false);}
            catch{handle.Dispose();throw;}
        }
        internal static FileStream OpenDownloadStagingForResume(string path)
        {
            // OPEN_EXISTING on the exact object, read/write/delete access,
            // no sharing and no reparse following. Caller must verify the
            // recorded identity and prefix before appending or truncating.
            var handle=CreateFileW(Data.IoPath(path),0xc0010000u,0,IntPtr.Zero,3,0x08200000u,IntPtr.Zero);
            if(handle.IsInvalid){var error=NativeFailure("이어받기 임시 파일을 열지 못했습니다.");handle.Dispose();throw error;}
            try{return new FileStream(handle,FileAccess.ReadWrite,1024*1024,false);}
            catch{handle.Dispose();throw;}
        }
        internal static void DiscardDownloadStaging(FileStream stream)
        {
            // FileDispositionInfo refers to the exact still-open file, not
            // the possibly replaced path. Never fall back to File.Delete.
            var memory=System.Runtime.InteropServices.Marshal.AllocHGlobal(1);
            try
            {
                System.Runtime.InteropServices.Marshal.WriteByte(memory,1);
                if(!SetFileInformationByHandle(stream.SafeFileHandle,4,memory,1))
                    throw NativeFailure("미완료 다운로드의 보호 정리에 실패했습니다.");
            }
            finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);}
        }
        internal static void RenameVerifiedHandle(FileStream stream,string destination)
        {
            // FILE_RENAME_INFO (FileRenameInfo = 3), native pointer alignment.
            // ReplaceIfExists is false; never overwrite a destination.
            byte[] name=Encoding.Unicode.GetBytes(Data.IoPath(destination));
            int lengthOffset=IntPtr.Size==8?16:8,nameOffset=lengthOffset+4;
            byte[] buffer=new byte[nameOffset+name.Length+8];
            Array.Copy(BitConverter.GetBytes(name.Length),0,buffer,lengthOffset,4);
            Array.Copy(name,0,buffer,nameOffset,name.Length);
            var memory=System.Runtime.InteropServices.Marshal.AllocHGlobal(buffer.Length);
            try
            {
                System.Runtime.InteropServices.Marshal.Copy(buffer,0,memory,buffer.Length);
                if(!SetFileInformationByHandle(stream.SafeFileHandle,3,memory,(uint)buffer.Length))
                    throw NativeFailure("검증한 ZIP의 보호 이동이 Windows에서 거부됐습니다.");
            }
            finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);}
        }
        internal static string FileIdentity(FileStream stream)
        {
            DownloadFileInfo value;
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out value)||value.links!=1||
                (value.indexHigh==0&&value.indexLow==0)||
                (value.attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new IOException("다운로드 파일의 고유 식별 정보 또는 단일 링크를 확인할 수 없습니다.");
            return value.volume.ToString("X8")+":"+value.indexHigh.ToString("X8")+":"+value.indexLow.ToString("X8")+":"+
                ((uint)value.creation.dwHighDateTime).ToString("X8")+":"+((uint)value.creation.dwLowDateTime).ToString("X8");
        }
        static string OwnersPath(Library library){return Data.Under(library.Root,"auto-downloaded-zip-owners.json");}
        static List<DownloadOwner> Owners(Library library)
        {
            MoveJournalWriter.JournalProof proof;return Owners(library,out proof);
        }
        static List<DownloadOwner> Owners(Library library,out MoveJournalWriter.JournalProof proof)
        {
            string path=OwnersPath(library);
            var rows=Library.ReadBoundJson<List<DownloadOwner>>(path,64L*1024*1024,out proof)
                ??new List<DownloadOwner>();
            if(rows==null||rows.Any(x=>x==null||String.IsNullOrWhiteSpace(x.path)||String.IsNullOrWhiteSpace(x.campaignId)))
                throw new InvalidDataException("ZIP 다운로드 소유권 기록이 올바르지 않습니다.");
            return rows;
        }
        internal static DownloadOwner CaptureCompletedDownload(string downloads,string path,string origin)
        {
            string full;
            if((origin!="direct-completed"&&origin!="browser-completed")||!TryOwnedZipPath(downloads,path,out full)||
                !String.Equals(Path.GetDirectoryName(Path.GetDirectoryName(full)),Path.GetFullPath(downloads).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)||
                !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(Path.GetDirectoryName(full))??"","^[0-9a-fA-F]{32}$"))
                throw new InvalidDataException("격납고 완료 다운로드의 전용 경로가 아닙니다.");
            using(var f=new FileStream(Data.IoPath(full),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length<=0)throw new IOException("빈 다운로드는 보존합니다.");
                return new DownloadOwner{schema=2,origin=origin,path=full,bytes=f.Length,fileIdentity=FileIdentity(f),
                    sha256=Data.HashOpen(f,System.Threading.CancellationToken.None),createdUtc=DateTime.UtcNow.ToString("o"),
                    contentStamp=VerifiedRecycle.SupportsContentStamp(full)?VerifiedRecycle.ContentStamp(f):null};
            }
        }
        internal static void RegisterCompletedImport(Library library,DownloadOwner receipt,Campaign imported)
        {
            if(receipt==null||imported==null||receipt.sha256!=imported.versionKey)
                throw new IOException("다운로드와 등록된 보관본의 SHA가 다릅니다. ZIP을 보존합니다.");
            using(var gate=CcmTransitionGate.Enter(library.Root))
            {
                receipt.campaignId=imported.id;receipt.importedVersion=imported.versionKey;
                library.VerifyImportedDownload(receipt,false);
                CcmSaveArchive.NoLinks(receipt.path);
                using(var f=new FileStream(Data.IoPath(receipt.path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    Data.RequireCompletedDownloadIdentity(f,receipt.path,receipt);
                    VerifiedRecycle.VerifyApprovedFile(f,receipt.bytes,receipt.sha256,receipt.fileIdentity,receipt.contentStamp);
                    MoveJournalWriter.JournalProof proof;
                    var records=Owners(library,out proof);
                    records.RemoveAll(x=>String.Equals(x.path,receipt.path,StringComparison.OrdinalIgnoreCase));
                    records.Add(receipt);Library.WriteBoundJson(OwnersPath(library),records,proof);
                }
            }
        }
        internal static void RequireIdle(Library library)
        {
            if(library.HasAnyTransitionRecovery||BankPlacement.HasPending(library.Root)||BankPlaySafety.HasUnresolvedMove(library.Root)||
                CcmTransitionGate.HasUnsettledSaveObservation(library.Root)||ExternalRootOverlay.HasUnsettledRecord(library.Root))
                throw new IOException("미완료 적용·Bank·Save 복구가 있습니다. 복구 자료를 보호하기 위해 정리를 시작하지 않았습니다.");
        }
        static string Fingerprint(Library library,DedicatedLibrary dedicated)
        {
            return Data.Json.Serialize(new {normal=library.Current(),raw=library.IsVanillaCcmActive?library.VanillaActive():null,dedicated=dedicated.Current()});
        }
        internal static bool TryOwnedZipPath(string downloads,string path,out string full)
        {
            full=null;
            if(String.IsNullOrWhiteSpace(downloads)||!Path.IsPathRooted(downloads)||!Path.IsPathRooted(path))return false;
            string prefix=Path.GetFullPath(downloads).TrimEnd('\\')+"\\";
            string candidate=Path.GetFullPath(path);
            if(!candidate.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||!String.Equals(Path.GetExtension(candidate),".zip",StringComparison.OrdinalIgnoreCase))return false;
            string safe=Data.Under(downloads,candidate.Substring(prefix.Length));CcmSaveArchive.NoLinks(safe);
            full=safe;return true;
        }
        static void ScanZips(Library library,BulkCleanupPlan plan,Action<WorkProgress> progress)
        {
            var owners=Owners(library,out plan.ZipOwnersProof);
            foreach(var group in owners.GroupBy(o=>o.path,StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var owner=group.Single();
                    string full;
                    if(!TryOwnedZipPath(plan.Downloads,owner.path,out full))
                        throw new IOException("현재 다운로드 폴더 밖 또는 ZIP이 아닌 기록");
                    if(!File.Exists(full))continue; // A previously cleaned file is not an eligible target.
                    ExternalRootOverlay.RequireSourcePreserved(library.Root,full);
                    library.VerifyImportedDownload(owner,false);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(owner.sha256??"","^[0-9a-fA-F]{64}$"))
                        throw new IOException("확인된 SHA-256 없음");
                    if(progress!=null)progress(new WorkProgress("격납고 다운로드 ZIP 확인 · "+Path.GetFileName(full)));
                    using(var f=new FileStream(Data.IoPath(full),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        string hash=Data.HashOpen(f,System.Threading.CancellationToken.None);
                        if(hash!=owner.sha256||f.Length!=owner.bytes||FileIdentity(f)!=owner.fileIdentity)
                            throw new IOException("다운로드 이후 내용 또는 파일 식별 정보가 변경되었습니다.");
                        LocalDeltaImport.RequireDisposableArchive(f);
                        plan.Zips.Add(new RegisteredZip {campaignId=owner.campaignId,path=full,hash=hash,bytes=owner.bytes});
                        plan.ApprovedZipOwners.Add(full,owner);
                    }
                }
                catch(Exception error)
                {plan.PreservedZips.Add(group.Key+" · "+error.Message);}
            }
        }
        internal static BulkCleanupPlan Prepare(Library library,DedicatedLibrary dedicated,string game,string downloads,BulkCleanupKind kind,Action<WorkProgress> progress=null)
        {
            RequireIdle(library);
            if(kind==BulkCleanupKind.AllMods||kind==BulkCleanupKind.ResetData)ExternalRootOverlay.RequireRemoved(library.Root);
            if(kind!=BulkCleanupKind.ZipOnly)ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var plan=new BulkCleanupPlan {Kind=kind,State=Fingerprint(library,dedicated),Game=game,Downloads=downloads};
            if(kind!=BulkCleanupKind.ZipOnly)
            {
                plan.Archives=library.BulkArchives(kind==BulkCleanupKind.InactiveMods);
                plan.DedicatedRetained=dedicated.BulkRetainedArtifacts();
            }
            if(kind==BulkCleanupKind.AllMods||kind==BulkCleanupKind.ResetData)
            {
                var state=library.Current();var d=dedicated.Current();
                if(Path.IsPathRooted(game??"")&&File.Exists(Path.Combine(game,"StarCraft II.exe")))
                    plan.Installed=ManagedCleanup.Scan(library,dedicated,game);
                else if(!String.IsNullOrWhiteSpace(state.active)||library.IsVanillaCcmActive||d.installed.Count>0)
                    throw new IOException("적용된 모드의 게임 경로를 확인할 수 없습니다. 게임 경로를 먼저 설정하세요.");
            }
            if(kind==BulkCleanupKind.ZipOnly||kind==BulkCleanupKind.ResetData)ScanZips(library,plan,progress);
            return plan;
        }
        internal static void VerifyArtifact(FileStream f,long bytes,string sha256,string identity)
        {
            f.Position=0;
            if(f.Length!=bytes||FileIdentity(f)!=identity||
                Data.HashOpen(f,System.Threading.CancellationToken.None)!=sha256)
                throw new IOException("생성 기록과 실제 파일이 일치하지 않습니다.");
        }
        internal static void RecycleVerifiedArtifact(string full,long bytes,string sha256,string identity,
            BulkCleanupJournal journal,string category,
            Action<string,string> beforeHandoff=null,
            Action<string,string> beforeStage=null,string approvedStamp=null)
        {
            if(category!="zip"&&category!="thumbnail"&&category!="readiness"&&category!="dedicated-variant"&&category!="generated-data"&&category!="campaign-bank")throw new InvalidOperationException("Unrecognized cleanup category.");
            VerifiedRecycle.RequireAvailable(full);
            using(var parents=new VerifiedRecycle.ParentPins(full))
            {
            string staged=Data.Under(Path.GetDirectoryName(full),".hangar-cleanup-"+Guid.NewGuid().ToString("N")+Path.GetExtension(full));
            CcmSaveArchive.NoLinks(full);CcmSaveArchive.NoLinks(staged);
            if(Data.CheckedAttributes(staged).HasValue)throw new IOException("보호 이동 경로가 이미 존재합니다.");
            string stagedStamp=null;
            using(var f=OpenZipForRename(full))
            {
                VerifiedRecycle.VerifyApprovedFile(f,bytes,sha256,identity,approvedStamp);
                if(category=="zip")LocalDeltaImport.RequireDisposableArchive(f);
                journal.Record(category+"-stage-before",new {source=full,staged,sha256,fileIdentity=identity});
                if(beforeStage!=null)beforeStage(full,staged);
                parents.Verify();
                RenameVerifiedHandle(f,staged);
                if(FileIdentity(f)!=identity)throw new IOException("보호 이동 후 파일 식별 정보가 변경되었습니다.");
                if(approvedStamp!=null)stagedStamp=VerifiedRecycle.ContentStamp(f);
                journal.Record(category+"-stage-after",new {source=full,staged,sha256,fileIdentity=identity});
            }
            if(Data.CheckedAttributes(full).HasValue)
                throw new IOException("기존 위치에 새 파일이 생겼습니다. 두 파일을 보존합니다.\n보호 파일: "+staged);
            CcmSaveArchive.NoLinks(staged);
            journal.Record(category+"-recycle-before",new {source=full,staged,sha256,fileIdentity=identity});
            string recycled=stagedStamp==null?VerifiedRecycle.Send(full,staged,bytes,sha256,identity,parents,beforeHandoff):
                VerifiedRecycle.SendApprovedFile(full,staged,bytes,sha256,identity,parents,beforeHandoff,stagedStamp);
            if(Data.CheckedAttributes(staged).HasValue||Data.CheckedAttributes(full).HasValue)
                throw new IOException("정리 후 경로 상태가 변경되었습니다. 등록 기록을 보존합니다.\n보호 위치: "+staged);
            journal.Record(category+"-recycle-confirmed",new {source=full,staged,recycled,sha256,fileIdentity=identity,bytes});
            }
        }
        static void RemoveZip(Library library,BulkCleanupPlan plan,RegisteredZip zip,BulkCleanupJournal journal)
        {
            string full;
            if(!TryOwnedZipPath(plan.Downloads,zip.path,out full)||!String.Equals(full,zip.path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("다운로드 경로가 변경되었습니다.");
            ExternalRootOverlay.RequireSourcePreserved(library.Root,full);
            MoveJournalWriter.JournalProof proof;
            var owners=Owners(library,out proof);
            if(proof==null||plan.ZipOwnersProof==null)
                throw new IOException("ZIP cleanup has no approved ownership ledger.");
            MoveJournalWriter.RequireProof(proof,plan.ZipOwnersProof);
            var matches=owners.Where(x=>String.Equals(x.path,full,StringComparison.OrdinalIgnoreCase)).ToList();
            DownloadOwner approved;
            if(matches.Count!=1||!plan.ApprovedZipOwners.TryGetValue(full,out approved)||!Data.SameState(approved,matches[0])||
                matches[0].campaignId!=zip.campaignId||!String.Equals(matches[0].sha256,zip.hash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("ZIP 소유권 기록이 변경되었습니다.");
            library.VerifyImportedDownload(matches[0],true);
            if(zip.bytes!=matches[0].bytes)throw new IOException("ZIP 크기 기록이 변경되었습니다.");
            string ledger=OwnersPath(library);
            using(var parents=new VerifiedRecycle.ParentPins(ledger))
            using(var pin=new FileStream(Data.IoPath(ledger),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                MoveJournalWriter.RequireProof(new MoveJournalWriter.JournalProof{
                    identity=FileIdentity(pin),sha=Data.HashOpen(pin,System.Threading.CancellationToken.None)},proof);
                parents.Verify();
                RecycleVerifiedArtifact(full,matches[0].bytes,zip.hash,matches[0].fileIdentity,journal,"zip"
                    );
                parents.Verify();
            }
            Library.RequireOptionalStateProof(ledger,proof);
            library.ForgetBulkZip(full,zip.hash);
            owners.Remove(matches[0]);plan.ZipOwnersProof=Library.WriteBoundJson(ledger,owners,proof);
        }
        internal static bool TryRemoveImportedZip(Library library,string downloads,Campaign item,string path)
        {
            if(item==null||String.IsNullOrWhiteSpace(path))return false;
            using(var gate=CcmTransitionGate.Enter(library.Root))
            {
                RequireIdle(library);
                string full;
                if(!TryOwnedZipPath(downloads,path,out full)||!File.Exists(full))return false;
                MoveJournalWriter.JournalProof proof;
                var rows=Owners(library,out proof).Where(x=>String.Equals(x.path,full,StringComparison.OrdinalIgnoreCase)).ToList();
                if(rows.Count!=1||rows[0].schema!=2||rows[0].campaignId!=item.id||rows[0].sha256!=item.versionKey)return false;
                var zip=new RegisteredZip {campaignId=item.id,path=full,hash=item.versionKey,bytes=rows[0].bytes};
                var plan=new BulkCleanupPlan{Downloads=downloads,ZipOwnersProof=proof};
                plan.ApprovedZipOwners.Add(full,rows[0]);
                var journal=BulkCleanupJournal.Begin(BulkCleanupJournal.StorageFolder(library.Root),new {kind="auto-zip",zip=zip,owner=rows[0]});
                try
                {
                    journal.Record("zip-before",zip);
                    RemoveZip(library,plan,zip,journal);
                    journal.Record("zip-after",zip);journal.Record("complete");return true;
                }
                catch(Exception error)
                {
                    try{journal.Record("failed",new {type=error.GetType().Name,message=error.Message});}catch{}
                    throw;
                }
            }
        }
        internal static List<string> Execute(Library library,DedicatedLibrary dedicated,BulkCleanupPlan plan,Action<WorkProgress> progress=null)
        {
            var result=new List<string>();
            string lockGame=Path.IsPathRooted(plan.Game??"")?plan.Game:null;
            using(var selection=plan.Reset==null?null:CcmTransitionGate.EnterStorageChange(library.Root,plan.Reset.FreshStorage,plan.Reset.PreferencePath))
            using(var downloadSelection=plan.Reset==null?null:CcmTransitionGate.EnterPreferenceChange(plan.Reset.DownloadPreferencePath))
            using(var gate=CcmTransitionGate.Enter(library.Root,lockGame))
            {
                RequireIdle(library);
                if(plan.Kind==BulkCleanupKind.AllMods||plan.Kind==BulkCleanupKind.ResetData)ExternalRootOverlay.RequireRemoved(library.Root);
                if(plan.Kind!=BulkCleanupKind.ZipOnly)ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!Data.SameJson(Fingerprint(library,dedicated),plan.State))
                    throw new IOException("확인 이후 적용 상태가 변경되었습니다. 정리 범위를 다시 확인하세요.");
                if(plan.Kind==BulkCleanupKind.ZipOnly||plan.Kind==BulkCleanupKind.ResetData)
                    Library.RequireOptionalStateProof(OwnersPath(library),plan.ZipOwnersProof);
                if(plan.Kind!=BulkCleanupKind.ZipOnly)
                {
                    var current=library.BulkArchives(plan.Kind==BulkCleanupKind.InactiveMods);
                    if(!Data.SameState(current,plan.Archives))throw new IOException("보관 버전 목록이 변경되었습니다. 정리를 다시 확인하세요.");
                    if(!Data.SameState(dedicated.BulkRetainedArtifacts(),plan.DedicatedRetained))
                        throw new IOException("전용 모드 보호 자료 목록이 변경되었습니다. 정리를 다시 확인하세요.");
                }
                if(plan.Kind==BulkCleanupKind.ResetData)
                {
                    if(plan.Reset==null)throw new IOException("확인된 초기화 계획이 없습니다.");
                    plan.Reset.VerifyBeforeMutation();
                }
                var journal=BulkCleanupJournal.Begin(plan.Reset==null?BulkCleanupJournal.StorageFolder(library.Root):plan.Reset.JournalFolder,
                    new {kind=plan.Kind.ToString(),storage=library.Root,game=plan.Game,downloads=plan.Downloads,
                        archives=plan.Archives.Select(x=>new {x.id,x.versionKey}).ToArray(),zips=plan.Zips,
                        approvedZipOwners=plan.ApprovedZipOwners.Values.ToArray(),preservedZips=plan.PreservedZips,
                        dedicatedRetained=plan.DedicatedRetained,reset=plan.Reset==null?null:plan.Reset.JournalPlan()});
                if(plan.Reset!=null)plan.Reset.Journal=journal;
                try
                {
                if(plan.Kind==BulkCleanupKind.AllMods||plan.Kind==BulkCleanupKind.ResetData)
                {
                    if(plan.Installed!=null&&(plan.Installed.ccmBranches>0||plan.Installed.dedicatedCampaigns>0))
                    {
                        journal.Record("restore-before");
                        var restored=ManagedCleanup.Run(library,dedicated,plan.Game,progress);
                        journal.Record("restore-result",new {restored.report,restored.afterVerified,restored.completed,restored.failed});
                        if(!restored.afterVerified||restored.failed.Count>0||restored.after.ccmBranches!=0||restored.after.dedicatedCampaigns!=0)
                            throw new IOException("게임 원본 복원이 끝나지 않아 보관 자료 정리를 중단했습니다.\n"+String.Join("\n",restored.failed)+"\n"+restored.report);
                        result.AddRange(restored.completed);
                    }
                    if(library.BulkAppliedKeys().Count!=0||dedicated.Current().installed.Count!=0)
                        throw new IOException("아직 적용된 모드가 있어 보관 자료를 삭제하지 않았습니다.");
                    if(plan.Reset!=null)plan.Reset.VerifyBeforeMutation();
                }
                if(plan.Kind!=BulkCleanupKind.ZipOnly)
                {
                    if(progress!=null)progress(new WorkProgress("정리할 보관 버전 확인"));
                    library.VerifyBulkArchiveTargets(plan.Archives,null,plan.Zips.Count==0);
                }
                // Keep the independently verified imported copy present
                // until every eligible downloaded ZIP has been handled.
                foreach(var zip in plan.Zips)
                {
                    RequireIdle(library);
                    if(progress!=null)progress(new WorkProgress("ZIP 정리 · "+Path.GetFileName(zip.path)));
                    journal.Record("zip-before",zip);
                    RemoveZip(library,plan,zip,journal);
                    journal.Record("zip-after",zip);
                }
                foreach(var item in plan.Archives)
                {
                    RequireIdle(library);
                    if(library.BulkAppliedKeys().Contains(item.id+"/"+item.versionKey))
                        throw new IOException("적용 중인 버전은 정리할 수 없습니다: "+item.id);
                    // The complete batch was verified before deleting
                    // any ZIP. Remove captures and checks a fresh full
                    // physical proof before this item's recycle. Between
                    // these two checks, re-read only the approved manifest.
                    var current=library.FindVersion(item.id,item.versionKey);
                    if(current==null||!Data.SameState(current,item))
                        throw new IOException("정리 확인 이후 보관 버전이 변경됐습니다: "+item.id);
                    if(progress!=null)progress(new WorkProgress("보관 모드 정리 · "+item.name));
                    journal.Record("archive-before",new {item.id,item.versionKey});
                    library.Remove(item.id,item.versionKey,RemovalKind.CampaignOnly,false,null,progress);
                    if(library.FindVersion(item.id,item.versionKey)!=null)
                        throw new IOException("보관 버전 삭제를 확인하지 못했습니다: "+item.id);
                    journal.Record("archive-after",new {item.id,item.versionKey});
                }
                if(plan.Kind!=BulkCleanupKind.ZipOnly)result.Add("보관 모드 "+plan.Archives.Count+"개 정리");
                if(plan.Kind!=BulkCleanupKind.ZipOnly)
                {
                    var retained=dedicated.BulkRetainedArtifacts();
                    journal.Record("dedicated-preserved-after",retained);
                    result.Add("전용 모드 보호 자료 "+retained.Count+"개 항목 보존");
                }
                if(plan.Kind==BulkCleanupKind.ZipOnly||plan.Kind==BulkCleanupKind.ResetData)
                {
                    result.Add("격납고 다운로드 ZIP "+plan.Zips.Count+"개 정리");
                    result.AddRange(plan.PreservedZips.Select(x=>"보존 · "+x));
                }
                if(plan.Kind==BulkCleanupKind.ResetData&&library.All().Count!=0)
                    throw new IOException("보관 모드가 남아 있어 초기화를 완료하지 않았습니다.");
                journal.Record(plan.Reset==null?"complete":"await-profile-close");
                result.Add("정리 기록: "+journal.ReportPath);
                }
                catch(Exception error)
                {
                    try{journal.Record("failed",new {type=error.GetType().Name,message=error.Message});}
                    catch(Exception logError){System.Diagnostics.Trace.WriteLine("Cleanup receipt: "+logError.GetType().Name);}
                    throw new IOException("정리가 중단됐습니다. 이전 상태와 완료된 항목을 기록에서 확인하세요.\n"+journal.ReportPath+"\n"+error.Message,error);
                }
            }
            return result;
        }
    }

    // Factory reset is deliberately split at the existing GUI close/reload
    // boundary. No browser cache is removed while its owning view is open.
    // The storage root can be shared with arbitrary user projects: never
    // recursively remove it or the downloads/game/Documents directories.
    internal sealed class FactoryResetRequest
    {
        readonly string storage,profile,preference,downloadPreference,game;
        readonly bool shared;
        readonly string preferenceSha,downloadPreferenceSha;
        readonly string browserGeneration,browserGenerationSha;
        sealed class BrowserTarget
        {
            public string role {get;set;}
            public string preferred {get;set;}
            public string actual {get;set;}
            public BrowserWorkPaths.OwnedProfile owned {get;set;}
        }
        readonly List<BrowserTarget> browserTargets=new List<BrowserTarget>();
        internal int ClearedBrowserCaches {get;private set;}
        internal int PreservedBrowserCaches {get;private set;}
        internal readonly string FreshStorage,RetainedProfile,JournalFolder;
        internal string PreferencePath {get{return preference;}}
        internal string DownloadPreferencePath {get{return downloadPreference;}}
        internal BulkCleanupJournal Journal;
        readonly List<System.Diagnostics.Process> guiBrowserProcesses=new List<System.Diagnostics.Process>();
        bool guiCaptured;
        bool guiTerminal;
        readonly List<ThumbnailOwnership.Receipt> ownedThumbnails;
        readonly List<ResetOwnedArtifact.Receipt> generatedProfile,generatedStorage;
        internal int RemovedGenerated {get;private set;}
        internal int PreservedGenerated {get;private set;}
        readonly List<DedicatedLibrary.VariantCleanupTarget> disposableVariants;
        internal int RemovedVariants {get;private set;}
        internal int PreservedVariants {get;private set;}
        readonly string readinessPath;
        readonly CcmReadinessProof.CleanupProof ownedReadiness;
        internal bool RemovedReadiness {get;private set;}
        internal bool PreservedReadiness {get;private set;}
        internal int RemovedThumbnails {get;private set;}
        internal int PreservedThumbnails {get;private set;}
        sealed class ProfileTarget
        {
            public string source {get;set;}
            public string retained {get;set;}
            public bool directory {get;set;}
        }
        readonly List<ProfileTarget> approved=new List<ProfileTarget>();
        static readonly string[] ProfileFiles={
            "apply.json","window.json","ui-theme.json","notifications.json","campaign-apply-modes.json",
            "ui-hub-favorites.json","ui-hub-layouts.json","ui-hub-layouts.json.previous","ui-hub-hidden-campaigns.json","ui-hub-custom-presets.json",
            "bank-folder-selection.json","bank-auto-link-options.json","bank-transition-backup-options.json",
            "ccm-difficulty.json","ccm-execution-method.json","battlenet-executable.json","ignored-app-update.json",
            "work-progress-window.json","direct-login.bin","direct-login.bin.region",
            "chat-identity-production-v1.dpapi","chat-identity.dpapi","storage.json","downloads.json",
            BrowserWorkPaths.GenerationFile
        };
        static readonly string[] ProfileFolders={"archive-browser","distribution-browser","windows","work-window-page","logs","startup-diagnostics","runtime",".hangar-reset-artifact-owners"};
        static string Full(string p){return Path.GetFullPath(p).TrimEnd('\\');}
        static bool Same(string a,string b){return String.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase);}
        static bool Contains(string root,string path){return Same(root,path)||Full(path).StartsWith(Full(root)+"\\",StringComparison.OrdinalIgnoreCase);}
        static void SafeRoot(string path)
        {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||Same(path,Path.GetPathRoot(path)))throw new IOException("초기화 폴더가 안전하지 않습니다.");
            CcmSaveArchive.NoLinks(path);
        }
        internal FactoryResetRequest(string root,string profileRoot,string preferenceFile,string downloadsFile,string selectedGame,bool isolated)
        {
            storage=Full(root);profile=Full(profileRoot);preference=Path.GetFullPath(preferenceFile);downloadPreference=Path.GetFullPath(downloadsFile);
            game=selectedGame;
            shared=!isolated;
            string expected=isolated?storage+"-profile":Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppChannel.Profile);
            if(!Same(profile,expected)||!Same(preference,isolated?Path.Combine(expected,"storage.json"):Storage.PreferenceFile)||
                !Same(downloadPreference,isolated?Path.Combine(expected,"downloads.json"):Storage.DownloadPreferenceFile))
                throw new IOException("현재 격납고 프로필과 초기화 경로가 일치하지 않습니다.");
            SafeRoot(storage);SafeRoot(profile);CcmSaveArchive.NoLinks(preference);CcmSaveArchive.NoLinks(downloadPreference);
            if(Contains(storage,profile)||Contains(profile,storage)||Contains(storage,AppDomain.CurrentDomain.BaseDirectory)||
                Contains(profile,AppDomain.CurrentDomain.BaseDirectory)||
                (!String.IsNullOrWhiteSpace(game)&&Path.IsPathRooted(game)&&(Contains(game,storage)||Contains(storage,game)||Contains(game,profile)||Contains(profile,game))))
                throw new IOException("게임·앱·보관소 경로가 겹쳐 초기화를 중단했습니다.");
            if(!isolated)
            {
                string docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if(!String.IsNullOrWhiteSpace(docs)&&(Contains(docs,storage)||Contains(storage,docs)||Contains(docs,profile)||Contains(profile,docs)))
                    throw new IOException("사용자 문서 폴더와 겹쳐 초기화를 중단했습니다.");
            }
            string id=Guid.NewGuid().ToString("N");
            browserGeneration=id;
            FreshStorage=Path.Combine(Path.GetDirectoryName(profile),"CampaignHangar-Reset-"+id);
            RetainedProfile=Path.Combine(Path.GetDirectoryName(profile),"CampaignHangar-Retained-"+id);
            JournalFolder=BulkCleanupJournal.ResetFolder(preference);
            SafeRoot(FreshStorage);SafeRoot(RetainedProfile);CcmSaveArchive.NoLinks(JournalFolder);
            if(Data.CheckedAttributes(FreshStorage).HasValue||Data.CheckedAttributes(RetainedProfile).HasValue)
                throw new IOException("새 초기화 또는 보호 보관소가 이미 존재합니다.");
            preferenceSha=OptionalHash(preference);downloadPreferenceSha=OptionalHash(downloadPreference);
            browserGenerationSha=OptionalHash(Data.Under(profile,BrowserWorkPaths.GenerationFile));
            foreach(var name in ProfileFiles)AddTarget(Data.Under(profile,name),false,"profile-"+name);
            foreach(var name in ProfileFolders)AddTarget(Data.Under(profile,name),true,"profile-"+name);
            string hubPreferred=BrowserWorkPaths.HubPreferred(profile),hubActual=BrowserWorkPaths.Profile(hubPreferred);
            if(Same(hubPreferred,hubActual))AddTarget(hubActual,true,"profile-ui-hub-webview");
            AddBrowserTarget("archive",Data.Under(profile,"archive-browser"),false);
            AddBrowserTarget("distribution",Data.Under(profile,"distribution-browser"),false);
            AddBrowserTarget("hub",hubPreferred,true);
            AddBrowserTarget("author",Data.Under(storage,"author-browser-profile"),true);
            AddTarget(downloadPreference,false,"shared-downloads.json");
            if(shared)
            {
                // These stores are explicitly shared across channels; never
                // sweep all readiness files or guess the browser compact path.
                AddTarget(CcmDirectLoginStore.DefaultPath,false,"shared-direct-login.bin");
                AddTarget(CcmDirectLoginStore.DefaultPath+".region",false,"shared-direct-login.bin.region");
            }
            if(Path.IsPathRooted(game??""))
            {
                readinessPath=shared?CcmReadinessProof.CachePath(storage,game):
                    CcmReadinessProof.CachePathIn(profile,storage,game);
                ownedReadiness=CcmReadinessProof.CaptureForCleanup(readinessPath);
                if(ownedReadiness==null)
                    AddTarget(readinessPath,false,"shared-current-readiness.bin");
            }
            ownedThumbnails=ThumbnailOwnership.Scan(Data.Under(storage,"thumbnails"));
            disposableVariants=new DedicatedLibrary(storage).ScanDisposableVariants();
            generatedProfile=ResetOwnedArtifact.Scan(profile,true);
            generatedStorage=ResetOwnedArtifact.Scan(storage,false);
            VerifyBeforeMutation();
        }
        static string OptionalHash(string path)
        {
            CcmSaveArchive.NoLinks(path);
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue)return null;
            if((attributes.Value&FileAttributes.Directory)!=0)throw new IOException("설정 파일 경로가 폴더입니다: "+path);
            return Data.Hash(path);
        }
        void AddBrowserTarget(string role,string preferred,bool compact,bool allowOwnership=true)
        {
            string actual=compact?BrowserWorkPaths.Profile(preferred):preferred;
            browserTargets.Add(new BrowserTarget{role=role,preferred=preferred,actual=actual,
                owned=allowOwnership?BrowserWorkPaths.CaptureOwnedProfile(preferred,actual):null});
        }
        // Called on the UI thread after the approved mode cleanup, while
        // WebView's own cache API is still available. No browser is opened
        // merely to clear an old profile. Unknown profiles are not adopted.
        internal async Task ClearActiveBrowserCaches(CoreWebView2 archive,CoreWebView2 distribution,CoreWebView2 hub)
        {
            if(Journal==null)throw new IOException("초기화 승인 기록이 없습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            VerifyBeforeMutation();
            foreach(var target in browserTargets)
            {
                var core=target.role=="archive"?archive:target.role=="distribution"?distribution:target.role=="hub"?hub:null;
                if(target.owned==null||core==null)
                {
                    if(Data.CheckedAttributes(target.actual).HasValue)
                    {
                        PreservedBrowserCaches++;
                        Journal.Record("browser-cache-preserved",new {target.role,target.actual,reason=target.owned==null?"unproven ownership":"inactive profile"});
                    }
                    continue;
                }
                Journal.Record("browser-cache-before",new {target.role,target.actual,target.owned});
                try
                {
                    await BrowserWorkPaths.ClearApprovedDiskCache(target.owned,core);
                }
                catch(Exception error)
                {
                    PreservedBrowserCaches++;
                    Journal.Record("browser-cache-preserved",new {target.role,target.actual,reason=error.GetType().Name,
                        detail=error.Message});
                    continue;
                }
                ClearedBrowserCaches++;
                Journal.Record("browser-cache-after",new {target.role,target.actual,kind="DiskCache"});
            }
        }
        internal void CaptureGuiBrowserProcesses(CoreWebView2 archive,CoreWebView2 distribution,CoreWebView2 hub)
        {
            if(Journal==null||guiCaptured||guiTerminal)throw new IOException("Invalid reset GUI handoff.");
            try
            {
                foreach(var target in browserTargets)
                {
                    var core=target.role=="archive"?archive:target.role=="distribution"?distribution:target.role=="hub"?hub:null;
                    if(core==null)continue;
                    if(!BrowserWorkPaths.Same(core.Environment.UserDataFolder,target.actual))
                        throw new IOException("활성 브라우저 프로필이 초기화 승인 경로와 다릅니다.");
                    int pid=checked((int)core.BrowserProcessId);
                    if(guiBrowserProcesses.Any(p=>p.Id==pid))continue;
                    System.Diagnostics.Process process;
                    try{process=System.Diagnostics.Process.GetProcessById(pid);}
                    catch(ArgumentException){continue;} // already exited
                    try
                    {
                        // Acquire the actual process handle now; a later PID
                        // reuse must not be treated as this browser.
                        var handle=process.Handle;
                        if(!String.Equals(process.ProcessName,"msedgewebview2",StringComparison.OrdinalIgnoreCase))
                            throw new IOException("브라우저 프로세스 식별이 일치하지 않습니다.");
                        guiBrowserProcesses.Add(process);
                    }
                    catch{process.Dispose();throw;}
                }
                Journal.Record("gui-close-requested",new {browserPids=guiBrowserProcesses.Select(p=>p.Id).ToArray()});
                guiCaptured=true;
            }
            catch{ReleaseGuiProcessHandles();throw;}
        }
        void ReleaseGuiProcessHandles()
        {
            foreach(var process in guiBrowserProcesses)process.Dispose();
            guiBrowserProcesses.Clear();
        }
        internal void CancelGuiClose(Exception failure=null)
        {
            if(guiTerminal)return;
            guiTerminal=true;guiCaptured=false;
            ReleaseGuiProcessHandles();
            if(Journal!=null)
            {
                if(failure==null)Journal.Record("gui-close-cancelled");
                else Journal.Record("gui-handoff-failed",new {type=failure.GetType().Name,reason=failure.Message});
            }
        }
        internal void FinishAfterGui()
        {
            if(!guiCaptured||guiTerminal||Journal==null)throw new IOException("유효한 GUI 초기화 인계 기록이 없습니다. 이전 요청은 다시 실행하지 않습니다.");
            guiTerminal=true;guiCaptured=false;
            try
            {
                Journal.Record("gui-disposed",new {browserPids=guiBrowserProcesses.Select(p=>p.Id).ToArray()});
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                foreach(var process in guiBrowserProcesses)
                {
                    int remaining=Math.Max(0,15000-(int)elapsed.ElapsedMilliseconds);
                    if(!process.WaitForExit(remaining))
                        throw new IOException("브라우저 프로필 리소스가 아직 사용 중입니다. 강제 종료하지 않고 초기화를 보류합니다.");
                }
                Journal.Record("gui-profile-released",new {browserCount=guiBrowserProcesses.Count});
            }
            catch(Exception error)
            {
                Journal.Record("failed",new {stage="gui-profile-release",reason=error.Message});
                throw;
            }
            finally{ReleaseGuiProcessHandles();}
            Finish();
        }
        void AddTarget(string source,bool directory,string name)
        {
            source=Path.GetFullPath(source);
            if(Same(source,preference)||approved.Any(t=>Same(t.source,source)))return;
            if(!Contains(profile,source)&&!Same(source,downloadPreference)&&
                !(shared&&Contains(Path.GetDirectoryName(preference),source)))
                throw new IOException("프로필 경계 밖 초기화 대상입니다.");
            var destination=Data.Under(RetainedProfile,name);
            if(approved.Any(t=>Same(t.retained,destination)))throw new IOException("보호 보관 경로가 중복됩니다.");
            approved.Add(new ProfileTarget {source=source,retained=destination,directory=directory});
        }
        internal object JournalPlan()
        {
            return new {oldStorage=storage,newStorage=FreshStorage,profile=profile,retainedProfile=RetainedProfile,
                sharedSettings=shared,preferencePath=preference,previousPreferenceSha256=preferenceSha,
                previousDownloadPreferenceSha256=downloadPreferenceSha,profileTargets=approved.ToArray(),
                ownedThumbnails=ownedThumbnails.ToArray(),ownedReadiness=ownedReadiness,disposableVariants=disposableVariants.ToArray(),
                browserTargets=browserTargets.ToArray(),newBrowserGeneration=browserGeneration,
                generatedProfile=generatedProfile.ToArray(),generatedStorage=generatedStorage.ToArray(),
                oldStorageRetained=true,unprovenCacheDeletion=false};
        }
        internal string Preview()
        {
            return "새 빈 보관소를 연결하고 현재 프로필의 아래 설정·캐시를 별도 보호 폴더로 이동합니다.\n"+
                "기존 보관소의 원본·복구 자료 및 이름만으로 소유권을 확인할 수 없는 자료는 물리 삭제하지 않습니다.\n"+
                (shared?"일반판과 개발판은 보관소·다운로드 경로 및 일부 로그인/준비 상태를 공유합니다. 공용 연결과 아래 공용 설정도 초기화됩니다. 다른 채널의 전용 프로필은 유지합니다.\n":"")+
                "기존 보관소: "+storage+"\n새 보관소: "+FreshStorage+"\n보호 설정·캐시: "+RetainedProfile+
                "\n복구 기록 폴더: "+JournalFolder+"\n"+
                "보호 이동 대상(종료 시 생성되는 설정 포함, 없는 항목은 건너뜀):\n"+
                String.Join(", ",approved.Select(t=>Path.GetFileName(t.source)).ToArray())+
                "\n생성 기록·파일 식별·SHA가 일치하는 썸네일 "+ownedThumbnails.Count+"개 ("+
                ownedThumbnails.Sum(x=>x.bytes).ToString("N0")+"바이트)는 휴지통으로 이동합니다. 변경되거나 기록이 없는 캐시는 보존합니다."+
                "\n경로 결합 및 검증 증거가 일치하는 준비 검증 캐시 "+(ownedReadiness==null?0:1)+"개를 휴지통으로 이동합니다."+
                "\n독립 ZIP에서 동일 내용을 복원할 수 있는 신규 생성 전용 변형 "+disposableVariants.Count+"개 ("+
                disposableVariants.Sum(x=>x.owner.bytes).ToString("N0")+"바이트)를 모든 전용 설치 제거 후 재검증하여 정리합니다. ZIP 및 원본 복구 자료는 보존하며, ZIP이 없거나 변경되면 변형도 유지합니다."+
                "\n생성 증거가 있는 브라우저 프로필 "+browserTargets.Count(t=>t.owned!=null)+"개 중 현재 열린 프로필만 WebView2 디스크 캐시 정리 API를 호출합니다. 쿠키·비밀번호·사이트 저장소는 해당 API에서 삭제하지 않습니다."+
                "\n작전실 브라우저는 새 프로필 경로를 사용합니다. 기존 기본·축약·비활성 경로와 복구 자료는 보존합니다. 운영 서명 키는 변경하지 않습니다."+
                "\n생성 증거가 일치하는 설정·실행 기록·진단 로그 "+(generatedProfile.Count+generatedStorage.Count)+"개 ("+
                generatedProfile.Concat(generatedStorage).Sum(x=>x.bytes).ToString("N0")+"바이트)를 휴지통으로 이동합니다. 플레이 기록은 별도의 동일한 최신 정상 사본을 확인할 때만 정리하며, 정상 사본·손상 백업·실제 Bank·Save는 보호합니다. 승인 이후 변경되거나 생성 증거가 없는 자료는 유지합니다."+
                "\n현재 브라우저 경로:\n"+String.Join("\n",browserTargets.Select(t=>t.role+" · "+t.actual+(t.owned==null?" (미확인)":" (생성 기록 확인)")).ToArray());
        }
        // A completed Bank move is not a pending transaction. Refuse to
        // detach an archive which still holds live-account data or unresolved
        // external records; this check never moves/restores any Bank.
        internal static void RequireNoDetachedBanks(string root)
        {
            // Repeat the recovery gate here as well as at the start of the
            // cleanup. Finish calls this immediately before publishing the
            // replacement storage, after the earlier RequireIdle check.
            if(BankPlaySafety.HasUnresolvedMove(root))
                throw new IOException("미완료 Bank 이동·정리 복구 기록이 있습니다. 기존 보관소를 유지합니다.");
            string stash=Data.Under(root,"bank-stash");
            for(string p=Path.GetFullPath(stash);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
                Data.CheckedAttributes(p);
            var stashAttributes=Data.CheckedAttributes(stash);
            if(!stashAttributes.HasValue)return;
            if((stashAttributes.Value&FileAttributes.Directory)==0)
                throw new IOException("Bank 보관 경로가 폴더가 아닙니다. 기존 보관소를 유지합니다.");
            string statePath=Data.Under(root,"bank-stash/state.json");
            CcmSaveArchive.NoLinks(statePath);
            var attributes=Data.CheckedAttributes(statePath);
            if(attributes.HasValue)
            {
                if((attributes.Value&FileAttributes.Directory)!=0)throw new IOException("뱅크 보관 기록을 읽을 수 없습니다.");
                var state=Data.Read<BankStashState>(statePath);
                if(state==null||state.version!=1||state.entries==null||String.IsNullOrWhiteSpace(state.documentsRoot))
                    throw new IOException("뱅크 보관 기록이 손상되었습니다. 기존 보관소를 유지합니다.");
                if(state.entries.Count!=0||(state.unavailable!=null&&state.unavailable.Count!=0))
                    throw new IOException("이전 보관소에 이동된 Bank 또는 외부 보관 기록이 남아 있습니다. 기존 보관소에서 복구 상태를 확인한 뒤 초기화하세요.");
            }
            // The existing writer permits historical storage-relative paths,
            // not just items/data. Unknown nonempty paths must not be
            // silently detached. Independent backup/history directories stay
            // in the old storage untouched; this is not deletion approval.
            int visited=0;
            var pending=new Stack<string>();
            foreach(string entry in Data.Entries(stash))
            {
                string name=Path.GetFileName(entry),path=Data.Under(stash,name);
                if(String.Equals(name,"state.json",StringComparison.OrdinalIgnoreCase))continue;
                var a=Data.CheckedAttributes(path);
                if(!a.HasValue)throw new IOException("Bank 보관 자료가 검사 중 변경됐습니다.");
                bool directory=(a.Value&FileAttributes.Directory)!=0;
                if(directory&&new[]{"full-backups","collision-history","reconciled-history"}
                    .Contains(name,StringComparer.OrdinalIgnoreCase))continue;
                if(!directory)throw new IOException("원장이 없는 Bank 보관 자료가 있습니다. 기존 보관소를 유지합니다.");
                pending.Push(path);
                if(++visited>100000)throw new IOException("Bank 보관 자료 검사 범위가 너무 큽니다. 기존 보관소를 유지합니다.");
            }
            while(pending.Count>0)
            {
                string folder=pending.Pop();
                CcmSaveArchive.NoLinks(folder);
                foreach(string entry in Data.Entries(folder))
                {
                    string path=Data.Under(folder,Path.GetFileName(entry));
                    var a=Data.CheckedAttributes(path);
                    if(!a.HasValue)throw new IOException("Bank 보관 자료가 검사 중 변경됐습니다.");
                    if((a.Value&FileAttributes.Directory)==0)
                        throw new IOException("원장이 없는 Bank 보관 자료가 있습니다. 기존 보관소를 유지합니다.");
                    if(++visited>100000)throw new IOException("Bank 보관 자료 검사 범위가 너무 큽니다. 기존 보관소를 유지합니다.");
                    pending.Push(path);
                }
            }
        }
        internal void VerifyBeforeMutation()
        {
            if(!Same(Storage.Resolve(preference),storage)||OptionalHash(preference)!=preferenceSha||
                OptionalHash(downloadPreference)!=downloadPreferenceSha||
                OptionalHash(Data.Under(profile,BrowserWorkPaths.GenerationFile))!=browserGenerationSha)
                throw new IOException("초기화 확인 이후 공용 보관소 설정이 변경되었습니다.");
            RequireNoDetachedBanks(storage);
            Storage.RequirePublicationAccess(preference);
            SafeRoot(FreshStorage);SafeRoot(RetainedProfile);
            if(Data.CheckedAttributes(FreshStorage).HasValue||Data.CheckedAttributes(RetainedProfile).HasValue)
                throw new IOException("초기화 또는 보호 보관 경로가 이미 존재합니다.");
            foreach(var target in approved)
            {
                CcmSaveArchive.NoLinks(target.source);
                var a=Data.CheckedAttributes(target.source);
                if(a.HasValue&&((a.Value&FileAttributes.Directory)!=0)!=target.directory)
                    throw new IOException("초기화 대상 종류가 일치하지 않습니다: "+target.source);
            }
        }
        static void TreeWithoutLinks(string directory)
        {
            CcmSaveArchive.NoLinks(directory);
            foreach(string entry in Data.Entries(directory))
            {
                string safe=Data.Under(directory,Path.GetFileName(entry));
                var a=Data.CheckedAttributes(safe);
                if(a.HasValue&&(a.Value&FileAttributes.Directory)!=0)TreeWithoutLinks(safe);
            }
        }
        List<ProfileTarget> ExistingTargets()
        {
            var result=new List<ProfileTarget>();
            foreach(var target in approved)
            {
                CcmSaveArchive.NoLinks(target.source);CcmSaveArchive.NoLinks(target.retained);
                var a=Data.CheckedAttributes(target.source);
                if(!a.HasValue)continue;
                if(((a.Value&FileAttributes.Directory)!=0)!=target.directory)
                    throw new IOException("확인한 설정·캐시의 종류가 변경됐습니다: "+target.source);
                if(target.directory)TreeWithoutLinks(target.source);
                if(Data.CheckedAttributes(target.retained).HasValue)
                    throw new IOException("보호 보관 위치가 이미 존재합니다: "+target.retained);
                result.Add(target);
            }
            return result;
        }
        void Retain(ProfileTarget target)
        {
            CcmSaveArchive.NoLinks(target.source);CcmSaveArchive.NoLinks(target.retained);
            if(!Same(Path.GetPathRoot(target.source),Path.GetPathRoot(target.retained)))
                throw new IOException("설정 보호는 동일 볼륨에서만 진행합니다.");
            if(target.directory)TreeWithoutLinks(target.source);
            Journal.Record("retain-before",target);
            // A same-volume rename preserves all bytes, including unexpected
            // user files. Never recursively delete on a name alone.
            if(target.directory)Data.MoveDirectoryWithRetry(target.source,target.retained);
            else File.Move(Data.IoPath(target.source),Data.IoPath(target.retained));
            if(Data.CheckedAttributes(target.source).HasValue||!Data.CheckedAttributes(target.retained).HasValue)
                throw new IOException("설정 보호 이동을 확인하지 못했습니다: "+target.source);
            Journal.Record("retain-after",target);
        }
        void PublishPreference()
        {
            if(OptionalHash(preference)!=preferenceSha)
                throw new IOException("보관소 설정이 변경되어 새 연결을 게시하지 않았습니다.");
            string backup=Data.Under(RetainedProfile,"previous-storage.json");
            if(preferenceSha!=null)
            {
                Journal.Record("old-preference-before",new {source=preference,retained=backup});
                Library.CopyVerifiedRecoveryNode(preference,backup,new OwnedFile{path="storage.json",hash=preferenceSha});
                if(Data.Hash(backup)!=preferenceSha||OptionalHash(preference)!=preferenceSha)
                    throw new IOException("기존 보관소 설정 보관을 확인하지 못했습니다.");
                Journal.Record("old-preference-after",new {retained=backup,sha256=preferenceSha});
            }
            Journal.Record("publish-before",new {oldStorage=storage,newStorage=FreshStorage,preference=preference});
            string temp=preference+".reset-"+Guid.NewGuid().ToString("N")+".tmp";
            CcmSaveArchive.NoLinks(temp);
            var next=new StoragePreference {path=FreshStorage,gameRoot=null,downloadsPath=Path.Combine(FreshStorage,"downloads")};
            Library.WriteRecoveryJsonNew(temp,next);
            string nextSha=Data.Hash(temp);
            if(!Data.SameState(Data.Read<StoragePreference>(temp),next))
                throw new IOException("초기화 새 설정의 내용이 변경되었습니다.");
            Journal.Record("publish-temp-ready",new {temporaryPreference=temp,sha256=nextSha});
            if(OptionalHash(preference)!=preferenceSha)throw new IOException("보관소 설정 게시 직전 변경이 감지됐습니다.");
            string displaced=preferenceSha==null?null:Data.Under(RetainedProfile,"displaced-storage.json");
            StartupRecords.PublishPrepared(preference,preferenceSha,temp,nextSha,displaced);
            if(!Same(Storage.Resolve(preference),FreshStorage)||!String.IsNullOrWhiteSpace(Storage.ResolveGame(preference,null)))
                throw new IOException("새 빈 보관소 설정을 확인하지 못했습니다.");
            Journal.Record("publish-after",new {oldStorage=storage,newStorage=FreshStorage,preferenceSha256=Data.Hash(preference)});
        }
        internal void Finish()
        {
            if(Journal==null)throw new IOException("초기화 승인 기록이 없습니다.");
            try
            {
            using(var selection=CcmTransitionGate.EnterStorageChange(storage,FreshStorage,preference))
            using(var downloadSelection=CcmTransitionGate.EnterPreferenceChange(downloadPreference))
            using(var gate=CcmTransitionGate.Enter(storage,Path.IsPathRooted(game??"")?game:null))
            {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            VerifyBeforeMutation();
            var library=new Library(storage);var dedicated=new DedicatedLibrary(storage);
            BulkCleanup.RequireIdle(library);
            if(library.BulkAppliedKeys().Count!=0||library.All().Count!=0||dedicated.Current().installed.Count!=0)
                throw new IOException("모드 정리가 끝나지 않아 초기화하지 않았습니다.");
            SafeRoot(storage);SafeRoot(profile);
            // Preflight the protected remainder before the first mutation.
            ExistingTargets();
            Journal.Record("generated-data-plan",new {profile=generatedProfile,storage=generatedStorage});
            foreach(var group in new[]{true,false})
                foreach(var receipt in group?generatedProfile:generatedStorage)
                {
                    try {ResetOwnedArtifact.Remove(group?profile:storage,group,receipt,Journal);RemovedGenerated++;}
                    catch(Exception error)
                    {
                        if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||
                            error is ArgumentException||error is InvalidOperationException||error is NotSupportedException||
                            error is System.Security.Cryptography.CryptographicException||error is System.Security.SecurityException))throw;
                        PreservedGenerated++;
                        Journal.Record("generated-data-preserved",new {receipt.kind,receipt.path,reason=error.Message});
                    }
                }
            var targets=ExistingTargets();
            Journal.Record("profile-plan",targets);
            Directory.CreateDirectory(RetainedProfile);
            foreach(var target in targets)Retain(target);
            if(ownedReadiness!=null)
            {
                try {CcmReadinessProof.RemoveApproved(readinessPath,ownedReadiness,Journal);RemovedReadiness=true;}
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is InvalidOperationException||error is System.Security.Cryptography.CryptographicException))throw;
                    PreservedReadiness=true;
                    Journal.Record("readiness-preserved",new {path=readinessPath,reason=error.Message});
                }
            }
            string thumbnailRoot=Data.Under(storage,"thumbnails");
            foreach(var receipt in ownedThumbnails)
            {
                try {ThumbnailOwnership.Remove(thumbnailRoot,receipt,Journal);RemovedThumbnails++;}
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is InvalidOperationException))throw;
                    PreservedThumbnails++;
                    Journal.Record("thumbnail-preserved",new {receipt.name,receipt.id,reason=error.Message});
                }
            }
            foreach(var variant in disposableVariants)
            {
                try {dedicated.RecycleDisposableVariant(variant,Journal);RemovedVariants++;}
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||
                        error is InvalidOperationException||error is NotSupportedException||error is System.Security.Cryptography.CryptographicException||
                        error is System.Security.SecurityException))throw;
                    PreservedVariants++;
                    Journal.Record("dedicated-variant-preserved",new {variant.owner.cachePath,reason=error.Message});
                }
            }
            RequireNoDetachedBanks(storage);
            Journal.Record("browser-generation-before",new {profile,generation=browserGeneration});
            BrowserWorkPaths.PublishGeneration(profile,browserGeneration);
            Journal.Record("browser-generation-after",new {profile,generation=browserGeneration});
            Journal.Record("new-storage-before",FreshStorage);
            Directory.CreateDirectory(FreshStorage);
            if(Data.Entries(FreshStorage).Any())throw new IOException("새 보관소가 비어 있지 않습니다.");
            PublishPreference();
            Journal.Record("complete",new {oldStorage=storage,newStorage=FreshStorage,retainedProfile=RetainedProfile,
                removedThumbnails=RemovedThumbnails,preservedThumbnails=PreservedThumbnails,
                removedReadiness=RemovedReadiness,preservedReadiness=PreservedReadiness,
                clearedBrowserCaches=ClearedBrowserCaches,preservedBrowserCaches=PreservedBrowserCaches,
                removedVariants=RemovedVariants,preservedVariants=PreservedVariants,
                removedGenerated=RemovedGenerated,preservedGenerated=PreservedGenerated});
            }
            }
            catch(Exception error)
            {
                try{Journal.Record("failed",new {type=error.GetType().Name,message=error.Message});}
                catch(Exception logError){System.Diagnostics.Trace.WriteLine("Reset receipt: "+logError.GetType().Name);}
                throw new IOException("초기화가 중단되었습니다. 복구 기록: "+Journal.ReportPath+"\n"+error.Message,error);
            }
        }
    }
}
