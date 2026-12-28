using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    public sealed class BankSnapshotFile
    {
        public string relative { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        // Optional for backward compatibility. The path alone is not proof
        // that an old snapshot belonged to today's linked campaign.
        public string owner { get; set; }
    }
    public sealed class BankSnapshot
    {
        // False on old self-contained snapshots. New checkpoints reference
        // immutable content-addressed files shared by multiple checkpoints.
        public bool pooled { get; set; }
        public long newlyStoredBytes { get; set; }
        public int reusedFiles { get; set; }
        public string createdUtc { get; set; }
        public string documentsRoot { get; set; }
        public string gameRoot { get; set; }
        public string fromCampaign { get; set; }
        public string toCampaign { get; set; }
        // Prior checkpoints omit scope. Keep those for explicit legacy recovery.
        public string scope { get; set; }
        public List<string> bankDirectories { get; set; }
        public List<BankSnapshotFile> files { get; set; }
    }
    public sealed class BankBackupPreference
    {
        public bool enabled { get; set; }
    }
    public sealed class BankInventory
    {
        public int profiles { get; set; }
        public int files { get; set; }
        public long bytes { get; set; }
        public long freeBytes { get; set; }
    }
    /// <summary>
    /// CASE20 non-destructive Bank checkpoints. No automatic bank moves or
    /// overwrites. No reads outside Documents/StarCraft II/Accounts/*/*/Banks.
    /// Snapshots are immutable GUID folders outside game/account directories.
    /// </summary>
    public static class BankSafety
    {
        const long MaxSnapshotBytes = 8L * 1024 * 1024 * 1024;
        const int MaxSnapshotFiles = 50000;
        static readonly StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;
        static string Full(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidDataException("뱅크 경로는 전체 경로여야 합니다.");
            string full = Data.DisplayPath(Data.IoPath(path));
            return String.Equals(full, Path.GetPathRoot(full), PathComparison)
                ? full : full.TrimEnd(Path.DirectorySeparatorChar);
        }
        static bool Under(string path, string parent)
        {
            return path.StartsWith(parent.TrimEnd('\\') + "\\", PathComparison);
        }
        static void NoLinks(string path)
        {
            string current = Full(path);
            while (!String.IsNullOrEmpty(current))
            {
                Data.CheckedAttributes(current);
                string parent = Path.GetDirectoryName(current);
                if (String.IsNullOrEmpty(parent) || String.Equals(parent, current, PathComparison)) break;
                current = parent;
            }
        }
        static string Accounts(string documents)
        {
            string path = Path.Combine(Full(documents), "StarCraft II", "Accounts");
            NoLinks(path);
            return path;
        }
        static List<string> Roots(string accounts)
        {
            var result = new List<string>();
            if (!Directory.Exists(accounts)) return result;
            foreach (string account in Directory.GetDirectories(accounts))
            {
                NoLinks(account);
                foreach (string profile in Directory.GetDirectories(account))
                {
                    NoLinks(profile);
                    string banks = Path.Combine(profile, "Banks");
                    if (!Directory.Exists(banks)) continue;
                    NoLinks(banks);
                    result.Add(banks);
                }
            }
            return result.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        static void Files(string directory, List<string> found)
        {
            NoLinks(directory);
            foreach (string path in Directory.GetFileSystemEntries(directory))
            {
                NoLinks(path);
                if (Directory.Exists(path)) Files(path, found);
                else if (File.Exists(path)) found.Add(path);
                else throw new IOException("뱅크 항목의 유형을 확인할 수 없습니다: " + path);
            }
        }
        static string Relative(string accounts, string file)
        {
            string full = Full(file);
            if (!Under(full, accounts)) throw new InvalidDataException("뱅크 경로가 허용된 계정 영역 밖입니다.");
            string relative = full.Substring(accounts.Length + 1);
            string[] segments = relative.Split('\\');
            if (segments.Length < 4 || segments[0].Length == 0 || segments[1].Length == 0 ||
                !String.Equals(segments[2], "Banks", StringComparison.OrdinalIgnoreCase) ||
                segments.Any(p => p == "." || p == ".." || p.Length == 0))
                throw new InvalidDataException("지원하지 않는 계정 뱅크 상대 경로입니다.");
            return relative;
        }
        static string Archive(string storage)
        {
            string root = Path.Combine(Full(storage), "bank-snapshots");
            NoLinks(root);
            return root;
        }
        static string ObjectPath(string archive, string sha)
        {
            if (String.IsNullOrWhiteSpace(sha) || sha.Length != 64 ||
                sha.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("뱅크 백업 객체의 해시가 올바르지 않습니다.");
            string hex = sha.ToLowerInvariant();
            return Path.Combine(archive, "objects", hex.Substring(0, 2), hex + ".bank");
        }
        static string SourceOf(string folder, BankSnapshot snapshot, BankSnapshotFile entry)
        {
            string source = snapshot.pooled
                ? ObjectPath(Path.GetDirectoryName(folder), entry.sha256)
                : Data.Under(folder,Path.Combine("data",entry.relative));
            if (!Under(source, snapshot.pooled ? Path.Combine(Path.GetDirectoryName(folder), "objects") : folder))
                throw new InvalidDataException("뱅크 백업 객체가 보관소 밖입니다.");
            NoLinks(source);
            return source;
        }
        static void VerifyObject(string file, long bytes, string sha)
        {
            NoLinks(file);
            var attributes=Data.CheckedAttributes(file);
            if(!attributes.HasValue||(attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("뱅크 백업 SHA-256 불일치: "+file);
            using(var parents=new VerifiedRecycle.ParentPins(file))
            using(var input=new FileStream(Data.IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(input);
                if(input.Length!=bytes||!String.Equals(Data.HashOpen(input,System.Threading.CancellationToken.None),sha,PathComparison))
                    throw new InvalidDataException("뱅크 백업 SHA-256 불일치: "+file);
                parents.Verify();
            }
        }
        // All new checkpoint files are written and identified through the
        // same handle. Preserve source timestamps (including last write)
        // without reopening a possibly substituted staging pathname.
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle file,out long creation,out long access,out long write);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle file,ref long creation,ref long access,ref long write);
        internal static string CopyBankNew(string source,string destination,BankSnapshotFile expected,
            Storage.InstallWorkScope scope=null,Action beforePublish=null,string sourceIdentity=null)
        {
            NoLinks(source);NoLinks(destination);
            if(scope!=null)scope.PrepareParent(destination);
            else Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            string temporary=scope!=null?destination:Path.Combine(Path.GetDirectoryName(destination),".hangar-bank-"+Guid.NewGuid().ToString("N")+".partial");
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var parents=new VerifiedRecycle.ParentPins(destination))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=BulkCleanup.CreateDownloadStaging(temporary))
            {
                bool retained=false;
                try
                {
                    string identity=BulkCleanup.FileIdentity(input);
                    if(sourceIdentity!=null&&identity!=sourceIdentity)
                        throw new IOException("뱅크 복사 원본의 물리 식별 정보가 변경되었습니다.");
                    long creation,access,write;
                    if(!GetFileTime(input.SafeFileHandle,out creation,out access,out write))
                        throw new IOException("뱅크 원본 시간 정보를 읽지 못했습니다.");
                    if(input.Length!=expected.bytes)throw new IOException("뱅크 복사 원본 길이가 변경되었습니다.");
                    input.CopyTo(output,128*1024);output.Flush(true);output.Position=0;
                    if(output.Length!=expected.bytes||!String.Equals(Data.HashOpen(output,System.Threading.CancellationToken.None),expected.sha256,PathComparison))
                        throw new IOException("뱅크 복사본의 SHA-256이 일치하지 않습니다.");
                    if(!SetFileTime(output.SafeFileHandle,ref creation,ref access,ref write))
                        throw new IOException("뱅크 복사본 시간 정보를 보존하지 못했습니다.");
                    sourceParents.Verify();parents.Verify();
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    if(beforePublish!=null)beforePublish();
                    sourceParents.Verify();parents.Verify();
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    if(scope!=null)
                    {
                        scope.RecordOpen(destination,output,expected.sha256.ToLowerInvariant());
                        retained=true;
                    }
                    else
                    {
                        if(Data.CheckedAttributes(destination).HasValue)throw new IOException("뱅크 복사 대상이 이미 있습니다.");
                        BulkCleanup.RenameVerifiedHandle(output,destination);retained=true;
                    }
                    return BulkCleanup.FileIdentity(output);
                }
                finally
                {
                    if(!retained)try{BulkCleanup.DiscardDownloadStaging(output);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        internal static void WriteScopedBankRecord(Storage.InstallWorkScope scope,string path,object record)
        {
            scope.WriteRecord(path,record);
        }
        internal static Storage.InstallShapeProof PublishBankScope(Storage.InstallWorkScope scope,string destination)
        {
            var proof=scope.CaptureRecordedTree();
            scope.Dispose();
            return Storage.MoveRecordedInstallShape(proof.root,destination,proof.hash,proof);
        }
        internal static void CleanupBankScope(Storage.InstallWorkScope scope)
        {
            if(scope==null)return;
            try{scope.Cleanup();}
            catch(IOException){Console.Error.WriteLine("Unverified Bank preparation retained: "+scope.Root);}
            catch(UnauthorizedAccessException){Console.Error.WriteLine("Unverified Bank preparation retained: "+scope.Root);}
            finally{scope.Dispose();}
        }
        internal sealed class RestoredBank
        {
            internal string Source,Target,Identity;
            internal BankSnapshotFile Entry;
        }
        internal static RestoredBank RestoreBankNew(string source,string target,BankSnapshotFile item,Action beforePublish=null)
        {
            return new RestoredBank{Source=source,Target=target,Entry=item,
                Identity=CopyBankNew(source,target,item,null,beforePublish)};
        }
        internal static void VerifyRestoredBank(RestoredBank record)
        {
            NoLinks(record.Target);
            using(var parents=new VerifiedRecycle.ParentPins(record.Target))
            using(var input=new FileStream(Data.IoPath(record.Target),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(BulkCleanup.FileIdentity(input)!=record.Identity||input.Length!=record.Entry.bytes||
                    !String.Equals(Data.HashOpen(input,System.Threading.CancellationToken.None),record.Entry.sha256,PathComparison))
                    throw new IOException("복원한 뱅크가 외부에서 변경되었습니다. 현재 파일을 보존합니다: "+record.Entry.relative);
                parents.Verify();
            }
        }
        internal static void RollbackRestoredBanks(IEnumerable<RestoredBank> restored,Exception failure)
        {
            var errors=new List<string>();
            foreach(var record in restored.Reverse())
                try
                {
                    if(!Data.CheckedAttributes(record.Target).HasValue)continue;
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    // A restored file is removable only if the very same
                    // file object still exists AND its recovery copy is intact.
                    Storage.RemoveVerifiedRelocationSource(record.Target,record.Source,
                        record.Entry.sha256.ToLowerInvariant(),ExternalCampaigns.RequireAllBankGameProcessesClosed,record.Identity);
                }
                catch(Exception error){errors.Add(record.Entry.relative+": "+error.Message);}
            if(errors.Count!=0)
                throw new IOException("뱅크 복원 중 변경되었거나 안전하게 정리할 수 없는 자료를 보존했습니다: "+String.Join("; ",errors),failure);
        }
        internal static T ReadBankPreference<T>(string file,out MoveJournalWriter.JournalProof proof) where T:class
        {
            NoLinks(file);
            proof=null;
            var attributes=Data.CheckedAttributes(file);
            if(!attributes.HasValue)return null;
            if((attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("뱅크 백업 설정 위치에 파일 대신 폴더가 있습니다.");
            using(var parents=new VerifiedRecycle.ParentPins(file))
            using(var input=new FileStream(Data.IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string identity=BulkCleanup.FileIdentity(input);
                string sha=Data.HashOpen(input,System.Threading.CancellationToken.None);
                input.Position=0;
                using(var reader=new StreamReader(input,System.Text.Encoding.UTF8,true,4096,true))
                {
                    var preference=Data.Json.Deserialize<T>(reader.ReadToEnd());
                    if(preference==null)throw new InvalidDataException("뱅크 백업 설정 기록이 올바르지 않습니다.");
                    parents.Verify();proof=new MoveJournalWriter.JournalProof{identity=identity,sha=sha};return preference;
                }
            }
        }
        public static bool Enabled(string storage)
        {
            MoveJournalWriter.JournalProof proof;
            var preference=ReadBankPreference<BankBackupPreference>(Path.Combine(Full(storage),"bank-backup-options.json"),out proof);
            return preference!=null&&preference.enabled;
        }
        internal static void WriteBankPreference(string file,object value)
        {
            NoLinks(file);
            var proof=Data.CheckedAttributes(file).HasValue?MoveJournalWriter.ReadProof(file):null;
            WriteBankPreference(file,value,proof);
        }
        internal static void WriteBankPreference(string file,object value,MoveJournalWriter.JournalProof proof)
        {
            NoLinks(file);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(file)));
            Library.PublishProtectedStateBytes(file,new System.Text.UTF8Encoding(false,true).GetBytes(
                Data.Json.Serialize(value)),proof);
        }
        public static void Configure(string storage, bool enabled)
        {
            WriteBankPreference(Path.Combine(Full(storage),"bank-backup-options.json"),new BankBackupPreference{enabled=enabled});
        }
        public static BankInventory Inspect(string storage, string documents, string gameRoot,
            IEnumerable<string> ccmCampaignIds = null)
        {
            // Read-only preflight: only explicitly linked CCM Banks count.
            // Unlinked, vanilla SC2 and non-CCM Banks are NOT backup targets.
            ValidateLocations(storage, documents, gameRoot);
            var found = CcmBankScope.Linked(storage, documents, ccmCampaignIds);
            long total = 0;
            foreach (var file in found) total = checked(total + file.bytes);
            string archive = Archive(storage);
            return new BankInventory {
                profiles = found.Select(f => Path.GetDirectoryName(
                    Path.GetDirectoryName(f.path))).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                files = found.Count, bytes = total,
                freeBytes = new DriveInfo(Path.GetPathRoot(archive)).AvailableFreeSpace
            };
        }
        static void ValidateLocations(string storage, string documents, string game)
        {
            string archive = Archive(storage);
            string accounts = Accounts(documents);
            string gameRoot = Full(game);
            if (Under(archive, accounts) || Under(accounts, archive) ||
                Under(archive, gameRoot) || String.Equals(archive, gameRoot, PathComparison))
                throw new InvalidDataException("뱅크 백업 폴더가 게임·계정 폴더와 겹칩니다. 별도 보관소를 지정하세요.");
        }
        public static BankSnapshot Read(string snapshotFolder)
        {
            return Data.Read<BankSnapshot>(Path.Combine(Full(snapshotFolder), "snapshot.json"));
        }
        // Locate only a byte-exact source for an already recorded stash entry.
        // Content-addressed objects and legacy checkpoint data are data, not
        // authority to invent a missing hash or transfer another owner's file.
        internal static string FindExactBankBackup(string storage,string documents,StashedBank entry)
        {
            if(entry==null||entry.bytes<=0)return null;
            string archive=Archive(storage);
            string pooled=ObjectPath(archive,entry.sha256);
            if(File.Exists(pooled))
            {
                try {VerifyObject(pooled,entry.bytes,entry.sha256);return pooled;}
                catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
            }
            if(!Directory.Exists(archive))return null;
            foreach(string folder in Directory.GetDirectories(archive,"checkpoint-*")
                .OrderByDescending(x=>x,StringComparer.OrdinalIgnoreCase).Take(256))
            {
                try
                {
                    NoLinks(folder);
                    string marker=Path.Combine(folder,"snapshot.json");
                    MoveJournalWriter.JournalProof proof;
                    var snapshot=Library.ReadBoundJson<BankSnapshot>(marker,64L*1024*1024,out proof);
                    if(proof==null||snapshot==null||snapshot.files==null||
                        !String.Equals(Full(snapshot.documentsRoot),Full(documents),PathComparison))continue;
                    var matches=snapshot.files.Where(x=>x!=null&&String.Equals(x.relative,entry.relative,PathComparison)&&
                        x.bytes==entry.bytes&&String.Equals(x.sha256,entry.sha256,PathComparison)).ToArray();
                    if(matches.Length!=1)continue;
                    string source=SourceOf(folder,snapshot,matches[0]);
                    VerifyObject(source,entry.bytes,entry.sha256);
                    Library.RequireOptionalStateProof(marker,proof);
                    return source;
                }
                catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
                catch(ArgumentException){}catch(InvalidOperationException){}
            }
            return null;
        }

        internal sealed class MissingCampaignSnapshot
        {
            internal string folder,createdUtc,campaign;
            internal MoveJournalWriter.JournalProof proof;
            internal BankSnapshotFile[] files;
        }
        static bool SnapshotOwnerMatches(BankSnapshotFile entry,string campaign)
        {
            if(entry==null||String.IsNullOrWhiteSpace(campaign)||
                CampaignBankNames.PossibleBlizzardOriginal(entry.relative))return false;
            string known=CampaignBankNames.KnownOwner(entry.relative);
            if(known!=null&&known!=campaign)return false;
            // Old checkpoints lack per-file owner. Only the established
            // campaign-specific filename rule plus an explicit current link
            // can qualify those for the dated-backup offer.
            return String.IsNullOrWhiteSpace(entry.owner)?known==campaign:entry.owner==campaign;
        }
        // Suggest a dated, verified backup containing the missing paths of
        // this campaign only. Different historical versions require approval;
        // a timestamp does not prove which game progress the user wants.
        internal static MissingCampaignSnapshot FindMissingCampaignSnapshot(string storage,string documents,string campaign)
        {
            var missing=new HashSet<string>(UnlinkedBanks.MissingUnstashedLinks(storage,documents,campaign),StringComparer.OrdinalIgnoreCase);
            if(missing.Count==0)return null;
            string archive=Archive(storage);
            if(!Directory.Exists(archive))return null;
            foreach(string folder in Directory.GetDirectories(archive,"checkpoint-*")
                .OrderByDescending(x=>x,StringComparer.OrdinalIgnoreCase).Take(256))
            {
                try
                {
                    NoLinks(folder);
                    string marker=Path.Combine(folder,"snapshot.json");
                    MoveJournalWriter.JournalProof proof;
                    var snapshot=Library.ReadBoundJson<BankSnapshot>(marker,64L*1024*1024,out proof);
                    if(proof==null||snapshot==null||snapshot.scope!="linked-ccm-only-v1"||snapshot.files==null||
                        !String.Equals(Full(snapshot.documentsRoot),Full(documents),PathComparison))continue;
                    if(snapshot.files.Any(x=>x==null)||snapshot.files.Select(x=>x.relative).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=snapshot.files.Count)continue;
                    var selected=snapshot.files.Where(x=>missing.Contains(x.relative)&&x.bytes>0&&SnapshotOwnerMatches(x,campaign)).ToArray();
                    if(selected.Length==0)continue;
                    foreach(var entry in selected)
                    {
                        Relative(Accounts(documents),Data.Under(Accounts(documents),entry.relative));
                        VerifyObject(SourceOf(folder,snapshot,entry),entry.bytes,entry.sha256);
                    }
                    Library.RequireOptionalStateProof(marker,proof);
                    return new MissingCampaignSnapshot{folder=folder,createdUtc=snapshot.createdUtc,
                        campaign=campaign,proof=proof,files=selected};
                }
                catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
                catch(ArgumentException){}catch(InvalidOperationException){}
            }
            return null;
        }
        internal static int RestoreApprovedMissingCampaignSnapshot(string storage,string documents,string game,State approved,MissingCampaignSnapshot plan)
        {
            if(approved==null||plan==null||plan.campaign!=approved.active)throw new IOException("복구 승인 대상이 없습니다.");
            if(approved.applyMode==CampaignApplyMode.CcmFull)throw new IOException("완전 CCM 방식은 과거 백업 자동 복원을 지원하지 않습니다.");
            if(plan.files==null||plan.files.Length==0||plan.proof==null)
                throw new InvalidDataException("검증된 복구 대상이 없습니다.");
            using(var gate=CcmTransitionGate.EnterBankRepair(storage,game,false))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                ValidateLocations(storage,documents,game);
                if(BankPlaySafety.HasUnresolvedMove(storage)||BankPlacement.HasGameRecoveryBoundary(storage))
                    throw new IOException("중단된 복구가 먼저 필요합니다.");
                string folder=Full(plan.folder);
                if(!Under(folder,Archive(storage))||!Path.GetFileName(folder).StartsWith("checkpoint-",StringComparison.Ordinal))
                    throw new IOException("격납고 백업 범위 밖입니다.");
                string activePath=Data.Under(storage,"active.json"),registry=Data.Under(storage,"bank-owner-links.json"),
                    marker=Path.Combine(folder,"snapshot.json"),stashPath=BankPlacement.RecordedCleanupStatePath(storage);
                NoLinks(activePath);NoLinks(registry);NoLinks(marker);
                using(var activeParents=new VerifiedRecycle.ParentPins(activePath))
                using(var registryParents=new VerifiedRecycle.ParentPins(registry))
                using(var manifestParents=new VerifiedRecycle.ParentPins(marker))
                using(var activePin=new FileStream(Data.IoPath(activePath),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var ownerPin=new FileStream(Data.IoPath(registry),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var manifestPin=new FileStream(Data.IoPath(marker),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var active=Data.Read<State>(activePath);
                    if(active==null||active.active!=approved.active||active.versionKey!=approved.versionKey||
                        active.applyMode!=approved.applyMode||!String.Equals(Full(active.gameRoot),Full(game),PathComparison))
                        throw new IOException("복구 승인 후 적용 상태가 바뀌었습니다.");
                    Library.RequireOptionalStateProof(marker,plan.proof);
                    var snapshot=Read(folder);
                    if(snapshot==null||snapshot.scope!="linked-ccm-only-v1"||
                        !String.Equals(Full(snapshot.documentsRoot),Full(documents),PathComparison))
                        throw new IOException("다른 프로필 또는 과거 전체 백업은 자동 선택하지 않습니다.");
                    var missing=new HashSet<string>(UnlinkedBanks.MissingUnstashedLinks(storage,documents,active.active),StringComparer.OrdinalIgnoreCase);
                    var stashProof=Library.OptionalStateProof(stashPath);
                    if(!missing.SetEquals(UnlinkedBanks.MissingUnstashedLinks(storage,documents,active.active)))
                        throw new IOException("검사 중 보관 기록이 변경되었습니다.");
                    string accounts=Accounts(documents);
                    foreach(var entry in plan.files)
                    {
                        if(entry==null||entry.bytes<=0||!missing.Contains(entry.relative)||
                            snapshot.files.Count(x=>x!=null&&x.relative==entry.relative&&x.sha256==entry.sha256&&x.bytes==entry.bytes&&
                                x.owner==entry.owner&&SnapshotOwnerMatches(x,active.active))!=1)
                            throw new IOException("복원 대상이나 백업 기록이 바뀌었습니다.");
                        VerifyObject(SourceOf(folder,snapshot,entry),entry.bytes,entry.sha256);
                        string dest=Data.Under(accounts,entry.relative);
                        var parts=entry.relative.Split('\\');
                        if(parts.Length<4||!Directory.Exists(Path.Combine(accounts,parts[0],parts[1])))
                            throw new IOException("기존 게임 계정 폴더를 찾을 수 없습니다.");
                        Relative(accounts,dest);NoLinks(dest);
                    }
                    var created=new List<RestoredBank>();
                    try
                    {
                        foreach(var entry in plan.files)
                        {
                            string dest=Data.Under(accounts,entry.relative);
                            created.Add(RestoreBankNew(SourceOf(folder,snapshot,entry),dest,entry,()=>{
                                activeParents.Verify();registryParents.Verify();manifestParents.Verify();
                                Library.RequireOptionalStateProof(stashPath,stashProof);
                                Library.RequireOptionalStateProof(marker,plan.proof);
                                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                                if(BankPlaySafety.HasUnresolvedMove(storage)||BankPlacement.HasGameRecoveryBoundary(storage)||
                                    !UnlinkedBanks.IsRecordedOwner(storage,entry.relative,active.active))
                                    throw new IOException("복구 직전 소유권 또는 적용 상태가 바뀌었습니다.");
                            }));
                        }
                        foreach(var result in created)VerifyRestoredBank(result);
                        gate.MarkVerifiedCommit();return created.Count;
                    }
                    catch(Exception failure){RollbackRestoredBanks(created,failure);throw;}
                }
            }
        }

        public static string Latest(string storage)
        {
            string archive = Archive(storage);
            if (!Directory.Exists(archive)) return null;
            return Directory.GetDirectories(archive, "checkpoint-*")
                .OrderByDescending(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(p => File.Exists(Path.Combine(p, "snapshot.json")));
        }
        public static void Verify(string snapshotFolder)
        {
            string folder = Full(snapshotFolder);
            NoLinks(folder);
            string path=Path.Combine(folder,"snapshot.json");
            NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(pin);
                VerifySnapshot(folder,Read(folder));parents.Verify();
            }
        }
        static void VerifySnapshot(string folder,BankSnapshot manifest)
        {
            if (manifest == null || manifest.files == null || manifest.bankDirectories == null)
                throw new InvalidDataException("뱅크 백업 기록이 불완전합니다.");
            string accounts = Accounts(manifest.documentsRoot);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var verifiedPoolObjects = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in manifest.files)
            {
                if (entry == null || String.IsNullOrWhiteSpace(entry.relative) ||
                    !seen.Add(entry.relative))
                    throw new InvalidDataException("뱅크 백업 경로가 중복·누락됐습니다.");
                string dest = Data.Under(accounts,entry.relative);
                Relative(accounts, dest);
                string source = SourceOf(folder, manifest, entry);
                if (entry.bytes < 0) throw new InvalidDataException("뱅크 백업 크기가 올바르지 않습니다.");
                long earlierLength;
                if (manifest.pooled &&
                    verifiedPoolObjects.TryGetValue(entry.sha256, out earlierLength))
                {
                    if (earlierLength != entry.bytes)
                        throw new InvalidDataException("동일 해시로 기록된 뱅크 길이가 다릅니다.");
                }
                else
                {
                    VerifyObject(source, entry.bytes, entry.sha256);
                    if (manifest.pooled) verifiedPoolObjects.Add(entry.sha256, entry.bytes);
                }
            }
        }
        /// <summary>
        /// Copies Bank folders after SC2 has closed and before a CCM transition.
        /// Never deletes, renames, relocates or edits the source Banks.
        /// A partial staging checkpoint is discarded; a finished checkpoint is
        /// committed by a single directory rename on the same volume.
        /// </summary>
        public static string Take(string storage, string documents, string gameRoot,
            string fromCampaign, string toCampaign,
            Action<WorkProgress> progress = null
            ,
            IEnumerable<string> ccmCampaignIds = null)
        {
            if(BankPlacement.HasPendingRepair(storage))
                throw new IOException("중단된 뱅크 복원 기록을 먼저 확인해 주세요.");
            ValidateLocations(storage, documents, gameRoot);
            string accounts = Accounts(documents);
            var allowedIds = (ccmCampaignIds ?? Enumerable.Empty<string>()).ToArray();
            var selected = CcmBankScope.Linked(storage, documents, allowedIds);
            // Fail closed: do not fall back to every SC2 Bank if no CCM Bank
            // has a verified manual connection.
            if (selected.Count == 0) return null;
            // A linked Bank can be written by any installed SC2 process.
            // Empty/unlinked inventories remain a harmless no-op while the
            // game is running, but a real checkpoint requires every switcher
            // and game process to be closed.
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var paths = selected.Select(f => f.path).OrderBy(p => p,
                StringComparer.OrdinalIgnoreCase).ToList();
            var capturedOwners=selected.ToDictionary(f=>f.path,f=>f.campaignId,StringComparer.OrdinalIgnoreCase);
            if (paths.Count > MaxSnapshotFiles)
                throw new IOException("뱅크 파일이 5만 개를 초과합니다. 원본은 그대로이며, 안전 백업 대상 범위를 확인해 주세요.");
            long total = 0;
            var sourceBaseline = new Dictionary<string, BankSnapshotFile>(StringComparer.OrdinalIgnoreCase);
            var selectedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                NoLinks(path);
                string relative = Relative(accounts, path);
                selectedRoots.Add(Path.Combine(accounts,String.Join("\\",relative.Split('\\').Take(3))));
                long size = new FileInfo(path).Length;
                sourceBaseline[path] = new BankSnapshotFile {
                    relative = relative, bytes = size, sha256 = Data.Hash(path),owner=capturedOwners[path]
                };
                total = checked(total + size);
                if (total > MaxSnapshotBytes)
                    throw new IOException("뱅크 합계가 8GB를 초과합니다. 백업 용량을 확인하기 전에는 전환하지 않습니다.");
            }
            // Keep the original root validation, but avoid comparing every
            // bank path against every account/profile root.
            var roots = Roots(accounts).Where(selectedRoots.Contains).ToList();
            string archive = Archive(storage);
            Directory.CreateDirectory(archive);
            // All accounts are still inventoried and SHA-256 checked, but
            // unchanged content is never copied again. Identical content in
            // different accounts also shares one immutable object.
            var newObjects = new Dictionary<string, BankSnapshotFile>(StringComparer.OrdinalIgnoreCase);
            var verifiedOldObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long needed = 0;
            int reused = 0;
            foreach (var source in sourceBaseline.Values)
            {
                string objectPath = ObjectPath(archive, source.sha256);
                if (File.Exists(objectPath))
                {
                    if (verifiedOldObjects.Add(source.sha256))
                        VerifyObject(objectPath, source.bytes, source.sha256);
                    reused++;
                }
                else if (!newObjects.ContainsKey(source.sha256))
                {
                    newObjects.Add(source.sha256, source);
                    needed = checked(needed + source.bytes);
                }
                else reused++;
            }
            // Do not start a large first-time copy if there isn't enough
            // disk space for the new unique contents and a reserve.
            long free = new DriveInfo(Path.GetPathRoot(archive)).AvailableFreeSpace;
            long reserve = Math.Max(64L * 1024 * 1024, needed / 10);
            if (needed > free - reserve)
                throw new IOException("뱅크 백업 저장 공간이 부족합니다. 원본을 옮기지 않았습니다. 필요 공간: " +
                    (needed / (1024 * 1024)) + "MB, 사용 가능: " +
                    (free / (1024 * 1024)) + "MB.");
            string token = Guid.NewGuid().ToString("N");
            string stage = Path.Combine(archive, ".staging-" + token);
            string final = Path.Combine(archive, "checkpoint-" +
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + token);
            var manifest = new BankSnapshot {
                pooled = true, scope = "linked-ccm-only-v1",
                newlyStoredBytes = needed, reusedFiles = reused,
                createdUtc = DateTime.UtcNow.ToString("o"), documentsRoot = Full(documents),
                gameRoot = Full(gameRoot), fromCampaign = fromCampaign ?? "(base)",
                toCampaign = toCampaign ?? "(base)",
                bankDirectories = roots.Select(p => p.Substring(accounts.Length + 1)).ToList(),
                files = new List<BankSnapshotFile>()
            };
            Storage.InstallWorkScope objectScope=null,checkpointScope=null;
            try
            {
                objectScope=new Storage.InstallWorkScope(stage);
                long done = 0;
                int count = 0;
                var verifiedDuringCopy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string relative = Relative(accounts, path);
                    NoLinks(path);
                    BankSnapshotFile original = sourceBaseline[path];
                    long size = original.bytes;
                    string before = original.sha256;
                    if (new FileInfo(path).Length != size)
                        throw new IOException("백업 전에 뱅크가 외부에서 변경됐습니다: " + relative);
                    string blob = ObjectPath(archive, before);
                    if (!File.Exists(blob))
                    {
                        string target = Path.Combine(stage, "new-objects", before + ".bank");
                        if (!Data.CheckedAttributes(target).HasValue)
                        {
                            // The independent staged digest checks the exact
                            // bytes copied against the baseline. Pin the input
                            // during this copy instead of hashing it in a
                            // separate pass immediately before reopening it.
                            CopyBankNew(path,target,original,objectScope);
                        }
                        else
                        {
                            using(var staged=new FileStream(Data.IoPath(target),FileMode.Open,FileAccess.Read,FileShare.Read))
                                objectScope.RequireRecordedFile(target,staged,Data.HashOpen(staged,System.Threading.CancellationToken.None));
                            if(!String.Equals(Data.Hash(path),before,PathComparison))
                                throw new IOException("백업 전에 뱅크가 외부에서 변경됐습니다: "+relative);
                        }
                    }
                    else
                    {
                        if (!String.Equals(Data.Hash(path),before,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("백업 전에 뱅크가 외부에서 변경됐습니다: " + relative);
                        if (verifiedDuringCopy.Add(before)) VerifyObject(blob, size, before);
                    }
                    count++;
                    if (!File.Exists(path) || new FileInfo(path).Length != size ||
                        !String.Equals(Data.Hash(path), before, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("백업 중 뱅크 파일이 외부에서 변경됐습니다: " + relative);
                    manifest.files.Add(new BankSnapshotFile { relative = relative,
                        bytes = size, sha256 = before,owner=original.owner });
                    done += size;
                    if (progress != null) progress(new WorkProgress("뱅크 변경분 검증·저장", done, total, true));
                }
                // A bank that was modified before its turn, or after its own
                // copy, must never produce a checkpoint labelled complete.
                // Re-enumerate too: new/deleted files mean the snapshot is not
                // a consistent representation of the account folder.
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                var finalFiles = CcmBankScope.Linked(storage, documents, allowedIds);
                if (!finalFiles.Select(f=>f.path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .SequenceEqual(paths, StringComparer.OrdinalIgnoreCase)||
                    finalFiles.Any(f=>capturedOwners[f.path]!=f.campaignId))
                    throw new IOException("뱅크 백업 도중 계정 파일 목록이 변경됐습니다.");
                foreach (string path in paths)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    var original = sourceBaseline[path];
                    if (!File.Exists(path) || new FileInfo(path).Length != original.bytes ||
                        !String.Equals(Data.Hash(path), original.sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("뱅크 백업 중 파일이 바뀌었습니다. 전환하지 않습니다: " + original.relative);
                }
                // Publish new unique objects by rename, never overwriting old
                // validated objects. A crash can leave an orphaned object,
                // but cannot publish an incomplete snapshot or harm the live Banks.
                objectScope.RequireRecordedTree(true);
                foreach (var added in newObjects.Values)
                {
                    string objectFile = ObjectPath(archive, added.sha256);
                    string stagedFile = Path.Combine(stage, "new-objects", added.sha256 + ".bank");
                    if (File.Exists(objectFile))
                        VerifyObject(objectFile, added.bytes, added.sha256);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(objectFile));
                        using(var fromParents=new VerifiedRecycle.ParentPins(stagedFile))
                        using(var toParents=new VerifiedRecycle.ParentPins(objectFile))
                        using(var pin=BulkCleanup.OpenZipForRename(stagedFile))
                        {
                            string hash=Data.HashOpen(pin,System.Threading.CancellationToken.None);
                            objectScope.RequireRecordedFile(stagedFile,pin,hash);
                            if(hash!=added.sha256||pin.Length!=added.bytes)throw new IOException("뱅크 백업 객체가 변경되었습니다.");
                            fromParents.Verify();toParents.Verify();
                            if(Data.CheckedAttributes(objectFile).HasValue)throw new IOException("뱅크 백업 객체가 외부에서 생성되었습니다.");
                            BulkCleanup.RenameVerifiedHandle(pin,objectFile);
                        }
                    }
                }
                // Verify(stage) checks every referenced unique pool object,
                // lengths, relative paths and manifest integrity before the
                // directory is published. Do not hash them twice here.
                CleanupBankScope(objectScope);objectScope=null;
                string checkpointStage=stage+"-checkpoint";
                checkpointScope=new Storage.InstallWorkScope(checkpointStage);
                WriteScopedBankRecord(checkpointScope,Path.Combine(checkpointStage,"snapshot.json"),manifest);
                Verify(checkpointStage);
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                PublishBankScope(checkpointScope,final);checkpointScope=null;
                Verify(final);
                return final;
            }
            finally
            {
                CleanupBankScope(checkpointScope);
                CleanupBankScope(objectScope);
            }
        }
        /// <summary>
        /// Explicit recovery is missing-only. Changed existing Banks are
        /// reported as conflicts and are NEVER overwritten automatically.
        /// </summary>
        public static int RestoreMissing(string storage, string documents, string gameRoot,
            string snapshotFolder)
        {
            // Restoring writes into the account-wide Banks tree shared by all
            // SC2 installations. Never restore while any game/switcher runs.
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            ValidateLocations(storage, documents, gameRoot);
            string archive = Archive(storage);
            string folder = Full(snapshotFolder);
            if (!Under(folder, archive) ||
                !Path.GetFileName(folder).StartsWith("checkpoint-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("선택한 뱅크 백업이 격납고 보관소 밖입니다.");
            string manifestPath=Path.Combine(folder,"snapshot.json");
            NoLinks(manifestPath);
            using(var manifestParents=new VerifiedRecycle.ParentPins(manifestPath))
            using(var manifestPin=new FileStream(Data.IoPath(manifestPath),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
            BulkCleanup.FileIdentity(manifestPin);
            BankSnapshot snapshot = Read(folder);
            VerifySnapshot(folder,snapshot);
            if (!String.Equals(Full(snapshot.documentsRoot), Full(documents), PathComparison))
                throw new InvalidOperationException("뱅크 백업의 Windows 문서 위치가 현재 프로필과 다릅니다. 자동 복구하지 않습니다.");
            string accounts = Accounts(documents);
            var missing = new List<BankSnapshotFile>();
            foreach (BankSnapshotFile item in snapshot.files)
            {
                string dest = Path.Combine(accounts, item.relative);
                Relative(accounts, dest);
                NoLinks(dest);
                var attributes=Data.CheckedAttributes(dest);
                if (!attributes.HasValue) { missing.Add(item); continue; }
                if ((attributes.Value&FileAttributes.Directory)!=0||new FileInfo(Data.IoPath(dest)).Length != item.bytes ||
                    !String.Equals(Data.Hash(dest), item.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("이미 존재하는 뱅크가 백업과 다릅니다. 덮어쓰지 않았습니다: " + item.relative);
            }
            var created = new List<RestoredBank>();
            try
            {
                foreach (BankSnapshotFile item in missing)
                {
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    string dest = Path.Combine(accounts, item.relative);
                    string src = SourceOf(folder, snapshot, item);
                    created.Add(RestoreBankNew(src,dest,item,manifestParents.Verify));
                }
                foreach(var record in created)VerifyRestoredBank(record);
                manifestParents.Verify();
                return created.Count;
            }
            catch(Exception failure)
            {
                RollbackRestoredBanks(created,failure);
                throw;
            }
            }
        }
    }
}
