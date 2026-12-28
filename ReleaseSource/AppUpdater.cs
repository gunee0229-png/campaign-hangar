using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace CampaignHangar
{
    static class AppUpdater
    {
        [STAThread]
        static int Main(string[] args)
        {
            int blocked=AppPrivilegePolicy.UpdaterBlock(AppPrivilegePolicy.IsPrivileged);
            if(blocked!=0)
            {
                MessageBox.Show(AppPrivilegePolicy.StandardUserNotice,"앱 업데이트 권한",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return blocked;
            }
            Application.EnableVisualStyles();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try
            {
                if(args.Length==4&&args[0]=="--recover")
                    throw new IOException("이전 앱의 복구 요청은 현재 승인 절차를 지원하지 않습니다. 설치 파일과 보호 기록을 보존합니다.");
                if(args.Length==4&&args[0]==AppUninstall.RecoveryWorkerCommand)
                {
                    string recoveryRoot=Path.GetFullPath(args[1]).TrimEnd(Path.DirectorySeparatorChar);
                    WaitForParent(Int32.Parse(args[2]),Int64.Parse(args[3]),recoveryRoot,true);
                    if(!AppUninstall.RecoveryApproved())return 1;
                    string result;
                    using(var gate=new Mutex(false,"Local\\CampaignHangarPreview"))
                    {
                        if(!Acquire(gate))throw new IOException("다른 격납고 작업이 진행 중입니다.");
                        try
                        {
                            result=AppUninstall.RecoverApprovedUpdate(recoveryRoot,typeof(AppUpdater).Assembly.Location);
                        }
                        finally {gate.ReleaseMutex();}
                    }
                    if(result=="none")throw new IOException("복구 대상이 변경됐습니다. 격납고를 직접 실행해 상태를 확인하세요.");
                    if(AppUninstall.RecoveryChoice("앱 업데이트 복구",result=="rolled-back"?
                        "이전 버전으로 복구했습니다.":"업데이트 복구 확인을 마쳤습니다.","격납고 실행"))
                    {
                        if(AppUninstall.HasInterruptedUpdate(recoveryRoot))throw new IOException("새 복구 기록이 있습니다.");
                        using(var app=Process.Start(new ProcessStartInfo(Path.Combine(recoveryRoot,"CampaignHangar.exe")){
                            WorkingDirectory=recoveryRoot,UseShellExecute=false}))
                            if(app==null)throw new IOException("격납고를 시작하지 못했습니다.");
                    }
                    return 0;
                }
                bool isolatedCheck=false;
                if (args.Length != 3 && !isolatedCheck) throw new ArgumentException("앱에서 업데이트를 시작하세요.");
                string workspace = AppDomain.CurrentDomain.BaseDirectory;
                string target = Path.GetFullPath(args[1]), zip = Path.Combine(workspace, "release.zip");
                string manifest=Path.Combine(workspace,"release.json");
                AppUpdate.RejectReparsePath(manifest);
                string manifestText;
                using(var input=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var output=new MemoryStream())
                {
                    AppUpdate.CopyBounded(input,output,32768);
                    manifestText=new System.Text.UTF8Encoding(false,true).GetString(output.ToArray()).TrimStart('\uFEFF');
                }
                var release = AppUpdate.ParseAuthenticated(manifestText);
                if (!AppUpdate.IsNewer(release)) throw new InvalidDataException("새 버전이 아닙니다.");
                string incomingVersion=new Version(release.version).ToString();
                AppUpdate.RequireNewerInstallVersion(Path.Combine(target,"CampaignHangar.exe"),incomingVersion);
                WaitForParent(Int32.Parse(args[0]),Int64.Parse(args[2]),target,false);
                string staged = Path.Combine(workspace, "staged");
                var authenticatedHashes=AppUpdate.Extract(release, zip, staged);
                string backup = Path.Combine(workspace, "previous-version");
                using(var gate=new Mutex(false,"Local\\CampaignHangarPreview"))
                {
                    if(!Acquire(gate))throw new IOException("다른 격납고 작업이 진행 중입니다.");
                    try {
                        AppUninstall.FinishForMaintenance(target);
                        AppUninstall.ReplaceWithRecovery(staged,target,backup,typeof(AppUpdater).Assembly.Location,
                        authenticatedHashes:authenticatedHashes,authenticatedVersion:incomingVersion,
                        requireNewerInstalledVersion:true);}
                    finally {gate.ReleaseMutex();}
                }
                string restartArguments="";
                try
                {
                    using (var restarted=Process.Start(new ProcessStartInfo(Path.Combine(target, "CampaignHangar.exe")) {
                        WorkingDirectory = target,
                        Arguments = restartArguments
                    }))
                        if(restarted==null)throw new IOException("앱 프로세스가 시작되지 않았습니다.");
                }
                catch(Exception error)
                {
                    MessageBox.Show("업데이트 파일과 설치 기록은 갱신되었습니다.\n앱을 자동으로 다시 시작하지 못했습니다. 직접 실행해 주세요.\n"+error.Message,
                        "앱 다시 시작 실패",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    return 3;
                }
                return 0;
            }
            catch (Exception error)
            {
                if(args.Length==4&&(args[0]=="--recover"||args[0]==AppUninstall.RecoveryWorkerCommand))
                {
                    AppUninstall.RecoveryChoice("복구 또는 실행 중단",error.Message+
                        "\n보호 기록과 백업을 삭제하지 마세요. 개인 경로를 가린 뒤 진단 내용을 전달해 주세요.",null);
                    return 1;
                }
                string securityNotice = AppUpdate.SecurityBlockMessage(error);
                MessageBox.Show("앱 업데이트를 완료하지 못했습니다.\n" +
                    (securityNotice ?? error.Message) +
                    (securityNotice == null
                        ? "\n\n기존 파일 백업과 다운로드 자료는 다음 폴더에 보관됩니다.\n" +
                            AppDomain.CurrentDomain.BaseDirectory
                        : "\n\n격납고의 기존 설치 상태를 유지하고 안전성 확인을 기다려 주세요."),
                    "앱 업데이트 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
        static bool Acquire(Mutex gate)
        {
            try{return gate.WaitOne(0);}
            catch(AbandonedMutexException){return true;}
        }
        static void WaitForParent(int pid,long ticks,string root,bool recovery)
        {
            using(var parent=Process.GetProcessById(pid))
            {
                string path=Path.GetFullPath(parent.MainModule.FileName);
                if((!String.Equals(path,Path.Combine(root,"CampaignHangar.exe"),StringComparison.OrdinalIgnoreCase)&&
                    !(recovery&&String.Equals(path,Path.Combine(root,"CampaignHangarSetup.exe"),StringComparison.OrdinalIgnoreCase)))||
                    parent.StartTime.ToUniversalTime().Ticks!=ticks)
                    throw new InvalidDataException("업데이트할 실행 앱을 확인할 수 없습니다.");
                if(recovery)AppUninstall.WriteRecoveryReady();
                else File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ready"),"ready");
                if(!parent.WaitForExit(120000))throw new IOException("앱이 종료되지 않았습니다. 업데이트를 취소합니다.");
            }
        }
    }
}
