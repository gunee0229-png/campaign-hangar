using System;
using System.IO;

namespace CampaignHangar
{
    /// <summary>
    /// Game-file deployment and safe Bank availability are separate outcomes.
    /// A pending move is never proof that previously saved progress is usable.
    /// The launcher may install a mod but must not start SC2 in this state.
    /// </summary>
    internal static class BankPlaySafety
    {
        internal static bool HasUnresolvedMove(string storage)
        {
            return BankPlacement.HasPending(storage) || BankPlacement.HasPendingRepair(storage) ||
                UnlinkedBanks.HasPendingRecordedCleanup(storage);
        }
        internal const string Warning=
            "모드 파일은 적용할 수 있지만, 뱅크 이동·복구가 끝나지 않았습니다.\n\n"+
            "현재 스타2를 플레이하면 기존 진행 정보를 불러오지 못하거나 "+
            "같은 저장 경로에 새 뱅크가 생성·변경될 수 있습니다.\n\n"+
            "기존 뱅크·전체 백업·복구 기록은 임의로 삭제하지 않습니다. "+
            "설정의 '중단된 뱅크 보관·이동 복구' 또는 뱅크 관리의 '기존 보관본 복원'을 먼저 확인하세요. "+
            "충돌 파일이 있다면 덮어쓰지 않고 복구를 멈춥니다.\n\n"+
            "현재 적용된 CCM의 기존 진행이 복구됐다고 간주하지 마세요. "+
            "스타2 메뉴에서 직접 시작하는 플레이는 격납고가 차단할 수 없습니다. "+
            "독립 비CCM·전용 캠페인 실행은 일괄 차단하지 않습니다.";
    }

    /// <summary>
    /// Explicit recovery of a quarantined Bank journal. The game deployment
    /// may have moved on to another CCM: that is NEVER a reason to discard the
    /// old journal or to roll the game files back. BankPlacement.Rollback does
    /// its own SHA/ownership/path checks and refuses overwrites.
    /// </summary>
    internal static class BankQuarantineRecovery
    {
        // Automatic repair is determined by the committed game deployment,
        // never by a guess about which conflicting player progress is newer.
        internal static string RecoverAutomatically(string storage,string documents,
            string gameTransactionDirectory,string activeCampaign)
        {
            if(!BankPlacement.HasPending(storage))return "none";
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(Directory.Exists(gameTransactionDirectory))return "game-recovery-pending";
            var journal=BankPlacement.Pending(storage,documents);
            if(journal==null)throw new InvalidDataException("뱅크 복구 기록을 읽을 수 없습니다.");
            bool rawCompleted=journal.fullBackupSkipped && journal.toCampaign==null &&
                File.Exists(Path.Combine(storage,"vanilla-ccm-active.json"));
            if(String.Equals(activeCampaign,journal.toCampaign,StringComparison.Ordinal) || rawCompleted) {
                // An incomplete/conflicting prepared state is not authority
                // to replace a live Bank. Preserve it and report the reason.
                if(!BankPlacement.IsFullyPrepared(storage,documents,journal.fromCampaign,journal.toCampaign))
                    return "bank-state-not-prepared";
                BankPlacement.CompleteDeployment(storage,documents,journal,journal.toCampaign);
                return "finalized";
            }
            if(String.Equals(activeCampaign,journal.fromCampaign,StringComparison.Ordinal)) {
                BankPlacement.Rollback(storage,documents);
                return "rolledback";
            }
            return "deployment-owner-mismatch";
        }
        internal static string Recover(string storage,string documents,
            string gameTransactionDirectory,string activeCampaign)
        {
            if(!BankPlacement.HasPending(storage))return "none";
            if(Directory.Exists(gameTransactionDirectory))
                throw new IOException("게임 파일 전환도 미완료 상태입니다. "+
                    "게임 파일의 검증·복구를 먼저 완료해야 합니다.");
            var journal=BankPlacement.Pending(storage,documents);
            if(journal==null)
                throw new InvalidDataException("뱅크 복구 기록을 읽을 수 없습니다.");
            bool rawCcmBankRestoreCompleted=journal.fullBackupSkipped &&
                journal.toCampaign==null &&
                File.Exists(Path.Combine(storage,"vanilla-ccm-active.json"));
            if(String.Equals(activeCampaign,journal.toCampaign,
                StringComparison.Ordinal) || rawCcmBankRestoreCompleted)
            {
                try
                {
                    BankPlacement.CompleteDeployment(storage,documents,journal,
                        journal.toCampaign);
                    return "finalized";
                }
                catch(Exception error)
                {
                    if(error is OutOfMemoryException ||
                        error is OperationCanceledException)throw;
                    // The game may have been applied in mod-only mode while
                    // the Bank move remained partial. A verified reverse is
                    // the only safe fallback; never discard journal/bytes.
                }
            }
            BankPlacement.Rollback(storage,documents);
            return "rolledback";
        }
    }
}
