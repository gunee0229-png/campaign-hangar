using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace CampaignHangar
{
    // Only credentials explicitly registered in this dialog are used. This
    // component never reads Blizzard credentials, tokens, cookies or memory.
    internal sealed class CcmDirectLoginAccount : IDisposable
    {
        internal string Email;
        internal string Password;
        internal string Region="KR";
        internal bool AccountRemembered;
        public void Dispose() { Email=null; Password=null; }
    }

    internal static class CcmDirectLoginStore
    {
        static readonly byte[] Entropy=Encoding.UTF8.GetBytes("CampaignHangar.DirectLogin.v1");
        internal static string DefaultPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CampaignHangar","direct-login.bin"); }
        }
        internal static bool Configured { get { return File.Exists(DefaultPath); } }
        internal static string PreferredRegion {get{return RegionPreference(DefaultPath);}}
        internal static string RegionPreference(string file)
        {
            string option=file+".region";
            try
            {
                AppUpdate.ProductFileProof proof;
                byte[] bytes=AppUpdate.ReadProductFile(option,256,out proof);
                return bytes!=null&&Data.Json.Deserialize<string>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'))=="US"?"US":"KR";
            }
            catch{return "KR";}
        }
        internal static void Save(string file,string email,string password)
        { SaveWithOptions(file,email,password,false); }
        internal static void SaveWithOptions(string file,string email,string password,bool accountRemembered)
        {SaveWithRegion(file,email,password,accountRemembered,"KR");}
        internal static void SaveWithRegion(string file,string email,string password,bool accountRemembered,string region)
        {
            SaveWithRegionCore(file,email,password,accountRemembered,region);
        }
        static void SaveWithRegionCore(string file,string email,string password,bool accountRemembered,string region)
        {
            if(region!="KR"&&region!="US")throw new InvalidDataException("접속 지역을 선택해 주세요.");
            email=(email??"").Trim();
            if(email.Length<3||email.Length>254||!email.Contains("@")||email.Contains("\n")||email.Contains("\r"))
                throw new InvalidDataException("로그인할 계정 이메일을 입력해 주세요.");
            if(String.IsNullOrEmpty(password)||password.Length>1024||password.Contains("\0")||
                password.Contains("\n")||password.Contains("\r"))
                throw new InvalidDataException("비밀번호를 입력해 주세요.");
            string folder=Path.GetDirectoryName(Path.GetFullPath(file));
            CcmSaveArchive.NoLinks(folder);
            Directory.CreateDirectory(folder);
            AppUpdate.ProductFileProof previous;
            byte[] previousBytes=AppUpdate.ReadProductFile(file,32768,out previous);
            var regionPrevious=AppUpdate.CaptureProductFile(file+".region");
            byte[] plain=Encoding.UTF8.GetBytes("3\n"+region+"\n"+email+"\n"+password+"\n"+(accountRemembered?"1":"0"));
            byte[] cipher=null;
            string publishedIdentity=null;
            try
            {
                cipher=ProtectedData.Protect(plain,Entropy,DataProtectionScope.CurrentUser);
                publishedIdentity=AppUpdate.PublishProductBytes(file,cipher,previous,()=>{
                    if(!AppUpdate.SameProductFile(AppUpdate.CaptureProductFile(file+".region"),regionPrevious))
                        throw new IOException("접속 지역 설정이 저장 중 변경되었습니다.");
                });
                try
                {
                    AppUpdate.PublishProductBytes(file+".region",Encoding.UTF8.GetBytes(Data.Json.Serialize(region)),regionPrevious);
                }
                catch(Exception failure)
                {
                    // The region sidecar is only a preference, but the
                    // selected login region must agree with the encrypted
                    // account. Restore only our own new account object.
                    try
                    {
                        var current=AppUpdate.CaptureProductFile(file);
                        if(current==null||current.identity!=publishedIdentity)
                            throw new IOException("저장 중 로그인 파일이 변경되었습니다.");
                        if(previousBytes==null)
                            AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(file,current.hash,current.identity);
                        else AppUpdate.PublishProductBytes(file,previousBytes,current);
                    }
                    catch(Exception restore)
                    {throw new AggregateException("접속 지역 설정 저장과 로그인 정보 복구를 완료하지 못했습니다.",failure,restore);}
                    throw;
                }
            }
            finally
            {
                Array.Clear(plain,0,plain.Length);
                if(cipher!=null)Array.Clear(cipher,0,cipher.Length);
                if(previousBytes!=null)Array.Clear(previousBytes,0,previousBytes.Length);
            }
        }
        internal static CcmDirectLoginAccount Read(string file)
        {
            AppUpdate.ProductFileProof proof;
            byte[] cipher=AppUpdate.ReadProductFile(file,32768,out proof),plain=null;
            if(cipher==null||cipher.Length<16)
                throw new InvalidDataException("직접 실행 로그인 등록 정보를 다시 확인해 주세요.");
            try
            {
                plain=ProtectedData.Unprotect(cipher,Entropy,DataProtectionScope.CurrentUser);
                string[] fields=Encoding.UTF8.GetString(plain).Split('\n');
                bool legacy=fields.Length==4&&fields[0]=="1";
                bool current=fields.Length==5&&(fields[0]=="2"||fields[0]=="3")&&(fields[4]=="0"||fields[4]=="1");
                if((!legacy&&!current)||(fields[1]!="KR"&&(fields[0]!="3"||fields[1]!="US"))||
                    String.IsNullOrWhiteSpace(fields[2])||String.IsNullOrEmpty(fields[3]))
                    throw new InvalidDataException("직접 실행 로그인 등록 정보가 올바르지 않습니다.");
                return new CcmDirectLoginAccount {Email=fields[2],Password=fields[3],Region=fields[1],
                    AccountRemembered=current&&fields[4]=="1"};
            }
            finally
            {
                Array.Clear(cipher,0,cipher.Length);
                if(plain!=null)Array.Clear(plain,0,plain.Length);
            }
        }
    }

    internal sealed class CcmDirectLoginSettingsDialog : Form
    {
        internal CcmDirectLoginSettingsDialog() : this(CcmDirectLoginStore.DefaultPath) {}
        internal CcmDirectLoginSettingsDialog(string accountFile)
        {
            Text="즉시 실행 로그인 설정"; StartPosition=FormStartPosition.CenterParent;
            string icon=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"assets","archive.ico");
            if(File.Exists(icon))Icon=new Icon(icon);
            ClientSize=new Size(680,345); MinimumSize=new Size(660,375);
            BackColor=GlassTheme.Background; ForeColor=GlassTheme.Text;
            Font=new Font("맑은 고딕",10); MinimizeBox=false; MaximizeBox=false;
            ShowInTaskbar=false;
            var grid=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(20),
                ColumnCount=2,RowCount=6};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var explanation=new Label {Text="즉시 실행에 사용할 계정과 접속 지역을 설정합니다.",
                Dock=DockStyle.Fill,AutoSize=false};
            grid.Controls.Add(explanation,0,0); grid.SetColumnSpan(explanation,2);
            var email=new TextBox {Name="directLoginEmail",AccessibleName="SC2 계정 이메일",Dock=DockStyle.Fill};
            var password=new TextBox {Name="directLoginPassword",AccessibleName="SC2 계정 비밀번호",
                UseSystemPasswordChar=true,Dock=DockStyle.Fill};
            grid.Controls.Add(new Label {Text="이메일",Dock=DockStyle.Fill},0,1);
            var remembered=new CheckBox {Name="directLoginAccountRemembered",Text="아이디 기록됨",
                AccessibleName="SC2 아이디 기록됨",AutoSize=true,Dock=DockStyle.Fill};
            string selectedRegion="KR";
            if(File.Exists(accountFile))
            {
                try {using(var registered=CcmDirectLoginStore.Read(accountFile)){
                    remembered.Checked=registered.AccountRemembered;email.Text=registered.Email;
                    password.Text=registered.Password;selectedRegion=registered.Region;
                }}catch{explanation.Text="저장된 로그인 정보를 불러오지 못했습니다. 다시 입력해 주세요.";}
            }
            var emailRow=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            emailRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            emailRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));
            emailRow.Controls.Add(email,0,0);emailRow.Controls.Add(remembered,1,0);
            grid.Controls.Add(emailRow,1,1);
            grid.Controls.Add(new Label {Text="비밀번호",Dock=DockStyle.Fill},0,2);
            var passwordRow=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));
            var showPassword=new CheckBox {Name="directLoginShowPassword",Text="비밀번호 표시",AutoSize=true,Dock=DockStyle.Fill};
            showPassword.CheckedChanged+=delegate {password.UseSystemPasswordChar=!showPassword.Checked;};
            passwordRow.Controls.Add(password,0,0);passwordRow.Controls.Add(showPassword,1,0);grid.Controls.Add(passwordRow,1,2);
            grid.Controls.Add(new Label {Text="접속 지역",Dock=DockStyle.Fill},0,3);
            var regions=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.LeftToRight,WrapContents=false,Margin=Padding.Empty};
            var kr=new CcmDifficultyChoice {Name="directLoginRegionKr",Text="KR",Appearance=Appearance.Button,AutoSize=false,Size=new Size(92,32),TextAlign=ContentAlignment.MiddleCenter,Checked=selectedRegion!="US"};
            var us=new CcmDifficultyChoice {Name="directLoginRegionUs",Text="US",Appearance=Appearance.Button,AutoSize=false,Size=new Size(92,32),TextAlign=ContentAlignment.MiddleCenter,Checked=selectedRegion=="US"};
            regions.Controls.Add(kr);regions.Controls.Add(us);grid.Controls.Add(regions,1,3);
            grid.RowStyles[4].Height=0;
            var actions=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
            var save=new MetalButton {GradientSurface=true,Text="저장",AccessibleName="직접 실행 로그인 저장",AutoSize=true};
            var cancel=new MetalButton {GradientSurface=true,Text="취소",DialogResult=DialogResult.Cancel,AutoSize=true};
            save.Click+=delegate {
                try
                {
                    CcmDirectLoginStore.SaveWithRegion(accountFile,email.Text,password.Text,remembered.Checked,us.Checked?"US":"KR");
                    password.Clear(); DialogResult=DialogResult.OK; Close();
                }
                catch(Exception error)
                {
                    string message=error is InvalidDataException?error.Message:
                        "로그인 정보를 저장하지 못했습니다. 등록 창에서 다시 확인해 주세요.";
                    MessageBox.Show(this,message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
                }
            };
            actions.Controls.Add(save); actions.Controls.Add(cancel);
            grid.Controls.Add(actions,0,5);grid.SetColumnSpan(actions,2);Controls.Add(grid);
            AcceptButton=save;CancelButton=cancel;
            FormClosed+=delegate {password.Clear();email.Clear();};
        }
    }

    // Preparation is bounded separately from credential input. The outer
    // request must not cancel a valid five-minute cold-client preparation at
    // the old two-minute input deadline. All times exclude foreground pauses.
    internal sealed class CcmLoginPhaseBudget
    {
        long formAt=-1;
        internal void FormVerified(long activeMilliseconds)
        {if(formAt<0)formAt=activeMilliseconds;}
        internal bool Expired(long activeMilliseconds)
        {return formAt<0?activeMilliseconds>=300000:activeMilliseconds-formAt>=120000;}
    }
    internal static class CcmDirectLogin
    {
        static bool KoreanRegion(string name)
        {
            string value=(name??"").Trim();
            return value=="KR"||value=="한국"||value=="대한민국"||
                value.Equals("Korea",StringComparison.OrdinalIgnoreCase)||
                value.Equals("Korean",StringComparison.OrdinalIgnoreCase);
        }
        static bool RegionMatches(string name,string desired)
        {string value=(name??"").Trim();return desired=="KR"?KoreanRegion(value):new[]{"US","미국","북미","Americas","United States"}.Any(x=>String.Equals(x,value,StringComparison.OrdinalIgnoreCase));}
        static bool LoginButton(string name)
        {
            string value=(name??"").Trim();
            return value=="로그인"||value=="접속"||value.Equals("Log In",StringComparison.OrdinalIgnoreCase)||
                value.Equals("Login",StringComparison.OrdinalIgnoreCase)||value=="시작";
        }
        static void RequireSession(string gameRoot,CcmGameSession session,Action verify,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();verify();
            if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(gameRoot)))
                throw new IOException("직접 실행 중 SC2가 바뀌어 로그인 정보를 전달하지 않았습니다.");
        }
        // Native fields use their semantic patterns. The custom SC2 form
        // uses verified rendered controls in the pinned foreground game;
        // neither path reads Blizzard artifacts or uses a clipboard.
        static bool Submit(string gameRoot,CcmGameSession session,Action verify,CancellationToken token,Action<string> trace)
        {
            string desiredRegion=CcmDirectLoginStore.PreferredRegion;
            RequireSession(gameRoot,session,verify,token);
            IntPtr hwnd;
            using(var process=Process.GetProcessById(session.Id))hwnd=process.MainWindowHandle;
            if(hwnd==IntPtr.Zero){trace("LOGIN_WINDOW_NOT_READY");return false;}
            AutomationElement[] items,edits,passwords,accounts,login,regions;
            // During client bootstrap SC2 replaces its native window/control tree.
            // Retry only this read-only snapshot, before accessing credentials or
            // invoking any native/visual input. A later submission is never replayed.
            try {
                var root=AutomationElement.FromHandle(hwnd);
                if(root==null||root.Current.ProcessId!=session.Id){trace("LOGIN_WINDOW_OWNER_NOT_MATCHED");return false;}
                items=root.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>()
                    .Where(e=>e.Current.ProcessId==session.Id&&!e.Current.IsOffscreen&&e.Current.IsEnabled).ToArray();
                if(items.Length>3000)throw new IOException("SC2 로그인 항목이 너무 많아 자동 입력을 중단했습니다.");
                edits=items.Where(e=>e.Current.ControlType==ControlType.Edit).ToArray();
                passwords=edits.Where(e=>e.Current.IsPassword).ToArray();
                accounts=edits.Where(e=>!e.Current.IsPassword).ToArray();
                login=items.Where(e=>e.Current.ControlType==ControlType.Button&&LoginButton(e.Current.Name)).ToArray();
                regions=items.Where(e=>RegionMatches(e.Current.Name,desiredRegion)).ToArray();
            }
            catch(ElementNotAvailableException) {
                trace("LOGIN_CONTROL_SNAPSHOT_REPLACED;inputSent=false;credentialAccess=false");
                return false;
            }
            // Do not infer a login form from a generic title or a single field.
            trace("LOGIN_CONTROL_COUNTS total="+items.Length+" edits="+edits.Length+
                " passwordFields="+passwords.Length+" accountFields="+accounts.Length+" loginButtons="+login.Length);
            if(passwords.Length!=1||accounts.Length!=1||login.Length!=1)
                return CcmDirectLoginVisual.Submit(gameRoot,session,verify,token,trace);
            trace("LOGIN_NATIVE_FORM_VERIFIED");
            var combos=items.Where(e=>e.Current.ControlType==ControlType.ComboBox).ToArray();
            object selectedRegionPattern;
            if(combos.Length!=1||!combos[0].TryGetCurrentPattern(SelectionPattern.Pattern,out selectedRegionPattern))
                return CcmDirectLoginVisual.Submit(gameRoot,session,verify,token,trace);
            var selectedRegion=(SelectionPattern)selectedRegionPattern;
            Func<bool> regionSelected=()=>selectedRegion.Current.GetSelection().Any(e=>RegionMatches(e.Current.Name,desiredRegion));
            if(!regionSelected())
            {
                object pattern;
                if(!combos[0].TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out pattern))
                    return CcmDirectLoginVisual.Submit(gameRoot,session,verify,token,trace);
                RequireSession(gameRoot,session,verify,token);((ExpandCollapsePattern)pattern).Expand();
                var choices=combos[0].FindAll(TreeScope.Descendants,Condition.TrueCondition)
                    .Cast<AutomationElement>().Where(e=>RegionMatches(e.Current.Name,desiredRegion)).ToArray();
                if(choices.Length!=1||!choices[0].TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
                    throw new IOException("선택한 접속 지역을 유일하게 확인하지 못했습니다.");
                RequireSession(gameRoot,session,verify,token);((SelectionItemPattern)pattern).Select();
                if(!regionSelected())throw new IOException("선택한 접속 지역을 확인하지 못했습니다.");
            }
            object accountPattern,passwordPattern,loginPattern;
            if(!accounts[0].TryGetCurrentPattern(ValuePattern.Pattern,out accountPattern)||
                !passwords[0].TryGetCurrentPattern(ValuePattern.Pattern,out passwordPattern)||
                !login[0].TryGetCurrentPattern(InvokePattern.Pattern,out loginPattern))
                throw new IOException("SC2 로그인 입력칸을 배경에서 제어할 수 없습니다.");
            var accountValue=(ValuePattern)accountPattern;
            var passwordValue=(ValuePattern)passwordPattern;
            if(passwordValue.Current.IsReadOnly)
                throw new IOException("SC2 로그인 입력칸이 준비되지 않았습니다.");
            using(var account=CcmDirectLoginStore.Read(CcmDirectLoginStore.DefaultPath))
            {
                RequireSession(gameRoot,session,verify,token);
                if(account.Region!=desiredRegion)throw new IOException("저장된 접속 지역 설정이 바뀌었습니다. 로그인 설정을 다시 저장해 주세요.");
                if(!account.AccountRemembered)
                {
                    if(accountValue.Current.IsReadOnly)throw new IOException("SC2 계정 입력칸이 준비되지 않았습니다.");
                    accountValue.SetValue(account.Email);
                }
                else trace("LOGIN_ACCOUNT_ENTRY_SKIPPED;remembered=true");
                RequireSession(gameRoot,session,verify,token);
                if(!String.Equals(accountValue.Current.Value,account.Email,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("SC2 계정 입력 확인에 실패해 비밀번호를 전달하지 않았습니다.");
                if(!regionSelected())throw new IOException("비밀번호 입력 전 접속 지역이 바뀌어 로그인하지 않았습니다.");
                passwordValue.SetValue(account.Password);
                RequireSession(gameRoot,session,verify,token);
                ((InvokePattern)loginPattern).Invoke();
            }
            // Submission is never labelled successful authentication. The
            // existing mission observer independently verifies the requested map.
            return true;
        }
        internal static async Task<bool> TrySubmitAsync(string gameRoot,long requestedUtcTicks,Action verify,Action<string> trace)
        {
            if(!CcmDirectLoginStore.Configured)return false;
            var clock=CcmActiveClock.StartNew();
            string previousObservation=null;
            int formVerified=0;
            Action<string> observe=message=>{
                if(message=="LOGIN_RENDERED_FORM_VERIFIED"||message=="LOGIN_NATIVE_FORM_VERIFIED")
                    Interlocked.Exchange(ref formVerified,1);
                if(message==previousObservation)return;
                previousObservation=message;
                if(trace!=null)trace(message);
            };
            while(clock.ElapsedMilliseconds<30000)
            {
                verify();
                var session=CcmDirectLaunch.Observe(gameRoot);
                if(session!=null)
                {
                    if(session.StartedUtcTicks<requestedUtcTicks-TimeSpan.TicksPerSecond*2)
                        throw new IOException("이번 즉시 실행에서 시작한 SC2를 확인하지 못했습니다.");
                    using(var cancellation=new CancellationTokenSource())
                    {
                        var pending=Task.Run(()=>Submit(gameRoot,session,verify,cancellation.Token,observe));
                        var activeLogin=CcmActiveClock.StartNew();
                        var budget=new CcmLoginPhaseBudget();
                        while(!pending.IsCompleted)
                        {
                            long elapsed=activeLogin.ElapsedMilliseconds;
                            if(Interlocked.CompareExchange(ref formVerified,0,0)!=0)budget.FormVerified(elapsed);
                            if(budget.Expired(elapsed))break;
                            verify();await Task.WhenAny(pending,Task.Delay(200));
                        }
                        if(!pending.IsCompleted)
                        {
                            cancellation.Cancel();
                            throw new IOException("SC2 로그인 화면 응답이 지연되어 자동 입력을 중단했습니다.");
                        }
                        bool submitted;
                        try {submitted=await pending;}
                        catch(OperationCanceledException) {throw;}
                        catch(IOException) {throw;}
                        catch(Exception error) {var cause=error.GetBaseException();observe("LOGIN_PROCESSING_ERROR;type="+cause.GetType().Name+";method="+(cause.TargetSite==null?"unknown":cause.TargetSite.Name));throw new IOException("SC2 로그인 화면을 처리하지 못했습니다.");}
                        if(submitted)return true;
                        if(CcmContinueNavigator.IsAuthenticatedDirectMenu(
                            await Task.Run(()=>CcmContinueNavigator.ReadBackgroundDirectMenu(gameRoot,session))))
                        {observe("LOGIN_NOT_REQUIRED_AUTHENTICATED_MENU");return false;}
                    }
                }
                await Task.Delay(500);
            }
            // An already-authenticated map may expose no login controls; the
            // caller proceeds to the independent map/HUD observer without input.
            observe("LOGIN_NOT_SUBMITTED_NO_UNIQUE_NATIVE_CONTROLS");

            return false;
        }
    }
}
