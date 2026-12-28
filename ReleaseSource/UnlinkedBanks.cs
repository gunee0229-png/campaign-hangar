using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    public sealed class UnlinkedBankEntry
    {
        public string relative { get; set; }
        public string path { get; set; }
        public long bytes { get; set; }
        public string campaignId { get; set; }
    }
    public sealed class BankUnlinkedArchive
    {
        public string createdUtc { get; set; }
        public string documentsRoot { get; set; }
        public List<BankSnapshotFile> files { get; set; }
        public Dictionary<string, string> owners { get; set; }
        public RecordedBankCleanupManifest recorded { get; set; }
    }
    public sealed class CampaignBankRemovalPlan
    {
        public string campaignId { get; set; }
        public string documentsRoot { get; set; }
        public string recoveryFolder { get; set; }
        public List<BankSnapshotFile> files { get; set; }
        // The plan is only used within the current removal operation.
        // The recovery archive remains independently readable afterwards.
        internal Dictionary<string,string> sourceIdentities=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        internal Storage.InstallShapeProof recoveryProof;
    }
    /// <summary>
    /// Manual review of Banks without an explicit owner link.
    /// An unknown owner is NOT evidence that a bank is unused.
    /// No bulk archive without individually checked files and confirmation.
    /// </summary>
    public static partial class UnlinkedBanks
    {
        static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
        static string Full(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidDataException("뱅크 정리 경로는 전체 경로여야 합니다.");
            return Data.DisplayPath(Data.IoPath(path)).TrimEnd('\\');
        }
        static bool Under(string path, string root)
        {
            return path.StartsWith(root.TrimEnd('\\') + "\\", Ignore);
        }
        static void RejectLinks(string path)
        {
            string cursor = Full(path);
            while (!String.IsNullOrEmpty(cursor))
            {
                Data.CheckedAttributes(cursor);
                string parent = Path.GetDirectoryName(cursor);
                if (String.IsNullOrEmpty(parent) || String.Equals(parent, cursor, Ignore)) break;
                cursor = parent;
            }
        }
        static string Accounts(string documents)
        {
            var path = Path.Combine(Full(documents), "StarCraft II", "Accounts");
            RejectLinks(path);
            return path;
        }
        static string ArchiveRoot(string storage)
        {
            string folder = Path.Combine(Full(storage), "unlinked-bank-archive");
            RejectLinks(folder);
            return folder;
        }
        static string LinkPath(string storage)
        {
            string file = Path.Combine(Full(storage), "bank-owner-links.json");
            RejectLinks(file);
            return file;
        }
        static string Resolve(string accounts, string relative)
        {
            if (String.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                throw new InvalidDataException("뱅크 상대 경로를 확인할 수 없습니다.");
            string path = Data.Under(accounts,relative);
            if (!Under(path, accounts) || !String.Equals(Path.GetExtension(path),
                ".SC2Bank", Ignore))
                throw new InvalidDataException("뱅크 파일 경로가 허용 범위 밖입니다.");
            string[] parts = path.Substring(accounts.Length + 1).Split('\\');
            if (parts.Length < 4 || !String.Equals(parts[2], "Banks", Ignore) ||
                parts.Any(p => String.IsNullOrWhiteSpace(p) || p == ".." || p == "."))
                throw new InvalidDataException("뱅크 계정/프로필 폴더 형식이 잘못됐습니다.");
            RejectLinks(path);
            return path;
        }
        static Dictionary<string, string> Links(string storage)
        {
            string file = LinkPath(storage);
            var attributes=Data.CheckedAttributes(file);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("뱅크 소속 연결 원장이 파일이 아닙니다.");
            var records = attributes.HasValue ? Data.Read<Dictionary<string,string>>(file) :
                new Dictionary<string,string>();
            if(records==null)throw new InvalidDataException("뱅크 소속 연결 원장을 읽을 수 없습니다.");
            var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in records)
            {
                if (String.IsNullOrWhiteSpace(pair.Key) || String.IsNullOrWhiteSpace(pair.Value) ||
                    result.ContainsKey(pair.Key))
                    throw new InvalidDataException("뱅크 소속 연결 기록에 중복/빈 값이 있습니다.");
                result.Add(pair.Key, pair.Value);
            }
            return result;
        }
        static Dictionary<string,string> LinksForUpdate(string storage,out MoveJournalWriter.JournalProof proof)
        {
            string path=LinkPath(storage);
            proof=Data.CheckedAttributes(path).HasValue?MoveJournalWriter.ReadProof(path):null;
            var records=Links(storage);
            Library.RequireOptionalStateProof(path,proof);
            return records;
        }
        static void PublishLinks(string storage,Dictionary<string,string> records,MoveJournalWriter.JournalProof proof)
        {
            Directory.CreateDirectory(Data.IoPath(Full(storage)));
            Library.PublishProtectedStateBytes(LinkPath(storage),
                new System.Text.UTF8Encoding(false,true).GetBytes(Data.Json.Serialize(records)),proof);
        }
        static BankSnapshotFile CaptureBank(string source,string relative,out string identity)
        {
            RejectLinks(source);
            using(var parents=new VerifiedRecycle.ParentPins(source))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                identity=BulkCleanup.FileIdentity(input);
                var record=new BankSnapshotFile{relative=relative,bytes=input.Length,
                    sha256=Data.HashOpen(input,System.Threading.CancellationToken.None)};
                parents.Verify();return record;
            }
        }
        internal static bool IsRecordedOwner(string storage,string relative,string campaignId)
        {
            string owner;
            if(String.IsNullOrWhiteSpace(campaignId)||!Links(storage).TryGetValue(relative,out owner)||
                !String.Equals(owner,campaignId,StringComparison.Ordinal))return false;
            string named=CampaignBankNames.KnownOwner(relative);
            return !CampaignBankNames.PossibleBlizzardOriginal(relative)&&
                (named==null||String.Equals(named,campaignId,StringComparison.Ordinal));
        }
        // UI-only audit. The registry is the source of truth, not a playtime
        // record's optional progress-bank path. Missing linked files are errors
        // rather than silently counting as an ordinary first-run CCM.
        internal static BankConnectionAudit AuditConnection(string storage,
            string documents,string campaignId)
        {
            var result=new BankConnectionAudit();
            if(String.IsNullOrWhiteSpace(campaignId))return result;
            string accounts=Accounts(documents);
            Dictionary<string,StashedBank> verifiedStash=null;
            foreach(var pair in Links(storage))
            {
                if(!String.Equals(pair.Value,campaignId,StringComparison.Ordinal))
                    continue;
                result.recorded++;
                string path=Resolve(accounts,pair.Key);
                string named=CampaignBankNames.KnownOwner(pair.Key);
                if(CampaignBankNames.PossibleBlizzardOriginal(pair.Key) ||
                    (named!=null && named!=campaignId))
                {
                    result.invalid++;
                    if(result.sampleInvalid==null)result.sampleInvalid=path;
                    continue;
                }
                var attributes=Data.CheckedAttributes(path);
                if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                {
                    result.unreadable++;
                    if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                    continue;
                }
                if(attributes.HasValue)
                {
                    string storedSha,storedOwner;
                    if(BankPlacement.HasVerifiedStoredCopy(storage,documents,
                        pair.Key,out storedSha,out storedOwner))
                    {
                        // Identical verified *copies* are not a conflicting
                        // bank. Only count them as linked after confirming
                        // owner, stable live bytes and full SHA-256 equality.
                        // Different bytes remain red and neither file moves.
                        if(!String.Equals(storedOwner,campaignId,StringComparison.Ordinal))
                        {
                            result.invalid++;
                            if(result.sampleInvalid==null)result.sampleInvalid=path;
                            continue;
                        }
                        try
                        {
                            var live=new FileInfo(Data.IoPath(path));
                            long length=live.Length;
                            DateTime written=live.LastWriteTimeUtc;
                            if(length<=0)
                            {
                                result.unreadable++;
                                if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                                continue;
                            }
                            string hash=Data.Hash(path);
                            live.Refresh();
                            if(!live.Exists||live.Length!=length||live.LastWriteTimeUtc!=written)
                            {
                                result.unreadable++;
                                if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                                continue;
                            }
                            if(String.Equals(hash,storedSha,StringComparison.OrdinalIgnoreCase))
                            {
                                result.available++;
                                result.identicalCopies++;
                                continue;
                            }
                        }
                        catch(IOException)
                        {
                            result.unreadable++;
                            if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                            continue;
                        }
                        catch(UnauthorizedAccessException)
                        {
                            result.unreadable++;
                            if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                            continue;
                        }
                        result.duplicate++;
                        if(result.sampleDuplicate==null)result.sampleDuplicate=path;
                        continue;
                    }
                    // Owning a *path* is not the same as the file existing
                    // with readable bytes. Read-only inspection; no Bank is
                    // created, replaced or parsed as a game save.
                    try
                    {
                        var info=new FileInfo(Data.IoPath(path));
                        long length=info.Length;
                        DateTime written=info.LastWriteTimeUtc;
                        if(length<=0) {
                            result.unreadable++;
                            if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                            continue;
                        }
                        string digest=Data.Hash(path);
                        info.Refresh();
                        if(!info.Exists || info.Length!=length ||
                            info.LastWriteTimeUtc!=written ||
                            String.IsNullOrWhiteSpace(digest))
                        {
                            result.unreadable++;
                            if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                        }
                        else result.available++;
                    }
                    catch(IOException){
                        result.unreadable++;
                        if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                    }
                    catch(UnauthorizedAccessException){
                        result.unreadable++;
                        if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                    }
                }
                else
                {
                    // A Bank intentionally moved by Hangar still has a valid
                    // owner link to its ORIGINAL path. Missing at that path
                    // does not mean its bytes disappeared.
                    if(verifiedStash==null)
                        verifiedStash=BankPlacement.VerifiedEntries(storage,documents);
                    StashedBank saved;
                    if(verifiedStash.TryGetValue(pair.Key,out saved) &&
                        String.Equals(saved.owner,campaignId,StringComparison.Ordinal))
                    {
                        if(saved.bytes>0)result.stashed++;
                        else {
                            result.unreadable++;
                            if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                        }
                    }
                    else {
                        result.missing++;
                        if(result.sampleMissing==null)result.sampleMissing=path;
                    }
                }
            }
            return result;
        }
        // Repair/health diagnostics only. Unlike the strict transition
        // inventory, isolate a bad physical copy to its own recorded path.
        internal static BankConnectionAudit AuditRepairConnection(string storage,string documents,string campaignId)
        {
            var result=new BankConnectionAudit();
            if(String.IsNullOrWhiteSpace(campaignId))return result;
            string accounts=Accounts(documents);
            MoveJournalWriter.JournalProof ownerProof;
            var records=LinksForUpdate(storage,out ownerProof).Where(x=>x.Value==campaignId).ToArray();
            if(records.Length==0)return result;
            string stateFile=BankPlacement.RecordedCleanupStatePath(storage);
            var stateProof=Library.OptionalStateProof(stateFile);
            var state=BankPlacement.RepairLedgerMetadata(storage,documents);
            Library.RequireOptionalStateProof(stateFile,stateProof);
            var stash=state.entries.Concat(state.unavailable??new List<StashedBank>())
                .ToLookup(e=>e.relative,StringComparer.OrdinalIgnoreCase);
            foreach(var pair in records)
            {
                result.recorded++;
                string path=null;
                try
                {
                    path=Resolve(accounts,pair.Key);
                    var entries=stash[pair.Key].ToArray();
                    string named=CampaignBankNames.KnownOwner(pair.Key);
                    if(CampaignBankNames.PossibleBlizzardOriginal(pair.Key)||(named!=null&&named!=campaignId)||entries.Length>1||
                        entries.Any(e=>e.owner!=campaignId))
                    {result.invalid++;if(result.sampleInvalid==null)result.sampleInvalid=path;continue;}
                    var saved=entries.SingleOrDefault();
                    var attributes=Data.CheckedAttributes(path);
                    if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                    {result.unreadable++;if(result.sampleUnreadable==null)result.sampleUnreadable=path;continue;}
                    if(saved!=null&&!BankPlacement.VerifyRepairStoredCopy(storage,saved))
                    {
                        string storedPath=BankPlacement.RepairStoredPath(storage,saved);
                        if(!attributes.HasValue&&!Data.CheckedAttributes(storedPath).HasValue)
                        {result.missing++;if(result.sampleMissing==null)result.sampleMissing=path;}
                        else
                        {result.unreadable++;if(result.sampleUnreadable==null)result.sampleUnreadable=storedPath;}
                        continue;
                    }
                    if(!attributes.HasValue)
                    {
                        if(saved!=null){result.stashed++;continue;}
                        result.missing++;if(result.sampleMissing==null)result.sampleMissing=path;continue;
                    }
                    string sha;long length;
                    using(var parents=new VerifiedRecycle.ParentPins(path))
                    using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        length=pin.Length;sha=Data.HashOpen(pin,System.Threading.CancellationToken.None);
                        parents.Verify();
                    }
                    if(length<=0||String.IsNullOrWhiteSpace(sha))
                    {result.unreadable++;if(result.sampleUnreadable==null)result.sampleUnreadable=path;continue;}
                    if(saved!=null)
                    {
                        if(length!=saved.bytes||!String.Equals(sha,saved.sha256,Ignore))
                        {result.duplicate++;if(result.sampleDuplicate==null)result.sampleDuplicate=path;continue;}
                        result.identicalCopies++;
                    }
                    result.available++;
                }
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException))throw;
                    result.unreadable++;
                    if(result.sampleUnreadable==null)result.sampleUnreadable=path;
                }
            }
            Library.RequireOptionalStateProof(LinkPath(storage),ownerProof);
            Library.RequireOptionalStateProof(stateFile,stateProof);
            return result;
        }
        static void Enumerate(string banks, List<string> results)
        {
            RejectLinks(banks);
            foreach (var item in Data.Entries(banks))
            {
                RejectLinks(item);
                if (BankPlacement.BankDirectoryExists(item)) Enumerate(item, results);
                else if (BankPlacement.BankFileExists(item) && String.Equals(Path.GetExtension(item),
                    ".SC2Bank", Ignore)) results.Add(item);
            }
        }
        public static List<UnlinkedBankEntry> Scan(string storage, string documents)
        {
            string accounts = Accounts(documents);
            var records = Links(storage);
            var files = new List<string>();
            if (BankPlacement.BankDirectoryExists(accounts))
                foreach (var account in BankPlacement.BankDirectories(accounts))
                {
                    RejectLinks(account);
                    foreach (var profile in BankPlacement.BankDirectories(account))
                    {
                        RejectLinks(profile);
                        var banks = Path.Combine(profile, "Banks");
                        if (BankPlacement.BankDirectoryExists(banks)) Enumerate(banks, files);
                    }
                }
            return files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Select(file => {
                    string relative = file.Substring(accounts.Length + 1);
                    Resolve(accounts, relative);
                    string owner;
                    records.TryGetValue(relative, out owner);
                    return new UnlinkedBankEntry {
                        relative = relative, path = file, campaignId = owner,
                        bytes = new FileInfo(Data.IoPath(file)).Length
                    };
                }).ToList();
        }
        // Automatic CCM linking needs only root-level, known-owner filenames
        // for ONE currently applied CCM. Do not recursively inspect Arcade,
        // standalone or unrelated owners' Banks on every activity tick.
        public static List<UnlinkedBankEntry> AutoLinkCandidates(string storage,
            string documents,string campaignId)
        { return AutoLinkCandidates(storage,documents,campaignId,null); }
        internal static List<UnlinkedBankEntry> AutoLinkCandidates(string storage,
            string documents,string campaignId,Func<string,bool> declared)
        {
            var result=new List<UnlinkedBankEntry>();
            if(String.IsNullOrWhiteSpace(campaignId))return result;
            string accounts=Accounts(documents);
            if(!BankPlacement.BankDirectoryExists(accounts))return result;
            var links=Links(storage);
            foreach(string account in BankPlacement.BankDirectories(accounts))
            {
                RejectLinks(account);
                foreach(string profile in BankPlacement.BankDirectories(account))
                {
                    RejectLinks(profile);
                    string banks=Path.Combine(profile,"Banks");
                    if(!BankPlacement.BankDirectoryExists(banks))continue;
                    RejectLinks(banks);
                    foreach(string file in Data.Entries(banks).Where(p=>
                        String.Equals(Path.GetExtension(p),".SC2Bank",Ignore)&&BankPlacement.BankFileExists(p)))
                    {
                        string relative=file.Substring(accounts.Length+1);
                        if(!(String.Equals(CampaignBankNames.KnownOwner(relative),
                            campaignId,StringComparison.Ordinal) ||
                            declared!=null && declared(relative)) ||
                            !CampaignBankNames.IsRootBank(relative) ||
                            CampaignBankNames.PossibleBlizzardOriginal(relative))
                            continue;
                        string verified=Resolve(accounts,relative);
                        string owner;
                        links.TryGetValue(relative,out owner);
                        result.Add(new UnlinkedBankEntry {
                            relative=relative,path=verified,bytes=new FileInfo(Data.IoPath(verified)).Length,
                            campaignId=owner
                        });
                    }
                }
            }
            return result;
        }
        // Known-owner rules cover only a few CCMs. A newly installed CCM may
        // create a differently named Bank. Report ONLY root-level unlinked
        // files as REVIEW candidates; never infer/assign their owners.
        internal static List<UnlinkedBankEntry> RootUnknownCandidates(
            string storage,string documents)
        {
            var result=new List<UnlinkedBankEntry>();
            string accounts=Accounts(documents);
            if(!BankPlacement.BankDirectoryExists(accounts))return result;
            var links=Links(storage);
            foreach(var account in BankPlacement.BankDirectories(accounts))
            {
                RejectLinks(account);
                foreach(var profile in BankPlacement.BankDirectories(account))
                {
                    RejectLinks(profile);
                    string banks=Path.Combine(profile,"Banks");
                    if(!BankPlacement.BankDirectoryExists(banks))continue;
                    RejectLinks(banks);
                    foreach(var path in Data.Entries(banks).Where(p=>
                        String.Equals(Path.GetExtension(p),".SC2Bank",Ignore)&&BankPlacement.BankFileExists(p)))
                    {
                        string relative=path.Substring(accounts.Length+1);
                        if(links.ContainsKey(relative) ||
                            CampaignBankNames.PossibleBlizzardOriginal(relative) ||
                            CampaignBankNames.KnownOwner(relative)!=null)
                            continue;
                        var verified=Resolve(accounts,relative);
                        result.Add(new UnlinkedBankEntry {
                            relative=relative,path=verified,bytes=new FileInfo(Data.IoPath(verified)).Length
                        });
                        if(result.Count>2000)throw new IOException(
                            "미확인 신규 뱅크 후보가 2000개를 초과해 목록을 제한합니다.");
                    }
                }
            }
            return result;
        }
        /// <summary>
        /// Scoped lookup for already-connected Banks. Do not walk every
        /// unrelated SC2/arcade/CCM Bank just because an outgoing CCM needs
        /// an automatic checkpoint. Missing linked files are left to the
        /// existing custody/missing-file guard.
        /// </summary>
        public static List<UnlinkedBankEntry> Linked(string storage,string documents,
            IEnumerable<string> campaignIds)
        {
            var allowed = new HashSet<string>(
                (campaignIds ?? Enumerable.Empty<string>())
                    .Where(id=>!String.IsNullOrWhiteSpace(id)),StringComparer.Ordinal);
            if(allowed.Count==0)return new List<UnlinkedBankEntry>();
            string accounts=Accounts(documents);
            return Links(storage).Where(link=>allowed.Contains(link.Value))
                .OrderBy(link=>link.Key,StringComparer.OrdinalIgnoreCase)
                .Select(link=>{
                    string path=Resolve(accounts,link.Key);
                    if(!BankPlacement.BankFileExists(path))return null;
                    return new UnlinkedBankEntry {
                        relative=link.Key,path=path,campaignId=link.Value,
                        bytes=new FileInfo(Data.IoPath(path)).Length
                    };
                }).Where(entry=>entry!=null).ToList();
        }
        /// <summary>
        /// Stage a separately recoverable copy of every explicitly-owned live
        /// Bank before the campaign removal. Reject stashed/missing/conflicted
        /// ownership rather than making an incomplete destructive selection.
        /// </summary>
        public static CampaignBankRemovalPlan PrepareCampaignRemoval(string storage,
            string documents,string campaignId,IEnumerable<string> allowedCcmIds)
        {
            if(String.IsNullOrWhiteSpace(campaignId) ||
                allowedCcmIds==null || !allowedCcmIds.Contains(campaignId,StringComparer.Ordinal))
                throw new InvalidOperationException("설치된 CCM 소유 캠페인만 뱅크 포함 삭제할 수 있습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(BankPlaySafety.HasUnresolvedMove(storage))
                throw new InvalidOperationException("미완료 뱅크 이동 기록을 복구하기 전에는 삭제할 수 없습니다.");
            var audit=AuditConnection(storage,documents,campaignId);
            if(audit.invalid>0||audit.stashed>0||audit.missing>0||
                audit.unreadable>0||audit.duplicate>0||audit.available!=audit.recorded)
                throw new InvalidOperationException("소속 뱅크의 위치·무결성이 불확실합니다. 뱅크 관리에서 복구·확인한 뒤 다시 시도하세요.");
            var linked=Linked(storage,documents,new[]{campaignId});
            if(linked.Count!=audit.recorded || linked.Count>2000)
                throw new InvalidOperationException("뱅크 소속 목록이 변경되었거나 허용 수를 초과했습니다.");
            var accounts=Accounts(documents);
            var archiveRoot=Path.Combine(Full(storage),"campaign-bank-removal-recovery");
            RejectLinks(archiveRoot);
            if(Under(archiveRoot,accounts)||Under(accounts,archiveRoot))
                throw new InvalidOperationException("복구본 경로가 원본 뱅크 경로와 겹칩니다.");
            var plan=new CampaignBankRemovalPlan {
                campaignId=campaignId, documentsRoot=Full(documents), files=new List<BankSnapshotFile>(),
                recoveryFolder=Path.Combine(archiveRoot,"recovery-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+
                    "-"+Guid.NewGuid().ToString("N")) };
            foreach(var entry in linked)
            {
                if(entry.campaignId!=campaignId || CampaignBankNames.PossibleBlizzardOriginal(entry.relative) ||
                    (CampaignBankNames.KnownOwner(entry.relative)!=null &&
                     CampaignBankNames.KnownOwner(entry.relative)!=campaignId))
                    throw new InvalidOperationException("다른 캠페인 또는 기본 뱅크는 삭제 범위에 넣지 않습니다.");
                string identity;
                plan.files.Add(CaptureBank(entry.path,entry.relative,out identity));
                plan.sourceIdentities.Add(entry.relative,identity);
            }
            string staging=plan.recoveryFolder+".staging-"+Guid.NewGuid().ToString("N");
            Storage.InstallWorkScope scope=null;
            try
            {
                scope=new Storage.InstallWorkScope(staging);
                foreach(var file in plan.files)
                {
                    string from=Resolve(accounts,file.relative);
                    string copy=Data.Under(staging,Path.Combine("files",file.relative));
                    BankSafety.CopyBankNew(from,copy,file,scope,null,plan.sourceIdentities[file.relative]);
                    Verify(from,file);
                }
                BankSafety.WriteScopedBankRecord(scope,Path.Combine(staging,"manifest.json"),
                    new BankUnlinkedArchive {createdUtc=DateTime.UtcNow.ToString("o"),
                        documentsRoot=plan.documentsRoot,files=plan.files});
                VerifyArchive(staging);
                plan.recoveryProof=BankSafety.PublishBankScope(scope,plan.recoveryFolder);scope=null;
                VerifyArchive(plan.recoveryFolder);
                return plan;
            }
            finally{BankSafety.CleanupBankScope(scope);}
        }
        public static void FinishCampaignRemoval(string storage,CampaignBankRemovalPlan plan
            )
        {
            if(plan==null||String.IsNullOrWhiteSpace(plan.campaignId)||
                plan.files==null||plan.files.Count>2000||plan.recoveryProof==null||
                plan.sourceIdentities.Count!=plan.files.Count)
                throw new InvalidDataException("삭제할 캠페인 뱅크 목록이 올바르지 않습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(BankPlaySafety.HasUnresolvedMove(storage))
                throw new InvalidOperationException("뱅크 이동 복구 대기 중에는 삭제를 중단합니다.");
            string recoveryRoot=Path.Combine(Full(storage),"campaign-bank-removal-recovery");
            if(!Under(Full(plan.recoveryFolder),recoveryRoot))
                throw new InvalidDataException("격납고 소유 복구본 경로가 아닙니다.");
            string manifestPath=Data.Under(plan.recoveryFolder,"manifest.json");
            var manifestMember=plan.recoveryProof.files["manifest.json"];
            var manifestProof=new MoveJournalWriter.JournalProof{sha=manifestMember.sha,identity=manifestMember.identity};
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
            var archive=VerifyArchive(plan.recoveryFolder);
            if(!String.Equals(Full(archive.documentsRoot),Full(plan.documentsRoot),Ignore) ||
               archive.files.Count!=plan.files.Count)
                throw new InvalidDataException("복구본 검증 기록이 바뀌었습니다.");
            var accounts=Accounts(plan.documentsRoot);
            MoveJournalWriter.JournalProof ownerProof;
            var records=LinksForUpdate(storage,out ownerProof);
            Action checkBoundary=()=>{
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(BankPlaySafety.HasUnresolvedMove(storage))
                    throw new IOException("뱅크 복구 기록이 변경되었습니다.");
                Library.RequireOptionalStateProof(LinkPath(storage),ownerProof);
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
            };
            var selected=records.Where(pair=>pair.Value==plan.campaignId)
                .Select(pair=>pair.Key).ToArray();
            var expected=new HashSet<string>(plan.files.Select(f=>f.relative),StringComparer.OrdinalIgnoreCase);
            if(selected.Length!=plan.files.Count||expected.Count!=plan.files.Count||
               selected.Any(relative=>!expected.Contains(relative)))
                throw new InvalidOperationException("삭제 전후 소유권 연결 목록이 바뀌었습니다.");
            foreach(var file in plan.files)
            {
                string owner;
                var saved=archive.files.SingleOrDefault(f=>f!=null &&
                    String.Equals(f.relative,file.relative,Ignore));
                if(saved==null||saved.bytes!=file.bytes||
                    !String.Equals(saved.sha256,file.sha256,Ignore)||
                    !records.TryGetValue(file.relative,out owner)||owner!=plan.campaignId||
                    CampaignBankNames.PossibleBlizzardOriginal(file.relative)||
                    (CampaignBankNames.KnownOwner(file.relative)!=null&&
                     CampaignBankNames.KnownOwner(file.relative)!=plan.campaignId))
                    throw new InvalidOperationException("삭제 직전 뱅크 소유권이 변경되었습니다.");
                string identity;
                var current=CaptureBank(Resolve(accounts,file.relative),file.relative,out identity);
                if(!plan.sourceIdentities.ContainsKey(file.relative)||identity!=plan.sourceIdentities[file.relative]||
                    current.bytes!=file.bytes||!String.Equals(current.sha256,file.sha256,Ignore))
                    throw new IOException("삭제할 뱅크의 실제 파일 또는 내용이 변경되었습니다: "+file.relative);
            }
            checkBoundary();
            var journal=BulkCleanupJournal.Begin(Data.Under(plan.recoveryFolder,"recycle-reports"),
                new {kind="campaign-bank",campaign=plan.campaignId,count=plan.files.Count});
            var attempted=new List<BankSnapshotFile>();
            var stagedPaths=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach(var file in plan.files)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string target=Resolve(accounts,file.relative);
                    checkBoundary();
                    string relative=Path.Combine("files",file.relative);
                    string copy=Data.Under(plan.recoveryFolder,relative);
                    var recoveryMember=plan.recoveryProof.files[relative];
                    using(var recoveryParents=new VerifiedRecycle.ParentPins(copy))
                    using(var pin=new FileStream(Data.IoPath(copy),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        BulkCleanup.VerifyArtifact(pin,file.bytes,file.sha256,recoveryMember.identity);
                        BulkCleanup.RecycleVerifiedArtifact(target,file.bytes,file.sha256,plan.sourceIdentities[file.relative],
                            journal,"campaign-bank",
                            beforeHandoff:(original,staged)=>{checkBoundary();recoveryParents.Verify();},
                            beforeStage:(original,staged)=>{checkBoundary();recoveryParents.Verify();stagedPaths.Add(file.relative,staged);attempted.Add(file);});
                    }
                }
                checkBoundary();
                VerifyArchive(plan.recoveryFolder);
                if(plan.files.Any(file=>Data.CheckedAttributes(Resolve(accounts,file.relative)).HasValue))
                    throw new IOException("정리 도중 원본 경로에 새 뱅크가 생성되었습니다.");
                checkBoundary();
                // Only remove links after every owned Bank was moved to recycle.
                foreach(var file in plan.files)records.Remove(file.relative);
                PublishLinks(storage,records,ownerProof);
            }
            catch(Exception error)
            {
                var restoreErrors=new List<string>();
                foreach(var file in attempted.AsEnumerable().Reverse())
                {
                    try
                    {
                        string target=Resolve(accounts,file.relative);
                        if(!Data.CheckedAttributes(target).HasValue)
                        {
                            ExternalCampaigns.RequireAllBankGameProcessesClosed();
                            string staged=stagedPaths[file.relative];
                            if(Data.CheckedAttributes(staged).HasValue)
                            {
                                using(var parents=new VerifiedRecycle.ParentPins(target))
                                using(var pin=BulkCleanup.OpenZipForRename(staged))
                                {
                                    BulkCleanup.VerifyArtifact(pin,file.bytes,file.sha256,plan.sourceIdentities[file.relative]);
                                    parents.Verify();
                                    if(Data.CheckedAttributes(target).HasValue)throw new IOException("원본 위치에 새 뱅크가 있습니다.");
                                    BulkCleanup.RenameVerifiedHandle(pin,target);
                                }
                            }
                            else
                            {
                                string relative=Path.Combine("files",file.relative);
                                string copy=Data.Under(plan.recoveryFolder,relative);
                                var saved=plan.recoveryProof.files[relative];
                                plan.sourceIdentities[file.relative]=BankSafety.CopyBankNew(copy,target,file,null,null,saved.identity);
                            }
                        }
                        Verify(target,file);
                    }
                    catch(Exception restoreError)
                    {restoreErrors.Add(file.relative+": "+restoreError.Message);}
                }
                try{journal.Record("failed",new {message=error.Message,restoreErrors});}
                catch(IOException){}catch(UnauthorizedAccessException){}
                if(restoreErrors.Count>0)
                    throw new IOException("뱅크 제거 중 문제가 발생했으며 일부 자동 복구가 실패했습니다. 복구본: "+
                        plan.recoveryFolder+" / "+String.Join("; ",restoreErrors),error);
                throw new IOException("뱅크 제거 중 문제가 발생해 이미 이동된 뱅크도 검증된 복구본에서 원위치로 복원했습니다. "+
                    "복구본: "+plan.recoveryFolder,error);
            }
            // A receipt failure after the owner commit must not trigger a
            // rollback that recreates files while leaving the owner links removed.
            journal.Record("complete",new {removed=attempted.Count});
        }
        // Explicit metadata-only correction of provably invalid name/owner
        // links. Do not silently reassign files or detach an active stash.
        internal static string[] MissingUnstashedLinks(string storage,string documents,string campaign)
        {
            var stash=BankPlacement.RepairLedgerMetadata(storage,documents);
            var stored=new HashSet<string>(stash.entries.Concat(stash.unavailable??new List<StashedBank>())
                .Select(e=>e.relative),StringComparer.OrdinalIgnoreCase);
            string accounts=Accounts(documents);
            return Links(storage).Where(pair=>pair.Value==campaign&&!stored.Contains(pair.Key)&&
                IsRecordedOwner(storage,pair.Key,campaign)&&!Data.CheckedAttributes(Resolve(accounts,pair.Key)).HasValue)
                .Select(pair=>pair.Key).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal static string[] InvalidLinksSafeToDetach(string storage,string documents,string campaign)
        {
            if(String.IsNullOrWhiteSpace(campaign)||BankPlaySafety.HasUnresolvedMove(storage))return new string[0];
            var stash=BankPlacement.RepairLedgerMetadata(storage,documents);
            var stored=new HashSet<string>(stash.entries.Concat(stash.unavailable??new List<StashedBank>()).Select(e=>e.relative),StringComparer.OrdinalIgnoreCase);
            var accounts=Accounts(documents);
            return Links(storage).Where(pair=>pair.Value==campaign&&!stored.Contains(pair.Key)&&
                (CampaignBankNames.PossibleBlizzardOriginal(pair.Key)||
                 (CampaignBankNames.KnownOwner(pair.Key)!=null&&CampaignBankNames.KnownOwner(pair.Key)!=campaign)))
                .Select(pair=>{Resolve(accounts,pair.Key);return pair.Key;})
                .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal static int DetachVerifiedInvalidLinks(string storage,string documents,string game,State approved,string[] chosen)
        {
            if(approved==null||chosen==null||chosen.Length==0)return 0;
            using(var gate=CcmTransitionGate.EnterBankRepair(storage,game,false))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(BankPlaySafety.HasUnresolvedMove(storage)||BankPlacement.HasGameRecoveryBoundary(storage))
                    throw new IOException("중단된 복구를 먼저 완료하세요.");
                string activePath=Data.Under(storage,"active.json");
                RejectLinks(activePath);
                using(var activePin=new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var active=Data.Read<State>(activePath);
                    if(active==null||active.active!=approved.active||active.versionKey!=approved.versionKey||
                        active.applyMode!=approved.applyMode||!String.Equals(active.gameRoot,Full(game),Ignore))
                        throw new IOException("적용 상태가 바뀌었습니다.");
                    MoveJournalWriter.JournalProof proof;
                    string file=LinkPath(storage);
                    byte[] original=Library.ReadProtectedStateBytes(file,64L*1024*1024,out proof);
                    if(proof==null)throw new IOException("뱅크 연결 원장을 찾을 수 없습니다.");
                    var records=Links(storage);
                    Library.RequireOptionalStateProof(file,proof);
                    string stashPath=BankPlacement.RecordedCleanupStatePath(storage);
                    var stashProof=Library.OptionalStateProof(stashPath);
                    var current=InvalidLinksSafeToDetach(storage,documents,active.active);
                    if(!current.SequenceEqual(chosen,StringComparer.OrdinalIgnoreCase))
                        throw new IOException("승인한 연결 목록이 바뀌었습니다.");
                    string folder=Path.Combine(Full(storage),"bank-stash","reconciled-history","invalid-links-"+Guid.NewGuid().ToString("N"));
                    RejectLinks(folder);Directory.CreateDirectory(folder);
                    var saved=Library.PublishProtectedStateBytes(Path.Combine(folder,"owner-links-before.json"),original,null);
                    if(saved.sha!=proof.sha)throw new IOException("기존 연결 원장 보존 실패.");
                    var receipt=Library.WriteBoundJson(Path.Combine(folder,"receipt.json"),new {
                        version=1,reason="user approved removal of provably incorrect owner links only",
                        campaign=active.active,detached=chosen,previousSha256=proof.sha,
                        recordedUtc=DateTime.UtcNow.ToString("o")},null);
                    Library.RequireOptionalStateProof(Path.Combine(folder,"owner-links-before.json"),saved);
                    Library.RequireOptionalStateProof(Path.Combine(folder,"receipt.json"),receipt);
                    if(!InvalidLinksSafeToDetach(storage,documents,active.active).SequenceEqual(chosen,StringComparer.OrdinalIgnoreCase))
                        throw new IOException("연결 정리 직전 상태가 바뀌었습니다.");
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    Library.RequireOptionalStateProof(stashPath,stashProof);
                    if(BankPlaySafety.HasUnresolvedMove(storage)||BankPlacement.HasGameRecoveryBoundary(storage))
                        throw new IOException("연결 정리 직전 새로운 복구 기록이 생겼습니다.");
                    foreach(string relative in chosen)records.Remove(relative);
                    PublishLinks(storage,records,proof);
                    gate.MarkVerifiedCommit();return chosen.Length;
                }
            }
        }

        /// <summary>Only explicitly user-chosen campaign IDs may be registered.</summary>
        public static void Connect(string storage, string documents,
            IEnumerable<string> relativePaths, string campaignId, IEnumerable<string> allowedIds)
        {
            // CASE20 isolated QA: registration writes only the copied owner registry;
            // it does not move, delete or overwrite any SC2Bank.
            if (String.IsNullOrWhiteSpace(campaignId) ||
                allowedIds == null || !allowedIds.Any(id =>
                    String.Equals(id, campaignId, StringComparison.Ordinal)))
                throw new InvalidOperationException("설치된 캠페인 중 연결 대상을 선택해야 합니다.");
            string accounts = Accounts(documents);
            var changes = relativePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (changes.Count == 0) throw new InvalidOperationException("연결할 뱅크를 선택해 주세요.");
            MoveJournalWriter.JournalProof proof;
            var records = LinksForUpdate(storage,out proof);
            foreach (string relative in changes)
            {
                if(CampaignBankNames.PossibleBlizzardOriginal(relative))
                    throw new InvalidOperationException("블리자드 기본 캠페인으로 추정되는 뱅크는 자동/수동 CCM 소유권에 연결하지 않습니다.");
                string path = Resolve(accounts, relative);
                var attributes=Data.CheckedAttributes(path);
                if (!attributes.HasValue || (attributes.Value&FileAttributes.Directory)!=0 || records.ContainsKey(relative))
                    throw new InvalidOperationException("소속이 확인되지 않은 현재 뱅크만 새로 연결할 수 있습니다.");
            }
            foreach (string relative in changes) records.Add(relative, campaignId);
            PublishLinks(storage,records,proof);
        }
        public static string Archive(string storage, string documents, string game,
            IEnumerable<string> selected
            )
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string accounts = Accounts(documents);
            string archiveRoot = ArchiveRoot(storage);
            if (Under(archiveRoot, accounts) || Under(accounts, archiveRoot) ||
                Under(archiveRoot, Full(game)))
                throw new InvalidDataException("보관소가 게임/뱅크 원본 폴더와 겹칩니다.");
            var records = Links(storage);
            var chosen = selected.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (chosen.Count == 0 || chosen.Count > 2000)
                throw new InvalidOperationException("미연결 뱅크를 1~2000개 선택해 주세요.");
            var entries = new List<BankSnapshotFile>();
            var identities=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string relative in chosen)
            {
                if(CampaignBankNames.PossibleBlizzardOriginal(relative))
                    throw new InvalidOperationException("블리자드 기본 뱅크는 보관/정리 대상에서 제외합니다.");
                string source = Resolve(accounts, relative);
                var attributes=Data.CheckedAttributes(source);
                if (records.ContainsKey(relative) || !attributes.HasValue || (attributes.Value&FileAttributes.Directory)!=0)
                    throw new InvalidOperationException("이미 연결됐거나 찾을 수 없는 뱅크는 보관하지 않습니다: " + relative);
                string identity;
                entries.Add(CaptureBank(source,relative,out identity));identities.Add(relative,identity);
            }
            string id = Guid.NewGuid().ToString("N");
            // Bank cleanup also needs a full pre-move copy of ALL accounts,
            // not just the selected files. Missing capacity aborts before move.
            BankPlacement.BackupAll(storage,documents,game);
            string staging = Path.Combine(archiveRoot, ".staging-" + id);
            string complete = Path.Combine(archiveRoot, "archived-" +
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + id);
            bool published = false;
            var removed = new List<BankSnapshotFile>();
            Storage.InstallWorkScope scope=null;
            try
            {
                scope=new Storage.InstallWorkScope(staging);
                foreach (var item in entries)
                {
                    string source = Resolve(accounts, item.relative);
                    string copy = Path.Combine(staging, "files", item.relative);
                    BankSafety.CopyBankNew(source,copy,item,scope,null,identities[item.relative]);
                    Verify(source, item);
                }
                BankSafety.WriteScopedBankRecord(scope,Path.Combine(staging, "manifest.json"), new BankUnlinkedArchive {
                    documentsRoot = Full(documents), createdUtc = DateTime.UtcNow.ToString("o"),
                    files = entries
                });
                VerifyArchive(staging);
                // Publish all safe copies first. A crash while removing an
                // original leaves a recoverable archive, never lost content.
                var archiveProof=BankSafety.PublishBankScope(scope,complete);scope=null;
                published = true;
                var manifestPath=Path.Combine(complete,"manifest.json");
                var manifest=archiveProof.files["manifest.json"];
                var manifestProof=new MoveJournalWriter.JournalProof{sha=manifest.sha,identity=manifest.identity};
                foreach (var item in entries)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    if (Links(storage).ContainsKey(item.relative))
                        throw new IOException("보관 도중 캠페인 연결이 추가돼 중단합니다.");
                    string source = Resolve(accounts, item.relative);
                    Verify(source, item);
                    string copy=Path.Combine(complete,"files",item.relative);
                    Storage.RemoveVerifiedRelocationSource(source,copy,item.sha256,()=>{
                        ExternalCampaigns.RequireAllBankGameProcessesClosed();
                        if(BankPlaySafety.HasUnresolvedMove(storage)||Links(storage).ContainsKey(item.relative))
                            throw new IOException("보관 도중 뱅크 복구 기록 또는 소유권이 변경됐습니다.");
                        MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
                    },identities[item.relative]);
                    removed.Add(item);
                }
                VerifyArchive(complete);
                return complete;
            }
            catch(Exception failure)
            {
                var restoreErrors=new List<string>();
                if (published)
                    foreach (var item in Enumerable.Reverse(removed))
                    {
                        try
                        {
                            string source=Resolve(accounts,item.relative);
                            string copy=Data.Under(complete,Path.Combine("files",item.relative));
                            if(!Data.CheckedAttributes(source).HasValue)
                                BankSafety.CopyBankNew(copy,source,item);
                            Verify(source,item);
                        }
                        catch(Exception restoreError){restoreErrors.Add(item.relative+": "+restoreError.Message);}
                    }
                if(restoreErrors.Count!=0)throw new IOException("보관 실패 후 일부 복원이 보류됐습니다. 복구본: "+complete+" / "+String.Join("; ",restoreErrors),failure);
                throw;
            }
            finally{BankSafety.CleanupBankScope(scope);}
        }
        static void Verify(string path, BankSnapshotFile item)
        {
            RejectLinks(path);
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue||(attributes.Value&FileAttributes.Directory)!=0||item.bytes<0)
                throw new IOException("뱅크 파일이 변경/손상됐습니다. 파일을 덮어쓰지 않습니다: "+item.relative);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(input);
                if(input.Length!=item.bytes||!String.Equals(Data.HashOpen(input,System.Threading.CancellationToken.None),item.sha256,Ignore))
                    throw new IOException("뱅크 파일이 변경/손상됐습니다. 파일을 덮어쓰지 않습니다: "+item.relative);
                parents.Verify();
            }
        }
        public static BankUnlinkedArchive VerifyArchive(string folder)
        {
            string path = Full(folder);
            RejectLinks(path);
            string manifest = Path.Combine(path, "manifest.json");
            var archive = Data.CheckedAttributes(manifest).HasValue ?
                Data.Read<BankUnlinkedArchive>(manifest) : null;
            if (archive == null || archive.files == null || archive.documentsRoot == null)
                throw new InvalidDataException("뱅크 정리 보관본의 기록이 없습니다.");
            if (archive.recorded != null) { VerifyRecordedArchive(path, archive); return archive; }
            string accounts = Accounts(archive.documentsRoot);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in archive.files)
            {
                if (item == null || !seen.Add(item.relative))
                    throw new InvalidDataException("보관 기록의 중복 뱅크 경로입니다.");
                Resolve(accounts, item.relative);
                string copy = Data.Under(path,Path.Combine("files",item.relative));
                if (!Under(copy, path))
                    throw new InvalidDataException("보관본 경로가 바깥으로 벗어납니다.");
                Verify(copy, item);
            }
            if (archive.owners != null)
            {
                foreach (var owner in archive.owners)
                    if (!seen.Contains(owner.Key) || String.IsNullOrWhiteSpace(owner.Value) ||
                        CampaignBankNames.PossibleBlizzardOriginal(owner.Key))
                        throw new InvalidDataException("보관본의 뱅크 소유권 기록이 파일 목록과 일치하지 않습니다.");
            }
            return archive;
        }
        /// <summary>Copies missing files back. Existing Banks are never overwritten.</summary>
        public static int Restore(string storage, string documents, string game, string folder)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string root = ArchiveRoot(storage), full = Full(folder);
            if (!Under(full, root) || !Path.GetFileName(full).StartsWith("archived-", Ignore))
                throw new InvalidDataException("격납고가 관리하는 미연결 뱅크 보관본만 복원합니다.");
            string manifestPath=Path.Combine(full,"manifest.json");
            var manifestProof=MoveJournalWriter.ReadProof(manifestPath);
            var archive = VerifyArchive(full);
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
            if (archive.recorded != null) return RestoreAllRecorded(storage, documents, game, full, archive);
            if (!String.Equals(Full(documents), Full(archive.documentsRoot), Ignore))
                throw new InvalidOperationException("다른 Windows 프로필의 뱅크는 자동 복원하지 않습니다.");
            string accounts = Accounts(documents);
            MoveJournalWriter.JournalProof ownerProof;
            var ownerRecords = LinksForUpdate(storage,out ownerProof);
            if (archive.owners != null)
                foreach (var pair in archive.owners)
                {
                    string existingOwner;
                    if (ownerRecords.TryGetValue(pair.Key, out existingOwner) && existingOwner != pair.Value)
                        throw new InvalidOperationException("복원할 뱅크에 다른 캠페인 소유권이 연결되어 있어 덮어쓰지 않습니다: " + pair.Key);
                }
            var missing = new List<BankSnapshotFile>();
            foreach (var item in archive.files)
            {
                string dest = Resolve(accounts, item.relative);
                if (Data.CheckedAttributes(dest).HasValue) Verify(dest, item);
                else missing.Add(item);
            }
            var restored = new List<BankSafety.RestoredBank>();
            try
            {
                foreach (var item in missing)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string target = Resolve(accounts, item.relative);
                    if (Data.CheckedAttributes(target).HasValue) throw new IOException("복구 대상이 이미 생성됐습니다.");
                    string copy = Data.Under(full,Path.Combine("files",item.relative));
                    restored.Add(BankSafety.RestoreBankNew(copy,target,item,()=>
                        MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof)));
                }
                foreach(var record in restored)BankSafety.VerifyRestoredBank(record);
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(manifestPath),manifestProof);
                if (archive.owners != null)
                {
                    foreach (var pair in archive.owners) ownerRecords[pair.Key] = pair.Value;
                    PublishLinks(storage,ownerRecords,ownerProof);
                }
                return restored.Count;
            }
            catch(Exception failure)
            {
                BankSafety.RollbackRestoredBanks(restored,failure);
                throw;
            }
        }
    }
}
