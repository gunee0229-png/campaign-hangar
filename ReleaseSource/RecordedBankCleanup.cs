using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CampaignHangar
{
    public sealed class RecordedBankCopy
    {
        public string location { get; set; }
        public string relative { get; set; }
        public string storageRelative { get; set; }
        public string owner { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public string sourceIdentity { get; set; }
        public string archiveRelative { get; set; }
    }
    public sealed class RecordedBankReview
    {
        public int recordedCount { get; set; }
        public List<RecordedBankCopy> copies { get; set; }
        public List<string> preserved { get; set; }
        public List<string> missing { get; set; }
    }
    public sealed class RecordedBankCleanupManifest
    {
        public int schema { get; set; }
        public string storageRoot { get; set; }
        public string phase { get; set; }
        public RecordedBankReview review { get; set; }
        public byte[] linksBefore { get; set; }
        public byte[] linksAfter { get; set; }
        public byte[] stashBefore { get; set; }
        public byte[] stashAfter { get; set; }
        public List<string> fullBackups { get; set; }
        public List<string> fullBackupHashes { get; set; }
    }
    public static partial class BankPlacement
    {
        internal static BankStashState RecordedCleanupState(string storage,string documents)
        { return Read(storage,documents); }
        internal static string RecordedCleanupPath(string storage,string relative)
        { return StashPath(storage,relative); }
        internal static string RecordedCleanupStatePath(string storage)
        { string file=StateFile(storage);NoLinks(file);return file; }
        internal static void RecordedCleanupRoots(string storage,string documents,string game)
        { ValidateRoots(storage,documents,game); }
    }
    public static partial class UnlinkedBanks
    {
        static string RecordedPending(string storage)
        { string path=Path.Combine(Full(storage),"recorded-bank-cleanup-pending.json");RejectLinks(path);return path; }
        internal static bool HasPendingRecordedCleanup(string storage)
        {
            try { return Data.CheckedAttributes(RecordedPending(storage)).HasValue; }
            catch(IOException){return true;}
            catch(InvalidDataException){return true;}
            catch(UnauthorizedAccessException){return true;}
        }
        internal static int RecoverPendingRecordedCleanup(string storage,string documents,string game,MoveJournalWriter.JournalProof approved=null)
        {
            using(var gate=CcmTransitionGate.Enter(storage,game,true))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(BankPlacement.HasGameRecoveryBoundary(storage)||BankPlacement.HasPending(storage)||BankPlacement.HasPendingRepair(storage))
                    throw new IOException("다른 전환 또는 뱅크 복구가 먼저 필요합니다.");
                string marker=RecordedPending(storage);
                MoveJournalWriter.JournalProof proof;
                var record=Library.ReadBoundJson<Dictionary<string,string>>(marker,1024*1024,out proof);
                if(approved!=null)MoveJournalWriter.RequireProof(proof,approved);
                string archive;
                if(proof==null||record==null||!record.TryGetValue("archive",out archive)||String.IsNullOrWhiteSpace(archive))
                    throw new IOException("중단된 정리의 복구본 위치를 확인할 수 없습니다.");
                string folder=Full(archive);
                if(!Under(folder,ArchiveRoot(storage))||!Path.GetFileName(folder).StartsWith("archived-recorded-all-",Ignore))
                    throw new InvalidDataException("중단된 전체 뱅크 정리의 보관 위치가 올바르지 않습니다.");
                if(VerifyArchive(folder).recorded==null)throw new InvalidDataException("전체 뱅크 정리 원장이 없습니다.");
                Library.RequireOptionalStateProof(marker,proof);
                int restored=Restore(storage,documents,game,folder);
                if(HasPendingRecordedCleanup(storage))throw new IOException("전체 뱅크 정리 기록이 아직 남아 있습니다.");
                gate.MarkVerifiedCommit();return restored;
            }
        }
        static bool RecordedEligible(string relative,string owner)
        {
            string known=CampaignBankNames.KnownOwner(relative);
            return !String.IsNullOrWhiteSpace(owner) && !CampaignBankNames.PossibleBlizzardOriginal(relative) &&
                (known==null || String.Equals(known,owner,StringComparison.Ordinal));
        }
        static byte[] RecordedReadBytes(string file)
        { RejectLinks(file);return Data.CheckedAttributes(file).HasValue?File.ReadAllBytes(Data.IoPath(file)):null; }
        static bool RecordedSame(byte[] a,byte[] b)
        {return a==null?b==null:b!=null&&a.SequenceEqual(b);}
        static MoveJournalWriter.JournalProof RecordedProof(string file)
        {
            RejectLinks(file);
            return Data.CheckedAttributes(file).HasValue?MoveJournalWriter.ReadProof(file):null;
        }
        static void RecordedAtomic(string file,byte[] expected,byte[] bytes,MoveJournalWriter.JournalProof proof)
        {
            Library.RequireOptionalStateProof(file,proof);
            if(!RecordedSame(RecordedReadBytes(file),expected))
                throw new IOException("뱅크 원장이 외부에서 변경되었습니다.");
            Library.RequireOptionalStateProof(file,proof);
            if(RecordedSame(expected,bytes))return;
            if(bytes==null)
            {
                if(proof!=null)Storage.DeleteExactInstallFile(file,proof.sha,proof.identity);
                return;
            }
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(file)));
            Library.PublishProtectedStateBytes(file,bytes,proof);
        }
        static string RecordedSource(string storage,string documents,RecordedBankCopy copy)
        {
            Resolve(Accounts(documents),copy.relative);
            if(copy.location=="live")return Resolve(Accounts(documents),copy.relative);
            if(copy.location=="stash")return BankPlacement.RecordedCleanupPath(storage,copy.storageRelative);
            throw new InvalidDataException("기록 뱅크의 원래 위치가 올바르지 않습니다.");
        }
        static string RecordedHash(string file)
        {
            RejectLinks(file);
            return Data.Hash(file);
        }
        static bool RecordedFileExists(string path)
        {var attrs=Data.CheckedAttributes(path);return attrs.HasValue&&(attrs.Value&FileAttributes.Directory)==0;}
        static void RecordedVerify(string file,RecordedBankCopy copy)
        {
            Verify(file,new BankSnapshotFile{relative=copy.relative,bytes=copy.bytes,sha256=copy.sha256});
        }
        public static RecordedBankReview ReviewRecorded(string storage,string documents)
        {
            if(BankPlacement.HasPending(storage)||Data.CheckedAttributes(RecordedPending(storage)).HasValue)
                throw new IOException("미완료 뱅크 작업이 있습니다. 먼저 보관본 복구를 완료하세요.");
            var records=Links(storage);
            var stash=BankPlacement.RecordedCleanupState(storage,documents);
            var review=new RecordedBankReview {copies=new List<RecordedBankCopy>(),
                preserved=new List<string>(),missing=new List<string>()};
            var physical=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var logical=new HashSet<string>(records.Keys,StringComparer.OrdinalIgnoreCase);
            Action<string,string,string,string> add=(location,relative,place,owner)=>{
                var copy=new RecordedBankCopy {location=location,relative=relative,storageRelative=place,owner=owner};
                string file=RecordedSource(storage,documents,copy);
                if(!physical.Add(file))throw new InvalidDataException("여러 뱅크 기록이 같은 실제 파일을 가리킵니다.");
                string identity;
                var captured=CaptureBank(file,relative,out identity);
                copy.bytes=captured.bytes;copy.sha256=captured.sha256;copy.sourceIdentity=identity;
                copy.archiveRelative="recorded/"+review.copies.Count.ToString("D6")+".SC2Bank";
                review.copies.Add(copy);
            };
            foreach(var pair in records.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))
            {
                string path=Resolve(Accounts(documents),pair.Key);
                if(!RecordedEligible(pair.Key,pair.Value)){review.preserved.Add(pair.Key+" · 보호 대상");continue;}
                var stored=stash.entries.Where(x=>String.Equals(x.relative,pair.Key,Ignore)).ToArray();
                if(stored.Any(x=>x.owner!=pair.Value))throw new IOException("실제 뱅크와 보관본의 소유권이 충돌합니다: "+pair.Key);
                if(RecordedFileExists(path))add("live",pair.Key,null,pair.Value);
                else if(!stored.Any(x=>RecordedFileExists(BankPlacement.RecordedCleanupPath(storage,x.storageRelative))))
                    review.missing.Add(pair.Key);
            }
            foreach(var item in stash.entries.Concat(stash.unavailable??new List<StashedBank>()))
            {
                logical.Add(item.relative);
                if(!RecordedEligible(item.relative,item.owner)){review.preserved.Add(item.relative+" · 보관본 보호 대상");continue;}
                string owner;
                if(records.TryGetValue(item.relative,out owner)&&owner!=item.owner)
                    throw new IOException("보관된 뱅크의 소유권 기록이 충돌합니다: "+item.relative);
                string file=BankPlacement.RecordedCleanupPath(storage,item.storageRelative);
                if(RecordedFileExists(file))add("stash",item.relative,item.storageRelative,item.owner);
                else review.missing.Add(item.relative+" · 보관본 없음");
            }
            foreach(var item in Scan(storage,documents).Where(x=>String.IsNullOrWhiteSpace(x.campaignId)))
                review.preserved.Add(item.relative+" · 소유권 불명");
            review.recordedCount=logical.Count;
            review.missing=review.missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return review;
        }
        public static string ArchiveRecorded(string storage,string documents,string game,
            Action<WorkProgress> progress=null
            )
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            BankPlacement.RecordedCleanupRoots(storage,documents,game);
            var review=ReviewRecorded(storage,documents);
            if(review.missing.Count>0)throw new IOException("기록된 전체 뱅크의 위치를 확인할 수 없어 정리를 시작하지 않았습니다: "+
                String.Join(", ",review.missing.Take(5)));
            if(review.copies.Count==0)throw new InvalidOperationException("정리할 기록 뱅크가 없습니다.");
            if(review.copies.Count>50000)throw new IOException("정리 대상이 5만 개를 초과합니다.");
            string archives=ArchiveRoot(storage),accounts=Accounts(documents);
            if(Under(archives,accounts)||Under(accounts,archives)||Under(archives,Full(game))||
                String.Equals(archives,Full(game),Ignore))throw new IOException("복구본과 원본 경로가 겹칩니다.");
            string linksFile=LinkPath(storage),stashFile=BankPlacement.RecordedCleanupStatePath(storage);
            var linksProof=RecordedProof(linksFile);var stashProof=RecordedProof(stashFile);
            var records=Links(storage);
            var state=BankPlacement.RecordedCleanupState(storage,documents);
            foreach(var copy in review.copies)
            {
                string owner;
                if(copy.location=="live"&&(!records.TryGetValue(copy.relative,out owner)||owner!=copy.owner))
                    throw new IOException("미리보기 이후 뱅크 소유권이 변경됐습니다.");
                if(copy.location=="stash"&&!state.entries.Any(x=>x.relative==copy.relative&&x.storageRelative==copy.storageRelative&&
                    x.owner==copy.owner&&x.sha256==copy.sha256&&x.bytes==copy.bytes))
                    throw new IOException("미리보기 이후 뱅크 보관 기록이 변경됐습니다.");
            }
            byte[] linksBefore=RecordedReadBytes(linksFile),stashBefore=RecordedReadBytes(stashFile);
            Library.RequireOptionalStateProof(linksFile,linksProof);Library.RequireOptionalStateProof(stashFile,stashProof);
            var remaining=new Dictionary<string,string>(records,StringComparer.OrdinalIgnoreCase);
            foreach(var item in review.copies)remaining.Remove(item.relative);
            var after=Data.Json.Deserialize<BankStashState>(Data.Json.Serialize(state));
            var removedStash=new HashSet<string>(review.copies.Where(x=>x.location=="stash").Select(x=>x.storageRelative),
                StringComparer.OrdinalIgnoreCase);
            after.entries.RemoveAll(x=>removedStash.Contains(x.storageRelative));
            after.unavailable.RemoveAll(x=>removedStash.Contains(x.storageRelative));
            var manifest=new RecordedBankCleanupManifest {schema=1,storageRoot=Full(storage),phase="prepared",
                review=review,linksBefore=linksBefore,stashBefore=stashBefore,
                linksAfter=linksBefore==null?null:Encoding.UTF8.GetBytes(Data.Json.Serialize(remaining)),
                stashAfter=stashBefore==null?null:Encoding.UTF8.GetBytes(Data.Json.Serialize(after))};
            if(progress!=null)progress(new WorkProgress("모든 계정의 뱅크 백업 중",0,review.copies.Count));
            manifest.fullBackups=BankPlacement.BackupAll(storage,documents,game);
            manifest.fullBackupHashes=manifest.fullBackups.Select(Data.Hash).ToList();
            string id=Guid.NewGuid().ToString("N");
            string staging=Path.Combine(archives,".staging-recorded-all-"+id);
            string complete=Path.Combine(archives,"archived-recorded-all-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+id);
            var archive=new BankUnlinkedArchive {createdUtc=DateTime.UtcNow.ToString("o"),documentsRoot=Full(documents),
                recorded=manifest,files=new List<BankSnapshotFile>(),owners=new Dictionary<string,string>()};
            bool published=false;
            Storage.InstallWorkScope scope=null;
            MoveJournalWriter.JournalProof markerProof=null;
            string markerPath=RecordedPending(storage),manifestPath=Path.Combine(complete,"manifest.json");
            try
            {
                scope=new Storage.InstallWorkScope(staging);
                int count=0;
                foreach(var copy in review.copies)
                {
                    string source=RecordedSource(storage,documents,copy),target=Data.Under(staging,copy.archiveRelative);
                    BankSafety.CopyBankNew(source,target,new BankSnapshotFile{relative=copy.relative,bytes=copy.bytes,sha256=copy.sha256},
                        scope,null,copy.sourceIdentity);
                    RecordedVerify(source,copy);
                    if(progress!=null)progress(new WorkProgress("전체 복구본 검증 · "+Path.GetFileName(copy.relative),++count,review.copies.Count));
                }
                BankSafety.WriteScopedBankRecord(scope,Path.Combine(staging,"manifest.json"),archive);
                VerifyArchive(staging);
                var archiveProof=BankSafety.PublishBankScope(scope,complete);scope=null;published=true;
                var manifestMember=archiveProof.files["manifest.json"];
                var manifestProof=new MoveJournalWriter.JournalProof{sha=manifestMember.sha,identity=manifestMember.identity};
                Library.RequireOptionalStateProof(linksFile,linksProof);Library.RequireOptionalStateProof(stashFile,stashProof);
                Library.WriteRecoveryJsonNew(markerPath,new {archive=complete});
                var marker=MoveJournalWriter.ReadProof(markerPath);
                if(!RecordedSame(RecordedReadBytes(markerPath),Encoding.UTF8.GetBytes(Data.Json.Serialize(new {archive=complete}))))
                    throw new IOException("전체 뱅크 작업 기록이 외부에서 변경되었습니다.");
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(markerPath),marker);markerProof=marker;
                count=0;
                foreach(var copy in review.copies)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string source=RecordedSource(storage,documents,copy);
                    string target=Data.Under(complete,copy.archiveRelative);
                    Storage.RemoveVerifiedRelocationSource(source,target,copy.sha256,()=>{
                        ExternalCampaigns.RequireAllBankGameProcessesClosed();
                        Library.RequireOptionalStateProof(linksFile,linksProof);Library.RequireOptionalStateProof(stashFile,stashProof);
                        MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(markerPath),markerProof);
                        MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
                    },copy.sourceIdentity);
                    if(Data.CheckedAttributes(source).HasValue)throw new IOException("뱅크 정리 후 파일이 남았습니다.");
                    if(progress!=null)progress(new WorkProgress("기록된 뱅크 정리 · "+Path.GetFileName(copy.relative),++count,review.copies.Count));
                    else count++;
                }
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(markerPath),markerProof);
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
                RecordedAtomic(linksFile,linksBefore,manifest.linksAfter,linksProof);
                RecordedAtomic(stashFile,stashBefore,manifest.stashAfter,stashProof);
                manifest.phase="cleaned";
                Library.PublishProtectedStateBytes(manifestPath,Encoding.UTF8.GetBytes(Data.Json.Serialize(archive)),manifestProof);
                VerifyArchive(complete);
                if(review.copies.Any(x=>Data.CheckedAttributes(RecordedSource(storage,documents,x)).HasValue))
                    throw new IOException("전체 뱅크 정리 후 대상 파일이 남았습니다.");
                Storage.DeleteExactInstallFile(markerPath,markerProof.sha,markerProof.identity);
                return complete;
            }
            catch
            {
                if(published&&markerProof!=null)
                {
                    MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(markerPath),markerProof);
                    RestoreAllRecorded(storage,documents,game,complete,VerifyArchive(complete));
                }
                // Unpublished staging is retained as diagnostic recovery evidence.
                throw;
            }
            finally{BankSafety.CleanupBankScope(scope);}
        }
        static void VerifyRecordedArchive(string path,BankUnlinkedArchive archive)
        {
            var m=archive.recorded;
            if(m.schema!=1||m.review==null||m.review.copies==null||String.IsNullOrWhiteSpace(m.storageRoot))
                throw new InvalidDataException("전체 뱅크 복구본 형식이 올바르지 않습니다.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var copy in m.review.copies)
            {
                if(copy==null||!RecordedEligible(copy.relative,copy.owner)||
                    !seen.Add(copy.location+"|"+copy.relative)||copy.bytes<0||
                    copy.archiveRelative==null||!copy.archiveRelative.StartsWith("recorded/",StringComparison.Ordinal))
                    throw new InvalidDataException("전체 뱅크 복구본에 중복/보호 대상이 있습니다.");
                RecordedSource(m.storageRoot,archive.documentsRoot,copy);
                RecordedVerify(Data.Under(path,copy.archiveRelative),copy);
            }
            if(m.fullBackups==null||m.fullBackupHashes==null||m.fullBackups.Count!=m.fullBackupHashes.Count)
                throw new InvalidDataException("전체 계정 백업 검증 기록이 없습니다.");
            for(int i=0;i<m.fullBackups.Count;i++)
            {
                string file=Full(m.fullBackups[i]);
                if(!Under(file,Path.Combine(Full(m.storageRoot),"bank-stash","full-backups"))||
                    !RecordedFileExists(file)||Data.Hash(file)!=m.fullBackupHashes[i])
                    throw new IOException("전체 계정 백업 파일이 손상/누락됐습니다.");
            }
        }
        static int RestoreAllRecorded(string storage,string documents,string game,string folder,BankUnlinkedArchive archive)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var m=archive.recorded;
            if(!String.Equals(Full(storage),m.storageRoot,Ignore)||!String.Equals(Full(documents),archive.documentsRoot,Ignore))
                throw new IOException("다른 저장소/Windows 프로필의 전체 뱅크 복구본입니다.");
            VerifyRecordedArchive(folder,archive);
            string links=LinkPath(storage),stash=BankPlacement.RecordedCleanupStatePath(storage);
            string manifestPath=Path.Combine(folder,"manifest.json"),pending=RecordedPending(storage);
            var manifestProof=MoveJournalWriter.ReadProof(manifestPath);
            if(!Data.SameJson(Data.Json.Serialize(Data.Read<BankUnlinkedArchive>(manifestPath)),Data.Json.Serialize(archive)))
                throw new IOException("복원할 전체 뱅크 기록이 변경되었습니다.");
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
            var pendingProof=RecordedProof(pending);
            if(pendingProof!=null)
            {
                var marker=Data.Read<Dictionary<string,string>>(pending);string target;
                if(!marker.TryGetValue("archive",out target)||!String.Equals(Full(target),Full(folder),Ignore))
                    throw new IOException("다른 전체 뱅크 작업이 복구 대기 중입니다.");
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(pending),pendingProof);
            }
            var linksProof=RecordedProof(links);var stashProof=RecordedProof(stash);
            byte[] liveLinks=RecordedReadBytes(links),liveStash=RecordedReadBytes(stash);
            Library.RequireOptionalStateProof(links,linksProof);Library.RequireOptionalStateProof(stash,stashProof);
            if((!RecordedSame(liveLinks,m.linksBefore)&&!RecordedSame(liveLinks,m.linksAfter))||
                (!RecordedSame(liveStash,m.stashBefore)&&!RecordedSame(liveStash,m.stashAfter)))
                throw new IOException("복구 이후 소유권 기록이 변경돼 덮어쓰지 않습니다. 복구본은 보존했습니다.");
            // Check every destination before restoring the first byte.
            foreach(var copy in m.review.copies)
            {
                string target=RecordedSource(storage,documents,copy);
                if(RecordedFileExists(target))RecordedVerify(target,copy);
                else if(Data.CheckedAttributes(target).HasValue)throw new IOException("복구 대상에 폴더가 있어 중단했습니다.");
            }
            int count=0;
            foreach(var copy in m.review.copies)
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                string target=RecordedSource(storage,documents,copy);
                if(RecordedFileExists(target))continue;
                string source=Data.Under(folder,copy.archiveRelative);RecordedVerify(source,copy);
                BankSafety.CopyBankNew(source,target,new BankSnapshotFile{relative=copy.relative,bytes=copy.bytes,sha256=copy.sha256},
                    null,()=>{MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
                        Library.RequireOptionalStateProof(pending,pendingProof);});
                RecordedVerify(target,copy);count++;
            }
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
            Library.RequireOptionalStateProof(pending,pendingProof);
            RecordedAtomic(links,liveLinks,m.linksBefore,linksProof);RecordedAtomic(stash,liveStash,m.stashBefore,stashProof);
            foreach(var copy in m.review.copies)RecordedVerify(RecordedSource(storage,documents,copy),copy);
            m.phase="restored";
            Library.PublishProtectedStateBytes(manifestPath,Encoding.UTF8.GetBytes(Data.Json.Serialize(archive)),manifestProof);
            if(pendingProof!=null)Storage.DeleteExactInstallFile(pending,pendingProof.sha,pendingProof.identity);
            return count;
        }
    }
}

