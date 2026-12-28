using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace CampaignHangar
{
    static class Program
    {
        // The normal application and the isolated GUI regression exercise
        // the same disposal and reset completion boundaries.
        internal static bool RunHangarWindow(Func<Hangar> create,out FactoryResetRequest reset)
        {
            bool reload;
            using(var form=create())
            {
                Application.Run(form);
                reload=form.ReloadRequested;
                reset=form.PendingDataReset;
            }
            return reload;
        }
        internal static string CompleteResetAfterWindow(FactoryResetRequest reset)
        {
            reset.FinishAfterGui();
            return "새 빈 보관소 연결 및 승인된 설정 보호 완료.\n확인된 썸네일 정리 "+reset.RemovedThumbnails+"개 · 정리 중 보존 "+reset.PreservedThumbnails+"개\n확인된 준비 검증 캐시 정리 "+(reset.RemovedReadiness?1:0)+"개 · 승인 후 보존 "+(reset.PreservedReadiness?1:0)+"개\nWebView 디스크 캐시 정리 API 완료 "+reset.ClearedBrowserCaches+"개 · 미확인/비활성 보존 "+reset.PreservedBrowserCaches+"개\n독립 ZIP 복원이 확인된 전용 변형 정리 "+reset.RemovedVariants+"개 · 승인 후 보존 "+reset.PreservedVariants+"개\n생성 설정·기록·진단 로그 정리 "+reset.RemovedGenerated+"개 · 승인 후 보존 "+reset.PreservedGenerated+"개\n기존 보관소와 복구 자료, 확인하지 못한 캐시는 보존했습니다.\n보호 설정: "+reset.RetainedProfile+"\n복구 기록: "+reset.Journal.ReportPath;
        }
        [STAThread]
        static int Main(string[] args)
        {
            if(AppPrivilegePolicy.HandOffInteractive(ref args))return 0;
            int privilegeBlock=AppPrivilegePolicy.MainBlock(args,AppPrivilegePolicy.IsPrivileged);
            if(privilegeBlock!=0)
            {
                // This guard precedes ALL UI/QA dispatch and profile access,
                // including a direct Explorer "Run as administrator".
                if(privilegeBlock==AppPrivilegePolicy.AccessDenied&&args.Length==0)
                    MessageBox.Show(AppPrivilegePolicy.StandardUserNotice,"격납고 실행 권한",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                else Console.Error.WriteLine("Unsupported or privileged Hangar entry point.");
                return privilegeBlock;
            }
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            // A rejected or unavailable command must never fall through to
            // the normal GUI, acquire the singleton, or touch startup state.
            if(args.Length!=0)
            {
                Console.Error.WriteLine("Unsupported command or argument count.");
                return 2;
            }
            bool mutexCreated = false;
            using (var mutex = new Mutex(false, "Local\\CampaignHangarPreview", out mutexCreated))
            {
                // `createdNew == false` only says that a named mutex object
                // already exists. It does NOT prove another Hangar still
                // owns it: a previous process can terminate while owning the
                // mutex, leaving an abandoned object alive through another
                // process's open handle. Acquire the mutex itself instead of
                // treating object existence as a live second instance.
                bool ownsSingleInstanceMutex=false;
                try { ownsSingleInstanceMutex=mutex.WaitOne(0); }
                catch (System.Threading.AbandonedMutexException)
                {
                    // The previous owner died. Windows grants ownership to
                    // this thread when it throws AbandonedMutexException.
                    ownsSingleInstanceMutex=true;
                    System.Diagnostics.Trace.WriteLine(
                        "CampaignHangarPreview mutex was abandoned; recovered exclusive ownership.");
                }
                if (!ownsSingleInstanceMutex)
                {
                    MessageBox.Show("커캠 격납고가 이미 실행 중입니다.\n게임 파일 보호를 위해 개발판과 배포판도 동시에 실행하지 않습니다.");
                    return 1;
                }
                try
                {
                    if (!mutexCreated)
                        System.Diagnostics.Trace.WriteLine(
                            "CampaignHangarPreview existing mutex object acquired exclusively; no concurrent owner remains.");
                    try
                    {
                        bool? started=AppUninstall.StartWithRecoveryChoice(AppDomain.CurrentDomain.BaseDirectory);
                        if(!started.HasValue)return 1;
                        if(started.Value)return 0;
                    }
                    catch(Exception error){StartupDiagnostics.Show(error);return 1;}
                    try { AppUninstall.RefreshAfterUpdate(AppDomain.CurrentDomain.BaseDirectory); }
                    catch (Exception error) { System.Diagnostics.Trace.WriteLine("App removal receipt: " + error.Message); }
                    try
                    {
                        if(!Storage.RecoverRelocationWithReport(Storage.PreferenceFile,question=>MessageBox.Show(question,"보관소 이동 복구",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes,message=>MessageBox.Show(message,"보관소 이동 확인",MessageBoxButtons.OK,MessageBoxIcon.Warning)))return 0;
                    }
                    catch(Exception error){StartupDiagnostics.Show(error);return 1;}
                    try
                    {
                        var unfinished=BulkCleanupJournal.ReviewReports(Storage.Resolve(Storage.PreferenceFile),Storage.PreferenceFile);
                        if(unfinished.Count>0)
                            MessageBox.Show("완료되지 않은 정리·초기화 기록이 있습니다. 자동 재실행하지 않습니다.\n"+
                                String.Join("\n",unfinished.Take(6))+"\n\n기존 보관소와 실제 파일 상태를 확인한 뒤 추가 정리를 진행하세요.",
                                "정리 복구 기록",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                    catch(Exception error)
                    {
                        MessageBox.Show("정리 복구 기록을 확인하지 못했습니다. 추가 정리 전 기존 자료를 확인하세요.\n"+error.Message,
                            "정리 복구 기록",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                    bool reload,storageRetried=false;
                    do
                    {
                        try
                        {
                            if(!Storage.RecoverRelocationWithReport(Storage.PreferenceFile,question=>MessageBox.Show(question,"보관소 이동 복구",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes,message=>MessageBox.Show(message,"보관소 이동 확인",MessageBoxButtons.OK,MessageBoxIcon.Warning)))return 0;
                            FactoryResetRequest reset;
                            reload=RunHangarWindow(()=>new Hangar(),out reset);
                            if(reset!=null)
                            {
                                // Browser/profile owners have been disposed.
                                // No untrusted command-line reset path exists.
                                try
                                {
                                    MessageBox.Show(CompleteResetAfterWindow(reset),
                                        "격납고 초기화",MessageBoxButtons.OK,MessageBoxIcon.Information);
                                    reload=true;
                                }
                                catch(Exception error)
                                {
                                    MessageBox.Show("격납고 초기화가 일부 완료되지 않았습니다.\n보호 자료는 유지합니다.\n\n"+error.Message,
                                        "초기화 보류",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                                    return 1;
                                }
                            }
                        }
                        catch (ProcessTimeStore.StartupCanceledException)
                        {
                            return 0; // Recovery was declined; leave the source file intact.
                        }
                        catch (ActivityStore.StartupCanceledException)
                        {
                            // The user explicitly chose not to exclude a damaged
                            // play-records file. Leave everything untouched.
                            return 0;
                        }
                        catch (Exception error)
                        {
                            if(storageRetried||!Storage.IsAccessFailure(error)){StartupDiagnostics.Show(error);return 1;}
                            storageRetried=true;
                            try{reload=Storage.RecoverAccess(error);}
                            catch(Exception failure){StartupDiagnostics.Show(failure);return 1;}
                            if(!reload)return 1;
                        }
                    } while (reload);
                }
                finally
                {
                    // Release on the same UI thread that acquired the mutex.
                    // Otherwise a clean Hangar exit leaves an abandoned
                    // singleton object and blocks the next launch.
                    try { mutex.ReleaseMutex(); }
                    catch (ApplicationException error)
                    { System.Diagnostics.Trace.WriteLine("CampaignHangarPreview mutex release: " + error.Message); }
                }
            }
            return 0;
        }
    }
}

