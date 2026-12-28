using System;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    /// <summary>
    /// Explicit opt-in resolution of a real pending Bank rollback collision.
    /// A different newly-created Bank is SHA-copied into a unique private
    /// archive BEFORE its old occupied path is freed for verified rollback.
    /// No merge, no overwrite, no guessed owner. Never run automatically.
    /// </summary>
    internal static class BankConflictPreservation
    {
        internal sealed class Candidate
        {
            internal string path, expectedSha, currentSha, verifiedPath, stateSha;
            internal string journalId;
            internal long bytes, verifiedBytes;
            internal MoveJournalWriter.JournalProof stateProof,liveProof,verifiedProof;
        }
        internal sealed class Result
        {
            internal string archivedBank,manifest,restored;
        }
        static string Accounts(string docs)
        {
            return Path.Combine(Path.GetFullPath(docs),"StarCraft II","Accounts");
        }
        static void VerifyNoLinks(string path)
        {
            for(string current=Path.GetFullPath(path);
                !String.IsNullOrWhiteSpace(current);)
            {
                Data.CheckedAttributes(current);
                string parent=Path.GetDirectoryName(current);
                if(String.IsNullOrEmpty(parent)||parent==current)break;
                current=parent;
            }
        }
        static void ConfirmActivePath(string documents,string path)
        {
            string accounts=Accounts(documents).TrimEnd('\\')+"\\";
            string full=Path.GetFullPath(path);
            if(!full.StartsWith(accounts,StringComparison.OrdinalIgnoreCase) ||
                !full.EndsWith(".SC2Bank",StringComparison.OrdinalIgnoreCase) ||
                full.Substring(accounts.Length).Split('\\').Length<4 ||
                !String.Equals(full.Substring(accounts.Length).Split('\\')[2],
                    "Banks",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("복구 대상 외부 뱅크 경로는 보관하지 않습니다: "+path);
            VerifyNoLinks(full);
        }
        static MoveJournalWriter.JournalProof CaptureProof(string path,out long bytes)
        {
            CcmSaveArchive.NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                bytes=pin.Length;
                var proof=new MoveJournalWriter.JournalProof{
                    identity=BulkCleanup.FileIdentity(pin),
                    sha=Data.HashOpen(pin,System.Threading.CancellationToken.None)};
                parents.Verify();return proof;
            }
        }
        internal static Candidate FindSingleConflict(string storage,string documents)
        {
            if(BankPlacement.HasPendingRepair(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage))
                throw new IOException("다른 미완료 뱅크 복구 기록을 먼저 확인하세요.");
            if(!BankPlacement.HasPending(storage))
                throw new IOException("복구가 필요한 뱅크 이동 기록이 없습니다.");
            string journalPath=Data.Under(storage,@"bank-stash\transaction.json");
            var journal=BankPlacement.Pending(storage,documents);
            if(journal==null || journal.before==null || journal.actions==null ||
                !String.Equals(Path.GetFullPath(journal.before.documentsRoot).TrimEnd('\\'),
                    Path.GetFullPath(documents).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("뱅크 복구 기록의 사용자 프로필이 일치하지 않습니다.");
            BankPlacement.RequireRecoveryMetadata(storage,journal);
            var journalProof=journal.currentProof;
            var problems=journal.actions.Select(step=>{
                // For an outbound move, the original Bank will be in stash
                // while an independent save may occupy its vacated path.
                // For a restore, the stashed original is still at step.from.
                string live=step.restoring?step.to:step.from;
                string verified=step.restoring?step.from:step.to;
                ConfirmActivePath(documents,live);
                if(!File.Exists(live) || !File.Exists(verified))return null;
                VerifyNoLinks(verified);
                long storedBytes,liveBytes;
                var verifiedProof=CaptureProof(verified,out storedBytes);
                string savedHash=verifiedProof.sha;
                if(!String.Equals(savedHash,step.sha256,
                    StringComparison.OrdinalIgnoreCase))return null;
                var liveProof=CaptureProof(live,out liveBytes);
                string current=liveProof.sha;
                if(String.Equals(current,step.sha256,
                    StringComparison.OrdinalIgnoreCase))return null;
                return new Candidate {path=live,expectedSha=step.sha256,
                    currentSha=current,bytes=liveBytes,
                    verifiedPath=verified,verifiedBytes=storedBytes,
                    stateSha=journalProof.sha,journalId=journal.id,
                    stateProof=journalProof,liveProof=liveProof,verifiedProof=verifiedProof};
            }).Where(x=>x!=null).ToArray();
            if(problems.Length!=1)
                throw new IOException("서로 다른 진행 파일 충돌이 정확히 1건으로 확인되지 "+
                    "않았습니다("+problems.Length+"건). 파일을 이동하지 않고 수동 확인합니다.");
            Library.RequireOptionalStateProof(journalPath,journalProof);
            return problems[0];
        }
        internal static Candidate FindSingleStoredConflict(string storage,string documents)
        {
            if(BankPlaySafety.HasUnresolvedMove(storage))
                throw new IOException("미완료 이동 기록이 있으므로 먼저 이동 복구를 확인하세요.");
            string accounts=Accounts(documents);
            string statePath=Data.Under(storage,@"bank-stash\state.json");
            var stateProof=Library.OptionalStateProof(statePath);
            if(stateProof==null)throw new IOException("Bank stash ledger is absent.");
            var conflicts=BankPlacement.VerifiedEntries(storage,documents)
                .Select(entry=>{
                    string live=Path.GetFullPath(Path.Combine(accounts,entry.Key));
                    ConfirmActivePath(documents,live);
                    if(!File.Exists(live))return null;
                    long liveBytes,storedBytes;
                    var liveProof=CaptureProof(live,out liveBytes);
                    string current=liveProof.sha;
                    // The root can contain a newer Bank while its older
                    // verified version remains in a committed stash.
                    if(String.Equals(current,entry.Value.sha256,
                        StringComparison.OrdinalIgnoreCase))return null;
                    string verified=Data.Under(Path.Combine(storage,"bank-stash"),entry.Value.storageRelative);
                    var verifiedProof=CaptureProof(verified,out storedBytes);
                    if(verifiedProof.sha!=entry.Value.sha256||storedBytes!=entry.Value.bytes)
                        throw new IOException("Verified stash changed during conflict review.");
                    return new Candidate {path=live,expectedSha=entry.Value.sha256,
                        currentSha=current,bytes=liveBytes,verifiedPath=verified,
                        verifiedBytes=storedBytes,stateSha=stateProof.sha,stateProof=stateProof,
                        liveProof=liveProof,verifiedProof=verifiedProof};
                }).Where(x=>x!=null).ToArray();
            if(conflicts.Length!=1)
                throw new IOException("확정된 보관본과 현재 Banks의 서로 다른 "+
                    "진행 파일 충돌이 정확히 1건으로 확인되지 않았습니다("+
                    conflicts.Length+"건). 파일은 그대로 두고 수동 검토해야 합니다.");
            Library.RequireOptionalStateProof(statePath,stateProof);
            return conflicts[0];
        }
        static void RequireApproved(Candidate current,Candidate approved)
        {
            if(approved==null)return; // Existing direct internal callers.
            if(current==null||!String.Equals(current.path,approved.path,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(current.verifiedPath,approved.verifiedPath,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(current.currentSha,approved.currentSha,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(current.expectedSha,approved.expectedSha,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(current.stateSha,approved.stateSha,StringComparison.OrdinalIgnoreCase)||
                current.bytes!=approved.bytes||current.verifiedBytes!=approved.verifiedBytes||
                current.journalId!=approved.journalId)
                throw new IOException("승인 후 뱅크 충돌 대상 또는 복구 원장이 변경됐습니다. 다시 확인해 주세요.");
            MoveJournalWriter.RequireProof(current.stateProof,approved.stateProof);
            MoveJournalWriter.RequireProof(current.liveProof,approved.liveProof);
            MoveJournalWriter.RequireProof(current.verifiedProof,approved.verifiedProof);
        }
        static MoveJournalWriter.JournalProof CopyConflict(Candidate collision,string saved)
        {
            CcmSaveArchive.NoLinks(collision.path);
            using(var parents=new VerifiedRecycle.ParentPins(collision.path))
            using(var pin=new FileStream(Data.IoPath(collision.path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(pin.Length!=collision.bytes||BulkCleanup.FileIdentity(pin)!=collision.liveProof.identity)
                    throw new IOException("Approved conflict file changed.");
                return BankPlacement.PublishBankCopy(pin,saved,collision.bytes,collision.currentSha,()=>parents.Verify());
            }
        }
        static void VacateVerifiedConflict(string storage,string documents,Candidate collision,string saved,bool pending,
            MoveJournalWriter.JournalProof savedProof,string receipt,MoveJournalWriter.JournalProof receiptProof)
        {
            string record=Data.Under(storage,pending?@"bank-stash\transaction.json":@"bank-stash\state.json");
            VerifyNoLinks(collision.verifiedPath);VerifyNoLinks(record);
            using(var recordParents=new VerifiedRecycle.ParentPins(record))
            using(var verifiedParents=new VerifiedRecycle.ParentPins(collision.verifiedPath))
            using(var savedParents=new VerifiedRecycle.ParentPins(saved))
            using(var receiptParents=new VerifiedRecycle.ParentPins(receipt))
            using(var recordPin=new FileStream(record,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var verifiedPin=new FileStream(collision.verifiedPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var savedPin=new FileStream(Data.IoPath(saved),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var receiptPin=new FileStream(Data.IoPath(receipt),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(BulkCleanup.FileIdentity(recordPin)!=collision.stateProof.identity||
                    BulkCleanup.FileIdentity(verifiedPin)!=collision.verifiedProof.identity||
                    BulkCleanup.FileIdentity(savedPin)!=savedProof.identity||
                    BulkCleanup.FileIdentity(receiptPin)!=receiptProof.identity||
                    Data.HashOpen(receiptPin,System.Threading.CancellationToken.None)!=receiptProof.sha||
                    !String.Equals(Data.HashOpen(recordPin,System.Threading.CancellationToken.None),collision.stateSha,StringComparison.OrdinalIgnoreCase)||
                    verifiedPin.Length!=collision.verifiedBytes||
                    !String.Equals(Data.HashOpen(verifiedPin,System.Threading.CancellationToken.None),collision.expectedSha,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("승인한 기존 복구 원장 또는 보관본이 변경됐습니다.");
                Storage.RemoveVerifiedRelocationSource(collision.path,saved,collision.currentSha,()=>{
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    recordParents.Verify();verifiedParents.Verify();savedParents.Verify();receiptParents.Verify();
                    if(BankPlacement.HasPendingRepair(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage)||
                        BankPlacement.HasPending(storage)!=pending)
                        throw new IOException("다른 뱅크 복구 작업이 시작되어 원본을 유지합니다.");
                    if(pending)BankPlacement.RequireRecoveryMetadata(storage,BankPlacement.Pending(storage,documents));
                },collision.liveProof.identity);
            }
        }
        internal static Result PreserveStoredConflict(string storage,string documents,
            string gameTransactionDirectory,Candidate approved=null)
        {
            using(var gate=CcmTransitionGate.Enter(storage))
            {
                var result=PreserveStoredConflictCore(storage,documents,gameTransactionDirectory,approved);
                gate.MarkVerifiedCommit();return result;
            }
        }
        static Result PreserveStoredConflictCore(string storage,string documents,
            string gameTransactionDirectory,Candidate approved)
        {
            // Explicit opt-in only. The game mod is NOT changed here.
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(Directory.Exists(gameTransactionDirectory))
                throw new IOException("미완료 게임 파일 전환을 먼저 복구해야 합니다.");
            Candidate collision=FindSingleStoredConflict(storage,documents);
            RequireApproved(collision,approved);
            string originalSha;
            string accounts=Accounts(documents).TrimEnd('\\')+"\\";
            string relative=collision.path.Substring(accounts.Length);
            if(!BankPlacement.HasVerifiedStoredCopy(storage,documents,relative,
                out originalSha) ||
                !String.Equals(originalSha,collision.expectedSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("해당 기존 보관본의 SHA 검증이 바뀌었습니다.");
            string folder=Path.Combine(storage,"bank-conflict-preservation",
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+
                Guid.NewGuid().ToString("N"));
            VerifyNoLinks(folder);
            Directory.CreateDirectory(folder);
            string saved=Path.Combine(folder,Path.GetFileName(collision.path));
            string manifest=Path.Combine(folder,"preserved-bank.json");
            if(File.Exists(saved)||File.Exists(manifest))
                throw new IOException("새 보관 폴더에 이미 파일이 있습니다.");
            var savedProof=CopyConflict(collision,saved);
            if(new FileInfo(saved).Length!=collision.bytes ||
                !String.Equals(Data.Hash(saved),collision.currentSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("새로 생성된 진행 파일 별도 보관 사본의 SHA가 다릅니다.");
            var receiptProof=Library.WriteBoundJson(manifest,new {state="verified-copy-before-vacate",
                originalPath=collision.path,preservedPath=saved,
                sha256=collision.currentSha,storedSha256=originalSha,
                bytes=collision.bytes,sourceIdentity=collision.liveProof.identity,
                preservedIdentity=savedProof.identity,createdUtc=DateTime.UtcNow.ToString("o")},null);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string stillStored;
            if(BankPlaySafety.HasUnresolvedMove(storage) ||
                !BankPlacement.HasVerifiedStoredCopy(storage,documents,
                    relative,out stillStored) ||
                !String.Equals(stillStored,originalSha,
                    StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Data.Hash(collision.path),collision.currentSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("별도 보관 중 새 파일이나 기존 보관본이 변경돼 원본을 유지합니다.");
            VacateVerifiedConflict(storage,documents,collision,saved,false,savedProof,manifest,receiptProof);
            // The archive is durable; original verified stash remains where it
            // is. The *next normal CCM apply* restores it transactionally.
            Library.WriteBoundJson(manifest,new {state="ready-for-verified-ccm-restoration",
                originalPath=collision.path,preservedPath=saved,
                sha256=collision.currentSha,storedSha256=originalSha,
                bytes=collision.bytes,sourceIdentity=collision.liveProof.identity,
                preservedIdentity=savedProof.identity,completedUtc=DateTime.UtcNow.ToString("o")},receiptProof);
            return new Result {archivedBank=saved,manifest=manifest,
                restored="해당 캠페인 재적용 때 검증된 보관본 복원 예정"};
        }
        internal static Result PreserveAndRecover(string storage,string documents,
            string gameTransactionDirectory,string activeCampaign,Candidate approved=null,State expectedActive=null)
        {
            using(var gate=CcmTransitionGate.Enter(storage,expectedActive==null?null:expectedActive.gameRoot,true))
            {
                string activePath=Data.Under(storage,"active.json");
                if(expectedActive!=null)VerifyNoLinks(activePath);
                using(var pin=expectedActive==null?null:new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(expectedActive!=null)
                    {
                        var actual=Data.Read<State>(activePath);
                        if(actual==null||actual.active!=activeCampaign||actual.active!=expectedActive.active||
                            actual.versionKey!=expectedActive.versionKey||actual.applyMode!=expectedActive.applyMode||
                            !String.Equals(actual.gameRoot,expectedActive.gameRoot,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("승인 후 적용 상태가 변경됐습니다.");
                    }
                    var result=PreserveAndRecoverCore(storage,documents,gameTransactionDirectory,activeCampaign,approved);
                    gate.MarkVerifiedCommit();return result;
                }
            }
        }
        static Result PreserveAndRecoverCore(string storage,string documents,
            string gameTransactionDirectory,string activeCampaign,Candidate approved)
        {
            // Caller must explicitly confirm the path and saved hash.
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(Directory.Exists(gameTransactionDirectory))
                throw new IOException("게임 파일 전환 기록도 미완료입니다. 먼저 게임 파일을 복구하세요.");
            Candidate problem=FindSingleConflict(storage,documents);
            RequireApproved(problem,approved);
            string pending=Path.Combine(storage,"bank-stash","transaction.json");
            string journalId=BankPlacement.Pending(storage,documents).id;
            string folder=Path.Combine(storage,"bank-conflict-preservation",
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+
                Guid.NewGuid().ToString("N"));
            VerifyNoLinks(folder);
            Directory.CreateDirectory(folder);
            string saved=Path.Combine(folder,Path.GetFileName(problem.path));
            string manifest=Path.Combine(folder,"preserved-bank.json");
            if(File.Exists(saved)||File.Exists(manifest))
                throw new IOException("새 보관 위치가 이미 사용 중입니다.");
            var savedProof=CopyConflict(problem,saved);
            if(new FileInfo(saved).Length!=problem.bytes ||
                !String.Equals(Data.Hash(saved),problem.currentSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("충돌 뱅크의 별도 사본 SHA 확인 실패, 원본 변경 없음.");
            // Durable proof exists before the source is vacated.
            var receiptProof=Library.WriteBoundJson(manifest,new {state="verified-copy-before-vacate",
                journal=journalId,originalPath=problem.path,
                preservedPath=saved,sha256=problem.currentSha,bytes=problem.bytes,
                sourceIdentity=problem.liveProof.identity,preservedIdentity=savedProof.identity,
                createdUtc=DateTime.UtcNow.ToString("o")},null);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(!BankPlacement.HasPending(storage) ||
                !String.Equals(BankPlacement.Pending(storage,documents).id,journalId,
                    StringComparison.Ordinal) ||
                !String.Equals(Data.Hash(problem.path),problem.currentSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("보관 중 원본 또는 뱅크 전환 기록이 바뀌었습니다. "+
                    "별도 사본을 보존하고 원본은 그대로 둡니다.");
            VacateVerifiedConflict(storage,documents,problem,saved,true,savedProof,manifest,receiptProof);
            string action=BankQuarantineRecovery.Recover(storage,documents,
                gameTransactionDirectory,activeCampaign);
            if(!File.Exists(saved) ||
                !String.Equals(Data.Hash(saved),problem.currentSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("별도 보관한 충돌 뱅크 SHA를 확인할 수 없습니다.");
            Library.RequireOptionalStateProof(saved,savedProof);
            Library.WriteBoundJson(manifest,new {state="bank-recovery-"+action,
                journal=journalId,originalPath=problem.path,
                preservedPath=saved,sha256=problem.currentSha,bytes=problem.bytes,
                sourceIdentity=problem.liveProof.identity,preservedIdentity=savedProof.identity,
                completedUtc=DateTime.UtcNow.ToString("o")},receiptProof);
            return new Result {archivedBank=saved,manifest=manifest,restored=action};
        }
    }
}
