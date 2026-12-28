using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows.Forms;
using Microsoft.Win32;


namespace CampaignHangar
{
    static class Setup
    {
        [STAThread]
        static int Main(string[] args)
        {
            if(AppPrivilegePolicy.HandOffInteractive(ref args))return 0;
            bool privileged=AppPrivilegePolicy.IsPrivileged;
            int blocked=AppPrivilegePolicy.SetupBlock(args,privileged);
            if(blocked!=0)
            {
                if(blocked==AppPrivilegePolicy.AccessDenied)
                    MessageBox.Show(AppPrivilegePolicy.StandardUserNotice,"격납고 시작 권한",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                else Console.Error.WriteLine("Unsupported setup argument.");
                return blocked;
            }
            try
            {
                // A read-only check and an explicit removal operation must
                // not start the recovery helper as an elevated side effect.
                if(AppPrivilegePolicy.IsSetupCheck(args))
                {
                    string diagnostic=AppUninstall.InspectInterruptedUpdate(AppDomain.CurrentDomain.BaseDirectory);
                    if(diagnostic!=null){Console.WriteLine(diagnostic);return 1;}
                }
                else if(!AppPrivilegePolicy.IsRemoval(args))
                {
                    bool? started=AppUninstall.StartWithRecoveryChoice(AppDomain.CurrentDomain.BaseDirectory);
                    if(!started.HasValue)return 1;
                    if(started.Value)return 0;
                }
            }
            catch(Exception error)
            {
                if(AppPrivilegePolicy.IsSetupCheck(args))
                {
                    Console.WriteLine("업데이트 상태를 확인하지 못했습니다. 기존 파일과 보호 기록을 보존합니다. "+error.Message);
                    return 1;
                }
                if(AppUninstall.RecoveryChoice("업데이트 복구 중단","기록과 백업을 삭제하지 마세요.\n"+
                    error.Message+"\n\n계속 실패하면 개인 경로를 가린 뒤 진단 내용을 전달해 주세요.","안전 모드로 진단"))
                    AppUninstall.ShowSafeMode(AppDomain.CurrentDomain.BaseDirectory);
                return 1;
            }
            if(AppPrivilegePolicy.IsRemoval(args))
            {
                Application.EnableVisualStyles();
                string removalRoot=AppDomain.CurrentDomain.BaseDirectory;
                try{return args[0]=="--uninstall"?AppUninstall.Begin():AppUninstall.Worker(out removalRoot);}
                catch(Exception error){AppUninstall.ShowRemovalFailure(removalRoot,error);return 1;}
            }
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
            {
                if (key == null || Convert.ToInt32(key.GetValue("Release", 0)) < 528040)
                {
                    if (args.Length == 1 && args[0] == "--check") { Console.WriteLine(".NET Framework 4.8 required"); return 48; }
                    MessageBox.Show("이 앱은 .NET Framework 4.8이 필요합니다.\nWindows 업데이트로 설치한 뒤 다시 실행해 주세요.", "필수 구성요소");
                    return 48;
                }
            }
            if (args.Length == 1 && args[0] == "--check")
            { Console.WriteLine("WebView2 installed: " + ArchiveRuntime.Installed()); return ArchiveRuntime.Installed() ? 0 : 20; }
            Application.EnableVisualStyles();
            using (var form = new Form { Text = "캠페인 격납고 시작 준비", Width = 520, Height = 180, StartPosition = FormStartPosition.CenterScreen })
            {
                var label = new Label { Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter, Text = "필수 구성요소를 확인하고 있습니다." };
                form.Controls.Add(label);
                form.Shown += async delegate
                {
                    try
                    {
                        if (!ArchiveRuntime.Installed() && !await ArchiveRuntime.InstallAsync(form))
                        {
                            label.Text = "WebView2 설치를 진행하지 않았습니다.\n앱의 캠페인 기능은 사용할 수 있으며 아카이브에서 나중에 설치할 수 있습니다.";
                        }
                        Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CampaignHangar.exe"));
                        form.Close();
                    }
                    catch (Exception error)
                    {
                        if(AppUninstall.RecoveryChoice("격납고 시작 실패","본체를 시작하지 못했습니다.\n"+error.Message+
                            "\n개인 경로를 가린 뒤 진단 내용을 전달해 주세요.","안전 모드로 진단"))
                            AppUninstall.ShowSafeMode(AppDomain.CurrentDomain.BaseDirectory);
                        form.DialogResult=DialogResult.Abort;form.Close();
                    }
                };
                Application.Run(form);
                if(form.DialogResult==DialogResult.Abort)return 1;
            }
            return 0;
        }
    }
}
