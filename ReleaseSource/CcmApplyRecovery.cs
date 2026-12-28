using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CampaignHangar
{
    internal static class CcmApplyRecovery
    {
        internal static bool Eligible(Campaign item, string mode, Exception error)
        {
            if (!CampaignApplyMode.ForCcm(item) || mode == CampaignApplyMode.Ccm ||
                mode == CampaignApplyMode.CcmFull ||
                error == null || error is OperationCanceledException ||
                error is UnauthorizedAccessException || error is InvalidDataException ||
                error is DirectoryNotFoundException || error is FileNotFoundException ||
                error is OutOfMemoryException || error is AggregateException)
                return false;
            for (Exception current = error; current != null; current = current.InnerException)
            {
                int win32 = current.HResult & 0xffff;
                // Deployment code can wrap the original cause in IOException.
                // Never reinterpret a canceled, security-blocked, missing or
                // corrupt operation as a recoverable mod compatibility issue.
                if (win32 == 5 || win32 == 32 || win32 == 33 || win32 == 39 ||
                    win32 == 112 || win32 == 225 || win32 == 226 ||
                    win32 == 995 || win32 == 1223 ||
                    current is CcmSaveArchive.IncompleteSave ||
                    current is OperationCanceledException ||
                    current is UnauthorizedAccessException ||
                    current is System.Security.SecurityException ||
                    current is InvalidDataException ||
                    current is DirectoryNotFoundException ||
                    current is FileNotFoundException ||
                    current is OutOfMemoryException ||
                    current is AggregateException)
                    return false;
            }
            return error is IOException || error is InvalidOperationException;
        }
        internal static AppDialog RecoveryDialog(Campaign item,Exception error)
        {
            var dialog=new AppDialog("캠페인 적용 재시도",item.name+" 적용을 완료하지 못했습니다.\n"+
                "원인: "+error.Message+"\n\n현재 방식으로 재시도하면 설정을 유지하고 한 번 더 적용합니다.\n"+
                "CCM+격납고 호환으로 설치하면 성공 후 이 캠페인만 호환 방식으로 바뀝니다. 공용 모드가 충돌할 수 있습니다.",
                "CCM+격납고 호환으로 설치","취소");
            dialog.AddAuxiliaryAction("현재 방식으로 재시도",()=>dialog.DialogResult=DialogResult.Retry);
            dialog.EnableWrappedActions();
            return dialog;
        }
    }
    public sealed partial class Hangar
    {
        async Task<bool> OfferOriginalCcmRecovery(Campaign item, string versionKey, Exception error)
        {
            if(Data.IsCrcError(error)&&!isolated)
            {
                if(AppDialog.Confirm(this,error.Message+
                    "\n\n읽지 못한 파일은 새 버전으로 기록하지 않았습니다. 정상 ZIP이나 다른 버전을 선택해 설치할까요?",
                    "파일 읽기 실패","ZIP 선택","취소"))
                    await ReinstallInstalled(library.Installed(item.id)??item,true);
                return false;
            }
            // Only a rolled-back deployment failure can offer another mode.
            // Canceled consent, damaged bytes, security blocks and pending
            // Bank/game journals must never be treated as compatibility issues.
            if (!CcmApplyRecovery.Eligible(item, applyModeStore.Resolve(item), error) ||
                Directory.Exists(Path.Combine(root, "transaction")) ||
                BankPlacement.HasPending(root) || library.HasPendingVanillaOperation)
            {
                Error(error);
                return false;
            }
            // Never start a replacement install if completing the one-item
            // preference change would also activate dormant overrides for
            // other installed campaigns.
            string scopeBlocked;
            try {scopeBlocked=applyModeStore.SingleCampaignRecoveryBlockReason(item);}
            catch(Exception preferenceError)
            {
                Error(new IOException("CCM 복구 설정을 읽을 수 없어 자동 재설치를 시작하지 않았습니다.",
                    preferenceError));
                return false;
            }
            if(scopeBlocked!=null)
            {
                AddJob("개별 CCM 복구 제안 보류 · "+scopeBlocked);
                Error(new InvalidOperationException(scopeBlocked,error));
                return false;
            }
            string selectedGame = game.Text;
            try { await Task.Run(() => library.ValidateVanillaCandidate(item.id, selectedGame, versionKey)); }
            catch (Exception blocked)
            {
            AddJob("CCM+격납고 호환 재설치 사전 확인 미완료 · " + blocked.Message);
                Error(error);
                return false;
            }
            AddJob("충돌방지 적용 실패 · 이전 상태 복구 후 CCM+격납고 호환 선택 가능 · " + error.Message);
            DialogResult choice;
            using(var dialog=CcmApplyRecovery.RecoveryDialog(item,error))
                choice=dialog.ShowDialog(this);
            if(choice==DialogResult.Retry)
                return await ApplyInstalledVersionCore(item,versionKey,recoveryRetry:true);
            if(choice!=DialogResult.OK)
            {
                status.Text=item.name+" · 적용을 취소했습니다. 기존 설정을 유지합니다.";
                return false;
            }
            if (!await ApplyVanillaCcmVersion(item, versionKey, true)) return false;
            try {
                applyModeStore.SetSingleCampaignRecovery(item);
            }
            catch (Exception preferenceError)
            {
                Error(new IOException("CCM+격납고 호환 설치는 완료했지만 캠페인별 설정을 저장하지 못했습니다.",
                    preferenceError));
                return true;
            }
            status.Text = item.name + " · CCM+격납고 호환 설치 완료";
            installedView.Reload(catalogue);
            if (hubReady) await PushLiveHubData();
            return true;
        }
    }
}
