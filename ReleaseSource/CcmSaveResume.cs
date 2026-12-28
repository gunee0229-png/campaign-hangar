using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed class CcmSaveRecord
    {
        public string campaign {get;set;}
        public string version {get;set;}
        public string slot {get;set;}
        public string account {get;set;}
        public string kind {get;set;}
        public string source {get;set;}
        public string map {get;set;}
        public string sha256 {get;set;}
        public long bytes {get;set;}
        public long modifiedUtcTicks {get;set;}
        public long copiedUtcTicks {get;set;}
        public bool observedDuringApplication {get;set;}
        public string hubProof {get;set;}
        public override string ToString()
        {
            return (kind=="victory"?"마지막 승리 저장":"마지막 저장")+" · "+
                new DateTime(modifiedUtcTicks,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm")+
                " · "+account;
        }
    }
    public sealed class CcmSaveObservation
    {
        public long startedUtcTicks {get;set;}
        // A campaign/version alone does not pin the account Documents tree.
        // It can be switched while Battle.net or a native dialog is open.
        public string documentsRoot {get;set;}
        public Dictionary<string,string> baseline {get;set;}
    }
    // Durable snapshot taken BEFORE any deployment/Bank transition. An
    // interrupted activation must never recreate this baseline later using
    // the time of the next game launch.
    public sealed class CcmPendingSaveObservation
    {
        public string token {get;set;}
        public string campaign {get;set;}
        public string version {get;set;}
        public string slot {get;set;}
        public string documents {get;set;}
        public CcmSaveObservation snapshot {get;set;}
    }
    internal sealed class CcmPreparedSaveObservation
    {
        internal string Directory, Token, Campaign, Version, Slot, Documents;
        // The pending JSON itself, not merely its token/owner fields, is the
        // exact pre-apply baseline. It is intentionally NOT persisted in the
        // same JSON where an independent editor could alter both together.
        // After a process crash this in-memory witness is gone; the pending
        // file must stay blocked until explicit CASE20 recovery review.
        internal string PendingSha256;
        internal MoveJournalWriter.JournalProof PendingProof,ObservationPredecessor;
    }
    internal sealed class CcmSaveMapEvidence
    {
        internal string Map;
        internal string[] Candidates;
        internal bool Ambiguous;
        // Distinguish an actual MPQ with no matching campaign metadata from
        // a Save whose MPQ cannot be opened (e.g. incomplete/truncated write).
        internal bool ArchiveOpened;
    }
    internal static class CcmSaveMetadata
    {
        [DllImport("StormLib.dll",EntryPoint="SFileOpenArchive",CharSet=CharSet.Unicode)]
        static extern bool OpenArchive(string path,uint priority,uint flags,out IntPtr archive);
        [DllImport("StormLib.dll",EntryPoint="SFileCloseArchive")]
        static extern bool CloseArchive(IntPtr archive);
        [DllImport("StormLib.dll",EntryPoint="SFileOpenFileEx",CharSet=CharSet.Ansi)]
        static extern bool OpenFile(IntPtr archive,string name,uint scope,out IntPtr file);
        [DllImport("StormLib.dll",EntryPoint="SFileGetFileSize")]
        static extern uint Size(IntPtr file,out uint high);
        [DllImport("StormLib.dll",EntryPoint="SFileReadFile")]
        static extern bool Read(IntPtr file,byte[] bytes,uint size,out uint count,IntPtr overlapped);
        [DllImport("StormLib.dll",EntryPoint="SFileCloseFile")]
        static extern bool CloseFile(IntPtr file);
        static string Member(IntPtr archive,string name,uint maximum=65536)
        {
            IntPtr file;if(!OpenFile(archive,name.Replace('/','\\'),0,out file) || file==IntPtr.Zero || file==new IntPtr(-1))return "";
            try
            {
                uint high,length=Size(file,out high),count;
                if(high!=0||length==0||length>maximum)return "";
                var bytes=new byte[length];
                if(!Read(file,bytes,length,out count,IntPtr.Zero)||count!=length)return "";
                return Encoding.UTF8.GetString(bytes);
            }
            finally{CloseFile(file);}
        }
        internal static CcmSaveMapEvidence ReadMapEvidence(string path)
        {
            NativeMpqRuntime.Load();
            IntPtr archive;
            // MPQ_OPEN_READ_ONLY. Never open a player's save for mutation.
            if(!OpenArchive(path,0,0x100,out archive))
                return new CcmSaveMapEvidence {Candidates=new string[0]};
            try
            {
                // Only two bounded metadata entries. Bank payloads, account
                // credentials and gameplay state are never deserialized.
                // Both members may describe the same Save. A valid match in
                // save.details must not hide a contradictory save.initData:
                // accepting the first matching member could classify another
                // campaign's Save as belonging to the selected campaign.
                string agreed=null;
                bool ambiguous=false;
                var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(string member in new[]{"save.details","save.initData"})
                {
                    var matches=Regex.Matches(Member(archive,member),
                        @"(?i)(?<![a-z])Campaign[/\\][a-z0-9_./\\-]+");
                    var paths=matches.Cast<Match>().Select(x=>x.Value.Replace('\\','/').ToLowerInvariant())
                        .Select(x=>x.EndsWith(".sc2map")?x.Substring(0,x.Length-7):x).Distinct().ToArray();
                    foreach(string candidate in paths)candidates.Add(candidate);
                    if(paths.Length>1)ambiguous=true;
                    if(paths.Length==1)
                    {
                        if(agreed!=null&&!String.Equals(agreed,paths[0],
                            StringComparison.OrdinalIgnoreCase))ambiguous=true;
                        if(agreed==null)agreed=paths[0];
                    }
                }
                return new CcmSaveMapEvidence {Map=ambiguous?null:agreed,
                    ArchiveOpened=true,
                    Ambiguous=ambiguous,Candidates=candidates.OrderBy(x=>x).ToArray()};
            }
            finally{CloseArchive(archive);}
        }
        internal static string ReadMapTitle(string gameRoot,string map)
        {
            if(String.IsNullOrWhiteSpace(gameRoot)||String.IsNullOrWhiteSpace(map))return null;
            try
            {
                string maps=Path.GetFullPath(Path.Combine(gameRoot,"Maps"))+Path.DirectorySeparatorChar;
                string path=Path.GetFullPath(Path.Combine(maps,map.Replace('/',Path.DirectorySeparatorChar)+".SC2Map"));
                if(!path.StartsWith(maps,StringComparison.OrdinalIgnoreCase))return null;
                CcmSaveArchive.NoLinks(path);
                if(Directory.Exists(Data.IoPath(path))) {
                    foreach(string locale in new[]{"koKR","enUS"}) {
                        string file=Path.Combine(path,locale+".SC2Data","LocalizedData","GameStrings.txt");
                        if(!File.Exists(Data.IoPath(file)))continue;
                        CcmSaveArchive.NoLinks(file);
                        if(new FileInfo(file).Length>4*1024*1024)continue;
                        string strings=File.ReadAllText(Data.IoPath(file),Encoding.UTF8);
                        var match=Regex.Match(strings,@"(?m)^DocInfo/Name=(.+)$");
                        if(match.Success)return Regex.Replace(match.Groups[1].Value,@"<[^>]+>","").Trim();
                    }
                    return null;
                }
                IntPtr archive;
                if(!File.Exists(path)||!OpenArchive(path,0,0x100,out archive))return null;
                try{
                    foreach(string locale in new[]{"koKR","enUS"}){
                        string strings=Member(archive,locale+".SC2Data/LocalizedData/GameStrings.txt",4*1024*1024);
                        var match=Regex.Match(strings,@"(?m)^DocInfo/Name=(.+)$");
                        if(match.Success)return Regex.Replace(match.Groups[1].Value,@"<[^>]+>","").Trim();
                    }
                }finally{CloseArchive(archive);}
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            return null;
        }
        internal static string ReadMap(string path)
        {return ReadMapEvidence(path).Map;}
        internal static string Family(string map)
        {
            if(String.IsNullOrEmpty(map))return null;
            if(map.StartsWith("campaign/swarm/"))return "hots";
            if(map.StartsWith("campaign/void/"))return "lotv";
            if(map.StartsWith("campaign/nova/"))return "nco";
            if(map.StartsWith("campaign/")&&map.Substring(9).IndexOf('/')<0)return "wol";
            return null;
        }
    }
    // A native victory Save may target the original campaign hub rather than
    // an installed mission. Such a Save needs a witnessed run, not a family
    // name or filename heuristic. Only new bytes from that run are certified.
    internal sealed class CcmHubSaveRun
    {
        public string root {get;set;}
        public string documents {get;set;}
        public string campaign {get;set;}
        public string version {get;set;}
        public string gameRoot {get;set;}
        public string activeSha {get;set;}
        public string sourceMap {get;set;}
        public int processId {get;set;}
        public long processStarted {get;set;}
        public string executable {get;set;}
        public long started {get;set;}
        public long confirmed {get;set;}
        public long exited {get;set;}
        public Dictionary<string,string> baseline {get;set;}
    }
    internal sealed class CcmHubSaveReceipt
    {
        public string documents {get;set;}
        public string sourceMap {get;set;}
        public string binding {get;set;}
    }
    internal static class CcmSaveArchive
    {
        // This exact filename is a CASE20 synthetic direct-load fixture that
        // was deliberately written into the real account's Save directory.
        // It must never displace a player's genuine latest save in the picker
        // or become eligible for either managed-copy or manual Save launch.
        // Keep the exclusion narrow and filename-specific; ordinary user
        // saves and other CASE20 observations remain governed by map/owner/SHA.
        internal static bool IsReservedLotvFixtureSave(string path)
        {
            return !String.IsNullOrWhiteSpace(path)&&String.Equals(
                Path.GetFileName(path),"CASE20_R80_LOTV_DIRECT_LOAD_TEST.SC2Save",
                StringComparison.OrdinalIgnoreCase);
        }
        // A stable campaign snapshot is scanned twice: once to identify the
        // newest owned Save and again immediately before copying it. Reopening
        // every unchanged MPQ twice caused hundreds of redundant StormLib
        // reads on HDD-backed Documents folders. Cache only the two bounded
        // map-metadata entries, keyed by canonical path, file identity/USN,
        // length and timestamps. Same-size/same-time in-place rewrites must
        // invalidate the cache. The selected source is still re-opened and
        // SHA-256 verified by the existing copy/commit path.
        sealed class MapScanCacheEntry
        {
            internal long Bytes,CreatedUtcTicks,ModifiedUtcTicks;
            internal string Usn;
            internal CcmSaveMapEvidence Evidence;
        }
        static readonly object MapScanCacheGate=new object();
        static readonly Dictionary<string,MapScanCacheEntry> MapScanCache=
            new Dictionary<string,MapScanCacheEntry>(StringComparer.OrdinalIgnoreCase);
        static CcmSaveMapEvidence CloneMapEvidence(CcmSaveMapEvidence evidence)
        {
            if(evidence==null)return new CcmSaveMapEvidence {Candidates=new string[0]};
            return new CcmSaveMapEvidence {Map=evidence.Map,
                Candidates=evidence.Candidates==null?new string[0]:evidence.Candidates.ToArray(),
                Ambiguous=evidence.Ambiguous,ArchiveOpened=evidence.ArchiveOpened};
        }
        internal static CcmSaveMapEvidence ReadMapEvidenceCached(string path,FileInfo info)
        {
            string key=Path.GetFullPath(path);
            long bytes=info.Length,created=info.CreationTimeUtc.Ticks,
                modified=info.LastWriteTimeUtc.Ticks;
            // If this volume cannot provide a supported NTFS USN record, do
            // not reuse metadata-only evidence. The bounded MPQ read remains
            // correct, though less cache-efficient on that filesystem.
            string usn=Hangar.CcmLaunchFileUsnStamp(key,false);
            if(usn==null)return CcmSaveMetadata.ReadMapEvidence(path);
            lock(MapScanCacheGate)
            {
                MapScanCacheEntry cached;
                if(MapScanCache.TryGetValue(key,out cached)&&cached.Bytes==bytes&&
                    cached.CreatedUtcTicks==created&&cached.ModifiedUtcTicks==modified&&
                    String.Equals(cached.Usn,usn,StringComparison.Ordinal))
                    return CloneMapEvidence(cached.Evidence);
            }
            var evidence=CcmSaveMetadata.ReadMapEvidence(path);
            string afterUsn=Hangar.CcmLaunchFileUsnStamp(key,false);
            // A writer may replace the Save while StormLib is reading its two
            // metadata members. Never cache a mixed observation. The capture
            // path independently pins and hashes the selected source.
            if(!String.Equals(usn,afterUsn,StringComparison.Ordinal))return evidence;
            lock(MapScanCacheGate)
            {
                if(MapScanCache.Count>=12000)MapScanCache.Clear();
                MapScanCache[key]=new MapScanCacheEntry {Bytes=bytes,
                    CreatedUtcTicks=created,ModifiedUtcTicks=modified,Usn=usn,
                    Evidence=CloneMapEvidence(evidence)};
            }
            return evidence;
        }
        const string PendingActivationFile="activation-observation.pending.json";
        static string PendingPath(string directory)
        {return Path.Combine(directory,PendingActivationFile);}
        static void RefusePending(string directory)
        {
            string file=PendingPath(directory);
            NoLinks(file);
            if(Data.CheckedAttributes(file).HasValue)
                throw new IOException("이전 캠페인 적용 시점 보관이 완료되지 않았습니다. 원래 적용 시각을 추정하지 않고 실행·저장 선택을 중단했습니다. 기존 적용 및 복구 기록을 확인해 주세요.");
        }
        static bool ValidSnapshot(CcmSaveObservation state)
        {
            return state!=null&&state.baseline!=null&&state.startedUtcTicks>0&&
                state.startedUtcTicks<=DateTime.UtcNow.AddMinutes(5).Ticks&&
                !String.IsNullOrWhiteSpace(state.documentsRoot);
        }
        // Existing pre-r6k128 observations contain no Documents identity.
        // A non-empty legacy baseline can still prove its source root, but
        // an empty baseline cannot prove the owner and must be reviewed.
        internal static bool ObservationMatchesDocuments(CcmSaveObservation state,
            string documents)
        {
            if(state==null||state.baseline==null||
                String.IsNullOrWhiteSpace(documents))return false;
            string canonical=Path.GetFullPath(documents).TrimEnd('\\','/');
            if(!String.IsNullOrWhiteSpace(state.documentsRoot)&&
                !String.Equals(Path.GetFullPath(state.documentsRoot).TrimEnd('\\','/'),
                    canonical,StringComparison.OrdinalIgnoreCase))return false;
            if(String.IsNullOrWhiteSpace(state.documentsRoot)&&state.baseline.Count==0)
                return false;
            return state.baseline.Keys.All(path=>
                SourceWithinDocuments(path,canonical));
        }
        static CcmPendingSaveObservation ReadPending(string directory)
        {MoveJournalWriter.JournalProof proof;return ReadPending(directory,out proof);}
        static CcmPendingSaveObservation ReadPending(string directory,out MoveJournalWriter.JournalProof proof)
        {
            string file=PendingPath(directory);
            CcmPendingSaveObservation row;
            try { row=Library.ReadBoundJson<CcmPendingSaveObservation>(file,8*1024*1024,out proof); }
            catch(ArgumentException error)
            { throw new IOException("CCM 적용 전 세이브 기준 기록이 손상됐습니다. 원문을 보존하고 복구를 중단합니다.",error); }
            catch(InvalidOperationException error)
            { throw new IOException("CCM 적용 전 세이브 기준 기록을 해석하지 못했습니다. 원문을 보존합니다.",error); }
            catch(InvalidDataException error)
            { throw new IOException("CCM 적용 전 세이브 기준 기록이 손상됐습니다. 원문을 보존합니다.",error); }
            if(proof==null)throw new IOException("CCM 적용 전 세이브 기준 기록이 없습니다.");
            if(row==null||!Regex.IsMatch(row.token??"", @"\A[0-9a-f]{32}\z")||
                !ValidSnapshot(row.snapshot))
                throw new IOException("CCM 적용 전 세이브 기준 기록이 손상돼 실행하지 않았습니다.");
            return row;
        }
        static void VerifyPrepared(CcmPreparedSaveObservation prepared,
            CcmPendingSaveObservation row,MoveJournalWriter.JournalProof proof)
        {
            if(prepared==null||row==null||row.token!=prepared.Token||
                row.campaign!=prepared.Campaign||row.version!=prepared.Version||
                row.slot!=prepared.Slot||
                !String.Equals(row.documents,prepared.Documents,StringComparison.OrdinalIgnoreCase)||
                !Regex.IsMatch(prepared.PendingSha256??"",@"\A[0-9a-f]{64}\z")||
                proof==null||prepared.PendingProof==null||
                proof.identity!=prepared.PendingProof.identity||
                !String.Equals(proof.sha,prepared.PendingSha256,StringComparison.OrdinalIgnoreCase)||
                !ObservationMatchesDocuments(row.snapshot,prepared.Documents))
                throw new IOException("세이브 적용 전 저널 전체 SHA·계정·시점 기록이 준비 당시와 다릅니다. 원본 보류 기록을 유지하고 실행·커밋을 중단했습니다.");
        }
        internal static CcmPreparedSaveObservation PrepareActivation(
            string root,string documents,Campaign item)
        {
            if(item==null||!CampaignApplyMode.ForCcm(item))return null;
            if(String.IsNullOrWhiteSpace(documents))
                throw new IOException("캠페인 적용 전 현재 Documents 경로를 확인할 수 없습니다.");
            string directory=Folder(root,item);
            string docs=Path.GetFullPath(documents);
            using(var writer=LockArchiveWriter(directory))
            {
                RefusePending(directory);
                var observationPredecessor=Library.OptionalStateProof(Path.Combine(directory,"observation.json"));
                var pending=new CcmPendingSaveObservation {
                    token=Guid.NewGuid().ToString("N"),campaign=item.id,
                    version=item.versionKey,slot=item.slot,documents=docs,
                    snapshot=new CcmSaveObservation {
                        startedUtcTicks=DateTime.UtcNow.Ticks,
                        documentsRoot=docs,
                        baseline=ScanCore(docs,item,null,true).ToDictionary(x=>x.source,Stamp,
                            StringComparer.OrdinalIgnoreCase)
                    }
                };
                string pendingFile=PendingPath(directory);
                var proof=Library.WriteBoundJson(pendingFile,pending,null);
                return new CcmPreparedSaveObservation {
                    Directory=directory,Token=pending.token,
                    Campaign=item.id,Version=item.versionKey,Slot=item.slot,
                    Documents=docs,PendingSha256=proof.sha,PendingProof=proof,
                    ObservationPredecessor=observationPredecessor
                };
            }
        }
        internal static void CommitActivation(CcmPreparedSaveObservation prepared)
        {
            if(prepared==null)return;
            using(var writer=LockArchiveWriter(prepared.Directory))
            {
                MoveJournalWriter.JournalProof proof;
                var pending=ReadPending(prepared.Directory,out proof);
                VerifyPrepared(prepared,pending,proof);
                string observation=Path.Combine(prepared.Directory,"observation.json");
                Library.RequireOptionalStateProof(PendingPath(prepared.Directory),proof);
                Library.WriteBoundJson(observation,pending.snapshot,prepared.ObservationPredecessor);
                Storage.DeleteExactInstallFile(PendingPath(prepared.Directory),proof.sha,proof.identity);
            }
        }
        internal static void AbortActivation(CcmPreparedSaveObservation prepared)
        {
            if(prepared==null)return;
            using(var writer=LockArchiveWriter(prepared.Directory))
            {
                MoveJournalWriter.JournalProof proof;
                var pending=ReadPending(prepared.Directory,out proof);
                VerifyPrepared(prepared,pending,proof);
                Storage.DeleteExactInstallFile(PendingPath(prepared.Directory),proof.sha,proof.identity);
            }
        }
        // An index row can be old or manually edited. Derive the profile
        // from the actual source path instead of trusting the account label.
        // This does not require the source file to remain present: a verified
        // immutable backup must still be restorable after a game update.
        internal static string SourceOwner(string source)
        {
            if(String.IsNullOrWhiteSpace(source)||!Path.IsPathRooted(source))
                return null;
            string file=Path.GetFullPath(source);
            string folder=Path.GetDirectoryName(file);
            for(int i=0;i<4&&folder!=null;i++,folder=Path.GetDirectoryName(folder))
            {
                if(!String.Equals(Path.GetFileName(folder),"Saves",StringComparison.OrdinalIgnoreCase))
                    continue;
                string profile=Path.GetDirectoryName(folder);
                string account=profile==null?null:Path.GetDirectoryName(profile);
                string accounts=account==null?null:Path.GetDirectoryName(account);
                string starcraft=accounts==null?null:Path.GetDirectoryName(accounts);
                if(account!=null&&profile!=null&&accounts!=null&&starcraft!=null&&
                    String.Equals(Path.GetFileName(accounts),"Accounts",StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(Path.GetFileName(starcraft),"StarCraft II",StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(account)+"/"+Path.GetFileName(profile);
            }
            return null;
        }
        // Explicit recovery cancellation only. Never commit a crash-time
        // baseline whose in-memory SHA witness was lost. Preserve its exact
        // bytes under a content-addressed aborted name; leave the previous
        // observation, archive index, original Saves and Banks untouched.
        internal static void ArchiveInterruptedActivations(string root,string documents,
            Func<string,string,Campaign> findVersion)
        {
            string archives=Path.Combine(root,"campaign-save-resume");
            var attrs=Data.CheckedAttributes(archives);
            if(!attrs.HasValue)return;
            if((attrs.Value&FileAttributes.Directory)==0)throw new IOException("세이브 관찰 보관 경로가 폴더가 아닙니다.");
            NoLinks(archives);
            var folders=Directory.GetDirectories(Data.IoPath(archives)).Select(Data.DisplayPath).ToArray();
            if(folders.Length>10000)throw new IOException("세이브 관찰 폴더가 너무 많아 복구를 보류합니다.");
            foreach(string folder in folders)
            {
                NoLinks(folder);
                if(!Data.CheckedAttributes(PendingPath(folder)).HasValue)continue;
                if(String.IsNullOrWhiteSpace(documents))
                    throw new IOException("현재 Documents를 확인한 뒤 임시 저장 관찰 복구를 다시 시도하세요.");
                using(var writer=LockArchiveWriter(folder))
                {
                    MoveJournalWriter.JournalProof proof;
                    var pending=ReadPending(folder,out proof);
                    var item=findVersion(pending.campaign,pending.version);
                    if(item==null||item.slot!=pending.slot||!CampaignApplyMode.ForCcm(item)||
                        !String.Equals(Path.GetFullPath(Folder(root,item)),Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase)||
                        !String.Equals(Path.GetFullPath(pending.documents),Path.GetFullPath(documents),StringComparison.OrdinalIgnoreCase)||
                        !ObservationMatchesDocuments(pending.snapshot,documents))
                        throw new IOException("임시 저장 관찰의 캠페인·버전·Documents가 현재 기록과 다릅니다. 원문을 보존하고 복구를 보류합니다.");
                    string file=PendingPath(folder),sha=proof.sha;
                    string saved=Path.Combine(folder,"activation-observation.aborted-"+sha+".json");
                    NoLinks(saved);Data.CheckedAttributes(saved);
                    if(File.Exists(Data.IoPath(saved)))
                    {
                        if(Data.Hash(saved)!=sha||Data.Hash(file)!=sha)
                            throw new IOException("임시 저장 관찰 보관본이 변경됐습니다. 복구를 보류합니다.");
                        Storage.DeleteExactInstallFile(file,sha,proof.identity);
                    }
                    else
                    {
                        using(var parents=new VerifiedRecycle.ParentPins(file))
                        using(var source=BulkCleanup.OpenZipForRename(file))
                        {
                            if(BulkCleanup.FileIdentity(source)!=proof.identity||
                                Data.HashOpen(source,System.Threading.CancellationToken.None)!=sha)
                                throw new IOException("임시 저장 관찰 원본이 변경됐습니다.");
                            parents.Verify();BulkCleanup.RenameVerifiedHandle(source,saved);
                        }
                    }
                    if(Data.Hash(saved)!=sha||Data.CheckedAttributes(file).HasValue)
                        throw new IOException("임시 저장 관찰 보존 중 파일이 변경됐습니다. 적용을 계속 차단합니다.");
                }
            }
        }
        // A path can mimic StarCraft II/Accounts elsewhere on disk. The
        // account/profile label alone does not prove it belongs to the
        // configured user's Documents. Old copies remain usable when the
        // source no longer exists, but its recorded location must still be
        // rooted under the configured Documents/StarCraft II/Accounts.
        internal static bool SourceWithinDocuments(string source,string documents)
        {
            if(String.IsNullOrWhiteSpace(source)||String.IsNullOrWhiteSpace(documents)||
                !Path.IsPathRooted(source))return false;
            string root=Path.GetFullPath(Path.Combine(documents,"StarCraft II","Accounts"))
                .TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+
                Path.DirectorySeparatorChar;
            return Path.GetFullPath(source).StartsWith(root,StringComparison.OrdinalIgnoreCase);
        }
        internal static void NoLinks(string path)
        {
            for(string p=Path.GetFullPath(path);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
                if((File.Exists(p)||Directory.Exists(p))&&
                    (File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("연결 경로에는 캠페인 세이브를 보관하거나 실행하지 않습니다: "+p);
        }
        static readonly byte[] HubProofEntropy=Encoding.UTF8.GetBytes("CampaignHangar.HubSaveOwnership.v1");
        static string HubCanonical(string path)
        {return Path.GetFullPath(path).TrimEnd('\\','/').ToUpperInvariant();}
        internal static string NormalizeHubSourceMap(string map)
        {
            if(String.IsNullOrWhiteSpace(map))return null;
            string value=map.Replace('\\','/').ToLowerInvariant();
            int marker=value.IndexOf("/maps/campaign/",StringComparison.Ordinal);
            if(marker>=0)value=value.Substring(marker+6);
            else if(value.StartsWith("maps/",StringComparison.Ordinal))value=value.Substring(5);
            if(value.EndsWith(".sc2map",StringComparison.Ordinal))value=value.Substring(0,value.Length-7);
            return value;
        }
        static bool IsOriginalVictoryHub(Campaign item,string map)
        {
            // Other owned hub maps continue through the existing ownership
            // path. This original Nova hub was confirmed by the real engine.
            return item!=null&&item.slot=="nco"&&map=="campaign/nova/nstory01";
        }
        static string ProtectHub<T>(T value)
        {
            byte[] plain=Encoding.UTF8.GetBytes(Data.Json.Serialize(value)),cipher=null;
            try {cipher=ProtectedData.Protect(plain,HubProofEntropy,DataProtectionScope.CurrentUser);return Convert.ToBase64String(cipher);}
            finally {Array.Clear(plain,0,plain.Length);if(cipher!=null)Array.Clear(cipher,0,cipher.Length);}
        }
        static T UnprotectHub<T>(string value) where T:class
        {
            byte[] plain=null,cipher=null;
            try {
                if(String.IsNullOrWhiteSpace(value)||value.Length>4*1024*1024)return null;
                cipher=Convert.FromBase64String(value);plain=ProtectedData.Unprotect(cipher,HubProofEntropy,DataProtectionScope.CurrentUser);
                return Data.Json.Deserialize<T>(Encoding.UTF8.GetString(plain));
            }catch(Exception){return null;}
            finally {if(plain!=null)Array.Clear(plain,0,plain.Length);if(cipher!=null)Array.Clear(cipher,0,cipher.Length);}
        }
        static string HubRunPath(string root,Campaign item)
        {return Path.Combine(Folder(root,item),"hub-run.json");}
        static CcmHubSaveRun ReadHubRunFile(string root,Campaign item)
        {MoveJournalWriter.JournalProof proof;return ReadHubRunFile(root,item,out proof);}
        static CcmHubSaveRun ReadHubRunFile(string root,Campaign item,out MoveJournalWriter.JournalProof proof)
        {
            proof=null;
            try {
                return UnprotectHub<CcmHubSaveRun>(Library.ReadBoundJson<string>(HubRunPath(root,item),6*1024*1024,out proof));
            }catch(Exception){return null;} // Optional proof cannot break ordinary Saves.
        }
        static bool HubRunSelection(string root,string documents,Campaign item,CcmHubSaveRun run)
        {
            if(run==null||run.baseline==null||item==null||item.slot!="nco"||
                run.campaign!=item.id||run.version!=item.versionKey||
                run.root!=HubCanonical(root)||run.documents!=HubCanonical(documents)||
                run.started<=0||run.started>DateTime.UtcNow.AddMinutes(2).Ticks||
                !OwnedMaps(item).Contains(run.sourceMap))return false;
            string path=Path.Combine(root,"active.json");NoLinks(path);
            if(!File.Exists(path)||Data.Hash(path)!=run.activeSha)return false;
            var state=Data.Read<State>(path);
            return state.active==item.id&&state.versionKey==item.versionKey&&
                HubCanonical(state.gameRoot)==run.gameRoot;
        }
        internal static CcmHubSaveRun PrepareHubRun(string root,string documents,Campaign item,
            string sourceMap,CcmGameSession session)
        {
            sourceMap=NormalizeHubSourceMap(sourceMap);
            if(item==null||item.slot!="nco"||session==null||!OwnedMaps(item).Contains(sourceMap))return null;
            var state=Data.Read<State>(Path.Combine(root,"active.json"));
            if(!CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(state.gameRoot)))
                throw new IOException("허브 저장 기준 확인 중 스타2 세션이 바뀌었습니다.");
            using(var writer=LockArchiveWriter(Folder(root,item))) {
                RefusePending(Folder(root,item));
                string observationPath=Path.Combine(Folder(root,item),"observation.json");
                var observation=File.Exists(observationPath)?Data.Read<CcmSaveObservation>(observationPath):null;
                if(!ValidSnapshot(observation)||!ObservationMatchesDocuments(observation,documents))
                    throw new IOException("허브 저장에 필요한 기존 적용 시점 증명이 없습니다.");
                var run=new CcmHubSaveRun {root=HubCanonical(root),documents=HubCanonical(documents),
                    campaign=item.id,version=item.versionKey,gameRoot=HubCanonical(state.gameRoot),
                    activeSha=Data.Hash(Path.Combine(root,"active.json")),sourceMap=sourceMap,
                    processId=session.Id,processStarted=session.StartedUtcTicks,executable=session.Executable,
                    baseline=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)};
                var hub=new Campaign {id=item.id,versionKey=item.versionKey,slot=item.slot,
                    files=new List<OwnedFile>{new OwnedFile {path=@"Maps\Campaign\Nova\NStory01.SC2Map"}}};
                foreach(var row in Scan(documents,hub))
                    if(row.kind=="victory")run.baseline[row.source]=Data.Hash(row.source);
                run.started=DateTime.UtcNow.Ticks;
                if(!HubRunSelection(root,documents,item,run)||
                    !CcmDirectLaunch.Same(session,CcmDirectLaunch.Observe(state.gameRoot)))
                    throw new IOException("허브 저장 기준 확인 중 적용 상태가 바뀌었습니다.");
                return run; // Not usable until the request reaches loading.
            }
        }
        internal static void ConfirmHubRun(string root,string documents,Campaign item,CcmHubSaveRun run)
        {
            if(run==null)return;
            using(var writer=LockArchiveWriter(Folder(root,item))) {
                RefusePending(Folder(root,item));
                var predecessor=Library.OptionalStateProof(HubRunPath(root,item));
                var expected=new CcmGameSession {Id=run.processId,StartedUtcTicks=run.processStarted,Executable=run.executable};
                if(!HubRunSelection(root,documents,item,run)||!CcmDirectLaunch.Same(expected,CcmDirectLaunch.Observe(run.gameRoot)))
                    throw new IOException("로딩 이후 허브 저장의 적용·게임 소유 증명이 바뀌었습니다.");
                run.confirmed=DateTime.UtcNow.Ticks;
                Library.WriteBoundJson(HubRunPath(root,item),ProtectHub(run),predecessor);
            }
        }
        internal static void ObserveHubGameExit(string root,string documents,Campaign item,string observedProcess)
        {
            if(item==null||item.slot!="nco")return;
            using(var writer=LockArchiveWriter(Folder(root,item))) {
                MoveJournalWriter.JournalProof predecessor;
                var run=ReadHubRunFile(root,item,out predecessor);
                if(!HubRunSelection(root,documents,item,run)||run.confirmed<run.started||
                    observedProcess!=run.processId+":"+run.processStarted||
                    CcmDirectLaunch.Observe(run.gameRoot)!=null)return;
                if(run.exited==0) {run.exited=DateTime.UtcNow.Ticks;Library.WriteBoundJson(HubRunPath(root,item),ProtectHub(run),predecessor);}
            }
        }
        static CcmHubSaveRun ValidHubRun(string root,string documents,Campaign item)
        {
            if(root==null||item==null||item.slot!="nco")return null;
            try {
            var run=ReadHubRunFile(root,item);
            if(!HubRunSelection(root,documents,item,run)||run.confirmed<run.started)return null;
            var live=CcmDirectLaunch.Observe(run.gameRoot);
            if(live!=null) {
                if(!CcmDirectLaunch.Same(live,new CcmGameSession {Id=run.processId,StartedUtcTicks=run.processStarted,Executable=run.executable}))return null;
            }else if(run.exited<run.confirmed||run.exited>DateTime.UtcNow.AddMinutes(2).Ticks)return null;
            return run;
            }catch(Exception){return null;} // Fail closed for the hub only.
        }
        static string HubRowBinding(string root,string documents,Campaign item,CcmSaveRecord row)
        {
            return Data.Json.Serialize(new[]{HubCanonical(root),HubCanonical(documents),item.id,item.versionKey,item.slot,
                HubCanonical(row.source),row.account,row.kind,row.map,row.sha256,row.bytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                row.modifiedUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)});
        }
        static bool CertifyHubRow(string root,string documents,Campaign item,CcmSaveRecord row,CcmHubSaveRun run)
        {
            if(run==null||row.kind!="victory"||!IsOriginalVictoryHub(item,row.map)||
                row.modifiedUtcTicks<run.started||row.modifiedUtcTicks>DateTime.UtcNow.AddMinutes(2).Ticks||
                (run.exited>0&&row.modifiedUtcTicks>run.exited))return false;
            string hash=Data.Hash(row.source),before;
            if((run.baseline.TryGetValue(row.source,out before)&&hash==before)||run.baseline.Values.Contains(hash,StringComparer.OrdinalIgnoreCase))return false;
            row.sha256=hash;
            row.hubProof=ProtectHub(new CcmHubSaveReceipt {documents=HubCanonical(documents),sourceMap=run.sourceMap,
                binding=HubRowBinding(root,documents,item,row)});
            return true;
        }
        internal static string CertifiedHubSource(string root,string documents,Campaign item,CcmSaveRecord row)
        {
            if(row==null||row.kind!="victory"||!IsOriginalVictoryHub(item,row.map)||!row.observedDuringApplication)return null;
            var receipt=UnprotectHub<CcmHubSaveReceipt>(row.hubProof);
            if(receipt==null||!OwnedMaps(item).Contains(receipt.sourceMap)||
                (documents!=null&&HubCanonical(documents)!=receipt.documents)||
                !SourceWithinDocuments(row.source,receipt.documents)||
                receipt.binding!=HubRowBinding(root,receipt.documents,item,row))return null;
            return receipt.sourceMap;
        }
        static bool OwnedSaveRecord(string root,string documents,Campaign item,CcmSaveRecord row)
        {return OwnedMaps(item).Contains(row.map)||CertifiedHubSource(root,documents,item,row)!=null;}

        static string Key(Campaign item)
        {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    item.id+"\n"+item.versionKey))).Replace("-","").ToLowerInvariant();
        }
        internal static string Folder(string root,Campaign item)
        {
            if(item==null||String.IsNullOrWhiteSpace(item.id)||String.IsNullOrWhiteSpace(item.versionKey))
                throw new InvalidDataException("세이브 보관에 캠페인·버전 정보가 필요합니다.");
            string folder=Path.Combine(root,"campaign-save-resume",Key(item));
            NoLinks(folder);return folder;
        }
        static string Stamp(CcmSaveRecord row) {return row.bytes+":"+row.modifiedUtcTicks;}
        static bool ObservedSince(CcmSaveRecord row,CcmSaveObservation observation)
        {
            string baseline=null;
            bool had=observation!=null&&observation.baseline!=null&&
                observation.baseline.TryGetValue(row.source,out baseline);
            return observation!=null&&row.modifiedUtcTicks>=observation.startedUtcTicks&&
                (!had||baseline!=Stamp(row));
        }
        // A campaign-family match alone is not enough: different custom
        // campaigns can reuse the same WoL/HotS/LotV/Nova save directory.
        // Restrict candidates to map containers actually owned by this exact
        // installed campaign version. Old indexed rows are filtered again at
        // display/launch time so a previously misclassified save cannot win.
        internal static HashSet<string> OwnedMaps(Campaign item)
        {
            var maps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(item==null||item.files==null)return maps;
            const string prefix="Maps\\Campaign\\";
            foreach(var owned in item.files)
            {
                if(owned==null||String.IsNullOrWhiteSpace(owned.path))continue;
                string path=owned.path.Replace('/','\\');
                if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                int end=path.IndexOf(".SC2Map",StringComparison.OrdinalIgnoreCase);
                if(end<0)continue;
                int after=end+".SC2Map".Length;
                if(after<path.Length&&path[after]!='\\')continue;
                string relative=path.Substring(prefix.Length,end-prefix.Length);
                if(!String.IsNullOrWhiteSpace(relative))
                    maps.Add(("campaign/"+relative.Replace('\\','/')).ToLowerInvariant());
            }
            return maps;
        }
        internal sealed class IncompleteSave : IOException
        {
            internal IncompleteSave(string message):base(message){}
        }
        internal static List<CcmSaveRecord> Scan(string documents,Campaign item,string root=null)
        {return ScanCore(documents,item,root,false);}
        static List<CcmSaveRecord> ScanCore(string documents,Campaign item,string root,bool baselineOnly)
        {
            var rows=new List<CcmSaveRecord>();
            // Unknown or incomplete newer Saves in the SAME account/kind
            // can be this campaign's unfinished latest Save. Silently
            // skipping them would promote an older owned Save to "latest".
            // A valid MPQ explicitly pointing to a different campaign is
            // not uncertain and remains excluded as unrelated.
            var unreadable=new List<CcmSaveRecord>();
            string accounts=Path.Combine(documents,"StarCraft II","Accounts");
            if(!Directory.Exists(accounts))return rows;
            var ownedMaps=OwnedMaps(item);
            var hubRun=ValidHubRun(root,documents,item);
            if(ownedMaps.Count==0)
                throw new InvalidDataException("이 캠페인 버전이 소유한 맵을 확인할 수 없어 저장 백업을 중단했습니다.");
            NoLinks(accounts);
            int examined=0;
            foreach(string account in Directory.GetDirectories(accounts))
            {
                NoLinks(account);
                foreach(string profile in Directory.GetDirectories(account))
                {
                    NoLinks(profile);
                    string saves=Path.Combine(profile,"Saves");
                    foreach(string category in new[]{"Campaign",Path.Combine("Unsaved","Campaign"),"Multiplayer"})
                    {
                        string directory=Path.Combine(saves,category);
                        if(!Directory.Exists(directory))continue;
                        NoLinks(directory);
                        foreach(string file in Directory.GetFiles(directory,"*.SC2Save"))
                        {
                            if(++examined>10000)throw new IOException("세이브 파일이 너무 많아 자동 보관을 중단했습니다.");
                            NoLinks(file);
                            if(IsReservedLotvFixtureSave(file))continue;
                            var info=new FileInfo(file);
                            string stem=Path.GetFileNameWithoutExtension(file);
                            bool victory=Regex.IsMatch(stem,@"(?:승리|Victory)\s*(?:\(\d+\))?$",RegexOptions.IgnoreCase);
                            string accountLabel=Path.GetFileName(account)+"/"+Path.GetFileName(profile);
                            string kind=victory?"victory":"latest";
                            // An activation baseline records only size/time, never ownership or a resume choice.
                            if(baselineOnly)
                            {
                                rows.Add(new CcmSaveRecord {source=info.FullName,bytes=info.Length,
                                    modifiedUtcTicks=info.LastWriteTimeUtc.Ticks});
                                continue;
                            }
                            if(info.Length==0)
                            {
                                unreadable.Add(new CcmSaveRecord {account=accountLabel,kind=kind,
                                    source=Path.GetFullPath(file),modifiedUtcTicks=info.LastWriteTimeUtc.Ticks});
                                continue;
                            }
                            if(info.Length>1024L*1024*1024)throw new IOException("1 GiB보다 큰 세이브는 수동 보관이 필요합니다.");
                            string map;
                            // A save being written must stop capture, not
                            // disappear from the candidate list and make an
                            // older save look like the newest one.
                            FileStream readable;
                            try { readable=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read); }
                            catch(IOException error)
                            {
                                int code=error.HResult&65535;
                                if(code!=32&&code!=33)throw;
                                throw new IncompleteSave("SC2가 사용 중인 저장 파일: "+info.Name);
                            }
                            using(var stable=readable)
                            {
                                var evidence=ReadMapEvidenceCached(file,info);
                                // A conflicted newer Save can mention THIS
                                // exact owned map in one MPQ member and a
                                // different map in another. Quietly skipping
                                // it would present an older Save as newest.
                                // Unrelated campaigns' ambiguous saves are
                                // still ignored; never copy, rename or mutate.
                                if(evidence.Ambiguous&&(evidence.Candidates.Any(ownedMaps.Contains)||
                                    (hubRun!=null&&evidence.Candidates.Any(x=>IsOriginalVictoryHub(item,x)))))
                                    throw new IOException("선택 캠페인의 세이브 내부 맵 기록이 서로 충돌합니다. 이전 저장을 최신으로 오인하지 않도록 자동 보관·실행을 중단합니다: "+Path.GetFileName(file));
                                if(!evidence.ArchiveOpened||evidence.Candidates.Length==0)
                                    unreadable.Add(new CcmSaveRecord {account=accountLabel,kind=kind,
                                        source=Path.GetFullPath(file),modifiedUtcTicks=info.LastWriteTimeUtc.Ticks});
                                map=evidence.Map;
                            }
                            if(CcmSaveMetadata.Family(map)!=item.slot)continue;
                            var candidate=new CcmSaveRecord {
                                campaign=item.id,version=item.versionKey,slot=item.slot,
                                account=accountLabel,kind=kind,source=Path.GetFullPath(file),
                                map=map,bytes=info.Length,modifiedUtcTicks=info.LastWriteTimeUtc.Ticks
                            };
                            if(!ownedMaps.Contains(map)&&!CertifyHubRow(root,documents,item,candidate,hubRun))continue;
                            rows.Add(candidate);
                        }
                    }
                }
            }
            foreach(var unknown in unreadable)
            {
                if(rows.Any(row=>row.account==unknown.account&&row.kind==unknown.kind&&
                    row.modifiedUtcTicks<=unknown.modifiedUtcTicks))
                    throw new IncompleteSave("읽을 수 없거나 아직 작성 중인 최신 SC2 저장이 있어 오래된 저장을 최신으로 대체하지 않습니다. 원본은 변경하지 않았으며 게임에서 저장 상태를 확인한 뒤 다시 시도해 주세요: "+Path.GetFileName(unknown.source));
            }
            return rows;
        }
        internal static void Observe(string root,string documents,Campaign item,bool replace)
        {
            if(!CampaignApplyMode.ForCcm(item))return;
            string directory=Folder(root,item),path=Path.Combine(directory,"observation.json");
            using(var writer=LockArchiveWriter(directory))
            {
                RefusePending(directory);
                MoveJournalWriter.JournalProof predecessor;
                CcmSaveObservation previous=null;
                if(replace)predecessor=Library.OptionalStateProof(path);
                else previous=Library.ReadBoundJson<CcmSaveObservation>(path,8*1024*1024,out predecessor);
                if(!replace&&predecessor!=null)
                {
                    // An old, incomplete or altered observation must not be
                    // treated as a valid activation baseline. Otherwise a
                    // successful lock only proves that nobody is writing NOW.
                    if(previous==null||previous.startedUtcTicks<=0||
                        previous.startedUtcTicks>DateTime.UtcNow.AddMinutes(5).Ticks||
                        !ObservationMatchesDocuments(previous,documents))
                        throw new InvalidDataException("기존 세이브 적용 시점의 Documents·계정 소유 경로가 현재와 다르거나 입증되지 않습니다. 기준 기록을 자동 교체하지 않고 실행을 중단합니다. 적용·Save 복구 기록을 확인해 주세요.");
                    return;
                }
                var state=new CcmSaveObservation {
                    startedUtcTicks=DateTime.UtcNow.Ticks,
                    documentsRoot=Path.GetFullPath(documents).TrimEnd('\\','/'),
                    baseline=Scan(documents,item).ToDictionary(x=>x.source,Stamp,StringComparer.OrdinalIgnoreCase)
                };
                Library.WriteBoundJson(path,state,predecessor);
            }
        }
        static List<CcmSaveRecord> All(string directory)
        {MoveJournalWriter.JournalProof proof;return All(directory,out proof);}
        static List<CcmSaveRecord> All(string directory,out MoveJournalWriter.JournalProof proof)
        {
            string index=Path.Combine(directory,"index.json");
            return Library.ReadBoundJson<List<CcmSaveRecord>>(index,8*1024*1024,out proof)??new List<CcmSaveRecord>();
        }
        // Two Hangar instances can run in the same Windows session. An
        // immutable object hash protects copied Save bytes, but it does not
        // serialize the read/modify/write cycle of index.json. FileShare.None
        // is enforced by the OS across processes, not just within this app.
        // The lock lives only in CASE20's managed archive, never in a player's
        // Documents, original Save, Bank or the SC2 installation.
        static FileStream LockArchiveWriter(string directory)
        {
            NoLinks(directory);
            Directory.CreateDirectory(Data.IoPath(directory));
            string path=Path.Combine(directory,"capture.lock");
            NoLinks(path);
            FileStream held;
            try {held=new FileStream(Data.IoPath(path),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException error)
            {
                throw new IOException("다른 격납고에서 같은 캠페인의 세이브 보관·시점 기록이 진행 중입니다. 기존 원장을 유지하고 실행을 중단했습니다. 잠시 후 다시 시도해 주세요.",error);
            }
            try{NoLinks(path);return held;}
            catch{held.Dispose();throw;}
        }
        // The optional callback belongs only to isolated development QA. It
        // creates deterministic source-file races after the initial scan;
        // normal launcher callers never supply it.
        internal static int Capture(string root,string documents,Campaign item
            )
        {
            if(!CampaignApplyMode.ForCcm(item))return 0;
            string directory=Folder(root,item);
            string accounts=Path.GetFullPath(Path.Combine(documents,"StarCraft II","Accounts")).TrimEnd('\\')+"\\";
            if(directory.StartsWith(accounts,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("세이브 원본 폴더 안에는 백업을 저장할 수 없습니다.");
            // Acquire before Scan/All, and retain through the final index
            // replace. A competing writer must fail closed; it cannot merge
            // from a stale index snapshot or silently overwrite this capture.
            using(var writer=LockArchiveWriter(directory))
            {
                RefusePending(directory);
                return CaptureUnderLock(root,directory,documents,item
                    );
            }
        }
        static int CaptureUnderLock(string root,string directory,string documents,Campaign item
            )
        {
            var snapshot=Scan(documents,item,root);
            string observationPath=Path.Combine(directory,"observation.json");
            MoveJournalWriter.JournalProof observationProof;
            CcmSaveObservation observation=Library.ReadBoundJson<CcmSaveObservation>(observationPath,8*1024*1024,out observationProof);
            // A shared campaign map can have a newer, pre-existing Save from
            // another application. Prefer an actually observed candidate;
            // preserve unobserved candidates only as non-launchable evidence.
            var selected=snapshot.GroupBy(x=>x.account+"|"+x.kind)
                .Select(group=>group.OrderByDescending(x=>ObservedSince(x,observation))
                    .ThenByDescending(x=>x.modifiedUtcTicks).ThenBy(x=>x.source).First()).ToArray();
            // Pin every selected source for the entire copy + index publish.
            // FileShare.Read denies other Windows writers, deletion and
            // rename, including an independent Hangar. Size, mtime and map
            // alone cannot detect an in-place, same-length Save replacement.
            var sourceHandles=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
            var sourceHashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var objectHandles=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach(var row in selected)
                {
                    var held=new FileStream(row.source,FileMode.Open,FileAccess.Read,FileShare.Read);
                    sourceHandles.Add(row.source,held);
                    if(held.Length!=row.bytes||
                        File.GetLastWriteTimeUtc(row.source).Ticks!=row.modifiedUtcTicks||
                        CcmSaveMetadata.ReadMap(row.source)!=row.map)
                        throw new IOException("세이브 보관 직전 원본의 크기·시각·맵이 바뀌어 게시를 차단했습니다.");
                    using(var sha=SHA256.Create())
                        sourceHashes.Add(row.source,BitConverter.ToString(
                            sha.ComputeHash(held)).Replace("-","").ToLowerInvariant());
                    if(!String.IsNullOrWhiteSpace(row.hubProof)&&row.sha256!=sourceHashes[row.source])
                        throw new IOException("허브 저장 소유 증명 이후 원본 바이트가 달라 보관하지 않았습니다.");
                    held.Position=0;
                }
            // Scanning and copying are not atomic across all source files.
            // Recheck the entire candidate set before publishing the index:
            // a newer save created during capture must not silently leave
            // the previously scanned, older save marked as the newest.
            Action requireStableSnapshot=()=>{
                var current=Scan(documents,item,root);
                if(current.Count!=snapshot.Count)
                    throw new IOException("저장 보관 중 새 저장 파일이 생기거나 기존 파일이 사라졌습니다. 오래된 저장을 최신으로 기록하지 않았습니다.");
                var pinned=new Dictionary<string,CcmSaveRecord>(StringComparer.OrdinalIgnoreCase);
                foreach(var row in snapshot)
                {
                    if(pinned.ContainsKey(row.source))
                        throw new IOException("세이브 원본 경로가 중복되어 보관을 중단했습니다.");
                    pinned.Add(row.source,row);
                }
                foreach(var row in current)
                {
                    CcmSaveRecord original;
                    if(!pinned.TryGetValue(row.source,out original)||
                        original.account!=row.account||original.kind!=row.kind||
                        original.map!=row.map||original.bytes!=row.bytes||
                        original.modifiedUtcTicks!=row.modifiedUtcTicks||
                        (!String.IsNullOrWhiteSpace(original.hubProof)&&original.sha256!=row.sha256))
                        throw new IOException("저장 보관 도중 현재 저장 목록·소유 계정·맵·수정 시각이 변경됐습니다. 최신 저장을 다시 확인해 주세요.");
                }
                // Also verify exact bytes, not only metadata; a device or
                // external process may have bypassed Windows share locks.
                foreach(var row in selected)
                {
                    var held=sourceHandles[row.source];
                    held.Position=0;
                    string currentHash;
                    using(var sha=SHA256.Create())currentHash=BitConverter.ToString(
                        sha.ComputeHash(held)).Replace("-","").ToLowerInvariant();
                    if(!String.Equals(currentHash,sourceHashes[row.source],
                        StringComparison.OrdinalIgnoreCase))
                        throw new IOException("보관 게시 직전 원본 Save 바이트가 달라져 자동 게시를 거부했습니다.");
                    held.Position=0;
                }
            };
            if(selected.Length==0)
            {
                requireStableSnapshot();
                return 0;
            }
            MoveJournalWriter.JournalProof indexProof;
            var saved=All(directory,out indexProof);
            string objects=Path.Combine(directory,"files");
            Directory.CreateDirectory(objects);NoLinks(objects);
            foreach(var row in selected)
            {
                string temp=Path.Combine(objects,Guid.NewGuid().ToString("N")+".partial");
                try
                {
                    // Deny concurrent writers/deletion for the entire copy.
                    // Failure aborts deactivation before any map/mod is removed.
                    var input=sourceHandles[row.source];
                    {
                        if(input.Length!=row.bytes||
                            File.GetLastWriteTimeUtc(row.source).Ticks!=row.modifiedUtcTicks)
                            throw new IOException("보관 시작 전에 최신 세이브가 변경됐습니다. 이전 저장으로 대체하지 않았습니다.");
                        if(CcmSaveMetadata.ReadMap(row.source)!=row.map)
                            throw new IOException("보관 도중 저장된 캠페인 맵이 변경됐습니다.");
                        row.sha256=sourceHashes[row.source];
                        string final=Path.Combine(objects,row.sha256+".SC2Save");
                        NoLinks(final);
                        if(!File.Exists(final))
                        {
                            input.Position=0;
                            using(var parents=new VerifiedRecycle.ParentPins(final))
                            using(var output=BulkCleanup.CreateDownloadStaging(temp))
                            {
                                bool moved=false;
                                try
                                {
                                    input.CopyTo(output);output.Flush(true);output.Position=0;
                                    if(output.Length!=row.bytes||
                                        Data.HashOpen(output,System.Threading.CancellationToken.None)!=row.sha256)
                                        throw new IOException("세이브 복사본의 검증값이 다릅니다.");
                                    parents.Verify();NoLinks(final);
                                    if(!Data.CheckedAttributes(final).HasValue)
                                    {BulkCleanup.RenameVerifiedHandle(output,final);moved=true;}
                                }
                                finally
                                {
                                    if(!moved)try{BulkCleanup.DiscardDownloadStaging(output);}
                                    catch(IOException){}catch(UnauthorizedAccessException){}
                                }
                            }
                        }
                        // Protect the verified content object against deletion
                        // or replacement until the index is published too.
                        FileStream pinnedObject;
                        if(!objectHandles.TryGetValue(final,out pinnedObject))
                        {
                            NoLinks(final);
                            pinnedObject=new FileStream(final,FileMode.Open,FileAccess.Read,FileShare.Read);
                            objectHandles.Add(final,pinnedObject);
                            BulkCleanup.FileIdentity(pinnedObject);
                            if(!String.Equals(Data.HashOpen(pinnedObject,System.Threading.CancellationToken.None),
                                row.sha256,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("기존 세이브 백업이 변경됐습니다.");
                        }
                        if(pinnedObject.Length!=row.bytes)
                            throw new IOException("세이브 백업 크기가 변경됐습니다.");
                        if(File.GetLastWriteTimeUtc(row.source).Ticks!=row.modifiedUtcTicks)
                            throw new IOException("복사 도중 세이브 수정 시각이 변경됐습니다. 보관을 중단했습니다.");
                    }
                    row.copiedUtcTicks=DateTime.UtcNow.Ticks;
                    row.observedDuringApplication=ObservedSince(row,observation);
                    var prior=saved.FirstOrDefault(x=>x.account==row.account&&x.kind==row.kind&&x.sha256==row.sha256);
                    if(prior!=null)row.observedDuringApplication|=prior.observedDuringApplication;
                    saved.RemoveAll(x=>x.account==row.account&&x.kind==row.kind&&x.sha256==row.sha256);
                    saved.Add(row);
                }
                finally{/* Staging cleanup is bound to the opened file handle above. */}
            }
            requireStableSnapshot();
            Library.RequireOptionalStateProof(observationPath,observationProof);
            Library.WriteBoundJson(Path.Combine(directory,"index.json"),saved,indexProof);
            return selected.Length;
            }
            finally {
                foreach(var held in objectHandles.Values)held.Dispose();
                foreach(var held in sourceHandles.Values)held.Dispose();
            }
        }
        internal static bool HasStoredFile(string root,Campaign item,CcmSaveRecord row)
        {
            if(row==null||!Regex.IsMatch(row.sha256??"",@"\A[0-9a-fA-F]{64}\z")||row.bytes<=0)return false;
            string path=Path.Combine(Folder(root,item),"files",row.sha256+".SC2Save");
            NoLinks(path);return File.Exists(path)&&new FileInfo(path).Length==row.bytes;
        }
        internal static List<CcmSaveRecord> Latest(string root,Campaign item,string documents=null)
        {
            RefusePending(Folder(root,item));
            var ownedMaps=OwnedMaps(item);
            // Older/synthetic campaign cards may have no installed map
            // manifest yet. An empty picker is safe; capture/observe still
            // fail closed because they must prove ownership before copying.
            if(ownedMaps.Count==0)return new List<CcmSaveRecord>();
            return All(Folder(root,item)).Where(x=>!IsReservedLotvFixtureSave(x.source)&&
                    (documents==null||
                    SourceWithinDocuments(x.source,documents))&&
                    x.campaign==item.id&&x.version==item.versionKey&&
                    x.slot==item.slot&&CcmSaveMetadata.Family(x.map)==item.slot&&
                    (ownedMaps.Contains(x.map)||CertifiedHubSource(root,documents,item,x)!=null))
                .GroupBy(x=>x.account+"|"+x.kind)
                .Select(g=>g.OrderByDescending(x=>x.observedDuringApplication)
                    .ThenByDescending(x=>x.modifiedUtcTicks).ThenByDescending(x=>x.copiedUtcTicks).First())
                .OrderBy(x=>x.account).ThenBy(x=>x.kind).ToList();
        }
        internal static string ValidatedFile(string root,Campaign item,CcmSaveRecord row,
            string documents=null)
        {
            RefusePending(Folder(root,item));
            if(documents!=null&&(row==null||!SourceWithinDocuments(row.source,documents)))
                throw new InvalidDataException("원본 저장의 계정·프로필 경로가 현재 스타2 Documents 폴더와 다릅니다.");
            if(row==null||IsReservedLotvFixtureSave(row.source)||row.campaign!=item.id||
                row.version!=item.versionKey||row.slot!=item.slot||
                !Regex.IsMatch(row.sha256??"",@"\A[0-9a-f]{64}\z")||
                CcmSaveMetadata.Family(row.map)!=item.slot||!OwnedSaveRecord(root,documents,item,row)||
                String.IsNullOrWhiteSpace(row.account)||
                !String.Equals(SourceOwner(row.source),row.account,StringComparison.OrdinalIgnoreCase)||
                (row.kind!="latest"&&row.kind!="victory"))
                throw new InvalidDataException("선택한 세이브가 적용 캠페인·버전의 보관 기록과 다릅니다.");
            // Require the account and chosen kind to exist in this exact
            // campaign/version's index, not merely in a supplied row.
            var pinned=All(Folder(root,item)).Where(x=>
                x.campaign==row.campaign&&x.version==row.version&&x.slot==row.slot&&
                x.account==row.account&&x.kind==row.kind&&
                String.Equals(x.source,row.source,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(x.map,row.map,StringComparison.OrdinalIgnoreCase)&&
                x.sha256==row.sha256&&x.bytes==row.bytes).ToArray();
            if(pinned.Length!=1)
                throw new InvalidDataException("선택한 계정·저장 종류·버전이 보관 원장과 일치하지 않습니다.");
            string path=Path.Combine(Folder(root,item),"files",row.sha256+".SC2Save");
            NoLinks(path);
            if(!File.Exists(path)||new FileInfo(path).Length!=row.bytes||
                !String.Equals(Data.Hash(path),row.sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("선택한 세이브 복사본이 없거나 변경됐습니다.");
            if(!String.Equals(CcmSaveMetadata.ReadMap(path),row.map,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("선택한 저장 파일의 내부 맵이 캠페인 백업 기록과 다릅니다.");
            return path;
        }
        internal static string ValidatedManualFile(string root,Campaign item,string selected,
            string documents=null)
        {
            RefusePending(Folder(root,item));
            if(String.IsNullOrWhiteSpace(selected)||
                !String.Equals(Path.GetExtension(selected),".SC2Save",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("검증할 SC2 저장 파일을 선택해 주세요.");
            string file=Path.GetFullPath(selected);
            if(IsReservedLotvFixtureSave(file))
                throw new InvalidDataException("CASE20 시험용 저장 파일은 실제 사용자 저장으로 불러오지 않습니다.");
            if(documents!=null&&!SourceWithinDocuments(file,documents))
                throw new InvalidDataException("현재 스타2 Documents의 계정·프로필에 속하는 저장 원본만 선택할 수 있습니다.");
            NoLinks(file);
            if(!File.Exists(file)||new FileInfo(file).Length==0)
                throw new IOException("선택한 저장 파일을 읽을 수 없습니다.");
            string hash;long bytes;
            // Deny concurrent writers during validation. We never hand the
            // source path to SC2Switcher, only its verified saved copy.
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var sha=SHA256.Create())
            {
                bytes=input.Length;
                hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
            }
            // Raw SC2 saves do not reliably expose a custom campaign
            // version. Restrict manual launch to an identical indexed source.
            var rows=All(Folder(root,item)).Where(x=>
                x.campaign==item.id&&x.version==item.versionKey&&x.slot==item.slot&&
                String.Equals(x.sha256,hash,StringComparison.OrdinalIgnoreCase)&&
                x.bytes==bytes&&!String.IsNullOrWhiteSpace(x.source)&&
                String.Equals(Path.GetFullPath(x.source),file,StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if(rows.Length!=1)
                throw new InvalidDataException("이 저장 파일의 계정·캠페인·버전 소유 기록이 없습니다. 먼저 이 캠페인의 저장을 보관한 뒤 다시 선택해 주세요. '저장된 게임 즉시 불러오기'는 보관 원장과 일치하는 저장만 게임 내 Load 메뉴에서 불러옵니다.");
            if(!String.Equals(SourceOwner(file),rows[0].account,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("원본 저장 파일의 실제 계정 경로가 보관 원장과 다릅니다.");
            if(!String.Equals(CcmSaveMetadata.ReadMap(file),rows[0].map,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("현재 저장 파일의 내부 맵이 해당 캠페인의 검증된 복사본과 다릅니다.");
            // SC2 could write recovery/lock data when loading a Save. Direct
            // opening must not pass the user's original file to the game.
            return ValidatedFile(root,item,rows[0],documents);
        }
    }
    public sealed partial class Library
    {
        // Set by the interactive launcher. Isolated callers must explicitly
        // use fixture Documents; low-level regression suites never read users' saves.
        internal string CcmSaveDocuments;
        internal string LastCcmSaveBackup;
        internal void CaptureCcmSaves(Campaign item)
        {
            if(item==null||!CampaignApplyMode.ForCcm(item))return;
            RequireVanillaCcmSaveDocuments();
            int count=CcmSaveArchive.Capture(Root,CcmSaveDocuments,item);
            LastCcmSaveBackup="마지막 저장·승리 저장 복사 보관: "+count+"개";
        }
        internal void CaptureCcmSaves(string id,string version)
        {
            if(String.IsNullOrEmpty(id)&&String.IsNullOrEmpty(version))return;
            if(String.IsNullOrWhiteSpace(id)||String.IsNullOrWhiteSpace(version))
                throw new InvalidDataException("활성 CCM Save 보관에 캠페인 ID와 버전이 모두 필요합니다.");
            var item=FindVersion(id,version);
            if(item==null)throw new InvalidDataException("활성 CCM Save 보관에 사용할 정확한 캠페인 버전을 찾을 수 없습니다.");
            try{CaptureCcmSaves(item);}
            catch(CcmSaveArchive.IncompleteSave error)
            {
                LastCcmSaveBackup="저장 자동 보관 보류 · 캠페인 적용 계속 · 기존 저장 유지 · "+error.Message;
            }
        }
        internal bool ObserveCcmSaves(Campaign item,bool replace)
        {
            if(item==null||!CampaignApplyMode.ForCcm(item))return true;
            if(String.IsNullOrWhiteSpace(CcmSaveDocuments)||!Directory.Exists(CcmSaveDocuments))
            {
                LastCcmSaveBackup="세이브 적용 시점 기록 실패 · 현재 Documents 경로를 확인할 수 없습니다.";
                return false;
            }
            try
            {
                CcmSaveArchive.Observe(Root,CcmSaveDocuments,item,replace);
                return true;
            }
            catch(Exception error)
            {
                LastCcmSaveBackup="세이브 적용 시점 기록 실패 · "+error.Message;
                return false;
            }
        }
        internal void CaptureAllVanillaCcmSaves(VanillaCcmState saved)
        {
            if(saved==null||saved.branches==null||saved.branches.Count==0)return;
            RequireVanillaCcmSaveDocuments();
            foreach(var branch in saved.branches)CaptureCcmSaves(branch.campaign,branch.versionKey);
        }
    }
    internal sealed class CcmResumeChoiceButton : MetalButton
    {
        internal string Heading,CampaignName,MissionName,SavedAt;
        readonly Font headingFont=new Font("맑은 고딕",12.5f,FontStyle.Bold);
        readonly Font nameFont=new Font("맑은 고딕",11f,FontStyle.Bold);
        readonly Font timeFont=new Font("맑은 고딕",9f);
        internal CcmResumeChoiceButton(){GradientSurface=true;Text="";TextAlign=ContentAlignment.TopLeft;}
        internal int RequiredHeight(Graphics graphics,int availableWidth)
        {
            float scale=graphics.DpiY/96f;
            int pad=(int)Math.Ceiling(20*scale),gap=(int)Math.Ceiling(8*scale);
            int width=Math.Max(1,availableWidth-pad*2);
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak;
            int heading=TextRenderer.MeasureText(graphics,Heading??"",headingFont,new Size(width,Int32.MaxValue),flags).Height;
            int campaign=TextRenderer.MeasureText(graphics,CampaignName??"",nameFont,new Size(width,Int32.MaxValue),flags).Height;
            int mission=TextRenderer.MeasureText(graphics,MissionName??"",nameFont,new Size(width,Int32.MaxValue),flags).Height;
            int time=TextRenderer.MeasureText(graphics,"가 00:00",timeFont,new Size(width,Int32.MaxValue),TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine).Height;
            return pad*2+heading+campaign+mission+time+gap*4;
        }
        internal Rectangle[] TextLayout(Graphics graphics)
        {
            float scale=graphics.DpiY/96f;
            int pad=(int)Math.Ceiling(20*scale),gap=(int)Math.Ceiling(8*scale);
            int width=Math.Max(1,Width-pad*2);
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak;
            int headingHeight=TextRenderer.MeasureText(graphics,Heading??"",headingFont,new Size(width,Int32.MaxValue),flags).Height;
            int nameHeight=TextRenderer.MeasureText(graphics,CampaignName??"",nameFont,new Size(width,Int32.MaxValue),flags).Height;
            int missionHeight=TextRenderer.MeasureText(graphics,MissionName??"",nameFont,new Size(width,Int32.MaxValue),flags).Height;
            int timeHeight=TextRenderer.MeasureText(graphics,"가 00:00",timeFont,new Size(width,Int32.MaxValue),TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine).Height;
            int nameTop=pad+headingHeight+gap*2;
            int missionTop=nameTop+nameHeight+gap;
            int timeTop=Math.Max(missionTop+missionHeight+gap,Height-pad-timeHeight);
            return new[]{new Rectangle(pad,pad,width,headingHeight),new Rectangle(pad,nameTop,width,nameHeight),
                new Rectangle(pad,missionTop,width,missionHeight),new Rectangle(pad,timeTop,width,timeHeight)};
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Color main=Enabled?GlassTheme.Text:GlassTheme.Muted;
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis;
            var boxes=TextLayout(e.Graphics);
            TextRenderer.DrawText(e.Graphics,Heading,headingFont,boxes[0],main,flags);
            int line=(boxes[0].Bottom+boxes[1].Top)/2;
            using(var pen=new Pen(Color.FromArgb(100,GlassTheme.Accent)))e.Graphics.DrawLine(pen,boxes[0].Left,line,boxes[0].Right,line);
            TextRenderer.DrawText(e.Graphics,CampaignName,nameFont,boxes[1],main,flags);
            TextRenderer.DrawText(e.Graphics,MissionName,nameFont,boxes[2],Enabled?GlassTheme.Accent:GlassTheme.Muted,flags);
            TextRenderer.DrawText(e.Graphics,SavedAt,timeFont,boxes[3],GlassTheme.Muted,TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        }
        protected override void Dispose(bool disposing)
        {if(disposing){headingFont.Dispose();nameFont.Dispose();timeFont.Dispose();}base.Dispose(disposing);}
    }
    internal sealed class CcmResumeSaveDialog : ThemeForm
    {
        internal const int NoSaveAutoCloseMilliseconds=5000;
        internal CcmSaveRecord Selected {get;private set;}
        internal bool HasSaveChoices {get;private set;}
        protected override bool ShowWithoutActivation
        {
            get
            {
                return base.ShowWithoutActivation;
            }
        }
        static string SaveMapLabel(CcmSaveRecord row,string gameRoot)
        {
            string name=Path.GetFileNameWithoutExtension(row.source??"");
            name=Regex.Replace(name,@"(?i)\s*(?:승리|Victory)\s*(?:\(\d+\))?\s*$","").Trim();
            name=Regex.Replace(name,@"\s*\(\d+\)\s*$","").Trim();
            if(Regex.IsMatch(name,@"[가-힣]"))return name;
            string title=CcmSaveMetadata.ReadMapTitle(gameRoot,row.map);
            return String.IsNullOrWhiteSpace(title)?"저장된 임무":title;
        }
        internal static string FormatSavedAt(long ticks)
        {
            if(ticks<=0)return "저장 시각 정보 없음";
            try {return new DateTime(ticks,DateTimeKind.Utc).AddHours(9).ToString("yyyy. MM. dd.  tt h:mm",System.Globalization.CultureInfo.GetCultureInfo("ko-KR"));}
            catch(ArgumentOutOfRangeException){return "저장 시각 정보 없음";}
        }
        internal CcmResumeSaveDialog(string root,Campaign item,string documents=null):this(root,item,documents,null){}
        internal CcmResumeSaveDialog(string root,Campaign item,string documents,string gameRoot)
        {
            Text=item.name+" 이어하기";StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
            MaximizeBox=false;MinimizeBox=false;Padding=new Padding(24);
            var records=CcmSaveArchive.Latest(root,item,documents)
                .Where(row=>row.observedDuringApplication&&CcmSaveArchive.HasStoredFile(root,item,row)).ToList();
            HasSaveChoices=records.Count>0;
            if(!HasSaveChoices){BuildNoSaveNotice();return;}
            ClientSize=new Size(840,420);MinimumSize=new Size(680,380);
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=3,ColumnCount=2};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,64));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,62));
            var heading=new Label {Text="어디서 이어갈까요?",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,
                ForeColor=GlassTheme.Text,Font=new Font(Font.FontFamily,17,FontStyle.Bold),AutoEllipsis=true};
            layout.Controls.Add(heading,0,0);layout.SetColumnSpan(heading,2);
            var viewport=new Panel {Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
            var cards=new TableLayoutPanel {Dock=DockStyle.Top,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent,100));viewport.Controls.Add(cards);
            layout.Controls.Add(viewport,0,1);layout.SetColumnSpan(viewport,2);
            var tips=new ToolTip {AutoPopDelay=10000};Disposed+=delegate {tips.Dispose();};
            string[] kinds={"victory","latest"};
            for(int column=0;column<kinds.Length;column++)
            {
                string kind=kinds[column];
                var row=records.Where(record=>record.kind==kind).OrderByDescending(record=>record.modifiedUtcTicks)
                    .ThenByDescending(record=>record.copiedUtcTicks).FirstOrDefault();
                string title=kind=="victory"?"마지막 승리 지점":"마지막 저장 지점";
                string mission=row==null?"저장된 지점이 없습니다.":SaveMapLabel(row,gameRoot);
                var button=new CcmResumeChoiceButton {Dock=DockStyle.Fill,Margin=new Padding(column==0?0:9,0,column==0?9:0,0),
                    Heading=title,CampaignName=item.name,MissionName=mission,SavedAt=row==null?"":FormatSavedAt(row.modifiedUtcTicks),Enabled=row!=null,
                    AccessibleName=title+" · "+item.name+" · "+mission+(row==null?"":" · "+FormatSavedAt(row.modifiedUtcTicks))};
                tips.SetToolTip(button,item.name+"\n"+mission+(row==null?"":"\n"+FormatSavedAt(row.modifiedUtcTicks)));
                if(row!=null)button.Click+=delegate {Selected=row;DialogResult=DialogResult.OK;};
                cards.Controls.Add(button,column,0);
            }
            bool arrangingCards=false;
            Action arrangeCards=()=> {
                if(arrangingCards || viewport.ClientSize.Width<=0 || cards.IsDisposed)return;
                arrangingCards=true;
                try {
                    // Reserve a scrollbar width while measuring to avoid a
                    // resize loop when long names cause vertical overflow.
                    int width=Math.Max(1,(viewport.ClientSize.Width-SystemInformation.VerticalScrollBarWidth)/2-18);
                    int height=1;
                    using(var graphics=CreateGraphics())
                        foreach(CcmResumeChoiceButton card in cards.Controls)
                            height=Math.Max(height,card.RequiredHeight(graphics,width)+card.Margin.Vertical);
                    int frame=Height-ClientSize.Height;
                    int required=height+64+62+Padding.Vertical+frame;
                    int available=Screen.FromControl(Owner??this).WorkingArea.Height;
                    MinimumSize=new Size(MinimumSize.Width,Math.Min(required,available));
                    // Docked children do not reliably contribute to WinForms scroll extent.
                    viewport.AutoScrollMinSize=new Size(0,height);
                    cards.Height=Math.Max(viewport.ClientSize.Height,height);
                    viewport.PerformLayout();
                }finally{arrangingCards=false;}
            };
            viewport.SizeChanged+=delegate {arrangeCards();};
            Shown+=delegate {arrangeCards();};
            var footer=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,
                Padding=new Padding(0,12,0,0),Margin=Padding.Empty,BackColor=Color.Transparent};
            var back=new MetalButton {Text="돌아가기",AccessibleName="돌아가기",DialogResult=DialogResult.Cancel,Size=new Size(124,42),Margin=Padding.Empty};
            back.Click+=delegate {Selected=null;};footer.Controls.Add(back);layout.Controls.Add(footer,0,2);layout.SetColumnSpan(footer,2);CancelButton=back;
            Controls.Add(layout);Shown+=delegate {CcmCampaignLaunchDialog.CenterOnLaunchOwner(this,Owner);};
        }
        void BuildNoSaveNotice()
        {
            ClientSize=new Size(540,190);MinimumSize=new Size(460,190);FormBorderStyle=FormBorderStyle.FixedDialog;
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,30));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
            layout.Controls.Add(new Label {Text="이어갈 저장 파일이 없습니다.",AccessibleName="이어갈 저장 파일이 없습니다.",Dock=DockStyle.Fill,
                TextAlign=ContentAlignment.MiddleCenter,ForeColor=GlassTheme.Text,Font=new Font(Font.FontFamily,13,FontStyle.Bold)},0,0);
            layout.Controls.Add(new Label {Text="5초 뒤 자동으로 닫힙니다.",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,ForeColor=GlassTheme.Muted},0,1);
            var close=new MetalButton {Text="닫기",AccessibleName="저장 없음 안내 닫기",DialogResult=DialogResult.Cancel,Size=new Size(110,40),Anchor=AnchorStyles.Right};
            layout.Controls.Add(close,0,2);CancelButton=close;Controls.Add(layout);
            var timer=new System.Windows.Forms.Timer {Interval=NoSaveAutoCloseMilliseconds};
            timer.Tick+=delegate {timer.Stop();DialogResult=DialogResult.Cancel;Close();};
            Shown+=delegate {CcmCampaignLaunchDialog.CenterOnLaunchOwner(this,Owner);timer.Start();};
            Disposed+=delegate {timer.Dispose();};
        }
    }

}
