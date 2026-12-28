using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace CampaignHangar
{
    public sealed class StashedBank
    {
        public string relative { get; set; }
        public string owner { get; set; }
        public string storageRelative { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
    }
    public sealed class BankStashState
    {
        public int version { get; set; }
        public string documentsRoot { get; set; }
        public List<StashedBank> entries { get; set; }
        // Records for Banks a user moved to a personal backup or removed
        // outside Hangar. Metadata stays available; no bytes are synthesized.
        public List<StashedBank> unavailable { get; set; }
    }
    public sealed class BankMoveStep
    {
        public string relative { get; set; }
        public string owner { get; set; }
        public bool restoring { get; set; }
        // SHA-exact or logical-value-equivalent Bank reserialized by SC2.
        // The actual live SHA is pinned separately; never overwrite either
        // byte-distinct source. Both remain available for history/recovery.
        public bool identicalAlreadyPresent { get; set; }
        // A restore may find an independently saved, logically different
        // live Bank. Never replace it without an explicit consent receipt and
        // byte-exact verified copies of BOTH versions in the journal.
        public bool replaceExisting { get; set; }
        // A non-restored owner may already have a same-name file in the live
        // Banks directory. Keep its verified stash copy and archive BOTH
        // originals before retiring the redundant live slot. Distinct progress
        // requires the same explicit opt-in as a normal restore conflict.
        public bool retireLiveDuplicate { get; set; }
        public string storedSha256 { get; set; }
        public long storedBytes { get; set; }
        public bool differentDuplicate { get; set; }
        public string activeSha256 { get; set; }
        public long activeBytes { get; set; }
        public string activeArchive { get; set; }
        public string storedArchive { get; set; }
        public string from { get; set; }
        public string to { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public bool finished { get; set; }
    }
    public sealed class BankRecordProof
    {
        public string sha {get;set;}
        public string identity {get;set;}
        internal static BankRecordProof From(MoveJournalWriter.JournalProof proof)
        {return proof==null?null:new BankRecordProof{sha=proof.sha,identity=proof.identity};}
        internal MoveJournalWriter.JournalProof Open()
        {return new MoveJournalWriter.JournalProof{sha=sha,identity=identity};}
        internal bool Matches(MoveJournalWriter.JournalProof proof,bool renamed=false)
        {
            if(proof==null||sha!=proof.sha||String.IsNullOrEmpty(identity))return false;
            return renamed?SameNode(identity,proof.identity):identity==proof.identity;
        }
        internal static bool SameNode(string a,string b)
        {return !String.IsNullOrEmpty(a)&&!String.IsNullOrEmpty(b)&&
            String.Join(":",a.Split(':').Take(3))==String.Join(":",b.Split(':').Take(3));}
    }
    public sealed class BankSwitchJournal
    {
        public string id { get; set; }
        public string startedUtc { get; set; }
        public string fromCampaign { get; set; }
        public string toCampaign { get; set; }
        public BankStashState before { get; set; }
        public BankStashState after { get; set; }
        public List<BankMoveStep> actions { get; set; }
        public List<string> fullBackupZips { get; set; }
        public List<string> fullBackupHashes { get; set; }
        // Original CCM mode restores registered Banks to their real Accounts\Banks
        // paths without creating an extra full-account ZIP. The move journal and
        // per-file hashes still provide an exact, reversible handoff.
        public bool fullBackupSkipped { get; set; }
        public List<CcmBankCustodyItem> leaving { get; set; }
        public bool custodyPreviouslyExisted { get; set; }
        public CcmBankCustodyState custodyBefore { get; set; }
        public bool custodyPublishStarted { get; set; }
        public int proofSchema {get;set;}
        public string journalIdentity {get;set;}
        public BankRecordProof stateBeforeProof {get;set;}
        public BankRecordProof custodyBeforeProof {get;set;}
        public BankRecordProof ownerBeforeProof {get;set;}
        public BankRecordProof stateAfterProof {get;set;}
        public BankRecordProof custodyAfterProof {get;set;}
        public BankRecordProof stateRollbackProof {get;set;}
        public BankRecordProof custodyRollbackProof {get;set;}
        public bool rollingBack {get;set;}
        internal MoveJournalWriter.JournalProof currentProof;
    }
    public sealed class BankSwitchPreview
    {
        public string fromCampaign { get; set; }
        public string toCampaign { get; set; }
        public bool freshTwoAndTwo { get; set; }
        public int moveCount { get; set; }
        public int restoreCount { get; set; }
        public int unknownCount { get; set; }
        public int unavailableCount { get; set; }
        public string[] unavailableExamples { get; set; }
        public int blizzardProtectedCount { get; set; }
        public int totalCount { get; set; }
        public int remainingAfter { get; set; }
        public string[] examples { get; set; }
        public bool approvedConflicts { get; set; }
        public List<BankRestoreConflict> conflicts { get; set; }
        internal List<BankMoveStep> actions { get; set; }
        internal BankStashState before, after;
        internal MoveJournalWriter.JournalProof stateProof,custodyProof,ownerProof;
        public bool HasChanges { get { return actions != null && actions.Count != 0; } }
    }
    public sealed class BankRestoreConflict
    {
        public string relative { get; set; }
        public string owner { get; set; }
        public string activeSha256 { get; set; }
        public string storedSha256 { get; set; }
        public long activeBytes { get; set; }
        public long storedBytes { get; set; }
    }
    public sealed class BankRestoreConflictException : IOException
    {
        public List<BankRestoreConflict> Conflicts { get; private set; }
        public BankRestoreConflictException(List<BankRestoreConflict> conflicts)
            : base("실제 진행 데이터가 다른 활성 Bank와 마지막 보관본이 충돌합니다 ("+
                conflicts.Count+"개). 사용자 동의 전에는 파일을 변경하지 않습니다.")
        {
            Conflicts=conflicts;
        }
    }
    /// <summary>
    /// Verified-owner-only Bank placement for II&II and other registered CCMs.
    /// Never claims that an unknown or nested arcade Bank is safely movable.
    /// Every move has a manifest, SHA verification, conflict preflight and
    /// reverse actions on failure. Managed transitions can add full ZIP
    /// snapshots; original CCM restoration deliberately skips those snapshots
    /// while retaining the verified per-file transaction. Actual Banks are
    /// never overwritten or permanently discarded.
    /// </summary>
    public static partial class BankPlacement
    {
        static readonly StringComparison Ignore=StringComparison.OrdinalIgnoreCase;
        // Advance only an already-owned snapshot after a current-deployment
        // Save proves this account/map. Neither live nor historical Bank is
        // overwritten, moved or deleted; the old manifest is also preserved.
        internal static int RefreshObservedCopies(string storage,string documents,
            State active,Campaign item,CcmSaveRecord save,Func<string,bool> declared,
            Func<bool> stillCurrent,bool dryRun=false)
        {
            if(active==null || item==null || save==null || declared==null ||
                stillCurrent==null || active.active!=item.id ||
                active.versionKey!=item.versionKey || !save.observedDuringApplication ||
                save.campaign!=item.id || save.version!=item.versionKey ||
                !BankAutoLinkOptions.Enabled(storage))return 0;
            string observation=Path.Combine(CcmSaveArchive.Folder(storage,item),"observation.json");
            if(!File.Exists(observation))return 0;
            using(var gate=CcmTransitionGate.Enter(storage,active.gameRoot))
            using(var observationPin=new FileStream(observation,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var observed=Data.Read<CcmSaveObservation>(observation);
                if(!CcmSaveArchive.ObservationMatchesDocuments(observed,documents) ||
                    observed.startedUtcTicks<=0 || save.modifiedUtcTicks<observed.startedUtcTicks ||
                    save.modifiedUtcTicks>DateTime.UtcNow.AddMinutes(5).Ticks)return 0;
                string saved=CcmSaveArchive.ValidatedFile(storage,item,save,documents);
                using(var savePin=new FileStream(saved,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(!String.Equals(Data.Hash(saved),save.sha256,Ignore))
                        throw new IOException("저장 증거가 잠금 전에 변경되어 뱅크 보관 갱신을 보류했습니다.");
                    string prefix=save.account.Replace('/','\\')+"\\Banks\\";
                    ValidateRoots(storage,documents,active.gameRoot);
                    string manifest=StateFile(storage),registry=Path.Combine(storage,"bank-owner-links.json");
                    if(!File.Exists(manifest)||!File.Exists(registry))return 0;
                    int refreshed=0;
                    foreach(var linked in UnlinkedBanks.Linked(storage,documents,new[]{item.id}))
                    {
                        if(!linked.relative.StartsWith(prefix,Ignore) ||
                            !CampaignBankNames.IsRootBank(linked.relative) ||
                            CampaignBankNames.PossibleBlizzardOriginal(linked.relative) ||
                            !declared(linked.relative))continue;
                        if(!stillCurrent() || HasPending(storage) ||
                            ExternalCampaigns.GameProcess(active.gameRoot)!=null)return refreshed;
                        NoLinks(manifest);NoLinks(registry);
                        MoveJournalWriter.JournalProof stateProof;
                        byte[] beforeBytes=Library.ReadProtectedStateBytes(manifest,64L*1024*1024,out stateProof);
                        if(stateProof==null)throw new IOException("Bank stash ledger disappeared.");
                        var registryProof=MoveJournalWriter.ReadProof(registry);
                        string beforeSha=stateProof.sha,registrySha=registryProof.sha;
                        Read(storage,documents); // validate without committing unrelated recovery hints
                        Library.RequireOptionalStateProof(manifest,stateProof);
                        var state=Data.Json.Deserialize<BankStashState>(new System.Text.UTF8Encoding(false,true).GetString(beforeBytes).TrimStart('\uFEFF'));
                        var old=state.entries.SingleOrDefault(e=>String.Equals(e.relative,linked.relative,Ignore));
                        if(old==null || old.owner!=item.id)continue;
                        string live=ActivePath(documents,linked.relative),prior=StashPath(storage,old.storageRelative);
                        if(!File.Exists(prior) || File.GetLastWriteTimeUtc(live).Ticks<observed.startedUtcTicks)continue;
                        using(var livePin=new FileStream(live,FileMode.Open,FileAccess.Read,FileShare.Read))
                        using(var priorPin=new FileStream(prior,FileMode.Open,FileAccess.Read,FileShare.Read))
                        using(var registryPin=new FileStream(registry,FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            if(BulkCleanup.FileIdentity(registryPin)!=registryProof.identity||
                                Data.HashOpen(registryPin,System.Threading.CancellationToken.None)!=registrySha||
                                !UnlinkedBanks.IsRecordedOwner(storage,linked.relative,item.id))
                                throw new IOException("Bank owner ledger changed before refresh.");
                            Verify(prior,old.bytes,old.sha256);
                            string currentSha=Data.Hash(live);
                            if(String.Equals(currentSha,old.sha256,Ignore))continue;
                            if(String.IsNullOrWhiteSpace(BankLogicalDigest.TryCompute(live)) ||
                                String.IsNullOrWhiteSpace(BankLogicalDigest.TryCompute(prior)))continue;
                            if(dryRun){refreshed++;continue;}
                            string id="observed-"+Guid.NewGuid().ToString("N");
                            string relative="items\\"+id+"\\"+Path.GetFileName(live);
                            string snapshot=StashPath(storage,relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(snapshot));NoLinks(snapshot);
                            var snapshotProof=PublishBankCopy(livePin,snapshot,livePin.Length,currentSha,()=>{
                                Library.RequireOptionalStateProof(manifest,stateProof);
                                Library.RequireOptionalStateProof(registry,registryProof);
                            });
                            string history=Path.Combine(Root(storage),"reconciled-history",id);
                            NoLinks(history);Directory.CreateDirectory(history);
                            string beforeFile=Path.Combine(history,"state-before.json");
                            using(var output=new FileStream(beforeFile,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            {output.Write(beforeBytes,0,beforeBytes.Length);output.Flush(true);}
                            Verify(beforeFile,beforeBytes.Length,beforeSha);
                            var receiptPath=Path.Combine(history,"receipt.json");
                            var receiptProof=Library.WriteBoundJson(receiptPath,new {
                                version=1,reason="current-deployment Save and declared already-owned live Bank",
                                campaign=item.id,versionKey=item.versionKey,account=save.account,
                                saveSha256=save.sha256,map=save.map,observationStartedUtcTicks=observed.startedUtcTicks,
                                relative=old.relative,livePath=live,liveSha256=currentSha,
                                immutablePreviousPath=prior,previousSha256=old.sha256,previousBytes=old.bytes,
                                snapshotPath=snapshot,snapshotSha256=currentSha,snapshotBytes=livePin.Length,
                                previousStatePath=beforeFile,previousStateSha256=beforeSha,snapshotIdentity=snapshotProof.identity,
                                recordedUtc=DateTime.UtcNow.ToString("o")
                            },null);
                            // Any competing state, owner, process or declaration change
                            // leaves only additional recovery copies; no commit follows.
                            if(!stillCurrent() || HasPending(storage) ||
                                ExternalCampaigns.GameProcess(active.gameRoot)!=null ||
                                !declared(linked.relative) || Data.Hash(manifest)!=beforeSha ||
                                Data.Hash(registry)!=registrySha || Data.Hash(live)!=currentSha)
                                throw new IOException("뱅크 보관 갱신 중 상태가 바뀌어 원본을 유지하고 보류했습니다.");
                            old.storageRelative=relative;old.sha256=currentSha;old.bytes=livePin.Length;
                            Library.RequireOptionalStateProof(registry,registryProof);
                            Library.RequireOptionalStateProof(snapshot,snapshotProof);
                            Library.RequireOptionalStateProof(receiptPath,receiptProof);
                            Library.WriteBoundJson(manifest,state,stateProof);
                            refreshed++;
                        }
                    }
                    return refreshed;
                }
            }
        }

        // Explicit error-button repair, not an automatic transition backup.
        // The live progress remains authoritative for this repair only:
        // preserve both byte-exact versions, advance the committed stash
        // pointer, and never replace the current game's Bank file.
        internal static int ReconcileCommittedConflictsKeepingLive(string storage,string documents,
            string gameRoot,State approvedActive)
        {
            if(approvedActive==null||String.IsNullOrWhiteSpace(approvedActive.active))
                throw new IOException("적용된 캠페인이 없습니다.");
            string campaignId=approvedActive.active;
            using(var gate=CcmTransitionGate.EnterBankRepair(storage,gameRoot,false))
            {
                RequireRepairBoundary(storage);
                if(HasPendingRepair(storage))throw new IOException("중단된 복원 기록을 먼저 완료하세요.");
                ValidateRoots(storage,documents,gameRoot);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                string manifest=StateFile(storage),registry=Data.Under(storage,"bank-owner-links.json"),
                    activePath=Data.Under(storage,"active.json");
                if(!File.Exists(manifest)||!File.Exists(registry)||!File.Exists(activePath))
                    throw new IOException("뱅크 소유권 또는 적용 기록을 찾을 수 없습니다.");
                NoLinks(manifest);NoLinks(registry);NoLinks(activePath);
                int repaired=0;
                using(var manifestParents=new VerifiedRecycle.ParentPins(manifest))
                using(var registryParents=new VerifiedRecycle.ParentPins(registry))
                using(var activeParents=new VerifiedRecycle.ParentPins(activePath))
                using(var activePin=new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var registryPin=new FileStream(Data.IoPath(registry),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var active=Data.Read<State>(activePath);
                    if(active==null||active.active!=campaignId||active.versionKey!=approvedActive.versionKey||
                        active.applyMode!=approvedActive.applyMode||!String.Equals(active.gameRoot,Full(gameRoot),Ignore))
                        throw new IOException("적용된 캠페인이 달라져 복구하지 않았습니다.");
                    var registryProof=new MoveJournalWriter.JournalProof{
                        sha=Data.HashOpen(registryPin,System.Threading.CancellationToken.None),
                        identity=BulkCleanup.FileIdentity(registryPin)};
                    var candidates=VerifiedRepairEntries(storage,documents,campaignId);
                    foreach(var candidate in candidates)
                    {
                        RequireRepairBoundary(storage);
                        string live=ActivePath(documents,candidate.relative);
                        if(!BankFileExists(live))continue;
                        long observedBytes;string observedSha;
                        if(!TryReadRepairBank(live,out observedBytes,out observedSha)||
                            observedBytes<=0||
                            observedBytes==candidate.bytes&&String.Equals(observedSha,candidate.sha256,Ignore))continue;
                        MoveJournalWriter.JournalProof stateProof;
                        var beforeBytes=Library.ReadProtectedStateBytes(manifest,64L*1024*1024,out stateProof);
                        if(stateProof==null)throw new IOException("뱅크 보관 원장이 사라졌습니다.");
                        var state=Data.Json.Deserialize<BankStashState>(new System.Text.UTF8Encoding(false,true).GetString(beforeBytes).TrimStart('\uFEFF'));
                        JournalState(storage,documents,state);
                        var old=UniqueRepairEntries(state).SingleOrDefault(e=>SameRepairEntry(e,candidate));
                        if(old==null)throw new IOException("뱅크 보관 기록이 변경됐습니다.");
                        string prior=StashPath(storage,old.storageRelative);
                        using(var liveParents=new VerifiedRecycle.ParentPins(live))
                        using(var priorParents=new VerifiedRecycle.ParentPins(prior))
                        using(var livePin=new FileStream(Data.IoPath(live),FileMode.Open,FileAccess.Read,FileShare.Read))
                        using(var priorPin=new FileStream(Data.IoPath(prior),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            string currentSha=Data.HashOpen(livePin,System.Threading.CancellationToken.None);
                            if(priorPin.Length!=old.bytes||!String.Equals(Data.HashOpen(priorPin,System.Threading.CancellationToken.None),old.sha256,Ignore))
                                throw new IOException("기존 보관본의 SHA 검증에 실패했습니다.");
                            if(livePin.Length==old.bytes&&String.Equals(currentSha,old.sha256,Ignore))continue;
                            // Invalid or empty Banks cannot be made healthy by changing a ledger.
                            if(livePin.Length<=0||String.IsNullOrWhiteSpace(BankLogicalDigest.TryCompute(live))||
                                String.IsNullOrWhiteSpace(BankLogicalDigest.TryCompute(prior)))continue;
                            Action recheck=()=>{
                                ExternalCampaigns.RequireAllBankGameProcessesClosed();RequireRepairBoundary(storage);
                                manifestParents.Verify();registryParents.Verify();activeParents.Verify();
                                liveParents.Verify();priorParents.Verify();
                                Library.RequireOptionalStateProof(manifest,stateProof);
                                Library.RequireOptionalStateProof(registry,registryProof);
                                if(!UnlinkedBanks.IsRecordedOwner(storage,old.relative,campaignId))
                                    throw new IOException("복구 중 뱅크 소유권이 변경됐습니다.");
                            };
                            recheck();
                            string id="manual-keep-live-"+Guid.NewGuid().ToString("N");
                            string relative="items\\"+id+"\\"+Path.GetFileName(live);
                            string copy=StashPath(storage,relative);
                            string history=Path.Combine(Root(storage),"reconciled-history",id);
                            NoLinks(history);Directory.CreateDirectory(Data.IoPath(history));NoLinks(history);
                            var copyProof=PublishBankCopy(livePin,copy,livePin.Length,currentSha,recheck);
                            string beforeFile=Path.Combine(history,"state-before.json");
                            var beforeProof=Library.PublishProtectedStateBytes(beforeFile,beforeBytes,null);
                            if(beforeProof.sha!=stateProof.sha)throw new IOException("이전 보관 원장 검증 실패.");
                            string receipt=Path.Combine(history,"receipt.json");
                            var receiptProof=Library.WriteBoundJson(receipt,new {
                                version=1,reason="explicit error-button repair; current live Bank kept, previous Bank preserved",
                                campaign=campaignId,versionKey=active.versionKey,relative=old.relative,
                                livePath=live,liveSha256=currentSha,
                                immutablePreviousPath=prior,previousSha256=old.sha256,previousBytes=old.bytes,
                                snapshotPath=copy,snapshotSha256=currentSha,snapshotBytes=livePin.Length,
                                previousStatePath=beforeFile,previousStateSha256=stateProof.sha,
                                recordedUtc=DateTime.UtcNow.ToString("o")
                            },null);
                            using(var copyPin=new FileStream(Data.IoPath(copy),FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var beforePin=new FileStream(Data.IoPath(beforeFile),FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var receiptPin=new FileStream(Data.IoPath(receipt),FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                                recheck();
                                Library.RequireOptionalStateProof(copy,copyProof);
                                Library.RequireOptionalStateProof(beforeFile,beforeProof);
                                Library.RequireOptionalStateProof(receipt,receiptProof);
                                old.storageRelative=relative;old.sha256=currentSha;old.bytes=livePin.Length;
                                JournalState(storage,documents,state);
                                var published=Library.WriteBoundJson(manifest,state,stateProof);
                                Library.RequireOptionalStateProof(manifest,published);
                                repaired++;
                            }
                        }
                    }
                }
                gate.MarkVerifiedCommit();
                return repaired;
            }
        }

        // Diagnostic metadata is not proof that any stored bytes exist.
        // Keep the normal strict transition reader intact. Recovery may
        // inspect independent entries even when another file is damaged.
        internal static BankStashState RepairLedgerMetadata(string storage,string documents)
        {
            string path=StateFile(storage);NoLinks(path);
            MoveJournalWriter.JournalProof proof;
            var state=Library.ReadBoundJson<BankStashState>(path,64L*1024*1024,out proof);
            if(proof==null)state=new BankStashState{version=1,documentsRoot=Full(documents),
                entries=new List<StashedBank>(),unavailable=new List<StashedBank>()};
            JournalState(storage,documents,state);
            return state;
        }
        internal static IEnumerable<StashedBank> UniqueRepairEntries(BankStashState state)
        {
            return state.entries.Concat(state.unavailable??new List<StashedBank>())
                .GroupBy(e=>e.relative,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single());
        }
        internal static string RepairStoredPath(string storage,StashedBank entry)
        {return StashPath(storage,entry.storageRelative);}
        internal static bool VerifyRepairStoredCopy(string storage,StashedBank entry)
        {
            if(entry.bytes<=0)return false;
            try
            {
                string path=StashPath(storage,entry.storageRelative);
                if(!BankFileExists(path))return false;
                Verify(path,entry.bytes,entry.sha256);return true;
            }
            catch(IOException){return false;}
            catch(InvalidDataException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        internal static StashedBank[] VerifiedRepairEntries(string storage,string documents,string campaign)
        {
            return UniqueRepairEntries(RepairLedgerMetadata(storage,documents)).Where(e=>e.owner==campaign&&
                UnlinkedBanks.IsRecordedOwner(storage,e.relative,campaign)&&VerifyRepairStoredCopy(storage,e)).ToArray();
        }
        // A physical read failure is not authority to replace the path.
        // Check before any mutation so an independently locked Bank does not
        // prevent other valid recovery entries from being processed.
        static bool TryReadRepairBank(string path,out long bytes,out string sha)
        {
            bytes=0;sha=null;
            try
            {
                NoLinks(path);
                using(var parents=new VerifiedRecycle.ParentPins(path))
                using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    BulkCleanup.FileIdentity(pin);bytes=pin.Length;
                    sha=Data.HashOpen(pin,System.Threading.CancellationToken.None);
                    parents.Verify();return true;
                }
            }
            catch(IOException){return false;}
            catch(InvalidDataException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        static bool CanRepairStoredBytes(string storage,StashedBank entry)
        {
            if(entry.bytes<=0)return false;
            string path=StashPath(storage,entry.storageRelative);
            var attrs=Data.CheckedAttributes(path);
            if(!attrs.HasValue)return true;
            if((attrs.Value&FileAttributes.Directory)!=0)return false;
            long bytes;string sha;
            return TryReadRepairBank(path,out bytes,out sha)&&
                (bytes!=entry.bytes||!String.Equals(sha,entry.sha256,Ignore));
        }
        internal static bool HasExactRepairTarget(string storage,string documents,string campaign)
        {
            if(String.IsNullOrWhiteSpace(campaign)||BankPlaySafety.HasUnresolvedMove(storage)||HasGameRecoveryBoundary(storage))return false;
            return UniqueRepairEntries(RepairLedgerMetadata(storage,documents)).Any(e=>e.owner==campaign&&e.bytes>0&&
                UnlinkedBanks.IsRecordedOwner(storage,e.relative,campaign)&&CanRepairStoredBytes(storage,e));
        }

        // Explicit recovery of an absent or corrupted committed stash using
        // the EXACT bytes recorded in its ledger. Never delete a bad copy.
        // If corrupted, publish a separate verified copy and retain the old
        // file and original ledger as evidence; if absent, restore its path.
        internal static int RepairExactStashCopies(string storage,string documents,string gameRoot,State approved,string selectedBackup=null)
        {
            if(approved==null||String.IsNullOrWhiteSpace(approved.active))return 0;
            string manifest=StateFile(storage),registry=OwnerFile(storage),activePath=Data.Under(storage,"active.json");
            if(!File.Exists(manifest)||!File.Exists(registry)||!File.Exists(activePath))
            {
                if(!String.IsNullOrWhiteSpace(selectedBackup))throw new InvalidDataException("선택한 파일을 대조할 복구 원장이 없습니다. 원본을 임의 연결하지 않습니다.");
                return 0;
            }
            using(var gate=CcmTransitionGate.EnterBankRepair(storage,gameRoot,false))
            {
                RequireRepairBoundary(storage);ValidateRoots(storage,documents,gameRoot);
                if(HasPendingRepair(storage))throw new IOException("중단된 복원 기록을 먼저 완료하세요.");
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                NoLinks(manifest);NoLinks(registry);NoLinks(activePath);
                int count=0;
                using(var mp=new VerifiedRecycle.ParentPins(manifest))
                using(var rp=new VerifiedRecycle.ParentPins(registry))
                using(var ap=new VerifiedRecycle.ParentPins(activePath))
                using(var activePin=new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var ownerPin=new FileStream(Data.IoPath(registry),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var active=Data.Read<State>(activePath);
                    if(active==null||active.active!=approved.active||active.versionKey!=approved.versionKey||
                        active.applyMode!=approved.applyMode||!String.Equals(active.gameRoot,Full(gameRoot),Ignore))
                        throw new IOException("적용 상태가 바뀌어 보관본 복구를 중지했습니다.");
                    var ownerProof=new MoveJournalWriter.JournalProof{
                        sha=Data.HashOpen(ownerPin,System.Threading.CancellationToken.None),identity=BulkCleanup.FileIdentity(ownerPin)};
                    MoveJournalWriter.JournalProof initial;
                    var first=Library.ReadBoundJson<BankStashState>(manifest,64L*1024*1024,out initial);
                    JournalState(storage,documents,first);
                    var entries=UniqueRepairEntries(first).Where(e=>e.owner==active.active&&
                        UnlinkedBanks.IsRecordedOwner(storage,e.relative,active.active)).ToArray();
                    string externalSha=null;long externalBytes=0;
                    if(!String.IsNullOrWhiteSpace(selectedBackup))
                    {
                        selectedBackup=Full(selectedBackup);NoLinks(selectedBackup);
                        using(var external=new FileStream(Data.IoPath(selectedBackup),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            externalBytes=external.Length;
                            externalSha=Data.HashOpen(external,System.Threading.CancellationToken.None);
                        }
                        if(!entries.Any(e=>e.bytes==externalBytes&&String.Equals(e.sha256,externalSha,Ignore)&&
                            CanRepairStoredBytes(storage,e)))
                            throw new InvalidDataException("선택한 파일은 현재 캠페인의 복구 원장에 기록된 SHA와 일치하지 않습니다. 다른 복구 파일을 선택하세요.");
                    }
                    foreach(var candidate in entries)
                    {
                        MoveJournalWriter.JournalProof stateProof;
                        byte[] original=Library.ReadProtectedStateBytes(manifest,64L*1024*1024,out stateProof);
                        if(original==null)throw new IOException("보관 원장이 사라졌습니다.");
                        var state=Data.Json.Deserialize<BankStashState>(new System.Text.UTF8Encoding(false,true)
                            .GetString(original).TrimStart('\uFEFF'));
                        JournalState(storage,documents,state);
                        var entry=UniqueRepairEntries(state).SingleOrDefault(e=>SameRepairEntry(e,candidate));
                        if(entry==null)throw new IOException("보관 원장이 변경됐습니다.");
                        if(entry.bytes<=0)continue;
                        string destination=StashPath(storage,entry.storageRelative);
                        var attrs=Data.CheckedAttributes(destination);
                        if(attrs.HasValue&&(attrs.Value&FileAttributes.Directory)!=0)continue;
                        bool damaged=attrs.HasValue;
                        if(damaged)
                        {
                            // Lock/read failure is NOT permission to replace a file.
                            long observedBytes;string observedSha;
                            if(!TryReadRepairBank(destination,out observedBytes,out observedSha)||
                                observedBytes==entry.bytes&&String.Equals(observedSha,entry.sha256,Ignore))
                                continue;
                        }
                        string source=null,live=ActivePath(documents,entry.relative);
                        if(BankFileExists(live))
                        {
                            long observedBytes;string observedSha;
                            if(TryReadRepairBank(live,out observedBytes,out observedSha)&&observedBytes==entry.bytes&&
                                String.Equals(observedSha,entry.sha256,Ignore))source=live;
                        }
                        if(source==null&&externalSha!=null&&externalBytes==entry.bytes&&String.Equals(externalSha,entry.sha256,Ignore))
                            source=selectedBackup;
                        if(source==null)source=BankSafety.FindExactBankBackup(storage,documents,entry);
                        if(source==null)continue;
                        Action recheck=()=>{
                            ExternalCampaigns.RequireAllBankGameProcessesClosed();RequireRepairBoundary(storage);
                            mp.Verify();rp.Verify();ap.Verify();
                            Library.RequireOptionalStateProof(manifest,stateProof);
                            Library.RequireOptionalStateProof(registry,ownerProof);
                            if(!UnlinkedBanks.IsRecordedOwner(storage,entry.relative,active.active))
                                throw new IOException("복구 대상의 소유권이 바뀌었습니다.");
                        };
                        recheck();
                        if(!damaged)
                        {
                            CopyVerifiedBank(source,destination,entry.bytes,entry.sha256,recheck);
                            Verify(destination,entry.bytes,entry.sha256);count++;continue;
                        }
                        // Pin the bad bytes as well, preserving their physical identity.
                        using(var badParents=new VerifiedRecycle.ParentPins(destination))
                        using(var bad=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            string badSha=Data.HashOpen(bad,System.Threading.CancellationToken.None);
                            string id="exact-repair-"+Guid.NewGuid().ToString("N"),
                                relative="items\\"+id+"\\"+Path.GetFileName(destination),
                                replacement=StashPath(storage,relative),
                                history=Path.Combine(Root(storage),"reconciled-history",id);
                            NoLinks(history);Directory.CreateDirectory(Data.IoPath(history));NoLinks(history);
                            CopyVerifiedBank(source,replacement,entry.bytes,entry.sha256,()=>{recheck();badParents.Verify();});
                            string before=Path.Combine(history,"state-before.json");
                            var beforeProof=Library.PublishProtectedStateBytes(before,original,null);
                            if(beforeProof.sha!=stateProof.sha)throw new IOException("원장 보존 검증 실패.");
                            string receipt=Path.Combine(history,"receipt.json");
                            var receiptProof=Library.WriteBoundJson(receipt,new {version=1,
                                reason="exact original hash recovered; damaged stash kept",
                                campaign=active.active,relative=entry.relative,damagedPath=destination,
                                damagedSha256=badSha,damagedBytes=bad.Length,replacementPath=replacement,
                                expectedSha256=entry.sha256,previousStatePath=before,previousStateSha256=stateProof.sha,
                                recordedUtc=DateTime.UtcNow.ToString("o")},null);
                            using(var saved=new FileStream(Data.IoPath(replacement),FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var previous=new FileStream(Data.IoPath(before),FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var rp2=new FileStream(Data.IoPath(receipt),FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                                recheck();badParents.Verify();
                                if(saved.Length!=entry.bytes||!String.Equals(Data.HashOpen(saved,System.Threading.CancellationToken.None),entry.sha256,Ignore))
                                    throw new IOException("복구 사본 검증 실패.");
                                Library.RequireOptionalStateProof(before,beforeProof);Library.RequireOptionalStateProof(receipt,receiptProof);
                                entry.storageRelative=relative;JournalState(storage,documents,state);
                                var published=Library.WriteBoundJson(manifest,state,stateProof);
                                Library.RequireOptionalStateProof(manifest,published);count++;
                            }
                        }
                    }
                }
                gate.MarkVerifiedCommit();return count;
            }
        }

        static bool LogicalEquivalent(string live,string stored)
        {
            // Signature and XML element order may differ even though the
            // campaign state values are identical. Both files must parse as
            // unambiguous SC2Bank XML; never infer equality from file names.
            string a=BankLogicalDigest.TryCompute(live);
            if(String.IsNullOrWhiteSpace(a))return false;
            string b=BankLogicalDigest.TryCompute(stored);
            return !String.IsNullOrWhiteSpace(b) &&
                String.Equals(a,b,Ignore);
        }
        static long LiveBytes(BankMoveStep action)
        {
            return action.activeBytes>0?action.activeBytes:action.bytes;
        }
        static bool MustRestoreOwner(string owner,string from,string to,bool fresh)
        {
            return to==null ? owner!="two-and-two" :
                (String.Equals(owner,to,StringComparison.Ordinal) &&
                !(fresh&&owner=="two-and-two")) ||
                (String.Equals(from,"two-and-two",StringComparison.Ordinal) &&
                !String.Equals(to,"two-and-two",StringComparison.Ordinal) &&
                (owner==CampaignBankNames.OtherStashedForTwoAndTwo ||
                 owner==CampaignBankNames.CoopStashedForTwoAndTwo ||
                 owner=="two-and-two-legacy"));
        }
        static void RecordEquivalentHistory(string storage,BankSwitchJournal journal)
        {
            var same=journal.actions.Where(a=>a.identicalAlreadyPresent).ToArray();
            if(same.Length==0)return;
            string folder=Path.Combine(Root(storage),"reconciled-history");
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,journal.id+".json");
            // Audit both raw SHA versions. The old stash remains byte-exact
            // even though its active ownership entry was safely retired.
            WriteVerifiedBankHistory(file,new {
                version=1,
                reason="verified byte-exact or logically equal SC2Bank reserialization",
                recordedUtc=DateTime.UtcNow.ToString("o"),
                fromCampaign=journal.fromCampaign,
                toCampaign=journal.toCampaign,
                journalId=journal.id,
                preserved=same.Select(a=>new {
                    relative=a.relative,owner=a.owner,
                    livePath=a.to,liveSha256=a.activeSha256,
                    immutableStoredPath=a.from,storedSha256=a.sha256,
                    bytes=a.bytes,activeBytes=LiveBytes(a)
                }).ToArray()
            });
        }
        static void WriteVerifiedBankHistory(string file,object receipt)
        {
            MoveJournalWriter.JournalProof proof;
            var prior=Library.ReadBoundJson<Dictionary<string,object>>(file,64L*1024*1024,out proof);
            if(proof!=null)
            {
                // Retrying a committed placement after a crash must accept
                // the exact previously published receipt, not just its ID.
                var expected=Data.Json.Deserialize<Dictionary<string,object>>(Data.Json.Serialize(receipt));
                DateTime recorded;
                object utc;
                if(prior==null||!prior.TryGetValue("recordedUtc",out utc)||
                    !DateTime.TryParse(Convert.ToString(utc),null,
                        System.Globalization.DateTimeStyles.RoundtripKind,out recorded))
                    throw new IOException("뱅크 이력 기록의 날짜를 확인할 수 없습니다.");
                prior.Remove("recordedUtc");expected.Remove("recordedUtc");
                if(!Data.SameState(prior,expected))
                    throw new IOException("기존 뱅크 이력 내용이 다릅니다. 복구 기록과 원본을 유지합니다.");
                Library.RequireOptionalStateProof(file,proof);
                return;
            }
            Library.WriteBoundJson(file,receipt,null);
        }
        static void VerifyCollisionArchives(BankMoveStep step)
        {
            if(!step.replaceExisting&&!step.retireLiveDuplicate)return;
            if((step.replaceExisting&&!step.restoring) ||
                (step.retireLiveDuplicate&&step.restoring) ||
                String.IsNullOrWhiteSpace(step.activeArchive)||
                String.IsNullOrWhiteSpace(step.storedArchive))
                throw new IOException("충돌 복원 양쪽 기록 경로가 없습니다.");
            Verify(step.activeArchive,step.retireLiveDuplicate?step.bytes:LiveBytes(step),
                step.retireLiveDuplicate?step.sha256:step.activeSha256);
            Verify(step.storedArchive,step.retireLiveDuplicate?step.storedBytes:step.bytes,
                step.retireLiveDuplicate?step.storedSha256:step.sha256);
        }
        static void RecordCollisionHistory(string storage,BankSwitchJournal journal)
        {
            var conflicts=journal.actions.Where(a=>a.replaceExisting||a.retireLiveDuplicate).ToArray();
            if(conflicts.Length==0)return;
            foreach(var step in conflicts)VerifyCollisionArchives(step);
            string folder=Path.Combine(Root(storage),"collision-history",journal.id);
            string file=Path.Combine(folder,"manifest.json");
            WriteVerifiedBankHistory(file,new {
                version=1,reason="verified dual-archive for restore or live/stash name reconciliation",
                fromCampaign=journal.fromCampaign,toCampaign=journal.toCampaign,
                journalId=journal.id,recordedUtc=DateTime.UtcNow.ToString("o"),
                preserved=conflicts.Select(a=>new {
                    relative=a.relative,owner=a.owner,
                    liveOriginalSha256=a.retireLiveDuplicate?a.sha256:a.activeSha256,
                    liveOriginalBytes=a.retireLiveDuplicate?a.bytes:LiveBytes(a),liveArchive=a.activeArchive,
                    storedOriginalSha256=a.retireLiveDuplicate?a.storedSha256:a.sha256,
                    storedOriginalBytes=a.retireLiveDuplicate?a.storedBytes:a.bytes,
                    identicalProgress=!a.replaceExisting&&!a.differentDuplicate,
                    storedArchive=a.storedArchive
                }).ToArray()
            });
        }
        static string Full(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidDataException("은행 보관 대상 폴더가 전체 경로가 아닙니다.");
            string full=Path.GetFullPath(path);
            return String.Equals(full,Path.GetPathRoot(full),Ignore)?full:full.TrimEnd('\\');
        }
        static bool Under(string path,string root)
        { return path.StartsWith(root.TrimEnd('\\')+"\\",Ignore); }
        static string Root(string storage) { return Path.Combine(Full(storage),"bank-stash"); }
        static string StateFile(string storage) { return Path.Combine(Root(storage),"state.json"); }
        static string JournalFile(string storage) { return Path.Combine(Root(storage),"transaction.json"); }
        static string Accounts(string documents) { return Path.Combine(Full(documents),"StarCraft II","Accounts"); }
        static string ActivePath(string documents,string relative)
        {
            string root=Accounts(documents),path=Full(Path.Combine(root,relative));
            if (!Under(path,root) || !path.EndsWith(".SC2Bank",Ignore))
                throw new InvalidDataException("허용 범위 밖의 뱅크 위치입니다.");
            var parts=relative.Split('\\');
            if (parts.Length<4 || !String.Equals(parts[2],"Banks",Ignore) ||
                parts.Any(p=>String.IsNullOrWhiteSpace(p)||p=="."||p==".."))
                throw new InvalidDataException("뱅크 계정·지역 폴더가 올바르지 않습니다.");
            NoLinks(path);
            return path;
        }
        static void NoLinks(string path)
        {
            for(string current=Full(path);!String.IsNullOrWhiteSpace(current);)
            {
                Data.CheckedAttributes(current);
                string next=Path.GetDirectoryName(current);
                if (String.IsNullOrEmpty(next)||next==current)break;
                current=next;
            }
        }
        internal static bool BankFileExists(string path)
        {
            var a=Data.CheckedAttributes(path);
            return a.HasValue&&(a.Value&FileAttributes.Directory)==0;
        }
        internal static bool BankDirectoryExists(string path)
        {
            var a=Data.CheckedAttributes(path);
            return a.HasValue&&(a.Value&FileAttributes.Directory)!=0;
        }
        internal static string[] BankDirectories(string path)
        {return Data.Entries(path).Where(BankDirectoryExists).ToArray();}
        static string StashPath(string storage,string relative)
        {
            string root=Root(storage),path=Full(Path.Combine(root,relative));
            if(!Under(path,root)||!path.EndsWith(".SC2Bank",Ignore))
                throw new InvalidDataException("격납고 보관소 외부 경로입니다.");
            NoLinks(path);return path;
        }
        static void RequireDirectoryRoot(string path)
        {
            for(string current=path;!String.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
            {
                var attributes=Data.CheckedAttributes(current);
                if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)==0)
                    throw new InvalidDataException("뱅크 보관·계정·게임 경로가 폴더가 아닙니다.");
            }
        }
        static bool Overlaps(string a,string b)
        {
            return String.Equals(a,b,Ignore)||Under(a,b)||Under(b,a);
        }
        static void ValidateRoots(string storage,string documents,string gameRoot,bool allowRepair=false)
        {
            if(!allowRepair&&HasPendingRepair(storage))
                throw new IOException("중단된 뱅크 복원 기록을 먼저 확인해 주세요.");
            if(UnlinkedBanks.HasPendingRecordedCleanup(storage))
                throw new IOException("기록된 전체 뱅크 정리가 중단됐습니다. 뱅크 관리에서 보관본을 복원한 뒤 다시 시도하세요.");
            string stash=Root(storage), accounts=Accounts(documents),game=Full(gameRoot);
            RequireDirectoryRoot(stash);RequireDirectoryRoot(accounts);RequireDirectoryRoot(game);
            if(Overlaps(stash,accounts)||Overlaps(stash,game)||Overlaps(accounts,game))
                throw new InvalidDataException("뱅크 보관 폴더가 게임·계정 원본과 겹칩니다.");
        }
        static BankStashState Read(string storage,string documents)
        {MoveJournalWriter.JournalProof proof;return Read(storage,documents,out proof);}
        static BankStashState Read(string storage,string documents,out MoveJournalWriter.JournalProof proof)
        {
            string path=StateFile(storage),doc=Full(documents);
            NoLinks(path);
            var attributes=Data.CheckedAttributes(path);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("뱅크 보관 원장이 파일이 아닙니다.");
            var state=Library.ReadBoundJson<BankStashState>(path,64L*1024*1024,out proof);
            if(proof==null)state=
                new BankStashState {version=1,documentsRoot=doc,
                    entries=new List<StashedBank>(),unavailable=new List<StashedBank>()};
            if(state==null||state.version!=1||state.entries==null||
                !String.Equals(state.documentsRoot,doc,Ignore))
                throw new InvalidDataException("다른 Windows 프로필의 뱅크 보관 기록입니다.");
            if(state.entries.Select(e=>e.relative).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=state.entries.Count)
                throw new InvalidDataException("동일한 뱅크에 보관 기록이 중복되어 있습니다.");
            if(state.unavailable==null)state.unavailable=new List<StashedBank>();
            foreach(var lost in state.unavailable.ToArray())
            {
                if(lost==null || String.IsNullOrWhiteSpace(lost.relative) ||
                    String.IsNullOrWhiteSpace(lost.sha256) ||
                    String.IsNullOrWhiteSpace(lost.owner))
                    throw new InvalidDataException("외부 보관된 뱅크 기록을 읽을 수 없습니다.");
                ActivePath(documents,lost.relative);
                string stash=StashPath(storage,lost.storageRelative);
                if(!BankFileExists(stash))continue;
                Verify(stash,lost.bytes,lost.sha256);
                if(state.entries.Any(e=>String.Equals(e.relative,lost.relative,Ignore)))
                    throw new InvalidDataException("같은 뱅크가 복구 목록에 중복되어 있습니다.");
                state.unavailable.Remove(lost);
                state.entries.Add(lost); // Memory only until a verified commit.
            }
            foreach(var e in state.entries)
            {
                if(e==null||String.IsNullOrWhiteSpace(e.owner)||String.IsNullOrWhiteSpace(e.sha256))
                    throw new InvalidDataException("보관 기록에 필수 소유 정보가 없습니다.");
                ActivePath(documents,e.relative);
                string stash=StashPath(storage,e.storageRelative);
                // An external personal backup can remove the physical file.
                // Keep its immutable manifest entry; fail only when bytes
                // exist but do not match their checksum.
                if(BankFileExists(stash)) Verify(stash,e.bytes,e.sha256);
            }
            return state;
        }
        static void Verify(string path,long bytes,string sha)
        {
            NoLinks(path);
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                if(input.Length!=bytes||!String.Equals(Data.HashOpen(input,System.Threading.CancellationToken.None),sha,Ignore))
                    throw new IOException("뱅크 SHA-256 검증 실패 · 파일은 덮어쓰지 않습니다.");
        }
        // Publish only a complete verified Bank. The original and candidate
        // remain open throughout copying; the final name is never a partial
        // file even if the process dies mid-copy. The private name is short
        // independently of the user's original filename.
        static void CopyVerifiedBank(string source,string destination,long bytes,string sha,Action beforePublish=null)
        {
            NoLinks(source);NoLinks(destination);
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                if(input.Length!=bytes||!ValidHash(sha))
                    throw new IOException("뱅크 복사 원본의 크기 또는 확인값이 다릅니다.");
                PublishBankCopy(input,destination,bytes,sha,()=>{
                    sourceParents.Verify();
                    if(beforePublish!=null)beforePublish();
                });
            }
        }
        internal static MoveJournalWriter.JournalProof PublishBankCopy(FileStream input,string destination,long bytes,string sha,Action beforePublish)
        {
            NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            using(var parents=new VerifiedRecycle.ParentPins(destination))
            {
                if(Data.CheckedAttributes(destination).HasValue)
                    throw new IOException("뱅크 대상이 이미 있습니다. 덮어쓰지 않습니다.");
                string partial=Path.Combine(Path.GetDirectoryName(destination),".hangar-bank-"+Guid.NewGuid().ToString("N")+".partial");
                using(var output=BulkCleanup.CreateDownloadStaging(partial))
                {
                    bool published=false;
                    try
                    {
                        input.Position=0;
                        if(input.Length!=bytes)throw new IOException("복사 원본 크기가 달라졌습니다.");
                        byte[] buffer=new byte[128*1024];
                        int read;long copied=0;
                        while((read=input.Read(buffer,0,buffer.Length))>0)
                        {
                            copied+=read;
                            if(copied>bytes)throw new IOException("복사 원본 크기가 달라졌습니다.");
                            output.Write(buffer,0,read);
                        }
                        output.Flush(true);
                        output.Position=0;
                        if(output.Length!=bytes||!String.Equals(Data.HashOpen(output,System.Threading.CancellationToken.None),sha,Ignore))
                            throw new IOException("뱅크 복사본 SHA-256 검증 실패.");
                        ExternalCampaigns.RequireAllBankGameProcessesClosed();
                        parents.Verify();
                        if(beforePublish!=null)beforePublish();
                        if(Data.CheckedAttributes(destination).HasValue)
                            throw new IOException("복사 직전에 뱅크 대상이 변경됐습니다.");
                        BulkCleanup.RenameVerifiedHandle(output,destination);
                        published=true;
                        return new MoveJournalWriter.JournalProof{sha=sha,identity=BulkCleanup.FileIdentity(output)};
                    }
                    catch
                    {
                        if(!published)
                        {
                            try{BulkCleanup.DiscardDownloadStaging(output);}
                            catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                        throw;
                    }
                }
            }
        }
        // Recovery JSON is input, not authority for filesystem locations.
        // Validate the entire journal before reading or mutating action paths.
        static InvalidDataException InvalidJournal()
        { return new InvalidDataException("뱅크 복구 기록의 경로·소유·해시 정보가 일치하지 않습니다. 원본과 복구 기록을 보존합니다."); }
        static bool ValidHash(string hash)
        { return hash!=null && hash.Length==64 && hash.All(Uri.IsHexDigit); }
        static void JournalRelative(string relative)
        {
            if(String.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||
                relative.Contains("/")||relative.Contains(":")||
                relative.Split('\\').Any(p=>String.IsNullOrWhiteSpace(p)||
                    p.EndsWith(".")||p.EndsWith(" ")||
                    p.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                    System.Text.RegularExpressions.Regex.IsMatch(p.Split('.')[0],
                        @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                throw InvalidJournal();
        }
        static void JournalPath(string actual,string expected)
        {
            // Do not accept alternate spellings (ADS, traversal, device paths)
            // just because normalization could map them to an allowed path.
            if(!String.Equals(actual,expected,Ignore))throw InvalidJournal();
            NoLinks(expected);
        }
        static Dictionary<string,StashedBank> JournalState(string storage,string documents,
            BankStashState state)
        {
            if(state==null||state.version!=1||state.entries==null||
                !String.Equals(state.documentsRoot,Full(documents),Ignore))throw InvalidJournal();
            var entries=new Dictionary<string,StashedBank>(StringComparer.OrdinalIgnoreCase);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in state.entries.Concat(state.unavailable??new List<StashedBank>()))
            {
                if(item==null||String.IsNullOrWhiteSpace(item.owner)||
                    item.bytes<0||!ValidHash(item.sha256))throw InvalidJournal();
                JournalRelative(item.relative);JournalRelative(item.storageRelative);
                ActivePath(documents,item.relative);
                if(!paths.Add(StashPath(storage,item.storageRelative)))throw InvalidJournal();
            }
            foreach(var item in state.entries)
            {
                if(entries.ContainsKey(item.relative))throw InvalidJournal();
                entries.Add(item.relative,item);
            }
            return entries;
        }
        static bool SameBank(StashedBank bank,string owner,long bytes,string sha)
        { return bank!=null && bank.owner==owner && bank.bytes==bytes && String.Equals(bank.sha256,sha,Ignore); }
        static void ValidateJournal(string storage,string documents,BankSwitchJournal journal)
        {
            string stash=Root(storage),accounts=Accounts(documents);
            NoLinks(stash);NoLinks(accounts);NoLinks(JournalFile(storage));NoLinks(StateFile(storage));
            NoLinks(Path.Combine(storage,"ccm-bank-custody.json"));
            if(String.Equals(stash,accounts,Ignore)||Under(stash,accounts)||Under(accounts,stash))
                throw InvalidJournal();
            Guid id;
            if(journal==null||!Guid.TryParseExact(journal.id,"N",out id)||
                journal.actions==null||journal.actions.Count==0||
                journal.fullBackupZips==null||journal.fullBackupHashes==null||
                journal.fullBackupZips.Count!=journal.fullBackupHashes.Count||
                (journal.fullBackupSkipped&&journal.fullBackupZips.Count!=0))
                throw InvalidJournal();
            var before=JournalState(storage,documents,journal.before);
            var after=JournalState(storage,documents,journal.after);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinations=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<journal.actions.Count;i++)
            {
                var a=journal.actions[i];
                if(a==null||String.IsNullOrWhiteSpace(a.owner)||a.bytes<0||
                    !ValidHash(a.sha256)||a.activeBytes<0||a.storedBytes<0)throw InvalidJournal();
                JournalRelative(a.relative);
                if(!seen.Add(a.relative))throw InvalidJournal();
                string live=ActivePath(documents,a.relative);
                StashedBank old,next;
                before.TryGetValue(a.relative,out old);after.TryGetValue(a.relative,out next);
                StashedBank record;
                if(a.restoring)
                {
                    if(a.retireLiveDuplicate||a.differentDuplicate||
                        (a.identicalAlreadyPresent&&a.replaceExisting)||next!=null||
                        !SameBank(old,a.owner,a.bytes,a.sha256))throw InvalidJournal();
                    record=old;
                }
                else if(a.retireLiveDuplicate)
                {
                    if(a.identicalAlreadyPresent||a.replaceExisting||
                        !SameBank(old,a.owner,a.storedBytes,a.storedSha256)||
                        !SameBank(next,a.owner,a.storedBytes,a.storedSha256)||
                        !String.Equals(old.storageRelative,next.storageRelative,Ignore)||
                        !String.Equals(a.activeSha256,a.sha256,Ignore)||a.activeBytes!=a.bytes)
                        throw InvalidJournal();
                    record=old;
                }
                else
                {
                    if(a.identicalAlreadyPresent||a.replaceExisting||a.differentDuplicate||
                        !SameBank(next,a.owner,a.bytes,a.sha256))throw InvalidJournal();
                    // A previously missing stash may be retained as unavailable
                    // when a new live Bank is independently discovered.
                    if(old!=null && (BankFileExists(StashPath(storage,old.storageRelative))||
                        !(journal.after.unavailable??new List<StashedBank>()).Any(x=>
                            String.Equals(x.relative,old.relative,Ignore)&&
                            String.Equals(x.storageRelative,old.storageRelative,Ignore)&&
                            SameBank(x,old.owner,old.bytes,old.sha256))))throw InvalidJournal();
                    record=next;
                }
                string stored=StashPath(storage,record.storageRelative);
                if(!destinations.Add(stored))throw InvalidJournal();
                JournalPath(a.from,a.restoring?stored:live);
                JournalPath(a.to,a.restoring?live:stored);
                if(a.identicalAlreadyPresent||a.replaceExisting||a.retireLiveDuplicate)
                    if(!ValidHash(a.activeSha256))throw InvalidJournal();
                if(a.replaceExisting||a.retireLiveDuplicate)
                {
                    string folder=Path.Combine(stash,"collision-history",journal.id);
                    JournalPath(a.activeArchive,Path.Combine(folder,i.ToString("D4")+"-live.SC2Bank"));
                    JournalPath(a.storedArchive,Path.Combine(folder,i.ToString("D4")+"-backup.SC2Bank"));
                }
                else if(!String.IsNullOrEmpty(a.activeArchive)||!String.IsNullOrEmpty(a.storedArchive))
                    throw InvalidJournal();
            }
            // The full-account backups have fixed names in their own directory.
            string backupRoot=Path.Combine(stash,"full-backups");
            var zips=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<journal.fullBackupZips.Count;i++)
            {
                string zip=journal.fullBackupZips[i];
                if(String.IsNullOrWhiteSpace(zip)||!ValidHash(journal.fullBackupHashes[i]))
                    throw InvalidJournal();
                string name=Path.GetFileName(zip);JournalRelative(name);
                if(!name.StartsWith("Banks-",Ignore)||!name.EndsWith(".zip",Ignore)||!zips.Add(zip))
                    throw InvalidJournal();
                JournalPath(zip,Path.Combine(backupRoot,name));
            }
            if(journal.custodyPublishStarted)
            {
                var custody=journal.custodyBefore;
                if(custody==null||custody.version!=1||custody.items==null||
                    !String.Equals(Full(custody.documentsRoot),Full(documents),Ignore))
                    throw InvalidJournal();
                var owned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var item in custody.items)
                {
                    if(item==null||String.IsNullOrWhiteSpace(item.campaignId)||
                        item.bytes<0||!ValidHash(item.sha256)||!owned.Add(item.relative))
                        throw InvalidJournal();
                    JournalRelative(item.relative);ActivePath(documents,item.relative);
                }
            }
            // History files themselves must not be redirected.
            NoLinks(Path.Combine(stash,"reconciled-history",journal.id+".json"));
            NoLinks(Path.Combine(stash,"collision-history",journal.id,"manifest.json"));
        }
        static void ValidateRollbackFiles(BankSwitchJournal journal,string storage)
        {
            // Check every affected file before reversing the first action.
            // Preserve legitimate conflicts for explicit user resolution.
            foreach(var a in journal.actions)
            {
                bool source=BankFileExists(a.from),destination=BankFileExists(a.to);
                if(BankDirectoryExists(a.from)||BankDirectoryExists(a.to))throw InvalidJournal();
                if(a.retireLiveDuplicate)
                {
                    Verify(a.to,a.storedBytes,a.storedSha256);
                    if(source)Verify(a.from,a.bytes,a.sha256);
                    else VerifyCollisionArchives(a);
                }
                else if(a.replaceExisting)
                {
                    if(source)Verify(a.from,a.bytes,a.sha256);
                    bool unchanged=destination&&
                        String.Equals(Data.Hash(a.to),a.activeSha256,Ignore);
                    if(unchanged)Verify(a.to,LiveBytes(a),a.activeSha256);
                    else if(destination)Verify(a.to,a.bytes,a.sha256);
                    if(!source||!unchanged)VerifyCollisionArchives(a);
                }
                else if(a.identicalAlreadyPresent)
                {
                    Verify(a.from,a.bytes,a.sha256);
                    Verify(a.to,LiveBytes(a),a.activeSha256);
                }
                else
                {
                    if(!source&&!destination)throw new IOException("복구할 뱅크 양쪽이 모두 없습니다.");
                    if(source)Verify(a.from,a.bytes,a.sha256);
                    if(destination)Verify(a.to,a.bytes,a.sha256);
                }
            }
            foreach(var bank in journal.before.entries)
            {
                string file=StashPath(storage,bank.storageRelative);
                if(BankFileExists(file))Verify(file,bank.bytes,bank.sha256);
            }
        }
        public static bool HasPending(string storage)
        {
            // A malformed, inaccessible or redirected marker is not proof
            // that a transaction is absent. Keep the recovery boundary closed.
            try
            {
                string path=JournalFile(storage);
                NoLinks(path);
                return Data.CheckedAttributes(path).HasValue;
            }
            catch(IOException){return true;}
            catch(InvalidDataException){return true;}
            catch(UnauthorizedAccessException){return true;}
        }
        internal sealed class BankRepairIntent
        {
            public int version {get;set;}
            public string id {get;set;}
            public string campaign {get;set;}
            public string activeVersion {get;set;}
            public string applyMode {get;set;}
            public string gameRoot {get;set;}
            public string beforeSha {get;set;}
            public BankStashState before {get;set;}
            public StashedBank entry {get;set;}
        }
        internal sealed class BankRepairLiveConflict
        {
            public string intentId {get;set;}
            public string markerSha {get;set;}
            public string stateSha {get;set;}
            public string registrySha {get;set;}
            public string campaign {get;set;}
            public string activeVersion {get;set;}
            public string applyMode {get;set;}
            public string gameRoot {get;set;}
            public string relative {get;set;}
            public string storedSha {get;set;}
            public long storedBytes {get;set;}
            public string liveSha {get;set;}
            public long liveBytes {get;set;}
            public string liveIdentity {get;set;}
        }
        internal sealed class BankRepairLiveConflictException:IOException
        {
            internal BankRepairLiveConflict Conflict {get;private set;}
            internal BankRepairLiveConflictException(BankRepairLiveConflict conflict)
                :base("중단된 뱅크 복원 위치에 다른 진행 데이터가 있습니다. 승인 없이 덮어쓰거나 확정하지 않습니다.")
            {Conflict=conflict;}
        }
        sealed class BankRepairKeepLiveReceipt
        {
            public int version {get;set;}
            public string recordedUtc {get;set;}
            public BankRepairLiveConflict approval {get;set;}
        }
        internal static bool HasGameRecoveryBoundary(string storage)
        {
            try
            {
                return new[]{"transaction","vanilla-transaction","dedicated-ccm-transaction",
                    @"dedicated\transaction","apply-operation.pending","review-operation.pending.json",
                    "concurrent-apply-abandoned.pending"}.Any(name=>Data.CheckedAttributes(Data.Under(storage,name)).HasValue)||
                    CcmTransitionGate.HasBrokenPublishedReview(storage);
            }
            catch(Exception){return true;}
        }
        static void RequireRepairBoundary(string storage)
        {
            if(HasGameRecoveryBoundary(storage)||HasPending(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage))
                throw new IOException("게임 또는 뱅크 전환 복구를 먼저 완료해 주세요. 뱅크 원본을 보존합니다.");
        }
        static string RepairPendingFile(string storage)
        {return Path.Combine(Root(storage),"repair.pending.json");}
        internal static bool HasPendingRepair(string storage)
        {
            try{
                string path=RepairPendingFile(storage);NoLinks(path);
                return Data.CheckedAttributes(path).HasValue;
            }
            catch(IOException){return true;}
            catch(InvalidDataException){return true;}
            catch(UnauthorizedAccessException){return true;}
        }
        static bool SameRepairEntry(StashedBank left,StashedBank right)
        {
            return left!=null&&right!=null&&String.Equals(left.relative,right.relative,Ignore)&&
                String.Equals(left.storageRelative,right.storageRelative,Ignore)&&
                SameBank(left,right.owner,right.bytes,right.sha256);
        }
        static void WriteRepairIntent(string path,object intent)
        {
            NoLinks(path);
            byte[] bytes=new System.Text.UTF8Encoding(false).GetBytes(Data.Json.Serialize(intent));
            using(var parents=new VerifiedRecycle.ParentPins(path))
            {
                if(Data.CheckedAttributes(path).HasValue)throw new IOException("기존 복원 기록을 덮어쓰지 않습니다.");
                string temp=Path.Combine(Path.GetDirectoryName(path),".repair-"+Guid.NewGuid().ToString("N")+".partial");
                using(var stream=BulkCleanup.CreateDownloadStaging(temp))
                {
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                    parents.Verify();BulkCleanup.RenameVerifiedHandle(stream,path);
                }
            }
        }
        static string KeepLiveReceiptPath(string storage,string id)
        {return Path.Combine(Root(storage),"reconciled-history","repair-"+id+"-keep-live.json");}
        static string KeepLiveArchivePath(string storage,BankRepairLiveConflict approval)
        {return Path.Combine(Root(storage),"reconciled-history","repair-"+approval.intentId+"-keep-live",approval.liveSha.ToLowerInvariant()+".SC2Bank");}
        static bool KeepLiveMatchesIntent(BankRepairLiveConflict a,BankRepairIntent i,string markerSha,string registrySha)
        {
            return a!=null&&a.intentId==i.id&&a.markerSha==markerSha&&a.stateSha==i.beforeSha&&
                a.registrySha==registrySha&&a.campaign==i.campaign&&a.activeVersion==i.activeVersion&&
                a.applyMode==i.applyMode&&String.Equals(a.gameRoot,i.gameRoot,Ignore)&&
                a.relative==i.entry.relative&&a.storedSha==i.entry.sha256&&a.storedBytes==i.entry.bytes&&
                ValidHash(a.liveSha)&&a.liveBytes>0&&!String.IsNullOrWhiteSpace(a.liveIdentity)&&
                (a.liveBytes!=a.storedBytes||!String.Equals(a.liveSha,a.storedSha,Ignore));
        }
        static BankRepairKeepLiveReceipt ReadKeepLiveReceipt(string path,string storage,
            BankRepairIntent intent,string markerSha,string registrySha,out string sha)
        {
            sha=null;NoLinks(path);
            if(!Data.CheckedAttributes(path).HasValue)return null;
            using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                sha=Data.HashOpen(pin,System.Threading.CancellationToken.None);
                BankRepairKeepLiveReceipt record;
                try { record=Data.Read<BankRepairKeepLiveReceipt>(path); }
                catch(ArgumentException error) { throw new InvalidDataException("승인된 뱅크 충돌 기록을 읽을 수 없습니다. 원본을 보존합니다.",error); }
                catch(InvalidOperationException error) { throw new InvalidDataException("승인된 뱅크 충돌 기록을 읽을 수 없습니다. 원본을 보존합니다.",error); }
                DateTime recorded;
                if(record==null||record.version!=1||!DateTime.TryParse(record.recordedUtc,out recorded)||
                    !KeepLiveMatchesIntent(record.approval,intent,markerSha,registrySha))
                    throw new IOException("이전 승인된 뱅크 충돌 기록이 변경됐습니다. 원본과 기록을 보존합니다.");
                Verify(KeepLiveArchivePath(storage,record.approval),record.approval.liveBytes,record.approval.liveSha);
                return record;
            }
        }
        // Preserve the exact displaced receipt rather than overwriting it
        // when the user approves a newer, different live progress version.
        static void ArchiveRepairReceipt(string path,string expectedSha)
        {
            NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var pin=BulkCleanup.OpenZipForRename(path))
            {
                BulkCleanup.FileIdentity(pin);
                if(Data.HashOpen(pin,System.Threading.CancellationToken.None)!=expectedSha)
                    throw new IOException("복원 승인 이력이 변경됐습니다.");
                string prior=Path.Combine(Path.GetDirectoryName(path),"repair-history-"+Guid.NewGuid().ToString("N")+".json");
                parents.Verify();BulkCleanup.RenameVerifiedHandle(pin,prior);
            }
        }
        static int FinishRepairIntent(string storage,string documents,string gameRoot,
            string campaignId,string expectedVersion,string expectedMode,
            VerifiedRecycle.ParentPins registryParents,VerifiedRecycle.ParentPins stateParents,
            BankRepairLiveConflict approvedKeepLive=null)
        {
            string marker=RepairPendingFile(storage),statePath=StateFile(storage);
            NoLinks(marker);
            var intent=Data.Read<BankRepairIntent>(marker);
            Guid id;
            if(intent==null||intent.version!=1||!Guid.TryParseExact(intent.id,"N",out id)||
                intent.campaign!=campaignId||intent.activeVersion!=expectedVersion||
                intent.applyMode!=expectedMode||!String.Equals(intent.gameRoot,Full(gameRoot),Ignore)||
                intent.entry==null||intent.entry.owner!=campaignId||!ValidHash(intent.beforeSha)||
                !ValidHash(intent.entry.sha256)||intent.entry.bytes<=0)
                throw new InvalidDataException("중단된 뱅크 복원 대상이 현재 승인 내용과 다릅니다.");
            var entry=intent.entry;
            JournalRelative(entry.relative);JournalRelative(entry.storageRelative);
            JournalState(storage,documents,intent.before);
            if(!UnlinkedBanks.IsRecordedOwner(storage,entry.relative,campaignId))
                throw new IOException("중단된 복원 대상의 소유권이 변경됐습니다.");
            var after=Data.Json.Deserialize<BankStashState>(Data.Json.Serialize(intent.before));
            if(after.entries.Concat(after.unavailable??new List<StashedBank>()).Count(e=>SameRepairEntry(e,entry))!=1)
                throw new InvalidDataException("중단된 복원의 원장 항목이 일치하지 않습니다.");
            after.entries.RemoveAll(e=>SameRepairEntry(e,entry));
            if(after.unavailable!=null)after.unavailable.RemoveAll(e=>SameRepairEntry(e,entry));
            string source=StashPath(storage,entry.storageRelative),dest=ActivePath(documents,entry.relative);
            string receipt=Path.Combine(Root(storage),"reconciled-history","repair-"+intent.id+".json");
            string keepReceipt=KeepLiveReceiptPath(storage,intent.id);
            NoLinks(receipt);
            using(var markerPin=new FileStream(Data.IoPath(marker),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var statePin=new FileStream(Data.IoPath(statePath),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string markerSha=Data.HashOpen(markerPin,System.Threading.CancellationToken.None);
                string markerIdentity=BulkCleanup.FileIdentity(markerPin);
                // Re-read while pinned: the parsed intent must be the exact
                // operation which remains on disk throughout the repair.
                if(!Data.SameState(intent,Data.Read<BankRepairIntent>(marker)))
                    throw new IOException("복원 기록이 변경됐습니다.");
                string currentSha=Data.HashOpen(statePin,System.Threading.CancellationToken.None);
                var stateProof=new MoveJournalWriter.JournalProof{sha=currentSha,identity=BulkCleanup.FileIdentity(statePin)};
                var current=Data.Read<BankStashState>(statePath);
                JournalState(storage,documents,current);
                bool before=String.Equals(currentSha,intent.beforeSha,Ignore)&&Data.SameState(current,intent.before);
                bool committed=Data.SameState(current,after);
                if(!before&&!committed)throw new IOException("복원 중 보관 원장이 달라져 양쪽 원본을 보존합니다.");
                if(approvedKeepLive!=null&&!before)
                    throw new IOException("승인한 뱅크 복원 상태가 이미 변경되었습니다.");
                string registrySha=Data.Hash(Path.Combine(storage,"bank-owner-links.json"));
                string keepReceiptSha;
                var keep=ReadKeepLiveReceipt(keepReceipt,storage,intent,markerSha,registrySha,out keepReceiptSha);
                var parts=entry.relative.Split('\\');
                string profile=Path.Combine(Accounts(documents),parts[0],parts[1]);
                if(!BankDirectoryExists(profile))throw new IOException("기존 뱅크 계정 프로필을 확인하지 못했습니다.");
                NoLinks(profile);
                using(var profileParents=new VerifiedRecycle.ParentPins(Path.Combine(profile,"bank-repair-anchor")))
                using(var sourceParents=new VerifiedRecycle.ParentPins(source))
                using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    BulkCleanup.FileIdentity(input);
                    if(input.Length!=entry.bytes||!String.Equals(Data.HashOpen(input,System.Threading.CancellationToken.None),entry.sha256,Ignore))
                        throw new IOException("보관 뱅크 SHA 검증 실패.");
                    if(!Data.CheckedAttributes(dest).HasValue)
                    {
                        if(committed||approvedKeepLive!=null||keep!=null)
                            throw new IOException("승인 또는 확정된 뱅크 원위치가 비어 있습니다. 원본을 보존합니다.");
                        Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(dest)));NoLinks(dest);
                    }
                    using(var destParents=new VerifiedRecycle.ParentPins(dest))
                    {
                        if(!Data.CheckedAttributes(dest).HasValue)
                        {
                            PublishBankCopy(input,dest,entry.bytes,entry.sha256,()=>{
                                RequireRepairBoundary(storage);
                                registryParents.Verify();stateParents.Verify();sourceParents.Verify();destParents.Verify();profileParents.Verify();
                                if(HasPending(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage)||
                                    !UnlinkedBanks.IsRecordedOwner(storage,entry.relative,campaignId)||
                                    Data.CheckedAttributes(dest).HasValue)
                                    throw new IOException("복원 직전 소유권 또는 원위치가 변경됐습니다.");
                            });
                        }
                        using(var livePin=new FileStream(Data.IoPath(dest),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            string liveIdentity=BulkCleanup.FileIdentity(livePin);
                            if(livePin.Length<=0)throw new IOException("원위치 뱅크가 비어 있습니다. 원본을 보존합니다.");
                            string liveSha=before?Data.HashOpen(livePin,System.Threading.CancellationToken.None):null;
                            bool conflict=before&&(livePin.Length!=entry.bytes||!String.Equals(liveSha,entry.sha256,Ignore));
                            var normalHistory=new {
                                version=1,reason="explicit verified missing Bank copy restoration",
                                campaign=campaignId,recordedUtc=DateTime.UtcNow.ToString("o"),
                                relative=entry.relative,immutableStoredPath=source,
                                storedSha256=entry.sha256,bytes=entry.bytes,livePath=dest,
                                previousStateSha256=intent.beforeSha,previousState=intent.before
                            };
                            if(approvedKeepLive!=null&&!conflict)
                                throw new IOException("승인 당시의 뱅크 충돌 상태가 변경됐습니다.");
                            if(conflict)
                            {
                                var observed=new BankRepairLiveConflict{
                                    intentId=intent.id,markerSha=markerSha,stateSha=currentSha,registrySha=registrySha,
                                    campaign=campaignId,activeVersion=expectedVersion,applyMode=expectedMode,gameRoot=intent.gameRoot,
                                    relative=entry.relative,storedSha=entry.sha256,storedBytes=entry.bytes,
                                    liveSha=liveSha,liveBytes=livePin.Length,liveIdentity=liveIdentity
                                };
                                if(approvedKeepLive!=null&&!Data.SameState(observed,approvedKeepLive))
                                    throw new IOException("충돌 승인 후 실제 뱅크·소유권·복구 기록이 변경됐습니다. 다시 확인해 주세요.");
                                if(keep==null||!Data.SameState(keep.approval,observed))
                                {
                                    if(approvedKeepLive==null)throw new BankRepairLiveConflictException(observed);
                                    string archived=KeepLiveArchivePath(storage,observed);
                                    if(!Data.CheckedAttributes(archived).HasValue)
                                        PublishBankCopy(livePin,archived,observed.liveBytes,observed.liveSha,()=>{
                                            RequireRepairBoundary(storage);
                                            registryParents.Verify();stateParents.Verify();destParents.Verify();sourceParents.Verify();
                                            if(!UnlinkedBanks.IsRecordedOwner(storage,entry.relative,campaignId))
                                                throw new IOException("충돌 보관 중 소유권이 변경됐습니다.");
                                        });
                                    Verify(archived,observed.liveBytes,observed.liveSha);
                                    if(keep!=null)ArchiveRepairReceipt(keepReceipt,keepReceiptSha);
                                    keep=new BankRepairKeepLiveReceipt{version=1,recordedUtc=DateTime.UtcNow.ToString("o"),approval=observed};
                                    Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(keepReceipt)));
                                    WriteRepairIntent(keepReceipt,keep);
                                    keepReceiptSha=Data.Hash(keepReceipt);
                                }
                                // A normal pre-commit restoration receipt is
                                // no longer authority for the different live
                                // bytes. Preserve it, but only the conflict
                                // receipt may attest the chosen resolution.
                                if(BankFileExists(receipt))
                                {
                                    string normalSha;
                                    using(var normalPin=new FileStream(Data.IoPath(receipt),FileMode.Open,FileAccess.Read,FileShare.Read))
                                    {
                                        WriteVerifiedBankHistory(receipt,normalHistory);
                                        normalSha=Data.HashOpen(normalPin,System.Threading.CancellationToken.None);
                                    }
                                    ArchiveRepairReceipt(receipt,normalSha);
                                }
                            }
                            else if(before)
                            {
                                if(keep!=null){ArchiveRepairReceipt(keepReceipt,keepReceiptSha);keep=null;}
                                WriteVerifiedBankHistory(receipt,normalHistory);
                            }
                            else if(keep==null)
                            {
                                if(!BankFileExists(receipt))throw new IOException("확정된 복원 이력이 누락됐습니다. 원본을 보존합니다.");
                                WriteVerifiedBankHistory(receipt,normalHistory);
                            }
                            else if(BankFileExists(receipt))
                                throw new IOException("복원 완료 이력이 중복되어 원본을 보존합니다.");
                            // Hold the chosen durable receipt and the exact
                            // archived live copy through ledger publication.
                            using(var keepPin=keep==null?null:new FileStream(Data.IoPath(keepReceipt),FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var copyPin=keep==null?null:new FileStream(Data.IoPath(KeepLiveArchivePath(storage,keep.approval)),FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                            if(keep!=null&&(!Data.SameState(keep,Data.Read<BankRepairKeepLiveReceipt>(keepReceipt))||
                                Data.HashOpen(keepPin,System.Threading.CancellationToken.None)!=keepReceiptSha||
                                copyPin.Length!=keep.approval.liveBytes||
                                Data.HashOpen(copyPin,System.Threading.CancellationToken.None)!=keep.approval.liveSha))
                                throw new IOException("승인된 충돌 보존 자료가 변경됐습니다.");
                            ExternalCampaigns.RequireAllBankGameProcessesClosed();
                            RequireRepairBoundary(storage);
                            registryParents.Verify();stateParents.Verify();sourceParents.Verify();destParents.Verify();
                            if(HasPending(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage)||
                                !UnlinkedBanks.IsRecordedOwner(storage,entry.relative,campaignId))
                                throw new IOException("복원 원장을 확정하기 전에 소유권 또는 복구 상태가 변경됐습니다.");
                            if(before)
                            {
                                statePin.Dispose();
                                stateProof=Library.WriteBoundJson(statePath,after,stateProof);
                            }
                            Library.RequireOptionalStateProof(statePath,stateProof);
                            if(!Data.SameState(Data.Read<BankStashState>(statePath),after))
                                throw new IOException("뱅크 복원 원장 확정 검증 실패.");
                            markerPin.Dispose();
                            Storage.DeleteExactInstallFile(marker,markerSha,markerIdentity);
                            return 1;
                            }
                        }
                    }
                }
            }
        }
        // Explicit repair from the error readout: restore only missing, linked
        // files of the active campaign. Preserve the stash and every live file.
        internal static int RestoreMissingLinkedCopies(string storage,string documents,
            string gameRoot,string campaignId,string expectedVersion=null,string expectedMode=null)
        {return RestoreMissingLinkedCopiesCore(storage,documents,gameRoot,campaignId,expectedVersion,expectedMode,null);}
        internal static int ResolvePendingRepairKeepingLive(string storage,string documents,string gameRoot,
            string campaignId,string expectedVersion,string expectedMode,BankRepairLiveConflict approval)
        {
            if(approval==null||String.IsNullOrWhiteSpace(campaignId))throw new InvalidOperationException("뱅크 충돌에 대한 사용자 승인이 필요합니다.");
            return RestoreMissingLinkedCopiesCore(storage,documents,gameRoot,campaignId,expectedVersion,expectedMode,approval);
        }
        static int RestoreMissingLinkedCopiesCore(string storage,string documents,
            string gameRoot,string campaignId,string expectedVersion,string expectedMode,BankRepairLiveConflict approval)
        {
            if(String.IsNullOrWhiteSpace(campaignId))return 0;
            using(var gate=CcmTransitionGate.EnterBankRepair(storage,gameRoot,HasPendingRepair(storage)))
            {
                RequireRepairBoundary(storage);
                if(approval!=null&&!HasPendingRepair(storage))
                    throw new IOException("승인한 뱅크 복원 기록이 더 이상 존재하지 않습니다.");
                ValidateRoots(storage,documents,gameRoot,true);
                if(HasPending(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage))
                    throw new IOException("중단된 뱅크 복구부터 완료해야 합니다.");
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                string registry=Data.Under(storage,"bank-owner-links.json");
                string statePath=StateFile(storage);
                string activePath=Data.Under(storage,"active.json");
                if(!File.Exists(registry)||!File.Exists(statePath))
                {
                    if(HasPendingRepair(storage))throw new IOException("중단된 뱅크 복원 원장이 누락됐습니다.");
                    return 0;
                }
                NoLinks(registry);NoLinks(statePath);NoLinks(activePath);
                int restored=0;
                using(var registryParents=new VerifiedRecycle.ParentPins(registry))
                using(var stateParents=new VerifiedRecycle.ParentPins(statePath))
                using(var registryPin=new FileStream(Data.IoPath(registry),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var activePin=expectedMode==null&&expectedVersion==null?null:
                    new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(activePin!=null)
                    {
                        var active=Data.Read<State>(activePath);
                        if(active==null||active.active!=campaignId||active.versionKey!=expectedVersion||
                            active.applyMode!=expectedMode||!String.Equals(active.gameRoot,Full(gameRoot),Ignore))
                            throw new IOException("적용된 캠페인이 달라져 복원하지 않았습니다.");
                    }
                    if(HasPendingRepair(storage))
                        restored+=FinishRepairIntent(storage,documents,gameRoot,campaignId,expectedVersion,expectedMode,
                            registryParents,stateParents,approval);
                    if(approval!=null){gate.MarkVerifiedCommit();return restored;}
                    var entries=VerifiedRepairEntries(storage,documents,campaignId);
                    foreach(var entry in entries)
                    {
                        JournalRelative(entry.relative);JournalRelative(entry.storageRelative);
                        string dest=ActivePath(documents,entry.relative);
                        if(Data.CheckedAttributes(dest).HasValue)continue;
                        using(var statePin=new FileStream(Data.IoPath(statePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                        string stateSha=Data.HashOpen(statePin,System.Threading.CancellationToken.None);
                        var state=Data.Read<BankStashState>(statePath);
                        JournalState(storage,documents,state);
                        var records=state.entries.Concat(state.unavailable??new List<StashedBank>()).Where(e=>
                            String.Equals(e.relative,entry.relative,Ignore)&&
                            String.Equals(e.storageRelative,entry.storageRelative,Ignore)&&
                            SameBank(e,entry.owner,entry.bytes,entry.sha256)).ToArray();
                        if(records.Length!=1)
                            throw new IOException("복원 대상의 현재 보관 원장이 변경됐습니다.");
                        var parts=entry.relative.Split('\\');
                        string profile=Path.Combine(Accounts(documents),parts[0],parts[1]);
                        if(!BankDirectoryExists(profile))throw new IOException("기존 뱅크 계정 프로필을 확인하지 못했습니다.");
                        NoLinks(profile);
                        Verify(StashPath(storage,entry.storageRelative),entry.bytes,entry.sha256);
                        if(entry.bytes<=0)throw new IOException("빈 뱅크 보관본은 자동 복원하지 않습니다.");
                        if(HasPending(storage)||UnlinkedBanks.HasPendingRecordedCleanup(storage)||
                            !UnlinkedBanks.IsRecordedOwner(storage,entry.relative,campaignId)||
                            Data.CheckedAttributes(dest).HasValue)
                            throw new IOException("복원 대상이 변경되어 원본을 보존합니다.");
                        // Publish durable intent before the live file can
                        // appear. If the process stops at any later stage,
                        // the next explicit repair can finish the same plan.
                        WriteRepairIntent(RepairPendingFile(storage),new BankRepairIntent{
                            version=1,id=Guid.NewGuid().ToString("N"),campaign=campaignId,
                            activeVersion=expectedVersion,applyMode=expectedMode,gameRoot=Full(gameRoot),
                            beforeSha=stateSha,before=state,entry=records[0]
                        });
                        }
                        restored+=FinishRepairIntent(storage,documents,gameRoot,campaignId,expectedVersion,expectedMode,
                            registryParents,stateParents);
                    }
                }
                gate.MarkVerifiedCommit();
                return restored;
            }
        }
        internal static bool HasVerifiedStoredCopy(string storage,string documents,
            string relative,out string sha256)
        {
            string owner;
            return HasVerifiedStoredCopy(storage,documents,relative,out sha256,out owner);
        }
        internal static bool HasVerifiedStoredCopy(string storage,string documents,
            string relative,out string sha256,out string owner)
        {
            sha256=null;
            owner=null;
            if(HasPending(storage))return false; // pending has its own red status
            string stateFile=StateFile(storage);
            NoLinks(stateFile);
            var attributes=Data.CheckedAttributes(stateFile);
            if(!attributes.HasValue)return false;
            if((attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("뱅크 보관 원장이 파일이 아닙니다.");
            var state=Data.Read<BankStashState>(stateFile);
            if(state==null || state.version!=1 || state.entries==null ||
                !String.Equals(state.documentsRoot,Full(documents),Ignore))
                throw new InvalidDataException("뱅크 보관 기록과 Windows 사용자 경로가 다릅니다.");
            var found=state.entries.Where(entry=>String.Equals(
                entry.relative,relative,Ignore)).ToArray();
            if(found.Length>1)throw new InvalidDataException("보관 기록에 같은 뱅크가 중복돼 있습니다: "+relative);
            if(found.Length==0)return false;
            var storedItem=found[0];
            string path=StashPath(storage,storedItem.storageRelative);
            Verify(path,storedItem.bytes,storedItem.sha256);
            sha256=storedItem.sha256;
            owner=storedItem.owner;
            return true;
        }
        public static BankSwitchJournal Pending(string storage)
        {
            NoLinks(JournalFile(storage));
            MoveJournalWriter.JournalProof proof;
            var journal=Library.ReadBoundJson<BankSwitchJournal>(JournalFile(storage),128L*1024*1024,out proof);
            if(proof==null)return null;
            if(journal==null)throw InvalidJournal();
            if(journal.proofSchema!=0&&(journal.proofSchema!=2||
                !BankRecordProof.SameNode(journal.journalIdentity,proof.identity)))
                throw new IOException("Bank transaction journal physical identity changed.");
            journal.currentProof=proof;return journal;
        }
        internal static BankSwitchJournal Pending(string storage,string documents)
        {
            var journal=Pending(storage);
            if(journal!=null)ValidateJournal(storage,documents,journal);
            return journal;
        }
        static string CustodyFile(string storage)
        {return Path.Combine(storage,"ccm-bank-custody.json");}
        static string OwnerFile(string storage)
        {return Path.Combine(storage,"bank-owner-links.json");}
        static MoveJournalWriter.JournalProof RecordProof(string path)
        {
            NoLinks(path);
            return Data.CheckedAttributes(path).HasValue?MoveJournalWriter.ReadProof(path):null;
        }
        static void RequireOriginal(string path,BankRecordProof proof)
        {Library.RequireOptionalStateProof(path,proof==null?null:proof.Open());}
        static void RequireSwitchJournal(string storage,BankSwitchJournal journal)
        {
            if(journal==null||journal.proofSchema!=2||journal.currentProof==null)
                throw new IOException("Bank recovery journal lacks durable physical identity; preserve for review.");
            Library.RequireOptionalStateProof(JournalFile(storage),journal.currentProof);
        }
        internal static void RequireRecoveryMetadata(string storage,BankSwitchJournal journal)
        {
            RequireSwitchJournal(storage,journal);
            RequireOriginal(OwnerFile(storage),journal.ownerBeforeProof);
            KnownRecord(StateFile(storage),journal.stateBeforeProof,journal.stateAfterProof,journal.stateRollbackProof);
            KnownRecord(CustodyFile(storage),journal.custodyBeforeProof,journal.custodyAfterProof,journal.custodyRollbackProof);
        }
        static void WriteSwitchJournal(string storage,BankSwitchJournal journal)
        {
            if(journal.currentProof!=null)RequireSwitchJournal(storage,journal);
            NoLinks(JournalFile(storage));
            Directory.CreateDirectory(Data.IoPath(Root(storage)));
            journal.currentProof=Library.PublishProtectedStateWithIntent(JournalFile(storage),
                identity=>{journal.journalIdentity=identity;return Library.IdentityBytes(journal);},
                journal.currentProof,null);
        }
        static void DeleteSwitchJournal(string storage,BankSwitchJournal journal)
        {
            RequireSwitchJournal(storage,journal);
            Storage.DeleteExactInstallFile(JournalFile(storage),journal.currentProof.sha,journal.currentProof.identity);
        }
        // A staged intent is persisted before publication. ReplaceFile can
        // inherit the predecessor creation time, so match its physical index
        // and exact content; never adopt a same-byte replacement.
        static MoveJournalWriter.JournalProof KnownRecord(string path,BankRecordProof before,
            BankRecordProof after,BankRecordProof rollback)
        {
            var now=RecordProof(path);
            if(now==null&&before==null)return null;
            if((before!=null&&before.Matches(now))||(after!=null&&after.Matches(now,true))||
                (rollback!=null&&rollback.Matches(now,true)))return now;
            throw new IOException("Bank ledger changed outside the current transaction: "+Path.GetFileName(path));
        }
        static bool IsPublished(BankRecordProof proof,MoveJournalWriter.JournalProof now)
        {return proof!=null&&proof.Matches(now,true);}
        static void PublishSwitchRecord(string storage,BankSwitchJournal journal,string path,object model,
            MoveJournalWriter.JournalProof before,Action<BankRecordProof> remember)
        {
            RequireSwitchJournal(storage,journal);
            Library.PublishProtectedStateWithIntent(path,identity=>Library.IdentityBytes(model),before,
                staged=>{remember(BankRecordProof.From(staged));WriteSwitchJournal(storage,journal);},false,true);
        }
        // A pending transaction by itself is NEVER permission to bypass
        // the old custody ledger: only a complete verified, backed-up switch
        // to the exact requested campaign can do so.
        public static bool IsFullyPrepared(string storage,string documents,string from,string to)
        {
            string file=JournalFile(storage);
            if(!File.Exists(file))return false;
            BankSwitchJournal journal;
            try { journal=Pending(storage,documents); }
            catch(InvalidDataException) { return false; }
            if(journal==null||journal.proofSchema!=2||journal.rollingBack||
                journal.actions==null||journal.actions.Count==0||
                journal.actions.Any(a=>!a.finished)||journal.fullBackupZips==null||
                journal.fullBackupHashes==null||
                journal.fullBackupHashes.Count!=journal.fullBackupZips.Count||
                journal.fullBackupSkipped && journal.fullBackupZips.Count!=0 ||
                !String.Equals(journal.fromCampaign,from,StringComparison.Ordinal)||
                !String.Equals(journal.toCampaign,to,StringComparison.Ordinal)||
                !String.Equals(journal.before.documentsRoot,Full(documents),Ignore))
                return false;
            RequireOriginal(OwnerFile(storage),journal.ownerBeforeProof);
            KnownRecord(StateFile(storage),journal.stateBeforeProof,journal.stateAfterProof,null);
            KnownRecord(CustodyFile(storage),journal.custodyBeforeProof,journal.custodyAfterProof,null);
            if(!journal.actions.All(a=>a.retireLiveDuplicate?
                BankFileExists(a.to)&&!BankFileExists(a.from):
                a.identicalAlreadyPresent?
                    a.restoring&&BankFileExists(a.to)&&BankFileExists(a.from):
                    BankFileExists(a.to)&&!BankFileExists(a.from)))return false;
            foreach(var action in journal.actions)
            {
                Verify(action.to,action.retireLiveDuplicate?action.storedBytes:
                    action.identicalAlreadyPresent?LiveBytes(action):action.bytes,
                    action.retireLiveDuplicate?action.storedSha256:
                    action.identicalAlreadyPresent?action.activeSha256:action.sha256);
                if(action.identicalAlreadyPresent)
                    Verify(action.from,action.bytes,action.sha256);
                if(action.replaceExisting||action.retireLiveDuplicate)
                    VerifyCollisionArchives(action);
            }
            for(int i=0;!journal.fullBackupSkipped && i<journal.fullBackupZips.Count;i++)
            {
                string zip=journal.fullBackupZips[i],hash=journal.fullBackupHashes[i];
                if(!BankFileExists(zip)||new FileInfo(Data.IoPath(zip)).Length==0||
                    !String.Equals(Data.Hash(zip),hash,Ignore))return false;
            }
            return true;
        }
        public static Dictionary<string,StashedBank> VerifiedEntries(string storage,string documents)
        {
            BankStashState state;
            if(HasPending(storage))
            {
                var pending=Pending(storage,documents);
                if(pending==null||pending.after==null||
                    !String.Equals(pending.after.documentsRoot,Full(documents),Ignore))
                    throw new InvalidDataException("다른 Windows 사용자에 속한 미완료 뱅크 보관본입니다.");
                state=pending.after;
                foreach(var record in state.entries)
                {
                    ActivePath(documents,record.relative);
                    string file=StashPath(storage,record.storageRelative);
                    if(BankFileExists(file))Verify(file,record.bytes,record.sha256);
                }
            }
            else state=Read(storage,documents);
            return state.entries.Where(e=>
                BankFileExists(StashPath(storage,e.storageRelative)))
                .ToDictionary(e=>e.relative,StringComparer.OrdinalIgnoreCase);
        }
        public static bool IsUnresolvedExternalBackup(string storage,string documents,
            string relative,string owner,string sha256)
        {
            var state=Read(storage,documents);
            return state.entries.Concat(state.unavailable).Any(e=>
                String.Equals(e.relative,relative,Ignore) &&
                String.Equals(e.owner,owner,StringComparison.Ordinal) &&
                String.Equals(e.sha256,sha256,Ignore) &&
                !BankFileExists(StashPath(storage,e.storageRelative)));
        }
        public static bool ContainsVerified(Dictionary<string,StashedBank> records,
            string relative,string owner,string sha)
        {
            StashedBank entry;
            return records!=null && records.TryGetValue(relative,out entry) &&
                String.Equals(entry.owner,owner,StringComparison.Ordinal) &&
                (String.IsNullOrEmpty(sha)||String.Equals(entry.sha256,sha,Ignore));
        }
        public static bool IsStashed(string storage,string documents,string relative,string owner,string sha)
        {
            return ContainsVerified(VerifiedEntries(storage,documents),relative,owner,sha);
        }
        static string OwnerOf(UnlinkedBankEntry bank,string from,string to,
            bool strictTwoAndTwo)
        {
            if(CampaignBankNames.PossibleBlizzardOriginal(bank.relative))return null;
            string known=CampaignBankNames.KnownOwner(bank.relative);
            if(known!=null && !String.IsNullOrWhiteSpace(bank.campaignId) &&
                !String.Equals(known,bank.campaignId,StringComparison.Ordinal))
                throw new IOException("확인된 뱅크 파일 이름과 수동 소유권 연결이 서로 다릅니다. "+
                    "자동 이동하지 않습니다: "+Path.GetFileName(bank.relative));
            if(known!=null)
            {
                // A distinctive filename is a candidate, not an owner
                // registration. Do not evacuate an old user Bank, even when
                // the name happens to match the outgoing CCM. Ordinary CCM
                // files with distinct names can safely remain in Accounts.
                // II&II's explicitly selected bulk-cleanup mode is separate.
                if(String.IsNullOrWhiteSpace(bank.campaignId) &&
                    !strictTwoAndTwo &&
                    !(String.Equals(from,"two-and-two",StringComparison.Ordinal) &&
                      String.Equals(known,"two-and-two",StringComparison.Ordinal) &&
                      CampaignBankNames.IsRootBank(bank.relative)))
                    return null;
                return known;
            }
            // A manually confirmed owner link is stronger than a filename.
            return String.IsNullOrWhiteSpace(bank.campaignId)?null:bank.campaignId;
        }
        public static BankSwitchPreview Preview(string storage,string documents,string gameRoot,
            string from,string to,bool freshTwoAndTwo,bool approvedConflicts=false,
            Action<string> readOnlyProgress=null)
        {
            if(readOnlyProgress!=null)readOnlyProgress("validate-roots");
            ValidateRoots(storage,documents,gameRoot);
            bool strictTwoAndTwo=String.Equals(to,"two-and-two",StringComparison.Ordinal);
            if(HasPending(storage))
                throw new InvalidOperationException("미완료 뱅크 보관 트랜잭션이 있습니다. 먼저 복구 상태를 확인하세요.");
            if(readOnlyProgress!=null)readOnlyProgress("verify-stash-start");
            MoveJournalWriter.JournalProof stateProof,custodyProof;
            var current=Read(storage,documents,out stateProof);
            CcmBankCustody.CaptureLedger(storage,documents,out custodyProof);
            var ownerProof=RecordProof(OwnerFile(storage));
            if(readOnlyProgress!=null)readOnlyProgress("verify-stash-done");
            var after=new BankStashState {version=1,documentsRoot=current.documentsRoot,
                entries=current.entries.Select(e=>new StashedBank {
                    relative=e.relative,owner=e.owner,storageRelative=e.storageRelative,
                    sha256=e.sha256,bytes=e.bytes }).ToList(),
                unavailable=current.unavailable.Select(e=>new StashedBank {
                    relative=e.relative,owner=e.owner,storageRelative=e.storageRelative,
                    sha256=e.sha256,bytes=e.bytes }).ToList()};
            int missing=after.unavailable.Count;
            var missingExamples=after.unavailable.Select(e=>
                Path.GetFileName(e.relative)).ToList();
            foreach(var archived in after.entries.ToArray())
            {
                string saved=StashPath(storage,archived.storageRelative);
                if(BankFileExists(saved))continue;
                missing++;
                missingExamples.Add(Path.GetFileName(archived.relative));
                after.entries.Remove(archived);
                after.unavailable.Add(archived);
            }
            if(readOnlyProgress!=null)readOnlyProgress("scan-live-start");
            var banks=UnlinkedBanks.Scan(storage,documents);
            if(readOnlyProgress!=null)readOnlyProgress("scan-live-done:"+banks.Count);
            var actions=new List<BankMoveStep>();
            var identicalRestores=new Dictionary<string,Tuple<string,long>>(StringComparer.OrdinalIgnoreCase);
            var conflictingRestores=new Dictionary<string,BankRestoreConflict>(
                StringComparer.OrdinalIgnoreCase);
            int unknown=0,blizzard=0;
            int inspectedBanks=0;
            foreach(var bank in banks)
            {
                inspectedBanks++;
                if(readOnlyProgress!=null && inspectedBanks%32==1)
                    readOnlyProgress("inspect-live:"+inspectedBanks);
                var duplicate=after.entries.FirstOrDefault(e=>
                    String.Equals(e.relative,bank.relative,Ignore));
                if(duplicate!=null)
                {
                    // Compare before deciding whether the owner needs its
                    // archived copy restored. Even a non-restoring owner can
                    // have a second, byte-identical Bank in the live slot.
                    bool restoringDuplicate=MustRestoreOwner(
                        duplicate.owner,from,to,freshTwoAndTwo);
                    string saved=StashPath(storage,duplicate.storageRelative);
                    Verify(saved,duplicate.bytes,duplicate.sha256);
                    string liveHash=Data.Hash(bank.path);
                    Verify(bank.path,bank.bytes,liveHash);
                    bool rawEqual=String.Equals(liveHash,duplicate.sha256,Ignore);
                    bool equal=rawEqual||LogicalEquivalent(bank.path,saved);
                    if(restoringDuplicate)
                    {
                        if(equal)
                        {
                            identicalRestores.Add(bank.relative,
                                Tuple.Create(liveHash,bank.bytes));
                            continue;
                        }
                        conflictingRestores.Add(bank.relative,new BankRestoreConflict {
                            relative=bank.relative,owner=duplicate.owner,
                            activeSha256=liveHash,storedSha256=duplicate.sha256,
                            activeBytes=bank.bytes,storedBytes=duplicate.bytes
                        });
                        continue;
                    }
                    if(!equal)
                        conflictingRestores.Add(bank.relative,new BankRestoreConflict {
                            relative=bank.relative,owner=duplicate.owner,
                            activeSha256=liveHash,storedSha256=duplicate.sha256,
                            activeBytes=bank.bytes,storedBytes=duplicate.bytes
                        });
                    // For a non-restoring owner, keep its archived original
                    // unchanged. The active duplicate is retired only after
                    // full backup plus two independently verified archives,
                    // and can be restored byte-for-byte by journal rollback.
                    actions.Add(new BankMoveStep {
                        relative=bank.relative,owner=duplicate.owner,
                        restoring=false,retireLiveDuplicate=true,
                        differentDuplicate=!equal,
                        from=bank.path,to=saved,sha256=liveHash,bytes=bank.bytes,
                        activeSha256=liveHash,activeBytes=bank.bytes,
                        storedSha256=duplicate.sha256,storedBytes=duplicate.bytes
                    });
                    continue;
                }
                bool keepNative=strictTwoAndTwo ?
                    CampaignBankNames.IsOriginalCampaignForTwoAndTwo(bank.relative) :
                    CampaignBankNames.PossibleBlizzardOriginal(bank.relative);
                if(keepNative) { blizzard++;continue; }
                string owner=strictTwoAndTwo && CampaignBankNames.IsCoopBank(bank.relative) ?
                    CampaignBankNames.CoopStashedForTwoAndTwo :
                    OwnerOf(bank,from,to,strictTwoAndTwo);
                if(owner==null)
                {
                    unknown++;
                    if(!strictTwoAndTwo)continue;
                    owner=CampaignBankNames.OtherStashedForTwoAndTwo;
                }
                // Deactivating to vanilla SC2 must restore other Banks
                // rather than immediately re-stash them. Only the active
                // II&II save is moved out; everything else returns to its
                // original account/profile location.
                if(to==null && owner!="two-and-two")continue;
                bool keep=String.Equals(owner,to,StringComparison.Ordinal) &&
                    !(freshTwoAndTwo && owner=="two-and-two");
                if(keep)continue;
                string place="items\\move-"+Guid.NewGuid().ToString("N")+"\\"+Path.GetFileName(bank.path);
                string hash=Data.Hash(bank.path);
                actions.Add(new BankMoveStep {
                    relative=bank.relative,owner=owner,restoring=false,
                    from=bank.path,to=StashPath(storage,place),
                    sha256=hash,bytes=bank.bytes
                });
                after.entries.Add(new StashedBank { relative=bank.relative,owner=owner,
                    storageRelative=place,sha256=hash,bytes=bank.bytes });
            }
            if(readOnlyProgress!=null)readOnlyProgress("live-inspection-done");
            if(conflictingRestores.Count>0 && !approvedConflicts)
                throw new BankRestoreConflictException(
                    conflictingRestores.Values.OrderBy(x=>x.relative,
                        StringComparer.OrdinalIgnoreCase).ToList());
            foreach(var bank in after.entries.ToArray())
            {
                bool restore=MustRestoreOwner(bank.owner,from,to,freshTwoAndTwo);
                if (!restore)continue;
                Tuple<string,long> same;
                BankRestoreConflict conflict;
                bool isSame=identicalRestores.TryGetValue(bank.relative,out same);
                bool isConflict=conflictingRestores.TryGetValue(bank.relative,out conflict);
                actions.Add(new BankMoveStep {
                    relative=bank.relative,owner=bank.owner,restoring=true,
                    identicalAlreadyPresent=isSame,replaceExisting=isConflict,
                    activeSha256=isSame?same.Item1:
                        isConflict?conflict.activeSha256:null,
                    activeBytes=isSame?same.Item2:
                        isConflict?conflict.activeBytes:0,
                    from=StashPath(storage,bank.storageRelative),
                    to=ActivePath(documents,bank.relative),
                    bytes=bank.bytes,sha256=bank.sha256
                });
                after.entries.RemoveAll(e=>String.Equals(e.relative,bank.relative,Ignore));
            }
            if (actions.Select(a=>a.relative).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=actions.Count)
                throw new IOException("같은 뱅크를 두 번 이동·복원할 수 없습니다.");
            if(readOnlyProgress!=null)readOnlyProgress("verify-actions-start:"+actions.Count);
            int checkedActions=0;
            foreach(var action in actions)
            {
                checkedActions++;
                if(readOnlyProgress!=null && checkedActions%32==1)
                    readOnlyProgress("verify-action:"+checkedActions);
                Verify(action.from,action.bytes,action.sha256);
                if(action.retireLiveDuplicate)
                {
                    if(action.differentDuplicate&&!approvedConflicts)
                        throw new IOException("실제 진행이 다른 Bank의 덮어쓰기 동의가 필요합니다.");
                    Verify(action.to,action.storedBytes,action.storedSha256);
                    continue;
                }
                if(action.identicalAlreadyPresent)
                {
                    if(!action.restoring || !BankFileExists(action.to) ||
                        new FileInfo(Data.IoPath(action.to)).Length!=LiveBytes(action))
                        throw new IOException("동일 Bank 활성본 확인 실패.");
                    Verify(action.to,LiveBytes(action),action.activeSha256);
                    continue;
                }
                if(action.replaceExisting)
                {
                    if(!approvedConflicts || !action.restoring ||
                        !BankFileExists(action.to))
                        throw new IOException("충돌한 Bank를 복원할 승인/원본이 없습니다.");
                    Verify(action.to,LiveBytes(action),action.activeSha256);
                    continue;
                }
                if(Data.CheckedAttributes(action.to).HasValue)
                    throw new IOException("보관·복원 대상에 같은 이름이 있습니다. 자동 덮어쓰기 금지: "+
                        Path.GetFileName(action.relative));
            }
            if(readOnlyProgress!=null)readOnlyProgress("preview-complete");
            return new BankSwitchPreview {
                fromCampaign=from,toCampaign=to,freshTwoAndTwo=freshTwoAndTwo,
                moveCount=actions.Count(a=>!a.restoring),restoreCount=actions.Count(a=>a.restoring),
                unknownCount=unknown,blizzardProtectedCount=blizzard,totalCount=banks.Count,
                remainingAfter=banks.Count-actions.Count(a=>!a.restoring)+
                    actions.Count(a=>a.restoring&&!a.identicalAlreadyPresent&&!a.replaceExisting),
                examples=actions.Where(a=>!a.retireLiveDuplicate).Select(a=>(a.identicalAlreadyPresent?"동일 진행 확인 ":
                    a.replaceExisting?"동의 후 양쪽 보존·복원 ":
                    a.restoring?"복원 ":"보관 ")+Path.GetFileName(a.relative))
                    .Take(12).ToArray(),unavailableCount=missing,
                unavailableExamples=missingExamples.Take(8).ToArray(),
                approvedConflicts=approvedConflicts,
                conflicts=conflictingRestores.Values.ToList(),
                actions=actions,before=current,after=after,stateProof=stateProof,
                custodyProof=custodyProof,ownerProof=ownerProof
            };
        }
        static List<string> FullBanksBackups(string storage,string documents,string gameRoot)
        {
            ValidateRoots(storage,documents,gameRoot);
            string accounts=Accounts(documents), folder=Path.Combine(Root(storage),"full-backups");
            Directory.CreateDirectory(Data.IoPath(folder));
            var groups=new List<Tuple<string,List<string>>>();
            if(BankDirectoryExists(accounts))
                foreach(string account in BankDirectories(accounts))
                {
                    NoLinks(account);
                    foreach(string profile in BankDirectories(account))
                    {
                        NoLinks(profile);
                        string banks=Path.Combine(profile,"Banks");
                        if(!BankDirectoryExists(banks))continue;
                        NoLinks(banks);
                        var files=new List<string>();
                        Action<string> walk=null;
                        walk=dir=>{
                            NoLinks(dir);
                            foreach(string path in Data.Entries(dir))
                            {
                                NoLinks(path);
                                if(BankDirectoryExists(path))walk(path);
                                else if(BankFileExists(path))files.Add(path);
                                else throw new IOException("지원하지 않는 뱅크 항목입니다.");
                            }
                        };
                        walk(banks);groups.Add(Tuple.Create(banks,files));
                    }
                }
            int count=groups.Sum(g=>g.Item2.Count);
            if(count>50000)throw new IOException("뱅크 폴더 전체 백업 대상이 5만 개를 초과합니다.");
            long total=0;
            var expected=new Dictionary<string,BankSnapshotFile>(StringComparer.OrdinalIgnoreCase);
            foreach(var group in groups)
                foreach(string path in group.Item2)
                {
                    long length=new FileInfo(Data.IoPath(path)).Length;
                    total=checked(total+length);
                    if(total>8L*1024*1024*1024)
                        throw new IOException("뱅크 원본 전체가 8GB를 초과합니다. 이동 전에 별도 검토해야 합니다.");
                    string relative=path.Substring(accounts.Length+1);
                    expected.Add(relative,new BankSnapshotFile {
                        relative=relative,bytes=length,sha256=Data.Hash(path)
                    });
                }
            long free=new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace;
            if(free < total+Math.Max(64L*1024*1024,total/10))
                throw new IOException("뱅크 전체 백업 용량이 부족합니다. 원본 이동은 시작하지 않았습니다.");
            var completed=new List<string>();
            try
            {
                int index=0;
                foreach(var group in groups)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string name="Banks-"+(++index).ToString("D3")+"-"+
                        DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+
                        Guid.NewGuid().ToString("N")+".zip";
                    string zip=Path.Combine(folder,name);
                    // Incomplete archives must never look like a successful
                    // backup. Retain their evidence under a non-ZIP suffix.
                    string partial=zip+".partial";
                    using(var parents=new VerifiedRecycle.ParentPins(zip))
                    using(var file=BulkCleanup.CreateDownloadStaging(partial))
                    {
                        using(var archive=new ZipArchive(file,ZipArchiveMode.Create,true))
                        {
                        foreach(string path in group.Item2)
                        {
                            string relative=path.Substring(accounts.Length+1).Replace('\\','/');
                            // The shared Documents\StarCraft II\Accounts tree
                            // can be written by another installation at any
                            // time. Recheck immediately before each live Bank
                            // is copied into this backup archive.
                            ExternalCampaigns.RequireAllBankGameProcessesClosed();
                            using(var sourceParents=new VerifiedRecycle.ParentPins(path))
                            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                                var entry=archive.CreateEntry(relative,CompressionLevel.Optimal);
                                var timestamp=File.GetLastWriteTime(Data.IoPath(path));
                                if(timestamp.Year>=1980&&timestamp.Year<=2107)
                                    entry.LastWriteTime=new DateTimeOffset(timestamp);
                                using(var target=entry.Open())input.CopyTo(target);
                                sourceParents.Verify();
                            }
                        }
                        }
                        file.Flush(true);
                    // Read back the SAME exclusive file object before rename.
                        file.Position=0;
                        BulkCleanup.FileIdentity(file);
                        using(var archive=new ZipArchive(file,ZipArchiveMode.Read,true))
                        {
                        if(archive.Entries.Count!=group.Item2.Count)
                            throw new IOException("완전 백업 ZIP 내부 항목 수가 일치하지 않습니다.");
                        foreach(string path in group.Item2)
                        {
                            string relative=path.Substring(accounts.Length+1);
                            var original=expected[relative];
                            var entry=archive.GetEntry(relative.Replace('\\','/'));
                            if(entry==null||entry.Length!=original.bytes)
                                throw new IOException("완전 백업 ZIP 내부 파일 누락.");
                            using(var stream=entry.Open())
                            using(var sha=SHA256.Create())
                            {
                                string digest=BitConverter.ToString(sha.ComputeHash(stream))
                                    .Replace("-","").ToLowerInvariant();
                                if(!String.Equals(digest,original.sha256,Ignore))
                                    throw new IOException("뱅크 ZIP 백업 SHA 검증 실패.");
                            }
                            Verify(path,original.bytes,original.sha256);
                        }
                        }
                        // Publish the same verified file object, not another
                        // file reopened by name after the verification.
                        NoLinks(zip);
                        parents.Verify();
                        ExternalCampaigns.RequireAllBankGameProcessesClosed();
                        BulkCleanup.RenameVerifiedHandle(file,zip);
                    }
                    completed.Add(zip);
                }
                return completed;
            }
            catch
            {
                // A finished verified archive is recovery evidence. Preserve it.
                throw;
            }
        }
        public static List<string> BackupAll(string storage,string documents,string gameRoot)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            return FullBanksBackups(storage,documents,gameRoot);
        }
        static void CopyThenMove(BankMoveStep step)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            Verify(step.from,step.bytes,step.sha256);
            if(step.retireLiveDuplicate)
            {
                Verify(step.to,step.storedBytes,step.storedSha256);
                VerifyCollisionArchives(step);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                Storage.RemoveVerifiedRelocationSource(step.from,step.activeArchive,step.sha256,
                    ExternalCampaigns.RequireAllBankGameProcessesClosed);
                Verify(step.to,step.storedBytes,step.storedSha256);
                return;
            }
            if(step.identicalAlreadyPresent)
            {
                if(!step.restoring)throw new IOException("동일 Bank 처리는 복원만 허용합니다.");
                Verify(step.to,LiveBytes(step),step.activeSha256);
                // No file mutation: both original bytes remain in place.
                return;
            }
            if(step.replaceExisting)
            {
                if(!step.restoring)
                    throw new IOException("승인된 충돌 Bank는 복원만 허용합니다.");
                VerifyCollisionArchives(step);
                Verify(step.to,LiveBytes(step),step.activeSha256);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                Storage.RemoveVerifiedRelocationSource(step.to,step.activeArchive,step.activeSha256,
                    ExternalCampaigns.RequireAllBankGameProcessesClosed);
            }
            if(Data.CheckedAttributes(step.to).HasValue)throw new IOException("뱅크 대상에 같은 이름이 존재합니다. 덮어쓰기 금지.");
            CopyVerifiedBank(step.from,step.to,step.bytes,step.sha256);
            Verify(step.to,step.bytes,step.sha256);
            Verify(step.from,step.bytes,step.sha256);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            Storage.RemoveVerifiedRelocationSource(step.from,step.to,step.sha256,
                ExternalCampaigns.RequireAllBankGameProcessesClosed);
            Verify(step.to,step.bytes,step.sha256);
        }
        static void Reverse(BankMoveStep step)
        {
            // Rollback may be invoked after a failed deployment or crash.
            // Recheck at the mutation boundary instead of relying only on the
            // caller's initial gate: another SC2 install may start meanwhile.
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(step.retireLiveDuplicate)
            {
                Verify(step.to,step.storedBytes,step.storedSha256);
                if(BankFileExists(step.from))Verify(step.from,step.bytes,step.sha256);
                else
                {
                    VerifyCollisionArchives(step);
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    CopyVerifiedBank(step.activeArchive,step.from,step.bytes,step.sha256);
                    Verify(step.from,step.bytes,step.sha256);
                }
                return;
            }
            if(step.replaceExisting)
            {
                bool saved=BankFileExists(step.from),live=BankFileExists(step.to);
                if(saved)Verify(step.from,step.bytes,step.sha256);
                if(live)
                {
                    string liveSha=Data.Hash(step.to);
                    if(String.Equals(liveSha,step.activeSha256,Ignore))
                    {
                        Verify(step.to,LiveBytes(step),step.activeSha256);
                        if(!saved)
                        {
                            VerifyCollisionArchives(step);
                            ExternalCampaigns.RequireAllBankGameProcessesClosed();
                            CopyVerifiedBank(step.storedArchive,step.from,step.bytes,step.sha256);
                            Verify(step.from,step.bytes,step.sha256);
                        }
                        return; // Nothing was replaced, or already recovered.
                    }
                    Verify(step.to,step.bytes,step.sha256);
                }
                VerifyCollisionArchives(step);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!saved)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    CopyVerifiedBank(step.storedArchive,step.from,step.bytes,step.sha256);
                    Verify(step.from,step.bytes,step.sha256);
                }
                if(live)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    Storage.RemoveVerifiedRelocationSource(step.to,step.from,step.sha256,
                        ExternalCampaigns.RequireAllBankGameProcessesClosed);
                }
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                CopyVerifiedBank(step.activeArchive,step.to,LiveBytes(step),step.activeSha256);
                Verify(step.to,LiveBytes(step),step.activeSha256);
                return;
            }
            if(step.identicalAlreadyPresent)
            {
                Verify(step.from,step.bytes,step.sha256);
                Verify(step.to,LiveBytes(step),step.activeSha256);
                return; // This journal did not create or remove either file.
            }
            bool original=BankFileExists(step.from),destination=BankFileExists(step.to);
            if(original) Verify(step.from,step.bytes,step.sha256);
            if(destination) Verify(step.to,step.bytes,step.sha256);
            if(!original&&!destination)
                throw new IOException("복구할 뱅크 양쪽이 모두 없습니다. 보관 ZIP을 확인하세요.");
            if(!original)
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                CopyVerifiedBank(step.to,step.from,step.bytes,step.sha256);
                Verify(step.from,step.bytes,step.sha256);
            }
            if(destination)
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                Verify(step.from,step.bytes,step.sha256);
                // Remove only the duplicate created by THIS journal.
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                Storage.RemoveVerifiedRelocationSource(step.to,step.from,step.sha256,
                    ExternalCampaigns.RequireAllBankGameProcessesClosed);
            }
        }
        static BankSwitchPreview RequireApprovedBankPlan(string storage,string documents,string gameRoot,
            BankSwitchPreview preview)
        {
            // Re-scan before moving; the GUI preview is never authority.
            Library.RequireOptionalStateProof(StateFile(storage),preview.stateProof);
            Library.RequireOptionalStateProof(CustodyFile(storage),preview.custodyProof);
            Library.RequireOptionalStateProof(OwnerFile(storage),preview.ownerProof);
            var updated=Preview(storage,documents,gameRoot,preview.fromCampaign,
                preview.toCampaign,preview.freshTwoAndTwo,preview.approvedConflicts);
            Library.RequireOptionalStateProof(StateFile(storage),preview.stateProof);
            Library.RequireOptionalStateProof(CustodyFile(storage),preview.custodyProof);
            Library.RequireOptionalStateProof(OwnerFile(storage),preview.ownerProof);
            if(!Data.SameState(updated.before,preview.before)||
                updated.actions.Count!=preview.actions.Count ||
                updated.actions.Where((a,i)=>a.relative!=preview.actions[i].relative ||
                    !String.Equals(a.owner,preview.actions[i].owner,StringComparison.Ordinal) ||
                    !String.Equals(a.from,preview.actions[i].from,Ignore) ||
                    ((a.restoring||a.retireLiveDuplicate) &&
                        !String.Equals(a.to,preview.actions[i].to,Ignore)) ||
                    a.bytes!=preview.actions[i].bytes ||
                    a.restoring!=preview.actions[i].restoring ||
                    a.identicalAlreadyPresent!=preview.actions[i].identicalAlreadyPresent ||
                    a.replaceExisting!=preview.actions[i].replaceExisting ||
                    a.retireLiveDuplicate!=preview.actions[i].retireLiveDuplicate ||
                    a.differentDuplicate!=preview.actions[i].differentDuplicate ||
                    a.storedBytes!=preview.actions[i].storedBytes ||
                    !String.Equals(a.storedSha256,preview.actions[i].storedSha256,Ignore) ||
                    a.activeBytes!=preview.actions[i].activeBytes ||
                    !String.Equals(a.activeSha256,preview.actions[i].activeSha256,Ignore) ||
                    !String.Equals(a.sha256,preview.actions[i].sha256,Ignore)).Any())
                throw new IOException("확인 화면 이후 뱅크 목록이 바뀌었습니다. 이동 목록을 다시 검토해 주세요.");
            return updated;
        }
        public static BankSwitchJournal Begin(string storage,string documents,string gameRoot,
            BankSwitchPreview preview
            ,bool createFullBackups=true,Action<BankSwitchJournal> beforePublish=null)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            ValidateRoots(storage,documents,gameRoot);
            if(preview==null||!preview.HasChanges)return null;
            if(HasPending(storage))throw new InvalidOperationException("기존 뱅크 보관 트랜잭션이 미완료 상태입니다.");
            var updated=RequireApprovedBankPlan(storage,documents,gameRoot,preview);
            // Raw/original CCM mode keeps registered Banks in their real
            // Accounts\\...\\Banks folders. Its journal still has verified
            // source/destination bytes and collision archives, but deliberately
            // does not create a routine full-account ZIP backup.
            var archives=createFullBackups ? FullBanksBackups(storage,documents,gameRoot) :
                new List<string>();
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            // A full backup may take time; approval must still match at handoff.
            if(createFullBackups)updated=RequireApprovedBankPlan(storage,documents,gameRoot,preview);
            var exit=new List<CcmBankCustodyItem>();
            // Only a campaign being stashed on an ordinary A -> B transition
            // has a "leaving" custody record. A -> base (toCampaign == null)
            // restores Banks in place and must not mark them as stashed exits.
            if(preview.toCampaign!=null && !String.IsNullOrWhiteSpace(preview.fromCampaign) &&
                !String.Equals(preview.fromCampaign,preview.toCampaign,StringComparison.Ordinal))
            {
                var leaving=CcmBankScope.Linked(storage,documents,
                    new[]{preview.fromCampaign});
                exit=leaving.Where(e=>String.Equals(e.campaignId,
                    preview.fromCampaign,StringComparison.Ordinal)).Select(e=> {
                    // The confirmed duplicate-retirement plan retains the
                    // verified stash version; both byte versions are archived.
                    // Record custody against the retained entry, not the live
                    // version that is about to be retired into collision history.
                    var retirement=updated.actions.SingleOrDefault(a=>
                        a.retireLiveDuplicate && !a.restoring &&
                        String.Equals(a.relative,e.relative,Ignore) &&
                        String.Equals(a.owner,e.campaignId,StringComparison.Ordinal));
                    string retainedPath=e.path;
                    long retainedBytes=e.bytes;
                    if(retirement!=null)
                    {
                        Verify(e.path,retirement.bytes,retirement.sha256);
                        Verify(retirement.to,retirement.storedBytes,retirement.storedSha256);
                        retainedPath=retirement.to;
                        retainedBytes=retirement.storedBytes;
                    }
                    string retainedSha=retirement!=null?retirement.storedSha256:Data.Hash(retainedPath);
                    string retainedLogical=BankLogicalDigest.TryCompute(retainedPath);
                    Verify(retainedPath,retainedBytes,retainedSha);
                    return new CcmBankCustodyItem {
                        campaignId=e.campaignId,relative=e.relative,bytes=retainedBytes,
                        sha256=retainedSha,logicalSha256=retainedLogical,
                        checkedUtc=DateTime.UtcNow.ToString("o")
                    };
                }).ToList();
            }
            MoveJournalWriter.JournalProof custodyProof;
            var custodyBefore=CcmBankCustody.CaptureLedger(storage,documents,out custodyProof);
            Library.RequireOptionalStateProof(CustodyFile(storage),updated.custodyProof);
            var journal=new BankSwitchJournal {
                id=Guid.NewGuid().ToString("N"),
                startedUtc=DateTime.UtcNow.ToString("o"),
                fromCampaign=preview.fromCampaign,toCampaign=preview.toCampaign,
                before=updated.before,after=updated.after,
                actions=updated.actions,fullBackupZips=archives,
                fullBackupHashes=archives.Select(Data.Hash).ToList(),
                fullBackupSkipped=!createFullBackups,
                leaving=exit,
                custodyPreviouslyExisted=custodyProof!=null,
                custodyBefore=custodyBefore,proofSchema=2,
                stateBeforeProof=BankRecordProof.From(updated.stateProof),
                custodyBeforeProof=BankRecordProof.From(updated.custodyProof),
                ownerBeforeProof=BankRecordProof.From(updated.ownerProof)
            };
            for(int i=0;i<journal.actions.Count;i++)
            {
                var step=journal.actions[i];
                if(!step.replaceExisting&&!step.retireLiveDuplicate)continue;
                string archive=Path.Combine(Root(storage),"collision-history",journal.id);
                step.activeArchive=Path.Combine(archive,i.ToString("D4")+"-live.SC2Bank");
                step.storedArchive=Path.Combine(archive,i.ToString("D4")+"-backup.SC2Bank");
            }
            // Every destination is freshly assigned; there is no overwrite.
            ValidateJournal(storage,documents,journal);
            if(beforePublish!=null)beforePublish(journal);
            RequireOriginal(StateFile(storage),journal.stateBeforeProof);
            RequireOriginal(CustodyFile(storage),journal.custodyBeforeProof);
            RequireOriginal(OwnerFile(storage),journal.ownerBeforeProof);
            WriteSwitchJournal(storage,journal);
            try
            {
                // No Bank is vacated until both byte-exact copies of EVERY
                // approved conflict exist and SHA-verify. A crash retains the
                // transaction journal for reversal on the next recovery.
                foreach(var step in journal.actions.Where(a=>a.replaceExisting||a.retireLiveDuplicate))
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    if(step.retireLiveDuplicate)
                    {
                        Verify(step.from,step.bytes,step.sha256);
                        Verify(step.to,step.storedBytes,step.storedSha256);
                    }
                    else Verify(step.to,LiveBytes(step),step.activeSha256);
                    Verify(step.from,step.bytes,step.sha256);
                    CopyVerifiedBank(step.retireLiveDuplicate?step.from:step.to,step.activeArchive,
                        step.retireLiveDuplicate?step.bytes:LiveBytes(step),
                        step.retireLiveDuplicate?step.sha256:step.activeSha256);
                    CopyVerifiedBank(step.retireLiveDuplicate?step.to:step.from,step.storedArchive,
                        step.retireLiveDuplicate?step.storedBytes:step.bytes,
                        step.retireLiveDuplicate?step.storedSha256:step.sha256);
                    VerifyCollisionArchives(step);
                }
                for(int i=0;i<journal.actions.Count;i++)
                {
                    RequireSwitchJournal(storage,journal);
                    RequireOriginal(StateFile(storage),journal.stateBeforeProof);
                    RequireOriginal(CustodyFile(storage),journal.custodyBeforeProof);
                    RequireOriginal(OwnerFile(storage),journal.ownerBeforeProof);
                    CopyThenMove(journal.actions[i]);
                    journal.actions[i].finished=true;
                    WriteSwitchJournal(storage,journal);
                }
                return journal;
            }
            catch
            {
                RequireSwitchJournal(storage,journal);
                Rollback(storage,documents);
                throw;
            }
        }
        public static void Commit(string storage,string documents,BankSwitchJournal expected
            ,bool retainForDeployment=false)
        {
            if(expected==null)return;
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var active=Pending(storage,documents);
            RequireSwitchJournal(storage,active);
            if(expected.currentProof!=null)MoveJournalWriter.RequireProof(active.currentProof,expected.currentProof);
            if(active.id!=expected.id || active.rollingBack || active.actions.Any(a=>!a.finished))
                throw new InvalidOperationException("뱅크 이동 상태를 확정할 수 없습니다.");
            if(!IsFullyPrepared(storage,documents,active.fromCampaign,active.toCampaign))
                throw new IOException("뱅크 이동 및 사전 백업/복구 기록의 무결성을 재확인할 수 없습니다.");
            foreach(var bank in active.after.entries)
                Verify(StashPath(storage,bank.storageRelative),bank.bytes,bank.sha256);
            RequireOriginal(OwnerFile(storage),active.ownerBeforeProof);
            var stateProof=KnownRecord(StateFile(storage),active.stateBeforeProof,active.stateAfterProof,null);
            var custodyProof=KnownRecord(CustodyFile(storage),active.custodyBeforeProof,active.custodyAfterProof,null);
            if(active.leaving!=null && active.leaving.Count>0)
            {
                if(!IsPublished(active.custodyAfterProof,custodyProof))
                {
                    var next=CcmBankCustody.PrepareStashedExit(storage,documents,active.leaving,custodyProof);
                    PublishSwitchRecord(storage,active,CustodyFile(storage),next,custodyProof,
                        proof=>{active.custodyPublishStarted=true;active.custodyAfterProof=proof;});
                }
            }
            if(!IsPublished(active.stateAfterProof,stateProof))
                PublishSwitchRecord(storage,active,StateFile(storage),active.after,stateProof,
                    proof=>active.stateAfterProof=proof);
            if(!IsPublished(active.stateAfterProof,RecordProof(StateFile(storage)))||
                (active.custodyPublishStarted&&!IsPublished(active.custodyAfterProof,RecordProof(CustodyFile(storage)))))
                throw new IOException("Bank commit proof changed.");
            expected.currentProof=active.currentProof;
            // Managed UI transitions commit Banks before moving game files.
            // Keep the reverse journal until the game deployment succeeds.
            if(!retainForDeployment)
            {
                RecordCollisionHistory(storage,active);
                RecordEquivalentHistory(storage,active);
                DeleteSwitchJournal(storage,active);
            }
        }
        public static void CompleteDeployment(string storage,string documents,
            BankSwitchJournal expected,string activeCampaign)
        {
            if(expected==null)return;
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string path=JournalFile(storage);
            var journal=Pending(storage,documents);
            RequireSwitchJournal(storage,journal);
            if(expected.currentProof!=null)MoveJournalWriter.RequireProof(journal.currentProof,expected.currentProof);
            if(journal==null||journal.id!=expected.id ||
                journal.rollingBack ||
                !String.Equals(journal.toCampaign,activeCampaign,StringComparison.Ordinal))
                throw new IOException("게임 적용 결과와 뱅크 확정 대상이 다릅니다.");
            // The restored live path (including retained equivalents) and
            // every approved backup must still match before discarding the
            // only rollback journal. Checking stash rows alone is insufficient.
            if(!IsFullyPrepared(storage,documents,journal.fromCampaign,journal.toCampaign))
                throw new IOException("뱅크 복원·이동 파일 또는 사전 백업이 변경되어 복구 기록을 유지합니다.");
            // Confirm a prior retained commit rather than silently publishing
            // an uncommitted or partially copied Bank switch.
            MoveJournalWriter.JournalProof stateProof;
            var state=Library.ReadBoundJson<BankStashState>(StateFile(storage),64L*1024*1024,out stateProof);
            if(!IsPublished(journal.stateAfterProof,stateProof)||
                (journal.custodyPublishStarted&&!IsPublished(journal.custodyAfterProof,RecordProof(CustodyFile(storage)))))
                throw new IOException("Bank deployment ledger physical identity changed.");
            JournalState(storage,documents,state);
            if(!Data.SameState(state,journal.after))
                throw new IOException("게임과 뱅크 원장 확정 상태가 다릅니다.");
            foreach(var bank in state.entries)
                Verify(StashPath(storage,bank.storageRelative),bank.bytes,bank.sha256);
            RecordCollisionHistory(storage,journal);
            RecordEquivalentHistory(storage,journal);
            DeleteSwitchJournal(storage,journal);
        }
        public static void Rollback(string storage,string documents)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string file=JournalFile(storage);
            if(!File.Exists(file))return;
            var journal=Pending(storage,documents);
            RequireSwitchJournal(storage,journal);
            if(!String.Equals(journal.before.documentsRoot,Full(documents),Ignore))
                throw new InvalidDataException("뱅크 보관 원래 Windows 프로필과 다릅니다.");
            RequireOriginal(OwnerFile(storage),journal.ownerBeforeProof);
            var stateProof=KnownRecord(StateFile(storage),journal.stateBeforeProof,journal.stateAfterProof,journal.stateRollbackProof);
            var custodyProof=KnownRecord(CustodyFile(storage),journal.custodyBeforeProof,journal.custodyAfterProof,journal.custodyRollbackProof);
            ValidateRollbackFiles(journal,storage);
            if(!journal.rollingBack){journal.rollingBack=true;WriteSwitchJournal(storage,journal);}
            foreach(var action in Enumerable.Reverse(journal.actions))
            {
                RequireSwitchJournal(storage,journal);
                Library.RequireOptionalStateProof(StateFile(storage),stateProof);
                Library.RequireOptionalStateProof(CustodyFile(storage),custodyProof);
                Reverse(action);
            }
            foreach(var bank in journal.before.entries)
            {
                string stashFile=StashPath(storage,bank.storageRelative);
                if(BankFileExists(stashFile))Verify(stashFile,bank.bytes,bank.sha256);
            }
            if(!IsPublished(journal.stateRollbackProof,stateProof))
                PublishSwitchRecord(storage,journal,StateFile(storage),journal.before,stateProof,
                    proof=>journal.stateRollbackProof=proof);
            if(journal.custodyPublishStarted)
            {
                RequireSwitchJournal(storage,journal);
                if(journal.custodyPreviouslyExisted)
                {
                    if(!IsPublished(journal.custodyRollbackProof,custodyProof))
                        PublishSwitchRecord(storage,journal,CustodyFile(storage),journal.custodyBefore,custodyProof,
                            proof=>journal.custodyRollbackProof=proof);
                }
                else if(custodyProof!=null)
                    Storage.DeleteExactInstallFile(CustodyFile(storage),custodyProof.sha,custodyProof.identity);
            }
            DeleteSwitchJournal(storage,journal);
        }
        // A retained cross-transition journal can outlive the inner Bank
        // journal. Check its pinned paths and actual placement, not merely
        // the existence/absence of the latter.
        internal static void VerifyCrossHandoffPlacement(string storage,string documents,
            BankSwitchJournal journal,bool rolledBack)
        {
            ValidateJournal(storage,documents,journal);
            foreach(var a in journal.actions)
            {
                if(rolledBack)
                {
                    Verify(a.from,a.bytes,a.sha256);
                    if(a.retireLiveDuplicate)Verify(a.to,a.storedBytes,a.storedSha256);
                    else if(a.replaceExisting||a.identicalAlreadyPresent)
                        Verify(a.to,LiveBytes(a),a.activeSha256);
                    else if(Data.CheckedAttributes(a.to).HasValue)
                        throw new IOException("Bank 교차 전환 복구 위치에 추가 파일이 있습니다.");
                }
                else
                {
                    if(a.retireLiveDuplicate)Verify(a.to,a.storedBytes,a.storedSha256);
                    else if(a.identicalAlreadyPresent)
                        Verify(a.to,LiveBytes(a),a.activeSha256);
                    else Verify(a.to,a.bytes,a.sha256);
                    if(a.identicalAlreadyPresent)Verify(a.from,a.bytes,a.sha256);
                    else if(Data.CheckedAttributes(a.from).HasValue)
                        throw new IOException("Bank 교차 전환 확정 원본 위치에 추가 파일이 있습니다.");
                }
            }
        }
        internal static void RequireCrossReleasePlan(string storage,string documents,
            BankSwitchJournal plan,string outgoing)
        {
            ValidateJournal(storage,documents,plan);
            if(plan.fromCampaign!=outgoing||plan.toCampaign!=null||!plan.fullBackupSkipped||
                plan.custodyPublishStarted||plan.leaving==null||plan.leaving.Count!=0||
                plan.actions.Any(a=>!a.restoring||a.retireLiveDuplicate))
                throw new IOException("CCM 교차 전환의 Bank 해제 계획이 일치하지 않습니다.");
        }
        internal static void RequireSameCrossReleasePlan(string storage,string documents,
            BankSwitchJournal expected,BankSwitchJournal actual,string outgoing)
        {
            RequireCrossReleasePlan(storage,documents,expected,outgoing);
            RequireCrossReleasePlan(storage,documents,actual,outgoing);
            // Only the finished bits advance while an original-CCM release
            // moves Banks. All paths, owners, before/after ledgers and hashes
            // remain identical to the independently pinned pre-move plan.
            var a=Data.Json.Deserialize<BankSwitchJournal>(Data.Json.Serialize(expected));
            var b=Data.Json.Deserialize<BankSwitchJournal>(Data.Json.Serialize(actual));
            foreach(var row in a.actions)row.finished=false;
            foreach(var row in b.actions)row.finished=false;
            a.journalIdentity=b.journalIdentity=null;
            a.stateAfterProof=b.stateAfterProof=null;
            a.stateRollbackProof=b.stateRollbackProof=null;
            a.rollingBack=b.rollingBack=false;
            if(Data.Json.Serialize(a)!=Data.Json.Serialize(b))
                throw new IOException("Bank 교차 전환의 이동 전 계획과 현재 저널이 다릅니다.");
        }
        public static string ManualRecoveryGuidance(string storage,string documents)
        {
            string journalPath=JournalFile(storage);
            if(!File.Exists(journalPath))
                return "뱅크 이동 기록을 찾지 못했습니다. 보관소 경로를 확인하세요: "+journalPath;
            try
            {
                var journal=Pending(storage,documents);
                if(journal==null||journal.actions==null)
                    return "뱅크 복구 기록을 읽을 수 없습니다. 파일을 임의로 이동하지 마세요: "+journalPath;
                var lines=new List<string>();
                lines.Add("뱅크 복구 기록: "+journalPath);
                lines.Add("전체 Banks ZIP 백업: "+(journal.fullBackupSkipped?"생성하지 않음":"기록된 백업 목록 참조"));
                foreach(var action in journal.actions)
                {
                    bool source=BankFileExists(action.from),destination=BankFileExists(action.to);
                    string sourceHash=source?Data.Hash(action.from):null;
                    string destinationHash=destination?Data.Hash(action.to):null;
                    lines.Add("파일: "+action.relative);
                    lines.Add("  원본/현재 보관 위치: "+action.from);
                    lines.Add("  원래 Banks 복원 위치: "+action.to);
                    lines.Add("  기대 SHA-256: "+action.sha256);
                    if(source&&!destination)
                    {
                        lines.Add(String.Equals(sourceHash,action.sha256,Ignore)
                            ? "  수동 복사 가능: 원본 위치의 파일을 복원 위치로 복사하세요. SHA 확인 전 원본은 삭제하지 마세요."
                            : "  원본 SHA가 다릅니다. 복사하거나 덮어쓰지 말고 그대로 보존하세요. 현재 SHA: "+sourceHash);
                    }
                    else if(!source&&destination)
                    {
                        lines.Add(String.Equals(destinationHash,action.sha256,Ignore)
                            ? "  복원 위치에 기대 파일이 있습니다. 추가 복사하지 말고 복구 기록을 통해 확정하세요."
                            : "  복원 위치의 SHA가 다릅니다. 덮어쓰지 마세요. 현재 SHA: "+destinationHash);
                    }
                    else if(source&&destination)
                    {
                        lines.Add(String.Equals(sourceHash,destinationHash,Ignore)
                            ? "  양쪽 파일이 동일합니다. 어느 쪽도 삭제하지 말고 복구 기록을 통해 확정하세요."
                            : "  양쪽에 서로 다른 파일이 있습니다. 덮어쓰기 금지, 두 파일 모두 보존하고 수동 확인하세요. 원본 SHA: "+sourceHash+" / 복원 위치 SHA: "+destinationHash);
                    }
                    else
                    {
                        lines.Add("  양쪽 파일이 모두 없습니다. 자동 복사할 수 없습니다. 충돌 보관 경로와 기존 사용자가 만든 백업을 확인하세요.");
                    }
                    if(!String.IsNullOrWhiteSpace(action.activeArchive))
                        lines.Add("  충돌 당시 활성본 보존 위치: "+action.activeArchive);
                    if(!String.IsNullOrWhiteSpace(action.storedArchive))
                        lines.Add("  충돌 당시 보관본 보존 위치: "+action.storedArchive);
                }
                if(journal.actions.Count==0)
                    lines.Add("이동 항목이 없습니다. 기록 상태를 확인한 뒤 복구를 다시 실행하세요.");
                return String.Join(Environment.NewLine,lines);
            }
            catch(Exception error)
            {
                return "뱅크 복구 기록을 해석하지 못했습니다: "+journalPath+
                    Environment.NewLine+"오류: "+error.Message+
                    Environment.NewLine+"원본과 복원 대상 파일을 삭제하거나 덮어쓰지 마세요.";
            }
        }
        public static string UnavailableGuidance(BankSwitchPreview preview,
            string storage,string documents)
        {
            var lines=new List<string>();
            lines.Add("CCM 적용을 중단했습니다. 확인된 보관본이 없어 자동 복원하지 않았습니다.");
            lines.Add("격납고 보관소: "+Root(storage));
            var missing=preview==null||preview.after==null||preview.after.unavailable==null
                ? new List<StashedBank>() : preview.after.unavailable;
            foreach(var item in missing.Take(30))
            {
                lines.Add("Bank: "+item.relative+" / 소유 캠페인: "+item.owner);
                lines.Add("  기대 보관 위치: "+StashPath(storage,item.storageRelative));
                lines.Add("  원래 복원 위치: "+ActivePath(documents,item.relative));
                lines.Add("  기대 SHA-256: "+item.sha256);
                lines.Add("  해당 보관본이 없다면 사용자가 별도로 보관한 원본을 위 복원 위치에 복사한 뒤 뱅크 관리에서 다시 확인하세요.");
            }
            if(missing.Count>30)lines.Add("그 밖의 누락 항목: "+(missing.Count-30)+"개");
            lines.Add("기존 파일은 덮어쓰거나 삭제하지 않았습니다. 확인되지 않은 파일은 자동 생성하지 않습니다.");
            return String.Join(Environment.NewLine,lines);
        }
    }
}
