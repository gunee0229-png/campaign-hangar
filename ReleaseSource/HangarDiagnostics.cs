using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Management;
using System.Windows.Forms;
using System.Drawing;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32;

namespace CampaignHangar
{
    // Only fixed labels, validated numeric fields and local timestamps enter a report.
    internal static class HangarDiagnostics
    {
        const string ReceiptName = "campaign-hangar-installed-files.json";
        const string Unknown = "확인 불가";
        internal static readonly string[] Names = {"CampaignHangar.exe","CampaignHangarUpdater.exe","CampaignHangarSetup.exe"};
        internal static readonly string[] Labels = {"본체","업데이터","설치 구성 요소"};
        public sealed class Record { public int schema{get;set;} public string product{get;set;} public string version{get;set;} public List<Entry> files{get;set;} }
        public sealed class Entry { public string name{get;set;} public string sha256{get;set;} }

        static bool Plain(string file)
        {
            string path=Path.GetFullPath(file);
            if(path.StartsWith(@"\\",StringComparison.Ordinal))return false;
            for(string f=path;!String.IsNullOrEmpty(f);f=Path.GetDirectoryName(f))
                if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        static string SmallFile(string file,int limit)
        {
            if(!Plain(file))return null;
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if(input.Length>limit)return null;
                var data=new byte[limit+1];int n=0,k;
                while(n<data.Length && (k=input.Read(data,n,data.Length-n))>0)n+=k;
                return n>limit?null:Encoding.UTF8.GetString(data,0,n).TrimStart('\uFEFF');
            }
        }
        static Record Load(string dir)
        {
            try{
                string s=SmallFile(Path.Combine(dir,ReceiptName),262144);
                if(s==null)return null;
                var r=new JavaScriptSerializer{MaxJsonLength=262144,RecursionLimit=8}.Deserialize<Record>(s);
                if(r!=null && r.schema==1 && r.product=="CampaignHangar.release" && r.files!=null)return r;
            }catch{}
            return null;
        }
        internal static string VersionText(string v)
        {
            Version value;
            return v!=null && Regex.IsMatch(v,@"\A[0-9]{1,4}(\.[0-9]{1,4}){3}\z") && Version.TryParse(v,out value)
                ? value.ToString():Unknown;
        }
        static string FileStatus(string dir,int index,Record r)
        {
            try{
                string file=Path.Combine(dir,Names[index]);
                if(!Plain(file))return "링크 경로 · 검사 생략";
                string actual;
                using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var sha=SHA256.Create())
                {
                    if(stream.Length>128L*1024*1024)return "크기 범위 초과";
                    actual=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
                }
#if DIAG_STANDALONE
                if(actual==DiagnosticBaseline.Hashes[index])return "동봉 기준판 "+DiagnosticBaseline.Version+" 일치";
#endif
                var items=r==null?null:r.files.Where(x=>x!=null&&x.name==Names[index]).ToArray();
                if(items==null||items.Length!=1||!Regex.IsMatch(items[0].sha256??"",@"\A[0-9A-Fa-f]{64}\z"))
                    return "있음 · 대조 기준 없음";
                return String.Equals(actual,items[0].sha256,StringComparison.OrdinalIgnoreCase)?"설치 기록 일치":"설치 기록과 다름";
            }catch(FileNotFoundException){return "파일 없음";}catch(DirectoryNotFoundException){return Unknown;}catch{return Unknown;}
        }
        static string FileSystem(string dir)
        {
            try{
                var fmt=new DriveInfo(Path.GetPathRoot(dir)).DriveFormat;
                foreach(var known in new[]{"NTFS","exFAT","FAT32","ReFS"})
                    if(String.Equals(fmt,known,StringComparison.OrdinalIgnoreCase))return known;
                return "기타";
            }catch{return Unknown;}
        }
        static string WindowsBuild()
        {
            try{
                int build;
                if(Int32.TryParse(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","") as string,out build)
                    && build>=7600 && build<=99999)return "Windows 빌드 "+build;
            }catch{}
            return Unknown;
        }
        static string Protection()
        {
            try{
                using(var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender","SELECT RealTimeProtectionEnabled,AntivirusSignatureVersion FROM MSFT_MpComputerStatus"))
                using(var results=search.Get())
                foreach(ManagementObject row in results)using(row){
                    object enabled=row["RealTimeProtectionEnabled"];
                    return (enabled is bool?((bool)enabled?"켜짐":"꺼짐"):Unknown)+" · 정의 "+VersionText(row["AntivirusSignatureVersion"] as string);
                }
            }catch{}
            return Unknown;
        }
        static string Antivirus()
        {
            try{
                var labels=new HashSet<string>();
                using(var search=new ManagementObjectSearcher(@"root\SecurityCenter2","SELECT displayName FROM AntiVirusProduct"))
                using(var results=search.Get())
                foreach(ManagementObject row in results)using(row){
                    var raw=row["displayName"] as string??"";
                    labels.Add(new[]{"Defender","Avast","AVG","ESET","Norton","AhnLab","Kaspersky","McAfee","Bitdefender","알약"}.FirstOrDefault(
                        n=>raw.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0)??"기타");
                }
                return labels.Count==0?Unknown:String.Join(", ",labels.OrderBy(x=>x));
            }catch{return Unknown;}
        }
        internal static string Target(string path)
        {
            if(String.IsNullOrEmpty(path))return null;
            var found=new List<string>();
            foreach(var match in Regex.Matches(path,@"(?:[\\/]|:_|->)(CampaignHangar(?:-Setup|Setup|Updater)?(?:-[0-9]{1,4}(?:\.[0-9]{1,4}){3})?(?: \([0-9]+\))?\.(?:exe|zip)|WebView2Loader\.dll|Microsoft\.Web\.WebView2\.(?:Core|WinForms)\.dll)(?=$|->|[;|])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Cast<Match>())
            {
                string n=match.Groups[1].Value.ToLowerInvariant();
                if(!n.StartsWith("campaignhangar",StringComparison.Ordinal)&&
                    !Regex.IsMatch(path,@"[\\/]CampaignHangar[\\/]",RegexOptions.IgnoreCase))continue;
                string label=n.EndsWith(".zip")?"배포 ZIP":n.Contains("updater")?"업데이터":n.Contains("setup")?"설치기":n.EndsWith(".dll")?"WebView2":"본체";
                var number=Regex.Match(n,@"-([0-9]{1,4}(?:\.[0-9]{1,4}){3})");
                if(number.Success)label+=" "+VersionText(number.Groups[1].Value);
                if(!found.Contains(label)&&found.Count<4)found.Add(label);
            }
            return found.Count==0?null:String.Join(" → ",found);
        }
        static volatile string lastError;
        internal static void Note(Exception e,bool update)
        {
            if(e==null||e is OperationCanceledException)return;
            string category=e is UnauthorizedAccessException?"권한 거부":e is FileNotFoundException?"파일 없음":
                e is DirectoryNotFoundException?"폴더 없음":e is InvalidDataException?"데이터 검증 실패":
                e is System.Net.WebException?"네트워크 오류":e is IOException?"파일 입출력 오류":
                e is TimeoutException?"시간 초과":e is NullReferenceException?"개체 참조 오류":"기타 오류";
            lastError=Stamp(DateTime.Now)+(update?" · 업데이트 · ":" · 앱 · ")+category+" (0x"+e.HResult.ToString("X8",CultureInfo.InvariantCulture)+")";
        }
        static string Stamp(DateTime? dt)
        {
            return dt.HasValue?dt.Value.ToLocalTime().ToString("MM-dd HH:mm",CultureInfo.InvariantCulture):"시각 미상";
        }
        internal static string DefenderEvent(int code,DateTime? when,IDictionary<string,string> fields)
        {
            string path,threat,action,id;
            if(!fields.TryGetValue("Path",out path))return null;
            var target=Target(path);
            if(target==null)return null;
            fields.TryGetValue("Threat Name",out threat);
            fields.TryGetValue("Action ID",out action);
            fields.TryGetValue("Threat ID",out id);
            // Never echo raw provider text, including unrecognized threat names.
            string name=new[]{"Trojan:Script/Wacatac.B!ml","Trojan:Win32/Wacatac.B!ml","Trojan:Win32/Wacatac.H!ml",
                "Trojan:Win32/Wacatac.B!rfn","Trojan:Win32/Bearfoos.A!ml","Trojan:Win32/Malgent!MSR","Trojan:Script/Wacatac.H!ml"}
                .FirstOrDefault(t=>String.Equals(t,threat,StringComparison.OrdinalIgnoreCase));
            if(name==null)name=Regex.IsMatch(id??"",@"\A[0-9]{1,10}\z")?"위협 ID "+id:"기타 탐지";
            string state=(code==1116||code==1006)?"탐지":(code==1117||code==1007)?
                (action=="2"?"격리":action=="3"?"제거":action=="10"?"차단":"조치 기록"):"조치 실패";
            return Stamp(when)+" · "+state+" · "+target+" · "+name;
        }
        static void Events(StringBuilder report,bool defender)
        {
            string log=defender?@"Microsoft-Windows-Windows Defender/Operational":"Application";
            string filter=defender?"(EventID=1116 or EventID=1117 or EventID=1118 or EventID=1119 or EventID=1006 or EventID=1007 or EventID=1008)":
                "((EventID=1000 and Provider[@Name='Application Error']) or (EventID=1002 and Provider[@Name='Application Hang']))";
            int hits=0;
            try{
                var query=new EventLogQuery(log,PathType.LogName,"*[System["+filter+" and TimeCreated[timediff(@SystemTime) <= 2592000000]]]"){ReverseDirection=true};
                using(var reader=new EventLogReader(query))
                for(int i=0;i<300&&hits<(defender?4:2);i++)
                using(var ev=reader.ReadEvent()){
                    if(ev==null)break;
                    var fields=new Dictionary<string,string>();
                    foreach(var field in XDocument.Parse(ev.ToXml()).Descendants().Where(x=>x.Name.LocalName=="Data"))
                        fields[(string)field.Attribute("Name")??""]=field.Value;
                    string line=null;
                    if(defender)line=DefenderEvent(ev.Id,ev.TimeCreated,fields);
                    else{
                        string app;
                        if(fields.TryGetValue("AppName",out app)||fields.TryGetValue("ExeFileName",out app)){
                            int index=Array.FindIndex(Names,n=>String.Equals(n,app,StringComparison.OrdinalIgnoreCase));
                            if(index>=0)line=Stamp(ev.TimeCreated)+" · "+Labels[index]+(ev.Id==1000?" 비정상 종료":" 응답 없음");
                        }
                    }
                    if(line!=null){report.AppendLine(line);hits++;}
                }
                if(hits==0)report.AppendLine("조회 범위 내 관련 기록 없음");
            }catch{report.AppendLine("기록 조회 불가");}
        }
        internal static string Archive(string text)
        {
            var match=Regex.Match(text??"", @"\A(\d{4}-\d{2}-\d{2}T[0-9:.]+Z) pid=[0-9]+ Windows=([0-9]{1,5}) (retry|failed|deferred until startup)\s*\z");
            DateTime when;
            if(!match.Success||!DateTime.TryParseExact(match.Groups[1].Value,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out when)
                ||when<DateTime.UtcNow.AddDays(-30)||when>DateTime.UtcNow.AddMinutes(2))return null;
            string state=match.Groups[3].Value;
            return Stamp(when)+" · 최종 보호 기록 보관 "+(state=="retry"?"재시도":state=="failed"?"실패":"시작 시까지 보류")+" · Windows "+match.Groups[2].Value;
        }
        static string RecentArchive()
        {
            try{
                foreach(var file in new DirectoryInfo(Path.GetTempPath()).EnumerateFiles("CampaignHangar-archive-*.log")
                    .Where(f=>Regex.IsMatch(f.Name,@"\ACampaignHangar-archive-[0-9a-f]{32}\.log\z")).Take(512)
                    .OrderByDescending(f=>f.LastWriteTimeUtc).Take(20)){
                    try{string line=Archive(SmallFile(file.FullName,512));if(line!=null)return line;}catch{}
                }
                return "보관 오류 기록 없음";
            }catch{return "보관 오류 기록 조회 불가";}
        }
        internal static bool Candidate(string dir)
        {
            try{return dir!=null&&Plain(dir)&&new[]{ReceiptName,Names[0],Names[1],Names[2]}.Any(n=>File.Exists(Path.Combine(dir,n)));}catch{return false;}
        }
        internal static string Report(string dir)
        {
            var b=new StringBuilder();
            b.AppendLine("[커캠 격납고 오류 제보]");
            if(Candidate(dir)){
                var r=Load(dir);
                string version=Unknown;
                foreach(string n in Names){
                    try{
                        var f=Path.Combine(dir,n);
                        if(!Plain(f))continue;
                        version=VersionText(FileVersionInfo.GetVersionInfo(f).FileVersion);
                        if(version!=Unknown){b.AppendLine("격납고 "+version+" ("+Labels[Array.IndexOf(Names,n)]+" 기준)");break;}
                    }catch{}
                }
                if(version==Unknown)b.AppendLine("격납고 "+VersionText(r==null?null:r.version)+" (설치 기록 기준)");
                b.AppendLine(WindowsBuild()+" · "+FileSystem(dir));
                for(int i=0;i<Names.Length;i++)b.AppendLine(Labels[i]+" · "+FileStatus(dir,i,r));
            } else b.AppendLine(WindowsBuild()+" · 설치 폴더 미확인");
            bool admin=false;
            try{using(var user=WindowsIdentity.GetCurrent())admin=new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
                b.AppendLine("진단 실행 권한 · "+(admin?"관리자":"일반"));}catch{}
            b.AppendLine().AppendLine("등록 백신 · "+Antivirus()).AppendLine("Defender 실시간 보호 · "+Protection());
            b.AppendLine("■ 이 PC의 Defender 기록 (최근 30일, 이전 버전 포함)");
            Events(b,true);
            b.AppendLine().AppendLine("■ 이 PC의 오류 기록 (최근 30일)");
            if(lastError!=null)b.AppendLine(lastError);
            Events(b,false);
            b.AppendLine(RecentArchive());
            b.AppendLine().Append("■ 발생 상황과 재현 방법 (여기에 작성)");
            return b.ToString();
        }
        internal static bool CopyReport(string report)
        {
            try{Clipboard.SetText(report,TextDataFormat.UnicodeText);return true;}catch{return false;}
        }
        internal static void Open(IWin32Window owner)
        {
            using(var dialog=new ReportWindow())dialog.ShowDialog(owner);
        }

        internal sealed class ReportWindow:Form
        {
            readonly TextBox preview=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle,BackColor=Color.FromArgb(20,30,44),ForeColor=Color.White};
            readonly Button copy=ActionButton("진단 결과 복사");
            readonly Button refresh=ActionButton("다시 진단");
            readonly Button choose=ActionButton("설치 폴더 선택");
            readonly Label state=new Label{AutoSize=true,MaximumSize=new Size(590,0),ForeColor=Color.LightSteelBlue,Margin=new Padding(0,6,0,10)};
            string dir=AppDomain.CurrentDomain.BaseDirectory;
            static Button ActionButton(string caption)
            {
                return new Button{Text=caption,AutoSize=true,FlatStyle=FlatStyle.Flat,Padding=new Padding(7,4,7,4),Margin=new Padding(0,6,8,0),BackColor=Color.FromArgb(35,54,79),ForeColor=Color.White};
            }
            public ReportWindow()
            {
                Text="커캠 격납고 · 오류 진단 및 제보";
                Font=new Font("맑은 고딕",10);AutoScaleMode=AutoScaleMode.Dpi;
                StartPosition=FormStartPosition.CenterScreen;
                MinimumSize=new Size(460,410);ClientSize=new Size(650,640);
                BackColor=Color.FromArgb(12,21,34);ForeColor=Color.White;
                MinimizeBox=false;
                var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(18)};
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                foreach(int i in new[]{0,0,100,0,0})panel.RowStyles.Add(new RowStyle(i==0?SizeType.AutoSize:SizeType.Percent,i));
                panel.Controls.Add(new Label{Text="오류 진단 및 제보",AutoSize=true,Font=new Font(Font.FontFamily,15,FontStyle.Bold),Margin=Padding.Empty},0,0);
                panel.Controls.Add(state,0,1);panel.Controls.Add(preview,0,2);
                panel.Controls.Add(new Label{Text="경로·계정·원본 로그는 제외됩니다. 위 내용만 복사하며 자동 전송하지 않습니다.",AutoSize=true,ForeColor=Color.LightSteelBlue,Margin=new Padding(0,8,0,2)},0,3);
                var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Margin=Padding.Empty};
                copy.BackColor=Color.FromArgb(0,93,160);copy.Enabled=false;
                buttons.Controls.Add(copy);buttons.Controls.Add(refresh);
#if DIAG_STANDALONE
                buttons.Controls.Add(choose);
#else
                choose.Visible=false;buttons.Controls.Add(choose);
#endif
                var close=ActionButton("닫기");close.DialogResult=DialogResult.Cancel;CancelButton=close;buttons.Controls.Add(close);
                panel.Controls.Add(buttons,0,4);Controls.Add(panel);
                choose.Click+=delegate{
                    using(var pick=new FolderBrowserDialog{Description="CampaignHangar.exe가 있던 설치 폴더를 선택하세요.",ShowNewFolderButton=false}){
                        if(pick.ShowDialog(this)!=DialogResult.OK)return;
                        if(!Candidate(pick.SelectedPath)){state.Text="격납고 설치 파일 또는 설치 기록이 있는 폴더를 선택하세요.";return;}
                        dir=pick.SelectedPath;Reload();
                    }
                };
                refresh.Click+=delegate{Reload();};
                copy.Click+=delegate{
                    state.Text=CopyReport(preview.Text)?"복사했습니다. 게시글에 붙여넣고 발생 상황을 적어 주세요.":"복사하지 못했습니다. 미리보기에서 Ctrl+A, Ctrl+C를 눌러 주세요.";
                };
                Shown+=delegate{Reload();};
            }
            async void Reload()
            {
                copy.Enabled=refresh.Enabled=choose.Enabled=false;
                state.Text="이 PC에서 진단 기록을 확인하고 있습니다…";preview.Clear();
                try{
                    string folder=dir;
                    var task=Task.Run(()=>Report(folder));
                    if(await Task.WhenAny(task,Task.Delay(15000))!=task)throw new TimeoutException();
                    var result=await task;
                    if(IsDisposed||Disposing)return;
                    preview.Text=result;copy.Enabled=true;
                    state.Text=Candidate(folder)?"게시 전 내용을 확인하세요. 이전 버전의 기록도 포함될 수 있습니다.":"설치 폴더 선택으로 파일도 확인할 수 있습니다. 아래 기록은 그대로 복사할 수 있습니다.";
                }catch{if(!IsDisposed)state.Text="진단을 완료하지 못했습니다. 잠시 후 다시 시도하세요.";}
                finally{if(!IsDisposed)refresh.Enabled=choose.Enabled=true;}
            }
        }
#if DIAG_STANDALONE && !DIAG_TEST
        [STAThread] public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ReportWindow());
        }
#endif
    }
}

