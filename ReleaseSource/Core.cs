using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CampaignHangar
{
    public sealed class Campaign
    {
        public string id { get; set; }
        public string name { get; set; }
        public string version { get; set; }
        public string summary { get; set; }
        public string detail { get; set; }
        public string download { get; set; }
        public List<CampaignDownload> downloads { get; set; }
        public string source { get; set; }
        public string thumbnail { get; set; }
        public string[] categories { get; set; }
        public string[] images { get; set; }
        public string[] aliases { get; set; }
        public string kind { get; set; }
        public string updateNote { get; set; }
        public string sourceAuthor { get; set; }
        // Optional catalogue presentation fields; never change install paths.
        public string originalAuthor { get; set; }
        public string genre { get; set; }
        public string[] genres { get; set; }
        // Personal external connections created in the development channel
        // must not leak into the published client before a site release exists.
        public bool developmentOnly { get; set; }
        public string translator { get; set; }
        public string translatorUrl { get; set; }
        public string translatorLabel { get; set; }
        public string creditLabel { get; set; }
        public string evoDeveloper { get; set; }
        public string creatorUrl { get; set; }
        public string creatorLabel { get; set; }
        public string sourceFileName { get; set; }
        public string galleryGroup { get; set; }
        public string[] campaignGroups { get; set; }
        public string slot { get; set; }
        public string @base { get; set; }
        public string versionKey { get; set; }
        public string payloadManifestHash { get; set; }
        public string launcherMap { get; set; }
        public string installationMode { get; set; }
        public string launchMode { get; set; }
        public string launcherExecutable { get; set; }
        public string standaloneZipHash { get; set; }
        public string[] episodeMaps { get; set; }
        public string dedicatedManifestUrl { get; set; }
        public string dedicatedManifestSha256 { get; set; }
        public string dedicatedEnglishManifestUrl { get; set; }
        public string dedicatedEnglishManifestSha256 { get; set; }
        // Optional site-owned official publisher download contract.
        // It is read with the catalogue but never fetched until Install.
        public string officialPublisherPage { get; set; }
        public string officialDownloadUrl { get; set; }
        public string officialZipFileName { get; set; }
        public string officialZipSha256 { get; set; }
        public long officialZipBytes { get; set; }
        // CASE 20: version-pinned creator originals + Korean-only delta.
        // Metadata is read from the site catalogue; downloads are only made
        // by the explicit Install command, never by card/catalogue rendering.
        public string authorSourceCampaignKey { get; set; }
        public string authorSourcePlanUrl { get; set; }
        public string authorSourcePlanSha256 { get; set; }
        public string authorPatchUrl { get; set; }
        public string authorPatchSha256 { get; set; }
        public long authorPatchBytes { get; set; }
        public int dedicatedInstallerVersion { get; set; }
        public int dedicatedEpisodeCount { get; set; }
        public List<OwnedFile> files { get; set; }
        public override string ToString() { return name; }
    }
    public sealed class PayloadFileDigest
    {
        public string path { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
    }
    public sealed class OwnedFile
    {
        public string path { get; set; }
        public string hash { get; set; }
        public bool directory { get; set; }
        public string backup { get; set; }
    }
    public sealed class CampaignDownload
    {
        public string url { get; set; }
        public string label { get; set; }
    }
    public sealed class State
    {
        internal Data.CrcReadFailure approvedCrc;
        public string active { get; set; }
        public string previousActive { get; set; }
        public string versionKey { get; set; }
        public string gameRoot { get; set; }
        // Records the mode that actually completed, separately from next-use preferences.
        // Older states leave this null and are verified once on the next explicit apply.
        public string applyMode { get; set; }
        public List<OwnedFile> files { get; set; }
        public List<OwnedFile> originals { get; set; }
        public List<string> createdDirectories { get; set; }
        public Dictionary<string,string> createdDirectoryIdentities { get; set; }
        public List<OwnedFile> managed { get; set; }
        public bool movedDeployment { get; set; }
        public State()
        {
            files = new List<OwnedFile>();
            originals = new List<OwnedFile>();
            createdDirectories = new List<string>();
            managed = new List<OwnedFile>();
        }
    }
    // Read-only diagnosis. Recovery is a separate, explicitly confirmed action.
    public sealed class ActiveRepairInspection
    {
        public string campaign { get; set; }
        public string gameRoot { get; set; }
        public bool canRepair { get; set; }
        public string blockedReason { get; set; }
        public List<string> missing { get; set; }
        public List<string> changed { get; set; }
        public ActiveRepairInspection()
        {
            missing = new List<string>();
            changed = new List<string>();
        }
        public int IssueCount { get { return missing.Count + changed.Count; } }
    }
    public class Journal
    {
        public string gameRoot { get; set; }
        public State before { get; set; }
        public List<string> paths { get; set; }
        public List<string> existed { get; set; }
        public List<OwnedFile> snapshots { get; set; }
        public List<DeploymentMove> moves { get; set; }
        public bool committed { get; set; }
        public string activeBeforeSha256 { get; set; }
        public string activeBeforeIdentity { get; set; }
        public string activeAfterSha256 { get; set; }
        internal byte[] activeBeforeBytes;
    }
    // Older journals omit the optional active-state publication proofs.
    // A recovery checkpoint is the same schema with a shorter pending prefix
    // and an anchor to the exact, immutable original journal bytes.
    public sealed class MoveRecoveryJournal : Journal
    {
        public string recoveryOriginalSha256 { get; set; }
    }
    // A separately durable, resumable COMMIT record for user-approved
    // interrupted-apply evidence review. Deleting two independent Windows
    // files cannot be one atomic operation: this single pending journal
    // remains the authoritative launch blocker until all verified copies
    // exist, every original is accounted for and the commit rename succeeds.
    internal sealed class CcmReviewMarker
    {
        public string name { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
        public string identity {get;set;}
    }
    internal sealed class CcmReviewTransaction
    {
        public int schema { get; set; }
        public string token { get; set; }
        public int proofSchema {get;set;}
        public string physicalIdentity {get;set;}
        // The anchor is a second durable copy OUTSIDE the published folder.
        // Old schema-2 reviews without this flag remain readable; all newly
        // created reviews require a matching anchor before launch.
        public bool anchorRequired { get; set; }
        public bool saveEvidenceIncludesFolders { get; set; }
        // Schema-2 backward compatibility: older pending journals pinned
        // only observation/index SHA. New reviews opt into the V3 physical
        // archived-Save evidence; never reinterpret an in-flight V1/V2 hash.
        public bool saveEvidenceIncludesPhysicalCopies { get; set; }
        public string campaign { get; set; }
        public string versionKey { get; set; }
        public string applyMode { get; set; }
        public string gameRoot { get; set; }
        public string activeSha256 { get; set; }
        public string vanillaSha256 { get; set; }
        public string saveEvidenceSha256 { get; set; }
        // Inactive-state recovery is allowed only with a committed managed
        // removal journal tied to the original pre-mutation intent.
        public string removalArchive { get; set; }
        public string removalJournalSha256 { get; set; }
        public List<CcmReviewMarker> markers { get; set; }
        public string startedUtc { get; set; }
    }
    internal sealed class CcmMutationIntent
    {
        public int schema { get; set; }
        public int proofSchema {get;set;}
        public string physicalIdentity {get;set;}
        public string caseId { get; set; }
        public string operation { get; set; }
        public string storage { get; set; }
        public string gameRoot { get; set; }
        public string activeBeforeSha256 { get; set; }
        public string vanillaBeforeSha256 { get; set; }
        public bool? saveObservationPendingBefore { get; set; }
        public bool? bankRecoveryPendingBefore { get; set; }
    }
    internal sealed class CcmReviewSeal
    {
        public int schema { get; set; }
        public string token { get; set; }
        public string transactionSha256 { get; set; }
        public int markerCount { get; set; }
        public bool gameTransactionAbsent { get; set; }
        public bool vanillaTransactionAbsent { get; set; }
        public bool bankTransactionAbsent { get; set; }
        public bool saveObservationPendingAbsent { get; set; }
        public int proofSchema {get;set;}
        public string physicalIdentity {get;set;}
        public Dictionary<string,string> archivedIdentities {get;set;}
    }
    public sealed class DeploymentMove
    {
        public string source { get; set; }
        public string destination { get; set; }
        public OwnedFile node { get; set; }
    }
    internal sealed class CopyStagingIntent
    {
        public string token { get; set; }
        public string source { get; set; }
        public string destination { get; set; }
        public string partial { get; set; }
        public OwnedFile node { get; set; }
    }
    // The before-state and paths are fixed for the lifetime of a move
    // transaction. Preserve the existing complete journal.json format and
    // publish each additional move BEFORE performing its filesystem action.
    // Cache only immutable serialized fragments, never a recovery decision.
    internal sealed class MoveJournalWriter
    {
        static readonly Encoding Utf8=new UTF8Encoding(false);
        readonly Journal activeJournal;
        readonly string path;
        readonly byte[] prefix;
        readonly int prefixCharacters;
        readonly List<byte[]> records=new List<byte[]>();
        long recordCharacters;
        bool published,committed;
        internal sealed class JournalProof
        {
            internal string sha,identity;
        }
        JournalProof previous;
        internal static JournalProof ReadProof(string target)
        {
            CcmSaveArchive.NoLinks(target);
            using(var parents=new VerifiedRecycle.ParentPins(target))
            using(var stream=new FileStream(Data.IoPath(target),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var proof=new JournalProof{identity=BulkCleanup.FileIdentity(stream),
                    sha=Data.HashOpen(stream,System.Threading.CancellationToken.None)};
                parents.Verify();return proof;
            }
        }
        internal static void RequireProof(JournalProof actual,JournalProof expected,bool renamed=false)
        {
            // ReplaceFile may transfer the old creation time onto the new
            // file. Verify volume/file index across that exact operation;
            // outside it require the full recorded physical identity.
            if(expected==null||actual.sha!=expected.sha||
                (renamed?String.Join(":",actual.identity.Split(':').Take(3))!=String.Join(":",expected.identity.Split(':').Take(3)):
                actual.identity!=expected.identity))
                throw new IOException("The deployment journal changed outside the current writer.");
        }
        internal MoveJournalWriter(string path,Journal journal)
        {
            if(journal==null||journal.before==null||journal.paths==null||
                journal.moves==null||journal.moves.Count!=0||journal.committed)
                throw new InvalidDataException("A fresh move journal is required.");
            this.path=path;activeJournal=journal;
            string header=Data.Json.Serialize(new{gameRoot=journal.gameRoot,before=journal.before,
                paths=journal.paths,existed=journal.existed,snapshots=journal.snapshots});
            string start=header.Substring(0,header.Length-1)+",\"moves\":[";
            prefixCharacters=start.Length;
            prefix=Utf8.GetBytes(start);
        }
        internal void AdoptPrepared(Journal journal)
        {
            if(published||journal==null||journal.moves==null||journal.moves.Count!=0||journal.committed)
                throw new InvalidOperationException("Fresh prepared journal required.");
            byte[] expected=Utf8.GetBytes(Data.Json.Serialize(journal));
            var proof=ReadProof(path);
            using(var sha=SHA256.Create())
                if(proof.sha!=BitConverter.ToString(sha.ComputeHash(expected)).Replace("-","").ToLowerInvariant())
                    throw new IOException("Prepared move journal changed before adoption.");
            previous=proof;published=true;
        }
        internal void Begin()
        {
            if(published)throw new InvalidOperationException("Move journal already published.");
            Save(null,0,false,true);
            published=true;
        }
        // Publish the *directory* only after its complete first journal
        // has been written. A process death or failed first write must
        // not leave a live transaction directory without recovery evidence.
        internal void BeginPreparedDirectory()
        {
            if(published)throw new InvalidOperationException("Move journal already published.");
            string final=Path.GetDirectoryName(path);
            if(Data.CheckedAttributes(final).HasValue)
                throw new IOException("전환 작업 폴더가 이미 존재합니다. 복구 기록을 보존합니다.");
            string staging=Data.Under(Path.GetDirectoryName(final),"move-journal-prep-"+Guid.NewGuid().ToString("N"));
            if(Data.CheckedAttributes(staging).HasValue)
                throw new IOException("전환 준비 폴더가 이미 존재합니다.");
            using(var scope=new Storage.InstallWorkScope(staging))
            {
                string prepared=Data.Under(staging,Path.GetFileName(path));
                Save(null,0,false,true,prepared);
                scope.RecordVerified(prepared,previous.sha,System.Threading.CancellationToken.None);
                Library.WriteActiveBeforeBackup(scope,activeJournal);
                scope.RequireRecordedTree(true);
                string identity=Storage.InstallDirectoryIdentity(staging);
                string shape=Library.ShapeHash(staging);
                scope.RequireRecordedTree(true);
                scope.Dispose();
                Storage.RequireInstallDirectoryIdentity(staging,identity);
                Library.MoveShapeNode(staging,final,shape);
                Storage.RequireInstallDirectoryIdentity(final,identity);
                RequireProof(ReadProof(path),previous);
            }
            published=true;
        }
        internal void Record(DeploymentMove move)
        {
            if(!published||committed)throw new InvalidOperationException("Move journal not writable.");
            if(move==null||move.node==null||String.IsNullOrEmpty(move.node.hash))
                throw new InvalidDataException("Missing move recovery evidence.");
            string json=Data.Json.Serialize(move);
            byte[] record=Utf8.GetBytes(json);
            Save(record,json.Length,false,false);
            // A failed write leaves the prior published state authoritative.
            records.Add(record);
            recordCharacters+=json.Length;
        }
        // A complete write-ahead plan is safe for same-volume renames:
        // recovery already verifies source-only entries for moves not begun.
        // Cross-volume copy sidecars retain their original one-move protocol.
        internal void RecordRenameBatch(List<DeploymentMove> moves)
        {
            if(!published||committed)throw new InvalidOperationException("Move journal not writable.");
            if(moves==null||moves.Count==0)return;
            var json=new List<string>();
            foreach(var move in moves)
            {
                if(move==null||move.node==null||String.IsNullOrEmpty(move.node.hash)||
                    !Storage.SameVolume(move.source,move.destination))
                    throw new InvalidDataException("Only verified same-volume rename plans may be batched.");
                json.Add(Data.Json.Serialize(move));
            }
            string combined=String.Join(",",json);
            Save(Utf8.GetBytes(combined),combined.Length,false,false);
            // Publish memory only after the full atomic durable file succeeds.
            foreach(string item in json){records.Add(Utf8.GetBytes(item));recordCharacters+=item.Length;}
        }
        internal void PrepareActiveState(string sha)
        {
            if(!published||committed||activeJournal.activeBeforeSha256==null||
                activeJournal.activeAfterSha256!=null||String.IsNullOrEmpty(sha))
                throw new InvalidOperationException("Active state publication is not writable.");
            activeJournal.activeAfterSha256=sha;
            Save(null,0,false,false);
        }
        internal string VerifiedCurrentSha()
        {
            if(!published||previous==null)throw new InvalidOperationException("Move journal is not published.");
            RequireProof(ReadProof(path),previous);return previous.sha;
        }
        internal void Commit()
        {
            if(!published||committed)throw new InvalidOperationException("Move journal not writable.");
            Save(null,0,true,false);
            committed=true;
        }
        void Save(byte[] extra,int extraCharacters,bool done,bool initial,string destination=null)
        {
            string target=destination??path;
            string tail=Data.Json.Serialize(new{committed=done,activeBeforeSha256=activeJournal.activeBeforeSha256,
                activeBeforeIdentity=activeJournal.activeBeforeIdentity,activeAfterSha256=activeJournal.activeAfterSha256});
            byte[] suffix=Utf8.GetBytes("],"+tail.Substring(1));
            int count=records.Count+(extra==null?0:1);
            long characters=prefixCharacters+recordCharacters+extraCharacters+
                Math.Max(0,count-1)+suffix.Length;
            if(characters>Data.Json.MaxJsonLength)
                throw new InvalidOperationException("Move journal exceeds the existing JSON size limit.");
            // Same complete temporary file and same-directory atomic replace
            // as Data.Write. Stream fragments to avoid a full-size transient
            // string allocation on every move; no append-only/torn journal.
            CcmSaveArchive.NoLinks(target);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(target)));
            if(!initial)RequireProof(ReadProof(target),previous);
            else if(Data.CheckedAttributes(target).HasValue)throw new IOException("Deployment journal already exists.");
            string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            using(var parents=new VerifiedRecycle.ParentPins(target))
            {
            using(var stream=new FileStream(Data.IoPath(temp),FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024))
            {
                stream.Write(prefix,0,prefix.Length);
                for(int i=0;i<records.Count;i++)
                {
                    if(i!=0)stream.WriteByte((byte)',');
                    stream.Write(records[i],0,records[i].Length);
                }
                if(extra!=null)
                {
                    if(records.Count!=0)stream.WriteByte((byte)',');
                    stream.Write(extra,0,extra.Length);
                }
                stream.Write(suffix,0,suffix.Length);
                stream.Flush(true);
            }
            var next=ReadProof(temp);
            parents.Verify();
            if(initial)
            {
                if(Data.CheckedAttributes(target).HasValue)throw new IOException("Deployment journal already exists.");
                File.Move(Data.IoPath(temp),Data.IoPath(target));
                RequireProof(ReadProof(target),next);
                previous=next;
            }
            else
            {
                RequireProof(ReadProof(target),previous);
                string displaced=target+".previous-"+Guid.NewGuid().ToString("N");
                if(Data.CheckedAttributes(displaced).HasValue)throw new IOException("Journal predecessor already exists.");
                parents.Verify();
                // Keep the exact predecessor through the atomic replacement.
                // If an outside writer won the final race, retain its data
                // and refuse further moves rather than delete the evidence.
                File.Replace(Data.IoPath(temp),Data.IoPath(target),Data.IoPath(displaced));
                var old=ReadProof(displaced);
                RequireProof(old,previous,true);
                var current=ReadProof(target);
                RequireProof(current,next,true);
                previous=current;
                try{Storage.DeleteExactInstallFile(displaced,old.sha,old.identity);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            }
        }
    }
    public static class Data
    {
        public const string Site = "https://sc2-campaign-archive.ddaheuk.workers.dev";
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16000000 };
        // Windows MAX_PATH is still enforced on some PCs, even when another
        // PC running the same build has LongPathsEnabled turned on. Use the
        // extended Win32 path only at the IO boundary, while keeping normal
        // absolute paths for safety checks, UI, manifests and comparisons.
        public static string IoPath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            string full;
            try { full = Path.GetFullPath(path); }
            catch (PathTooLongException)
            {
                // Only an already absolute, canonical path may bypass the
                // legacy managed length guard. In particular, never accept
                // relative dot segments in ZIP-derived paths here.
                if (!Path.IsPathRooted(path) || path.Split('\\').Any(p => p == "." || p == "..")) throw;
                full = path;
            }
            return full.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }
        public static string DisplayPath(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path.Substring(4);
            return path;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,
            SetLastError=true,ExactSpelling=true)]
        static extern uint GetFileAttributesW(string path);
        // One attribute probe replaces separate Directory.Exists, File.Exists
        // and GetAttributes calls. Missing nodes are normal during staging;
        // access denied and other IO failures must not masquerade as absence.
        internal static FileAttributes? PathAttributes(string path)
        {
            string io=IoPath(path);
            if(io.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))
            {
                // Preserve the existing managed UNC/share-root behavior.
                // GetFileAttributesW does not support every share root.
                return Directory.Exists(io)||File.Exists(io)?(FileAttributes?)File.GetAttributes(io):null;
            }
            uint attributes=GetFileAttributesW(io);
            if(attributes!=0xffffffffu)return (FileAttributes)attributes;
            int error=System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if(error==2||error==3)return null;
            throw new IOException("파일·폴더 속성을 확인하지 못했습니다: "+DisplayPath(io),
                new System.ComponentModel.Win32Exception(error));
        }
        internal static FileAttributes? CheckedAttributes(string path)
        {
            var attributes=PathAttributes(path);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("연결된 폴더·파일은 안전하게 처리할 수 없습니다.");
            return attributes;
        }
        // Windows can deny a directory rename while a security scanner briefly
        // opens one of its contents without FILE_SHARE_DELETE. Never override
        // ACLs or replace an existing directory. Retry only transient Win32
        // access/share violations while the source still exists.
        public static void MoveDirectoryWithRetry(string source, string destination)
        {
            source = IoPath(source);
            destination = IoPath(destination);
            int[] waits = { 100, 200, 350, 550, 800, 1200, 1600 };
            for (int attempt = 0; attempt <= waits.Length; attempt++)
            {
                if (Directory.Exists(destination) || File.Exists(destination))
                    throw new IOException("대상 폴더가 이미 존재합니다. 덮어쓰지 않았습니다: " + DisplayPath(destination));
                try { Directory.Move(source, destination); return; }
                catch (Exception error)
                {
                    if (!(error is UnauthorizedAccessException || error is IOException)) throw;
                    int win32 = error.HResult & 0xffff;
                    bool temporary = win32 == 5 || win32 == 32 || win32 == 33;
                    if (!temporary || attempt == waits.Length ||
                        !Directory.Exists(source) || Directory.Exists(destination) || File.Exists(destination))
                        throw new IOException("폴더 이동이 Windows에서 차단되었습니다. " +
                            "원본은 임의로 삭제하거나 다른 위치로 옮기지 않았습니다. " +
                            "검증된 프로그램의 보안 차단 기록과 파일 점유를 확인하세요.\n대상: " +
                            DisplayPath(destination), error);
                    System.Threading.Thread.Sleep(waits[attempt]);
                }
            }
        }
        public static string[] FilesRecursively(string directory, string pattern)
        {
            return Directory.GetFiles(IoPath(directory), pattern, SearchOption.AllDirectories)
                .Select(DisplayPath).ToArray();
        }
        public static string[] Entries(string directory)
        {
            return Directory.GetFileSystemEntries(IoPath(directory)).Select(DisplayPath).ToArray();
        }
        public static string Hash(string file)
        { return Hash(file, System.Threading.CancellationToken.None); }
        public static string Hash(string file, System.Threading.CancellationToken cancellation, Action<long, long> progress = null)
        {
            cancellation.ThrowIfCancellationRequested();
            // One leased read buffer, not a new 1 MiB FileStream buffer per file.
            using(var stream=new FileStream(IoPath(file),FileMode.Open,FileAccess.Read,
                FileShare.Read,1,FileOptions.SequentialScan))
                return HashOpen(stream,cancellation,progress,true);
        }
        [ThreadStatic] static byte[] idleHashBuffer;
        internal sealed class CrcReadFailure : IOException
        {
            internal readonly string path,identity;
            internal CrcReadFailure(FileStream file,IOException cause)
                :base("데이터 오류(CRC)로 파일을 읽지 못했습니다.\n"+DisplayPath(file.Name),cause)
            {
                path=DisplayPath(file.Name);
                try { identity=BulkCleanup.FileIdentity(file); }
                catch(IOException) { }
            }
        }
        internal static bool IsCrcError(Exception error)
        {
            for(;error!=null;error=error.InnerException)
            {
                var native=error as System.ComponentModel.Win32Exception;
                if(error.HResult==unchecked((int)0x80070017)||(native!=null&&native.NativeErrorCode==23))return true;
            }
            return false;
        }
        internal static string HashOpen(Stream stream, System.Threading.CancellationToken cancellation,
            Action<long,long> progress=null,bool buffered=false,byte[] scratch=null)
        {
            try { return HashContents(stream,cancellation,progress,buffered,scratch); }
            catch(IOException error)
            {
                var file=stream as FileStream;
                if(file==null||!IsCrcError(error))throw;
                throw new CrcReadFailure(file,error);
            }
        }
        static string HashContents(Stream stream,System.Threading.CancellationToken cancellation,
            Action<long,long> progress,bool buffered,byte[] scratch)
        {
            cancellation.ThrowIfCancellationRequested();
            if(progress==null)progress=TransitionIoProgress.HashProgress(stream);
            using (var sha = new SHA256CryptoServiceProvider())
            {
                byte[] digest;
                if (!buffered && !cancellation.CanBeCanceled && progress == null) digest = sha.ComputeHash(stream);
                else
                {
                    // Detach during callbacks so nested work never shares a live buffer.
                    var buffer = scratch ?? idleHashBuffer ?? new byte[1024 * 1024];
                    if(scratch==null)idleHashBuffer=null;
                    try
                    {
                    long completed = 0, total = stream.Length;
                    if (progress != null) progress(completed, total);
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int count = stream.Read(buffer, 0, buffer.Length);
                        if (count == 0) break;
                        sha.TransformBlock(buffer, 0, count, buffer, 0);
                        completed += count;
                        if (progress != null) progress(completed, total);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    digest = sha.Hash;
                    }
                    finally {if(scratch==null)idleHashBuffer=buffer;}
                }
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            }
        }
        // Bound the same open handle before allocating or decoding. UTF-8 uses at
        // most three bytes per UTF-16 code unit plus a possible BOM.
        internal static byte[] ReadRecordBytes(string file)
        {
            using(var input=new FileStream(IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read)){
                long size=input.Length;
                if(size>3L*Json.MaxJsonLength+3)
                    throw new InvalidDataException("관리 기록이 읽기 한도를 초과했습니다. 원본을 보존합니다: "+file);
                var bytes=new byte[(int)size];
                for(int offset=0;offset<bytes.Length;){
                    int n;
                    try { n=input.Read(bytes,offset,bytes.Length-offset); }
                    catch(IOException error)
                    {
                        if(!IsCrcError(error))throw;
                        throw new CrcReadFailure(input,error);
                    }
                    if(n==0)throw new EndOfStreamException(file);
                    offset+=n;
                }
                return bytes;
            }
        }
        public static T Read<T>(string file)
        {
            byte[] bytes=ReadRecordBytes(file);
            int first=bytes.Length>=3&&bytes[0]==239&&bytes[1]==187&&bytes[2]==191?3:0;
            var utf8=new UTF8Encoding(false,true);
            if(utf8.GetCharCount(bytes,first,bytes.Length-first)>Json.MaxJsonLength)
                throw new InvalidDataException("관리 기록의 문자 수가 한도를 초과했습니다: "+file);
            return Json.Deserialize<T>(utf8.GetString(bytes,first,bytes.Length-first));
        }
        // JSON property enumeration order is not an ownership change.
        // Compare every key/value (array order remains significant). File
        // SHA checks and persisted journal fingerprints remain byte-exact.
        internal static bool SameJson(string left,string right)
        {
            if(String.Equals(left,right,StringComparison.Ordinal))return true;
            if(left==null||right==null)return false;
            return SameJsonValue(Json.DeserializeObject(left),Json.DeserializeObject(right));
        }
        static bool SameJsonValue(object left,object right)
        {
            if(Object.Equals(left,right))return true;
            if(left==null||right==null)return false;
            var a=left as IDictionary<string,object>;var b=right as IDictionary<string,object>;
            if(a!=null||b!=null)
                return a!=null&&b!=null&&a.Count==b.Count&&a.All(x=>b.ContainsKey(x.Key)&&SameJsonValue(x.Value,b[x.Key]));
            var aa=left as System.Collections.IList;var bb=right as System.Collections.IList;
            if(aa==null||bb==null||aa.Count!=bb.Count)return false;
            for(int i=0;i<aa.Count;i++)if(!SameJsonValue(aa[i],bb[i]))return false;
            return true;
        }
        internal static bool SameState(object left,object right)
        {return SameJson(Json.Serialize(left),Json.Serialize(right));}
        public static void Write(string file, object value)
        {WriteTextAtomic(file,Json.Serialize(value));}
        static void WriteTextAtomic(string file,string text)
        {
            Directory.CreateDirectory(IoPath(Path.GetDirectoryName(file)));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(IoPath(temp), text, new UTF8Encoding(false));
            if (File.Exists(IoPath(file))) File.Replace(IoPath(temp), IoPath(file), null);
            else File.Move(IoPath(temp), IoPath(file));
        }
        // Dictionary keys only. Never use this result to open or change a file.
        internal static string ObservedPathKey(string root,string relative)
        {int ignored;return NormalizeUnder(root,relative,out ignored);}
        static string NormalizeUnder(string root,string relative,out int rootLength)
        {
            if (String.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(":"))
                throw new InvalidDataException("절대 경로 또는 비어 있는 경로는 사용할 수 없습니다.");
            string prefix = DisplayPath(IoPath(root)).TrimEnd('\\') + "\\";
            rootLength=prefix.Length-1;
            string full;
            try { full = Path.GetFullPath(Path.Combine(prefix, relative.Replace('/', '\\'))); }
            catch (PathTooLongException)
            {
                // Path.GetFullPath on older .NET/Windows configurations can
                // reject the absolute length before IO. Normalize relative
                // segments inside this known root without losing containment.
                var segments = new List<string>();
                foreach (string part in relative.Replace('/', '\\').Split('\\'))
                {
                    if (part.Length == 0 || part == ".") continue;
                    if (part == "..")
                    {
                        if (segments.Count == 0) throw new InvalidDataException("대상 폴더 밖으로 나가는 경로입니다.");
                        segments.RemoveAt(segments.Count - 1);
                    }
                    else segments.Add(part);
                }
                full = prefix + String.Join("\\", segments);
            }
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("대상 폴더 밖으로 나가는 경로입니다.");
            return full;
        }
        public static string Under(string root,string relative)
        {
            int rootLength;string full=NormalizeUnder(root,relative,out rootLength);
            for (string p = full; p != null && p.Length >= rootLength; p = Path.GetDirectoryName(p))
                CheckedAttributes(p);
            return full;
        }
        // Pure lexical validation is shared by preview and extraction. No
        // filesystem walk is needed for every central-directory entry.
        static readonly char[] ZipInvalidFileChars=Path.GetInvalidFileNameChars();
        static readonly HashSet<string> ZipDeviceNames=new HashSet<string>(
            new[]{"CON","PRN","AUX","NUL","CONIN$","CONOUT$"}.Concat(
                "123456789¹²³".SelectMany(n=>new[]{"COM"+n,"LPT"+n})),StringComparer.OrdinalIgnoreCase);
        internal static string NormalizeCcmZipRelative(string relative)
        {
            if (String.IsNullOrWhiteSpace(relative))
                throw new InvalidDataException("ZIP 경로가 비어 있습니다.");
            if(Path.IsPathRooted(relative)||relative.Contains(":"))
                throw new InvalidDataException("ZIP의 절대 경로 또는 드라이브 경로는 사용할 수 없습니다.");
            // Keep existing CCM separator and harmless dot-prefix compatibility,
            // but never materialize Windows device names or ambiguous aliases.
            var segments=new List<string>();
            foreach (string part in relative.Replace('/', '\\').Split('\\'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == ".." || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.EndsWith(".", StringComparison.Ordinal) ||
                    part.IndexOfAny(ZipInvalidFileChars) >= 0)
                    throw new InvalidDataException("ZIP에 안전하지 않은 Windows 경로가 있습니다.");
                int dot=part.IndexOf('.');
                string stem = (dot<0?part:part.Substring(0,dot)).TrimEnd(' ');
                if (ZipDeviceNames.Contains(stem))
                    throw new InvalidDataException("ZIP에 Windows 예약 장치 이름이 있습니다.");
                segments.Add(part);
            }
            if(segments.Count==0)throw new InvalidDataException("ZIP 경로가 비어 있습니다.");
            return String.Join("\\",segments);
        }
        internal static string CcmZipDestination(string root, string relative)
        {
            return Under(root, NormalizeCcmZipRelative(relative));
        }
        // Only used with InstallWorkScope's freshly created private tree.
        // Its parent leases and RecordOpen check the physical destination
        // before publication. Do not traverse missing ancestors twice.
        internal static string PrivateImportPath(string root,string relative)
        {return Path.Combine(root,NormalizeCcmZipRelative(relative));}
        // ZipArchive seeks for every compressed member. A 1 MiB FileStream
        // buffer plus SequentialScan repeatedly reads large overlapping
        // regions for tiny entries. HashOpen uses an explicit large scratch
        // buffer for the single sequential digest instead.
        // ZipArchive materializes every entry on the first Entries access.
        // Check both declared and actual directory size first on the same stream.
        internal static ZipArchive OpenCampaignZip(string path,int limit=100000)
        {
            var input=new FileStream(IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read);
            try{return OpenCampaignZip(input,limit,false);}
            catch{input.Dispose();throw;}
        }
        internal sealed class ZipMemberFailure:IOException
        {
            internal ZipMemberFailure(string zip,string member,string reason,Exception cause=null)
                :base(reason+"\nZIP: "+zip+"\n내부 파일: "+member+"\n다시 받은 ZIP이나 다른 정상 ZIP을 선택하세요.",cause){}
        }
        static readonly uint[] zipCrcTable=BuildZipCrcTable();
        static uint[] BuildZipCrcTable()
        {
            var table=new uint[8*256];
            for(uint i=0;i<256;i++)
            {
                uint value=i;
                for(int bit=0;bit<8;bit++)value=(value>>1)^((value&1)==0?0u:0xedb88320u);
                table[i]=value;
            }
            for(int i=256;i<table.Length;i++)
            {
                uint value=table[i-256];
                table[i]=table[value&255]^(value>>8);
            }
            return table;
        }
        internal static int ReadZipMember(Stream input,byte[] buffer,ref uint crc,string zip,string member)
        {
            int count;
            try {count=input.Read(buffer,0,buffer.Length);}
            catch(InvalidDataException error){throw new ZipMemberFailure(zip,member,"ZIP 압축 데이터를 해제할 수 없습니다.",error);}
            catch(IOException error)
            {
                if(!IsCrcError(error))throw;
                throw new ZipMemberFailure(zip,member,"저장 장치에서 ZIP을 읽지 못했습니다(CRC).",error);
            }
            uint value=crc;
            var table=zipCrcTable;
            int i=0;
            for(;i<=count-8;i+=8)
            {
                uint word=value^(uint)(buffer[i]|buffer[i+1]<<8|buffer[i+2]<<16|buffer[i+3]<<24);
                value=table[1792+(byte)word]^table[1536+(byte)(word>>8)]^
                    table[1280+(byte)(word>>16)]^table[1024+(word>>24)]^
                    table[768+buffer[i+4]]^table[512+buffer[i+5]]^table[256+buffer[i+6]]^table[buffer[i+7]];
            }
            for(;i<count;i++)value=table[(value^buffer[i])&255]^(value>>8);
            crc=value;
            return count;
        }
        internal static ZipArchive OpenCampaignZip(Stream input,int limit=100000,bool leaveOpen=true,List<uint> memberCrcs=null)
        {
            if(!input.CanSeek)throw new InvalidDataException("ZIP의 크기를 확인할 수 없습니다.");
            long prior=input.Position;
            try{
                long length=input.Length;
                int count=(int)Math.Min(65557L,length);
                input.Position=length-count;
                using(var r=new BinaryReader(input,Encoding.UTF8,true)){
                    byte[] tail=r.ReadBytes(count);
                    int i=tail.Length-22;
                    while(i>=0&&(tail[i]!=80||BitConverter.ToUInt32(tail,i)!=0x06054b50))i--;
                    if(i<0)throw new InvalidDataException("ZIP 끝 기록이 없습니다. 다운로드 상태를 확인해 주세요.");
                    long end=length-count+i;
                    long entries=BitConverter.ToUInt16(tail,i+10);
                    long size=BitConverter.ToUInt32(tail,i+12);
                    long offset=BitConverter.ToUInt32(tail,i+16);
                    if(end>=20){
                        input.Position=end-20;
                        if(r.ReadUInt32()==0x07064b50){
                            r.ReadUInt32();
                            long record=r.ReadInt64();
                            if(record<0||record>end-76)throw new InvalidDataException("ZIP64 기록 범위 오류");
                            input.Position=record;
                            if(r.ReadUInt32()!=0x06064b50)throw new InvalidDataException("ZIP64 기록 오류");
                            input.Position=record+32;
                            entries=r.ReadInt64();size=r.ReadInt64();offset=r.ReadInt64();end=record;
                        }
                    }
                    if(entries<0||entries>limit||size<0||size>64L*1024*1024||offset<0||offset>end-size)
                        throw new InvalidDataException("ZIP 파일 수 또는 목록 크기가 안전 범위를 벗어납니다.");
                    input.Position=offset;
                    int actual=0;
                    while(input.Position<=end-4&&r.ReadUInt32()==0x02014b50){
                        if(++actual>entries||input.Position>offset+size-42)
                            throw new InvalidDataException("ZIP 파일 목록의 개수나 길이가 일치하지 않습니다.");
                        if(memberCrcs==null)input.Position+=24;
                        else
                        {
                            input.Position+=12;
                            memberCrcs.Add(r.ReadUInt32());
                            input.Position+=8;
                        }
                        int skip=r.ReadUInt16()+r.ReadUInt16()+r.ReadUInt16();
                        if(input.Position>offset+size-skip-12)throw new InvalidDataException("ZIP 파일 목록이 잘렸습니다.");
                        input.Position+=12+skip;
                    }
                    if(actual!=entries)throw new InvalidDataException("ZIP 항목 수가 일치하지 않습니다.");
                }
            }finally{input.Position=prior;}
            return new ZipArchive(input,ZipArchiveMode.Read,leaveOpen);
        }
        internal static FileStream OpenImportArchive(string path)
        {return new FileStream(IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.None);}
        // The existence of an orphan transaction directory used to block
        // operations while the recovery button reported no pending journal.
        // Preserve an empty orphan by rename; never discard unknown contents.
        internal static bool RecoverEmptyTransaction(string transaction)
        {
            var attributes=Data.CheckedAttributes(transaction);
            if (!attributes.HasValue) return true;
            if ((attributes.Value & FileAttributes.Directory) == 0)
                throw new IOException("전환 경로가 폴더가 아닙니다. 원본을 보존합니다: " + transaction);
            if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
                throw new IOException("연결된 전환 폴더는 자동 복구하지 않습니다: " + transaction);
            if (File.Exists(Path.Combine(transaction, "journal.json"))) return false;
            if (Directory.EnumerateFileSystemEntries(transaction).Any())
                throw new IOException("전환 기록이 없지만 복구 자료가 남아 있습니다. 자료를 삭제하지 않았습니다: " + transaction);
            Data.MoveDirectoryWithRetry(transaction, Path.Combine(Path.GetDirectoryName(transaction),
                "recovered-empty-" + Guid.NewGuid().ToString("N")));
            return true;
        }
        public static void Copy(string source, string destination)
        {
            Directory.CreateDirectory(IoPath(Path.GetDirectoryName(destination)));
            File.Copy(IoPath(source), IoPath(destination), true);
        }
        sealed class ArchiveCatalogue
        {
            public List<Campaign> campaigns {get;set;}
        }
        internal static List<Campaign> FetchCatalogue()
        {
            return ParseArchiveCatalogue(GetText(Site+"/api/catalogue"));
        }
        internal static string SaveCatalogueCache(string cache,List<Campaign> result)
        {
            try { WriteTextAtomic(cache,"window.CAMPAIGNS="+Json.Serialize(result)+";");return null; }
            catch(IOException error){return error.Message;}
            catch(UnauthorizedAccessException error){return error.Message;}
            catch(InvalidOperationException error){return error.Message;}
        }
        internal static List<Campaign> ParseArchiveCatalogue(string text)
        {
            var response=Json.Deserialize<ArchiveCatalogue>(text);
            if(response==null||response.campaigns==null||response.campaigns.Count==0)
                throw new InvalidDataException("사이트 캠페인 목록이 비어 있습니다.");
            return ValidateCatalogue(response.campaigns);
        }
        public static List<Campaign> ParseCatalogue(string text)
        {
            const string prefix = "window.CAMPAIGNS=";
            text = text.Trim();
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("사이트 목록 형식이 다릅니다.");
            string json = text.Substring(prefix.Length).Trim();
            // The site's response also contains SITE_COPY and other assignments.
            // Extract exactly the leading JSON array; never execute the script.
            if (!json.StartsWith("[")) throw new InvalidDataException("사이트 캠페인 배열이 없습니다.");
            int depth = 0, end = -1;
            bool quoted = false, escaped = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == '[') depth++;
                else if (c == ']' && --depth == 0) { end = i + 1; break; }
            }
            if (end < 0) throw new InvalidDataException("사이트 캠페인 배열이 잘렸습니다.");
            json = json.Substring(0, end);
            return ValidateCatalogue(Json.Deserialize<List<Campaign>>(json));
        }
        static List<Campaign> ValidateCatalogue(List<Campaign> result)
        {
            if (result == null || result.Any(c => c == null || String.IsNullOrWhiteSpace(c.id) || String.IsNullOrWhiteSpace(c.name)) ||
                result.Select(c => c.id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
                throw new InvalidDataException("캠페인 ID·이름 또는 중복 항목을 확인해 주세요.");
            return result;
        }
        internal static bool CatalogueUri(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" &&
                uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) &&
                String.Equals(uri.Host, new Uri(Site).Host, StringComparison.OrdinalIgnoreCase);
        }
        internal static Uri CatalogueRedirect(Uri current, int status, string location, int hop)
        {
            Uri next;
            if (hop >= 5 || !(status == 301 || status == 302 || status == 303 || status == 307 || status == 308) ||
                String.IsNullOrWhiteSpace(location) || !Uri.TryCreate(current, location, out next) || !CatalogueUri(next))
                throw new InvalidDataException("사이트 목록의 허용되지 않은 이동입니다.");
            return next;
        }
        public static string GetText(string url)
        {
            // All callers fetch the archive catalogue, not arbitrary web pages.
            Uri address;
            if (!Uri.TryCreate(url, UriKind.Absolute, out address) || !CatalogueUri(address))
                throw new InvalidDataException("허용된 사이트 목록 주소가 아닙니다.");
            for (int hop = 0; ; hop++)
            {
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.AllowAutoRedirect = false;
                request.Timeout = 20000;
                request.ReadWriteTimeout = 20000;
                request.UserAgent = "CampaignHangar-Preview/0.1";
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (!CatalogueUri(response.ResponseUri)) throw new InvalidDataException("사이트 목록 서버가 변경되었습니다.");
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        address = CatalogueRedirect(address, code, response.Headers["Location"], hop);
                        continue;
                    }
                    if (code != 200) throw new InvalidDataException("사이트 목록 응답이 올바르지 않습니다.");
                    using (var stream = response.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var text = new StringBuilder();
                        var buffer = new char[4096];
                        int count;
                        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (text.Length + count > 16000000) throw new InvalidDataException("사이트 목록이 허용 크기를 초과합니다.");
                            text.Append(buffer, 0, count);
                        }
                        return text.ToString();
                    }
                }
            }
        }
        public static bool WebLink(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https";
        }
        public static bool DirectZip(string url)
        {
            Uri uri;
            return DistributionPolicy.Https(url) && Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        }
        internal static Uri ZipRedirect(Uri current, int status, string location, int redirect)
        {
            Uri next;
            if (redirect >= 5 || !(status == 301 || status == 302 || status == 303 || status == 307 || status == 308) ||
                String.IsNullOrWhiteSpace(location) || !Uri.TryCreate(current, location, out next) ||
                !DistributionPolicy.Https(next.AbsoluteUri))
                throw new InvalidDataException("허용되지 않은 다운로드 전환입니다.");
            return next;
        }
        internal static void WriteDownloadedZip(Func<Stream> openSource, long length, string destination,
            Action<WorkProgress> progress, System.Threading.CancellationToken cancellation)
        {WriteDownloadedZipVerified(openSource,length,destination,progress,cancellation,null);}
        internal static BulkCleanup.DownloadOwner WriteDownloadedZipVerified(Func<Stream> openSource,long length,string destination,
            Action<WorkProgress> progress,System.Threading.CancellationToken cancellation,string expectedSha)
        {
            const long limit = 4L * 1024 * 1024 * 1024;
            cancellation.ThrowIfCancellationRequested();
            if (length > limit) throw new InvalidDataException("다운로드가 4GiB 제한을 초과합니다.");
            destination=Path.GetFullPath(destination);
            CcmSaveArchive.NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            using(var parents=new VerifiedRecycle.ParentPins(destination))
            {
                if(Data.CheckedAttributes(destination).HasValue)throw new IOException("같은 다운로드 파일이 이미 있습니다.");
                string part=destination+".download-"+Guid.NewGuid().ToString("N")+".partial";
                using (var source = openSource())
                using (var output = BulkCleanup.CreateDownloadStaging(part))
                using (var digest=new SHA256CryptoServiceProvider())
                {
                    bool published=false;
                    try
                    {
                    long total = 0;
                    long lastProgress=0;
                    byte[] buffer = new byte[1024*1024];
                    if(expectedSha!=null)
                    {
                        int prefix=0;
                        while(prefix<4)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            int n=source.Read(buffer,prefix,4-prefix);
                            if(n==0)break;
                            prefix+=n;
                        }
                        if(!DedicatedLibrary.ZipSignature(buffer,prefix)||(length>=0&&length<prefix))
                            throw new InvalidDataException("다운로드 응답이 실제 ZIP 파일이 아닙니다.");
                        output.Write(buffer,0,prefix);
                        digest.TransformBlock(buffer,0,prefix,buffer,0);
                        total=prefix;
                    }
                    int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        total += count;
                        if (total > limit || (length>=0&&total>length)) throw new InvalidDataException("다운로드가 크기 제한을 초과합니다.");
                        output.Write(buffer, 0, count);
                        digest.TransformBlock(buffer,0,count,buffer,0);
                        long now=System.Diagnostics.Stopwatch.GetTimestamp();
                        if (progress != null && (total==length||now-lastProgress>=System.Diagnostics.Stopwatch.Frequency/4))
                        {lastProgress=now;progress(new WorkProgress("다운로드 중", total, length, true));}
                    }
                    if (length >= 0 && total != length)
                        throw new IOException("다운로드 길이가 다릅니다.");
                    if(progress!=null)progress(new WorkProgress("다운로드 중",total,length,true));
                    digest.TransformFinalBlock(new byte[0],0,0);
                    string sha=BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant();
                    if(expectedSha!=null&&!String.Equals(sha,expectedSha,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("다운로드 ZIP의 SHA-256이 다릅니다.");
                    output.Flush(true);
                    ValidateCompletedZip(output);
                    cancellation.ThrowIfCancellationRequested();
                    parents.Verify();
                    var receipt=DownloadReceipt(output,destination,sha,"direct-completed");
                    BulkCleanup.RenameVerifiedHandle(output,destination);
                    published=true;
                    receipt.contentStamp=VerifiedRecycle.SupportsContentStamp(destination)?VerifiedRecycle.ContentStamp(output):null;
                    return receipt;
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
        static void ValidateCompletedZip(FileStream stream)
        {
            stream.Position=0;
            if(stream.Length<4||stream.Length>DistributionPolicy.MaximumBytes)
                throw new InvalidDataException("다운로드 ZIP의 크기가 올바르지 않습니다.");
            // Retain the same handle through ZIP validation and publication.
            using(var archive=Data.OpenCampaignZip(stream))
            {
                if(archive.Entries.Count==0||archive.Entries.Count>100000)
                    throw new InvalidDataException("다운로드 ZIP의 항목 수가 안전 범위를 벗어납니다.");
            }
        }
        static BulkCleanup.DownloadOwner DownloadReceipt(FileStream stream,string path,string sha,string origin)
        {
            return new BulkCleanup.DownloadOwner{schema=2,origin=origin,path=Path.GetFullPath(path),
                bytes=stream.Length,fileIdentity=BulkCleanup.FileIdentity(stream),sha256=sha,
                createdUtc=DateTime.UtcNow.ToString("o")};
        }
        internal static BulkCleanup.DownloadOwner PublishCompletedBrowserZip(string part,string destination,
            long received,long expectedBytes,string expectedSha,System.Threading.CancellationToken cancellation)
        {
            part=Path.GetFullPath(part);destination=Path.GetFullPath(destination);
            if(!String.Equals(Path.GetDirectoryName(part),Path.GetDirectoryName(destination),StringComparison.OrdinalIgnoreCase)||
                String.Equals(part,destination,StringComparison.OrdinalIgnoreCase)||
                !part.EndsWith(".partial",StringComparison.OrdinalIgnoreCase)||
                !destination.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)||
                received<=0||received>DistributionPolicy.MaximumBytes||
                (expectedBytes>0&&received!=expectedBytes))
                throw new InvalidDataException("다운로드 완료 크기 또는 게시 경로가 올바르지 않습니다.");
            CcmSaveArchive.NoLinks(part);CcmSaveArchive.NoLinks(destination);
            using(var parents=new VerifiedRecycle.ParentPins(part))
            using(var stream=BulkCleanup.OpenZipForRename(part))
            {
                if(stream.Length!=received)throw new InvalidDataException("완료된 다운로드의 실제 크기가 다릅니다.");
                ValidateCompletedZip(stream);
                stream.Position=0;
                string sha=HashOpen(stream,cancellation,null,true);
                if(expectedSha!=null&&!String.Equals(sha,expectedSha,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("공식 ZIP의 SHA-256이 다릅니다.");
                cancellation.ThrowIfCancellationRequested();
                parents.Verify();
                var receipt=DownloadReceipt(stream,destination,sha,"browser-completed");
                BulkCleanup.RenameVerifiedHandle(stream,destination);
                receipt.contentStamp=VerifiedRecycle.SupportsContentStamp(destination)?VerifiedRecycle.ContentStamp(stream):null;
                return receipt;
            }
        }
        internal static void RequireCompletedDownloadIdentity(FileStream stream,string path,BulkCleanup.DownloadOwner receipt)
        {
            if(receipt==null||receipt.schema!=2||
                !String.Equals(Path.GetFullPath(path),receipt.path,StringComparison.OrdinalIgnoreCase)||
                stream.Length!=receipt.bytes||BulkCleanup.FileIdentity(stream)!=receipt.fileIdentity)
                throw new IOException("완료 다운로드가 다른 파일로 변경되었습니다. 등록하지 않았습니다.");
        }
        internal static void RequireCompletedDownloadSha(BulkCleanup.DownloadOwner receipt,string actualSha)
        {
            if(receipt==null||receipt.sha256!=actualSha)
                throw new IOException("완료 다운로드의 SHA-256이 달라 등록하지 않았습니다.");
        }
        // Same read-only handle, held from preview through registration.
        // The digest is never accepted from arbitrary metadata or an old
        // persisted receipt. A changed/unsupported download stamp is hashed.
        internal sealed class PinnedImportZip:IDisposable
        {
            readonly FileStream input;
            readonly string path;
            string sha;
            internal PinnedImportZip(string file)
            {
                path=Path.GetFullPath(file);
                CcmSaveArchive.NoLinks(path);
                input=OpenImportArchive(path);
            }
            internal void RequireReceipt(BulkCleanup.DownloadOwner receipt)
            {RequireCompletedDownloadIdentity(input,path,receipt);}
            internal string Digest(BulkCleanup.DownloadOwner receipt,Action<long,long> progress)
            {return DigestForRecovery(receipt,progress,System.Threading.CancellationToken.None);}
            internal string DigestForRecovery(BulkCleanup.DownloadOwner receipt,Action<long,long> progress,System.Threading.CancellationToken stop)
            {
                VerifiedRecycle.RequireOpenedFilePath(input,path);
                if(receipt!=null)RequireReceipt(receipt);
                if(receipt!=null&&receipt.contentStamp!=null&&VerifiedRecycle.SupportsContentStamp(path)&&
                    receipt.contentStamp==VerifiedRecycle.ContentStamp(input))
                    sha=receipt.sha256;
                else
                {
                    input.Position=0;
                    sha=HashOpen(input,stop,progress,true);
                }
                if(receipt!=null)
                {
                    RequireCompletedDownloadSha(receipt,sha);
                    receipt.contentStamp=VerifiedRecycle.SupportsContentStamp(path)?VerifiedRecycle.ContentStamp(input):null;
                }
                return sha;
            }
            internal FileStream OpenVerified(string file,out string digest)
            {
                if(!input.CanRead||String.IsNullOrEmpty(sha)||
                    !String.Equals(Path.GetFullPath(file),path,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("승인한 ZIP 읽기 증거가 없습니다.");
                VerifiedRecycle.RequireOpenedFilePath(input,path);
                input.Position=0;digest=sha;return input;
            }
            public void Dispose(){input.Dispose();}
        }
        public static void DownloadZip(string url, string destination, Action<WorkProgress> progress = null,
            System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken))
        {DownloadZipVerified(url,destination,progress,cancellation);}
        internal static bool StrongZipETag(string value)
        {return !String.IsNullOrEmpty(value)&&value.Length>=2&&value[0]=='"'&&value[value.Length-1]=='"'&&
            value.IndexOf('\r')<0&&value.IndexOf('\n')<0;}
        internal static bool ZipRangeMatches(string range,string etag,string expected,long offset,long length,long bytes,string encoding)
        {
            return StrongZipETag(expected)&&String.Equals(etag,expected,StringComparison.Ordinal)&&
                offset>=0&&offset<length&&bytes==length-offset&&
                (String.IsNullOrEmpty(encoding)||String.Equals(encoding,"identity",StringComparison.OrdinalIgnoreCase))&&
                String.Equals(range,String.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "bytes {0}-{1}/{2}",offset,length-1,length),StringComparison.OrdinalIgnoreCase);
        }
        internal sealed class ResumeChunk
        {
            public int bytes{get;set;}
            public string sha{get;set;}
        }
        internal sealed class ZipResumeRecord
        {
            public int schema{get;set;}
            public string key{get;set;}
            public string etag{get;set;}
            public string identity{get;set;}
            public long length{get;set;}
            public long bytes{get;set;}
            public List<ResumeChunk> chunks{get;set;}
        }
        const int ResumeBlockBytes=64*1024*1024;
        static string ResumeSha(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string ResumeDigest(HashAlgorithm digest)
        {digest.TransformFinalBlock(new byte[0],0,0);return BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant();}
        static string ResumePart(string destination){return destination+".download.partial";}
        static string ResumeReceipt(string destination){return destination+".resume.json";}
        static bool ResumeRecordMatches(ZipResumeRecord row,string key,string etag,long length)
        {
            return row!=null&&row.schema==1&&row.key==key&&StrongZipETag(etag)&&row.etag==etag&&
                length>0&&length<=DistributionPolicy.MaximumBytes&&row.length==length&&
                row.bytes>0&&row.bytes<=length&&!String.IsNullOrEmpty(row.identity)&&
                row.chunks!=null&&row.chunks.Count>0&&row.chunks.Count<=4096&&
                row.chunks.All(c=>c!=null&&c.bytes>0&&c.bytes<=ResumeBlockBytes&&c.sha!=null&&
                    System.Text.RegularExpressions.Regex.IsMatch(c.sha,"^[0-9a-f]{64}$"))&&
                row.chunks.Sum(c=>(long)c.bytes)==row.bytes;
        }
        // Stable, bounded job lookup across process restarts. The actual
        // download still occupies a dedicated 32-hex directory just like the
        // existing random jobs. Store a URL hash, never a signed URL/token.
        static string SelectResumeDestination(string proposed,string key,string etag,long length,bool allowExisting)
        {
            string parent=Path.GetDirectoryName(Path.GetDirectoryName(proposed));
            string name=Path.GetFileName(proposed),vacant=null;
            for(int i=0;i<16;i++)
            {
                string folder=Path.Combine(parent,ResumeSha(Encoding.UTF8.GetBytes(key+"|"+i)).Substring(0,32));
                string candidate=Path.Combine(folder,name);
                try
                {
                    CcmSaveArchive.NoLinks(candidate);
                    if(!Data.CheckedAttributes(folder).HasValue){if(vacant==null)vacant=candidate;continue;}
                    if(!allowExisting||Data.CheckedAttributes(candidate).HasValue||
                        !Data.CheckedAttributes(ResumePart(candidate)).HasValue||
                        !Data.CheckedAttributes(ResumeReceipt(candidate)).HasValue)continue;
                    MoveJournalWriter.JournalProof proof;
                    var row=Library.ReadBoundJson<ZipResumeRecord>(ResumeReceipt(candidate),1024*1024,out proof);
                    if(ResumeRecordMatches(row,key,etag,length))return candidate;
                }
                catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
                catch(InvalidDataException){}catch(InvalidOperationException){}
            }
            return vacant??proposed;
        }
        static void RemoveResumeReceipt(string path,MoveJournalWriter.JournalProof proof)
        {
            if(proof==null)return;
            try
            {
                using(var parents=new VerifiedRecycle.ParentPins(path))
                using(var input=BulkCleanup.OpenZipForRename(path))
                {
                    VerifiedRecycle.RequireOpenedFilePath(input,path);
                    if(BulkCleanup.FileIdentity(input)!=proof.identity||HashOpen(input,System.Threading.CancellationToken.None)!=proof.sha)
                        return; // Never remove a replaced or altered receipt.
                    parents.Verify();BulkCleanup.DiscardDownloadStaging(input);
                }
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        static void VerifyResumePrefix(FileStream output,ZipResumeRecord row,HashAlgorithm whole,byte[] scratch,
            System.Threading.CancellationToken cancellation)
        {
            if(BulkCleanup.FileIdentity(output)!=row.identity||output.Length<row.bytes||output.Length>row.length)
                throw new IOException("이어받기 임시 파일의 식별 정보 또는 길이가 변경됐습니다.");
            output.Position=0;
            foreach(var block in row.chunks)
            {
                using(var chunk=SHA256.Create())
                {
                    int left=block.bytes;
                    while(left>0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int n=output.Read(scratch,0,Math.Min(left,scratch.Length));
                        if(n<=0)throw new IOException("이어받기 확인 구간이 누락됐습니다.");
                        chunk.TransformBlock(scratch,0,n,scratch,0);whole.TransformBlock(scratch,0,n,scratch,0);
                        left-=n;
                    }
                    if(ResumeDigest(chunk)!=block.sha)throw new IOException("이어받기 확인 구간이 변경됐습니다.");
                }
            }
            // Bytes after the last durable checkpoint may be from a crash.
            // Only an identified, verified app-created partial is truncated.
            output.SetLength(row.bytes);output.Position=row.bytes;
        }
        // The stream factory receives an absolute byte offset. A nonzero
        // offset is used only after local prefix verification and an exact
        // strong-ETag 206 response. Null means a foreign/changed old partial
        // was preserved and the caller may start in a fresh job directory.
        internal static BulkCleanup.DownloadOwner WritePersistentZip(Func<long,Stream> open,long length,string etag,
            string key,string destination,Action<WorkProgress> progress,System.Threading.CancellationToken cancellation)
        {
            if(!StrongZipETag(etag)||length<=0||length>DistributionPolicy.MaximumBytes)
                throw new InvalidDataException("이어받기 원본 정보가 올바르지 않습니다.");
            cancellation.ThrowIfCancellationRequested();
            destination=Path.GetFullPath(destination);CcmSaveArchive.NoLinks(destination);
            string folder=Path.GetDirectoryName(destination),part=ResumePart(destination),receiptPath=ResumeReceipt(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(folder)));
            bool created=false;
            string createdIdentity=null;
            using(var root=new VerifiedRecycle.ParentPins(folder))
            {
                if(!Data.CheckedAttributes(folder).HasValue)
                {
                    Storage.RequireNewDeploymentDirectory(folder);created=true;
                    createdIdentity=Storage.InstallDirectoryIdentity(folder);
                }
                root.Verify();
            }
            using(var parents=new VerifiedRecycle.ParentPins(destination))
            using(var whole=SHA256.Create())
            {
                if(Data.CheckedAttributes(destination).HasValue)return null;
                if(created)Storage.RequireInstallDirectoryIdentity(folder,createdIdentity);
                MoveJournalWriter.JournalProof proof=null;
                ZipResumeRecord row=null;
                FileStream output=null;
                byte[] buffer=new byte[1024*1024];
                bool existing=Data.CheckedAttributes(part).HasValue||Data.CheckedAttributes(receiptPath).HasValue;
                if(existing)
                {
                    if(created)return null;
                    try
                    {
                        row=Library.ReadBoundJson<ZipResumeRecord>(receiptPath,1024*1024,out proof);
                        if(!ResumeRecordMatches(row,key,etag,length))return null;
                        output=BulkCleanup.OpenDownloadStagingForResume(part);
                        VerifiedRecycle.RequireOpenedFilePath(output,part);
                        Library.RequireOptionalStateProof(receiptPath,proof);
                        VerifyResumePrefix(output,row,whole,buffer,cancellation);
                    }
                    catch(IOException){if(output!=null)output.Dispose();return null;}
                    catch(UnauthorizedAccessException){if(output!=null)output.Dispose();return null;}
                    catch(InvalidDataException){if(output!=null)output.Dispose();return null;}
                    catch(ArgumentException){if(output!=null)output.Dispose();return null;}
                    catch(InvalidOperationException){if(output!=null)output.Dispose();return null;}
                    catch{if(output!=null)output.Dispose();throw;}
                }
                else
                {
                    if(!created)return null;
                    output=BulkCleanup.CreateDownloadStaging(part);
                    row=new ZipResumeRecord{schema=1,key=key,etag=etag,length=length,
                        identity=BulkCleanup.FileIdentity(output),chunks=new List<ResumeChunk>()};
                }
                using(output)
                {
                    HashAlgorithm chunk=SHA256.Create();
                    int chunkBytes=0;long total=row.bytes,last=0;
                    bool published=false,networkFailure=false;
                    Action checkpoint=()=>{
                        if(chunkBytes==0)return;
                        if(row.chunks.Count>=4096)throw new IOException("이어받기 확인 기록 한도에 도달했습니다.");
                        string sha=ResumeDigest(chunk);
                        output.Flush(true);parents.Verify();
                        row.chunks.Add(new ResumeChunk{bytes=chunkBytes,sha=sha});row.bytes=total;
                        proof=Library.WriteBoundJson(receiptPath,row,proof);
                        chunk.Dispose();chunk=SHA256.Create();chunkBytes=0;
                    };
                    try
                    {
                        Stream source=null;
                        if(total<length)
                        {
                            try{source=open(total);}
                            catch(ZipRangeRejectedException){throw;}
                            catch(WebException){networkFailure=true;throw;}
                            catch(IOException){networkFailure=true;throw;}
                        }
                        using(source)
                        {
                            if(progress!=null)progress(new WorkProgress(total>0?"다운로드 이어받는 중":"다운로드 중",total,length,true));
                            while(total<length)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                int n;
                                try{n=source.Read(buffer,0,(int)Math.Min(buffer.Length,Math.Min(length-total,ResumeBlockBytes-chunkBytes)));}
                                catch(ZipRangeRejectedException){throw;}
                                catch(WebException){networkFailure=true;throw;}
                                catch(IOException){networkFailure=true;throw;}
                                if(n<=0){networkFailure=true;throw new IOException("다운로드 연결이 완료 전에 끊어졌습니다.");}
                                output.Write(buffer,0,n);whole.TransformBlock(buffer,0,n,buffer,0);chunk.TransformBlock(buffer,0,n,buffer,0);
                                total+=n;chunkBytes+=n;
                                if(chunkBytes==ResumeBlockBytes&&total<length)checkpoint();
                                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                                if(progress!=null&&(total==length||now-last>=System.Diagnostics.Stopwatch.Frequency/4))
                                {last=now;progress(new WorkProgress("다운로드 중",total,length,true));}
                            }
                            // No extra response bytes are accepted.
                            if(source!=null&&source.ReadByte()!=-1)throw new InvalidDataException("다운로드 응답이 예상 길이를 초과했습니다.");
                        }
                        string sha=ResumeDigest(whole);
                        output.Flush(true);ValidateCompletedZip(output);cancellation.ThrowIfCancellationRequested();
                        parents.Verify();var result=DownloadReceipt(output,destination,sha,"direct-completed");
                        BulkCleanup.RenameVerifiedHandle(output,destination);published=true;
                        result.contentStamp=VerifiedRecycle.SupportsContentStamp(destination)?VerifiedRecycle.ContentStamp(output):null;
                        RemoveResumeReceipt(receiptPath,proof);
                        return result;
                    }
                    catch
                    {
                        if(!published)
                        {
                            bool retain=false;
                            if(networkFailure&&!cancellation.IsCancellationRequested&&total>0&&total<length)
                            {
                                try{checkpoint();retain=proof!=null&&row.bytes>0;}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                            }
                            if(!retain)
                            {
                                try{BulkCleanup.DiscardDownloadStaging(output);}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                                RemoveResumeReceipt(receiptPath,proof);
                            }
                        }
                        cancellation.ThrowIfCancellationRequested();throw;
                    }
                    finally{chunk.Dispose();}
                }
            }
        }
        internal sealed class ZipRangeRejectedException:IOException
        {
            internal ZipRangeRejectedException():base("서버의 이어받기 응답이 원본과 다릅니다."){}
        }
        internal sealed class ZipReadLease:IDisposable
        {
            internal readonly Stream Input;
            readonly IDisposable response,registration;
            internal ZipReadLease(Stream input,IDisposable owner=null,IDisposable cancel=null)
            {Input=input;response=owner;registration=cancel;}
            public void Dispose()
            {try{Input.Dispose();}finally{try{if(response!=null)response.Dispose();}finally{if(registration!=null)registration.Dispose();}}}
        }
        // Resume within the same download operation, while the output file
        // and streaming SHA remain open. Never append a 200 response or a
        // different entity. Manual cancellation still cleans the partial.
        internal sealed class ResumingZipReadStream:Stream
        {
            ZipReadLease lease;
            readonly long size;
            readonly Func<long,ZipReadLease> resume;
            readonly System.Threading.CancellationToken cancel;
            long position;int retries;
            internal ResumingZipReadStream(ZipReadLease initial,long length,Func<long,ZipReadLease> retry,
                System.Threading.CancellationToken cancellation,long initialPosition=0)
            {lease=initial;size=length;resume=retry;cancel=cancellation;position=initialPosition;}
            public override int Read(byte[] buffer,int offset,int count)
            {
                if(count==0)return 0;
                for(;;)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        int read=lease.Input.Read(buffer,offset,count);
                        if(read==0&&size>=0&&position<size)
                            throw new IOException("다운로드 연결이 완료 전에 끊어졌습니다.");
                        position+=read;return read;
                    }
                    catch(Exception error)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(!(error is IOException||error is WebException)||resume==null||position>=size||retries++>=2)throw;
                        lease.Dispose();lease=null;
                        lease=resume(position);
                    }
                }
            }
            public override bool CanRead {get{return lease!=null;}}
            public override bool CanSeek {get{return false;}}
            public override bool CanWrite {get{return false;}}
            public override long Length {get{return size;}}
            public override long Position {get{return position;}set{throw new NotSupportedException();}}
            public override void Flush(){}
            public override long Seek(long offset,SeekOrigin origin){throw new NotSupportedException();}
            public override void SetLength(long value){throw new NotSupportedException();}
            public override void Write(byte[] buffer,int offset,int count){throw new NotSupportedException();}
            protected override void Dispose(bool disposing)
            {if(disposing&&lease!=null){lease.Dispose();lease=null;}base.Dispose(disposing);}
        }
        static ZipReadLease OpenZipRange(Uri uri,string etag,long offset,long length,System.Threading.CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect=false;request.Timeout=30000;request.ReadWriteTimeout=30000;
            request.UserAgent="CampaignHangar-Preview/0.1";
            request.AddRange(offset);request.Headers[HttpRequestHeader.IfRange]=etag;
            var registration=cancellation.Register(delegate{try{request.Abort();}catch{}});
            HttpWebResponse response=null;
            try
            {
                response=(HttpWebResponse)request.GetResponse();
                if(response.StatusCode!=HttpStatusCode.PartialContent||response.ResponseUri!=uri||
                    !ZipRangeMatches(response.Headers["Content-Range"],response.Headers["ETag"],etag,
                        offset,length,response.ContentLength,response.ContentEncoding))
                    throw new ZipRangeRejectedException();
                return new ZipReadLease(response.GetResponseStream(),response,registration);
            }
            catch(WebException error)
            {
                var rejected=error.Response as HttpWebResponse;
                int status=rejected==null?0:(int)rejected.StatusCode;
                if(rejected!=null&&rejected!=response)rejected.Dispose();
                if(response!=null)response.Dispose();
                registration.Dispose();cancellation.ThrowIfCancellationRequested();
                if(status>=400&&status<500&&status!=408&&status!=429)
                    throw new ZipRangeRejectedException();
                throw;
            }
            catch{if(response!=null)response.Dispose();registration.Dispose();cancellation.ThrowIfCancellationRequested();throw;}
        }
        internal static BulkCleanup.DownloadOwner DownloadZipVerified(string url,string destination,Action<WorkProgress> progress,
            System.Threading.CancellationToken cancellation,bool persistent=false)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!DirectZip(url)) throw new InvalidDataException("직접 HTTPS ZIP 주소만 다운로드할 수 있습니다.");
            if (File.Exists(destination)) throw new IOException("같은 다운로드 파일이 이미 있습니다.");
            string current = url;
            // Apply the same HTTPS/port/credential policy to every hop, without restricting publisher hosts.
            for (int redirect = 0; redirect < 6; redirect++)
            {
                cancellation.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.AllowAutoRedirect = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                request.UserAgent = "CampaignHangar-Preview/0.1";
                // Interrupt even a blocking network read instead of waiting for
                // the HTTP timeout after the user presses Cancel.
                using (cancellation.Register(delegate { try { request.Abort(); } catch { } }))
                try
                {
                  using (var response = (HttpWebResponse)request.GetResponse())
                  {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        Uri next = ZipRedirect(new Uri(current), code, response.Headers["Location"], redirect);
                        current = next.AbsoluteUri;
                        continue;
                    }
                    if (code != 200 || !DistributionPolicy.Https(response.ResponseUri.AbsoluteUri))
                        throw new InvalidDataException("다운로드 응답이 올바르지 않습니다.");
                    long length=response.ContentLength;
                    string etag=response.Headers["ETag"];
                    Uri uri=response.ResponseUri;
                    Func<long,ZipReadLease> resume=null;
                    if(length>0&&StrongZipETag(etag)&&(String.IsNullOrEmpty(response.ContentEncoding)||
                        String.Equals(response.ContentEncoding,"identity",StringComparison.OrdinalIgnoreCase)))
                        resume=offset=>OpenZipRange(uri,etag,offset,length,cancellation);
                    if(persistent&&resume!=null&&length<=DistributionPolicy.MaximumBytes&&
                        String.Equals(response.Headers["Accept-Ranges"],"bytes",StringComparison.OrdinalIgnoreCase))
                    {
                        string key=ResumeSha(Encoding.UTF8.GetBytes(url+"|"+Path.GetFileName(destination)));
                        string selected=SelectResumeDestination(destination,key,etag,length,true);
                        Func<long,Stream> open=offset=>new ResumingZipReadStream(
                            offset==0?new ZipReadLease(response.GetResponseStream()):resume(offset),
                            length,resume,cancellation,offset);
                        var result=WritePersistentZip(open,length,etag,key,selected,progress,cancellation);
                        if(result!=null)return result;
                        // Old partial changed: preserve it and start fresh.
                        selected=SelectResumeDestination(destination,key,etag,length,false);
                        result=WritePersistentZip(open,length,etag,key,selected,progress,cancellation);
                        if(result==null)throw new IOException("새 다운로드 작업 폴더를 확보하지 못했습니다.");
                        return result;
                    }
                    return WriteDownloadedZipVerified(()=>new ResumingZipReadStream(
                        new ZipReadLease(response.GetResponseStream()),length,resume,cancellation),
                        length,destination,progress,cancellation,null);
                }
                }
                catch (ZipRangeRejectedException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // An exact range was refused. The verified old partial
                    // has been retired, never appended to a different entity.
                    // Resolve the original URL again and retry once, fresh.
                    if(persistent)return DownloadZipVerified(url,destination,progress,cancellation,false);
                    throw;
                }
                catch (Exception)
                {
                    // Abort may surface as WebException/IOException. Preserve
                    // cancellation's meaning; the partial ZIP was cleaned by
                    // the download's existing catch/finally path.
                    cancellation.ThrowIfCancellationRequested();
                    throw;
                }
            }
            throw new IOException("다운로드 리디렉션이 너무 많습니다.");
        }
    }
    public enum RemovalKind { PreviousVersions, AllInformation, CampaignOnly, AllIncludingBanks, Reinstall }
    public sealed class RegisteredZip
    {
        public string campaignId { get; set; }
        public string path { get; set; }
        public string hash { get; set; }
        // Length captured only from a SHA-verified opened file. Older
        // records have no length; discovery must retain its full fallback.
        public long? bytes { get; set; }
        public bool protectedInput { get; set; }
        // Only an in-memory removal preview may authorize recycling this
        // exact file object. Source ZIP registration remains content-based.
        internal string removalIdentity;
        internal string removalChangeStamp;
    }
    // Shared by independent Hangar processes. No lock file is created inside
    // the user's StarCraft II installation. The non-blocking acquisition makes
    // a competing apply/restore/launch fail closed instead of interleaving
    // writes to the game directory or the CASE20 custody ledger.
    internal sealed class CcmTransitionGate : IDisposable
    {
        readonly List<System.Threading.Mutex> held=new List<System.Threading.Mutex>();
        [ThreadStatic] static Dictionary<string,MoveJournalWriter.JournalProof> ownedIntents;
        string intentMarker;
        string intentStorage;
        MoveJournalWriter.JournalProof intentProof;
        bool verifiedCommit;
        // Called only after an operation has completed its own game-file,
        // Save-observation and custody-transaction publication/verification.
        // A pending Bank journal still blocks PLAY; it need not invalidate a
        // separately committed maps/mods deployment.
        internal void MarkVerifiedCommit(){verifiedCommit=true;}
        internal static bool HasUnsettledSaveObservation(string storage)
        {
            string root=Path.Combine(storage,"campaign-save-resume");
            CcmSaveArchive.NoLinks(root);
            var attrs=Data.CheckedAttributes(root);
            if(!attrs.HasValue)return false;
            if((attrs.Value&FileAttributes.Directory)==0)throw new IOException("세이브 관찰 보관 경로가 폴더가 아닙니다.");
            foreach(string folder in Directory.GetDirectories(Data.IoPath(root)).Select(Data.DisplayPath))
            {
                CcmSaveArchive.NoLinks(folder);
                string pending=Path.Combine(folder,"activation-observation.pending.json");
                CcmSaveArchive.NoLinks(pending);
                if(Data.CheckedAttributes(pending).HasValue)return true;
            }
            return false;
        }
        internal static bool RemovalArchiveAllowed(string name,string intentSha)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(intentSha??"",
                @"\A[0-9a-fA-F]{64}\z"))return false;
            return String.Equals(name,"completed-removal-"+intentSha,
                StringComparison.OrdinalIgnoreCase)||
                System.Text.RegularExpressions.Regex.IsMatch(name??"",
                    @"\A(?:completed-removal-|recovered-)[0-9a-f]{32}\z");
        }
        internal static bool CrossArchiveAllowed(string name,string intentSha)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(intentSha??"",@"\A[0-9a-f]{64}\z")&&
                String.Equals(name,"dedicated-ccm-completed-"+intentSha,StringComparison.Ordinal);
        }
        // A published review is not trustworthy merely because its pending
        // journal was renamed away. A damaged or missing committed record
        // must also fail closed on the NEXT Hangar startup. Older archives
        // without the schema-2 GUID naming convention are left untouched.
        internal static bool HasBrokenPublishedReview(string storage,string recoveringToken=null)
        {
            try
            {
                CcmSaveArchive.NoLinks(storage);
                var storageAttributes=Data.CheckedAttributes(storage);
                if(!storageAttributes.HasValue)return false;
                if((storageAttributes.Value&FileAttributes.Directory)==0)return true;
                int count=0;
                // A standalone anchor remains even when the whole published
                // directory is renamed or lost. Do not derive the existence
                // of a completed review solely from directories still visible.
                foreach(string anchor in Directory.GetFileSystemEntries(Data.IoPath(storage),
                    "review-anchor-*.json",SearchOption.TopDirectoryOnly).Select(Data.DisplayPath))
                {
                    if(++count>10000)return true;
                    CcmSaveArchive.NoLinks(anchor);
                    string name=Path.GetFileName(anchor);
                    string token=name.Substring("review-anchor-".Length,
                        name.Length-"review-anchor-".Length-".json".Length);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(token,
                        @"\A[0-9a-f]{32}\z"))return true;
                    var entry=Data.Read<CcmReviewTransaction>(anchor);
                    if(entry==null||entry.schema!=2||!entry.anchorRequired||
                        entry.token!=token)return true;
                    if(String.Equals(token,recoveringToken,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        string pending=Path.Combine(storage,"review-operation.pending.json");
                        CcmSaveArchive.NoLinks(pending);
                        if(!File.Exists(Data.IoPath(pending))||!String.Equals(Data.Hash(anchor),
                            Data.Hash(pending),StringComparison.OrdinalIgnoreCase))
                            return true;
                        continue; // pending journal must still be inspected by resume
                    }
                    string completed=Path.Combine(storage,"reviewed-apply-"+token,
                        "review-commit.json");
                    CcmSaveArchive.NoLinks(completed);
                    if(!File.Exists(Data.IoPath(completed))||!String.Equals(Data.Hash(anchor),
                        Data.Hash(completed),StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                foreach(string staging in Directory.GetFileSystemEntries(Data.IoPath(storage),
                    "review-staging-*",SearchOption.TopDirectoryOnly).Select(Data.DisplayPath))
                {
                    if(++count>10000)return true;
                    CcmSaveArchive.NoLinks(staging);
                    if(!String.Equals(Path.GetFileName(staging),
                        "review-staging-"+recoveringToken,StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                foreach(string folder in Directory.GetFileSystemEntries(Data.IoPath(storage),
                    "reviewed-apply-*",SearchOption.TopDirectoryOnly).Select(Data.DisplayPath))
                {
                    if(++count>10000)return true;
                    string name=Path.GetFileName(folder);
                    string token=name.Substring("reviewed-apply-".Length);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(token,
                        @"\A[0-9a-f]{32}\z"))continue; // pre-journal legacy
                    CcmSaveArchive.NoLinks(folder);
                    if(String.Equals(token,recoveringToken,
                        StringComparison.OrdinalIgnoreCase))continue; // validated by resume
                    string evidence=Path.Combine(folder,"review.json");
                    string commit=Path.Combine(folder,"review-commit.json");
                    string sealPath=Path.Combine(folder,"verified-archive.json");
                    foreach(string file in new[]{evidence,commit,sealPath})
                    {
                        CcmSaveArchive.NoLinks(file);
                        if(!File.Exists(Data.IoPath(file)))return true;
                    }
                    string sha=Data.Hash(evidence);
                    if(!String.Equals(sha,Data.Hash(commit),
                        StringComparison.OrdinalIgnoreCase))return true;
                    MoveJournalWriter.JournalProof evidenceProof,commitProof,sealProof;
                    var journal=Library.ReadBoundJson<CcmReviewTransaction>(evidence,4*1024*1024,out evidenceProof);
                    var committedJournal=Library.ReadBoundJson<CcmReviewTransaction>(commit,4*1024*1024,out commitProof);
                    var seal=Library.ReadBoundJson<CcmReviewSeal>(sealPath,4*1024*1024,out sealProof);
                    if(committedJournal==null||evidenceProof.sha!=sha||commitProof.sha!=sha)return true;
                    Library.RequireReviewJournalIdentity(journal,commitProof);
                    if(journal==null||journal.schema!=2||journal.token!=token||
                        journal.markers==null||journal.markers.Count<1||
                        journal.markers.Count>2||seal==null||seal.schema!=2||
                        seal.token!=token||seal.markerCount!=journal.markers.Count||
                        !String.Equals(seal.transactionSha256,sha,
                            StringComparison.OrdinalIgnoreCase)||
                        !seal.gameTransactionAbsent||!seal.vanillaTransactionAbsent||
                        !seal.bankTransactionAbsent||!seal.saveObservationPendingAbsent)
                        return true;
                    Library.RequireReviewSealIdentity(journal,seal,sealProof);
                    if(journal.anchorRequired)
                    {
                        string anchor=Path.Combine(storage,
                            "review-anchor-"+token+".json");
                        CcmSaveArchive.NoLinks(anchor);
                        if(!File.Exists(Data.IoPath(anchor))||!String.Equals(Data.Hash(anchor),sha,
                            StringComparison.OrdinalIgnoreCase))return true;
                    }
                    var names=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var marker in journal.markers)
                    {
                        if(marker==null||!names.Add(marker.name??"")||
                            (marker.name!="apply-operation.pending"&&
                             marker.name!="concurrent-apply-abandoned.pending")||
                            marker.bytes<0||String.IsNullOrWhiteSpace(marker.sha256))
                            return true;
                        string archived=Path.Combine(folder,marker.name);
                        CcmSaveArchive.NoLinks(archived);
                        if(!File.Exists(Data.IoPath(archived))||
                            new FileInfo(Data.IoPath(archived)).Length!=marker.bytes||
                            !String.Equals(Data.Hash(archived),marker.sha256,
                                StringComparison.OrdinalIgnoreCase))return true;
                        if(journal.proofSchema==2)
                            Library.RequireReviewArchivedIdentity(seal,marker.name,archived,marker.sha256);
                    }
                    if(journal.proofSchema==2)
                        Library.RequireReviewArchivedIdentity(seal,"review.json",evidence,sha);
                    if(journal.campaign==null||journal.removalArchive!=null||
                        journal.removalJournalSha256!=null)
                    {
                        var marker=journal.markers.FirstOrDefault(x=>x.name=="apply-operation.pending");
                        if(journal.campaign!=null||journal.versionKey!=null||
                            journal.applyMode!=null||marker==null||
                            (!RemovalArchiveAllowed(journal.removalArchive,marker.sha256)&&
                             !CrossArchiveAllowed(journal.removalArchive,marker.sha256))||
                            !System.Text.RegularExpressions.Regex.IsMatch(journal.removalJournalSha256??"",
                                @"\A[0-9a-fA-F]{64}\z"))return true;
                        string removal=Data.Under(storage,journal.removalArchive+"\\journal.json");
                        if(!File.Exists(Data.IoPath(removal))||!String.Equals(Data.Hash(removal),
                            journal.removalJournalSha256,StringComparison.OrdinalIgnoreCase))return true;
                    }
                }
                return false;
            }
            catch(Exception){return true;}
        }
        static bool CanFinish(string storage,bool verifiedCommit=false)
        {
            try {
                return !Directory.Exists(Path.Combine(storage,"transaction"))&&
                    !Directory.Exists(Path.Combine(storage,"vanilla-transaction"))&&
                    !Data.CheckedAttributes(Path.Combine(storage,"dedicated-ccm-transaction")).HasValue&&
                    !File.Exists(Path.Combine(storage,"review-operation.pending.json"))&&
                    !HasBrokenPublishedReview(storage)&&
                    (verifiedCommit||(!BankPlacement.HasPending(storage)&&
                    !BankPlaySafety.HasUnresolvedMove(storage)))&&
                    !HasUnsettledSaveObservation(storage);
            } catch(Exception) { return false; }
        }
        static string Key(string kind,string path)
        {
            string canonical=Path.GetFullPath(path).TrimEnd('\\','/').ToUpperInvariant();
            using(var sha=SHA256.Create())
                return "Local\\CampaignHangarCase20Transition"+
                    BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                        kind+":"+canonical))).Replace("-","");
        }
        // Storage selection must not invoke automatic ZIP repair or detach a
        // library while another process owns its apply/restore lock. Acquire
        // exactly the same storage mutexes plus the shared preference mutex.
        // Unlike EnterCore, this read-only boundary never replays a journal.
        static CcmTransitionGate EnterSelectionLocks(IEnumerable<string> names,bool relocationRecovery=false)
        {
            var gate=new CcmTransitionGate();
            try
            {
                foreach(string name in names.Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal))
                {
                    var mutex=new System.Threading.Mutex(false,name);
                    bool acquired=false,abandoned=false;
                    try{acquired=mutex.WaitOne(0);}
                    catch(System.Threading.AbandonedMutexException){acquired=true;abandoned=true;}
                    if(!acquired){mutex.Dispose();throw new IOException("다른 격납고에서 보관소 또는 연결 설정을 변경 중입니다.");}
                    gate.held.Add(mutex);
                    if(abandoned&&!relocationRecovery)
                        throw new IOException("이전 보관소 또는 설정 작업이 중단되었습니다. 원본 기록을 확인한 뒤 다시 연결해 주세요.");
                }
                return gate;
            }
            catch{gate.Dispose();throw;}
        }
        internal static CcmTransitionGate EnterPreferenceChange(string preference)
        {
            var gate=EnterSelectionLocks(new[]{Key("preference",preference)});
            try{Storage.RequireNoRelocation(preference);return gate;}
            catch{gate.Dispose();throw;}
        }
        internal static CcmTransitionGate EnterRelocationRecovery(string source,string destination,string preference)
        {return EnterSelectionLocks(new[]{Key("storage",source),Key("storage",destination),Key("preference",preference),Key("preference",Path.Combine(Path.GetDirectoryName(preference),"downloads.json"))},true);}
        internal static CcmTransitionGate EnterDownloadPreferenceChange(string downloads,string storagePreference)
        {
            string storage=storagePreference;
            if(storage==null&&String.Equals(Path.GetFileName(downloads),"downloads.json",StringComparison.OrdinalIgnoreCase))
                storage=Path.Combine(Path.GetDirectoryName(downloads),"storage.json");
            var names=new List<string>{Key("preference",downloads)};
            if(storage!=null)names.Add(Key("preference",storage));
            var gate=EnterSelectionLocks(names);
            try{Storage.RequireNoRelocation(downloads);if(storage!=null)Storage.RequireNoRelocation(storage);return gate;}
            catch{gate.Dispose();throw;}
        }
        internal static CcmTransitionGate EnterStorageChange(string source,string destination,string preference)
        {
            var gate=EnterSelectionLocks(new[]{Key("storage",source),Key("storage",destination),Key("preference",preference),Key("preference",Path.Combine(Path.GetDirectoryName(preference),"downloads.json"))});
            try
            {
                Storage.RequireNoRelocation(preference);
                Storage.RequireSelectableStorageRoot(source);
                Storage.RequireSelectableStorageRoot(destination);
                ExternalRootOverlay.RequireRemoved(source);
                ExternalRootOverlay.RequireRemoved(destination);
                Library.RequireReconnectable(source);
                if(!String.Equals(Path.GetFullPath(source).TrimEnd('\\'),Path.GetFullPath(destination).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                    Library.RequireReconnectable(destination);
                return gate;
            }
            catch{gate.Dispose();throw;}
        }
        internal static CcmTransitionGate Enter(string storage,string gameRoot=null,
            bool recovery=false,bool mutation=false)
        {return EnterCore(storage,gameRoot,recovery,mutation,false);}
        internal static CcmTransitionGate EnterExternalRoot(string storage,string gameRoot,string apIdentity,bool recovery)
        {
            if(String.IsNullOrWhiteSpace(apIdentity))throw new IOException("Archipelago 설치 폴더 식별값이 없습니다.");
            return EnterCore(storage,gameRoot,recovery,false,false,apIdentity);
        }
        internal static CcmTransitionGate EnterBankRepair(string storage,string gameRoot,bool recovery)
        {return EnterCore(storage,gameRoot,recovery,false,true);}
        static CcmTransitionGate EnterCore(string storage,string gameRoot,bool recovery,bool mutation,bool bankRepair,string apIdentity=null)
        {
            if(String.IsNullOrWhiteSpace(storage))
                throw new IOException("CCM 전환 보관소를 확인할 수 없습니다.");
            storage=Path.GetFullPath(storage);
            string marker=Path.Combine(storage,
                "concurrent-apply-abandoned.pending");
            string intentPath=Path.Combine(storage,"apply-operation.pending");
            string review=Path.Combine(storage,"review-operation.pending.json");
            var names=new List<string>{Key("storage",storage)};
            if(!String.IsNullOrWhiteSpace(gameRoot))names.Add(Key("game",gameRoot));
            string apKey=null;
            if(apIdentity!=null)
            {
                using(var sha=SHA256.Create())apKey="Local\\CampaignHangarCase20ExternalAP"+
                    BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(apIdentity))).Replace("-","");
                names.Add(apKey);
            }
            names=names.Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToList();
            var gate=new CcmTransitionGate();
            try
            {
                foreach(string name in names)
                {
                    var mutex=new System.Threading.Mutex(false,name);
                    bool acquired=false,abandoned=false;
                    try {acquired=mutex.WaitOne(0);}
                    catch(System.Threading.AbandonedMutexException)
                    {acquired=true;abandoned=true;}
                    if(!acquired)
                    {
                        mutex.Dispose();
                        throw new IOException("다른 격납고 프로세스가 이 게임/보관소를 전환 중입니다. 현재 적용을 취소하고 종료 후 다시 시도하세요.");
                    }
                    gate.held.Add(mutex);
                    if(abandoned)
                    {
                        if(name==apKey)
                        {
                            if(!recovery||!ExternalRootOverlay.HasRecord(storage))
                                throw new IOException("이전 Archipelago 연동 작업이 중단됐습니다. 기존 복구 기록을 확인해 주세요.");
                            continue;
                        }
                        // The old owner died mid-critical-section. Persist
                        // uncertainty rather than guessing that its operation
                        // reached a stable commit.
                        // A pending explicit recovery is already a durable
                        // abandonment witness. Do not manufacture a new,
                        // unpinned marker during a restart of that review.
                        bool importOnly=name==Key("storage",storage)&&
                            Library.HasPendingLibraryPublication(storage)&&
                            !File.Exists(marker)&&!File.Exists(review)&&!File.Exists(intentPath);
                        bool repairOnly=bankRepair&&recovery&&BankPlacement.HasPendingRepair(storage)&&
                            !BankPlacement.HasGameRecoveryBoundary(storage)&&!BankPlacement.HasPending(storage)&&
                            !UnlinkedBanks.HasPendingRecordedCleanup(storage);
                        if(!importOnly&&!repairOnly&&!Data.CheckedAttributes(marker).HasValue&&!Data.CheckedAttributes(review).HasValue)
                        {
                            Directory.CreateDirectory(Data.IoPath(storage));
                            Library.PublishProtectedStateBytes(marker,Encoding.UTF8.GetBytes(
                                "An independent Hangar process abandoned an apply mutex. "+
                                "Preserve journals and verify the previous game state before reapplying."),null);
                        }
                        if(!importOnly&&!repairOnly&&!recovery)
                            throw new IOException("이전 격납고가 전환 중 비정상 종료했습니다. 보존된 기록을 검증하여 복구하기 전까지 적용을 차단합니다.");
                    }
                }
                MoveJournalWriter.JournalProof inheritedIntent=null;
                bool ownIntent=ownedIntents!=null&&ownedIntents.TryGetValue(intentPath,out inheritedIntent);
                if(ownIntent)Library.RequireOptionalStateProof(intentPath,inheritedIntent);
                string recoveringToken=null;
                if(recovery&&Data.CheckedAttributes(review).HasValue)
                {
                    MoveJournalWriter.JournalProof reviewProof;
                    var currentReview=Library.ReadBoundJson<CcmReviewTransaction>(review,4*1024*1024,out reviewProof);
                    Library.RequireReviewJournalIdentity(currentReview,reviewProof);
                    if(currentReview==null||currentReview.schema!=2||
                        !System.Text.RegularExpressions.Regex.IsMatch(
                            currentReview.token??"",@"\A[0-9a-f]{32}\z"))
                        throw new IOException("복구 저널이 훼손됐습니다. 자동 확정하지 않습니다.");
                    recoveringToken=currentReview.token;
                }
                if(HasBrokenPublishedReview(storage,recoveringToken))
                    throw new IOException("이전 승인 복구의 보관본/커밋 SHA가 불완전합니다. 증거를 보존하고 실행·전환을 차단합니다.");
                if(!recovery&&(Data.CheckedAttributes(marker).HasValue||Data.CheckedAttributes(review).HasValue||
                    (Data.CheckedAttributes(Path.Combine(storage,"dedicated-ccm-transaction")).HasValue&&!ownIntent)||
                    (Data.CheckedAttributes(intentPath).HasValue&&!ownIntent)))
                    throw new IOException("이전 동시 적용의 종료 상태가 불확실합니다. 원본 기록을 보존하고 전환 복구를 확인해 주세요.");
                if(Library.HasPendingLibraryPublication(storage))
                {
                    if(File.Exists(marker)||File.Exists(review)||File.Exists(intentPath))
                        throw new IOException("ZIP 등록과 게임 전환의 보류 기록이 함께 존재합니다. 자료를 보존하고 복구 상태를 확인해 주세요.");
                    if(Library.HasPendingImportPublication(storage)&&Library.HasPendingIdentitySplit(storage))
                        throw new IOException("ZIP 등록과 버전 분리 기록이 함께 존재합니다. 자동 복구하지 않습니다.");
                    if(Library.HasPendingImportPublication(storage))Library.RecoverImportPublicationCore(storage);
                    else Library.RecoverIdentitySplitCore(storage);
                }
                if(mutation&&!ownIntent)
                {
                    if(ExternalRootOverlay.HasUnsettledRecord(storage))
                        throw new IOException("외부 연동 번역의 미완료 적용·복구 기록이 있습니다. 먼저 해당 번역의 복구를 진행해 주세요.");
                    Directory.CreateDirectory(storage);
                    // A durable marker covers even a process termination
                    // where Windows does not surface an abandoned mutex.
                    string active=Path.Combine(storage,"active.json");
                    string vanilla=Path.Combine(storage,"vanilla-ccm-active.json");
                    // The intent is a durable pre-mutation fingerprint. A
                    // later review can compare it with the actual state, but
                    // must never infer that a crashed operation committed
                    // merely because Windows released its named mutex.
                    string beforeActive=File.Exists(active)?Data.Hash(active):null;
                    string beforeVanilla=File.Exists(vanilla)?Data.Hash(vanilla):null;
                    gate.intentProof=Library.PublishProtectedStateWithIntent(intentPath,identity=>Library.IdentityBytes(new {
                        schema=1,caseId="CASE20",operation="in-flight-mutation",
                        physicalIdentity=identity,proofSchema=2,
                        storage=storage,gameRoot=String.IsNullOrWhiteSpace(gameRoot)?
                            null:Path.GetFullPath(gameRoot),
                        activeBeforeSha256=beforeActive,
                        vanillaBeforeSha256=beforeVanilla,
                        saveObservationPendingBefore=HasUnsettledSaveObservation(storage),
                        bankRecoveryPendingBefore=BankPlacement.HasPending(storage)||
                            BankPlaySafety.HasUnresolvedMove(storage),
                        processId=System.Diagnostics.Process.GetCurrentProcess().Id,
                        startedUtc=DateTime.UtcNow.ToString("o")
                    }),null,null);
                    if(ownedIntents==null)ownedIntents=new Dictionary<string,MoveJournalWriter.JournalProof>(
                        StringComparer.OrdinalIgnoreCase);
                    ownedIntents.Add(intentPath,gate.intentProof);
                    gate.intentMarker=intentPath;
                    gate.intentStorage=storage;
                }
                return gate;
            }
            catch {gate.Dispose();throw;}
        }
        public void Dispose()
        {
            try
            {
            if(intentMarker!=null)
            {
                if(ownedIntents!=null)ownedIntents.Remove(intentMarker);
                // Never erase uncertainty when an on-disk rollback journal
                // remains. Clean exits with no pending journal can remove only
                // their own in-flight marker.
                if(CanFinish(intentStorage,verifiedCommit))
                {
                    try {
                        // A settled operation has both its pre-mutation
                        // durable intent and post-mutation registry SHA
                        // recorded before the in-flight marker is removed.
                        // This is a quiescent checkpoint, NOT proof of game
                        // mission play or a single filesystem transaction.
                        string active=Path.Combine(intentStorage,"active.json");
                        string vanilla=Path.Combine(intentStorage,"vanilla-ccm-active.json");
                        string dir=Path.Combine(intentStorage,"settled-apply-evidence");
                        Directory.CreateDirectory(dir);
                        string checkpoint=Path.Combine(dir,
                            "settled-"+Guid.NewGuid().ToString("N")+".json");
                        Library.RequireOptionalStateProof(intentMarker,intentProof);
                        var checkpointProof=Library.WriteBoundJson(checkpoint,new {
                            schema=1,caseId="CASE20",
                            outcome=verifiedCommit?
                                "GAME_APPLY_COMMITTED_BANK_STATUS_SEPARATE":
                                "NO_PENDING_JOURNALS_AT_RELEASE",
                            preMutationIntentSha256=intentProof.sha,
                            preMutationIntentIdentity=intentProof.identity,
                            activeAfterSha256=File.Exists(active)?Data.Hash(active):null,
                            vanillaAfterSha256=File.Exists(vanilla)?Data.Hash(vanilla):null,
                            saveObservationPendingAfter=false,
                            bankRecoveryPendingAfter=BankPlaySafety.HasUnresolvedMove(intentStorage),
                            recordedUtc=DateTime.UtcNow.ToString("o")
                        },null);
                        using(var parents=new VerifiedRecycle.ParentPins(checkpoint))
                        using(var pin=new FileStream(Data.IoPath(checkpoint),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            MoveJournalWriter.RequireProof(new MoveJournalWriter.JournalProof{
                                identity=BulkCleanup.FileIdentity(pin),sha=Data.HashOpen(pin,System.Threading.CancellationToken.None)},checkpointProof);
                            parents.Verify();
                            Storage.DeleteExactInstallFile(intentMarker,intentProof.sha,intentProof.identity);
                        }
                    }
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
            }
            }
            finally
            {
            for(int i=held.Count-1;i>=0;i--)
            {
                try {held[i].ReleaseMutex();}
                finally {held[i].Dispose();}
            }
            held.Clear();
            }
        }
    }

    // Operation-local digest reuse only. Source handles deny writes while
    // allowing a rename; final handles also deny replacement until commit.
    // Different file identities (including cross-volume copies) get rehashed.
    internal sealed class CcmVerifiedMoveHashes : IDisposable
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Info
        {
            internal uint Attributes;internal System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
            internal uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            internal string Key {get{return Volume+":"+IndexHigh+":"+IndexLow;}}
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out Info info);
        sealed class Proof {internal FileStream Pin;internal Info Information;internal string Hash,SourcePath,Stamp;}
        readonly Dictionary<string,Proof> proofs=new Dictionary<string,Proof>(StringComparer.Ordinal);
        readonly Dictionary<string,Proof> releasedProofs=new Dictionary<string,Proof>(StringComparer.Ordinal);
        sealed class CopiedProof {internal Storage.RelocationFile file;internal string stamp;}
        readonly Dictionary<string,CopiedProof> copiedProofs=new Dictionary<string,CopiedProof>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,bool> ntfsVolumes=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        readonly List<FileStream> finalPins=new List<FileStream>();
        readonly Dictionary<string,Proof> finalProofs=new Dictionary<string,Proof>(StringComparer.OrdinalIgnoreCase);
        readonly object finalSync=new object();
        // This transaction owns one hashing buffer. Reusing it avoids a 1 MiB
        // large-object allocation for each member of folder-form SC2 archives.
        readonly byte[] hashScratch=new byte[1024*1024];
        internal int ReusedCount,FallbackCount;
        bool disposed,skipOwnerDispose;
        internal void RetainForImmediateLaunch()
        {lock(finalSync){if(disposed)throw new ObjectDisposedException("CcmVerifiedMoveHashes");skipOwnerDispose=true;}}
        internal void ReleaseImmediateLaunch()
        {lock(finalSync){skipOwnerDispose=false;Dispose();}}
        void PinFinal(string path,FileStream stream,string hash)
        {
            Info information;
            if(GetFileInformationByHandle(stream.SafeFileHandle,out information))
                finalProofs[Path.GetFullPath(Data.DisplayPath(path))]=new Proof {
                    Pin=stream,Information=information,Hash=hash};
            finalPins.Add(stream);
        }
        // Build once per wave of source pins. Removed entries are ignored.
        KeyValuePair<string,Proof>[] sourceIndex;
        IEnumerable<string> SourceKeys(string full,string prefix)
        {
            if(sourceIndex==null)
                sourceIndex=proofs.OrderBy(x=>x.Value.SourcePath,StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(string start in new[]{full,prefix})
            {
                int lo=0,hi=sourceIndex.Length;
                while(lo<hi)
                {
                    int mid=lo+(hi-lo)/2;
                    if(StringComparer.OrdinalIgnoreCase.Compare(sourceIndex[mid].Value.SourcePath,start)<0)lo=mid+1;
                    else hi=mid;
                }
                for(int i=lo;i<sourceIndex.Length;i++)
                {
                    var pair=sourceIndex[i];
                    if(start==full?!String.Equals(pair.Value.SourcePath,full,StringComparison.OrdinalIgnoreCase):
                        !pair.Value.SourcePath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))break;
                    if(proofs.ContainsKey(pair.Key))yield return pair.Key;
                }
            }
        }
        bool PinSource(string path,FileStream stream,string hash)
        {
            Info information;
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out information)||
                information.IndexHigh==0&&information.IndexLow==0||proofs.ContainsKey(information.Key))return false;
            sourceIndex=null;
            proofs.Add(information.Key,new Proof {Pin=stream,Information=information,
                Hash=hash,SourcePath=Path.GetFullPath(Data.DisplayPath(path))});
            return true;
        }
        static bool Same(Info a,Info b)
        {return a.Key==b.Key&&a.SizeHigh==b.SizeHigh&&a.SizeLow==b.SizeLow&&a.Write.dwHighDateTime==b.Write.dwHighDateTime&&a.Write.dwLowDateTime==b.Write.dwLowDateTime;}
        // Only content proofs survive a retry. Never retain a handle across cancellation.
        internal string ReadRecoveryFile(string path,System.Threading.CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
            {
                Info now;Proof proof;
                bool identified=GetFileInformationByHandle(f.SafeFileHandle,out now)&&now.Links==1&&
                    (now.IndexHigh!=0||now.IndexLow!=0)&&f.Length>=4096;
                string stamp=identified?Stamp(path,f):null;
                CopiedProof moved;
                if(stamp!=null&&copiedProofs.TryGetValue(Path.GetFullPath(Data.DisplayPath(path)),out moved)&&
                    moved.stamp==stamp&&moved.file.bytes==f.Length&&moved.file.identity==BulkCleanup.FileIdentity(f)){
                    VerifiedRecycle.RequireOpenedFilePath(f,path);
                    ReusedCount++;return moved.file.sha;
                }
                if(stamp!=null&&releasedProofs.TryGetValue(now.Key,out proof)&&
                    SameReleased(now,proof.Information)&&proof.Stamp==stamp)
                {
                    VerifiedRecycle.RequireOpenedFilePath(f,path);
                    ReusedCount++;return proof.Hash;
                }
                FallbackCount++;
                string hash=Data.HashOpen(f,stop,null,true,hashScratch);
                if(stamp!=null&&releasedProofs.Count<50000&&stamp==Stamp(path,f))
                    releasedProofs[now.Key]=new Proof{Information=now,Stamp=stamp,Hash=hash};
                return hash;
            }
        }
        string Stamp(string path,FileStream file)
        {
            string root=Path.GetPathRoot(Path.GetFullPath(Data.DisplayPath(path)));
            bool supported;
            if(!ntfsVolumes.TryGetValue(root,out supported))
                ntfsVolumes[root]=supported=VerifiedRecycle.SupportsContentStamp(path);
            return supported?VerifiedRecycle.ContentStamp(file):null;
        }
        static bool SameReleased(Info a,Info b)
        {
            return Same(a,b)&&a.Links==1&&b.Links==1&&
                (a.Attributes&(uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))==0&&
                a.Creation.dwHighDateTime==b.Creation.dwHighDateTime&&a.Creation.dwLowDateTime==b.Creation.dwLowDateTime;
        }
        internal void VerifySource(string path,string expected)
        {
            lock(finalSync)
            {
            if(disposed)throw new ObjectDisposedException("CcmVerifiedMoveHashes");
            var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,1,FileOptions.SequentialScan);
            try
            {
                VerifiedRecycle.RequireOpenedFilePath(pin,path);
                Info before,after;bool identity=GetFileInformationByHandle(pin.SafeFileHandle,out before);
                string hash=Data.HashOpen(pin,System.Threading.CancellationToken.None,null,true,hashScratch);
                if(!String.Equals(hash,expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("보관 파일의 무결성이 다릅니다.");
                if(!identity||!GetFileInformationByHandle(pin.SafeFileHandle,out after)||!Same(before,after)||
                    before.IndexHigh==0&&before.IndexLow==0)return;
                Proof previous;
                if(proofs.TryGetValue(before.Key,out previous))return;
                sourceIndex=null;
                proofs.Add(before.Key,new Proof {Pin=pin,Information=before,Hash=hash,SourcePath=Path.GetFullPath(Data.DisplayPath(path))});pin=null;
            }
            finally {if(pin!=null)pin.Dispose();}
            }
        }
        string Read(string path,bool final)
        {
            lock(finalSync)
            {
            if(disposed)return Data.Hash(path);
            var current=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,final?FileShare.Read:FileShare.Read|FileShare.Delete,1,FileOptions.SequentialScan);
            try
            {
                Info now,pinned;Proof proof;
                string full=Path.GetFullPath(Data.DisplayPath(path));
                // Only final destination handles survive the exact apply-to-
                // launch scope. They deny writes and replacement until release.
                bool identified=GetFileInformationByHandle(current.SafeFileHandle,out now);
                if(final&&finalProofs.TryGetValue(full,out proof)&&
                    identified&&
                    GetFileInformationByHandle(proof.Pin.SafeFileHandle,out pinned)&&
                    Same(now,proof.Information)&&Same(now,pinned))
                {ReusedCount++;return proof.Hash;}
                if(identified&&proofs.TryGetValue(now.Key,out proof)&&
                    GetFileInformationByHandle(proof.Pin.SafeFileHandle,out pinned)&&Same(now,proof.Information)&&Same(now,pinned))
                {
                    ReusedCount++;
                    if(final){PinFinal(path,current,proof.Hash);current=null;}
                    return proof.Hash;
                }
                // A cross-volume copy has a different file identity, but its
                // mover has already independently verified the exact final
                // destination. Reuse that operation-local physical proof.
                CopiedProof copied;
                if(final&&copiedProofs.TryGetValue(full,out copied)&&
                    current.Length==copied.file.bytes&&BulkCleanup.FileIdentity(current)==copied.file.identity&&
                    copied.stamp==Stamp(path,current))
                {
                    VerifiedRecycle.RequireOpenedFilePath(current,path);
                    ReusedCount++;PinFinal(path,current,copied.file.sha);current=null;return copied.file.sha;
                }
                // Directory rename changes its name, not the unchanged
                // descendants' NTFS content stamps. Reacquire a read pin
                // and require the same physical identity and exact stamp.
                // Packed files and changed/cross-volume files fall back.
                if(final&&identified&&
                    releasedProofs.TryGetValue(now.Key,out proof)&&SameReleased(now,proof.Information)&&
                    proof.Stamp!=null&&proof.Stamp==Stamp(path,current))
                {
                    VerifiedRecycle.RequireOpenedFilePath(current,path);
                    ReusedCount++;PinFinal(path,current,proof.Hash);current=null;return proof.Hash;
                }
                // Hash the exact opened identity, not a separately reopened
                // pathname. Copied/replaced destinations retain their no-write,
                // no-delete final lease through commit just like reused ones.
                FallbackCount++;
                string hash=Data.HashOpen(current,System.Threading.CancellationToken.None,null,true,hashScratch);
                if(final){PinFinal(path,current,hash);current=null;}
                else if(PinSource(path,current,hash))current=null;
                return hash;
            }
            finally {if(current!=null)current.Dispose();}
            }
        }
        // Windows refuses a directory rename while a descendant file is open,
        // even with FileShare.Delete. Close only this directory's source leases
        // after its expected node is journaled. Retain only operation-local
        // exact NTFS identity/change stamps; final verification reacquires
        // a pin and hashes any changed or unproven member.
        internal void ReleaseDirectorySource(string path)
        {
            // Verified exclusive rename needs the source lease released.
            // Final destination verification reacquires the content proof.
            ReleaseSourceForMove(path);
        }
        internal void ReleaseSourceForMove(string path)
        {
            lock(finalSync)
            {
            if(disposed)throw new ObjectDisposedException("CcmVerifiedMoveHashes");
            string full=Path.GetFullPath(Data.DisplayPath(path)).TrimEnd('\\');
            string prefix=full+"\\";
            // Packed .SC2Map/.SC2Mod files also need release before moving:
            // a handle on a file moved into transaction/before can prevent
            // the completed transaction directory itself from being renamed.
            foreach(string key in SourceKeys(full,prefix))
            {
                var proof=proofs[key];
                proof.Stamp=Stamp(proof.SourcePath,proof.Pin);
                proof.Pin.Dispose();proof.Pin=null;
                if(proof.Stamp!=null)releasedProofs[key]=proof;
                proofs.Remove(key);
            }
            }
        }
        internal string ReadSourceHash(string path){return Read(path,false);}
        internal string ReadFinalHash(string path){return Read(path,true);}
        internal void RecordVerifiedCopy(Storage.InstallShapeProof proof)
        {
            lock(finalSync)
            {
                if(disposed)throw new ObjectDisposedException("CcmVerifiedMoveHashes");
                foreach(var member in proof.files)
                {
                    string stamp;
                    if(!proof.contentStamps.TryGetValue(member.Key,out stamp)||stamp==null)continue;
                    string path=member.Key.Length==0?proof.root:Path.Combine(proof.root,member.Key);
                    copiedProofs[Path.GetFullPath(Data.DisplayPath(path))]=new CopiedProof{file=member.Value,stamp=stamp};
                }
            }
        }
        // The mover has already journaled the source and released its read
        // lease. Reuse only the exact NTFS object and unchanged change stamp,
        // on the mover's own read handle. Unsupported/changed files rehash.
        internal string TryReleasedDigest(string path,FileStream current,string observedStamp)
        {
            lock(finalSync)
            {
                if(disposed)return null;
                Info now;Proof proof;
                if(!GetFileInformationByHandle(current.SafeFileHandle,out now)||
                    !releasedProofs.TryGetValue(now.Key,out proof)||!SameReleased(now,proof.Information)||
                    proof.Stamp==null||proof.Stamp!=observedStamp)return null;
                // Caller verified the same open handle and path immediately before this callback.
                ReusedCount++;return proof.Hash;
            }
        }
        public void Dispose()
        {
            lock(finalSync)
            {
                if(skipOwnerDispose){skipOwnerDispose=false;return;}
                if(disposed)return;disposed=true;
                foreach(var pin in finalPins)pin.Dispose();finalPins.Clear();finalProofs.Clear();
                foreach(var proof in proofs.Values)proof.Pin.Dispose();proofs.Clear();sourceIndex=null;
                releasedProofs.Clear();copiedProofs.Clear();ntfsVolumes.Clear();
            }
        }
    }

    public sealed partial class Library
    {
        // A completed apply already verified all destination bytes while
        // holding no-write/no-delete handles. Reuse that proof only inside the
        // same explicit apply-then-launch request. Ordinary apply, restoration,
        // repair and later launches retain their existing independent checks.
        internal sealed class ImmediateLaunchVerificationScope:IDisposable
        {
            readonly Library owner;readonly string id,version,game;
            internal CcmVerifiedMoveHashes Hashes;
            internal ImmediateLaunchVerificationScope(Library value,Campaign item,string root)
            {owner=value;id=item.id;version=item.versionKey;game=Path.GetFullPath(root);}
            internal bool Matches(Campaign item,string root)
            {return item!=null&&item.id==id&&item.versionKey==version&&String.Equals(game,Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase);}
            internal void Clear()
            {var previous=Hashes;Hashes=null;if(previous!=null)previous.ReleaseImmediateLaunch();}
            public void Dispose()
            {Clear();if(owner.immediateLaunchVerification==this)owner.immediateLaunchVerification=null;}
        }
        ImmediateLaunchVerificationScope immediateLaunchVerification;
        internal ImmediateLaunchVerificationScope ReuseApplyVerificationForLaunch(Campaign item,string gameRoot)
        {
            if(immediateLaunchVerification!=null)throw new InvalidOperationException("실행 준비 검증이 이미 진행 중입니다.");
            if(item==null)throw new ArgumentNullException("item");
            var scope=new ImmediateLaunchVerificationScope(this,item,gameRoot);
            immediateLaunchVerification=scope;return scope;
        }
        void RememberCompletedApplyForLaunch(Campaign item,string gameRoot,CcmVerifiedMoveHashes hashes)
        {
            var scope=immediateLaunchVerification;
            if(scope==null||!scope.Matches(item,gameRoot))return;
            scope.Clear();hashes.RetainForImmediateLaunch();scope.Hashes=hashes;
        }
        public readonly string Root;
        // Only development self-tests may redirect the Documents fixture.
        internal string BankBackupDocumentsPath
        {
            get
            {
                // An explicitly bound Documents root must apply to BOTH
                // Save and Bank operations, including offline release UI.
                if(!String.IsNullOrWhiteSpace(CcmSaveDocuments))
                    return CcmSaveDocuments;
                return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
        }
        public string LastBankSnapshot { get; private set; }
        // The interactive Hangar applies game files even if auxiliary Bank
        // ownership/backup records cannot be inspected. Direct low-level
        // transitions remain strict unless the UI explicitly opts in.
        internal bool BankSidecarsOptional { get; set; }
        // One-shot allowance ONLY after the user explicitly confirms that SC2
        // is at the campaign-selection menu. A confirmed map lock still blocks.
        internal bool VerifiedMenuForNextActivation { get; set; }
        internal string LastBankWarning { get; private set; }
        // A failed Bank placement is quarantined independently from game
        // deployment. While paused, a transition MUST NOT read/modify the Bank
        // owner/custody ledgers, attempt another backup or touch any Banks.
        internal bool BankSidecarsPaused { get; set; }
        internal string BankPauseReason { get; set; }
        // Explicit one-transition backup (settings or user confirmation);
        // never changes the global default and is cleared after one request.
        public bool? BackupThisTransition { get; set; }
        // Explicit II&II no-backup choice: do not run ownership/custody
        // sidecars or a globally configured Bank backup for THIS transition.
        // It never deletes or modifies any existing Bank or safety snapshot.
        internal bool SkipBankSidecarsThisTransition { get; set; }
        internal string SelectedApplyModeForTransition { get; set; }
        private readonly string packages;
        private readonly string statePath;
        private readonly string transaction;
        public bool HasUnreviewedApplyIntent
        {
            get { return Data.CheckedAttributes(Path.Combine(Root,"apply-operation.pending")).HasValue||
                Data.CheckedAttributes(Path.Combine(Root,"concurrent-apply-abandoned.pending")).HasValue||
                Data.CheckedAttributes(Path.Combine(Root,"review-operation.pending.json")).HasValue||
                CcmTransitionGate.HasBrokenPublishedReview(Root); }
        }
        // The apply gate is storage-wide, not a fault of the selected
        // campaign. Share this state with every apply and recovery surface.
        public bool HasPendingTransitionRecovery
        {
            get {
                try {
                    return Data.CheckedAttributes(transaction).HasValue||
                        Data.CheckedAttributes(VanillaTransactionPath).HasValue||
                        HasPendingDedicatedCcmHandoff||
                        HasUnreviewedApplyIntent||
                        ExternalRootOverlay.HasUnsettledRecord(Root);
                } catch(Exception) { return true; }
            }
        }
        public bool HasAnyTransitionRecovery
        {
            get {
                try {
                    return HasPendingTransitionRecovery||
                        Data.CheckedAttributes(Data.Under(Root,"dedicated/transaction")).HasValue;
                } catch(Exception) { return true; }
            }
        }
        // Fault-injection delegates are compiled only into development builds.
        // Only the pending journal is the authority for an interrupted
        // review. Write its COMPLETE bytes and Flush(true) to a unique temp,
        // then publish by same-directory rename. An abandoned temp is not
        // authority and never permits removing an original marker.
        static void DurableReviewWriteNew(string target,object value)
        {
            WriteRecoveryJsonNew(target,value);
        }
        static void DurableReviewCopyNew(string source,string target,MoveJournalWriter.JournalProof expected)
        {
            CcmSaveArchive.NoLinks(source);
            CcmSaveArchive.NoLinks(target);
            // Never expose an incomplete authoritative copy at its final
            // name. A process killed during CopyTo leaves only an untrusted
            // .tmp; a subsequent approved review can recreate the copy while
            // retaining the abandoned bytes for evidence examination.
            string temp=Data.Under(Path.GetDirectoryName(target),".review-"+Guid.NewGuid().ToString("N")+".tmp");
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var targetParents=new VerifiedRecycle.ParentPins(target))
            using(var original=new FileStream(Data.IoPath(source),FileMode.Open,
                FileAccess.Read,FileShare.Read))
            using(var copy=BulkCleanup.CreateDownloadStaging(temp))
            {
                if(expected==null||BulkCleanup.FileIdentity(original)!=expected.identity||
                    Data.HashOpen(original,System.Threading.CancellationToken.None)!=expected.sha)
                    throw new IOException("복구 사본의 승인된 원본이 교체됐습니다.");
                original.Position=0;
                original.CopyTo(copy);
                copy.Flush(true);
                original.Position=0;copy.Position=0;
                if(original.Length!=copy.Length||
                    Data.HashOpen(original,System.Threading.CancellationToken.None)!=expected.sha||
                    Data.HashOpen(copy,System.Threading.CancellationToken.None)!=expected.sha)
                    throw new IOException("승인 복구 사본의 SHA가 원본과 다릅니다.");
                sourceParents.Verify();targetParents.Verify();
                if(Data.CheckedAttributes(target).HasValue)
                    throw new IOException("승인 복구 사본이 이미 존재합니다. 덮어쓰지 않습니다.");
                BulkCleanup.RenameVerifiedHandle(copy,target);
            }
        }
        static bool SameReviewSha(string actual,string pinned)
        {
            return String.Equals(actual,pinned,StringComparison.OrdinalIgnoreCase);
        }
        static bool ReviewMarkerName(string name)
        {
            return name=="apply-operation.pending"||
                name=="concurrent-apply-abandoned.pending";
        }
        internal static void RequireReviewJournalIdentity(CcmReviewTransaction journal,MoveJournalWriter.JournalProof proof)
        {
            if(journal==null||proof==null||(journal.proofSchema!=0&&
                (journal.proofSchema!=2||!BankRecordProof.SameNode(journal.physicalIdentity,proof.identity))))
                throw new IOException("승인 복구 저널의 실제 파일이 교체됐습니다.");
        }
        internal static void RequireReviewSealIdentity(CcmReviewTransaction journal,CcmReviewSeal seal,MoveJournalWriter.JournalProof proof)
        {
            if(journal==null||seal==null||proof==null)throw new IOException("승인 복구 봉인이 없습니다.");
            if(journal.proofSchema==2&&(seal.proofSchema!=2||
                !BankRecordProof.SameNode(seal.physicalIdentity,proof.identity)||
                seal.archivedIdentities==null||journal.markers==null||seal.archivedIdentities.Count!=journal.markers.Count+1))
                throw new IOException("승인 복구 봉인의 파일 식별 기록이 다릅니다.");
        }
        internal static void RequireReviewArchivedIdentity(CcmReviewSeal seal,string name,string path,string sha)
        {
            string identity;
            if(seal.archivedIdentities==null||!seal.archivedIdentities.TryGetValue(name,out identity)||
                String.IsNullOrWhiteSpace(identity))
                throw new IOException("복구 보관본의 파일 식별 기록이 없습니다.");
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(path),
                new MoveJournalWriter.JournalProof{sha=sha,identity=identity});
        }
        // Old markers can be plain text. New JSON mutation markers carry
        // their own file index and cannot be adopted after a byte-identical
        // replacement. Archive copies intentionally have a different index.
        internal static CcmReviewMarker CaptureReviewMarker(string path)
        {
            MoveJournalWriter.JournalProof proof;
            byte[] bytes=ReadProtectedStateBytes(path,65536,out proof);
            if(bytes==null)throw new IOException("복구 보류 표식이 없습니다.");
            if(Path.GetFileName(path)=="apply-operation.pending")
            {
                string raw=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF').TrimStart();
                if(raw.StartsWith("{",StringComparison.Ordinal))
                {
                    var intent=Data.Json.Deserialize<CcmMutationIntent>(raw);
                    if(intent!=null&&intent.proofSchema!=0&&(intent.proofSchema!=2||
                        !BankRecordProof.SameNode(intent.physicalIdentity,proof.identity)))
                        throw new IOException("적용 시작 표식의 실제 파일이 교체됐습니다.");
                }
            }
            return new CcmReviewMarker{name=Path.GetFileName(path),sha256=proof.sha,identity=proof.identity,bytes=bytes.Length};
        }
        static MoveJournalWriter.JournalProof RequireOriginalReviewMarker(string path,CcmReviewMarker row)
        {
            var actual=CaptureReviewMarker(path);
            if(actual.bytes!=row.bytes||!SameReviewSha(actual.sha256,row.sha256)||
                (!String.IsNullOrEmpty(row.identity)&&actual.identity!=row.identity))
                throw new IOException("승인 이후 복구 보류 표식이 교체됐습니다.");
            return new MoveJournalWriter.JournalProof{sha=actual.sha256,identity=actual.identity};
        }
        // Index/activation baseline metadata is not a user's actual Save,
        // but it is part of the decision about whether that Save is owned by
        // the selected campaign. Pin its exact read-only SHA set throughout
        // an interrupted approval review; writers racing us cannot silently
        // replace an older baseline with a newer one after authorization.
        string ReviewSaveEvidenceSha(bool includeFolderNames=false,
            bool includePhysicalCopies=false, Func<string,string> verifiedHash=null)
        {
            string archives=Path.Combine(Root,"campaign-save-resume");
            var text=new StringBuilder(includePhysicalCopies?
                "CASE20_SAVE_OBSERVATION_V3_PHYSICAL\n":includeFolderNames?
                "CASE20_SAVE_OBSERVATION_V2\n":"CASE20_SAVE_OBSERVATION_V1\n");
            CcmSaveArchive.NoLinks(archives);
            var archiveAttributes=Data.CheckedAttributes(archives);
            if(archiveAttributes.HasValue)
            {
                if((archiveAttributes.Value&FileAttributes.Directory)==0)
                    throw new IOException("세이브 관찰 보관 경로가 폴더가 아닙니다.");
                if(includeFolderNames)text.Append("root:exists\n");
                int visited=0;
                foreach(string folder in Directory.GetDirectories(Data.IoPath(archives)).Select(Data.DisplayPath)
                    .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
                {
                    CcmSaveArchive.NoLinks(folder);
                    if(++visited>10000)
                        throw new IOException("세이브 관찰 보관 폴더가 과도합니다. 복구 검증을 중단합니다.");
                    if(includeFolderNames)
                        text.Append("folder:").Append(Path.GetFileName(folder)).Append("\n");
                    var abortedMetadata=Directory.EnumerateFiles(Data.IoPath(folder),"activation-observation.aborted-*.json").Select(Data.DisplayPath)
                        .Take(10001).ToArray();
                    if(abortedMetadata.Length>10000)throw new IOException("보존한 임시 저장 관찰이 너무 많아 승인 복구를 보류합니다.");
                    var metadataNames=new[]{"observation.json","index.json"}.Concat(
                        abortedMetadata.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(Path.GetFileName));
                    foreach(string name in metadataNames)
                    {
                        string file=Path.Combine(folder,name);
                        CcmSaveArchive.NoLinks(file);var metadataAttributes=Data.CheckedAttributes(file);
                        if(metadataAttributes.HasValue)
                        {
                            if((metadataAttributes.Value&FileAttributes.Directory)!=0)
                                throw new IOException("저장 관찰 메타데이터가 파일이 아닙니다.");
                            if(new FileInfo(Data.IoPath(file)).Length>8*1024*1024)throw new IOException("저장 관찰 메타데이터가 너무 커서 승인 복구를 보류합니다.");
                            string digest=verifiedHash==null?Data.Hash(file):verifiedHash(file);
                            if(name.StartsWith("activation-observation.aborted-",StringComparison.Ordinal)&&
                                name!="activation-observation.aborted-"+digest+".json")
                                throw new IOException("보존한 임시 저장 관찰의 SHA가 다릅니다. 승인 복구를 차단합니다.");
                            text.Append(Path.GetFileName(folder)).Append("/")
                                .Append(name).Append(":").Append(digest).Append("\n");
                        }
                    }
                    if(includePhysicalCopies)
                    {
                        // Metadata can be unchanged while an immutable Save
                        // object is truncated, replaced or removed. Approved
                        // recovery must pin the physical archived bytes too.
                        // This is CASE20-managed storage, NEVER the user's
                        // Documents Save/Bank or SC2 installation.
                        // One approved review may reuse exact bytes only while
                        // its no-write identity handles remain pinned. Every
                        // call still enumerates folders, objects and indexes.
                        string objects=Path.Combine(folder,"files");
                        CcmSaveArchive.NoLinks(objects);
                        string prefix=Path.GetFileName(folder)+"/files/";
                        var objectAttributes=Data.CheckedAttributes(objects);
                        bool exists=objectAttributes.HasValue;
                        if(exists&&(objectAttributes.Value&FileAttributes.Directory)==0)
                            throw new IOException("Save 사본 보관 경로가 폴더가 아닙니다.");
                        text.Append(prefix).Append(exists?"exists\n":"absent\n");
                        var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if(exists)
                        {
                            int count=0;
                            foreach(string entry in Data.Entries(objects)
                                .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
                            {
                                if(++count>10000)
                                    throw new IOException("복구 Save 물리 사본이 너무 많아 검증하지 못했습니다.");
                                CcmSaveArchive.NoLinks(entry);
                                string name=Path.GetFileName(entry);
                                var entryAttributes=Data.CheckedAttributes(entry);
                                if(!entryAttributes.HasValue||(entryAttributes.Value&FileAttributes.Directory)!=0||
                                    !System.Text.RegularExpressions.Regex.IsMatch(name,
                                        @"\A[0-9a-f]{64}\.SC2Save\z",
                                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                    throw new IOException("승인 복구에 검증하지 않은 Save 사본 항목이 있습니다: "+name);
                                var info=new FileInfo(Data.IoPath(entry));
                                if(info.Length<=0||info.Length>1024L*1024*1024)
                                    throw new IOException("Save 보관 사본 크기를 신뢰할 수 없습니다: "+name);
                                string digest=verifiedHash==null?Data.Hash(entry):verifiedHash(entry);
                                if(!SameReviewSha(digest,Path.GetFileNameWithoutExtension(name)))
                                    throw new IOException("복구 Save 물리 사본 SHA가 파일명과 일치하지 않습니다: "+name);
                                if(!found.Add(digest))
                                    throw new IOException("중복 Save 물리 사본이 발견되어 승인 복구를 중단했습니다.");
                                text.Append(prefix).Append(name).Append(":")
                                    .Append(info.Length).Append(":").Append(digest).Append("\n");
                            }
                        }
                        string index=Path.Combine(folder,"index.json");
                        var indexAttributes=Data.CheckedAttributes(index);
                        if(indexAttributes.HasValue)
                        {
                            CcmSaveArchive.NoLinks(index);
                            if((indexAttributes.Value&FileAttributes.Directory)!=0||new FileInfo(Data.IoPath(index)).Length>8*1024*1024)
                                throw new IOException("Save 보관 원장이 너무 커서 승인 복구를 차단했습니다.");
                            var rows=Data.Read<List<CcmSaveRecord>>(index);
                            if(rows==null||rows.Count>10000)
                                throw new IOException("Save 보관 원장의 항목을 검증할 수 없습니다.");
                            foreach(var row in rows)
                            {
                                if(row==null||!System.Text.RegularExpressions.Regex.IsMatch(
                                        row.sha256??"",@"\A[0-9a-fA-F]{64}\z")||
                                    row.bytes<=0||row.bytes>1024L*1024*1024||
                                    !found.Contains(row.sha256))
                                    throw new IOException("Save 원장의 물리 사본 SHA/크기가 불완전하여 승인 복구를 중단합니다.");
                                string file=Path.Combine(objects,row.sha256+".SC2Save");
                                CcmSaveArchive.NoLinks(file);
                                var fileAttributes=Data.CheckedAttributes(file);
                                if(!fileAttributes.HasValue||(fileAttributes.Value&FileAttributes.Directory)!=0||new FileInfo(Data.IoPath(file)).Length!=row.bytes)
                                    throw new IOException("Save 원장과 물리 백업 사본의 크기가 다릅니다.");
                            }
                        }
                    }
                }
            }
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(
                    Encoding.UTF8.GetBytes(text.ToString()))).Replace("-","").ToLowerInvariant();
        }
        // Pure isolated developer QA entrypoint. Never called by player UI.
        // Run the same full physical proof both before copying evidence and
        // immediately before the single-file commit. An intact active.json
        // alone never proves that its Mods, Maps or originals are intact.
        static string ReviewStateSha(State state)
        {
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    Data.Json.Serialize(state)))).Replace("-","").ToLowerInvariant();
        }
        static string RemovalArchiveName(string intentSha)
        { return "completed-removal-"+intentSha; }
        static bool RemovalMoveMatches(DeploymentMove move,string source,string destination,OwnedFile expected)
        {
            return move!=null&&move.node!=null&&expected!=null&&
                String.Equals(move.source,source,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(move.destination,destination,StringComparison.OrdinalIgnoreCase)&&
                move.node.hash==expected.hash&&move.node.directory==expected.directory;
        }
        // Empty active.json alone is NOT a recovery proof. Require the
        // exact previous active.json fingerprint from the durable intent,
        // a committed movement journal, and both sides of every returned
        // or restored container. No file is copied/deleted here.
        // A first-ever interrupted deployment has no active.json predecessor.
        // Resolve the lock root from the original, identity-bound intent only.
        string FirstReviewRoot(string marker)
        {
            if(Data.CheckedAttributes(statePath).HasValue||IsVanillaCcmActive)return null;
            CcmReviewMarker row=null;
            if(!Data.CheckedAttributes(marker).HasValue)
            {
                string pending=Path.Combine(Root,"review-operation.pending.json");
                if(!File.Exists(pending))return null;
                MoveJournalWriter.JournalProof proof;
                var r=ReadBoundJson<CcmReviewTransaction>(pending,4*1024*1024,out proof);
                RequireReviewJournalIdentity(r,proof);
                if(r.activeSha256!=ActiveAbsent||!System.Text.RegularExpressions.Regex.IsMatch(r.token??"",@"\A[0-9a-f]{32}\z"))return null;
                marker=Data.Under(Root,"reviewed-apply-"+r.token+"\\apply-operation.pending");
                row=r.markers.Single(x=>x.name=="apply-operation.pending");
                MoveJournalWriter.JournalProof sealProof;
                var seal=ReadBoundJson<CcmReviewSeal>(Path.Combine(Path.GetDirectoryName(marker),"verified-archive.json"),4*1024*1024,out sealProof);
                RequireReviewSealIdentity(r,seal,sealProof);
                RequireReviewArchivedIdentity(seal,row.name,marker,row.sha256);
                RequireReviewArchivedIdentity(seal,"review.json",Path.Combine(Path.GetDirectoryName(marker),"review.json"),proof.sha);
            }
            else row=CaptureReviewMarker(marker);
            string sha;
            var op=ReadRecoveryRecord<CcmMutationIntent>(marker,out sha);
            if(op==null||op.schema!=1||op.caseId!="CASE20"||op.operation!="in-flight-mutation"||
                op.proofSchema!=2||!BankRecordProof.SameNode(op.physicalIdentity,row.identity)||sha!=row.sha256||
                !String.Equals(op.storage,Root,StringComparison.OrdinalIgnoreCase)||op.activeBeforeSha256!=null||
                op.vanillaBeforeSha256!=null||op.saveObservationPendingBefore!=false||op.bankRecoveryPendingBefore!=false||
                String.IsNullOrWhiteSpace(op.gameRoot)||!Path.IsPathRooted(op.gameRoot))return null;
            CcmSaveArchive.NoLinks(op.gameRoot);
            return op.gameRoot;
        }
        void VerifyFirstRollback(State current,CcmReviewTransaction review,bool selecting,Func<string,string> read)
        {
            var marker=review.markers.Single(x=>x.name=="apply-operation.pending");
            string path=Path.Combine(Root,marker.name);
            if(File.Exists(path))RequireOriginalReviewMarker(path,marker);
            if(current.active!=null||!Data.SameState(Current(),new State())||
                !String.Equals(current.gameRoot,FirstReviewRoot(path),StringComparison.OrdinalIgnoreCase))
                throw new IOException("최초 적용 전 상태를 확인할 수 없습니다.");
            string folder=review.removalArchive;
            if(selecting)
            {
                string bound=RemovalArchiveName(marker.sha256);
                if(Directory.Exists(Data.Under(Root,bound)))folder=bound;
                else
                {
                    var time=File.GetCreationTimeUtc(path);
                    var matches=Directory.GetDirectories(Root,"recovered-*").Where(d=>
                        CcmTransitionGate.RemovalArchiveAllowed(Path.GetFileName(d),marker.sha256)&&
                        Directory.GetLastWriteTimeUtc(d)>=time&&File.Exists(Data.Under(d,MoveRecoveryOriginalName))).Take(2).ToArray();
                    if(matches.Length!=1)throw new IOException("최초 적용 복구 원본을 하나로 확정할 수 없습니다.");
                    folder=Path.GetFileName(matches[0]);
                }
            }
            if(!CcmTransitionGate.RemovalArchiveAllowed(folder,marker.sha256))throw new IOException("복구 경로 불일치");
            string sha,originalSha;
            var record=ReadRecoveryRecord<MoveRecoveryJournal>(Data.Under(Root,folder+"\\journal.json"),out sha);
            var original=ReadRecoveryRecord<Journal>(Data.Under(Root,folder+"\\"+MoveRecoveryOriginalName),out originalSha);
            if(record==null||record.committed||record.moves==null||record.moves.Count!=0||
                record.activeBeforeSha256!=ActiveAbsent||!Data.SameState(record.before,new State())||
                !String.Equals(record.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase)||
                original==null||original.committed||original.moves==null||original.moves.Count==0||
                record.recoveryOriginalSha256!=originalSha||(!selecting&&review.removalJournalSha256!=sha)||
                !Data.SameState(PendingMovePrefix(original,0),PendingMovePrefix(record,0)))
                throw new IOException("최초 적용 복구 전후 기록이 일치하지 않습니다.");
            var endpoints=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            foreach(var m in original.moves)
            {
                if(m==null||!RecoveryDigestValid(m.node)||String.IsNullOrEmpty(m.node.hash))throw new IOException("복구 파일 증거 누락");
                ValidateMovePath(m.source,current.gameRoot);ValidateMovePath(m.destination,current.gameRoot);
                string from=CanonicalMovePath(m.source),to=CanonicalMovePath(m.destination);
                if(!endpoints.ContainsKey(from))endpoints.Add(from,m.node);
                if(!endpoints.ContainsKey(to))endpoints.Add(to,null);
            }
            foreach(var pair in endpoints){
                if(pair.Value!=null)VerifyNode(pair.Key,pair.Value,null,read);
                else if(Data.CheckedAttributes(pair.Key).HasValue)throw new IOException("최초 적용 전 경로에 파일이 남았습니다: "+pair.Key);
            }
            review.removalArchive=folder;review.removalJournalSha256=sha;
        }
        void RequireInactiveRemovalPhysical(State current,CcmReviewTransaction review,bool selecting)
        {RequireInactiveRemovalPhysical(current,review,selecting,null);}
        void RequireInactiveRemovalPhysical(State current,CcmReviewTransaction review,bool selecting,
            Func<string,string> verifiedHash)
        {
            if(review.activeSha256==ActiveAbsent){VerifyFirstRollback(current,review,selecting,verifiedHash);return;}
            var crossMarker=review.markers.SingleOrDefault(m=>m.name=="apply-operation.pending");
            if(crossMarker!=null)
            {
                string crossName="dedicated-ccm-completed-"+crossMarker.sha256;
                if(CcmTransitionGate.CrossArchiveAllowed(crossName,crossMarker.sha256)&&
                    (selecting?Data.CheckedAttributes(Data.Under(Root,crossName)).HasValue:
                        CcmTransitionGate.CrossArchiveAllowed(review.removalArchive,crossMarker.sha256)))
                {
                    string crossIntent=Data.Under(Root,crossMarker.name);
                    if(!File.Exists(crossIntent)&&!selecting)
                        crossIntent=Data.Under(Root,"reviewed-apply-"+review.token+"\\"+crossMarker.name);
                    RequireCrossCommittedReview(current,review,selecting,crossIntent);
                    return;
                }
            }
            if(current.active!=null||current.versionKey!=null||current.applyMode!=null||
                current.previousActive!=null||current.movedDeployment||IsVanillaCcmActive||
                current.files==null||current.files.Count!=0||
                current.managed==null||current.managed.Count!=0||
                current.originals==null||current.createdDirectories==null)
                throw new IOException("기본 캠페인 복원 후 비활성 상태가 올바르지 않습니다.");
            var marker=review.markers.SingleOrDefault(x=>x.name=="apply-operation.pending");
            if(marker==null||!System.Text.RegularExpressions.Regex.IsMatch(marker.sha256??"",
                @"\A[0-9a-fA-F]{64}\z"))
                throw new IOException("기본 캠페인 복원 전 원본 적용 표식이 없습니다.");
            string markerPath=Data.Under(Root,marker.name);
            if(!File.Exists(markerPath)&&!selecting)
                markerPath=Data.Under(Root,"reviewed-apply-"+review.token+"\\"+marker.name);
            CcmSaveArchive.NoLinks(markerPath);
            if(!File.Exists(markerPath)||new FileInfo(markerPath).Length!=marker.bytes||marker.bytes>65536)
                throw new IOException("기본 캠페인 복원 표식의 원본이 없습니다.");
            string markerSha;
            var intent=ReadRecoveryRecord<CcmMutationIntent>(markerPath,out markerSha);
            if(!SameReviewSha(markerSha,marker.sha256)||intent==null||intent.schema!=1||
                intent.caseId!="CASE20"||intent.operation!="in-flight-mutation"||
                !String.Equals(intent.storage,Root,StringComparison.OrdinalIgnoreCase)||
                (intent.gameRoot!=null&&!String.Equals(intent.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase))||
                intent.vanillaBeforeSha256!=null||intent.saveObservationPendingBefore!=false||
                intent.bankRecoveryPendingBefore!=false||
                !System.Text.RegularExpressions.Regex.IsMatch(intent.activeBeforeSha256??"",
                    @"\A[0-9a-fA-F]{64}\z"))
                throw new IOException("기본 캠페인 복원 전 적용 표식의 SHA 또는 상태가 일치하지 않습니다.");
            string deterministic=RemovalArchiveName(markerSha);
            string selectedName=review.removalArchive,selectedSha=review.removalJournalSha256;
            MoveRecoveryJournal selected=null;
            if(selecting)
            {
                // Older builds archived a committed removal to a random
                // recovered-* folder. Accept exactly one pre-state match;
                // never choose the newest folder by timestamp.
                var names=Directory.Exists(Data.Under(Root,deterministic))?
                    new[]{deterministic}:Directory.EnumerateDirectories(Root,"completed-removal-*")
                        .Concat(Directory.EnumerateDirectories(Root,"recovered-*"))
                        .Select(Path.GetFileName).Take(10001).ToArray();
                if(names.Length>10000)throw new IOException("복구 보관 기록이 너무 많아 자동 선택하지 않았습니다.");
                foreach(string name in names)
                {
                    if(!CcmTransitionGate.RemovalArchiveAllowed(name,markerSha))continue;
                    string path=Data.Under(Root,name+"\\journal.json");
                    if(!File.Exists(path))continue;
                    string sha;
                    var candidate=ReadRecoveryRecord<MoveRecoveryJournal>(path,out sha);
                    if(candidate==null||!candidate.committed||candidate.moves==null||candidate.before==null||
                        !SameReviewSha(ReviewStateSha(candidate.before),intent.activeBeforeSha256))continue;
                    if(selected!=null)
                        throw new IOException("같은 적용 전 상태의 복원 저널이 여러 개입니다. 임의 선택하지 않습니다.");
                    selected=candidate;selectedName=name;selectedSha=sha;
                }
            }
            else
            {
                if(!CcmTransitionGate.RemovalArchiveAllowed(selectedName,markerSha)||
                    String.IsNullOrWhiteSpace(selectedSha))
                    throw new IOException("승인된 기본 캠페인 복원 저널의 경로 또는 SHA가 없습니다.");
                string actual;
                selected=ReadRecoveryRecord<MoveRecoveryJournal>(Data.Under(Root,selectedName+"\\journal.json"),out actual);
                if(!SameReviewSha(actual,selectedSha))
                    throw new IOException("승인 복구 시작 뒤 기본 캠페인 복원 저널이 변경됐습니다.");
            }
            if(selected==null||!selected.committed||selected.recoveryOriginalSha256!=null||
                selected.moves==null||selected.paths==null||selected.before==null||
                !SameReviewSha(ReviewStateSha(selected.before),intent.activeBeforeSha256))
                throw new IOException("확인된 기본 캠페인 복원 완료 기록이 없습니다. 보류 표식을 유지합니다.");
            var before=selected.before;
            if(!before.movedDeployment||String.IsNullOrWhiteSpace(before.active)||
                String.IsNullOrWhiteSpace(before.versionKey)||
                (before.applyMode!=CampaignApplyMode.Conflict&&before.applyMode!=CampaignApplyMode.ConflictBank)||
                !String.Equals(selected.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(before.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase)||
                before.files==null||before.managed==null||before.originals==null||before.createdDirectories==null)
                throw new IOException("기본 캠페인 복원 전 활성 기록이 일치하지 않습니다.");
            var item=FindVersion(before.active,before.versionKey);
            if(item==null||!CampaignApplyMode.ForCcm(item)||
                Data.Json.Serialize(DeploymentFiles(item.files))!=Data.Json.Serialize(before.files)||
                Data.Json.Serialize(before.originals.OrderBy(x=>x.path,StringComparer.OrdinalIgnoreCase).ToList())!=
                    Data.Json.Serialize(current.originals.OrderBy(x=>x.path,StringComparer.OrdinalIgnoreCase).ToList())||
                !before.createdDirectories.SequenceEqual(current.createdDirectories))
                throw new IOException("복원된 보관 버전 또는 원본 백업 목록이 적용 전 기록과 다릅니다.");
            var paths=before.files.Select(x=>Container(x.path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var originals=before.originals.ToDictionary(x=>x.path,StringComparer.OrdinalIgnoreCase);
            var managed=before.managed.ToDictionary(x=>x.path,StringComparer.OrdinalIgnoreCase);
            if(paths.Count==0||paths.Count!=managed.Count||!selected.paths.SequenceEqual(paths,StringComparer.OrdinalIgnoreCase))
                throw new IOException("기본 캠페인 복원 대상 목록이 올바르지 않습니다.");
            var observed=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            int index=0;
            foreach(string relative in paths)
            {
                OwnedFile node,original;
                if(!managed.TryGetValue(relative,out node)||String.IsNullOrEmpty(node.hash)||
                    !originals.TryGetValue(relative,out original)||String.IsNullOrEmpty(original.backup)||
                    index>=selected.moves.Count||
                    !RemovalMoveMatches(selected.moves[index++],Target(current.gameRoot,relative),
                        StoredPath(item,"deploy\\"+relative),node))
                    throw new IOException("반환된 캠페인 이동 기록이 일치하지 않습니다: "+relative);
                VerifyNode(StoredPath(item,"deploy\\"+relative),node,observed,verifiedHash);
                VerifyNode(Target(current.gameRoot,relative),original,null,verifiedHash);
            }
            foreach(string relative in paths)
            {
                var original=originals[relative];
                if(original.hash==null)continue;
                if(index>=selected.moves.Count||
                    !RemovalMoveMatches(selected.moves[index++],Data.Under(transaction,"restore\\"+relative),
                        Target(current.gameRoot,relative),original))
                    throw new IOException("원본 복원 이동 기록이 일치하지 않습니다: "+relative);
            }
            if(index!=selected.moves.Count)
                throw new IOException("예상하지 못한 복원 이동이 기록되어 있습니다.");
            foreach(var original in before.originals)
            {
                if(String.IsNullOrEmpty(original.backup))
                    throw new IOException("원본 백업 경로가 확인되지 않습니다.");
                VerifyNode(OriginalPath(original),original,null,verifiedHash);
            }
            foreach(var file in before.files)
            {
                string hash;
                if(!observed.TryGetValue(Data.ObservedPathKey(packages,Id(item.id)+"\\versions\\"+Id(item.versionKey)+"\\deploy\\"+file.path),out hash)||hash!=file.hash)
                    throw new IOException("반환한 보관 캠페인 파일 SHA가 다릅니다: "+file.path);
            }
            if(!SameReviewSha(Data.Hash(Data.Under(Root,selectedName+"\\journal.json")),selectedSha)||
                !SameReviewSha(Data.Hash(markerPath),markerSha))
                throw new IOException("복원 검증 중 보류 표식 또는 저널이 변경됐습니다.");
            if(selecting){review.removalArchive=selectedName;review.removalJournalSha256=selectedSha;}
        }
        void RequireReviewPhysical(State current,CcmReviewTransaction review,bool selecting=false)
        {RequireReviewPhysical(current,review,selecting,null);}
        void RequireReviewPhysical(State current,CcmReviewTransaction review,bool selecting,
            Func<string,string> verifiedHash)
        {
            if(current.active==null)
            {
                RequireInactiveRemovalPhysical(current,review,selecting,verifiedHash);
                return;
            }
            if(review.removalArchive!=null||review.removalJournalSha256!=null)
                throw new IOException("활성 캠페인에 기본 캠페인 복원 증거를 사용할 수 없습니다.");
            var selected=FindVersion(current.active,current.versionKey);
            if(selected==null||!CampaignApplyMode.ForCcm(selected))
                throw new IOException("승인 복구에서 정확한 CCM 캠페인 버전을 찾지 못했습니다.");
            if(IsVanillaCcmActive)
            {
                if(!VanillaBranchPhysicallyReady(selected,current.gameRoot,false,verifiedHash)||
                    (current.applyMode!=CampaignApplyMode.Ccm&&
                     current.applyMode!=CampaignApplyMode.CcmFull))
                    throw new IOException("원본 CCM 맵/모드 적용 SHA가 보존되지 않았습니다.");
            }
            else
            {
                if(current.applyMode!=CampaignApplyMode.Conflict&&
                    current.applyMode!=CampaignApplyMode.ConflictBank)
                    throw new IOException("적용 방식 정보가 바뀌었습니다.");
                var inspection=InspectActiveRepair(verifiedHash);
                if(!String.IsNullOrWhiteSpace(inspection.blockedReason)||
                    inspection.IssueCount!=0)
                    throw new IOException("복구 검증에서 물리 맵/모드 SHA가 다릅니다: "+
                        (inspection.blockedReason??
                        String.Join(",",inspection.missing.Concat(inspection.changed))));
                foreach(var original in current.originals)
                    VerifyNode(OriginalPath(original),original,null,verifiedHash);
                foreach(var file in DeploymentFiles(selected.files))
                    VerifyNode(Target(current.gameRoot,file.path),file,null,verifiedHash);
            }
        }
        // Caller holds BOTH the storage and game OS mutex, has confirmed
        // approval, verified on-disk map/mod + Save/Bank preconditions, and
        // rechecked the selected game after acquiring those mutexes.
        string CommitInterruptedReview(State current,string intent,string abandoned)
        {
            // The recovery gate is held for this single explicit review. Pin
            // verified bytes against writes and recheck file identity plus
            // every directory member at each durable boundary. Dispose all
            // witnesses on success or failure; never persist a hash shortcut.
            using(var verified=new CcmVerifiedMoveHashes())
                return CommitInterruptedReview(current,intent,abandoned,verified.ReadSourceHash);
        }
        string CommitInterruptedReview(State current,string intent,string abandoned,
            Func<string,string> verifiedHash)
        {
            string pending=Path.Combine(Root,"review-operation.pending.json");
            CcmSaveArchive.NoLinks(pending);
            CcmReviewTransaction journal;
            MoveJournalWriter.JournalProof pendingProof;
            if(Data.CheckedAttributes(pending).HasValue)
                journal=ReadBoundJson<CcmReviewTransaction>(pending,4*1024*1024,out pendingProof);
            else
            {
                var rows=new List<CcmReviewMarker>();
                foreach(string marker in new[]{intent,abandoned}.Where(p=>Data.CheckedAttributes(p).HasValue))
                    rows.Add(CaptureReviewMarker(marker));
                if(rows.Count==0)return null;
                journal=new CcmReviewTransaction {
                    schema=2,proofSchema=2,token=Guid.NewGuid().ToString("N"),
                    anchorRequired=true,saveEvidenceIncludesFolders=true,
                    saveEvidenceIncludesPhysicalCopies=true,
                    campaign=current.active,versionKey=current.versionKey,
                    applyMode=current.applyMode,gameRoot=current.gameRoot,
                    activeSha256=StateProofSha(OptionalStateProof(statePath)),
                    vanillaSha256=IsVanillaCcmActive?Data.Hash(VanillaStateFile):null,
                    saveEvidenceSha256=ReviewSaveEvidenceSha(true,true,verifiedHash),
                    markers=rows,startedUtc=DateTime.UtcNow.ToString("o")
                };
                RequireReviewPhysical(current,journal,true,verifiedHash);
                // User-confirmed rollback discards no Save data and never
                // promotes an unverifiable crash-time observation baseline.
                CcmSaveArchive.ArchiveInterruptedActivations(Root,CcmSaveDocuments,FindVersion);
                journal.saveEvidenceSha256=ReviewSaveEvidenceSha(true,true,verifiedHash);
                foreach(var row in rows)RequireOriginalReviewMarker(Path.Combine(Root,row.name),row);
                pendingProof=PublishProtectedStateWithIntent(pending,identity=>{
                    journal.physicalIdentity=identity;return IdentityBytes(journal);
                },null,null);
            }
            RequireReviewJournalIdentity(journal,pendingProof);
            if(journal==null||journal.schema!=2||
                !System.Text.RegularExpressions.Regex.IsMatch(journal.token??"",
                    @"\A[0-9a-f]{32}\z")||journal.markers==null||
                journal.markers.Count<1||journal.markers.Count>2||
                journal.markers.Select(x=>x.name).Distinct(StringComparer.Ordinal).Count()
                    !=journal.markers.Count||
                journal.markers.Any(x=>x==null||!ReviewMarkerName(x.name)||
                    String.IsNullOrWhiteSpace(x.sha256)||x.bytes<0||
                    journal.proofSchema==2&&String.IsNullOrWhiteSpace(x.identity))||
                journal.campaign!=current.active||
                journal.versionKey!=current.versionKey||
                journal.applyMode!=current.applyMode||
                !String.Equals(journal.gameRoot,current.gameRoot,
                    StringComparison.OrdinalIgnoreCase)||
                !SameReviewSha(journal.activeSha256,StateProofSha(OptionalStateProof(statePath)))||
                String.IsNullOrWhiteSpace(journal.saveEvidenceSha256)||
                !SameReviewSha(journal.saveEvidenceSha256,
                    ReviewSaveEvidenceSha(journal.saveEvidenceIncludesFolders,
                        journal.saveEvidenceIncludesPhysicalCopies,verifiedHash))||
                !SameReviewSha(journal.vanillaSha256,
                    IsVanillaCcmActive?Data.Hash(VanillaStateFile):null))
                throw new IOException("미완료 승인 복구 저널·현재 적용 파일/설정 SHA가 일치하지 않습니다. 원본 기록을 보존하고 복구 검토를 중단합니다.");
            RequireReviewPhysical(current,journal,false,verifiedHash);
            // Reject a newly appearing, unpinned marker rather than quietly
            // archiving only the old ones. A mutex abandonment DURING review
            // is already witnessed by this independently durable journal.
            foreach(string marker in new[]{intent,abandoned})
                if(Data.CheckedAttributes(marker).HasValue&&!journal.markers.Any(x=>
                    x.name==Path.GetFileName(marker)))
                    throw new IOException("승인 복구가 시작된 뒤 예상하지 못한 적용 보류 표식이 생겼습니다. 자동 확정하지 않습니다.");
            string staging=Path.Combine(Root,"review-staging-"+journal.token);
            string folder=Path.Combine(Root,"reviewed-apply-"+journal.token);
            string journalSha=pendingProof.sha;
            RequireOptionalStateProof(pending,pendingProof);
            if(Directory.Exists(folder)&&Directory.Exists(staging))
                throw new IOException("공개된 승인 복구와 미완료 임시 폴더가 동시에 있습니다. 수동 증거 확인이 필요합니다.");
            if(!Directory.Exists(folder))
            {
                if(!Directory.Exists(staging))Directory.CreateDirectory(staging);
                CcmSaveArchive.NoLinks(staging);
                string originalReview=Path.Combine(staging,"review.json");
                if(!File.Exists(originalReview))
                    DurableReviewCopyNew(pending,originalReview,pendingProof);
                if(!SameReviewSha(Data.Hash(originalReview),journalSha))
                    throw new IOException("스테이징 승인 기록 SHA가 변경됐습니다. 임시 증거를 삭제하지 않고 복구를 차단합니다.");
                foreach(var row in journal.markers)
                {
                    string original=Path.Combine(Root,row.name);
                    string saved=Path.Combine(staging,row.name);
                    if(!File.Exists(saved))
                    {
                        var originalProof=RequireOriginalReviewMarker(original,row);
                        DurableReviewCopyNew(original,saved,originalProof);
                    }
                    if(new FileInfo(saved).Length!=row.bytes||
                        !SameReviewSha(Data.Hash(saved),row.sha256))
                        throw new IOException("보류 사본/원본 SHA가 일치하지 않습니다. 확인 없이 원본을 제거하지 않습니다.");
                    RequireOriginalReviewMarker(original,row);
                }
                string sealPath=Path.Combine(staging,"verified-archive.json");
                var seal=new CcmReviewSeal {
                    schema=2,token=journal.token,transactionSha256=journalSha,
                    markerCount=journal.markers.Count,gameTransactionAbsent=true,
                    vanillaTransactionAbsent=true,bankTransactionAbsent=true,
                    saveObservationPendingAbsent=true
                };
                if(!File.Exists(sealPath))
                {
                    if(journal.proofSchema==2)
                    {
                        seal.proofSchema=2;
                        seal.archivedIdentities=journal.markers.Select(r=>r.name).Concat(new[]{"review.json"})
                            .ToDictionary(n=>n,n=>MoveJournalWriter.ReadProof(Path.Combine(staging,n)).identity,StringComparer.Ordinal);
                        PublishProtectedStateWithIntent(sealPath,identity=>{
                            seal.physicalIdentity=identity;return IdentityBytes(seal);
                        },null,null);
                    }
                    else DurableReviewWriteNew(sealPath,seal);
                }
                MoveJournalWriter.JournalProof sealProof;
                var existingSeal=ReadBoundJson<CcmReviewSeal>(sealPath,4*1024*1024,out sealProof);
                RequireReviewSealIdentity(journal,existingSeal,sealProof);
                if(existingSeal==null||existingSeal.schema!=2||
                    existingSeal.token!=seal.token||
                    !SameReviewSha(existingSeal.transactionSha256,journalSha)||
                    existingSeal.markerCount!=seal.markerCount||
                    !existingSeal.gameTransactionAbsent||
                    !existingSeal.vanillaTransactionAbsent||
                    !existingSeal.bankTransactionAbsent||
                    !existingSeal.saveObservationPendingAbsent)
                    throw new IOException("승인 복구 봉인과 트랜잭션 기록이 일치하지 않습니다.");
                if(journal.proofSchema==2)
                {
                    foreach(var row in journal.markers)RequireReviewArchivedIdentity(existingSeal,row.name,Path.Combine(staging,row.name),row.sha256);
                    RequireReviewArchivedIdentity(existingSeal,"review.json",originalReview,journalSha);
                }
                RequireOptionalStateProof(pending,pendingProof);
                var stagingProof=Storage.CaptureInstallShapeProof(staging);
                Storage.MoveRecordedInstallShape(staging,folder,stagingProof.hash,stagingProof);
            }
            CcmSaveArchive.NoLinks(folder);
            string recorded=Path.Combine(folder,"review.json");
            string sealedFile=Path.Combine(folder,"verified-archive.json");
            if(!File.Exists(recorded)||!SameReviewSha(Data.Hash(recorded),journalSha)||
                !File.Exists(sealedFile))
                throw new IOException("공개된 승인 복구 기록의 영속 SHA 증거가 불완전합니다.");
            MoveJournalWriter.JournalProof publishedSealProof;
            var published=ReadBoundJson<CcmReviewSeal>(sealedFile,4*1024*1024,out publishedSealProof);
            RequireReviewSealIdentity(journal,published,publishedSealProof);
            if(published==null||published.schema!=2||
                published.token!=journal.token||
                !SameReviewSha(published.transactionSha256,journalSha)||
                published.markerCount!=journal.markers.Count||
                !published.gameTransactionAbsent||!published.vanillaTransactionAbsent||
                !published.bankTransactionAbsent||!published.saveObservationPendingAbsent)
                throw new IOException("공개된 승인 복구 봉인 정보가 저널과 다릅니다.");
            // Verify ALL durable marker copies before the first deletion,
            // and again per original. This also covers restart with one or
            // both originals already removed by the previous EXE.
            foreach(var row in journal.markers)
            {
                string saved=Path.Combine(folder,row.name);
                CcmSaveArchive.NoLinks(saved);
                if(!File.Exists(saved)||new FileInfo(saved).Length!=row.bytes||
                    !SameReviewSha(Data.Hash(saved),row.sha256))
                    throw new IOException("공개된 두 표식 중 하나의 SHA가 다릅니다. 복구 확정을 금지합니다.");
                if(journal.proofSchema==2)RequireReviewArchivedIdentity(published,row.name,saved,row.sha256);
            }
            if(journal.proofSchema==2)RequireReviewArchivedIdentity(published,"review.json",recorded,journalSha);
            // Publish the independent durable anchor before deleting either
            // original. If the process exits before anchor publication, the
            // existing pending journal still blocks launch and permits retry.
            if(journal.anchorRequired)
            {
                string anchor=Path.Combine(Root,
                    "review-anchor-"+journal.token+".json");
                CcmSaveArchive.NoLinks(anchor);
                if(!File.Exists(anchor))DurableReviewCopyNew(pending,anchor,pendingProof);
                if(!SameReviewSha(Data.Hash(anchor),journalSha))
                    throw new IOException("독립 승인 커밋 보존 표식 SHA가 다릅니다. 실행과 복구를 중단합니다.");
            }
            foreach(var row in journal.markers)
            {
                string original=Path.Combine(Root,row.name);
                CcmSaveArchive.NoLinks(original);
                if(Data.CheckedAttributes(original).HasValue)
                {
                    var originalProof=RequireOriginalReviewMarker(original,row);
                    RequireOptionalStateProof(pending,pendingProof);
                    RequireOptionalStateProof(sealedFile,publishedSealProof);
                    string saved=Path.Combine(folder,row.name);
                    using(var parents=new VerifiedRecycle.ParentPins(saved))
                    using(var pin=new FileStream(Data.IoPath(saved),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        string savedIdentity=BulkCleanup.FileIdentity(pin);
                        if(Data.HashOpen(pin,System.Threading.CancellationToken.None)!=row.sha256||
                            (journal.proofSchema==2&&savedIdentity!=published.archivedIdentities[row.name]))
                            throw new IOException("복구 보관본이 변경됐습니다.");
                        parents.Verify();
                        Storage.DeleteExactInstallFile(original,originalProof.sha,originalProof.identity);
                    }
                }
            }
            // The pending journal is the authoritative blocker even when
            // BOTH original markers are now absent. Confirm exact current
            // registry identity and absence of all other pending operations.
            if(!SameReviewSha(StateProofSha(OptionalStateProof(statePath)),journal.activeSha256)||
                !SameReviewSha(IsVanillaCcmActive?Data.Hash(VanillaStateFile):null,
                    journal.vanillaSha256)||
                !SameReviewSha(ReviewSaveEvidenceSha(journal.saveEvidenceIncludesFolders,
                    journal.saveEvidenceIncludesPhysicalCopies,verifiedHash),
                    journal.saveEvidenceSha256)||
                Directory.Exists(transaction)||HasPendingVanillaOperation||
                BankPlacement.HasPending(Root)||BankPlaySafety.HasUnresolvedMove(Root)||
                journal.markers.Any(x=>Data.CheckedAttributes(Path.Combine(Root,x.name)).HasValue)||
                CcmTransitionGate.HasUnsettledSaveObservation(Root))
                throw new IOException("복구 커밋 직전 파일/설정/Save/Bank 상태가 변했습니다. 승인 저널을 보존하고 모든 실행을 차단합니다.");
            RequireReviewPhysical(current,journal,false,verifiedHash);
            string committed=Path.Combine(folder,"review-commit.json");
            if(File.Exists(committed))
                throw new IOException("승인 복구 완료 기록이 이미 존재합니다. 저널을 임의 덮어쓰지 않습니다.");
            RequireOptionalStateProof(sealedFile,publishedSealProof);
            if(journal.proofSchema==2)
            {
                foreach(var row in journal.markers)
                    RequireReviewArchivedIdentity(published,row.name,Path.Combine(folder,row.name),row.sha256);
                RequireReviewArchivedIdentity(published,"review.json",recorded,journalSha);
            }
            using(var fromParents=new VerifiedRecycle.ParentPins(pending))
            using(var toParents=new VerifiedRecycle.ParentPins(committed))
            using(var pin=BulkCleanup.OpenZipForRename(pending))
            {
                MoveJournalWriter.RequireProof(new MoveJournalWriter.JournalProof{
                    identity=BulkCleanup.FileIdentity(pin),sha=Data.HashOpen(pin,System.Threading.CancellationToken.None)},pendingProof);
                fromParents.Verify();toParents.Verify();
                BulkCleanup.RenameVerifiedHandle(pin,committed);
            }
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(committed),pendingProof,true);
            return folder;
        }
        // This is explicitly user-confirmed recovery, not an automatic
        // post-crash retry. A missing/forged state, modified deployment, Save
        // or Bank uncertainty keeps both markers in place. Verified evidence
        // is archived rather than deleting the old in-flight intent.
        public string ReviewInterruptedApplyAfterApproval(bool approved)
        {return ReviewInterruptedApplyAfterApproval(approved,false);}
        public string ReviewInterruptedApplyWithRepairAfterApproval(bool approved)
        {return ReviewInterruptedApplyAfterApproval(approved,true);}
        public string LastActiveRecoveryBackup { get; private set; }
        string ReviewInterruptedApplyAfterApproval(bool approved,bool repairManagedFiles)
        {
            LastActiveRecoveryBackup=null;
            if(!approved)throw new InvalidOperationException("중단된 전환 복구에 대한 사용자 확인이 필요합니다.");
            string intent=Path.Combine(Root,"apply-operation.pending");
            string abandoned=Path.Combine(Root,"concurrent-apply-abandoned.pending");
            if(!Data.CheckedAttributes(intent).HasValue&&!Data.CheckedAttributes(abandoned).HasValue&&
                !Data.CheckedAttributes(Path.Combine(Root,"review-operation.pending.json")).HasValue)
            {
                if(CcmTransitionGate.HasBrokenPublishedReview(Root))
                    throw new IOException("과거 복구의 완료 증거 SHA가 불완전합니다. 자동 복구하거나 삭제하지 않고 수동 검토가 필요합니다.");
                return null;
            }
            var initial=Current();
            if(String.IsNullOrWhiteSpace(initial.gameRoot))initial.gameRoot=FirstReviewRoot(intent);
            if(String.IsNullOrWhiteSpace(initial.gameRoot))
                throw new IOException("적용 대상 게임 기록이 없어 안전한 복구 완료를 증명할 수 없습니다. 보류 기록을 유지합니다.");
            using(CcmTransitionGate.Enter(Root,initial.gameRoot,true))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(Directory.Exists(transaction)||HasPendingVanillaOperation||HasPendingDedicatedCcmHandoff||
                    BankPlacement.HasPending(Root)||BankPlaySafety.HasUnresolvedMove(Root))
                    throw new IOException("CCM/Bank 미완료 복구 기록이 남았습니다. 관련 복구를 먼저 검증하세요. 적용 보류 기록은 유지합니다.");
                var current=Current();
                if(String.IsNullOrWhiteSpace(current.gameRoot))current.gameRoot=FirstReviewRoot(intent);
                if(current.active!=initial.active||current.versionKey!=initial.versionKey||
                    current.applyMode!=initial.applyMode||
                    !String.Equals(current.gameRoot,initial.gameRoot,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("복구 점검 중 적용 대상이 변경됐습니다. 보류 기록을 유지합니다.");
                if((current.active!=null&&(String.IsNullOrWhiteSpace(current.active)||
                    String.IsNullOrWhiteSpace(current.versionKey)))||
                    !File.Exists(Path.Combine(current.gameRoot,"StarCraft II.exe")))
                    throw new IOException("확인된 활성 캠페인/게임 경로가 없어 안전한 복구 완료를 주장할 수 없습니다.");
                // A rolled-back transition may have restored an already
                // damaged prior deployment, or another manager may have
                // edited a container outside the interrupted move list.
                // Repair its verified immutable payload under the SAME
                // recovery lock, retaining the original intent until the
                // physical and Save/Bank review is completely successful.
                if(repairManagedFiles&&current.active!=null&&!IsVanillaCcmActive&&
                    (current.applyMode==CampaignApplyMode.Conflict||current.applyMode==CampaignApplyMode.ConflictBank))
                {
                    var inspection=InspectActiveRepair();
                    currentRecoveryStop.ThrowIfCancellationRequested();
                    currentRecoveryStop=System.Threading.CancellationToken.None;
                    if(inspection.canRepair)
                    {
                        TransitionIoProgress.Mark("복구된 캠페인의 누락·변경 파일 추가 복원 중");
                        LastActiveRecoveryBackup=RepairActiveFilesCore(true
                            );
                    }
                }
                return CommitInterruptedReview(current,intent,abandoned);
            }
        }
        public Library(string root):this(root,true){}
        Library(string root,bool create)
        {
            Root = Path.GetFullPath(root);
            packages = Path.Combine(Root, "packages");
            statePath = Path.Combine(Root, "active.json");
            transaction = Path.Combine(Root, "transaction");
            if(create)Directory.CreateDirectory(packages);
            else if(!Directory.Exists(Data.IoPath(packages)))
                throw new IOException("격납고 보관소의 packages 폴더가 없습니다.");
            if(create)EnsureImportPublicationSettled();
        }
        internal static Library InspectExisting(string root)
        {
            var library=new Library(root,false);
            if(HasPendingLibraryPublication(root))
                throw new IOException("미완료 ZIP 등록 또는 버전 분리 기록이 있어 읽기 전용 보관소 검사를 중단합니다.");
            CcmSaveArchive.NoLinks(library.packages);
            string quarantine=library.RecoveryQuarantineCampaignRoot;
            CcmSaveArchive.NoLinks(quarantine);
            if(Data.CheckedAttributes(quarantine).HasValue)
                foreach(string folder in Directory.GetDirectories(Data.IoPath(quarantine)))
                {
                    string path=Data.DisplayPath(folder);
                    CcmSaveArchive.NoLinks(path);
                    if((Data.CheckedAttributes(Path.Combine(path,"manifest.json")).HasValue ||
                        Data.CheckedAttributes(Path.Combine(path,"record.json")).HasValue) &&
                        !ManifestRestored(Path.Combine(path,"record.json")))
                        throw new IOException("격리된 캠페인 기록이 있어 연결하지 않았습니다. 기존 보관소에서 먼저 복구 상태를 확인하세요.");
                }
            return library;
        }
        internal static void RequireReconnectable(string root)
        {
            CcmSaveArchive.NoLinks(root);
            if(HasPendingLibraryPublication(root)||
                BankPlacement.HasGameRecoveryBoundary(root)||
                BankPlaySafety.HasUnresolvedMove(root)||
                CcmTransitionGate.HasUnsettledSaveObservation(root))
                throw new IOException("완료되지 않은 캠페인 전환·ZIP 등록·Bank·Save 복구가 있어 보관소를 변경하지 않았습니다. 먼저 복구 상태를 확인하세요.\n"+root);
        }
        private static string Id(string id)
        {
            if (String.IsNullOrWhiteSpace(id) || id.Length > 100 ||
                id.Any(c => !(Char.IsLetterOrDigit(c) || c == '-' || c == '_')))
                throw new InvalidDataException("캠페인 ID는 글자·숫자·하이픈·밑줄만 사용할 수 있습니다.");
            return id;
        }
        private string ManifestPath(string id) { return Data.Under(packages, Id(id) + "\\manifest.json"); }
        string RecoveryQuarantineCampaignRoot
        {
            get { return Data.Under(Root, "recovery-quarantine\\campaign-manifests"); }
        }
        string RecoveryQuarantineCampaignFolder(string id)
        {
            return Data.Under(RecoveryQuarantineCampaignRoot, Id(id));
        }
        public sealed class QuarantineManifestRecord
        {
            public int schema {get;set;}
            public string id {get;set;}
            public string versionKey {get;set;}
            public string createdUtc {get;set;}
            public string restoredUtc {get;set;}
            public string manifestSha256 {get;set;}
            public string pendingJournal {get;set;}
            public bool restored {get;set;}
            public bool legacyAdopted {get;set;}
            public string recordIdentity {get;set;}
            public string backupName {get;set;}
            public BankRecordProof originalProof {get;set;}
            public BankRecordProof backupProof {get;set;}
            public BankRecordProof restoreProof {get;set;}
        }
        const long QuarantineManifestMaximum=64L*1024*1024;
        static QuarantineManifestRecord ReadQuarantineRecord(string path,out MoveJournalWriter.JournalProof proof)
        {
            var record=ReadBoundJson<QuarantineManifestRecord>(path,1024*1024,out proof);
            if(proof==null)return null;
            if(record==null||(record.schema!=1&&record.schema!=2)||
                String.IsNullOrWhiteSpace(record.id)||!RecoveryDigestValid(new OwnedFile{hash=record.manifestSha256})||
                record.manifestSha256==null)
                throw new InvalidDataException("Invalid recovery quarantine record.");
            if(record.schema==2&&!BankRecordProof.SameNode(record.recordIdentity,proof.identity))
                throw new IOException("Recovery quarantine record was replaced.");
            return record;
        }
        static bool ManifestRestored(string recordPath)
        {
            MoveJournalWriter.JournalProof proof;
            var record=ReadQuarantineRecord(recordPath,out proof);
            return record!=null&&record.restored;
        }
        static string QuarantineBackup(string folder,QuarantineManifestRecord record)
        {
            string name=record.backupName??"manifest.json";
            if(name!="manifest.json"&&!System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^manifest-[0-9a-f]{32}\.json$"))
                throw new InvalidDataException("Invalid recovery quarantine backup name.");
            return Data.Under(folder,name);
        }
        static MoveJournalWriter.JournalProof WriteQuarantineRecord(string path,QuarantineManifestRecord record,
            MoveJournalWriter.JournalProof previous)
        {
            return PublishProtectedStateWithIntent(path,identity=>{
                record.recordIdentity=identity;return IdentityBytes(record);
            },previous,null);
        }
        static void RequireQuarantineProof(MoveJournalWriter.JournalProof actual,BankRecordProof expected)
        {
            if(expected==null||!expected.Matches(actual,true))
                throw new IOException("Recovery quarantine manifest physical identity changed.");
        }
        static MoveJournalWriter.JournalProof CopyQuarantineManifest(string source,string destination,
            byte[] bytes,MoveJournalWriter.JournalProof sourceProof,Action<MoveJournalWriter.JournalProof> intent)
        {
            RequireOptionalStateProof(source,sourceProof);
            if(ImportBytesSha(bytes)!=sourceProof.sha)throw new IOException("Quarantine source content changed.");
            CcmSaveArchive.NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            return PublishProtectedStateWithIntent(destination,identity=>bytes,null,staged=>{
                RequireOptionalStateProof(source,sourceProof);
                intent(staged);
                RequireOptionalStateProof(source,sourceProof);
            },false,true);
        }
        void RestoreRecoveryQuarantinedCampaignManifests()
        {
            if (HasPendingVanillaOperation || !Directory.Exists(Data.IoPath(RecoveryQuarantineCampaignRoot))) return;
            foreach (string entry in Directory.GetDirectories(Data.IoPath(RecoveryQuarantineCampaignRoot)))
            {
                string folder = Data.DisplayPath(entry);
                string id = Path.GetFileName(folder);
                try
                {
                    Id(id);
                    string recordPath = Path.Combine(folder, "record.json");
                    MoveJournalWriter.JournalProof recordProof;
                    var record=ReadQuarantineRecord(recordPath,out recordProof);
                    if(record==null||record.restored)continue;
                    if(record.id!=id)throw new InvalidDataException("Quarantine campaign ID differs.");
                    string backup=QuarantineBackup(folder,record);
                    string original = ManifestPath(id);
                    MoveJournalWriter.JournalProof backupProof;
                    byte[] bytes=ReadProtectedStateBytes(backup,QuarantineManifestMaximum,out backupProof);
                    if(backupProof==null)
                    {
                        // A crash before the backup publication never removed
                        // the original. Only the exact approved source may
                        // settle such an incomplete quarantine.
                        if(record.schema!=2||record.originalProof==null)continue;
                        RequireQuarantineProof(OptionalStateProof(original),record.originalProof);
                        record.restored=true;record.restoredUtc=DateTime.UtcNow.ToString("o");
                        WriteQuarantineRecord(recordPath,record,recordProof);
                        continue;
                    }
                    if(backupProof.sha!=record.manifestSha256)
                        throw new IOException("Recovery quarantine backup checksum changed.");
                    var originalProof=OptionalStateProof(original);
                    if(record.schema==2)RequireQuarantineProof(backupProof,record.backupProof);
                    else
                    {
                        // Legacy evidence supports content, not historical
                        // physical identity. Adopt only for non-destructive
                        // recovery; never delete an original on this basis.
                        if(originalProof!=null&&originalProof.sha!=record.manifestSha256)
                            throw new IOException("Legacy quarantine conflicts with an existing manifest.");
                        record.schema=2;record.legacyAdopted=true;
                        record.backupProof=BankRecordProof.From(backupProof);
                        record.originalProof=BankRecordProof.From(originalProof);
                        recordProof=WriteQuarantineRecord(recordPath,record,recordProof);
                    }
                    if(originalProof!=null)
                    {
                        if(originalProof.sha!=record.manifestSha256||
                            !(record.originalProof!=null&&record.originalProof.Matches(originalProof,true))&&
                            !(record.restoreProof!=null&&record.restoreProof.Matches(originalProof,true)))
                            throw new IOException("Recovery quarantine conflicts with an independently present manifest.");
                    }
                    else
                        originalProof=CopyQuarantineManifest(backup,original,bytes,backupProof,staged=>{
                            record.restoreProof=BankRecordProof.From(staged);
                            recordProof=WriteQuarantineRecord(recordPath,record,recordProof);
                        });
                    RequireOptionalStateProof(backup,backupProof);
                    RequireOptionalStateProof(original,originalProof);
                    if(HasPendingVanillaOperation)throw new IOException("A CCM recovery operation is pending again.");
                    record.restored=true;record.restoredUtc=DateTime.UtcNow.ToString("o");
                    WriteQuarantineRecord(recordPath,record,recordProof);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine("Recovery-quarantined campaign manifest remains preserved for " + id + ": " + error.Message);
                }
            }
        }
        public string QuarantineCampaignManifestForPendingRecovery(string id, string versionKey)
        {
            Id(id); Id(versionKey);
            if (!HasPendingVanillaOperation)
                throw new InvalidOperationException("미완료 CCM 전환이 없으므로 임시 격리할 필요가 없습니다.");
            if (Directory.Exists(transaction))
                throw new InvalidOperationException("일반 모드·맵 전환 복구도 대기 중입니다. 두 복구 기록을 먼저 확인하세요.");
            string journalPath = Path.Combine(VanillaTransactionPath, "journal.json");
            MoveJournalWriter.JournalProof pendingProof;
            var journal = ReadBoundJson<VanillaCcmTransaction>(journalPath,128L*1024*1024,out pendingProof);
            if (journal == null || journal.committed || journal.game == null || journal.storage == null)
                throw new InvalidDataException("미완료 CCM 전환 기록이 격리 조건과 일치하지 않습니다.");
            string original = ManifestPath(id);
            string folder = RecoveryQuarantineCampaignFolder(id);
            string recordPath = Path.Combine(folder, "record.json");
            MoveJournalWriter.JournalProof originalProof,recordProof;
            byte[] bytes=ReadProtectedStateBytes(original,QuarantineManifestMaximum,out originalProof);
            var record=ReadQuarantineRecord(recordPath,out recordProof);
            if(record!=null&&record.id!=id)throw new InvalidDataException("Quarantine campaign ID differs.");
            if(record!=null&&!record.restored)
            {
                if(record.schema!=2||record.legacyAdopted||record.versionKey!=versionKey)
                    throw new IOException("Existing quarantine requires review; preserve legacy evidence.");
                if(originalProof!=null)RequireQuarantineProof(originalProof,record.originalProof);
            }
            else
            {
                if(originalProof==null||Installed(id)==null||FindVersion(id,versionKey)==null)
                    throw new InvalidOperationException("격리할 캠페인 또는 보관 버전을 찾을 수 없습니다.");
                RequireOptionalStateProof(original,originalProof);
                RequireOptionalStateProof(journalPath,pendingProof);
                CcmSaveArchive.NoLinks(folder);
                Directory.CreateDirectory(Data.IoPath(folder));
                string name="manifest.json";
                if(record!=null)
                {
                    // Keep prior generations and their exact receipt bytes.
                    MoveJournalWriter.JournalProof prior;
                    byte[] previous=ReadProtectedStateBytes(recordPath,1024*1024,out prior);
                    MoveJournalWriter.RequireProof(prior,recordProof);
                    name="manifest-"+Guid.NewGuid().ToString("N")+".json";
                    string history=Data.Under(folder,"record-"+Guid.NewGuid().ToString("N")+".json");
                    CopyQuarantineManifest(recordPath,history,previous,prior,staged=>{});
                }
                else if(Data.CheckedAttributes(Data.Under(folder,name)).HasValue)
                    throw new IOException("Unrecorded quarantine backup exists; preserve it.");
                record=new QuarantineManifestRecord{schema=2,id=id,versionKey=versionKey,
                    createdUtc=DateTime.UtcNow.ToString("o"),manifestSha256=originalProof.sha,
                    pendingJournal=journalPath,originalProof=BankRecordProof.From(originalProof),backupName=name};
                recordProof=WriteQuarantineRecord(recordPath,record,recordProof);
            }
            string backup=QuarantineBackup(folder,record);
            var backupProof=OptionalStateProof(backup);
            if(backupProof!=null)RequireQuarantineProof(backupProof,record.backupProof);
            else
            {
                if(originalProof==null)throw new IOException("Both quarantine manifest locations are absent.");
                backupProof=CopyQuarantineManifest(original,backup,bytes,originalProof,staged=>{
                    RequireOptionalStateProof(journalPath,pendingProof);
                    record.backupProof=BankRecordProof.From(staged);
                    recordProof=WriteQuarantineRecord(recordPath,record,recordProof);
                });
            }
            RequireOptionalStateProof(backup,backupProof);
            RequireOptionalStateProof(recordPath,recordProof);
            RequireOptionalStateProof(journalPath,pendingProof);
            if(originalProof!=null)Storage.DeleteExactInstallFile(original,originalProof.sha,originalProof.identity);
            return folder;
        }
        public Campaign Installed(string id)
        {
            EnsureImportPublicationSettled();
            if (!HasPendingVanillaOperation) RestoreRecoveryQuarantinedCampaignManifests();
            return ReadInstalled(id);
        }
        internal Campaign ReadInstalled(string id)
        {
            string path = ManifestPath(id);
            return File.Exists(Data.IoPath(path)) ? Data.Read<Campaign>(path) : null;
        }
        public List<Campaign> Versions(string id)
        {
            EnsureImportPublicationSettled();
            string directory = Data.Under(packages, Id(id) + "\\versions");
            return Directory.Exists(Data.IoPath(directory))
                ? Directory.GetDirectories(Data.IoPath(directory)).Select(p => Data.DisplayPath(Path.Combine(p, "manifest.json")))
                    .Where(p => File.Exists(Data.IoPath(p))).Select(p => Data.Read<Campaign>(p)).OrderBy(c => c.version).ToList()
                : new List<Campaign>();
        }
        // The UI frequently needs ONE pinned version, not every historical
        // manifest. Direct path lookup avoids parsing dozens of unrelated
        // versions while retaining the same immutable on-disk release.
        public Campaign FindVersion(string id, string versionKey)
        {
            EnsureImportPublicationSettled();
            if (String.IsNullOrWhiteSpace(versionKey)) return null;
            string path = Data.Under(packages,
                Id(id) + "\\versions\\" + Id(versionKey) + "\\manifest.json");
            if (!File.Exists(Data.IoPath(path))) return null;
            var version = Data.Read<Campaign>(path);
            if (version == null || version.id != id || version.versionKey != versionKey)
                throw new InvalidDataException("캠페인 버전 보관 기록과 파일 내용이 다릅니다.");
            return version;
        }
        public bool HasAnyVersion(string id)
        {
            EnsureImportPublicationSettled();
            string directory = Data.Under(packages, Id(id) + "\\versions");
            return Directory.Exists(Data.IoPath(directory)) &&
                Directory.GetDirectories(Data.IoPath(directory))
                    .Any(folder => File.Exists(Data.IoPath(Path.Combine(folder, "manifest.json"))));
        }
        private string StoredPath(Campaign campaign, string relative)
        {
            return Data.Under(packages, Id(campaign.id) + "\\versions\\" + Id(campaign.versionKey) + "\\" + relative);
        }
        public string VersionFolder(Campaign campaign)
        {
            if (campaign == null || FindVersion(campaign.id, campaign.versionKey) == null)
                throw new InvalidDataException("보관된 캠페인 버전을 찾을 수 없습니다.");
            return Data.Under(packages, Id(campaign.id) + "\\versions\\" + Id(campaign.versionKey));
        }
        public List<Campaign> All()
        {
            EnsureImportPublicationSettled();
            if (!HasPendingVanillaOperation) RestoreRecoveryQuarantinedCampaignManifests();
            return ReadCampaigns();
        }
        // Only the read-only shelf may skip a broken manifest. Ownership,
        // removal, linking and conflict checks still require the complete set.
        internal string ShelfWarning {get;private set;}
        internal List<Campaign> ShelfCampaigns()
        {
            EnsureImportPublicationSettled();
            if(!HasPendingVanillaOperation)RestoreRecoveryQuarantinedCampaignManifests();
            return ReadPackageList(true);
        }
        internal List<Campaign> ReadCampaigns(){return ReadPackageList(false);}
        List<Campaign> ReadPackageList(bool shelf)
        {
            var result=new List<Campaign>();
            string first=null;int rejected=0;
            foreach(string folder in Directory.EnumerateDirectories(Data.IoPath(packages))){
                string file=Data.DisplayPath(Path.Combine(folder,"manifest.json"));
                if(!File.Exists(Data.IoPath(file)))continue;
                try{
                    var c=Data.Read<Campaign>(file);
                    if(c==null||String.IsNullOrWhiteSpace(c.name)||!String.Equals(Id(c.id),Path.GetFileName(folder),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("캠페인 등록 정보가 일치하지 않습니다: "+file);
                    result.Add(c);
                }catch(Exception ex){
                    if(!shelf||!(ex is IOException||ex is InvalidDataException||ex is ArgumentException||
                        ex is InvalidOperationException||ex is FormatException||ex is OverflowException||
                        ex is UnauthorizedAccessException))throw;
                    if(first==null)first=file;
                    rejected++;
                }
            }
            if(shelf)ShelfWarning=rejected==0?null:"읽을 수 없는 캠페인 "+rejected+"개를 목록에서 제외했습니다. 원본은 그대로 보존했습니다.\n"+first;
            return result;
        }
        public State Current() { return File.Exists(statePath) ? Data.Read<State>(statePath) : new State(); }

        // A missing active metadata.txt normally has no interrupted transaction
        // journal. The original "실패한 전환 복구" therefore has nothing to
        // replay, while activation/removal continues rejecting the missing file.
        // Inspect both cases without changing a single game or library file.
        public ActiveRepairInspection InspectActiveRepair()
        {return InspectActiveRepair(null);}
        ActiveRepairInspection InspectActiveRepair(Func<string,string> verifiedHash)
        {
            var state = Current();
            var result = new ActiveRepairInspection { campaign = state.active, gameRoot = state.gameRoot };
            if (Directory.Exists(transaction))
            {
                result.blockedReason = File.Exists(Path.Combine(transaction, "journal.json"))
                    ? "미완료 전환이 있습니다. 먼저 '실패한 전환 복구'를 실행하세요."
                    : "작업 폴더에 복구 기록이 없습니다. 임의 삭제하지 말고 보관소를 확인해 주세요.";
                return result;
            }
            if (String.IsNullOrWhiteSpace(state.active))
            {
                result.blockedReason = "현재 적용 중인 CCM 캠페인이 없습니다.";
                return result;
            }
            if (String.IsNullOrWhiteSpace(state.gameRoot) ||
                !File.Exists(Path.Combine(state.gameRoot, "StarCraft II.exe")))
            {
                result.blockedReason = "기록된 게임 위치를 찾을 수 없습니다. 게임 경로를 먼저 확인하세요.";
                return result;
            }
            var item = FindVersion(state.active,state.versionKey);
            if (item == null || state.files == null || state.managed == null ||
                state.originals == null || state.managed.Count == 0)
            {
                result.blockedReason = item==null ? "이전에 적용한 버전을 보관소에서 찾을 수 없습니다." :
                    "이전에 적용한 맵·모드 기록이 불완전합니다.";
                return result;
            }
            var manifestFiles = DeploymentFiles(item.files ?? new List<OwnedFile>());
            var manifestIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in manifestFiles)
            {
                Target(state.gameRoot, f.path);
                if (manifestIndex.ContainsKey(f.path))
                {
                    result.blockedReason = "보관 파일 목록에 중복 경로가 있습니다.";
                    return result;
                }
                manifestIndex.Add(f.path, f.hash);
            }
            if (state.files.Count != manifestFiles.Count ||
                state.files.Any(f => f == null || !manifestIndex.ContainsKey(f.path) ||
                    !String.Equals(manifestIndex[f.path], f.hash, StringComparison.OrdinalIgnoreCase)))
            {
                result.blockedReason = "적용 기록과 보관된 캠페인 버전이 일치하지 않습니다.";
                return result;
            }
            var containers = new HashSet<string>(state.files.Select(f => Container(f.path)), StringComparer.OrdinalIgnoreCase);
            if (containers.Count != state.managed.Count ||
                state.managed.Select(f => f == null ? null : f.path)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.managed.Count ||
                state.managed.Any(f => f == null || !containers.Contains(f.path) || f.hash == null))
            {
                result.blockedReason = "관리 중인 맵·모드 경로 기록이 불완전합니다.";
                return result;
            }
            foreach (var entry in state.managed)
            {
                var path = Target(state.gameRoot, entry.path);
                var actual = Node(path, entry.path,null,verifiedHash);
                if (!String.Equals(actual.hash, entry.hash, StringComparison.OrdinalIgnoreCase) ||
                    actual.directory != entry.directory)
                {
                    if (actual.hash == null) result.missing.Add(entry.path);
                    else result.changed.Add(entry.path);
                }
            }
            foreach(var original in state.originals)
            {
                if(original==null||String.IsNullOrWhiteSpace(original.path))
                {
                    result.blockedReason="이전 원본의 위치 기록이 없습니다.";
                    return result;
                }
                if(original.hash==null)continue;
                try { VerifyNode(OriginalPath(original),original,null,verifiedHash); }
                catch(IOException){result.blockedReason="이전 원본을 읽을 수 없습니다: "+OriginalPath(original);return result;}
                catch(InvalidOperationException){result.blockedReason="이전 원본이 없거나 변경되었습니다: "+OriginalPath(original);return result;}
            }
            result.canRepair = result.IssueCount > 0;
            return result;
        }
        // Managed deployment readiness must be proven against actual physical
        // Maps/Mods and custody bytes, not only active.json's id/version.
        // This is read-only and used again immediately before SSO/menu input.
        internal bool ManagedCcmPhysicallyReady(Campaign selected,string gameRoot)
        {
            try
            {
                if(selected==null||String.IsNullOrWhiteSpace(gameRoot)||
                    IsVanillaCcmActive||HasPendingVanillaOperation||
                    HasUnreviewedApplyIntent||BankPlacement.HasPending(Root)||
                    BankPlaySafety.HasUnresolvedMove(Root))return false;
                State active=Current();
                if(active.active!=selected.id||active.versionKey!=selected.versionKey||
                    !String.Equals(active.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)||
                    (active.applyMode!=CampaignApplyMode.Conflict&&
                     active.applyMode!=CampaignApplyMode.ConflictBank))return false;
                var inspection=InspectActiveRepair();
                if(!String.IsNullOrWhiteSpace(inspection.blockedReason)||
                    inspection.IssueCount!=0)return false;
                foreach(var original in active.originals)
                    VerifyNode(OriginalPath(original),original);
                // InspectActiveRepair has already verified each managed
                // top-level deployment node against its immutable manifest
                // hash. For directory-backed SC2Map/SC2Mod containers that
                // digest recursively covers every contained file. Rehashing
                // every DeploymentFiles member here traverses the same large
                // trees repeatedly (once per nested member), turning a single
                // launch readiness check into tens of gigabytes of redundant
                // reads. Keep the root-level manifest verification and the
                // original-custody checks; do not rescan every nested member.
                return true;
            }
            catch(Exception){return false;}
        }

        // Launch readiness is narrower than a destructive-operation custody
        // audit. InspectActiveRepair hashes every managed top-level deployment
        // node against its pinned manifest; for directory-backed SC2Map/SC2Mod
        // containers this recursively covers all runtime members. A launch
        // must not hash the same 718 nested members again, nor reread every
        // original backup payload merely to open the authenticated game menu.
        // Original backup custody is required for apply/remove/recovery, not
        // for starting an already deployed campaign. Full original-byte
        // verification remains in ManagedCcmPhysicallyReady for those workflows.
        internal bool ManagedCcmLaunchPhysicallyReady(Campaign selected,string gameRoot)
        {
            try
            {
                if(selected==null||String.IsNullOrWhiteSpace(gameRoot)||
                    IsVanillaCcmActive||HasPendingVanillaOperation||
                    HasUnreviewedApplyIntent)return false;
                State active=Current();
                if(active.active!=selected.id||active.versionKey!=selected.versionKey||
                    !String.Equals(active.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)||
                    (active.applyMode!=CampaignApplyMode.Conflict&&
                     active.applyMode!=CampaignApplyMode.ConflictBank))return false;
                var scope=immediateLaunchVerification;
                Func<string,string> verifiedHash=scope!=null&&scope.Hashes!=null&&scope.Matches(selected,gameRoot)?
                    new Func<string,string>(scope.Hashes.ReadFinalHash):null;
                var inspection=InspectActiveRepair(verifiedHash);
                if(!String.IsNullOrWhiteSpace(inspection.blockedReason)||
                    inspection.IssueCount!=0)return false;
                return true;
            }
            catch(Exception){return false;}
        }

        // Finds exact bytes inside the immutable imported ZIP payload. In the
        // move-based installer the separate "deploy" file is intentionally
        // absent while active, so it must never be used as recovery evidence.
        static string ArchivedActiveFile(string payload, OwnedFile expected, string[] candidates,
            Dictionary<string, string> hashCache)
        {
            string name = Path.GetFileName(expected.path);
            foreach (var file in candidates)
            {
                if (!String.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase) ||
                    new FileInfo(Data.IoPath(file)).Length > 16L * 1024 * 1024 * 1024) continue;
                string hash;
                if (!hashCache.TryGetValue(file, out hash))
                {
                    hash = Data.Hash(file);
                    hashCache[file] = hash;
                }
                if (String.Equals(hash, expected.hash, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
            throw new InvalidDataException("보관된 원본 ZIP 자료에서 일치하는 복구 파일을 찾지 못했습니다: " + expected.path);
        }

        // Repairs only an active, independently hash-pinned CCM deployment.
        // Unexpected user edits/extra files are MOVED to a retained local backup
        // with a journal, never overwritten or silently discarded. Failed
        // moves roll back to the exact pre-repair (possibly broken) state.
        public string RepairActiveFiles(
            )
        {return RepairActiveFilesCore(false
            );}
        string RepairActiveFilesCore(bool reviewingInterrupted
            )
        {
            // Self-repair also replaces live Mods/Maps. It must share the
            // same cross-EXE game and library lock as ordinary deployment,
            // and must never race an active SC2 session. Keep inspection,
            // immutable-source verification and repair journal publication
            // within one continuous non-blocking ownership scope.
            State initial=Current();
            using(var gate=CcmTransitionGate.Enter(Root,initial.gameRoot,reviewingInterrupted,!reviewingInterrupted))
            {
            if(reviewingInterrupted&&(!HasUnreviewedApplyIntent||HasPendingVanillaOperation||
                HasPendingDedicatedCcmHandoff||BankPlacement.HasPending(Root)||BankPlaySafety.HasUnresolvedMove(Root)))
                throw new IOException("복구 승인 또는 Bank/Save 보호 조건을 확인하지 못했습니다.");
            State protectedState=Current();
            if(!String.Equals(initial.gameRoot,protectedState.gameRoot,
                StringComparison.OrdinalIgnoreCase)||initial.active!=protectedState.active||
                initial.versionKey!=protectedState.versionKey)
                throw new IOException("자가 복구 잠금 획득 전 적용 캠페인·버전·게임 경로가 변경됐습니다. 파일을 변경하지 않았습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            using(var hashesForRepair=new CcmVerifiedMoveHashes())
            {
            System.Threading.CancellationToken stop=currentRecoveryStop;
            Func<string,string> read=file=>hashesForRepair.ReadRecoveryFile(file,stop);
            var result = InspectActiveRepair(read);
            if (!result.canRepair)
                throw new InvalidOperationException(result.blockedReason ??
                    "복구할 변경·누락 파일이 없거나 적용 정보가 올바르지 않습니다.");
            MoveJournalWriter.JournalProof beforeProof;byte[] beforeBytes;
            var state=CaptureActiveState(out beforeProof,out beforeBytes);
            if(!Data.SameState(state,protectedState))throw new IOException("Active state changed during repair inspection.");
            if (Directory.Exists(transaction))
                throw new InvalidOperationException("복구 대기 중인 전환이 있어 자가 복구를 중단합니다.");
            var active = Versions(state.active).Single(v => v.versionKey == state.versionKey);
            foreach (var original in state.originals)
                VerifyNode(OriginalPath(original), original);
            string payload = StoredPath(active, "payload");
            if (!Directory.Exists(Data.IoPath(payload)))
                throw new InvalidDataException("원본 ZIP의 보관 자료가 없어 안전하게 복원할 수 없습니다.");
            var affected = new HashSet<string>(result.missing.Concat(result.changed), StringComparer.OrdinalIgnoreCase);
            var replacements = state.managed.Where(n => affected.Contains(n.path)).ToList();
            var byContainer=state.files.ToLookup(f=>Container(f.path),StringComparer.OrdinalIgnoreCase);
            var byDigest=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            ILookup<string,string> legacy=null;
            string inventory=StoredPath(active,"payload-manifest.json");
            if(!String.IsNullOrEmpty(active.payloadManifestHash)&&File.Exists(Data.IoPath(inventory)))
            {
                MoveJournalWriter.JournalProof proof;
                var records=ReadBoundJson<List<PayloadFileDigest>>(inventory,128L*1024*1024,out proof);
                if(records==null||proof==null||!String.Equals(proof.sha,active.payloadManifestHash,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("보관 원본 목록이 변경되어 복구를 중단했습니다.");
                foreach(var f in records)
                {
                    if(f==null||String.IsNullOrEmpty(f.path)||!ImportSha(f.sha256))
                        throw new InvalidDataException("복구 원본 목록 오류");
                    string key=f.sha256+"|"+Path.GetFileName(f.path);
                    if(!byDigest.ContainsKey(key))byDigest.Add(key,f.path);
                }
            }
            else
            {
                CheckRemovalTree(payload);
                legacy=Data.FilesRecursively(payload,"*").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase)
                    .ToLookup(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase);
            }
            var before = replacements.ToDictionary(n => n.path,
                n => Node(Target(state.gameRoot, n.path), n.path,null,read), StringComparer.OrdinalIgnoreCase);
            foreach(var node in replacements)
                Storage.RequireTargetMutationAccess(Target(state.gameRoot,node.path),!node.directory,node.directory,true);
            string token = Guid.NewGuid().ToString("N");
            string prepare = Data.Under(Root, "self-repair-prep-" + token);
            string saved = Data.Under(Root, "self-repair-backup-" + token);
            if (Directory.Exists(prepare) || Directory.Exists(saved))
                throw new IOException("복구 임시 폴더가 이미 존재해 덮어쓰지 않았습니다.");
            using(var preparationScope=new Storage.InstallWorkScope(prepare))
            {
            bool journalPublished = false;
            try
            {
                foreach (var node in replacements)
                {
                    var contained=byContainer[node.path].ToList();
                    if (contained.Count == 0)
                        throw new InvalidDataException("복구할 파일의 원본 목록이 없습니다: " + node.path);
                    foreach (var owned in contained)
                    {
                        string archived,relative;
                        string filename=Path.GetFileName(owned.path);
                        if(legacy!=null)archived=ArchivedActiveFile(payload,owned,legacy[filename].ToArray(),hashes);
                        else if(byDigest.TryGetValue(owned.hash+"|"+filename,out relative))
                            archived=Data.Under(payload,relative.Replace('/','\\'));
                        else throw new InvalidDataException("보관 원본 목록에서 복구 파일을 찾을 수 없습니다: "+owned.path);
                        string destination = Data.Under(prepare, "replacement\\" + owned.path);
                        if (File.Exists(Data.IoPath(destination)) || Directory.Exists(Data.IoPath(destination)))
                            throw new InvalidDataException("복구 파일 경로 중복: " + owned.path);
                        CopyOwnedPreparationFile(preparationScope,archived,destination,owned.hash);
                    }
                    VerifyNode(Data.Under(prepare, "replacement\\" + node.path), node);
                    CheckLocks(Target(state.gameRoot, node.path));
                }
                var journal = new Journal { gameRoot = state.gameRoot, before = state,
                    moves = new List<DeploymentMove>(), paths = replacements.Select(n => n.path).ToList() };
                AttachActiveBefore(journal,beforeProof,beforeBytes);
                RequireActiveBefore(journal);
                WriteActiveBeforeBackup(preparationScope,journal);
                WriteOwnedImportBytes(preparationScope,Path.Combine(prepare,"journal.json"),IdentityBytes(journal));
                PublishOwnedPreparation(preparationScope,transaction);
                journalPublished = true;
                try
                {
                    string rootIdentity=Storage.InstallDirectoryIdentity(transaction);
                    var writer=new MoveJournalWriter(Data.Under(transaction,"journal.json"),journal);
                    writer.AdoptPrepared(journal);
                    foreach (var node in replacements)
                    {
                        string gamePath = Target(state.gameRoot, node.path);
                        var actual = Node(gamePath, node.path,null,read);
                        var pinned = before[node.path];
                        if (actual.directory != pinned.directory ||
                            !String.Equals(actual.hash, pinned.hash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("점검 이후 게임 파일이 다시 변경됐습니다. 보존 후 중단합니다: " + node.path);
                        MoveRecorded(journal, gamePath, Data.Under(transaction, "before\\" + node.path),writer,null,null,pinned);
                        MoveRecorded(journal, Data.Under(transaction, "replacement\\" + node.path), gamePath,writer,null,null,node);
                        VerifyNode(gamePath,node,null,read);
                    }
                    foreach (var node in state.managed)
                        VerifyNode(Target(state.gameRoot,node.path),node,null,read);
                    RequireActiveBefore(journal);
                    writer.Commit();
                    journal.committed = true;
                    ArchiveMoveTransaction(Path.GetFileName(saved),rootIdentity,writer.VerifiedCurrentSha(),journal.activeBeforeSha256);
                    gate.MarkVerifiedCommit();
                    return saved;
                }
                catch
                {
                    // Existing move journal restores both changed user files
                    // and any previously missing nodes without losing data.
                    Recover();
                    throw;
                }
            }
            catch
            {
                if (!journalPublished) CleanupOwnedPreparation(preparationScope);
                throw;
            }
            }
            }
        }
        }
        List<RegisteredZip> SourceZips()
        {
            string path = Path.Combine(Root, "source-zips.json");
            return File.Exists(path) ? Data.Read<List<RegisteredZip>>(path) : new List<RegisteredZip>();
        }
        List<RegisteredZip> SourceZipsBound(out MoveJournalWriter.JournalProof proof)
        {
            return ReadBoundJson<List<RegisteredZip>>(Path.Combine(Root,"source-zips.json"),32L*1024*1024,out proof)
                ??new List<RegisteredZip>();
        }
        internal void RememberZip(Campaign item, string zip)
        {
            zip = Path.GetFullPath(zip);
            if (!String.Equals(Path.GetExtension(zip), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("등록 ZIP의 내용이 보관 버전과 다릅니다.");
            using(var source=new FileStream(Data.IoPath(zip),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(Data.HashOpen(source,System.Threading.CancellationToken.None)!=item.versionKey)
                    throw new InvalidDataException("등록 ZIP의 내용이 보관 버전과 다릅니다.");
                RecordVerifiedZip(item,zip,source.Length);
            }
        }
        internal void RememberPinnedZip(Campaign item,string zip,Data.PinnedImportZip approved)
        {
            string sha;
            var input=approved.OpenVerified(zip,out sha);
            if(sha!=item.versionKey)throw new InvalidDataException("등록 ZIP의 내용이 보관 버전과 다릅니다.");
            RecordVerifiedZip(item,zip,input.Length);
        }
        // Only Import may reuse its verified digest: the same source handle
        // remains open without write/delete sharing until registration ends.
        void RecordVerifiedZip(Campaign item, string zip,long bytes)
        {
            using(var gate=CcmTransitionGate.Enter(Root))
            {
                RecordVerifiedZipCore(item,zip,bytes);
                gate.MarkVerifiedCommit();
            }
        }
        void RecordVerifiedZipCore(Campaign item, string zip,long bytes)
        {
            zip = Path.GetFullPath(zip);
            if (!String.Equals(Path.GetExtension(zip), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("등록 ZIP의 확장자가 올바르지 않습니다.");
            MoveJournalWriter.JournalProof proof;
            var sources=SourceZipsBound(out proof);
            var matching=sources.Where(s => s.campaignId == item.id && s.hash == item.versionKey &&
                String.Equals(s.path, zip, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.Count==0)
            {
                sources.Add(new RegisteredZip { campaignId = item.id, hash = item.versionKey, path = zip, bytes=bytes });
                WriteBoundJson(Path.Combine(Root,"source-zips.json"),sources,proof);
            }
            else if(matching.Any(s=>s.bytes!=bytes))
            {
                foreach(var source in matching)source.bytes=bytes;
                WriteBoundJson(Path.Combine(Root,"source-zips.json"),sources,proof);
            }
        }
        internal void ForgetZip(string campaignId, string zip, string expectedHash)
        {
            using(var gate=CcmTransitionGate.Enter(Root))
            {
            string full = Path.GetFullPath(zip);
            MoveJournalWriter.JournalProof proof;
            var sources=SourceZipsBound(out proof);
            var match = sources.Where(s => s.campaignId == campaignId &&
                String.Equals(s.path, full, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(s.hash, expectedHash, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0) return;
            if (File.Exists(full) && !String.Equals(Data.Hash(full), expectedHash,
                StringComparison.OrdinalIgnoreCase))
                throw new IOException("등록 ZIP이 변경되어 소유권 기록을 해제하지 않았습니다.");
            sources.RemoveAll(s => s.campaignId == campaignId &&
                String.Equals(s.path, full, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(s.hash, expectedHash, StringComparison.OrdinalIgnoreCase));
            WriteBoundJson(Path.Combine(Root,"source-zips.json"),sources,proof);
            gate.MarkVerifiedCommit();
            }
        }
        static void CheckZipPath(string path)
        {
            path = Path.GetFullPath(path);
            if (!String.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ZIP 파일만 정리할 수 있습니다.");
            CcmSaveArchive.NoLinks(path);
            var attrs=Data.CheckedAttributes(path);
            if(!attrs.HasValue||(attrs.Value&FileAttributes.Directory)!=0)
                throw new IOException("삭제할 ZIP 파일이 없거나 폴더입니다.");
        }
        static IEnumerable<string> RemovalZipFiles(string root, System.Threading.CancellationToken cancellation, Action<WorkProgress> progress,string excludedPackages)
        {
            var pending = new Stack<string>();
            pending.Push(Path.GetFullPath(root));
            while (pending.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                if(String.Equals(directory,excludedPackages,StringComparison.OrdinalIgnoreCase)||
                    directory.StartsWith(excludedPackages+"\\",StringComparison.OrdinalIgnoreCase))continue;
                string[] entries;
                try
                {
                    CcmSaveArchive.NoLinks(directory);
                    entries=Data.Entries(directory);
                }
                catch(Exception error)
                {
                    if(!(error is IOException||error is UnauthorizedAccessException||error is InvalidDataException))throw;
                    if(progress!=null)progress(new WorkProgress("확인할 수 없는 다운로드 폴더 보존 · "+directory));
                    continue;
                }
                if (progress != null) progress(new WorkProgress("ZIP 후보 찾는 중 · " + directory));
                foreach (string entry in entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string safe;
                    FileAttributes? attrs;
                    try
                    {
                        safe=Data.Under(directory,Path.GetFileName(entry));
                        attrs=Data.CheckedAttributes(safe);
                    }
                    catch(Exception error)
                    {
                        if(!(error is IOException||error is UnauthorizedAccessException||error is InvalidDataException))throw;
                        continue; // preserve unrelated linked/inaccessible candidates
                    }
                    if(!attrs.HasValue)continue;
                    if ((attrs.Value&FileAttributes.Directory)!=0) pending.Push(safe);
                    else if (String.Equals(Path.GetExtension(safe), ".zip", StringComparison.OrdinalIgnoreCase)) yield return safe;
                }
            }
        }
        public List<RegisteredZip> RemovalZips(string id, IEnumerable<string> downloadRoots = null,
            Action<WorkProgress> progress = null, System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken))
        {
            Id(id);
            cancellation.ThrowIfCancellationRequested();
            var versions = Versions(id);
            var sources = SourceZips();
            var hashes = new HashSet<string>(versions.Select(c => c.versionKey)
                .Concat(sources.Where(s => s.campaignId == id).Select(s => s.hash)));
            var shared = new HashSet<string>(All().Where(c => c.id != id).SelectMany(c => Versions(c.id)).Select(c => c.versionKey)
                .Concat(sources.Where(s => s.campaignId != id).Select(s => s.hash)));
            hashes.ExceptWith(shared);
            hashes.ExceptWith(sources.Where(s=>s.protectedInput).Select(s=>s.hash));
            if (hashes.Count == 0) return new List<RegisteredZip>();
            var paths = sources.Where(s => s.campaignId == id).Select(s => s.path).ToList();
            foreach (string root in downloadRoots ?? Enumerable.Empty<string>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Directory.Exists(Data.IoPath(root))) continue;
                paths.AddRange(RemovalZipFiles(root, cancellation, progress,packages.TrimEnd('\\')));
            }
            paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var result = new List<RegisteredZip>();
            var verifiedSizes = new Dictionary<string, long>();
            // A digest identifies exactly one byte sequence (and length).
            // Conflicting/missing legacy hints leave the full scan enabled.
            foreach(var group in sources.Where(s=>hashes.Contains(s.hash)&&s.bytes.HasValue&&s.bytes.Value>0)
                .GroupBy(s=>s.hash))
            {
                var lengths=group.Select(s=>s.bytes.Value).Distinct().ToArray();
                if(lengths.Length==1)verifiedSizes[group.Key]=lengths[0];
            }
            var possibleSizes=new HashSet<long>(verifiedSizes.Values);
            bool allSizesKnown=hashes.All(verifiedSizes.ContainsKey);
            var registeredPaths=new HashSet<string>(sources.Where(s=>s.campaignId==id).Select(s=>s.path),
                StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < paths.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                string path = paths[index];
                string stage = "ZIP 확인 중 (" + (index + 1) + "/" + paths.Count + ") · " + Path.GetFileName(path);
                if (progress != null) progress(new WorkProgress(stage, index, paths.Count));
                try
                {
                if (!File.Exists(Data.IoPath(path))) continue;
                CheckZipPath(path);
                // Always verify registered paths. For discovered paths use
                // length only as a negative filter, never as ownership proof.
                if (allSizesKnown&&!registeredPaths.Contains(path)&&
                    !possibleSizes.Contains(new FileInfo(Data.IoPath(path)).Length)) continue;
                long verifiedLength;
                string identity,hash,changeStamp;
                using(var parents=new VerifiedRecycle.ParentPins(path))
                using(var file=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
                {
                    identity=BulkCleanup.FileIdentity(file);
                    verifiedLength=file.Length;
                    hash=Data.HashOpen(file,cancellation,(completed,total)=>{
                        if(progress!=null)progress(new WorkProgress(stage,completed,total,true));
                    });
                    parents.Verify();
                    if(hashes.Contains(hash)&&LocalDeltaImport.IsProtectedInput(file))continue;
                    changeStamp=VerifiedRecycle.SupportsContentStamp(path)?VerifiedRecycle.ContentStamp(file):null;
                }
                if (hashes.Contains(hash))
                {
                    verifiedSizes[hash] = verifiedLength;
                    possibleSizes=new HashSet<long>(verifiedSizes.Values);
                    allSizesKnown=hashes.All(verifiedSizes.ContainsKey);
                    result.Add(new RegisteredZip { campaignId = id, path = Path.GetFullPath(path), hash = hash, bytes=verifiedLength,removalIdentity=identity,removalChangeStamp=changeStamp });
                }
                }
                catch(Exception error)
                {
                    // A locked, linked or unreadable candidate is NOT
                    // approved for deletion, but must not prevent discovery
                    // of other exact ZIPs or removal of the campaign itself.
                    if(!(error is IOException||error is UnauthorizedAccessException||error is InvalidDataException))throw;
                    if(progress!=null)progress(new WorkProgress("확인 불가 ZIP 보존 · "+Path.GetFileName(path),index+1,paths.Count));
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (progress != null) progress(new WorkProgress("삭제할 ZIP 확인 완료", paths.Count, paths.Count));
            return result;
        }
        public void Remove(string id, string versionKey, RemovalKind kind, bool cleanupConfirmed = false,
            IEnumerable<RegisteredZip> zipTargets = null, Action<WorkProgress> progress=null)
        {
            using(TransitionIoProgress.Enter(progress??TransitionIoProgress.CurrentReporter))
            {
            TransitionIoProgress.Mark("캠페인 삭제 대상 및 전환 기록 확인");
            // Removing a live CCM can restore/remove shared Maps and Mods.
            // Hold the same storage/game lock that protects Apply, Restore and
            // Repair for the whole removal and metadata publication path.
            var beforeLock=Current();
            using(var gate=CcmTransitionGate.Enter(Root,beforeLock.gameRoot,false,true))
            {
            var afterLock=Current();
            if(beforeLock.active!=afterLock.active||
                beforeLock.versionKey!=afterLock.versionKey||
                !String.Equals(beforeLock.gameRoot,afterLock.gameRoot,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("삭제 직전 게임/캠페인 상태가 다른 격납고에 의해 변경됐습니다. 삭제하지 않았습니다.");
            Id(id); Id(versionKey);
            RequireVanillaIdle();
            if (Directory.Exists(transaction)) throw new InvalidOperationException("복구 대기 중에는 캠페인을 제거할 수 없습니다.");
            var versions = Versions(id);
            var selected = versions.SingleOrDefault(c => c.versionKey == versionKey);
            if(!HasPendingVanillaOperation)RestoreRecoveryQuarantinedCampaignManifests();
            MoveJournalWriter.JournalProof installedProof;
            var installed=ReadBoundJson<Campaign>(ManifestPath(id),64L*1024*1024,out installedProof);
            if (selected == null || installed == null) throw new InvalidOperationException("제거할 보관 버전을 찾을 수 없습니다.");
            var state = Current();
            if (kind == RemovalKind.PreviousVersions)
            {
                var branches=IsVanillaCcmActive?VanillaActive().branches:new List<VanillaCcmBranch>();
                var previous = versions.Where(c => c.versionKey != versionKey &&
                    c.versionKey != installed.versionKey && !(state.active == id && c.versionKey == state.versionKey) &&
                    !branches.Any(b=>b.campaign==c.id&&b.versionKey==c.versionKey)).ToList();
                var proofs=new List<Tuple<string,string>>();
                foreach (var item in previous)
                {
                    string folder = Data.Under(packages, id + "\\versions\\" + Id(item.versionKey));
                    if(FindVersion(id,item.versionKey)==null)throw new IOException("보관 버전 기록이 없습니다.");
                    proofs.Add(Tuple.Create(folder,Storage.InstallDirectoryIdentity(folder)));
                }
                if(proofs.Count!=0)
                {
                    var receipt=BulkCleanupJournal.Begin(BulkCleanupJournal.StorageFolder(Root),new {
                        kind="campaign-previous-versions",campaignId=id,versions=previous.Select(v=>v.versionKey).ToArray()});
                    foreach(var proof in proofs)
                    {
                        RequireOptionalStateProof(ManifestPath(id),installedProof);
                        RecycleApprovedDirectory(proof.Item1,proof.Item2,receipt);
                    }
                    receipt.Record("complete");
                }
                gate.MarkVerifiedCommit();
                return;
            }
            if (kind != RemovalKind.AllInformation && kind != RemovalKind.CampaignOnly) throw new ArgumentException("제거 범위를 선택해 주세요.");
            if (kind == RemovalKind.AllInformation && !cleanupConfirmed)
                throw new InvalidOperationException("삭제할 파일 목록을 먼저 확인해 주세요.");
            var zips = kind == RemovalKind.AllInformation ? (zipTargets ?? RemovalZips(id)).ToList() : new List<RegisteredZip>();
            // Campaign-only removal never removes original ZIPs. Avoid
            // enumerating all unrelated version manifests for that path.
            MoveJournalWriter.JournalProof sourcesProof=null,linksProof=null;
            var sources=kind==RemovalKind.AllInformation?SourceZipsBound(out sourcesProof):null;
            var links=kind==RemovalKind.AllInformation?SiteLinksBound(out linksProof):null;
            if(zips.Count>0)
            {
            var knownHashes = new HashSet<string>(versions.Select(c => c.versionKey)
                .Concat(sources.Where(s => s.campaignId == id).Select(s => s.hash)));
            var otherHashes = new HashSet<string>(All().Where(c => c.id != id).SelectMany(c => Versions(c.id)).Select(c => c.versionKey)
                .Concat(sources.Where(s => s.campaignId != id).Select(s => s.hash)));
            foreach (var zip in zips)
            {
                TransitionIoProgress.Mark("삭제할 ZIP 소유권·무결성 확인",detail:Path.GetFileName(zip.path));
                if (zip.campaignId != id || !knownHashes.Contains(zip.hash) || otherHashes.Contains(zip.hash)||
                    sources.Any(s=>s.protectedInput&&String.Equals(s.hash,zip.hash,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("다른 캠페인의 ZIP은 삭제하지 않습니다.");
                CheckZipPath(zip.path);
                if(!zip.bytes.HasValue||String.IsNullOrWhiteSpace(zip.removalIdentity))
                    throw new IOException("ZIP의 실제 승인 식별 정보가 없습니다. 목록을 다시 확인하세요.");
                VerifiedRecycle.RequireAvailable(zip.path);
                using(var parents=new VerifiedRecycle.ParentPins(zip.path))
                using(var pin=BulkCleanup.OpenZipForRename(zip.path))
                {
                    VerifiedRecycle.VerifyApprovedFile(pin,zip.bytes.Value,zip.hash,zip.removalIdentity,zip.removalChangeStamp);
                    // If the preview's change stamp is no longer current,
                    // the exact SHA was just checked again. Retain the
                    // protected-original test on the current opened ZIP.
                    LocalDeltaImport.RequireDisposableArchive(pin);
                    zip.removalChangeStamp=VerifiedRecycle.SupportsContentStamp(zip.path)?VerifiedRecycle.ContentStamp(pin):null;
                    parents.Verify();
                }
            }
            }
            var remaining = versions.Where(c => c.versionKey != versionKey).ToList();
            bool removePackage = kind == RemovalKind.AllInformation || remaining.Count == 0;
            string target = Data.Under(packages, Id(id) + (removePackage ? "" : "\\versions\\" + Id(versionKey)));
            // The full physical tree is captured below. An extra recursive
            // attribute walk here did not establish any additional proof.
            string targetIdentity=Storage.InstallDirectoryIdentity(target);
            var targets=removePackage?versions:new List<Campaign>{selected};
            var manifestProofs=targets.ToDictionary(v=>v.versionKey,
                v=>MoveJournalWriter.ReadProof(Data.Under(VersionFolder(v),"manifest.json")),StringComparer.Ordinal);
            RequireOptionalStateProof(ManifestPath(id),installedProof);
            if (kind == RemovalKind.AllInformation || (state.active == id && state.versionKey == versionKey) ||
                IsVanillaCcmApplied(selected))
            {
                TransitionIoProgress.Mark("적용 상태 및 공용 파일 복구 확인");
                if (IsVanillaCcmActive)
                    RemoveVanillaCampaign(id, versionKey, kind == RemovalKind.AllInformation);
                else Unapply(id);
                CleanCreatedDirectories(kind == RemovalKind.AllInformation ? versions : new List<Campaign> { selected });
            }
            RequireOptionalStateProof(ManifestPath(id),installedProof);
            Storage.RequireInstallDirectoryIdentity(target,targetIdentity);
            foreach(var v in targets)
                RequireOptionalStateProof(Data.Under(VersionFolder(v),"manifest.json"),manifestProofs[v.versionKey]);
            // This is a user-approved installation removal, NOT a backup
            // validation. Deleted content need not be intact. Validate only
            // package/version ownership and the physical folder identity.
            TransitionIoProgress.Mark("삭제 대상 보관 위치 확인",0,targets.Count);
            VerifyBulkArchiveTargets(targets,null,true,removePackage);
            if(kind==RemovalKind.AllInformation)
            {
                RequireOptionalStateProof(Path.Combine(Root,"source-zips.json"),sourcesProof);
                RequireOptionalStateProof(Path.Combine(Root,"site-links.json"),linksProof);
            }
            var journal=BulkCleanupJournal.Begin(BulkCleanupJournal.StorageFolder(Root),new {
                kind="campaign-removal",campaignId=id,versionKey=versionKey,scope=kind.ToString(),
                zips=zips.Select(z=>new {z.path,z.hash,z.bytes,z.removalIdentity}).ToArray(),
                target,identity=targetIdentity,scopeProof="registered-folder-identity"});
            foreach (var zip in zips)
            {
                TransitionIoProgress.Mark("확인된 ZIP 휴지통 정리",detail:Path.GetFileName(zip.path));
                RequireOptionalStateProof(Path.Combine(Root,"source-zips.json"),sourcesProof);
                BulkCleanup.RecycleVerifiedArtifact(zip.path,zip.bytes.Value,zip.hash,zip.removalIdentity,journal,"zip",
                    approvedStamp:zip.removalChangeStamp);
            }
            RequireOptionalStateProof(ManifestPath(id),installedProof);
            RecycleApprovedDirectory(target,targetIdentity,journal,removePackage?targets.Select(v=>v.versionKey).ToArray():null);
            TransitionIoProgress.Mark("삭제 완료 기록 및 설치 목록 갱신");
            if (kind == RemovalKind.AllInformation)
            {
                WriteBoundJson(Path.Combine(Root,"source-zips.json"),sources.Where(s=>s.campaignId!=id).ToList(),sourcesProof);
            }
            if (removePackage)
            {
                if(kind==RemovalKind.AllInformation&&links.Remove(id))WriteBoundJson(Path.Combine(Root,"site-links.json"),links,linksProof);
            }
            else if(installed.versionKey==versionKey)
                WriteBoundJson(ManifestPath(id),remaining.Last(),installedProof);
            journal.Record("complete");
            gate.MarkVerifiedCommit();
            }
            }
        }
        void RecycleApprovedDirectory(string target,string identity,BulkCleanupJournal journal,string[] approvedVersions=null)
        {
            Storage.RequireInstallDirectoryIdentity(target,identity);
            VerifiedRecycle.RequireAvailable(target);
            string staged=Data.Under(Root,".hangar-removed-"+Guid.NewGuid().ToString("N"));
            journal.Record("campaign-directory-stage-before",new {source=target,staged,identity,scopeProof="registered-folder-identity"});
            try
            {
                TransitionIoProgress.Mark("캠페인 폴더 휴지통 이동 중");
                Storage.MoveOwnedInstallDirectory(target,staged,identity);
                journal.Record("campaign-directory-stage-after",new {source=target,staged,identity});
                using(var parents=new VerifiedRecycle.ParentPins(target))
                {
                    journal.Record("campaign-directory-recycle-before",new {source=target,staged,identity});
                    string recycled=VerifiedRecycle.SendApprovedDirectory(target,staged,identity,parents,(source,path)=>{
                        if(approvedVersions!=null)RequirePackageInventory(path,approvedVersions);
                    });
                    if(Data.CheckedAttributes(staged).HasValue||Data.CheckedAttributes(target).HasValue)
                        throw new IOException("삭제 위치에 새 자료가 있습니다. 기존 기록을 보존합니다.");
                    journal.Record("campaign-directory-recycle-confirmed",new {source=target,staged,recycled,identity});
                }
            }
            catch
            {
                try
                {
                    if(Data.CheckedAttributes(staged).HasValue&&!Data.CheckedAttributes(target).HasValue&&
                        Storage.InstallDirectoryIdentity(staged)==identity)
                    {
                        Storage.MoveOwnedInstallDirectory(staged,target,identity);
                        journal.Record("campaign-directory-stage-return-after",new {source=target,staged,identity});
                    }
                }
                catch(Exception error)
                {Console.Error.WriteLine("Removal staging retained: "+staged+" "+error.Message);}
                throw;
            }
        }
        void RecycleDirectory(Storage.InstallShapeProof proof,BulkCleanupJournal journal)
        {
            string target=proof.root;
            VerifiedRecycle.RequireAvailable(target);
            // Keep failed stages outside packages/versions: a retained
            // recovery tree must not appear as an installed campaign.
            string staged=Data.Under(Root,".hangar-removed-"+Guid.NewGuid().ToString("N"));
            journal.Record("campaign-directory-stage-before",new {source=target,staged,sha=proof.hash,identity=proof.directories[""]});
            try
            {
            TransitionIoProgress.Mark("보관 폴더 안전 이동 전 최종 검증");
            var moved=Storage.StageDirectoryForVerifiedRecycle(target,staged,proof);
            journal.Record("campaign-directory-stage-after",new {source=target,staged,sha=moved.hash,identity=moved.directories[""]});
            using(var parents=new VerifiedRecycle.ParentPins(target))
            {
                journal.Record("campaign-directory-recycle-before",new {source=target,staged,sha=moved.hash});
                string recycled=VerifiedRecycle.SendDirectory(target,staged,moved,parents
                    );
                if(Data.CheckedAttributes(staged).HasValue||Data.CheckedAttributes(target).HasValue)
                    throw new IOException("보관 폴더 정리 중 새 자료가 생겼습니다. 기존 기록을 유지합니다.");
                journal.Record("campaign-directory-recycle-confirmed",new {source=target,staged,recycled,sha=moved.hash});
            }
            }
            catch
            {
                // A Shell refusal/lock must not permanently hide a still
                // present installed folder. Return only the original staged
                // directory identity to a vacant original path; never
                // overwrite a new object or remove unverified content.
                try
                {
                    if(Data.CheckedAttributes(staged).HasValue&&!Data.CheckedAttributes(target).HasValue&&
                        Storage.InstallDirectoryIdentity(staged)==proof.directories[""])
                    {
                        journal.Record("campaign-directory-stage-return-before",new {source=target,staged});
                        Storage.MoveOwnedInstallDirectory(staged,target,proof.directories[""]);
                        journal.Record("campaign-directory-stage-return-after",new {source=target,staged});
                    }
                }
                catch(Exception error)
                {Console.Error.WriteLine("Removal staging retained: "+staged+" "+error.Message);}
                throw;
            }
        }
        public string RemovalSummary(string id, IEnumerable<RegisteredZip> zips = null)
        {
            Id(id);
            var state = Current();
            var sources = (zips ?? Enumerable.Empty<RegisteredZip>()).ToList();
            var shown = sources.Take(12).Select(zip => zip.path).ToList();
            return "보관소: " + Data.Under(packages, id) + "\n" +
                (state.active == id ? "게임: " + state.gameRoot + "\n적용 파일: " + state.files.Count + "개" :
                "현재 이 캠페인이 게임에 적용되어 있지 않습니다.") +
                "\n확인된 ZIP: " + sources.Count + "개\n" + String.Join("\n", shown) +
                (sources.Count > shown.Count ? "\n외 " + (sources.Count - shown.Count) + "개" : "") +
                "\n확인된 ZIP만 휴지통으로 보냅니다. 위치를 찾지 못했거나 잠금·권한 문제로 확인할 수 없는 ZIP, 다른 캠페인이 공유하는 ZIP은 유지합니다." +
                "\n선택한 설치 폴더 전체(수정되거나 손상된 파일 포함)를 휴지통으로 보냅니다."+
                "\n뱅크·세이브·공용 복구 백업은 유지합니다.";
        }
        void Unapply(string id)
        {
            var old = Current();
            if (old.active != id) return;
            RestoreBase();
        }
        public void RestoreBase(Action<WorkProgress> progress = null)
        {
            using(var gate=CcmTransitionGate.Enter(Root,null,false,true))
            {
            RequireVanillaIdle();
            if (IsVanillaCcmActive)
            {
                RestoreVanillaCcm();
                gate.MarkVerifiedCommit();
                return;
            }
            var old = Current();
            if (Directory.Exists(transaction)) throw new InvalidOperationException("미완료 전환을 먼저 복구해 주세요.");
            if (old.active == null) { gate.MarkVerifiedCommit();return; }
            Transition(null, old.gameRoot, progress);
            gate.MarkVerifiedCommit();
            }
        }
        void CleanCreatedDirectories(List<Campaign> versions)
        {
            MoveJournalWriter.JournalProof beforeProof;byte[] beforeBytes;
            var state=CaptureActiveState(out beforeProof,out beforeBytes);
            if(String.IsNullOrEmpty(state.gameRoot))return;
            var files=versions.SelectMany(c=>c.files).Select(f=>f.path).ToList();
            var identities=new Dictionary<string,string>(state.createdDirectoryIdentities??
                new Dictionary<string,string>(),StringComparer.OrdinalIgnoreCase);
            var removed=new List<string>();
            foreach(string relative in state.createdDirectories.OrderByDescending(p=>p.Length))
            {
                if(!files.Any(f=>f.StartsWith(relative+"\\",StringComparison.OrdinalIgnoreCase)))continue;
                string expected;
                // A historical path alone is not proof of folder ownership.
                if(!identities.TryGetValue(relative,out expected)||String.IsNullOrEmpty(expected))continue;
                RequireOptionalStateProof(statePath,beforeProof);
                try
                {
                    string path=Target(state.gameRoot,relative);
                    string actual=Storage.InstallDirectoryIdentity(path);
                    if(actual!=null&&actual!=expected)continue;
                    if(actual!=null)Storage.RemoveEmptyInstallFolder(path,expected);
                    if(!Data.CheckedAttributes(path).HasValue){removed.Add(relative);identities.Remove(relative);}
                }
                catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            }
            bool clearPrevious=versions.Any(c=>c.id==state.previousActive);
            if(removed.Count==0&&!clearPrevious)return;
            state.createdDirectories=state.createdDirectories.Except(removed,StringComparer.OrdinalIgnoreCase).ToList();
            state.createdDirectoryIdentities=identities;
            if(clearPrevious)state.previousActive=null;
            PublishActiveBytes(IdentityBytes(state),beforeProof);
        }
        static void CheckRemovalTree(string directory)
        {
            foreach (string child in Data.Entries(directory))
            {
                string safe = Data.Under(directory, Path.GetFileName(child));
                var attributes=Data.CheckedAttributes(safe);
                if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)CheckRemovalTree(safe);
            }
        }
        // A fresh tree proof already read every byte with physical identity
        // checks. Compare the recorded archive inventory against that exact
        // proof, instead of re-reading and re-enumerating the same files.
        static string RemovalProofPrefix(Storage.InstallShapeProof proof,string folder)
        {
            if(proof==null)return null;
            string full=Path.GetFullPath(folder).TrimEnd('\\'),root=proof.root.TrimEnd('\\');
            string relative;
            if(String.Equals(full,root,StringComparison.OrdinalIgnoreCase))relative="";
            else if(full.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))relative=full.Substring(root.Length+1);
            else throw new IOException("보관 파일 검증 범위가 다릅니다.");
            if(!proof.directories.ContainsKey(relative))throw new IOException("검증된 보관 폴더가 없습니다.");
            return relative.Length==0?"":relative+"\\";
        }
        static bool RemovalProofMatches(Storage.InstallShapeProof proof,string prefix,string relative,string sha,long? bytes=null,
            string identity=null)
        {
            Storage.RelocationFile file;
            return proof.files.TryGetValue(prefix+relative,out file)&&
                String.Equals(file.sha,sha,StringComparison.OrdinalIgnoreCase)&&
                (!bytes.HasValue||file.bytes==bytes.Value)&&(identity==null||file.identity==identity);
        }
        void VerifyStoredVersionForRemoval(Campaign version, string folder,Storage.InstallShapeProof proof=null)
        {
            string prefix=RemovalProofPrefix(proof,folder);
            string manifestPath = Data.Under(folder, "manifest.json");
            if (!File.Exists(Data.IoPath(manifestPath)))
                throw new IOException("이전 버전 manifest가 없어 사용자 자료 보호를 위해 삭제를 건너뜁니다: " + version.id);
            MoveJournalWriter.JournalProof manifestProof=null;
            var stored = proof==null?Data.Read<Campaign>(manifestPath):
                ReadBoundJson<Campaign>(manifestPath,64L*1024*1024,out manifestProof);
            if(proof!=null&&(manifestProof==null||!RemovalProofMatches(proof,prefix,"manifest.json",manifestProof.sha,null,manifestProof.identity)))
                throw new IOException("보관 버전 manifest가 확인 이후 변경되었습니다.");
            if (stored == null || stored.id != version.id || stored.versionKey != version.versionKey ||
                proof!=null&&!Data.SameState(stored,version)||
                stored.files == null || stored.files.Count != (version.files == null ? 0 : version.files.Count))
                throw new IOException("이전 버전 manifest가 보관 기록과 달라 삭제를 건너뜁니다: " + version.id);
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "manifest.json" };
            foreach (var file in stored.files)
            {
                if (file == null || String.IsNullOrWhiteSpace(file.path))
                    throw new InvalidDataException("이전 버전 파일 소유권 기록이 올바르지 않습니다.");
                if (file.directory) continue;
                string relative = "deploy\\" + file.path.Replace('/', '\\');
                expected.Add(relative);
                string path=proof==null?Data.Under(folder,relative):null;
                if (proof!=null?!RemovalProofMatches(proof,prefix,relative,file.hash):
                    (!File.Exists(Data.IoPath(path))||!String.Equals(Data.Hash(path),file.hash,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("이전 버전 보관 파일이 수정되거나 손상되어 삭제를 건너뜁니다: " + file.path);
            }
            string payloadManifestPath = Data.Under(folder, "payload-manifest.json");
            if (File.Exists(Data.IoPath(payloadManifestPath)))
            {
                MoveJournalWriter.JournalProof payloadProof=null;
                var payloadFiles=proof==null?Data.Read<List<PayloadFileDigest>>(payloadManifestPath):
                    ReadBoundJson<List<PayloadFileDigest>>(payloadManifestPath,128L*1024*1024,out payloadProof);
                if (String.IsNullOrWhiteSpace(stored.payloadManifestHash) ||
                    (proof!=null?(payloadProof==null||!RemovalProofMatches(proof,prefix,"payload-manifest.json",stored.payloadManifestHash,null,payloadProof.identity)||
                        !String.Equals(payloadProof.sha,stored.payloadManifestHash,StringComparison.OrdinalIgnoreCase)):
                        !String.Equals(Data.Hash(payloadManifestPath), stored.payloadManifestHash,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("이전 버전 payload manifest가 변경되어 삭제를 건너뜁니다: " + version.id);
                if (payloadFiles == null) throw new InvalidDataException("payload manifest가 올바르지 않습니다.");
                var payloadSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in payloadFiles)
                {
                    if (file == null || String.IsNullOrWhiteSpace(file.path) || !payloadSeen.Add(file.path))
                        throw new InvalidDataException("payload manifest에 중복되거나 비어 있는 경로가 있습니다.");
                    string relative="payload\\"+file.path.Replace('/','\\');
                    string path=proof==null?Data.Under(folder,relative):null;
                    if (proof!=null?!RemovalProofMatches(proof,prefix,relative,file.sha256,file.bytes):
                        (!File.Exists(Data.IoPath(path))||new FileInfo(Data.IoPath(path)).Length!=file.bytes||
                        !String.Equals(Data.Hash(path),file.sha256,StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("payload 보관 파일이 수정되거나 손상되어 삭제를 건너뜁니다: " + file.path);
                    expected.Add("payload\\" + file.path.Replace('/', '\\'));
                }
                expected.Add("payload-manifest.json");
            }
            else
            {
                // Legacy imports did not carry a payload digest list. Verify
                // every archived payload file against the original registered
                // ZIP; if the ZIP is gone, fail closed and preserve the version.
                var source = SourceZips().FirstOrDefault(x => x.campaignId == version.id &&
                    x.hash == version.versionKey && File.Exists(x.path) &&
                    String.Equals(Data.Hash(x.path), version.versionKey, StringComparison.OrdinalIgnoreCase));
                if (source == null) throw new IOException("이전 버전 payload를 검증할 원본 ZIP이 없어 삭제를 건너뜁니다: " + version.id);
                using (var archive = Data.OpenCampaignZip(source.path))
                {
                    var payloadSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in archive.Entries.Where(x => !String.IsNullOrEmpty(x.Name)))
                    {
                        string relative = entry.FullName.Replace('/', '\\');
                        if (!payloadSeen.Add(relative)) throw new InvalidDataException("원본 ZIP에 중복 경로가 있습니다.");
                        string payloadRelative="payload\\"+relative;
                        string path=proof==null?Data.Under(folder,payloadRelative):null;
                        if (proof==null&&(!File.Exists(Data.IoPath(path))||new FileInfo(Data.IoPath(path)).Length!=entry.Length))
                            throw new IOException("legacy payload 파일이 원본 ZIP과 달라 삭제를 건너뜁니다: " + relative);
                        string entryHash;
                        using (var input = entry.Open())
                        using (var sha = new SHA256CryptoServiceProvider())
                            entryHash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
                        if (proof!=null?!RemovalProofMatches(proof,prefix,payloadRelative,entryHash,entry.Length):
                            !String.Equals(Data.Hash(path),entryHash,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("legacy payload 파일이 수정되어 삭제를 건너뜁니다: " + relative);
                        expected.Add("payload\\" + relative);
                    }
                }
            }
            IEnumerable<string> actual = proof!=null?
                proof.files.Keys.Where(path=>path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).Select(path=>path.Substring(prefix.Length)):
                Data.FilesRecursively(folder, "*").Select(path =>
                Data.DisplayPath(path).Substring(Data.DisplayPath(folder).TrimEnd('\\').Length + 1).Replace('/', '\\'));
            if (!expected.SetEquals(actual))
                throw new IOException("이전 버전 폴더에 소유권이 확인되지 않는 추가/누락 파일이 있어 삭제를 건너뜁니다: " + version.id);
        }
        Dictionary<string, string> SiteLinks()
        {
            string path = Path.Combine(Root, "site-links.json");
            return File.Exists(path) ? Data.Read<Dictionary<string, string>>(path) : new Dictionary<string, string>();
        }
        Dictionary<string,string> SiteLinksBound(out MoveJournalWriter.JournalProof proof)
        {
            return ReadBoundJson<Dictionary<string,string>>(Path.Combine(Root,"site-links.json"),32L*1024*1024,out proof)
                ??new Dictionary<string,string>();
        }
        internal Dictionary<string,string> SiteLinksSnapshot() { return SiteLinks(); }
        internal static string CatalogueIdFromSnapshot(string packageId, IDictionary<string,string> links)
        {
            string siteId;
            return links.TryGetValue(Id(packageId), out siteId) ? siteId : packageId;
        }
        public string CatalogueId(string packageId)
        {
            return CatalogueIdFromSnapshot(packageId, SiteLinks());
        }
        public string PackageId(string siteId)
        {
            Id(siteId);
            var matches = All().Where(c => CatalogueId(c.id) == siteId).ToList();
            if (matches.Count > 1) throw new InvalidOperationException("같은 사이트 캠페인에 설치 자료가 여러 개 연결돼 있습니다.");
            return matches.Count == 1 ? matches[0].id : siteId;
        }
        public void LinkSite(string packageId, string siteId)
        {
            Id(packageId); Id(siteId);
            if (Installed(packageId) == null) throw new InvalidOperationException("설치된 캠페인을 먼저 선택해 주세요.");
            MoveJournalWriter.JournalProof proof;
            var links=SiteLinksBound(out proof);
            if (All().Any(c => c.id != packageId && CatalogueIdFromSnapshot(c.id,links) == siteId))
                throw new InvalidOperationException("이미 다른 설치 자료가 이 사이트 캠페인과 연결돼 있습니다.");
            links[packageId]=siteId;
            WriteBoundJson(Path.Combine(Root,"site-links.json"),links,proof);
        }
        public Campaign ImportForSite(string zip, Campaign site, Action<WorkProgress> progress = null, bool allowSlotMismatch = false, string preferredSlot = null)
        {
            if (site == null || site.kind == "resource" || site.kind == "dedicated") throw new InvalidDataException("CCM으로 연결할 사이트 캠페인을 선택해 주세요.");
            // Hold the inspected source through the actual import and site
            // registration. A different ZIP with the same slot is not the
            // approved archive.
            CcmSaveArchive.NoLinks(zip);
            using(var parents=new VerifiedRecycle.ParentPins(zip))
            using(var approvedZip=new FileStream(Data.IoPath(zip),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
            var nativeSlots=NativeSlotChoices(zip);
            if(preferredSlot==null&&nativeSlots.Length>1)
            {
                var matching=nativeSlots.Where(slot=>Catalogue.SupportsSlot(site,slot)).ToArray();
                if(matching.Length==1)preferredSlot=matching[0];
                else throw new InvalidDataException("통합 캠페인의 시작 대상을 먼저 선택해 주세요.");
            }
            var metadata = InspectZipMetadata(zip,preferredSlot);
            if(preferredSlot==null && !allowSlotMismatch && !Catalogue.SupportsSlot(site,metadata.slot))
            {
                // A bundled ZIP can legitimately contain separate WoL,
                // HotS and LotV metadata. Prefer the site's requested slot
                // rather than rejecting it based on the first ZIP entry.
                foreach(string slot in Catalogue.Keys.Where(k=>k!="other" &&
                    Catalogue.SupportsSlot(site,k)))
                {
                    try { metadata=InspectZipMetadata(zip,slot);break; }
                    catch(InvalidDataException) { /* try another supported slot */ }
                }
            }
            if (!allowSlotMismatch && !Catalogue.SupportsSlot(site, metadata.slot))
                throw new InvalidDataException("ZIP의 적용 대상과 선택한 사이트 캠페인의 적용 대상이 다릅니다. 연결할 캠페인을 다시 확인해 주세요.");
            parents.Verify();
            if (!AcceptsSiteMetadata(metadata, site))
                return ImportVerified(zip, LocalImportId(metadata), metadata.slot, progress, metadata);
            return ImportVerified(zip, PackageId(site.id), metadata.slot, progress,metadata);
            }
        }
        public Campaign ImportLocalMetadata(string zip, Campaign metadata, Action<WorkProgress> progress = null)
        {
            if(metadata==null||!ImportSha(metadata.versionKey))
                throw new InvalidDataException("승인한 ZIP의 SHA-256 확인값이 없습니다. ZIP을 다시 확인해 주세요.");
            return ImportVerified(zip, LocalImportId(metadata), metadata.slot, progress,metadata);
        }
        internal Campaign ImportPinnedMetadata(string zip,Campaign metadata,Campaign site,bool allowSlotMismatch,
            Data.PinnedImportZip approved,Action<WorkProgress> progress)
        {
            if(metadata==null||!ImportSha(metadata.versionKey)||approved==null)
                throw new InvalidDataException("승인한 ZIP 정보가 없습니다.");
            if(site!=null&&(site.kind=="resource"||site.kind=="dedicated"||
                !allowSlotMismatch&&!Catalogue.SupportsSlot(site,metadata.slot)))
                throw new InvalidDataException("ZIP의 적용 대상과 선택한 캠페인이 다릅니다.");
            string id=site!=null&&AcceptsSiteMetadata(metadata,site)?PackageId(site.id):LocalImportId(metadata);
            return ImportVerified(zip,id,metadata.slot,progress,metadata,null,null,approved);
        }
        internal Campaign ImportPreparedLocalDelta(LocalDeltaImport.Prepared prepared,string slot,Action<WorkProgress> progress)
        {
            if(prepared==null||!prepared.NativeSlots.Contains(slot)||!ImportSha(prepared.Package.PreviewSha256))
                throw new InvalidDataException("기본 캠페인 델타 또는 시작 대상 확인이 필요합니다.");
            var package=prepared.Package;
            var metadata=new Campaign{name=package.Name.Length>120?package.Name.Substring(0,120):package.Name,
                slot=slot,version="",summary="제작자 원본 및 한국어 델타를 검증한 기본 캠페인.",files=new List<OwnedFile>(),
                versionKey=package.PreviewSha256,sourceFileName=Path.GetFileName(package.Zip)};
            string id=LocalImportId(metadata);
            var existing=Versions(id).FirstOrDefault(c=>c.versionKey==metadata.versionKey);
            if(existing!=null)
            {
                if(existing.slot!=slot||existing.files==null||existing.files.Count!=package.GameFiles.Count||
                    package.GameFiles.Any(f=>!existing.files.Any(x=>String.Equals(x.path.Replace('\\','/'),f.GamePath,StringComparison.OrdinalIgnoreCase)
                        &&x.hash==prepared.Hash(f))))
                    throw new InvalidDataException("등록된 델타 설치 자료가 현재 검증 결과와 일치하지 않습니다.");
                return existing;
            }
            return ImportVerified(package.Zip,id,slot,progress,metadata,prepared);
        }
        string LocalImportId(Campaign metadata)
        {
            var matches = All().Where(c => SiteMatcher.SameMetadata(c, metadata)).ToList();
            return matches.Count == 1 ? matches[0].id : SiteMatcher.MetadataId(metadata);
        }
        public bool AcceptsSiteMetadata(Campaign metadata, Campaign site)
        {
            if (site == null || site.kind == "dedicated" || site.kind == "resource") return false;
            var known = All().Where(c => CatalogueId(c.id) == site.id)
                .SelectMany(c => Versions(c.id)).ToList();
            return known.Count == 0 || known.Any(c => SiteMatcher.SameMetadata(c, metadata));
        }
        public Campaign MatchSiteMetadata(Campaign metadata, IEnumerable<Campaign> source)
        {
            var catalogue = source.ToList();
            var linked = LinkedSite(metadata, catalogue);
            if (linked != null) return linked;
            var site = SiteMatcher.Unique(metadata, catalogue);
            return site != null && AcceptsSiteMetadata(metadata, site) ? site : null;
        }
        public Campaign AutoLink(Campaign package, IEnumerable<Campaign> source)
        {
            var catalogue = source.ToList();
            if (!package.id.StartsWith("local-", StringComparison.Ordinal) || CatalogueId(package.id) != package.id || catalogue.Any(c => c.id == package.id)) return null;
            var site = MatchSiteMetadata(package, catalogue);
            if (site == null || All().Any(c => c.id != package.id && CatalogueId(c.id) == site.id)) return null;
            LinkSite(package.id, site.id); return site;
        }
        public int AutoLinkLocalPackages(IEnumerable<Campaign> source)
        {
            var catalogue = (source ?? Enumerable.Empty<Campaign>()).Where(c => c != null).ToList();
            if (catalogue.Count == 0) return 0;
            var packages = All();
            if (packages.Count == 0) return 0;
            MoveJournalWriter.JournalProof proof;
            var links=SiteLinksBound(out proof);
            Func<string, string> catalogueId = id => CatalogueIdFromSnapshot(id, links);
            var usedSiteIds = new HashSet<string>(packages
                .Where(c => c != null && !String.IsNullOrWhiteSpace(c.id))
                .Select(c => catalogueId(c.id)), StringComparer.Ordinal);
            var catalogueIds = new HashSet<string>(catalogue
                .Where(c => !String.IsNullOrWhiteSpace(c.id)).Select(c => c.id), StringComparer.Ordinal);
            int linked = 0;
            foreach (var package in packages)
            {
                if (package == null || String.IsNullOrWhiteSpace(package.id) ||
                    !package.id.StartsWith("local-", StringComparison.Ordinal) ||
                    !String.Equals(catalogueId(package.id), package.id, StringComparison.Ordinal) ||
                    catalogueIds.Contains(package.id))
                    continue;

                // Preserve metadata-first LinkedSite behavior using the same
                // snapshot. Existing owners are rejected by usedSiteIds below.
                var matchingIds = packages
                    .Where(c => c != null && SiteMatcher.SameMetadata(c, package))
                    .Select(c => catalogueId(c.id)).Distinct(StringComparer.Ordinal).ToList();
                var linkedSites = catalogue.Where(c => matchingIds.Contains(c.id, StringComparer.Ordinal)).ToList();
                Campaign site = linkedSites.Count == 1 ? linkedSites[0] : null;
                if (site == null) site = SiteMatcher.Unique(package, catalogue);
                if (site == null || String.IsNullOrWhiteSpace(site.id) ||
                    site.kind == "dedicated" || site.kind == "resource" || usedSiteIds.Contains(site.id))
                    continue;

                // AcceptsSiteMetadata's known-version set is empty whenever no
                // installed package maps to site.id; that same snapshot condition
                // is enforced by usedSiteIds. Persist all accepted links once.
                links[package.id] = site.id;
                usedSiteIds.Add(site.id);
                linked++;
            }
            if(linked>0)WriteBoundJson(Path.Combine(Root,"site-links.json"),links,proof);
            return linked;
        }
        public Campaign LinkedSite(Campaign metadata, IEnumerable<Campaign> catalogue)
        {
            var ids = All().Where(c => SiteMatcher.SameMetadata(c, metadata))
                .Select(c => CatalogueId(c.id)).Distinct().ToList();
            var sites = catalogue.Where(c => ids.Contains(c.id)).ToList();
            return sites.Count == 1 ? sites[0] : null;
        }
        public string SeparateStoredVersion(string packageId, string versionKey
            )
        {
            using(var gate=CcmTransitionGate.Enter(Root))
            {
            Id(packageId); Id(versionKey);
            var state = Current();
            if (state.active == packageId || state.previousActive == packageId || Directory.Exists(transaction))
                throw new InvalidOperationException("현재·직전 적용 자료 또는 전환 중인 자료는 자동 분리하지 않습니다.");
            var versions = Versions(packageId);
            var selected = versions.Single(c => c.versionKey == versionKey);
            if (versions.Count < 2) throw new InvalidOperationException("서로 다른 자료가 섞인 항목만 분리할 수 있습니다.");
            var retained = versions.Where(c => c.versionKey != versionKey).ToList();
            if (retained.Any(c => SiteMatcher.SameMetadata(c, selected)))
                throw new InvalidOperationException("같은 모드의 버전은 분리하지 않습니다.");
            string newId=SiteMatcher.MetadataId(selected);
            string destination=Data.Under(packages,newId);
            CcmSaveArchive.NoLinks(destination);
            if(Data.CheckedAttributes(destination).HasValue)throw new IOException("분리할 보관 항목이 이미 있습니다.");
            string source=VersionFolder(selected);
            CheckRemovalTree(source);
            byte[] beforePackage=ReadImportFile(ManifestPath(packageId));
            byte[] beforeVersion=ReadImportFile(Data.Under(source,"manifest.json"));
            var originalVersion=IdentityModel<Campaign>(beforeVersion);
            if(originalVersion.id!=packageId||originalVersion.versionKey!=versionKey||
                !Data.SameState(originalVersion,selected))
                throw new IOException("분리할 버전의 메타데이터가 변경되었습니다.");
            var changed=IdentityModel<Campaign>(beforeVersion);
            changed.id=newId;
            byte[] afterVersion=IdentityBytes(changed);
            var latest=retained.OrderByDescending(c=>c.version,StringComparer.OrdinalIgnoreCase).First();
            byte[] afterPackage=IdentityBytes(latest);
            string zipIndex=Data.Under(Root,"source-zips.json");
            byte[] beforeIndex=ReadImportFile(zipIndex),afterIndex=IdentityNextIndex(beforeIndex,packageId,newId,versionKey);
            string token=Guid.NewGuid().ToString("N");
            string backup=Data.Under(Root,"identity-backup-"+token);
            string movedVersion=Data.Under(destination,"versions\\"+versionKey);
            var plan=new IdentitySplitPlan{schema=1,token=token,packageId=packageId,newId=newId,versionKey=versionKey,
                beforePackage=ImportBytesSha(beforePackage),afterPackage=ImportBytesSha(afterPackage),
                beforeVersion=ImportBytesSha(beforeVersion),afterVersion=ImportBytesSha(afterVersion),
                beforeIndex=ImportBytesSha(beforeIndex),afterIndex=ImportBytesSha(afterIndex),
                versionIdentity=Storage.InstallDirectoryIdentity(source)};
            plan.beforeTree=IdentityVersionTree(source,plan.beforeVersion,plan.beforeVersion);
            plan.afterTree=IdentityVersionTree(source,plan.beforeVersion,plan.afterVersion);
            using(var backupScope=new Storage.InstallWorkScope(backup))
            {
                IdentityWriteBackup(backup,"old-package.json",beforePackage);
                IdentityWriteBackup(backup,"new-package.json",afterPackage);
                IdentityWriteBackup(backup,"old-version.json",beforeVersion);
                IdentityWriteBackup(backup,"new-version.json",afterVersion);
                IdentityWriteBackup(backup,"old-index.json",beforeIndex);
                IdentityWriteBackup(backup,"new-index.json",afterIndex);
                plan.backupIdentity=Storage.InstallDirectoryIdentity(backup);
            }
            string pending=IdentitySplitPendingPath(Root);
            using(var destinationScope=new Storage.InstallWorkScope(destination))
            {
                try
                {
                    destinationScope.PrepareParent(movedVersion);
                    plan.destinationIdentity=Storage.InstallDirectoryIdentity(destination);
                    plan.versionsIdentity=Storage.InstallDirectoryIdentity(Path.GetDirectoryName(movedVersion));
                    WriteRecoveryJsonNew(pending,plan);
                }
                catch
                {
                    if(!HasPendingIdentitySplit(Root))destinationScope.Cleanup();
                    throw;
                }
            }
            string pendingSha=ImportBytesSha(IdentityBytes(plan));
            try
            {
                ValidateIdentitySplit(Root,plan,pendingSha);
                MoveShapeNode(source,movedVersion,plan.beforeTree);
                ValidateIdentitySplit(Root,plan,pendingSha);
                PublishIdentitySplitFile(Root,plan,pendingSha,Data.Under(movedVersion,"manifest.json"),plan.beforeVersion,afterVersion);
                PublishIdentitySplitFile(Root,plan,pendingSha,ManifestPath(newId),null,afterVersion);
                PublishIdentitySplitFile(Root,plan,pendingSha,ManifestPath(packageId),plan.beforePackage,afterPackage);
                ValidateIdentitySplit(Root,plan,pendingSha);
                if(plan.beforeIndex!=plan.afterIndex)
                    PublishIdentitySplitFile(Root,plan,pendingSha,zipIndex,plan.beforeIndex,afterIndex);
                RecoverIdentitySplitCore(Root,false,true,pendingSha);
                gate.MarkVerifiedCommit();
                return newId;
            }
            catch(Exception failure)
            {
                try{if(HasPendingIdentitySplit(Root))RecoverIdentitySplitCore(Root,true,false,pendingSha);}
                catch(Exception recovery)
                {throw new IOException("버전 분리 복구를 완료하지 못했습니다. 원본과 변경 기록을 보존합니다.",new AggregateException(failure,recovery));}
                throw;
            }
            }
        }
        sealed class IdentitySplitPlan
        {
            public int schema{get;set;}
            public string token{get;set;}
            public string packageId{get;set;}
            public string newId{get;set;}
            public string versionKey{get;set;}
            public string beforePackage{get;set;}
            public string afterPackage{get;set;}
            public string beforeVersion{get;set;}
            public string afterVersion{get;set;}
            public string beforeIndex{get;set;}
            public string afterIndex{get;set;}
            public string beforeTree{get;set;}
            public string afterTree{get;set;}
            public string versionIdentity{get;set;}
            public string backupIdentity{get;set;}
            public string destinationIdentity{get;set;}
            public string versionsIdentity{get;set;}
        }
        sealed class IdentitySplitState
        {
            internal string backup,source,moved,destination,oldManifest,newManifest,index,tree,packageSha,newSha,indexSha;
            internal bool isMoved;
        }
        static string IdentitySplitPendingPath(string root){return Data.Under(root,"identity-split.pending.json");}
        internal static bool HasPendingIdentitySplit(string root){return Data.CheckedAttributes(IdentitySplitPendingPath(root)).HasValue;}
        internal static byte[] IdentityBytes(object value){return new UTF8Encoding(false,true).GetBytes(Data.Json.Serialize(value));}
        static T IdentityModel<T>(byte[] bytes)
        {
            if(bytes==null)throw new InvalidDataException("버전 분리 원본 기록이 없습니다.");
            var result=Data.Json.Deserialize<T>(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'));
            if(Object.ReferenceEquals(result,null))throw new InvalidDataException("버전 분리 기록이 비어 있습니다.");
            return result;
        }
        static byte[] IdentityNextIndex(byte[] before,string oldId,string newId,string version)
        {
            if(before==null)return null;
            var rows=IdentityModel<List<RegisteredZip>>(before);
            if(rows.Any(x=>x==null))throw new InvalidDataException("ZIP 원장에 비어 있는 항목이 있습니다.");
            foreach(var row in rows.Where(x=>x.campaignId==oldId&&x.hash==version))row.campaignId=newId;
            return IdentityBytes(rows);
        }
        static void IdentityWriteBackup(string backup,string name,byte[] bytes)
        {
            if(bytes!=null)WriteImportNew(Data.Under(backup,name),bytes);
        }
        static byte[] IdentityReadBackup(string backup,string name,string sha)
        {
            string path=Data.Under(backup,name);
            byte[] bytes=ReadImportFile(path);
            if(ImportBytesSha(bytes)!=sha)throw new IOException("버전 분리 백업이 변경되었습니다: "+name);
            return bytes;
        }
        static string IdentityVersionTree(string source,string expectedManifest,string replacementManifest)
        {
            CcmSaveArchive.NoLinks(source);
            var entries=new List<string>();bool found=false;
            foreach(string child in Data.Entries(source).OrderBy(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase))
            {
                string name=Path.GetFileName(child);
                var node=Node(Data.Under(source,name),"");
                if(String.Equals(name,"manifest.json",StringComparison.OrdinalIgnoreCase))
                {
                    if(found||node.directory||node.hash!=expectedManifest)
                        throw new IOException("분리 대상 manifest가 변경되었습니다.");
                    found=true;node.hash=replacementManifest;
                }
                entries.Add((node.directory?"D:":"F:")+name.ToLowerInvariant()+":"+node.hash);
            }
            if(!found)throw new IOException("분리 대상 manifest가 없습니다.");
            return "dir:"+ImportBytesSha(Encoding.UTF8.GetBytes(String.Join("\n",entries)));
        }
        static bool IdentityShape(string hash){return hash!=null&&hash.StartsWith("dir:",StringComparison.Ordinal)&&ImportSha(hash.Substring(4));}
        static bool IdentityKnown(string value,string before,string after){return value==before||value==after;}
        static IdentitySplitState ValidateIdentitySplit(string root,IdentitySplitPlan plan,string pendingSha)
        {
            if(plan==null||plan.schema!=1||
                !System.Text.RegularExpressions.Regex.IsMatch(plan.token??"",@"\A[0-9a-f]{32}\z")||
                !ImportSha(plan.versionKey)||!ImportSha(plan.beforePackage)||!ImportSha(plan.afterPackage)||
                !ImportSha(plan.beforeVersion)||!ImportSha(plan.afterVersion)||
                plan.beforeIndex!=null&&!ImportSha(plan.beforeIndex)||plan.afterIndex!=null&&!ImportSha(plan.afterIndex)||
                (plan.beforeIndex==null)!=(plan.afterIndex==null)||
                !IdentityShape(plan.beforeTree)||!IdentityShape(plan.afterTree)||
                String.IsNullOrWhiteSpace(plan.versionIdentity)||String.IsNullOrWhiteSpace(plan.backupIdentity)||
                String.IsNullOrWhiteSpace(plan.destinationIdentity)||String.IsNullOrWhiteSpace(plan.versionsIdentity)||
                String.Equals(Id(plan.packageId),Id(plan.newId),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("버전 분리 복구 기록이 올바르지 않습니다.");
            RequireImportSha(IdentitySplitPendingPath(root),pendingSha);
            var s=new IdentitySplitState();
            s.backup=Data.Under(root,"identity-backup-"+plan.token);
            Storage.RequireInstallDirectoryIdentity(s.backup,plan.backupIdentity);
            byte[] oldVersion=IdentityReadBackup(s.backup,"old-version.json",plan.beforeVersion);
            byte[] newVersion=IdentityReadBackup(s.backup,"new-version.json",plan.afterVersion);
            var original=IdentityModel<Campaign>(oldVersion);
            if(original.id!=plan.packageId||original.versionKey!=plan.versionKey||
                SiteMatcher.MetadataId(original)!=plan.newId)
                throw new IOException("분리 복구의 버전 식별 정보가 다릅니다.");
            original.id=plan.newId;
            if(ImportBytesSha(IdentityBytes(original))!=plan.afterVersion)
                throw new IOException("분리 복구의 신규 버전 기록이 다릅니다.");
            var originalPackage=IdentityModel<Campaign>(IdentityReadBackup(s.backup,"old-package.json",plan.beforePackage));
            var nextPackage=IdentityModel<Campaign>(IdentityReadBackup(s.backup,"new-package.json",plan.afterPackage));
            if(originalPackage.id!=plan.packageId||nextPackage.id!=plan.packageId||
                nextPackage.versionKey==plan.versionKey||!ImportSha(nextPackage.versionKey))
                throw new IOException("분리 복구의 기존 캠페인 기록이 다릅니다.");
            string retained=Data.Under(root,"packages\\"+plan.packageId+"\\versions\\"+nextPackage.versionKey+"\\manifest.json");
            if(!Data.SameState(nextPackage,IdentityModel<Campaign>(ReadImportFile(retained))))
                throw new IOException("분리 후 유지할 버전 기록이 변경되었습니다.");
            byte[] oldIndex=IdentityReadBackup(s.backup,"old-index.json",plan.beforeIndex);
            IdentityReadBackup(s.backup,"new-index.json",plan.afterIndex);
            if(ImportBytesSha(IdentityNextIndex(oldIndex,plan.packageId,plan.newId,plan.versionKey))!=plan.afterIndex)
                throw new IOException("분리 복구의 ZIP 원장 변경값이 다릅니다.");
            s.source=Data.Under(root,"packages\\"+plan.packageId+"\\versions\\"+plan.versionKey);
            s.destination=Data.Under(root,"packages\\"+plan.newId);
            s.moved=Data.Under(s.destination,"versions\\"+plan.versionKey);
            s.oldManifest=Data.Under(root,"packages\\"+plan.packageId+"\\manifest.json");
            s.newManifest=Data.Under(s.destination,"manifest.json");
            s.index=Data.Under(root,"source-zips.json");
            foreach(string path in new[]{s.source,s.destination,s.moved,s.oldManifest,s.newManifest,s.index})
                CcmSaveArchive.NoLinks(path);
            bool originalExists=Data.CheckedAttributes(s.source).HasValue;
            s.isMoved=Data.CheckedAttributes(s.moved).HasValue;
            if(originalExists==s.isMoved)throw new IOException("분리 버전 폴더의 위치가 불명확합니다.");
            if(Data.CheckedAttributes(s.destination).HasValue)
                Storage.RequireInstallDirectoryIdentity(s.destination,plan.destinationIdentity);
            string versions=Path.GetDirectoryName(s.moved);
            if(Data.CheckedAttributes(versions).HasValue)
                Storage.RequireInstallDirectoryIdentity(versions,plan.versionsIdentity);
            string current=s.isMoved?s.moved:s.source;
            Storage.RequireInstallDirectoryIdentity(current,plan.versionIdentity);
            s.tree=ShapeHash(current);
            if(s.tree!=plan.beforeTree&&(!s.isMoved||s.tree!=plan.afterTree))
                throw new IOException("버전 분리 중 보관 파일이 변경되었습니다. 원본을 보존합니다.");
            s.packageSha=ImportFileSha(s.oldManifest);s.newSha=ImportFileSha(s.newManifest);s.indexSha=ImportFileSha(s.index);
            if(!IdentityKnown(s.packageSha,plan.beforePackage,plan.afterPackage)||
                !IdentityKnown(s.newSha,null,plan.afterVersion)||
                !IdentityKnown(s.indexSha,plan.beforeIndex,plan.afterIndex))
                throw new IOException("버전 분리 도중 외부에서 변경한 원장이 있습니다. 자료를 보존합니다.");
            RequireImportSha(IdentitySplitPendingPath(root),pendingSha);
            return s;
        }
        static void PublishIdentitySplitFile(string root,IdentitySplitPlan plan,string pendingSha,
            string target,string expected,byte[] bytes)
        {
            RequireImportSha(IdentitySplitPendingPath(root),pendingSha);
            string backup=Data.Under(root,"identity-backup-"+plan.token);
            Storage.RequireInstallDirectoryIdentity(backup,plan.backupIdentity);
            string token=Guid.NewGuid().ToString("N");
            string staged=Data.Under(backup,"publish-"+token+".json");
            WriteImportNew(staged,bytes);
            StartupRecords.PublishPrepared(target,expected,staged,ImportBytesSha(bytes),
                expected==null?null:Data.Under(backup,"displaced-"+token+".json"));
            RequireImportSha(IdentitySplitPendingPath(root),pendingSha);
        }
        internal static void RecoverIdentitySplitCore(string root,bool forceRollback=false,bool requireCommit=false,string knownSha=null)
        {
            if(!HasPendingIdentitySplit(root))return;
            string pending=IdentitySplitPendingPath(root),sha;
            CcmSaveArchive.NoLinks(pending);
            var plan=ReadRecoveryRecord<IdentitySplitPlan>(pending,out sha);
            if(knownSha!=null&&knownSha!=sha)throw new IOException("버전 분리 저널이 변경되었습니다.");
            var state=ValidateIdentitySplit(root,plan,sha);
            bool complete=state.isMoved&&state.tree==plan.afterTree&&state.packageSha==plan.afterPackage&&
                state.newSha==plan.afterVersion&&state.indexSha==plan.afterIndex;
            if(requireCommit&&!complete)throw new IOException("버전 분리 결과가 확정되지 않았습니다.");
            if(!forceRollback&&complete)
            {
                MoveShapeNode(pending,Data.Under(state.backup,"committed.json"),sha);
                return;
            }
            if(state.indexSha!=plan.beforeIndex)
                PublishIdentitySplitFile(root,plan,sha,state.index,state.indexSha,IdentityReadBackup(state.backup,"old-index.json",plan.beforeIndex));
            if(state.packageSha!=plan.beforePackage)
                PublishIdentitySplitFile(root,plan,sha,state.oldManifest,state.packageSha,IdentityReadBackup(state.backup,"old-package.json",plan.beforePackage));
            RequireImportSha(pending,sha);
            if(state.newSha!=null)
                MoveShapeNode(state.newManifest,Data.Under(state.backup,"rolled-back-new-"+Guid.NewGuid().ToString("N")+".json"),plan.afterVersion);
            if(state.isMoved)
            {
                if(state.tree==plan.afterTree)
                    PublishIdentitySplitFile(root,plan,sha,Data.Under(state.moved,"manifest.json"),plan.afterVersion,
                        IdentityReadBackup(state.backup,"old-version.json",plan.beforeVersion));
                RequireImportSha(pending,sha);
                Storage.RequireInstallDirectoryIdentity(state.moved,plan.versionIdentity);
                MoveShapeNode(state.moved,state.source,plan.beforeTree);
            }
            var settled=ValidateIdentitySplit(root,plan,sha);
            if(settled.isMoved||settled.tree!=plan.beforeTree||settled.packageSha!=plan.beforePackage||
                settled.newSha!=null||settled.indexSha!=plan.beforeIndex)
                throw new IOException("버전 분리 롤백 검증이 완료되지 않았습니다.");
            foreach(var folder in new[]{new KeyValuePair<string,string>(Path.GetDirectoryName(state.moved),plan.versionsIdentity),
                new KeyValuePair<string,string>(state.destination,plan.destinationIdentity)})
                try{Storage.RemoveEmptyInstallFolder(folder.Key,folder.Value);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            MoveShapeNode(pending,Data.Under(state.backup,"rolled-back.json"),sha);
        }
        static bool IsCcmMetadataPath(string relative)
        {
            var parts=relative.Replace('\\','/').Split('/');
            return String.Equals(parts.Last(),"metadata.txt",StringComparison.OrdinalIgnoreCase)&&
                !parts.Take(parts.Length-1).Any(p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||
                    p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase));
        }
        static bool IsCcmMetadataEntry(ZipArchiveEntry entry)
        {return !String.IsNullOrEmpty(entry.Name)&&IsCcmMetadataPath(entry.FullName);}
        // The same bounded preflight is used by metadata probing, preview and
        // import. Charge all eligible metadata, including malformed candidates.
        static void RequireZipInspectionBudget(ZipArchive archive)
        {
            if(archive.Entries.Any(LocalDeltaImport.ExternalRootEntry))
                throw new InvalidDataException("외부 연동형 번역 ZIP은 일반 관리형 설치를 지원하지 않습니다.");
            if(archive.Entries.Count>100000)
                throw new InvalidDataException("ZIP 항목이 너무 많습니다.");
            const long expandedLimit=16L*1024*1024*1024;
            const long metadataLimit=64L*1024*1024;
            long expanded=0,metadata=0;
            // Validate explicit entries and implicit parent directories.
            // Case aliases and slash/dot aliases must resolve
            // consistently before a preview authorizes the package.
            var paths=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in archive.Entries)
            {
                bool folder=String.IsNullOrEmpty(entry.Name);
                string relative=Data.NormalizeCcmZipRelative(folder?entry.FullName.TrimEnd('/','\\'):entry.FullName);
                bool priorFolder;
                if(paths.TryGetValue(relative,out priorFolder)&&priorFolder!=folder)
                    throw new InvalidDataException("ZIP에서 파일과 폴더가 같은 경로를 사용합니다: "+entry.FullName);
                paths[relative]=folder;
                if(entry.Length<0||entry.Length>expandedLimit-expanded)
                    throw new InvalidDataException("ZIP 해제 크기가 16GiB를 초과합니다.");
                if(folder&&entry.Length!=0)
                    throw new InvalidDataException("ZIP 폴더의 크기 정보가 올바르지 않습니다.");
                expanded+=entry.Length;
                if(IsCcmMetadataEntry(entry))
                {
                    if(entry.Length>1024*1024)
                        throw new InvalidDataException("ZIP metadata.txt가 1MiB를 초과합니다.");
                    // A minimum charge also bounds thousands of empty entries.
                    long charge=Math.Max(4096L,entry.Length);
                    if(charge>metadataLimit-metadata)
                        throw new InvalidDataException("ZIP 메타데이터 전체 처리량이 안전 한도를 초과합니다.");
                    metadata+=charge;
                }
            }
            // Do not materialize every implicit parent: a deeply nested
            // archive could otherwise amplify its index into huge RAM use.
            // A sorted prefix lookup needs only one entry per actual path.
            var ordered=paths.Keys.OrderBy(path=>path,StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var file in paths.Where(pair=>!pair.Value))
            {
                string prefix=file.Key+"\\";
                int index=Array.BinarySearch(ordered,prefix,StringComparer.OrdinalIgnoreCase);
                if(index<0)index=~index;
                if(index<ordered.Length&&ordered[index].StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("ZIP에서 파일 아래에 다른 항목이 있습니다: "+file.Key);
            }
        }
        static bool HasCcmMetadata(ZipArchive archive)
        {
            foreach(var entry in archive.Entries.Where(IsCcmMetadataEntry))
            {
                if(entry.Length>1024*1024)continue;
                try { ReadMetadataEntry(entry); return true; }
                catch(InvalidDataException) { }
            }
            return false;
        }
        // Some original campaign replacements omit metadata.txt but already
        // declare the native Maps/Campaign hierarchy. Import those into the
        // managed library, never directly over an active campaign installation.
        static Dictionary<string,string> NativeLayoutRoots(ZipArchive archive)
        {
            var roots=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in archive.Entries)
            {
                var parts=entry.FullName.Replace('\\','/').TrimEnd('/').Split('/');
                int maps=-1;
                for(int i=0;i+2<parts.Length;i++)
                    if(parts[i].Equals("Maps",StringComparison.OrdinalIgnoreCase)&&
                        parts[i+1].Equals("Campaign",StringComparison.OrdinalIgnoreCase)) {maps=i;break;}
                if(maps<0||!parts.Skip(maps+2).Any(p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)))continue;
                string child=parts[maps+2].ToLowerInvariant();
                string slot=child=="swarm"?"hots":child=="void"||child=="voidprologue"?"lotv":child=="nova"?"nco":"wol";
                int length=maps+2+(slot=="wol"?0:1);
                roots[String.Join("/",parts.Take(length))]=slot;
            }
            return roots;
        }
        static Tuple<Campaign,string> InferNativeLayout(ZipArchive archive,string source,string expectedSlot)
        {
            var roots=NativeLayoutRoots(archive);
            var slots=roots.Values.Distinct().ToArray();
            if(slots.Length==0)return null;
            if(expectedSlot==null&&slots.Length!=1)return null;
            string chosen=expectedSlot??slots[0];
            var eligible=roots.Where(r=>r.Value==chosen).OrderBy(r=>r.Key.Count(c=>c=='/')).ToArray();
            if(eligible.Length==0)throw new InvalidDataException("ZIP의 기본 캠페인 폴더와 선택한 캠페인이 다릅니다.");
            string name=Path.GetFileNameWithoutExtension(source);
            if(name.Length>120)name=name.Substring(0,120);
            return Tuple.Create(new Campaign {name=name,slot=chosen,version="",
                summary="ZIP의 기본 캠페인 폴더 구조로 적용 대상을 인식했습니다.",files=new List<OwnedFile>()},eligible[0].Key);
        }
        static Campaign ResolveZipMetadata(ZipArchive archive,string source,string slot,
            out string metadataEntry,out string inferredRoot)
        {
            RequireZipInspectionBudget(archive);
            inferredRoot=null;
            if(HasCcmMetadata(archive))
            {
                var entry=PrimaryMetadata(archive,slot);metadataEntry=entry.FullName;
                return ReadMetadataEntry(entry);
            }
            var inferred=InferNativeLayout(archive,source,slot);
            if(inferred==null)
            {
                if(slot==null&&NativeLayoutRoots(archive).Values.Distinct().Count()>1)
                    throw new InvalidDataException("통합 캠페인의 시작 대상을 먼저 선택해 주세요.");
                // Keep flexible native-layout inference, but retain the exact
                // metadata limit diagnostic when no alternative layout exists.
                if(archive.Entries.Any(IsCcmMetadataEntry))PrimaryMetadata(archive,slot);
                throw new InvalidDataException("CCM 메타데이터 또는 하나로 식별되는 기본 캠페인 폴더가 없습니다.");
            }
            metadataEntry=null;inferredRoot=inferred.Item2;return inferred.Item1;
        }
        public static bool MissingCcmMetadata(string zip)
        {
            using(var archive=ZipFile.OpenRead(Data.IoPath(zip)))
            {
                RequireZipInspectionBudget(archive);
                return !HasCcmMetadata(archive)&&NativeLayoutRoots(archive).Count==0;
            }
        }
        internal static string[] NativeSlotChoices(string zip)
        {
            using(var archive=ZipFile.OpenRead(Data.IoPath(zip)))
            {
                RequireZipInspectionBudget(archive);
                if(HasCcmMetadata(archive))return new string[0];
                var slots=new HashSet<string>(NativeLayoutRoots(archive).Values,StringComparer.OrdinalIgnoreCase);
                return Catalogue.Keys.Where(slots.Contains).ToArray();
            }
        }
        // GGG CCM imports an archive even when several metadata.txt files
        // exist: it warns and uses the first discovered file. Never reject
        // an otherwise valid personal CCM ZIP merely for containing an
        // unfamiliar sub-campaign folder. Prefer the selected site slot when
        // known, then the shallowest valid metadata (archive order breaks ties).
        // A descriptor directly under a sibling Mods tree is not campaign
        // metadata if the same author/title/slot has an explicit Maps descriptor.
        // Retain both source files in payload; never let the companion replace
        // the real Maps metadata or relax collision checks on game resources.
        static bool CompanionModsMetadata(string path,Campaign descriptor,
            IEnumerable<Tuple<string,Campaign>> sections)
        {
            string relative=path.Replace('\\','/');
            const string tail="Mods/metadata.txt";
            if(!relative.EndsWith(tail,StringComparison.OrdinalIgnoreCase))return false;
            string prefix=relative.Substring(0,relative.Length-tail.Length);
            if(prefix.Length!=0&&!prefix.EndsWith("/",StringComparison.Ordinal))return false;
            string maps=prefix+"Maps/metadata.txt";
            string native=prefix+CampaignPath(descriptor.slot).Replace('\\','/')+"/metadata.txt";
            return sections.Any(section=>
                (String.Equals(section.Item1.Replace('\\','/'),maps,StringComparison.OrdinalIgnoreCase)||
                 String.Equals(section.Item1.Replace('\\','/'),native,StringComparison.OrdinalIgnoreCase))&&
                String.Equals(section.Item2.slot,descriptor.slot,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(section.Item2.name,descriptor.name,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(section.Item2.sourceAuthor??"",descriptor.sourceAuthor??"",StringComparison.OrdinalIgnoreCase));
        }
        static ZipArchiveEntry PrimaryMetadata(ZipArchive archive,string expectedSlot=null)
        {
            var candidates=new List<Tuple<ZipArchiveEntry,Campaign>>();
            foreach(var entry in archive.Entries.Where(IsCcmMetadataEntry))
            {
                if(entry.Length<0 || entry.Length>1024*1024)continue;
                try { candidates.Add(Tuple.Create(entry,ReadMetadataEntry(entry))); }
                catch(InvalidDataException) { /* incidental non-CCM metadata */ }
            }
            if(candidates.Count==0)
                throw new InvalidDataException("유효한 CCM metadata.txt(1MiB 이하)가 없습니다. ZIP 원본은 보존됩니다.");
            if(!String.IsNullOrWhiteSpace(expectedSlot))
            {
                var selected=candidates.Where(c=>c.Item2.slot==expectedSlot).ToList();
                if(selected.Count==0)
                    throw new InvalidDataException("선택한 사이트 캠페인과 일치하는 metadata.txt가 ZIP에 없습니다.");
                candidates=selected;
            }
            var sections=candidates.Select(c=>Tuple.Create(c.Item1.FullName,c.Item2)).ToArray();
            return candidates.Where(c=>!CompanionModsMetadata(c.Item1.FullName,c.Item2,sections))
                .OrderBy(c=>c.Item1.FullName.Replace('\\','/').Count(x=>x=='/'))
                .First().Item1;
        }
        static Campaign ReadMetadataEntry(ZipArchiveEntry entry)
        {
            if(entry.Length>1024*1024)
                throw new InvalidDataException("ZIP metadata.txt가 1MiB를 초과합니다.");
            using(var input=entry.Open())
            using(var buffer=new MemoryStream())
            {
                byte[] bytes=new byte[8192];
                long readBytes=0;
                int count;
                while((count=input.Read(bytes,0,bytes.Length))>0)
                {
                    readBytes+=count;
                    if(readBytes>1024*1024 || readBytes>entry.Length)
                        throw new InvalidDataException("ZIP의 metadata.txt 실제 크기가 선언된 크기 또는 1MiB 제한을 초과합니다.");
                    buffer.Write(bytes,0,count);
                }
                if(readBytes!=entry.Length)
                    throw new InvalidDataException("ZIP의 metadata.txt 크기 정보가 일치하지 않습니다.");
                buffer.Position=0;
                using(var reader=new StreamReader(buffer,Encoding.UTF8))
                    return ReadMetadata(reader);
            }
        }
        public static Campaign InspectZip(string zip,string preferredSlot=null)
        {return InspectZipCore(zip,preferredSlot,true);}
        internal static Campaign InspectZipMetadata(string zip,string preferredSlot=null)
        {return InspectZipCore(zip,preferredSlot,false);}
        static Campaign InspectZipCore(string zip,string preferredSlot,bool bindBytes)
        {
            using(var input=new FileStream(Data.IoPath(zip),FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var archive = Data.OpenCampaignZip(input))
            {
                string metadataEntry,inferredRoot;
                var item=ResolveZipMetadata(archive,zip,preferredSlot,out metadataEntry,out inferredRoot);
                item.sourceFileName=Path.GetFileName(zip);
                if(bindBytes)
                {
                    input.Position=0;
                    item.versionKey=Data.HashOpen(input,System.Threading.CancellationToken.None);
                }
                return item;
            }
        }
        static Campaign ReadMetadata(TextReader reader)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int equals = line.IndexOf('=');
                if (equals > 0) values[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
            }
            if (!values.ContainsKey("title") || !values.ContainsKey("campaign")) throw new InvalidDataException("metadata.txt에 title·campaign이 필요합니다.");
            return new Campaign { name = values["title"], slot = Slot(values["campaign"]), version = values.ContainsKey("version") ? values["version"] : "",
                summary = values.ContainsKey("desc") ? values["desc"] : "", sourceAuthor = values.ContainsKey("author") ? values["author"] : "", files = new List<OwnedFile>() };
        }

        // Campaign alias rules adapted from SC2CCM Mod.SetCampaign (7thAce/GGG, 2022).
        // A recognized campaign is required; the upstream unknown-campaign fallback is not installed.
        public static string Slot(string campaign)
        {
            string s = campaign.ToLowerInvariant();
            if (s.Contains("wings") || s.Contains("liberty") || s.Contains("wol")) return "wol";
            if (s.Contains("heart") || s.Contains("swarm") || s.Contains("hots")) return "hots";
            if (s.Contains("legacy") || s.Contains("void") || s.Contains("lotv")) return "lotv";
            if (s.Contains("nova") || s.Contains("covert") || s.Contains("ops") || s.Contains("nco")) return "nco";
            throw new InvalidDataException("알 수 없는 campaign 값: " + campaign);
        }
        private static string CampaignPath(string slot)
        {
            switch (slot)
            {
                case "wol": return @"Maps\Campaign";
                case "hots": return @"Maps\Campaign\swarm";
                case "lotv": return @"Maps\Campaign\void";
                case "nco": return @"Maps\Campaign\nova";
                default: throw new InvalidDataException("지원하지 않는 캠페인입니다.");
            }
        }
        static bool WithinCcmDirectory(string file,string parent)
        {
            return file.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        // The payload digest and (if needed) staged deployment copy are
        // produced from exactly the same read-only file handle. Do not use
        // this for existing installed game files or registered ZIP checks.
        static PayloadFileDigest DigestImportPayload(string file,string relative,string destination,byte[] buffer,
            Storage.InstallWorkScope scope)
        {
            using(var input=new FileStream(Data.IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.SequentialScan))
            {
                long length=input.Length,total=0;
                string reused=scope.ReusableRecordedDigest(file,input);
                if(reused!=null&&destination==null)
                    return new PayloadFileDigest{path=relative,bytes=length,sha256=reused};
                if(destination!=null)scope.PrepareParent(destination);
                string hash;
                using(var digest=reused==null?new SHA256CryptoServiceProvider():null)
                using(var output=destination==null?null:BulkCleanup.CreateDownloadStaging(destination,4096))
                {
                    bool verified=false;
                    try
                    {
                    int count;
                    while((count=input.Read(buffer,0,buffer.Length))>0)
                    {
                        total+=count;
                        if(total>length)throw new IOException("압축 해제 파일 길이가 변경되었습니다.");
                        if(digest!=null)digest.TransformBlock(buffer,0,count,buffer,0);
                        if(output!=null)output.Write(buffer,0,count);
                    }
                    if(total!=length)throw new IOException("압축 해제 파일 길이가 변경되었습니다.");
                    if(digest!=null)
                    {
                        digest.TransformFinalBlock(new byte[0],0,0);
                        hash=BitConverter.ToString(digest.Hash).Replace("-","").ToLowerInvariant();
                    }
                    else hash=reused;
                    if(reused==null)scope.RequireRecordedFile(file,input,hash);
                    if(output!=null){output.Flush();scope.RecordOpen(destination,output,hash);}
                    verified=true;
                    }
                    finally
                    {
                        if(output!=null&&!verified)
                            try{BulkCleanup.DiscardDownloadStaging(output);}
                            catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
                return new PayloadFileDigest{path=relative,bytes=total,
                    sha256=hash};
            }
        }
        static void WriteOwnedImportBytes(Storage.InstallWorkScope scope,string path,byte[] bytes)
        {
            scope.PrepareParent(path);
            using(var output=BulkCleanup.CreateDownloadStaging(path,4096))
            {
                bool verified=false;
                try
                {
                    output.Write(bytes,0,bytes.Length);output.Flush(true);
                    scope.RecordOpen(path,output,ImportBytesSha(bytes));verified=true;
                }
                finally
                {
                    if(!verified)try{BulkCleanup.DiscardDownloadStaging(output);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        // Source ZIPs published for CCM use several conventions: a bare
        // campaign folder, Maps/Campaign with sibling Mods, multiple campaign
        // roots with their own metadata, or wrapped/scattered .SC2Mod folders.
        // Install only into the two SC2 runtime roots that are transactionally
        // backed up by Hangar. Everything else remains preserved in payload
        // without turning a valid ZIP into a fatal import error.
        static string CcmImportTarget(string file,string payload,
            List<Tuple<string,string>> metadataRoots)
        {
            if(!WithinCcmDirectory(file,payload))return null;
            string[] parts=file.Substring(payload.TrimEnd('\\').Length+1).Split('\\');
            int maps=-1,mods=-1,modContainer=-1,firstMapContainer=-1;
            for(int i=0;i<parts.Length;i++)
            {
                if(parts[i].EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                { firstMapContainer=i; break; }
                if(parts[i].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase))
                { modContainer=i; break; }
                if(mods<0 && parts[i].Equals("Mods",StringComparison.OrdinalIgnoreCase))
                    mods=i;
                if(maps<0 && i+1<parts.Length &&
                    parts[i].Equals("Maps",StringComparison.OrdinalIgnoreCase) &&
                    parts[i+1].Equals("Campaign",StringComparison.OrdinalIgnoreCase))
                    maps=i;
            }
            string target=null;
            if(mods>=0 && (maps<0 || mods<maps) &&
                parts.Skip(mods+1).Any(p=>p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)))
                target=@"Mods\"+String.Join("\\",parts.Skip(mods+1));
            else if(modContainer>=0 && firstMapContainer<0)
                target=@"Mods\"+String.Join("\\",parts.Skip(modContainer));
            else if(maps>=0)
                target=@"Maps\Campaign\"+String.Join("\\",parts.Skip(maps+2));
            else
            {
                // A nested metadata with a different campaign slot is a
                // separate section. Otherwise retain paths below the outer
                // CCM package root, matching the upstream copy-tree behavior.
                var candidates=metadataRoots.Where(root=>WithinCcmDirectory(file,root.Item1))
                    .OrderBy(root=>root.Item1.Length).ToList();
                if(candidates.Count==0)return null;
                var chosen=candidates[0];
                foreach(var candidate in candidates.Skip(1))
                    if(candidate.Item2!=chosen.Item2)chosen=candidate;
                string relative=file.Substring(chosen.Item1.TrimEnd('\\').Length+1);
                if(mods>=0 && parts.Skip(mods+1).Any(p=>
                    p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)))
                    target=@"Mods\"+String.Join("\\",parts.Skip(mods+1));
                else
                    target=CampaignPath(chosen.Item2)+"\\"+relative;
            }
            if(target==null)return null;
            // CCM searches for LotV prologue folders recursively and copies
            // their contents to the sibling 'voidprologue' game directory.
            // Do NOT enumerate allowed origin folder names around that root:
            // any wrapper/nesting is fine. Keep names inside SC2Map/Mod intact.
            string[] outParts=target.Split('\\');
            if(outParts.Length>3 && outParts[0].Equals("Maps",StringComparison.OrdinalIgnoreCase) &&
                outParts[1].Equals("Campaign",StringComparison.OrdinalIgnoreCase))
            {
                for(int i=2;i<outParts.Length;i++)
                {
                    if(outParts[i].EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase) ||
                       outParts[i].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase))break;
                    if(outParts[i].Equals("voidprologue",StringComparison.OrdinalIgnoreCase) ||
                       outParts[i].Equals("lotvprologue",StringComparison.OrdinalIgnoreCase))
                    {
                        target=@"Maps\Campaign\voidprologue\"+String.Join("\\",outParts.Skip(i+1));
                        break;
                    }
                }
            }
            return target;
        }
        public Campaign Import(string zipPath, string id, string expectedSlot = null, Action<WorkProgress> progress = null)
        {return ImportVerified(zipPath,id,expectedSlot,progress,null);}
        public string ReinstallZipCandidate(Campaign selected)
        {
            if(selected==null)return null;
            return SourceZips().Where(z=>z.campaignId==selected.id&&z.hash==selected.versionKey&&
                !z.protectedInput&&File.Exists(Data.IoPath(z.path))).Select(z=>z.path).FirstOrDefault();
        }
        void SettleForRemoval(Campaign selected,System.Threading.CancellationToken stop)
        {
                using(CcmTransitionGate.Enter(Root,null,true))
                {
                    if(!Data.SameState(Installed(selected.id),selected)||HasPendingDedicatedCcmHandoff||
                        ExternalRootOverlay.HasUnsettledRecord(Root)||Data.CheckedAttributes(Data.Under(Root,"dedicated/transaction")).HasValue)
                        throw new IOException("선택한 버전이 바뀌었거나 다른 전용 캠페인 전환이 남았습니다. 기존 설치를 유지합니다.");
                    stop.ThrowIfCancellationRequested();
                    if(Directory.Exists(transaction)||HasPendingVanillaOperation)Recover(true,stop,selected);
                    stop.ThrowIfCancellationRequested();
                    if(HasUnreviewedApplyIntent)SettleSelectedIntent(stop);
                    if(HasAnyTransitionRecovery)throw new IOException("다른 전환이 남아 제거하지 않았습니다. 복구 자료를 보존했습니다.");
                }
        }
        internal void RemovePendingCampaign(Campaign selected,Action<WorkProgress> progress,System.Threading.CancellationToken stop)
        {
            if(selected==null||selected.kind=="dedicated"||selected.kind=="external"||!ImportSha(selected.versionKey))
                throw new InvalidDataException("설치된 일반 캠페인을 선택하세요.");
            using(TransitionIoProgress.Enter(progress))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                SettleForRemoval(selected,stop);
                stop.ThrowIfCancellationRequested();
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!Data.SameState(Installed(selected.id),selected))throw new IOException("버전 변경으로 제거를 중단했습니다.");
                Remove(selected.id,selected.versionKey,RemovalKind.CampaignOnly,false,null,progress);
            }
        }
        internal string SeparateInterruptedCcm(string gameRoot,Func<string,bool> approve)
        {
            using(CcmTransitionGate.Enter(Root,gameRoot,true))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(HasPendingDedicatedCcmHandoff||ExternalRootOverlay.HasUnsettledRecord(Root)||
                    Data.CheckedAttributes(Data.Under(Root,"dedicated/transaction")).HasValue||
                    Data.CheckedAttributes(Data.Under(Root,"review-operation.pending.json")).HasValue||
                    BankPlacement.HasPending(Root)||BankPlaySafety.HasUnresolvedMove(Root)||
                    CcmTransitionGate.HasUnsettledSaveObservation(Root))
                    throw new IOException("캠페인 외에 중단된 작업이 있습니다. 진행 기록과 원본을 보존했습니다.");
                var folders=new[]{transaction,VanillaTransactionPath}.Where(p=>Data.CheckedAttributes(p).HasValue)
                    .ToDictionary(p=>p,p=>Storage.InstallDirectoryIdentity(p));
                var markers=new[]{"apply-operation.pending","concurrent-apply-abandoned.pending"}
                    .Select(name=>Data.Under(Root,name)).Where(p=>Data.CheckedAttributes(p).HasValue)
                    .ToDictionary(p=>p,p=>CaptureReviewMarker(p));
                if(folders.Count==0&&markers.Count==0)throw new IOException("분리할 CCM 기록이 변경되었습니다. 작업을 다시 선택하세요.");
                var archive=Data.Under(Root,"interrupted-ccm-"+Guid.NewGuid().ToString("N"));
                if(!approve(archive))return null;
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                var identity=Storage.TryCreateOwnedInstallDirectory(archive);
                if(identity==null)throw new IOException("기존 기록을 보관할 폴더를 만들 수 없습니다.");
                foreach(var entry in markers)RequireOriginalReviewMarker(entry.Key,entry.Value);
                var moved=new Stack<KeyValuePair<string,string>>();
                var movedMarkers=new Stack<KeyValuePair<string,CcmReviewMarker>>();
                try
                {
                foreach(var folder in folders)
                {
                    Storage.RequireInstallDirectoryIdentity(archive,identity);
                    Storage.MoveOwnedInstallDirectory(folder.Key,Data.Under(archive,Path.GetFileName(folder.Key)),folder.Value);
                    moved.Push(folder);
                }
                foreach(var entry in markers)
                {
                    Storage.RequireInstallDirectoryIdentity(archive,identity);
                    MoveReviewMarker(entry.Key,Data.Under(archive,entry.Value.name),entry.Value);
                    movedMarkers.Push(entry);
                }
                return archive;
                }
                catch(Exception failure)
                {
                    try
                    {
                        Storage.RequireInstallDirectoryIdentity(archive,identity);
                        foreach(var entry in movedMarkers)
                            MoveReviewMarker(Data.Under(archive,entry.Value.name),entry.Key,entry.Value);
                        foreach(var folder in moved)
                            Storage.MoveOwnedInstallDirectory(Data.Under(archive,Path.GetFileName(folder.Key)),folder.Key,folder.Value);
                    }
                    catch(Exception rollback)
                    {throw new IOException("분리 중단 · 일부 기록이 남아 있습니다: "+archive,new AggregateException(failure,rollback));}
                    throw new IOException("분리 중단 · 보존한 기록: "+archive+"\n"+failure.Message,failure);
                }
            }
        }
        static void MoveReviewMarker(string source,string target,CcmReviewMarker marker)
        {
            RequireOriginalReviewMarker(source,marker);
            using(var parents=new VerifiedRecycle.ParentPins(source))
            using(var destination=new VerifiedRecycle.ParentPins(target))
            using(var file=BulkCleanup.OpenZipForRename(source))
            {
                VerifiedRecycle.RequireOpenedFilePath(file,source);
                if(BulkCleanup.FileIdentity(file)!=marker.identity||Data.HashOpen(file,System.Threading.CancellationToken.None)!=marker.sha256)
                    throw new IOException("적용 기록이 변경되었습니다.");
                parents.Verify();destination.Verify();
                BulkCleanup.RenameVerifiedHandle(file,target);
            }
        }
        internal void SettleSelectedIntent(System.Threading.CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var initial=Current();
            string marker=Path.Combine(Root,"apply-operation.pending");
            if(initial.active==null||String.IsNullOrWhiteSpace(initial.gameRoot)||IsVanillaCcmActive||
                !File.Exists(marker)||FindVersion(initial.active,initial.versionKey)!=null)
            {ReviewWithStop(stop);return;}
            using(CcmTransitionGate.Enter(Root,initial.gameRoot,true))
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!Data.SameState(initial,Current())||IsVanillaCcmActive||HasPendingVanillaOperation||
                    Directory.Exists(transaction)||HasPendingDedicatedCcmHandoff||
                    ExternalRootOverlay.HasUnsettledRecord(Root)||BankPlacement.HasPending(Root)||
                    BankPlaySafety.HasUnresolvedMove(Root)||CcmTransitionGate.HasUnsettledSaveObservation(Root)||
                    CcmTransitionGate.HasBrokenPublishedReview(Root)||
                    Data.CheckedAttributes(Path.Combine(Root,"review-operation.pending.json")).HasValue||
                    Data.CheckedAttributes(Path.Combine(Root,"concurrent-apply-abandoned.pending")).HasValue||
                    FindVersion(initial.active,initial.versionKey)!=null)
                    throw new IOException("다른 파일 작업이나 적용 상태 변경이 확인되어 시작 기록을 보존했습니다.");
                var row=CaptureReviewMarker(marker);
                var proof=RequireOriginalReviewMarker(marker,row);
                string folder=Data.Under(Root,"superseded-intent-"+Guid.NewGuid().ToString("N"));
                var identity=Storage.TryCreateOwnedInstallDirectory(folder);
                if(identity==null)throw new IOException("이전 적용 기록의 보관 위치를 만들 수 없습니다.");
                var saved=Data.Under(folder,row.name);
                DurableReviewCopyNew(marker,saved,proof);
                using(var parents=new VerifiedRecycle.ParentPins(saved))
                using(var pin=new FileStream(Data.IoPath(saved),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(Data.HashOpen(pin,stop)!=row.sha256)throw new IOException("보존한 시작 기록이 원본과 다릅니다.");
                    Storage.RequireInstallDirectoryIdentity(folder,identity);
                    parents.Verify();
                    RequireOriginalReviewMarker(marker,row);
                    stop.ThrowIfCancellationRequested();
                    Storage.DeleteExactInstallFile(marker,proof.sha,proof.identity);
                }
                LastActiveRecoveryBackup=folder;
            }
        }
        internal void ReviewWithStop(System.Threading.CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var prior=currentRecoveryStop;
            try{currentRecoveryStop=stop;ReviewInterruptedApplyWithRepairAfterApproval(true);}
            finally{currentRecoveryStop=prior;}
        }
        internal Campaign ReinstallPending(Campaign selected,string zip,Action<WorkProgress> progress,System.Threading.CancellationToken stop)
        {
            if(selected==null||selected.kind=="dedicated"||selected.kind=="external"||!ImportSha(selected.versionKey))
                throw new InvalidDataException("설치 목록에서 재설치할 캠페인을 선택하세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            CcmSaveArchive.NoLinks(zip);
            using(TransitionIoProgress.Enter(progress))
            using(var pins=new VerifiedRecycle.ParentPins(zip))
            using(var pinned=new Data.PinnedImportZip(zip))
            {
                TransitionIoProgress.Mark("재설치 원본 ZIP 확인 중");
                if(pinned.DigestForRecovery(null,null,stop)!=selected.versionKey)
                    throw new InvalidDataException("현재 버전과 다른 ZIP입니다. 기존 설치를 유지합니다.");
                string approved;
                var source=pinned.OpenVerified(zip,out approved);
                if(LocalDeltaImport.IsProtectedInput(source)||SourceZips().Any(z=>z.campaignId==selected.id&&z.hash==selected.versionKey&&z.protectedInput))
                    throw new InvalidDataException("공식 ZIP 검증·설치 메뉴에서 원본과 델타를 선택하세요.");
                SettleForRemoval(selected,stop);
                pins.Verify();stop.ThrowIfCancellationRequested();
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                return ImportVerified(zip,selected.id,selected.slot,progress,null,null,selected,pinned);
            }
        }
        public Campaign ReinstallFromZip(Campaign selected,string zip,Action<WorkProgress> progress=null,State replaceBroken=null)
        {return ReinstallVerified(selected,zip,progress,replaceBroken,null);}
        internal Campaign ReinstallVerified(Campaign selected,string zip,Action<WorkProgress> progress,State replaceBroken,Data.PinnedImportZip pin)
        {
            if(selected==null||selected.kind=="dedicated"||selected.kind=="external"||!ImportSha(selected.versionKey))
                throw new InvalidDataException("재설치할 보관 캠페인과 버전을 선택하세요.");
            if(HasAnyTransitionRecovery)throw new IOException("미완료 전환 복구를 먼저 완료하세요. 복구 자료는 삭제하지 않습니다.");
            if(SourceZips().Any(z=>z.campaignId==selected.id&&z.hash==selected.versionKey&&z.protectedInput))
                throw new InvalidDataException("제작자 원본과 한국어 델타를 함께 검증한 설치입니다. 공식 ZIP 검증·설치 메뉴를 이용하세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            return ImportVerified(zip,selected.id,selected.slot,progress,null,null,selected,pin,replaceBroken);
        }
        static bool SameApprovedImportMetadata(Campaign approved,Campaign current)
        {
            return approved==null||current!=null&&
                String.Equals(approved.name,current.name,StringComparison.Ordinal)&&
                String.Equals(approved.slot,current.slot,StringComparison.Ordinal)&&
                String.Equals(approved.version??"",current.version??"",StringComparison.Ordinal)&&
                String.Equals(approved.summary??"",current.summary??"",StringComparison.Ordinal)&&
                String.Equals(approved.sourceAuthor??"",current.sourceAuthor??"",StringComparison.Ordinal);
        }
        Campaign ImportVerified(string zipPath,string id,string expectedSlot,
            Action<WorkProgress> progress,Campaign approvedMetadata,LocalDeltaImport.Prepared prepared=null,Campaign reinstall=null,
            Data.PinnedImportZip approvedZip=null,State replaceBroken=null)
        {
            bool quickReinstall=reinstall!=null;
            Id(id);
            EnsureImportPublicationSettled();
            if (HasPendingVanillaOperation && Directory.Exists(Data.IoPath(RecoveryQuarantineCampaignFolder(id))))
                throw new InvalidOperationException("이 캠페인은 미완료 CCM 전환 복구를 위해 임시 격리되어 있습니다. 복구가 끝난 뒤 다시 가져오세요.");
            if (approvedZip==null&&progress != null) progress(new WorkProgress("ZIP 확인값 계산 중"));
            // Keep the same file open from the initial digest through
            // extraction and registration; allow readers, not writers/deletes.
            CcmSaveArchive.NoLinks(zipPath);
            using(var sourceParents=new VerifiedRecycle.ParentPins(zipPath))
            using (var ownedZip = approvedZip==null?Data.OpenImportArchive(zipPath):null)
            {
            string versionKey=null;
            var sourceZip=approvedZip==null?ownedZip:approvedZip.OpenVerified(zipPath,out versionKey);
            if(approvedZip==null)versionKey = Data.HashOpen(sourceZip,System.Threading.CancellationToken.None,
                progress==null?(Action<long,long>)null:(done,total)=>progress(new WorkProgress("ZIP 확인값 계산 중",done,total,true)),true);
            if(reinstall!=null)
            {
                if(reinstall.versionKey!=versionKey)throw new InvalidDataException("선택한 ZIP은 현재 보관 버전의 원본과 다릅니다. 같은 버전의 ZIP을 선택하세요.");
                sourceZip.Position=0;
                if(LocalDeltaImport.IsProtectedInput(sourceZip))
                    throw new InvalidDataException("제작자 원본과 한국어 델타가 필요한 캠페인입니다. 공식 ZIP 검증·설치 메뉴에서 다시 설치하세요.");
            }
            if(approvedMetadata!=null&&!String.IsNullOrEmpty(approvedMetadata.versionKey)&&
                !String.Equals(approvedMetadata.versionKey,versionKey,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("승인한 ZIP의 내용이 변경됐습니다. 다시 확인해 주세요.");
            sourceZip.Position = 0;
            string final = Data.Under(packages, id + "\\versions\\" + versionKey);
            if (reinstall==null&&Directory.Exists(Data.IoPath(final)))
                throw new InvalidOperationException("같은 ZIP이 이미 보관돼 있습니다. 기존 버전은 변경하지 않습니다.");
            string manifest = ManifestPath(id);
            string stage = Path.Combine(Root, "import-" + Guid.NewGuid().ToString("N"));
            bool publicationStarted=false;
            using(var importScope=new Storage.InstallWorkScope(stage,prepared==null))
            {
            try
            {
            string payload = Path.Combine(stage, "payload");
            importScope.PrepareDirectory(payload);
            // One private buffer per synchronous import. Allocating a 128 KiB
            // array per ZIP entry placed every short-lived buffer on the LOH.
            // Both extraction and digest/copy consume only the current read
            // count; no buffer data is published or shared between imports.
            var importBuffer=new byte[128*1024];
            string primaryMetadataPath,inferredMetadataRoot=null;
            Campaign inferredMetadata=null;
            int metadataCount;
            var directPayloadDigests=new List<PayloadFileDigest>();
            var directDeployment=new List<OwnedFile>();
            var memberCrcs=new List<uint>();
            if(prepared!=null)
            {
                if(approvedMetadata==null||!prepared.NativeSlots.Contains(expectedSlot)||
                    prepared.Package.PreviewSha256!=versionKey||
                    !String.Equals(prepared.Package.Zip,zipPath,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("검증된 기본 캠페인 델타와 원본 ZIP이 일치하지 않습니다.");
                primaryMetadataPath=null;inferredMetadataRoot=CampaignPath(expectedSlot).Replace('\\','/');
                if(expectedSlot=="lotv"&&!prepared.Package.GameFiles.Any(f=>f.GamePath.StartsWith("Maps/Campaign/void/",StringComparison.OrdinalIgnoreCase)))
                    inferredMetadataRoot="Maps/Campaign/voidprologue";
                inferredMetadata=new Campaign{name=approvedMetadata.name,slot=expectedSlot,version=approvedMetadata.version,
                    summary=approvedMetadata.summary,sourceAuthor=approvedMetadata.sourceAuthor,files=new List<OwnedFile>()};
                metadataCount=0;int done=0;
                foreach(var resource in prepared.Package.GameFiles)
                {
                    string destination=Data.CcmZipDestination(payload,resource.GamePath);
                    StandaloneZip.CopyScopedResource(prepared.Package,null,resource,destination,null,importBuffer,importScope);
                    if(progress!=null)progress(new WorkProgress("검증된 한국어 맵·모드 등록",++done,prepared.Package.GameFiles.Count,true));
                }
            }
            else using (var archive = Data.OpenCampaignZip(sourceZip,memberCrcs:memberCrcs))
            {
                var resolved=ResolveZipMetadata(archive,zipPath,expectedSlot,out primaryMetadataPath,out inferredMetadataRoot);
                if(!SameApprovedImportMetadata(approvedMetadata,resolved))
                    throw new InvalidDataException("미리보기 이후 ZIP 메타데이터가 변경됐습니다. 다시 확인해 주세요.");
                if(primaryMetadataPath==null)inferredMetadata=resolved;
                // Resolve the same metadata sections from the pinned ZIP
                // before extracting any payload. Normal ZIP members then
                // feed both independent outputs and one SHA in a single pass.
                // Protected prepared deltas retain their separate importer.
                var directSections=new List<Tuple<string,Campaign>>();
                var sectionPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var descriptor in archive.Entries.Where(IsCcmMetadataEntry))
                {
                    string path=Data.PrivateImportPath(payload,descriptor.FullName);
                    if(!sectionPaths.Add(path))continue;
                    try{directSections.Add(Tuple.Create(path,ReadMetadataEntry(descriptor)));}
                    catch(InvalidDataException){/* incidental metadata */}
                }
                var directCompanions=new HashSet<string>(directSections.Where(section=>
                    CompanionModsMetadata(section.Item1,section.Item2,directSections))
                    .Select(section=>section.Item1),StringComparer.OrdinalIgnoreCase);
                var directRoots=new List<Tuple<string,string>>();
                if(inferredMetadata!=null)
                    directRoots.Add(Tuple.Create(Data.PrivateImportPath(payload,inferredMetadataRoot),resolved.slot));
                foreach(var section in directSections)
                    if(!directCompanions.Contains(section.Item1))
                        directRoots.Add(Tuple.Create(Path.GetDirectoryName(section.Item1),section.Item2.slot));
                var directTargets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                metadataCount=0;
                const long expandedLimit = 16L * 1024 * 1024 * 1024;
                long declared = 0, expanded = 0;
                int extracted = 0;
                int extractCount = archive.Entries.Count(entry => !String.IsNullOrEmpty(entry.Name));
                var seen = new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
                byte[] duplicateBuffer=null;
                int memberIndex=0;
                foreach (var entry in archive.Entries)
                {
                    uint expectedCrc=memberCrcs[memberIndex++],crc=uint.MaxValue;
                    bool folder=String.IsNullOrEmpty(entry.Name),previousFolder;
                    string relative=folder?entry.FullName.TrimEnd('/','\\'):entry.FullName;
                    string destination = Data.PrivateImportPath(payload, relative).TrimEnd('\\');
                    bool duplicate=seen.TryGetValue(destination,out previousFolder);
                    if(duplicate && previousFolder!=folder)
                        throw new InvalidDataException("ZIP에서 파일과 폴더가 같은 경로를 사용합니다: "+entry.FullName);
                    if(!duplicate)seen.Add(destination,folder);
                    if (entry.Length < 0 || entry.Length > expandedLimit - declared)
                        throw new InvalidDataException("ZIP 해제 크기가 16GiB를 초과합니다.");
                    declared += entry.Length;
                    if (folder)
                    {
                        if (entry.Length != 0) throw new InvalidDataException("ZIP 폴더의 크기 정보가 올바르지 않습니다.");
                        if(File.Exists(Data.IoPath(destination)))
                            throw new InvalidDataException("ZIP에서 파일과 폴더가 같은 경로를 사용합니다: "+entry.FullName);
                        importScope.PrepareDirectory(destination);
                        continue;
                    }
                    bool isMetadata=IsCcmMetadataEntry(entry);
                    if(duplicate)
                    {
                        importScope.ReleaseExtracted(destination);
                        // A repeated entry is harmless only when its complete
                        // uncompressed contents are identical. Never select a
                        // last-wins file or silently lose differing map scripts.
                        // Charge even redundant entries to the extraction limit.
                        if(!File.Exists(Data.IoPath(destination)) ||
                            new FileInfo(Data.IoPath(destination)).Length!=entry.Length)
                            throw new InvalidDataException("ZIP에 내용이 다른 중복 파일이 있습니다: "+entry.FullName+" · 원본 ZIP은 보존됩니다. 수정된 ZIP을 사용하세요.");
                        if(duplicateBuffer==null)duplicateBuffer=new byte[importBuffer.Length];
                        using(var input=entry.Open())
                        using(var existing=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            importScope.RequireRecordedFile(destination,existing);
                            long compared=0;
                            int count;
                            while((count=Data.ReadZipMember(input,importBuffer,ref crc,zipPath,entry.FullName))>0)
                            {
                                if(count>entry.Length-compared || count>expandedLimit-expanded ||
                                    (isMetadata && count>1024*1024-compared))
                                    throw new InvalidDataException("ZIP 중복 파일의 실제 크기가 선언값 또는 안전 한도를 초과합니다: "+entry.FullName);
                                int matched=0;
                                while(matched<count)
                                {
                                    int n=existing.Read(duplicateBuffer,matched,count-matched);
                                    if(n==0)throw new InvalidDataException("ZIP 중복 파일 비교 중 길이가 변경되었습니다: "+entry.FullName);
                                    matched+=n;
                                }
                                for(int i=0;i<count;i++)if(importBuffer[i]!=duplicateBuffer[i])
                                    throw new InvalidDataException("ZIP에 내용이 다른 중복 파일이 있습니다: "+entry.FullName+" · 원본 ZIP은 보존됩니다. 수정된 ZIP을 사용하세요.");
                                compared+=count;
                                expanded+=count;
                            }
                            if(~crc!=expectedCrc)throw new Data.ZipMemberFailure(zipPath,entry.FullName,"ZIP 내부 파일의 CRC가 일치하지 않습니다.");
                            if(compared!=entry.Length || existing.ReadByte()!=-1)
                                throw new InvalidDataException("ZIP 중복 파일의 실제 크기가 선언값과 다릅니다: "+entry.FullName);
                        }
                        if(progress!=null)progress(new WorkProgress("동일 ZIP 파일 중복 확인 중",++extracted,extractCount));
                        continue;
                    }
                    if(Directory.Exists(Data.IoPath(destination)))
                        throw new InvalidDataException("ZIP에서 파일과 폴더가 같은 경로를 사용합니다: "+entry.FullName);
                    if(isMetadata)metadataCount++;
                    string target=directCompanions.Contains(destination)?null:CcmImportTarget(destination,payload,directRoots);
                    string previousDigest=null,deployDestination=null;
                    if(target!=null)
                    {
                        target=Data.NormalizeCcmZipRelative(target);
                        if(!directTargets.TryGetValue(target,out previousDigest))
                            deployDestination=Path.Combine(stage,"deploy",target);
                    }
                    importScope.PrepareParent(destination);
                    if(deployDestination!=null)importScope.PrepareParent(deployDestination);
                    using (var input = entry.Open())
                    using (var output = BulkCleanup.CreateDownloadStaging(destination,4096))
                    using (var extractedHash=new SHA256CryptoServiceProvider())
                    {
                        FileStream deployOutput=null;
                        bool verified=false;
                        try
                        {
                        if(deployDestination!=null)deployOutput=BulkCleanup.CreateDownloadStaging(deployDestination,4096);
                        long extractedBytes = 0;
                        int count;
                        while ((count = Data.ReadZipMember(input,importBuffer,ref crc,zipPath,entry.FullName)) > 0)
                        {
                            if (count > entry.Length - extractedBytes || count > expandedLimit - expanded ||
                                (isMetadata &&
                                 count > 1024 * 1024 - extractedBytes))
                                throw new InvalidDataException("ZIP 파일의 실제 해제 크기가 선언값 또는 안전 한도를 초과합니다: " + entry.FullName);
                            output.Write(importBuffer, 0, count);
                            if(deployOutput!=null)deployOutput.Write(importBuffer,0,count);
                            extractedHash.TransformBlock(importBuffer,0,count,importBuffer,0);
                            extractedBytes += count;
                            expanded += count;
                        }
                        if(~crc!=expectedCrc)throw new Data.ZipMemberFailure(zipPath,entry.FullName,"ZIP 내부 파일의 CRC가 일치하지 않습니다.");
                        if (extractedBytes != entry.Length)
                            throw new InvalidDataException("ZIP 파일의 실제 해제 크기와 선언값이 다릅니다: " + entry.FullName);
                        extractedHash.TransformFinalBlock(new byte[0],0,0);
                        string sha=BitConverter.ToString(extractedHash.Hash).Replace("-","").ToLowerInvariant();
                        if(previousDigest!=null&&previousDigest!=sha)
                            throw new InvalidDataException("다른 내용의 파일이 같은 게임 경로를 차지합니다: "+target);
                        output.Flush();
                        importScope.RecordOpen(destination,output,sha);
                        if(deployOutput!=null)
                        {
                            deployOutput.Flush();
                            importScope.RecordOpen(deployDestination,deployOutput,sha);
                            importScope.SealExtracted(deployDestination,deployOutput);
                            if(!isMetadata&&!directCompanions.Contains(destination)&&
                                !new[]{".png",".jpg",".jpeg",".bmp",".gif",".json",".txt"}.Contains(Path.GetExtension(destination),StringComparer.OrdinalIgnoreCase))
                                importScope.SealExtracted(destination,output);
                            directTargets.Add(target,sha);
                            directDeployment.Add(new OwnedFile{path=target,hash=sha});
                        }
                        directPayloadDigests.Add(new PayloadFileDigest{
                            path=destination.Substring(payload.TrimEnd('\\').Length+1),bytes=extractedBytes,sha256=sha});
                        verified=true;
                        }
                        finally
                        {
                            if(!verified)try{BulkCleanup.DiscardDownloadStaging(output);}
                            catch(IOException){}catch(UnauthorizedAccessException){}
                            if(deployOutput!=null)
                            {
                                if(!verified)try{BulkCleanup.DiscardDownloadStaging(deployOutput);}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                                deployOutput.Dispose();
                            }
                        }
                    }
                    if (progress != null) progress(new WorkProgress("ZIP 압축 해제 중", ++extracted, extractCount));
                }
            }
            // Mapping consumes only the entries recorded while extracting the
            // private payload. The final publication walk still rejects any
            // unexpected/missing object or changed content, including metadata.
            // Protected delta imports keep the independent early walk.
            if(prepared!=null)importScope.RequireRecordedTree(false,progress);
            string[] payloadFiles=importScope.RecordedFilesUnder(payload);
            string payloadPrefix=Data.DisplayPath(payload).TrimEnd('\\')+"\\";
            string[] metadata = payloadFiles.Where(path=>
                IsCcmMetadataPath(Data.DisplayPath(path).Substring(payloadPrefix.Length))).ToArray();
            if(metadata.Length!=metadataCount)
                throw new InvalidDataException("metadata.txt 개수가 ZIP 목록과 일치하지 않습니다. 원본 ZIP은 보존됩니다.");
            string selectedMetadata=primaryMetadataPath==null?null:Data.CcmZipDestination(payload,primaryMetadataPath);
            if(selectedMetadata!=null&&!metadata.Any(path=>String.Equals(path,selectedMetadata,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("선택한 주 캠페인 metadata.txt를 찾을 수 없습니다.");
            Campaign item=inferredMetadata;
            if(item==null)using (var reader = new StreamReader(Data.IoPath(selectedMetadata), Encoding.UTF8)) item = ReadMetadata(reader);
            if(!SameApprovedImportMetadata(approvedMetadata,item))
                throw new InvalidDataException("가져온 ZIP 메타데이터가 승인한 내용과 다릅니다.");
            item.id = id; item.versionKey = versionKey; item.sourceFileName = Path.GetFileName(zipPath);
            if (expectedSlot != null && item.slot != expectedSlot)
                throw new InvalidDataException("ZIP의 적용 대상과 선택한 사이트 캠페인의 적용 대상이 다릅니다. 연결할 캠페인을 다시 확인해 주세요.");
            string parent = selectedMetadata==null?Data.Under(payload,inferredMetadataRoot):Path.GetDirectoryName(selectedMetadata);
            // CCM packages may contain either Maps/metadata.txt or the actual
            // Maps/Campaign[/swarm|void|nova]/metadata.txt game directory tree.
            string packageRoot = null;
            if (String.Equals(Path.GetFileName(parent), "Maps", StringComparison.OrdinalIgnoreCase))
                packageRoot = Path.GetDirectoryName(parent);
            else
            {
                var directory = new DirectoryInfo(parent);
                bool matchesGamePath = true;
                foreach (string part in CampaignPath(item.slot).Split('\\').Reverse())
                {
                    if (directory == null || !String.Equals(directory.Name, part, StringComparison.OrdinalIgnoreCase))
                    { matchesGamePath = false; break; }
                    directory = directory.Parent;
                }
                if (matchesGamePath && directory != null) packageRoot = directory.FullName;
            }
            string siblingMods = packageRoot == null ? null : Path.Combine(packageRoot, "Mods") + "\\";
            // A translated CCM ZIP can carry original artwork and credits next to
            // its Maps/Mods folders. Keep those resources in the version archive,
            // never copy them into the StarCraft II installation.
            if (packageRoot != null)
            {
                string artworkRoot = Path.Combine(packageRoot, "hangar");
                var artwork = new[] { "thumbnail.png", "thumbnail.jpg", "thumbnail.jpeg" }
                    .Select(name => Path.Combine(artworkRoot, name)).Where(path => File.Exists(Data.IoPath(path))).ToArray();
                // Hangar-specific extras are OPTIONAL, not part of CCM. A
                // malformed, oversized or duplicate preview must never make
                // a playable CCM ZIP fail to import.
                if (artwork.Length > 0)
                {
                    string chosen=artwork[0];
                    try
                    {
                        if(new FileInfo(Data.IoPath(chosen)).Length<=8*1024*1024)
                        {
                            bool reasonable=false;
                            using(var stream=File.OpenRead(Data.IoPath(chosen)))
                            using(var image=Image.FromStream(stream))
                                reasonable=image.Width>=200 && image.Height>=100 &&
                                    image.Width<=8192 && image.Height<=8192 &&
                                    (long)image.Width*image.Height<=30000000;
                            if(reasonable)
                            {
                                string wrapper=packageRoot.Substring(payload.TrimEnd('\\').Length).TrimStart('\\');
                                item.thumbnail=@"packages\"+id+@"\versions\"+versionKey+
                                    @"\payload\"+(wrapper.Length==0?"":wrapper+@"\")+
                                    @"hangar\"+Path.GetFileName(chosen);
                            }
                        }
                    }
                    catch(ArgumentException) { /* optional damaged picture */ }
                    catch(System.Runtime.InteropServices.ExternalException) { /* optional picture */ }
                }
                string creditsFile = Path.Combine(artworkRoot, "credits.json");
                if (File.Exists(Data.IoPath(creditsFile)) &&
                    new FileInfo(Data.IoPath(creditsFile)).Length<=8192)
                {
                    try
                    {
                        var credits=Data.Read<Campaign>(creditsFile);
                        if(credits!=null)
                        {
                            if (!String.IsNullOrWhiteSpace(credits.sourceAuthor)) item.sourceAuthor=credits.sourceAuthor.Trim();
                            if (!String.IsNullOrWhiteSpace(credits.translator)) item.translator=credits.translator.Trim();
                            if (DistributionPolicy.Https(credits.creatorUrl)) item.creatorUrl=credits.creatorUrl;
                            if (DistributionPolicy.Https(credits.translatorUrl)) item.translatorUrl=credits.translatorUrl;
                            if (!String.IsNullOrWhiteSpace(credits.creatorLabel)) item.creatorLabel=credits.creatorLabel.Trim();
                            if (!String.IsNullOrWhiteSpace(credits.translatorLabel)) item.translatorLabel=credits.translatorLabel.Trim();
                        }
                    }
                    catch(InvalidDataException) { /* optional malformed credits */ }
                    catch(ArgumentException) { /* optional malformed credits */ }
                }
            }
            var metadataRoots=new List<Tuple<string,string>>();
            var metadataSections=new List<Tuple<string,Campaign>>();
            if(inferredMetadata!=null)metadataRoots.Add(Tuple.Create(parent,item.slot));
            foreach(string path in metadata)
            {
                try
                {
                    using(var reader=new StreamReader(Data.IoPath(path),Encoding.UTF8))
                    {
                        var section=ReadMetadata(reader);
                        metadataSections.Add(Tuple.Create(path,section));
                    }
                }
                catch(InvalidDataException) { /* other embedded metadata is data */ }
            }
            var companionMetadata=new HashSet<string>(metadataSections.Where(section=>
                CompanionModsMetadata(section.Item1,section.Item2,metadataSections))
                .Select(section=>section.Item1),StringComparer.OrdinalIgnoreCase);
            foreach(var section in metadataSections)
                if(!companionMetadata.Contains(section.Item1))
                    metadataRoots.Add(Tuple.Create(Path.GetDirectoryName(section.Item1),section.Item2.slot));
            var destinations = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var payloadDigests = prepared==null?directPayloadDigests:new List<PayloadFileDigest>();
            if(prepared==null)
            {
                // No second payload scan/copy for normal archives. The
                // publication inventory still verifies both outputs and
                // rejects extra, missing, substituted or altered objects.
                if(payloadDigests.Count!=payloadFiles.Length)
                    throw new IOException("압축 해제 자료 목록이 달라졌습니다.");
                item.files.AddRange(directDeployment);
            }
            else
            {
            int mappedFiles=0;long lastMappingProgress=0;
            if(progress!=null)progress(new WorkProgress("캠페인 파일 검증·등록 중",0,payloadFiles.Length));
            foreach (string file in payloadFiles)
            {
                string relative=Data.DisplayPath(file).Substring(Data.DisplayPath(payload).TrimEnd('\\').Length+1).Replace('/','\\');
                string source=file;
                string target=companionMetadata.Contains(file)?null:CcmImportTarget(file,payload,metadataRoots);
                // Unlike the old whitelist, arbitrary extra readmes, license
                // files and tooling can be stored in the ZIP without being
                // deployed to an unsafe game directory.
                string previous=null,destination=null;
                bool duplicate=false;
                if(target!=null)
                {
                    target=Data.NormalizeCcmZipRelative(target);
                    duplicate=destinations.TryGetValue(target,out previous);
                    if(!duplicate)destination=Path.Combine(stage,"deploy",target);
                }
                var fact=DigestImportPayload(source,relative,destination,importBuffer,importScope);
                payloadDigests.Add(fact);
                mappedFiles++;
                long mappingNow=System.Diagnostics.Stopwatch.GetTimestamp();
                if(progress!=null&&(mappedFiles==payloadFiles.Length||mappingNow-lastMappingProgress>=System.Diagnostics.Stopwatch.Frequency/2))
                {
                    lastMappingProgress=mappingNow;
                    progress(new WorkProgress("캠페인 파일 검증·등록 중",mappedFiles,payloadFiles.Length){
                        detail=Path.GetFileName(file)});
                }
                if(target==null)continue;
                if(duplicate)
                {
                    if(previous==fact.sha256)continue; // byte-identical duplicates
                    throw new InvalidDataException("다른 내용의 파일이 같은 게임 경로를 차지합니다: "+target);
                }
                destinations.Add(target,fact.sha256);
                item.files.Add(new OwnedFile { path = target, hash = fact.sha256 });
            }
            }
            string payloadManifest = Path.Combine(stage, "payload-manifest.json");
            if(prepared!=null)
            {
                // The destination index already contains the accepted payload hashes.
                if(item.files.Count!=prepared.Package.GameFiles.Count)
                    throw new InvalidDataException("기본 캠페인 델타 설치 경로 또는 SHA-256 불일치");
                foreach(var member in prepared.Package.GameFiles)
                {
                    string actual;
                    if(!destinations.TryGetValue(member.GamePath.Replace('/','\\'),out actual)||actual!=prepared.Hash(member))
                        throw new InvalidDataException("기본 캠페인 델타 설치 경로 또는 SHA-256 불일치");
                }
            }
            byte[] payloadManifestBytes=IdentityBytes(payloadDigests);
            WriteOwnedImportBytes(importScope,payloadManifest,payloadManifestBytes);
            item.payloadManifestHash=ImportBytesSha(payloadManifestBytes);
            byte[] ownedManifestBytes=IdentityBytes(item);
            WriteOwnedImportBytes(importScope,Path.Combine(stage,"manifest.json"),ownedManifestBytes);
            // Extraction is private and may be lengthy. Serialize only
            // publication and rollback with removal/identity operations,
            // then capture the actual predecessor, not the manifest from
            // the start of extraction.
            using(var gate=CcmTransitionGate.Enter(Root))
            {
                if(HasPendingVanillaOperation&&Directory.Exists(Data.IoPath(RecoveryQuarantineCampaignFolder(id))))
                    throw new IOException("가져오는 도중 캠페인이 복구 격리되었습니다.");
                if(reinstall==null&&(Directory.Exists(Data.IoPath(final))||File.Exists(Data.IoPath(final))))
                    throw new IOException("같은 ZIP이 이미 다른 작업에서 등록되었습니다. 기존 버전은 그대로입니다.");
                sourceParents.Verify();
                importScope.RequireRecordedTree(true,progress);
                string stageIdentity=Storage.InstallDirectoryIdentity(stage);
                byte[] nextManifest=ownedManifestBytes;
                string indexPath=Path.Combine(Root,"source-zips.json");
                byte[] beforeIndex=ReadImportFile(indexPath);
                byte[] nextIndex=BuildImportIndex(beforeIndex,item,zipPath,sourceZip.Length,prepared!=null);
                string replacedIdentity=null;
                if(reinstall!=null)
                {
                    if((!Data.SameState(Installed(id),reinstall)&&!Data.SameState(FindVersion(id,versionKey),reinstall))||HasAnyTransitionRecovery)
                        throw new IOException("재설치 대상 또는 적용 상태가 변경되었습니다.");
                    if(Data.CheckedAttributes(final).HasValue)
                    {
                        replacedIdentity=Storage.InstallDirectoryIdentity(final);
                        CheckLocks(final);
                    }
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                    if(replaceBroken!=null)
                    {
                        if(replaceBroken.active!=id)throw new IOException("재설치할 캠페인이 변경되었습니다.");
                        DiscardBrokenApplication(replaceBroken,progress);
                    }
                    else if(IsVanillaCcmActive)
                    {
                        using(var gameGate=CcmTransitionGate.Enter(Root,Current().gameRoot,false,true))
                        {
                            RemoveVanillaCampaign(id,versionKey,false);
                            gameGate.MarkVerifiedCommit();
                        }
                    }
                    else if(Current().active==id&&Current().versionKey==versionKey)RestoreBase(progress);
                    if(progress!=null)progress(new WorkProgress("검증 완료 · 기존 설치 교체 중"));
                }
                var record=BeginImportPublication(stage,item,manifest,nextManifest,beforeIndex,nextIndex,replacedIdentity,stageIdentity);
                publicationStarted=true;
                importScope.Dispose();
                try
                {
                    Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(final)));
                    Storage.RequireInstallDirectoryIdentity(stage,stageIdentity);
                    if(replacedIdentity!=null)
                        Storage.MoveOwnedInstallDirectory(final,Data.Under(Root,ImportPublicationName+"\\replaced-version"),replacedIdentity);
                    PublishImportDirectory(stage,final);
                    Storage.RequireInstallDirectoryIdentity(final,stageIdentity);
                    PublishImportFile(manifest,nextManifest,record.beforeManifestSha,
                        Path.Combine(Root,ImportPublicationName,"manifest-displaced.json"));
                    if(record.beforeIndexSha!=record.nextIndexSha)
                        PublishImportFile(indexPath,nextIndex,record.beforeIndexSha,
                            Path.Combine(Root,ImportPublicationName,"index-displaced.json"));
                    RequireImportSha(manifest,record.manifestSha);
                    RequireImportSha(indexPath,record.nextIndexSha);
                    RequireImportSha(Path.Combine(final,"manifest.json"),record.manifestSha);
                    if(replacedIdentity!=null)
                        WriteImportNew(Data.Under(Root,ImportPublicationName+"\\replacement-confirmed"),Encoding.UTF8.GetBytes(record.token));
                    RetireImportPublication(Root,record,true);
                    gate.MarkVerifiedCommit();
                    RecycleReplacedVersion(record);
                    return item;
                }
                catch(Exception original)
                {
                    try{RecoverImportPublicationCore(Root);}
                    catch(Exception recovery)
                    {throw new IOException("ZIP 등록 복구를 완료하지 못했습니다. 원본과 보류 기록을 보존합니다.",new AggregateException(original,recovery));}
                    if(quickReinstall&&!HasPendingImportPublication(Root)&&
                        Directory.Exists(Data.IoPath(Data.Under(Root,"import-committed-"+record.token)))&&
                        Storage.InstallDirectoryIdentity(final)==stageIdentity&&
                        ImportFileSha(manifest)==record.manifestSha&&ImportFileSha(indexPath)==record.nextIndexSha)
                    {
                        gate.MarkVerifiedCommit();RecycleReplacedVersion(record);return item;
                    }
                    throw;
                }
            }
            }
            catch
            {
                if(!publicationStarted&&!HasPendingImportPublication(Root))
                {
                    try{importScope.Cleanup();}
                    catch(IOException error){Console.Error.WriteLine("Import work cleanup retained: "+error.Message);}
                    catch(UnauthorizedAccessException error){Console.Error.WriteLine("Import work cleanup retained: "+error.Message);}
                    catch(InvalidDataException error){Console.Error.WriteLine("Import work cleanup retained: "+error.Message);}
                }
                throw;
            }
            }
            }
        }
        const string ImportPublicationName="import-publication.pending";
        void RecycleReplacedVersion(ImportPublicationRecord record)
        {
            if(record.replacedIdentity==null)return;
            string old=Data.Under(Root,"import-committed-"+record.token+"\\replaced-version");
            try
            {
                var receipt=BulkCleanupJournal.Begin(BulkCleanupJournal.StorageFolder(Root),new {
                    kind="campaign-reinstall",campaignId=record.id,versionKey=record.versionKey});
                RecycleApprovedDirectory(old,record.replacedIdentity,receipt);
                receipt.Record("complete");
            }
            catch(Exception error){Console.Error.WriteLine("재설치 완료 · 이전 설치 정리 보류: "+old+" "+error.Message);}
        }
        sealed class ImportPublicationRecord
        {
            public int schema {get;set;}
            public string token {get;set;}
            public string id {get;set;}
            public string versionKey {get;set;}
            public string manifestSha {get;set;}
            public string beforeManifestSha {get;set;}
            public string beforeIndexSha {get;set;}
            public string nextIndexSha {get;set;}
            public string replacedIdentity {get;set;}
            public string stageIdentity {get;set;}
            public bool requireConfirmation {get;set;}
        }
        static bool ImportSha(string value)
        {return System.Text.RegularExpressions.Regex.IsMatch(value??"",@"\A[0-9a-f]{64}\z");}
        static string ImportBytesSha(byte[] bytes)
        {
            if(bytes==null)return null;
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static byte[] ReadImportFile(string file)
        {
            CcmSaveArchive.NoLinks(file);
            if(!Data.CheckedAttributes(file).HasValue)return null;
            return Data.ReadRecordBytes(file);
        }
        static string ImportFileSha(string file)
        {
            CcmSaveArchive.NoLinks(file);
            return Data.CheckedAttributes(file).HasValue?Data.Hash(file):null;
        }
        static void RequireImportSha(string file,string expected)
        {
            if(ImportFileSha(file)!=expected)
                throw new IOException("ZIP 등록 파일 확인값이 달라 보존합니다: "+file);
        }
        static void WriteImportNew(string path,byte[] bytes)
        {
            CcmSaveArchive.NoLinks(path);
            using(var file=new FileStream(Data.IoPath(path),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {file.Write(bytes,0,bytes.Length);file.Flush(true);}
        }
        static byte[] BuildImportIndex(byte[] before,Campaign item,string zip,long bytes,bool protectedInput=false)
        {
            zip=Path.GetFullPath(zip);
            if(!String.Equals(Path.GetExtension(zip),".zip",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("등록 ZIP의 확장자가 올바르지 않습니다.");
            var sources=before==null?new List<RegisteredZip>():
                Data.Json.Deserialize<List<RegisteredZip>>(Encoding.UTF8.GetString(before).TrimStart('\uFEFF'));
            if(sources==null||sources.Any(s=>s==null))throw new InvalidDataException("ZIP 원장이 올바르지 않습니다.");
            var matching=sources.Where(s=>s.campaignId==item.id&&s.hash==item.versionKey&&
                String.Equals(s.path,zip,StringComparison.OrdinalIgnoreCase)).ToList();
            if(matching.Count==0)sources.Add(new RegisteredZip{campaignId=item.id,hash=item.versionKey,path=zip,bytes=bytes,protectedInput=protectedInput});
            else if(matching.All(s=>s.bytes==bytes&&(!protectedInput||s.protectedInput)))return before;
            else foreach(var source in matching){source.bytes=bytes;source.protectedInput|=protectedInput;}
            return new UTF8Encoding(false).GetBytes(Data.Json.Serialize(sources));
        }
        internal static bool HasPendingImportPublication(string root)
        {return Data.CheckedAttributes(Path.Combine(root,ImportPublicationName)).HasValue;}
        internal static bool HasPendingLibraryPublication(string root)
        {return HasPendingImportPublication(root)||HasPendingIdentitySplit(root);}
        void EnsureImportPublicationSettled()
        {
            if(HasPendingLibraryPublication(Root))
                using(CcmTransitionGate.Enter(Root)){}
        }
        ImportPublicationRecord BeginImportPublication(string stage,Campaign item,string manifest,
            byte[] nextManifest,byte[] beforeIndex,byte[] nextIndex,string replacedIdentity=null,string stageIdentity=null)
        {
            string token=Path.GetFileName(stage).Substring("import-".Length);
            byte[] beforeManifest=ReadImportFile(manifest);
            var record=new ImportPublicationRecord{schema=replacedIdentity==null?1:2,token=token,id=item.id,versionKey=item.versionKey,
                manifestSha=ImportBytesSha(nextManifest),beforeManifestSha=ImportBytesSha(beforeManifest),
                beforeIndexSha=ImportBytesSha(beforeIndex),nextIndexSha=ImportBytesSha(nextIndex),
                replacedIdentity=replacedIdentity,stageIdentity=replacedIdentity==null?null:stageIdentity,
                requireConfirmation=replacedIdentity!=null};
            string preparation=Path.Combine(Root,"import-publication-prepare-"+token);
            string pending=Path.Combine(Root,ImportPublicationName);
            CcmSaveArchive.NoLinks(preparation);CcmSaveArchive.NoLinks(pending);
            if(Data.CheckedAttributes(preparation).HasValue||Data.CheckedAttributes(pending).HasValue)
                throw new IOException("이전 ZIP 등록 준비 기록을 덮어쓰지 않습니다.");
            Directory.CreateDirectory(Data.IoPath(preparation));
            WriteImportNew(Path.Combine(preparation,"next-manifest.json"),nextManifest);
            WriteImportNew(Path.Combine(preparation,"next-index.json"),nextIndex);
            if(beforeManifest!=null)WriteImportNew(Path.Combine(preparation,"before-manifest.json"),beforeManifest);
            if(beforeIndex!=null)WriteImportNew(Path.Combine(preparation,"before-index.json"),beforeIndex);
            WriteImportNew(Path.Combine(preparation,"record.json"),new UTF8Encoding(false).GetBytes(Data.Json.Serialize(record)));
            Data.MoveDirectoryWithRetry(preparation,pending);
            return record;
        }
        static void PublishImportFile(string path,byte[] bytes,string expected,string displaced)
        {
            RequireImportSha(path,expected);
            CcmSaveArchive.NoLinks(displaced);
            if(Data.CheckedAttributes(displaced).HasValue)
                throw new IOException("기존 ZIP 등록 복구 자료를 덮어쓰지 않습니다.");
            string temporary=displaced+"."+Guid.NewGuid().ToString("N")+".tmp";
            WriteImportNew(temporary,bytes);
            RequireImportSha(path,expected);
            if(expected==null)File.Move(Data.IoPath(temporary),Data.IoPath(path));
            else
            {
                File.Replace(Data.IoPath(temporary),Data.IoPath(path),Data.IoPath(displaced));
                RequireImportSha(displaced,expected);
            }
        }
        static void RetireImportPublication(string root,ImportPublicationRecord record,bool committed)
        {
            string pending=Path.Combine(root,ImportPublicationName);
            string archive=Path.Combine(root,(committed?"import-committed-":"import-recovered-")+record.token);
            CcmSaveArchive.NoLinks(archive);
            Data.MoveDirectoryWithRetry(pending,archive);
        }
        internal static void RecoverImportPublicationCore(string root)
        {
            string pending=Path.Combine(root,ImportPublicationName);
            if(!HasPendingImportPublication(root))return;
            CcmSaveArchive.NoLinks(pending);
            CheckRemovalTree(pending);
            var record=Data.Read<ImportPublicationRecord>(Path.Combine(pending,"record.json"));
            if(record==null||(record.schema!=1&&record.schema!=2)||
                (record.schema==2&&(String.IsNullOrWhiteSpace(record.replacedIdentity)||String.IsNullOrWhiteSpace(record.stageIdentity)||
                    record.replacedIdentity==record.stageIdentity))||
                (record.schema==1&&(record.replacedIdentity!=null||record.stageIdentity!=null))||
                !System.Text.RegularExpressions.Regex.IsMatch(record.token??"",@"\A[0-9a-f]{32}\z")||
                !ImportSha(record.versionKey)||!ImportSha(record.manifestSha)||!ImportSha(record.nextIndexSha)||
                (record.beforeManifestSha!=null&&!ImportSha(record.beforeManifestSha))||
                (record.beforeIndexSha!=null&&!ImportSha(record.beforeIndexSha)))
                throw new InvalidDataException("ZIP 등록 보류 기록이 올바르지 않습니다.");
            string manifest=Data.Under(root,"packages\\"+Id(record.id)+"\\manifest.json");
            string final=Data.Under(root,"packages\\"+record.id+"\\versions\\"+record.versionKey);
            string stage=Data.Under(root,"import-"+record.token);
            string isolated=Data.Under(pending,"uncommitted-version");
            string index=Path.Combine(root,"source-zips.json");
            string oldManifest=Path.Combine(pending,"before-manifest.json");
            string nextManifest=Path.Combine(pending,"next-manifest.json");
            RequireImportSha(oldManifest,record.beforeManifestSha);
            RequireImportSha(nextManifest,record.manifestSha);
            RequireImportSha(Path.Combine(pending,"before-index.json"),record.beforeIndexSha);
            RequireImportSha(Path.Combine(pending,"next-index.json"),record.nextIndexSha);
            // File.Replace retains the exact displaced bytes. A competing
            // non-Hangar writer may have replaced a registry after our
            // preflight; never overwrite its version during recovery.
            string displacedManifest=Path.Combine(pending,"manifest-displaced.json");
            string displacedIndex=Path.Combine(pending,"index-displaced.json");
            string rollbackManifest=Path.Combine(pending,"rollback-manifest.json");
            if(Data.CheckedAttributes(displacedManifest).HasValue)
                RequireImportSha(displacedManifest,record.beforeManifestSha);
            if(Data.CheckedAttributes(displacedIndex).HasValue)
                RequireImportSha(displacedIndex,record.beforeIndexSha);
            if(Data.CheckedAttributes(rollbackManifest).HasValue)
                RequireImportSha(rollbackManifest,record.manifestSha);
            var item=Data.Read<Campaign>(nextManifest);
            if(item==null||item.id!=record.id||item.versionKey!=record.versionKey||!ImportSha(item.payloadManifestHash))
                throw new InvalidDataException("ZIP 등록의 캠페인 소유 기록이 다릅니다.");
            string currentManifest=ImportFileSha(manifest),currentIndex=ImportFileSha(index);
            if((currentManifest!=record.beforeManifestSha&&currentManifest!=record.manifestSha)||
                (currentIndex!=record.beforeIndexSha&&currentIndex!=record.nextIndexSha))
                throw new IOException("ZIP 등록 이후 외부에서 변경된 원장입니다. 어느 파일도 변경하지 않습니다.");
            string replaced=Data.Under(pending,"replaced-version");
            bool oldAtFinal=false,oldAtBackup=false;
            if(record.schema==2)
            {
                oldAtFinal=Data.CheckedAttributes(final).HasValue&&Storage.InstallDirectoryIdentity(final)==record.replacedIdentity;
                oldAtBackup=Data.CheckedAttributes(replaced).HasValue&&Storage.InstallDirectoryIdentity(replaced)==record.replacedIdentity;
                if(oldAtFinal==oldAtBackup||(Data.CheckedAttributes(replaced).HasValue&&!oldAtBackup))
                    throw new IOException("재설치의 기존 보관 폴더가 없거나 변경됐습니다. 자료를 보존합니다.");
            }
            string[] folders=new[]{stage,final,isolated}.Where(p=>!(p==final&&oldAtFinal)&&Data.CheckedAttributes(p).HasValue).ToArray();
            if(folders.Length!=1)throw new IOException("ZIP 등록의 작업 폴더가 없거나 중복됩니다. 보존합니다.");
            string owned=folders[0];
            if(record.schema==2)Storage.RequireInstallDirectoryIdentity(owned,record.stageIdentity);
            CcmSaveArchive.NoLinks(owned);CheckRemovalTree(owned);
            RequireImportSha(Path.Combine(owned,"manifest.json"),record.manifestSha);
            // On restart, validate actual bytes, not only the manifest. No
            // recursive deletion of either changed or original data.
            new Library(root,false).VerifyStoredVersionForRemoval(item,owned);
            bool confirmed=!record.requireConfirmation||
                ImportFileSha(Data.Under(pending,"replacement-confirmed"))==ImportBytesSha(Encoding.UTF8.GetBytes(record.token));
            if(confirmed&&owned==final&&currentManifest==record.manifestSha&&currentIndex==record.nextIndexSha&&
                (record.schema==1||oldAtBackup))
            {
                RetireImportPublication(root,record,true);return;
            }
            if(currentIndex!=record.beforeIndexSha)
            {
                if(record.schema!=2||confirmed||!oldAtBackup||owned!=final||currentManifest!=record.manifestSha)
                    throw new IOException("ZIP 등록 원장만 새 상태입니다. 임의 되돌리지 않고 보존합니다.");
                var displaced=Data.Under(pending,"rollback-index.json");
                if(record.beforeIndexSha==null)
                {
                    RequireImportSha(index,record.nextIndexSha);
                    File.Move(Data.IoPath(index),Data.IoPath(displaced));
                    RequireImportSha(displaced,record.nextIndexSha);
                }
                else PublishImportFile(index,ReadImportFile(Path.Combine(pending,"before-index.json")),record.nextIndexSha,displaced);
            }
            if(currentManifest!=record.beforeManifestSha)
            {
                string displaced=Path.Combine(pending,"rollback-manifest.json");
                if(record.beforeManifestSha==null)
                {
                    RequireImportSha(manifest,record.manifestSha);
                    CcmSaveArchive.NoLinks(displaced);
                    File.Move(Data.IoPath(manifest),Data.IoPath(displaced));
                    RequireImportSha(displaced,record.manifestSha);
                }
                else PublishImportFile(manifest,ReadImportFile(oldManifest),record.manifestSha,displaced);
            }
            RequireImportSha(manifest,record.beforeManifestSha);
            RequireImportSha(index,record.beforeIndexSha);
            if(owned!=isolated)
            {
                if(record.schema==2)Storage.MoveOwnedInstallDirectory(owned,isolated,record.stageIdentity);
                else Data.MoveDirectoryWithRetry(owned,isolated);
            }
            if(record.schema==2&&oldAtBackup)
                Storage.MoveOwnedInstallDirectory(replaced,final,record.replacedIdentity);
            if(record.schema==2)Storage.RequireInstallDirectoryIdentity(final,record.replacedIdentity);
            RetireImportPublication(root,record,false);
        }
        // Antivirus/on-access scanners and ordinary preview/file readers can
        // briefly hold a handle inside our own import staging directory.
        // On Windows the atomic Directory.Move then reports Access Denied even
        // though the account has write permission. Retry ONLY that bounded
        // transient rename; do not grant permissions, redirect the library,
        // or delete a pre-existing destination.
        internal static void PublishImportDirectory(string stage, string final)
        {
            Data.MoveDirectoryWithRetry(stage, final);
        }
        internal static string Target(string gameRoot, string relative)
        {return ResolveTarget(gameRoot,relative,false);}
        static string ResolveTarget(string gameRoot,string relative,bool observedKeyOnly)
        {
            if (!(relative.StartsWith(@"Maps\Campaign\", StringComparison.OrdinalIgnoreCase) ||
                  relative.StartsWith(@"Mods\", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("캠페인·모드 폴더 외의 경로는 변경하지 않습니다.");
            string target = observedKeyOnly?Data.ObservedPathKey(gameRoot,relative):Data.Under(gameRoot, relative);
            string normalized = target.Substring(Path.GetFullPath(gameRoot).TrimEnd('\\').Length + 1);
            if (!(normalized.StartsWith(@"Maps\Campaign\", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith(@"Mods\", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("캠페인·모드 폴더 외의 경로는 변경하지 않습니다.");
            return target;
        }
        internal static List<string> ApplicationDirectories(Campaign campaign, string gameRoot, bool mods)
        {
            string prefix = mods ? @"Mods\" : @"Maps\Campaign\";
            return (campaign.files ?? new List<OwnedFile>())
                .Where(file => file.path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(file => Container(file.path)).Distinct(StringComparer.Ordinal)
                .Select(container => Path.GetDirectoryName(Target(gameRoot, container)))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        const string ActiveAbsent="absent";
        const string ActiveBeforeBackup="active-state-before.bin";
        internal static MoveJournalWriter.JournalProof OptionalStateProof(string path)
        {
            CcmSaveArchive.NoLinks(path);
            return Data.CheckedAttributes(path).HasValue?MoveJournalWriter.ReadProof(path):null;
        }
        static string StateProofSha(MoveJournalWriter.JournalProof proof)
        {return proof==null?ActiveAbsent:proof.sha;}
        static void RequireStateRestoreAccess(string path,string expectedSha)
        {
            if(expectedSha!=null&&StateProofSha(OptionalStateProof(path))==expectedSha)return;
            Storage.RequirePublicationAccess(path);
        }
        State CaptureActiveState(out MoveJournalWriter.JournalProof proof,out byte[] bytes)
        {
            proof=OptionalStateProof(statePath);bytes=null;
            if(proof==null)return new State();
            using(var parents=new VerifiedRecycle.ParentPins(statePath))
            using(var file=new FileStream(Data.IoPath(statePath),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var copy=new MemoryStream())
            {
                if(BulkCleanup.FileIdentity(file)!=proof.identity)throw new IOException("Active state changed while opening.");
                file.CopyTo(copy);bytes=copy.ToArray();parents.Verify();
                if(ImportBytesSha(bytes)!=proof.sha)throw new IOException("Active state changed while reading.");
            }
            return IdentityModel<State>(bytes);
        }
        static void AttachActiveBefore(Journal journal,MoveJournalWriter.JournalProof proof,byte[] bytes)
        {
            journal.activeBeforeSha256=StateProofSha(proof);
            journal.activeBeforeIdentity=proof==null?null:proof.identity;
            journal.activeBeforeBytes=bytes;
        }
        internal static void WriteActiveBeforeBackup(Storage.InstallWorkScope scope,Journal journal)
        {
            if(journal.activeBeforeSha256==null||journal.activeBeforeSha256==ActiveAbsent)return;
            if(ImportBytesSha(journal.activeBeforeBytes)!=journal.activeBeforeSha256)
                throw new IOException("Missing exact active-state predecessor.");
            WriteOwnedImportBytes(scope,Data.Under(scope.Root,ActiveBeforeBackup),journal.activeBeforeBytes);
        }
        void RequireActiveBefore(Journal journal)
        {
            var current=OptionalStateProof(statePath);
            if(StateProofSha(current)!=journal.activeBeforeSha256||
                (current!=null&&current.identity!=journal.activeBeforeIdentity))
                throw new IOException("Active state changed outside this transition; preserved.");
        }
        internal static void RequireOptionalStateProof(string path,MoveJournalWriter.JournalProof expected)
        {
            var now=OptionalStateProof(path);
            if(expected==null){if(now!=null)throw new IOException("An outside active state appeared.");}
            else if(now==null)throw new IOException("The prior active state disappeared.");
            else MoveJournalWriter.RequireProof(now,expected);
        }
        // Capture the bytes and their physical proof from one pinned read.
        // Callers performing read/modify/write must publish against this proof,
        // not a fresh snapshot taken after an external change.
        internal static byte[] ReadProtectedStateBytes(string path,long maximum,out MoveJournalWriter.JournalProof proof)
        {
            proof=null;
            CcmSaveArchive.NoLinks(path);
            if(!Data.CheckedAttributes(path).HasValue)return null;
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var copy=new MemoryStream())
            {
                if(stream.Length>maximum)throw new InvalidDataException("Protected state exceeds its size limit.");
                string identity=BulkCleanup.FileIdentity(stream);
                stream.CopyTo(copy);
                byte[] bytes=copy.ToArray();
                parents.Verify();
                proof=new MoveJournalWriter.JournalProof{identity=identity,sha=ImportBytesSha(bytes)};
                return bytes;
            }
        }
        // Opt-in for managed records whose predecessor is part of the
        // operation's approval. Do not change the semantics of Data.Write.
        internal static T ReadBoundJson<T>(string path,long maximum,out MoveJournalWriter.JournalProof proof)
        {
            byte[] bytes=ReadProtectedStateBytes(path,maximum,out proof);
            return bytes==null?default(T):IdentityModel<T>(bytes);
        }
        internal static MoveJournalWriter.JournalProof WriteBoundJson(string path,object value,
            MoveJournalWriter.JournalProof predecessor)
        {
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(path)));
            return PublishProtectedStateBytes(path,IdentityBytes(value),predecessor);
        }
        void PublishActiveBytes(byte[] bytes,MoveJournalWriter.JournalProof expected,bool retainPredecessor=false)
        {
            if(vanillaStateTracking)RequireVanillaStatePair();
            PublishProtectedStateBytes(statePath,bytes,expected,retainPredecessor);
            if(vanillaStateTracking)
            {
                vanillaTrackedActive=OptionalStateProof(statePath);
                if(StateProofSha(vanillaTrackedActive)!=ImportBytesSha(bytes))
                    throw new IOException("CCM active state changed after publication.");
            }
        }
        internal static MoveJournalWriter.JournalProof PublishProtectedStateBytes(string target,byte[] bytes,MoveJournalWriter.JournalProof expected,bool retainPredecessor=false)
        {
            return PublishProtectedStateWithIntent(target,identity=>bytes,expected,null,retainPredecessor,true);
        }
        // A transaction can persist the staging object's identity before the
        // rename. Self-identifying journals serialize the open staging identity.
        // Existing protected-state callers retain their original no-op behavior.
        internal static MoveJournalWriter.JournalProof PublishProtectedStateWithIntent(string target,
            Func<string,byte[]> makeBytes,MoveJournalWriter.JournalProof expected,
            Action<MoveJournalWriter.JournalProof> beforePublish,bool retainPredecessor=false,bool fixedBytes=false)
        {
            RequireOptionalStateProof(target,expected);
            byte[] bytes=fixedBytes?makeBytes(null):null;
            if(fixedBytes&&expected!=null&&expected.sha==ImportBytesSha(bytes))
            {
                if(beforePublish!=null)beforePublish(expected);
                RequireOptionalStateProof(target,expected);
                return expected;
            }
            string temp=target+".publish-"+Guid.NewGuid().ToString("N")+".tmp";
            string displaced=target+".previous-"+Guid.NewGuid().ToString("N");
            using(var parents=new VerifiedRecycle.ParentPins(target))
            {
                if(expected==null)
                {
                    CcmSaveArchive.NoLinks(temp);
                    MoveJournalWriter.JournalProof created;
                    using(var output=BulkCleanup.CreateDownloadStaging(temp))
                    {
                        bool publishedNew=false;
                        try
                        {
                            if(!fixedBytes)bytes=makeBytes(BulkCleanup.FileIdentity(output));
                            output.Write(bytes,0,bytes.Length);output.Flush(true);
                            output.Position=0;
                            created=new MoveJournalWriter.JournalProof{identity=BulkCleanup.FileIdentity(output),
                                sha=Data.HashOpen(output,System.Threading.CancellationToken.None)};
                            if(created.sha!=ImportBytesSha(bytes))throw new IOException("Staged state verification failed.");
                            if(beforePublish!=null)beforePublish(created);
                            RequireOptionalStateProof(target,null);parents.Verify();
                            BulkCleanup.RenameVerifiedHandle(output,target);
                            publishedNew=true;
                        }
                        finally
                        {
                            if(!publishedNew)try{BulkCleanup.DiscardDownloadStaging(output);}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                    }
                    var actual=MoveJournalWriter.ReadProof(target);
                    MoveJournalWriter.RequireProof(actual,created,true);
                    return actual;
                }
                MoveJournalWriter.JournalProof next;
                CcmSaveArchive.NoLinks(temp);
                using(var output=new FileStream(Data.IoPath(temp),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    if(!fixedBytes)bytes=makeBytes(BulkCleanup.FileIdentity(output));
                    output.Write(bytes,0,bytes.Length);output.Flush(true);
                    next=new MoveJournalWriter.JournalProof{identity=BulkCleanup.FileIdentity(output),sha=ImportBytesSha(bytes)};
                }
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(temp),next);
                if(beforePublish!=null)
                {
                    beforePublish(next);
                    MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(temp),next);
                }
                RequireOptionalStateProof(target,expected);parents.Verify();
                MoveJournalWriter.JournalProof published;
                {
                    if(Data.CheckedAttributes(displaced).HasValue)throw new IOException("Active state predecessor already exists.");
                    File.Replace(Data.IoPath(temp),Data.IoPath(target),Data.IoPath(displaced));
                    var old=MoveJournalWriter.ReadProof(displaced);
                    MoveJournalWriter.RequireProof(old,expected,true);
                    published=MoveJournalWriter.ReadProof(target);
                    MoveJournalWriter.RequireProof(published,next,true);
                    if(!retainPredecessor)
                        try{Storage.DeleteExactInstallFile(displaced,old.sha,old.identity);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                }
                return published;
            }
        }
        void PublishTransitionState(Journal journal,MoveJournalWriter writer,State next,MoveJournalWriter.JournalProof before)
        {
            RequireActiveBefore(journal);
            byte[] bytes=IdentityBytes(next);
            writer.PrepareActiveState(ImportBytesSha(bytes));
            RequireActiveBefore(journal);
            PublishActiveBytes(bytes,before);
            if(StateProofSha(OptionalStateProof(statePath))!=journal.activeAfterSha256)
                throw new IOException("Active state changed after publication.");
        }
        byte[] ValidateActiveRecoveryBackup(Journal journal)
        {
            string path=Data.Under(transaction,ActiveBeforeBackup);
            if(journal.activeBeforeSha256==ActiveAbsent)
            {
                if(journal.activeBeforeIdentity!=null||Data.CheckedAttributes(path).HasValue||
                    !Data.SameState(journal.before,new State()))
                    throw new IOException("Invalid absent active-state predecessor.");
                return null;
            }
            if(journal.activeBeforeSha256==null)return null;
            var proof=MoveJournalWriter.ReadProof(path);
            byte[] bytes=ReadImportFile(path);
            if(proof.sha!=journal.activeBeforeSha256||ImportBytesSha(bytes)!=proof.sha||
                !Data.SameState(IdentityModel<State>(bytes),journal.before))
                throw new IOException("Active-state predecessor snapshot changed.");
            return bytes;
        }
        MoveJournalWriter.JournalProof RequireKnownRecoveryState(Journal journal)
        {
            var current=OptionalStateProof(statePath);
            string sha=StateProofSha(current);
            if(journal.activeBeforeSha256!=null&&sha!=journal.activeBeforeSha256&&
                (journal.activeAfterSha256==null||sha!=journal.activeAfterSha256))
                throw new IOException("Unknown active state; recovery blocked without overwriting.");
            return current;
        }
        void RestoreTransitionState(Journal journal,byte[] beforeBytes,MoveJournalWriter.JournalProof entry)
        {
            var current=RequireKnownRecoveryState(journal);
            if(journal.activeBeforeSha256==null)
            {
                // Older journals cannot prove a successor. Preserve that
                // exact displaced file and refuse a change during recovery.
                RequireOptionalStateProof(statePath,entry);
                PublishActiveBytes(IdentityBytes(journal.before),entry,true);
                return;
            }
            if(StateProofSha(current)==journal.activeBeforeSha256)return;
            if(journal.activeBeforeSha256==ActiveAbsent)
                Storage.DeleteExactInstallFile(statePath,current.sha,current.identity);
            else
                PublishActiveBytes(beforeBytes,current);
            if(StateProofSha(OptionalStateProof(statePath))!=journal.activeBeforeSha256)
                throw new IOException("Prior active state was not restored exactly.");
        }

        const string MoveRecoveryOriginalName="journal-recovery-original.json";
        static T ReadRecoveryRecord<T>(string path,out string sha)
        {
            CcmSaveArchive.NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(stream);
                sha=Data.HashOpen(stream,System.Threading.CancellationToken.None);
                parents.Verify();
                stream.Position=0;
                using(var reader=new StreamReader(stream,Encoding.UTF8))
                    return Data.Json.Deserialize<T>(reader.ReadToEnd());
            }
        }
        static void PreserveMoveRecoveryOriginal(string path,string original,string expectedSha)
        {
            CopyVerifiedRecoveryNode(path,original,new OwnedFile{hash=expectedSha});
        }
        static Journal PendingMovePrefix(Journal journal,int count)
        {
            return new Journal{gameRoot=journal.gameRoot,before=journal.before,paths=journal.paths,
                existed=journal.existed,snapshots=journal.snapshots,
                moves=journal.moves.Take(count).ToList(),committed=journal.committed,
                activeBeforeSha256=journal.activeBeforeSha256,activeBeforeIdentity=journal.activeBeforeIdentity,
                activeAfterSha256=journal.activeAfterSha256};
        }
        static void WriteMoveRecoveryCheckpoint(string path,MoveRecoveryJournal journal,ref string previousSha)
        {
            // Record the completed inverse BEFORE the next inverse can reuse
            // the same path. A failure before replacement leaves the current
            // inverse replayable. Keep every original record separately.
            var prior=MoveJournalWriter.ReadProof(path);
            if(!String.Equals(prior.sha,previousSha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("복구 진행 기록이 외부에서 변경되었습니다. 원본을 보존합니다.");
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            string displaced=path+".recovery-previous-"+Guid.NewGuid().ToString("N");
            string json=Data.Json.Serialize(journal);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            {
                using(var stream=new FileStream(Data.IoPath(temp),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    using(var writer=new StreamWriter(stream,new UTF8Encoding(false),4096,true))
                    {writer.Write(json);writer.Flush();}
                    stream.Flush(true);
                }
                var next=MoveJournalWriter.ReadProof(temp);
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(path),prior);
                parents.Verify();
                if(Data.CheckedAttributes(displaced).HasValue)
                    throw new IOException("이전 복구 진행 기록의 보존 위치가 이미 존재합니다.");
                File.Replace(Data.IoPath(temp),Data.IoPath(path),Data.IoPath(displaced));
                var old=MoveJournalWriter.ReadProof(displaced);
                MoveJournalWriter.RequireProof(old,prior,true);
                var current=MoveJournalWriter.ReadProof(path);
                MoveJournalWriter.RequireProof(current,next,true);
                previousSha=current.sha;
                // Only the exact verified predecessor may be retired.
                try{Storage.DeleteExactInstallFile(displaced,old.sha,old.identity);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        void MoveRecoveryBoundary(string stage,int remaining)
        {
        }
        // The explicit recovery action may preserve divergent bytes, but
        // must never treat an arbitrary storage path as a deployment target.
        // Restrict this stronger authority to the exact journal containers.
        string PreservingMoveRelative(Journal journal,string path,HashSet<string> paths=null)
        {
            string full=CanonicalMovePath(path);
            string gamePrefix=Path.GetFullPath(journal.gameRoot).TrimEnd('\\')+"\\";
            string rootPrefix=Root.TrimEnd('\\')+"\\";
            string relative;
            if(full.StartsWith(rootPrefix,StringComparison.OrdinalIgnoreCase))
            {
                string[] parts=full.Substring(rootPrefix.Length).Split('\\');
                if(parts.Length>=6&&parts[0].Equals("packages",StringComparison.OrdinalIgnoreCase)&&
                    parts[2].Equals("versions",StringComparison.OrdinalIgnoreCase)&&
                    parts[4].Equals("deploy",StringComparison.OrdinalIgnoreCase))
                {
                    Id(parts[1]);Id(parts[3]);
                    relative=String.Join("\\",parts.Skip(5));
                }
                else if(parts.Length>=3&&parts[0].Equals("transaction",StringComparison.OrdinalIgnoreCase)&&
                    new[]{"before","replacement","restore","displaced"}.Contains(parts[1],StringComparer.OrdinalIgnoreCase))
                    relative=String.Join("\\",parts.Skip(2));
                else throw new InvalidDataException("자동 복구 권한 범위를 벗어난 보관 파일입니다: "+full);
            }
            else if(full.StartsWith(gamePrefix,StringComparison.OrdinalIgnoreCase))
                relative=full.Substring(gamePrefix.Length);
            else throw new InvalidDataException("자동 복구 경로가 보관소·게임 폴더 밖입니다.");
            relative=LegacyRecoveryRelative(relative);
            Target(journal.gameRoot,relative);
            if(!(paths!=null?paths.Contains(relative):journal.paths.Contains(relative,StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException("복구 경로가 기록된 캠페인 대상 목록과 다릅니다: "+relative);
            return relative;
        }
        static bool SameRecoveryNode(OwnedFile actual,OwnedFile expected)
        {
            return expected==null?actual.hash==null:
                actual.hash==expected.hash&&actual.directory==expected.directory;
        }
        void PreserveMoveConflict(string path,OwnedFile observed,OwnedFile expected,string journalSha)
        {
            if(observed.hash==null)return;
            CheckLocks(path);
            Storage.RequireTargetMutationAccess(path,false,false,true);
            PreserveLegacyRecoveryNode(path,observed,expected,journalSha);
        }
        // A private, digest-addressed repair copy survives interruption. It
        // is used only after a fresh full shape/hash verification. Unknown
        // files are never promoted merely because they have a familiar name.
        string PrepareMoveRecoverySource(Journal journal,string target,OwnedFile expected,
            IEnumerable<DeploymentMove> moves)
        {
            string relative=PreservingMoveRelative(journal,target);
            string stageRoot=Data.Under(transaction,"move-repair-source");
            string prefix=(expected.directory?"dir-":"file-")+expected.hash+"-";
            CcmSaveArchive.NoLinks(stageRoot);
            if(Directory.Exists(Data.IoPath(stageRoot)))
                foreach(string existing in Data.Entries(stageRoot))
                    if(Path.GetFileName(existing).StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&MatchesNode(existing,expected))
                        return existing;
            var matchingPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var payloadVersions=new Dictionary<string,Campaign>(StringComparer.OrdinalIgnoreCase);
            Action<string> consider=path=>{
                string full=CanonicalMovePath(path);
                if(!String.Equals(PreservingMoveRelative(journal,full),relative,StringComparison.OrdinalIgnoreCase))return;
                matchingPaths.Add(full);
                string rootPrefix=Root.TrimEnd('\\')+"\\";
                if(!full.StartsWith(rootPrefix,StringComparison.OrdinalIgnoreCase))return;
                string[] parts=full.Substring(rootPrefix.Length).Split('\\');
                if(parts.Length>=6&&parts[0].Equals("packages",StringComparison.OrdinalIgnoreCase))
                {
                    string key=parts[1]+"/"+parts[3];
                    if(!payloadVersions.ContainsKey(key))payloadVersions.Add(key,FindVersion(parts[1],parts[3]));
                }
            };
            foreach(var move in moves)
            {
                consider(move.source);consider(move.destination);
            }
            // An interrupted preservation can contain the only surviving
            // exact node, including a completed cross-volume scratch copy.
            string preserved=Data.Under(transaction,"legacy-preserved");
            if(Directory.Exists(Data.IoPath(preserved)))
                foreach(string folder in Data.Entries(preserved))
                {
                    CcmSaveArchive.NoLinks(folder);
                    if(!Directory.Exists(Data.IoPath(folder)))continue;
                    matchingPaths.Add(Data.Under(folder,"object"));
                }
            foreach(var original in journal.before.originals??new List<OwnedFile>())
                if(original!=null&&String.Equals(original.path,relative,StringComparison.OrdinalIgnoreCase)&&
                    original.hash==expected.hash&&original.directory==expected.directory)
                    matchingPaths.Add(OriginalPath(original));
            string originalRoot=Data.Under(Root,"originals-v2");
            if(Directory.Exists(Data.IoPath(originalRoot)))
                foreach(string group in Data.Entries(originalRoot))
                    if(Directory.Exists(Data.IoPath(group)))matchingPaths.Add(Data.Under(group,relative));
            if(!String.IsNullOrWhiteSpace(journal.before.active)&&!String.IsNullOrWhiteSpace(journal.before.versionKey))
            {
                string key=journal.before.active+"/"+journal.before.versionKey;
                if(!payloadVersions.ContainsKey(key))payloadVersions.Add(key,FindVersion(journal.before.active,journal.before.versionKey));
            }
            foreach(string candidate in matchingPaths)
            {
                if(String.Equals(candidate,target,StringComparison.OrdinalIgnoreCase))continue;
                try
                {
                    CcmSaveArchive.NoLinks(candidate);
                    if(!MatchesNode(candidate,expected))continue;
                    string stage=Data.Under(stageRoot,prefix+Guid.NewGuid().ToString("N"));
                    CopyVerifiedRecoveryNode(candidate,stage,expected);
                    return stage;
                }
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is InvalidOperationException||error is UnauthorizedAccessException))throw;
                    Console.Error.WriteLine("Move recovery candidate unavailable: "+candidate+" "+error.Message);
                }
            }
            foreach(var version in payloadVersions.Values.Where(v=>v!=null))
            {
                string stage=Data.Under(stageRoot,prefix+Guid.NewGuid().ToString("N"));
                try
                {
                    if(TryRestoreFromCampaignPayload(version,relative,expected,stage))
                    {VerifyNode(stage,expected);return stage;}
                }
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is InvalidOperationException||error is UnauthorizedAccessException))throw;
                    Console.Error.WriteLine("Move recovery payload unavailable: "+version.id+" "+error.Message);
                }
            }
            // Without verified source bytes there is no safe way to claim
            // the old campaign is restored. Keep the journal and every copy.
            string bundle=Data.Under(transaction,"move-repair-unresolved-"+Guid.NewGuid().ToString("N")+".json");
            WriteRecoveryJsonNew(bundle,new{target,relative,expected,reason="no verified recovery source"});
            throw new VanillaRecoveryManualRequiredException(
                "정상 원본을 확인할 수 없어 현재 파일과 복구 기록을 보존했습니다. 원본 ZIP/보관 자료를 복원한 후 복구를 다시 실행하세요.\n대상: "+target+
                "\n기대 SHA-256: "+expected.hash+"\n복구 자료: "+transaction,target,transaction);
        }
        void VerifyRecoveryNode(string path,OwnedFile node,System.Threading.CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var prior=currentRecoveryStop;
            try{currentRecoveryStop=stop;VerifyNode(path,node);}
            finally{currentRecoveryStop=prior;}
        }
        void RecoverMovePreservingChanges(Journal journal,DeploymentMove move,string journalSha,IEnumerable<DeploymentMove> originalMoves,System.Threading.CancellationToken stop)
        {
            string source=CanonicalMovePath(move.source),destination=CanonicalMovePath(move.destination);
            OwnedFile a,b;
            var prior=currentRecoveryStop;
            try{currentRecoveryStop=stop;a=Node(source,"");b=Node(destination,"");stop.ThrowIfCancellationRequested();}
            finally{currentRecoveryStop=prior;}
            bool sourceMatches=SameRecoveryNode(a,move.node),destinationMatches=SameRecoveryNode(b,move.node);
            if(!sourceMatches&&!destinationMatches)
            {
                string stage=PrepareMoveRecoverySource(journal,source,move.node,originalMoves);
                VerifyNode(stage,move.node);
                PreserveMoveConflict(source,a,move.node,journalSha);
                PreserveMoveConflict(destination,b,move.node,journalSha);
                CopyVerifiedRecoveryNode(stage,source,move.node);
                return;
            }
            if(!sourceMatches&&a.hash!=null)PreserveMoveConflict(source,a,move.node,journalSha);
            if(!destinationMatches&&b.hash!=null)PreserveMoveConflict(destination,b,move.node,journalSha);
            RecoverRecordedNodeWithMover(source,destination,move.node,MoveJournaledNode,RemoveJournaledDuplicate);
        }
        void RepairMoveEndpoint(Journal journal,string path,OwnedFile expected,string journalSha,IEnumerable<DeploymentMove> moves)
        {
            var actual=Node(path,"");
            if(SameRecoveryNode(actual,expected))return;
            currentRecoveryStop.ThrowIfCancellationRequested();
            // Complete conflict preservation as a unit before accepting another cancellation.
            currentRecoveryStop=System.Threading.CancellationToken.None;
            string stage=expected==null?null:PrepareMoveRecoverySource(journal,path,expected,moves);
            PreserveMoveConflict(path,actual,expected,journalSha);
            if(stage!=null)CopyVerifiedRecoveryNode(stage,path,expected);
            // On an unchanged endpoint the first exact digest is already
            // the final verification. After a mutation, verify again.
            if(expected!=null)VerifyNode(path,expected);
            else if(Data.CheckedAttributes(path).HasValue)
                throw new IOException("복구 완료 점검에서 예상하지 못한 파일을 발견했습니다: "+path);
        }
        byte[] PrepareMovePredecessor(Journal journal,string journalSha)
        {
            try{return ValidateActiveRecoveryBackup(journal);}
            catch(Exception error)
            {
                if(!(error is IOException||error is InvalidDataException||error is InvalidOperationException))throw;
                string backup=Data.Under(transaction,ActiveBeforeBackup);
                byte[] bytes=null;
                if(journal.activeBeforeSha256==ActiveAbsent)
                {
                    if(journal.activeBeforeIdentity!=null||!Data.SameState(journal.before,new State()))throw;
                }
                else if(RecoveryDigestValid(new OwnedFile{hash=journal.activeBeforeSha256})&&journal.activeBeforeSha256!=null)
                {
                    // Prefer the exact current predecessor if it survived;
                    // otherwise canonical journal bytes must match the
                    // separately recorded predecessor SHA byte for byte.
                    MoveJournalWriter.JournalProof proof;
                    if(File.Exists(Data.IoPath(statePath)))
                    {
                        bytes=ReadProtectedStateBytes(statePath,128L*1024*1024,out proof);
                        if(proof.sha!=journal.activeBeforeSha256)bytes=null;
                    }
                    if(bytes==null)bytes=IdentityBytes(journal.before);
                    if(ImportBytesSha(bytes)!=journal.activeBeforeSha256||
                        !Data.SameState(IdentityModel<State>(bytes),journal.before))throw;
                }
                else throw;
                var observed=Node(backup,"active-state-before.bin");
                PreserveMoveConflict(backup,observed,new OwnedFile{hash=journal.activeBeforeSha256==ActiveAbsent?null:journal.activeBeforeSha256},journalSha);
                if(bytes!=null)PublishProtectedStateBytes(backup,bytes,null);
                return ValidateActiveRecoveryBackup(journal);
            }
        }
        void RestoreMovePredecessor(Journal journal,byte[] bytes,OwnedFile observed,string journalSha)
        {
            VerifyNode(statePath,observed);
            if(journal.activeBeforeSha256==null)bytes=IdentityBytes(journal.before);
            string expected=bytes==null?null:ImportBytesSha(bytes);
            if(!observed.directory&&observed.hash==expected)return;
            PreserveMoveConflict(statePath,observed,new OwnedFile{hash=expected},journalSha);
            if(bytes!=null)PublishActiveBytes(bytes,null);
            VerifyNode(statePath,new OwnedFile{path="active.json",hash=expected});
        }
        CcmVerifiedMoveHashes recoveryProofs;
        string recoveryProofKey;
        internal int RecoveryReused,RecoveryRead;
        [ThreadStatic] static CcmVerifiedMoveHashes currentRecoveryHashes;
        [ThreadStatic] static System.Threading.CancellationToken currentRecoveryStop;
        string RecoverMoveJournal(string path,MoveRecoveryJournal journal,string primarySha,string originalPath,bool preserveChanges,
            System.Threading.CancellationToken stop,Campaign replacing)
        {
            string key=journal.recoveryOriginalSha256??primarySha;
            if(recoveryProofKey!=key||recoveryProofs==null){
                if(recoveryProofs!=null)recoveryProofs.Dispose();
                recoveryProofKey=key;recoveryProofs=new CcmVerifiedMoveHashes();
            }
            var previous=currentRecoveryHashes;var previousStop=currentRecoveryStop;
            var proofs=recoveryProofs;
            currentRecoveryHashes=proofs;
            int startRead=proofs.FallbackCount,startReuse=proofs.ReusedCount;
            try{
                var result=RecoverMoveJournalCore(path,journal,primarySha,originalPath,preserveChanges,stop,replacing);
                proofs.Dispose();recoveryProofs=null;
                return result;
            }finally{
                RecoveryReused=proofs.ReusedCount-startReuse;RecoveryRead=proofs.FallbackCount-startRead;
                currentRecoveryHashes=previous;currentRecoveryStop=previousStop;
            }
        }
        string RecoverMoveJournalCore(string path,MoveRecoveryJournal journal,string primarySha,string originalPath,bool preserveChanges,
            System.Threading.CancellationToken stop,Campaign replacing)
        {
            if(journal.before==null||journal.paths==null||journal.moves==null||journal.committed)
                throw new InvalidDataException("이동 복구 기록이 올바르지 않습니다.");
            RequireStateRestoreAccess(statePath,journal.activeBeforeSha256);
            Storage.RequirePublicationAccess(path);
            byte[] beforeStateBytes=preserveChanges?null:ValidateActiveRecoveryBackup(journal);
            var recoveryStateEntry=preserveChanges?null:RequireKnownRecoveryState(journal);
            OwnedFile recoveryStateObserved=null;
            bool anchored=journal.recoveryOriginalSha256!=null;
            if(!Data.CheckedAttributes(originalPath).HasValue)
            {
                if(anchored)throw new IOException("이동 복구 원본 기록이 없습니다. 복구를 중단합니다.");
                PreserveMoveRecoveryOriginal(path,originalPath,primarySha);
            }
            string originalSha;
            var original=ReadRecoveryRecord<Journal>(originalPath,out originalSha);
            if(original==null||original.committed||original.before==null||original.paths==null||
                original.moves==null||journal.moves.Count>original.moves.Count||
                !String.Equals(anchored?journal.recoveryOriginalSha256:primarySha,originalSha,StringComparison.OrdinalIgnoreCase)||
                !Data.SameState(PendingMovePrefix(original,journal.moves.Count),
                    PendingMovePrefix(journal,journal.moves.Count)))
                throw new IOException("이동 복구 원본과 남은 기록이 일치하지 않습니다. 복구를 중단합니다.");

            // Validate every original path before moving anything. The first
            // occurrence of a flat endpoint describes its pre-move contents.
            // Ancestor/descendant endpoints may have been created or moved at
            // different times; their exact per-step verification remains the
            // authority, rather than guessing a combined initial tree hash.
            TransitionIoProgress.Mark("복구 원본 이동 기록 및 경로 검증 중");
            var approvedPaths=new HashSet<string>(journal.paths,StringComparer.OrdinalIgnoreCase);
            var relativeByEndpoint=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var initial=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            var endpointCounts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            var repairMoves=new Dictionary<string,List<DeploymentMove>>(StringComparer.OrdinalIgnoreCase);
            foreach(var move in original.moves)
            {
                stop.ThrowIfCancellationRequested();
                if(move==null||!RecoveryDigestValid(move.node)||String.IsNullOrEmpty(move.node.hash))
                    throw new InvalidDataException("이동 복구 확인값이 없습니다.");
                ValidateMovePath(move.source,journal.gameRoot);ValidateMovePath(move.destination,journal.gameRoot);
                string source=Path.GetFullPath(Data.DisplayPath(Data.IoPath(move.source)));
                string dest=Path.GetFullPath(Data.DisplayPath(Data.IoPath(move.destination)));
                if(String.Equals(source,dest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("이동 복구 원본과 대상이 같습니다.");
                if(preserveChanges)
                {
                    string relative=PreservingMoveRelative(journal,source,approvedPaths);
                    if(!String.Equals(relative,PreservingMoveRelative(journal,dest,approvedPaths),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("이동 복구 대상의 캠페인 경로가 다릅니다.");
                    relativeByEndpoint[source]=relativeByEndpoint[dest]=relative;
                    List<DeploymentMove> related;
                    if(!repairMoves.TryGetValue(relative,out related))
                        repairMoves.Add(relative,related=new List<DeploymentMove>());
                    related.Add(move);
                }
                if(!initial.ContainsKey(source))initial.Add(source,move.node);
                if(!initial.ContainsKey(dest))initial.Add(dest,null);
                foreach(string endpoint in new[]{source,dest})
                {
                    int count;endpointCounts.TryGetValue(endpoint,out count);
                    endpointCounts[endpoint]=count+1;
                }
            }
            var nested=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string endpoint in initial.Keys)
                for(string parent=Path.GetDirectoryName(endpoint);parent!=null;parent=Path.GetDirectoryName(parent))
                    if(initial.ContainsKey(parent)){nested.Add(parent);nested.Add(endpoint);}
            if(preserveChanges&&nested.Count!=0)
                throw new InvalidDataException("서로 겹치는 복구 경로에는 변경 파일 자동 이동을 적용하지 않습니다.");
            if(preserveChanges)
            {
                if(!File.Exists(Path.Combine(journal.gameRoot,"StarCraft II.exe"))||
                    (journal.before.gameRoot!=null&&!String.Equals(Path.GetFullPath(journal.before.gameRoot),
                        Path.GetFullPath(journal.gameRoot),StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("복구 기록의 게임 경로가 올바르지 않습니다.");
                recoveryStateObserved=Node(statePath,"active.json");
                beforeStateBytes=PrepareMovePredecessor(journal,primarySha);
            }
            if(!anchored)
            {
                journal.recoveryOriginalSha256=originalSha;
                WriteMoveRecoveryCheckpoint(path,journal,ref primarySha);
            }
            TransitionIoProgress.Mark("중단된 복사 임시 기록 확인 중");
            ReconcileCopyStaging(original,journal,preserveChanges,primarySha);
            MoveRecoveryBoundary("anchored",journal.moves.Count);
            int totalMoves=original.moves.Count;
            string txPrefix=CanonicalMovePath(transaction).TrimEnd((char)92)+(char)92;
            Func<DeploymentMove,bool> batchable=move=>{
                string source=CanonicalMovePath(move.source),dest=CanonicalMovePath(move.destination);
                if(endpointCounts[source]!=1||endpointCounts[dest]!=1||
                    nested.Contains(source)||nested.Contains(dest)||
                    source.StartsWith(txPrefix,StringComparison.OrdinalIgnoreCase)||
                    dest.StartsWith(txPrefix,StringComparison.OrdinalIgnoreCase))
                    return false;
                bool from=Data.CheckedAttributes(source).HasValue,to=Data.CheckedAttributes(dest).HasValue;
                return from!=to&&Storage.SameVolume(source,dest);
            };
            while(journal.moves.Count>0)
            {
                stop.ThrowIfCancellationRequested();
                int remaining=journal.moves.Count, batch=0;
                // Reused/ancestor endpoints, cross-volume copies, duplicate
                // removal, and transaction-local paths retain the one-inverse
                // checkpoint protocol. A batch never creates copy sidecars.
                while(!preserveChanges&&batch<Math.Min(32,remaining)&&batchable(journal.moves[remaining-1-batch]))batch++;
                if(batch<2)batch=1;
                if(batch>1)
                {
                    // Deny writes/replacement of the authoritative journal
                    // throughout the batch. On process death each already
                    // reversed independent rename is verified as source-only.
                    using(var parents=new VerifiedRecycle.ParentPins(path))
                    using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        if(Data.HashOpen(pin,stop)!=primarySha)
                            throw new IOException("복구 진행 기록이 외부에서 변경되었습니다.");
                        parents.Verify();
                        for(int offset=0;offset<batch;offset++)
                        {
                            stop.ThrowIfCancellationRequested();
                            var move=journal.moves[remaining-1-offset];
                            if(!batchable(move))throw new IOException("복구 이동 대상 상태가 변경되었습니다. 기록을 보존합니다.");
                            TransitionIoProgress.Mark("이전 캠페인 파일 복구 중",totalMoves-remaining+offset,totalMoves,Path.GetFileName(move.source));
                            ValidateMovePath(move.source,journal.gameRoot);ValidateMovePath(move.destination,journal.gameRoot);
                            if(Data.CheckedAttributes(move.destination).HasValue)
                            {
                                Storage.RequireTargetMutationAccess(move.destination,false,false,true);
                                Storage.RequireTargetMutationAccess(move.source,!move.node.directory,move.node.directory,false);
                                // Exact verified same-volume rename; no copy
                                // or duplicate-delete fallback inside a batch.
                                currentRecoveryHashes.RecordVerifiedCopy(Storage.MoveRecordedInstallShape(move.destination,move.source,ShapeHash(move.node),null));
                            }
                            else VerifyRecoveryNode(move.source,move.node,stop);
                            if(Data.CheckedAttributes(move.destination).HasValue)
                                throw new IOException("이동 복구 대상이 남아 있습니다. 기록을 보존합니다.");
                            MoveRecoveryBoundary("after-inverse",remaining-offset);
                        }
                        parents.Verify();
                    }
                }
                else
                {
                    var move=journal.moves[remaining-1];
                    TransitionIoProgress.Mark("이전 캠페인 파일 복구 중",totalMoves-remaining,totalMoves,Path.GetFileName(move.source));
                    ValidateMovePath(move.source,journal.gameRoot);ValidateMovePath(move.destination,journal.gameRoot);
                    if(Data.CheckedAttributes(move.destination).HasValue)
                    {
                        Storage.RequireTargetMutationAccess(move.destination,false,false,true);
                        if(!Data.CheckedAttributes(move.source).HasValue)
                            Storage.RequireTargetMutationAccess(move.source,!move.node.directory,move.node.directory,false);
                    }
                    if(preserveChanges)
                        RecoverMovePreservingChanges(journal,move,primarySha,repairMoves[relativeByEndpoint[CanonicalMovePath(move.source)]],stop);
                    else
                        RecoverRecordedNodeWithMover(move.source,move.destination,move.node,MoveJournaledNode,RemoveJournaledDuplicate);
                    if(preserveChanges)VerifyRecoveryNode(move.source,move.node,stop);
                    if(Data.CheckedAttributes(move.destination).HasValue)
                        throw new IOException("이동 복구 대상이 남아 있습니다. 기록을 보존합니다.");
                    MoveRecoveryBoundary("after-inverse",remaining);
                }
                journal.moves.RemoveRange(remaining-batch,batch);
                WriteMoveRecoveryCheckpoint(path,journal,ref primarySha);
                MoveRecoveryBoundary("after-checkpoint",journal.moves.Count);
                TransitionIoProgress.Mark("이전 캠페인 파일 복구 중",totalMoves-journal.moves.Count,totalMoves);
            }
            // Detect changed retired, non-overlapping endpoints before state
            // publication; no completed movement is replayed to fix a mismatch.
            // Every inverse has been durably checkpointed. Only a non-active
            // selected deploy tree is disposable. Preserve it intact by rename;
            // active game files, other versions and original backups still require proof.
            string retire=null,retireIdentity=null;
            if(replacing!=null&&preserveChanges&&journal.before.active!=replacing.id&&
                !HasPendingVanillaOperation&&!IsVanillaCcmActive&&!HasPendingDedicatedCcmHandoff)
            {
                if(!Data.SameState(Installed(replacing.id),replacing))throw new IOException("재설치 대상이 변경됐습니다.");
                string folder=Data.Under(VersionFolder(replacing),"deploy");
                if(initial.Keys.Any(k=>k.StartsWith(folder+"\\",StringComparison.OrdinalIgnoreCase))&&
                    Directory.Exists(Data.IoPath(folder)))
                {
                    CcmSaveArchive.NoLinks(folder);
                    retireIdentity=Storage.InstallDirectoryIdentity(folder);
                    retire=folder;
                }
            }
            int verifiedEndpoints=0;
            string stageName=replacing==null?"복구 결과 파일 검증 중":"재설치 전 게임 원본·공유 파일 확인 중";
            TransitionIoProgress.Mark(stageName,0,initial.Count);
            foreach(var pair in initial.OrderBy(p=>preserveChanges&&p.Value==null?1:0))
            {
                stop.ThrowIfCancellationRequested();
                TransitionIoProgress.Step(++verifiedEndpoints,initial.Count,Path.GetFileName(pair.Key));
                if(nested.Contains(pair.Key))continue;
                ValidateMovePath(pair.Key,journal.gameRoot);
                if(retire!=null&&pair.Key.StartsWith(retire+"\\",StringComparison.OrdinalIgnoreCase))continue;
                currentRecoveryStop=stop;
                try{
                    if(preserveChanges)
                        RepairMoveEndpoint(journal,pair.Key,pair.Value,primarySha,repairMoves[relativeByEndpoint[pair.Key]]);
                    else if(pair.Value!=null)VerifyNode(pair.Key,pair.Value);
                    else if(Data.CheckedAttributes(pair.Key).HasValue)
                        throw new IOException("복구 완료 점검에서 예상하지 못한 파일을 발견했습니다: "+pair.Key);
                }finally{currentRecoveryStop=System.Threading.CancellationToken.None;}
            }
            stop.ThrowIfCancellationRequested();
            if(retire!=null){
                if(!Data.SameState(Installed(replacing.id),replacing))throw new IOException("재설치할 버전이 변경됐습니다.");
                Storage.RequireInstallDirectoryIdentity(retire,retireIdentity);
                Storage.MoveOwnedInstallDirectory(retire,Data.Under(transaction,"reinstall-preserved-"+Guid.NewGuid().ToString("N")),retireIdentity);
            }
            TransitionIoProgress.Mark("복구 결과 파일 검증 완료",initial.Count,initial.Count);
            if(!String.Equals(Data.Hash(originalPath),originalSha,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(Data.Hash(path),primarySha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("복구 완료 전 기록이 변경되었습니다.");
            TransitionIoProgress.Mark("이전 적용 상태 기록 복원 중");
            MoveRecoveryBoundary("before-state",0);
            if(!String.Equals(MoveJournalWriter.ReadProof(originalPath).sha,originalSha,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(MoveJournalWriter.ReadProof(path).sha,primarySha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("적용 상태 복구 직전에 기록이 변경됐습니다.");
            if(preserveChanges)
                RestoreMovePredecessor(journal,beforeStateBytes,recoveryStateObserved,primarySha);
            else RestoreTransitionState(journal,beforeStateBytes,recoveryStateEntry);
            var restoredState=OptionalStateProof(statePath);
            MoveRecoveryBoundary("after-state",0);
            RequireOptionalStateProof(statePath,restoredState);
            if(MoveJournalWriter.ReadProof(originalPath).sha!=originalSha||MoveJournalWriter.ReadProof(path).sha!=primarySha)
                throw new IOException("Recovery records changed after state restoration.");
            return primarySha;
        }
        void ArchiveMoveTransaction(string name,string rootIdentity,string journalSha,string expectedStateSha)
        {
            string destination=Data.Under(Root,name);
            var stateProof=OptionalStateProof(statePath);
            if(expectedStateSha!=null&&StateProofSha(stateProof)!=expectedStateSha)
                throw new IOException("Active state differs from completed transaction; recovery record retained.");
            string journalPath=Data.Under(transaction,"journal.json");
            var journalProof=MoveJournalWriter.ReadProof(journalPath);
            if(journalProof.sha!=journalSha)throw new IOException("Transaction journal changed before archive.");
            Storage.RequireInstallDirectoryIdentity(transaction,rootIdentity);
            try
            {
                Storage.MoveOwnedInstallDirectory(transaction,destination,rootIdentity);
                RequireOptionalStateProof(statePath,stateProof);
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(Data.Under(destination,"journal.json")),journalProof);
            }
            catch
            {
                // If the directory moved but the final proofs changed, restore
                // the pending name without overwriting a new transaction.
                if(!Data.CheckedAttributes(transaction).HasValue&&Storage.InstallDirectoryIdentity(destination)==rootIdentity)
                    Storage.MoveOwnedInstallDirectory(destination,transaction,rootIdentity);
                throw;
            }
        }
        public void Recover()
        { Recover(false); }
        public string RecoverPreservingChanges()
        {
            Recover(true);
            return LastMoveRecoveryBackup??LastVanillaRecoveryBackup;
        }
        public string LastMoveRecoveryBackup { get; private set; }
        internal void RecoverCancelable(bool preserveChanges,System.Threading.CancellationToken stop)
        {Recover(preserveChanges,stop);}
        void Recover(bool preserveChanges,System.Threading.CancellationToken stop=default(System.Threading.CancellationToken),Campaign replacing=null)
        {
            LastMoveRecoveryBackup=null;
            LastActiveRecoveryBackup=null;
            using(CcmTransitionGate.Enter(Root,null,true))
            {
            TransitionIoProgress.Mark("중단된 전환 저널 확인 중");
            string path = Data.Under(transaction, "journal.json");
            string originalPath=Data.Under(transaction,MoveRecoveryOriginalName);
            if (!File.Exists(path))
            {
                Data.RecoverEmptyTransaction(transaction);
                if (!vanillaOperationActive)
                {
                    RecoverVanillaOperation(preserveChanges,stop);
                }
                return;
            }
            // Do not restore CCM map/mod files while SC2 might still be
            // reading them, even when the transaction was interrupted.
            string rootIdentity=Storage.InstallDirectoryIdentity(transaction);
            Storage.RequireInstallDirectoryIdentity(transaction,rootIdentity);
            string primarySha;
            var j = ReadRecoveryRecord<MoveRecoveryJournal>(path,out primarySha);
            if(j==null||String.IsNullOrWhiteSpace(j.gameRoot))
                throw new InvalidDataException("복구 대상 기록이 없습니다.");
            using(CcmTransitionGate.Enter(Root,j.gameRoot,true))
            {
            if((j.committed||j.moves==null)&&(j.recoveryOriginalSha256!=null||Data.CheckedAttributes(originalPath).HasValue))
                throw new IOException("이동 복구 진행 기록의 형식이 변경되었습니다. 기록을 보존합니다.");
            if (j.moves != null)
            {
                if (!j.committed)
                    primarySha=RecoverMoveJournal(path,j,primarySha,originalPath,preserveChanges,stop,replacing);
                else
                {
                    if(CopyStagingRecords().Any())
                        throw new IOException("완료 기록에 미정리 복사 작업이 있습니다. 파일을 보존합니다.");
                    if(j.activeBeforeSha256!=null)
                    {
                        ValidateActiveRecoveryBackup(j);
                        if(StateProofSha(OptionalStateProof(statePath))!=(j.activeAfterSha256??j.activeBeforeSha256))
                            throw new IOException("Committed active state changed; journal retained.");
                    }
                }
                string recoveryName="recovered-"+Guid.NewGuid().ToString("N");
                string applyIntent=Data.Under(Root,"apply-operation.pending");
                if(!j.committed&&j.activeBeforeSha256==ActiveAbsent&&File.Exists(applyIntent)&&!File.Exists(statePath))
                    recoveryName=RemovalArchiveName(Data.Hash(applyIntent));
                if(j.committed&&j.before!=null&&j.before.active!=null&&
                    Current().active==null&&File.Exists(applyIntent))
                    recoveryName=RemovalArchiveName(Data.Hash(applyIntent));
                string expectedState=j.committed?(j.activeAfterSha256??j.activeBeforeSha256):
                    (j.activeBeforeSha256??ImportBytesSha(IdentityBytes(j.before)));
                TransitionIoProgress.Mark("복구 완료 기록 보관 중");
                ArchiveMoveTransaction(recoveryName,rootIdentity,primarySha,expectedState);
                if(Directory.Exists(Data.Under(Root,recoveryName+"\\legacy-preserved")))
                    LastMoveRecoveryBackup=Data.Under(Root,recoveryName+"\\legacy-preserved");
                if (!vanillaOperationActive)
                {
                    RecoverVanillaOperation(preserveChanges,stop);
                }
                return;
            }
            RecoverLegacyJournal(path,j,primarySha,preserveChanges);
            string legacyName="recovered-"+Guid.NewGuid().ToString("N");
            ArchiveMoveTransaction(legacyName,rootIdentity,primarySha,
                ImportBytesSha(IdentityBytes(j.before)));
            if(Directory.Exists(Data.Under(Root,legacyName+"\\legacy-preserved")))
                LastMoveRecoveryBackup=Data.Under(Root,legacyName+"\\legacy-preserved");
            if (!vanillaOperationActive)
            {
                RecoverVanillaOperation(preserveChanges,stop);
            }
            }
            }
        }
        static void LegacyRecoveryBoundary(string phase,string target)
        {
        }
        static bool RecoveryDigestValid(OwnedFile node)
        {
            return node!=null&&(node.hash==null?!node.directory:
                node.hash.Length==64&&node.hash.All(Uri.IsHexDigit));
        }
        static string LegacyRecoveryRelative(string relative)
        {
            if(String.IsNullOrEmpty(relative)||
                !String.Equals(relative,Data.NormalizeCcmZipRelative(relative),StringComparison.Ordinal))
                throw new InvalidDataException("구형 전환 복구 경로가 올바르지 않습니다.");
            return relative;
        }
        // New private copies are never published at a live path until their
        // complete digest and shape match the recorded predecessor.
        static void CopyRecoveryTreeNew(string source,string dest,byte[] scratch=null)
        {
            // One buffer per recursive copy; original exclusive-create,
            // durable flush and parent identity checks are unchanged.
            if(scratch==null)scratch=new byte[1024*1024];
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(dest);
            var a=Data.CheckedAttributes(source);
            if(!a.HasValue||Data.CheckedAttributes(dest).HasValue)
                throw new IOException("복구 복사 원본 또는 대상이 변경됐습니다.");
            if((a.Value&FileAttributes.Directory)!=0)
            {
                Directory.CreateDirectory(Data.IoPath(dest));
                using(var sourcePin=new VerifiedRecycle.ParentPins(Path.Combine(source,"recovery-anchor")))
                using(var destPin=new VerifiedRecycle.ParentPins(Path.Combine(dest,"recovery-anchor")))
                {
                    foreach(string child in Data.Entries(source))
                        CopyRecoveryTreeNew(Data.Under(source,Path.GetFileName(child)),
                            Data.Under(dest,Path.GetFileName(child)),scratch);
                    sourcePin.Verify();destPin.Verify();
                }
                return;
            }
            using(var sourcePin=new VerifiedRecycle.ParentPins(source))
            using(var destPin=new VerifiedRecycle.ParentPins(dest))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
            using(var output=new FileStream(Data.IoPath(dest),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.SequentialScan))
            {
                var report=TransitionIoProgress.CopyProgress(input);
                long done=0,total=input.Length;
                if(report!=null)report(done,total);
                for(int n;(n=input.Read(scratch,0,scratch.Length))>0;)
                {
                    output.Write(scratch,0,n);done+=n;
                    if(report!=null)report(done,total);
                }
                output.Flush(true);
                sourcePin.Verify();destPin.Verify();
            }
        }
        // Cross-volume deployment uses a fresh private target. Keep the
        // containing directories pinned for a whole group of direct children
        // rather than reopening every ancestor for each individual file.
        // Every output is still CREATE_NEW, flushed to disk and independently
        // verified against the journal before source removal.
        static void CopyDeploymentTreeNew(string source,string destination)
        {
            var scratch=new byte[1024*1024];
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            using(var from=new VerifiedRecycle.ParentPins(source))
            using(var to=new VerifiedRecycle.ParentPins(destination))
                CopyDeploymentChildren(source,destination,scratch,from,to);
        }
        static void FlushDeploymentBatch(List<FileStream> outputs)
        {
            if(outputs.Count==0)return;
            try
            {
                // Keep a bounded number of exclusive handles and submit
                // independent durable flushes together, instead of serial
                // disk-cache barriers for every small member.
                System.Threading.Tasks.Parallel.ForEach(outputs,
                    new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=4},
                    output=>output.Flush(true));
            }
            catch(AggregateException error){throw new IOException("배포 복사본의 디스크 기록에 실패했습니다.",error.Flatten());}
            finally
            {
                foreach(var output in outputs)output.Dispose();
                outputs.Clear();
            }
        }
        static void CopyDeploymentChildren(string source,string destination,byte[] scratch,
            VerifiedRecycle.ParentPins from,VerifiedRecycle.ParentPins to,List<FileStream> group=null)
        {
            from.VerifyDirectParent();to.VerifyDirectParent();
            var attrs=Data.CheckedAttributes(source);
            if(!attrs.HasValue||Data.CheckedAttributes(destination).HasValue)
                throw new IOException("배포 복사 원본 또는 대상이 변경됐습니다.");
            if((attrs.Value&FileAttributes.Directory)!=0)
            {
                if(group!=null)FlushDeploymentBatch(group);
                // A private output directory must be created, never adopted.
                Storage.RequireNewDeploymentDirectory(destination);
                using(var sourcePin=new VerifiedRecycle.ParentPins(Path.Combine(source,"copy-anchor")))
                using(var destPin=new VerifiedRecycle.ParentPins(Path.Combine(destination,"copy-anchor")))
                {
                    var batch=new List<FileStream>(16);
                    try
                    {
                        foreach(string child in Data.Entries(source))
                            CopyDeploymentChildren(Path.Combine(source,Path.GetFileName(child)),
                                Path.Combine(destination,Path.GetFileName(child)),scratch,sourcePin,destPin,batch);
                        FlushDeploymentBatch(batch);
                        sourcePin.Verify();destPin.Verify();
                    }
                    finally{foreach(var output in batch)output.Dispose();}
                }
                return;
            }
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
            {
                BulkCleanup.FileIdentity(input);VerifiedRecycle.RequireOpenedFilePath(input,source);
                FileStream output=BulkCleanup.CreateDownloadStaging(destination,4096);
                try
                {
                    BulkCleanup.FileIdentity(output);VerifiedRecycle.RequireOpenedFilePath(output,destination);
                    var report=TransitionIoProgress.CopyProgress(input);
                    long done=0,total=input.Length;
                    if(report!=null)report(done,total);
                    for(int n;(n=input.Read(scratch,0,scratch.Length))>0;)
                    {
                        output.Write(scratch,0,n);done+=n;
                        if(report!=null)report(done,total);
                    }
                    if(done!=total)throw new IOException("배포 복사 원본 길이가 변경됐습니다.");
                    from.VerifyDirectParent();to.VerifyDirectParent();
                    if(group==null)output.Flush(true);
                    else
                    {
                        group.Add(output);output=null;
                        if(group.Count>=16)FlushDeploymentBatch(group);
                    }
                }
                finally{if(output!=null)output.Dispose();}
            }
        }
        internal static void CopyVerifiedRecoveryNode(string source,string destination,OwnedFile expected)
        {
            if(!RecoveryDigestValid(expected)||expected.hash==null)
                throw new InvalidDataException("복구 원본의 확인값이 없습니다.");
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            string partial=Data.Under(Path.GetDirectoryName(destination),
                ".hangar-recovery-"+Guid.NewGuid().ToString("N")+".partial");
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var destParents=new VerifiedRecycle.ParentPins(destination))
            {
                if(Data.CheckedAttributes(destination).HasValue)
                    throw new IOException("복구 대상이 이미 존재합니다. 덮어쓰지 않습니다.");
                if(expected.directory)
                {
                    VerifyNode(source,expected);
                    CopyRecoveryTreeNew(source,partial);
                    VerifyNode(partial,expected);VerifyNode(source,expected);
                    sourceParents.Verify();destParents.Verify();
                    MoveShapeNode(partial,destination,ShapeHash(expected));
                }
                else
                {
                    using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
                    using(var output=BulkCleanup.CreateDownloadStaging(partial))
                    {
                        bool published=false;
                        try
                        {
                            // The same read-only source handle forbids writes
                            // and deletion through the copy. Verifying the
                            // exclusive output against the expected digest
                            // proves the exact copied bytes without a separate
                            // full source SHA pass before opening the handle.
                            BulkCleanup.FileIdentity(input);
                            long length=input.Length;
                            input.CopyTo(output,1024*1024);output.Flush(true);
                            if(input.Length!=length||output.Length!=length)
                                throw new IOException("복구 사본 길이가 변경됐습니다.");
                            output.Position=0;
                            if(!String.Equals(Data.HashOpen(output,System.Threading.CancellationToken.None),expected.hash,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("복구 사본의 SHA가 다릅니다.");
                            sourceParents.Verify();destParents.Verify();
                            if(Data.CheckedAttributes(destination).HasValue)
                                throw new IOException("복구 대상이 변경됐습니다. 덮어쓰지 않습니다.");
                            BulkCleanup.RenameVerifiedHandle(output,destination);
                            published=true;
                        }
                        finally
                        {
                            if(!published)
                                try{BulkCleanup.DiscardDownloadStaging(output);}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                    }
                }
                VerifyNode(destination,expected);
            }
            // Interrupted private stages are evidence, not deletion authority.
        }
        internal static void WriteRecoveryJsonNew(string path,object value)
        {
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(path)));
            byte[] bytes=new UTF8Encoding(false,true).GetBytes(Data.Json.Serialize(value));
            string temp=Data.Under(Path.GetDirectoryName(path),".hangar-record-"+Guid.NewGuid().ToString("N")+".partial");
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var file=BulkCleanup.CreateDownloadStaging(temp))
            {
                file.Write(bytes,0,bytes.Length);file.Flush(true);
                parents.Verify();
                if(Data.CheckedAttributes(path).HasValue)throw new IOException("복구 기록이 이미 존재합니다.");
                BulkCleanup.RenameVerifiedHandle(file,path);
            }
        }
        void PreserveLegacyRecoveryNode(string path,OwnedFile observed,OwnedFile expected,string journalSha)
        {
            VerifyNode(path,observed);
            if(observed.hash==null)return;
            string token=Guid.NewGuid().ToString("N");
            string folder=Data.Under(transaction,"legacy-preserved\\"+token);
            string saved=Data.Under(folder,"object");
            CopyVerifiedRecoveryNode(path,saved,observed);
            // The independent copy and its location are durable before any
            // source byte can be removed, including after an interrupted retry.
            WriteRecoveryJsonNew(Data.Under(folder,"receipt.json"),new {
                schema=1,kind="legacy-transition-conflict",recordedUtc=DateTime.UtcNow.ToString("o"),
                source=path,preserved="legacy-preserved\\"+token+"\\object",
                observed,expected,journalSha256=journalSha
            });
            LegacyRecoveryBoundary("after-preserve",path);
            using(var sourceParents=new VerifiedRecycle.ParentPins(path))
            using(var savedParents=new VerifiedRecycle.ParentPins(saved))
            {
                VerifyNode(saved,observed);VerifyNode(path,observed);
                sourceParents.Verify();savedParents.Verify();
                // No recursive delete of an unchecked live tree: every file
                // must still equal the corresponding verified preserved copy.
                RemoveRedundantSubset(path,saved);
                VerifyNode(saved,observed);
                if(Data.CheckedAttributes(path).HasValue)
                    throw new IOException("현재 복구 대상 보존을 완료하지 못했습니다.");
            }
            LegacyRecoveryBoundary("after-vacate",path);
        }
        void RecoverLegacyJournal(string journalPath,MoveRecoveryJournal journal,string journalSha,bool preserveChanges=false)
        {
            if(journal==null||journal.committed||journal.before==null||journal.paths==null||
                String.IsNullOrWhiteSpace(journal.gameRoot)||!Path.IsPathRooted(journal.gameRoot))
                throw new InvalidDataException("구형 전환 복구 기록이 불완전하거나 확정 여부가 불명확합니다. 기록을 보존합니다.");
            string game=Path.GetFullPath(journal.gameRoot);
            CcmSaveArchive.NoLinks(game);
            if(!Data.CheckedAttributes(Path.Combine(game,"StarCraft II.exe")).HasValue||
                (journal.before.gameRoot!=null&&!String.Equals(Path.GetFullPath(journal.before.gameRoot),game,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("구형 복구 기록의 게임 경로가 이전 적용 상태와 다릅니다.");
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string raw in journal.paths)
            {
                string rel=LegacyRecoveryRelative(raw);
                Target(game,rel);
                if(!paths.Add(rel))throw new InvalidDataException("구형 전환 복구 경로가 중복됐습니다.");
            }
            foreach(string rel in paths)
                for(string parent=Path.GetDirectoryName(rel);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                    if(paths.Contains(parent))throw new InvalidDataException("구형 전환 복구 경로가 서로 겹칩니다.");
            var snapshots=journal.snapshots;
            if(snapshots==null)
            {
                // Pre-hash flat journals are not permission to restore
                // arbitrary bytes. A prior per-file ownership digest can
                // independently anchor a legacy file; otherwise stop safely.
                if(journal.existed==null)throw new InvalidDataException("구형 파일 복구 목록이 없습니다.");
                var existed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(string rel in journal.existed)
                    if(!paths.Contains(LegacyRecoveryRelative(rel))||!existed.Add(rel))
                        throw new InvalidDataException("구형 파일 복구 목록이 일치하지 않습니다.");
                snapshots=new List<OwnedFile>();
                foreach(string rel in journal.paths)
                {
                    if(!existed.Contains(rel)){snapshots.Add(new OwnedFile{path=rel});continue;}
                    var known=(journal.before.files??new List<OwnedFile>()).Concat(journal.before.managed??new List<OwnedFile>())
                        .Where(n=>n!=null&&String.Equals(n.path,rel,StringComparison.OrdinalIgnoreCase)&&!n.directory&&n.hash!=null)
                        .Select(n=>n.hash).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if(known.Length!=1)
                        throw new IOException("구형 복구 스냅샷의 독립 SHA를 확인할 수 없습니다. 원본과 저널을 보존합니다: "+rel);
                    snapshots.Add(new OwnedFile{path=rel,hash=known[0]});
                }
            }
            var snapshotPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var snapshot in snapshots)
                if(!RecoveryDigestValid(snapshot)||!paths.Contains(LegacyRecoveryRelative(snapshot.path))||
                    !snapshotPaths.Add(snapshot.path))
                    throw new InvalidDataException("구형 전환 스냅샷 목록 또는 SHA가 올바르지 않습니다.");
            if(!snapshotPaths.SetEquals(paths))throw new InvalidDataException("구형 전환 스냅샷과 대상 목록이 다릅니다.");
            // All snapshots and all current targets are checked before the
            // first destructive operation. A malformed later row cannot
            // leave an earlier live file changed.
            var observed=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            var verifiedSources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var snapshot in snapshots)
            {
                string target=Target(game,snapshot.path);
                string source=Data.Under(transaction,"before\\"+snapshot.path);
                if(preserveChanges&&!MatchesNode(source,snapshot))
                {
                    if(snapshot.hash==null||MatchesNode(target,snapshot))verifiedSources.Add(snapshot.path,null);
                    else verifiedSources.Add(snapshot.path,PrepareMoveRecoverySource(journal,target,snapshot,
                        new[]{new DeploymentMove{source=target,destination=source,node=snapshot}}));
                }
                else
                {
                    VerifyNode(source,snapshot);
                    verifiedSources.Add(snapshot.path,source);
                }
                var current=Node(target,snapshot.path);
                observed.Add(snapshot.path,current);
                if(current.hash==snapshot.hash&&current.directory==snapshot.directory)continue;
                CheckLocks(target);
                Storage.RequireTargetMutationAccess(target,snapshot.hash!=null&&!snapshot.directory,
                    snapshot.hash!=null&&snapshot.directory,current.hash!=null);
            }
            CcmSaveArchive.NoLinks(statePath);
            var currentState=Node(statePath,"active.json");
            if(currentState.directory)throw new IOException("현재 적용 상태 파일이 폴더입니다.");
            if(currentState.hash!=ImportBytesSha(IdentityBytes(journal.before)))Storage.RequirePublicationAccess(statePath);
            if(Data.Hash(journalPath)!=journalSha)throw new IOException("복구 저널이 변경됐습니다.");
            string nextState=Data.Under(transaction,"legacy-state-"+Guid.NewGuid().ToString("N")+".json");
            WriteRecoveryJsonNew(nextState,journal.before);
            var priorState=Node(nextState,"active.json");
            foreach(var snapshot in snapshots)
            {
                if(Data.Hash(journalPath)!=journalSha)throw new IOException("복구 저널이 변경됐습니다.");
                string target=Target(game,snapshot.path),source=Data.Under(transaction,"before\\"+snapshot.path);
                string verifiedSource=verifiedSources[snapshot.path];
                if(verifiedSource!=null)VerifyNode(verifiedSource,snapshot);
                VerifyNode(target,observed[snapshot.path]);
                if(preserveChanges&&!MatchesNode(source,snapshot))
                    PreserveMoveConflict(source,Node(source,snapshot.path),snapshot,journalSha);
                if(observed[snapshot.path].hash==snapshot.hash&&observed[snapshot.path].directory==snapshot.directory)continue;
                PreserveLegacyRecoveryNode(target,observed[snapshot.path],snapshot,journalSha);
                if(snapshot.hash!=null)CopyVerifiedRecoveryNode(verifiedSource,target,snapshot);
                VerifyNode(target,snapshot);
                LegacyRecoveryBoundary("after-publish",target);
            }
            foreach(var snapshot in snapshots)
                VerifyNode(Target(game,snapshot.path),snapshot);
            if(Data.Hash(journalPath)!=journalSha)throw new IOException("복구 저널이 변경됐습니다.");
            VerifyNode(statePath,currentState);
            if(currentState.hash!=priorState.hash)
            {
                PreserveLegacyRecoveryNode(statePath,currentState,priorState,journalSha);
                CopyVerifiedRecoveryNode(nextState,statePath,priorState);
            }
            VerifyNode(statePath,priorState);
            if(Data.Hash(journalPath)!=journalSha)throw new IOException("복구 저널이 변경됐습니다.");
        }
        internal static bool IsManagedCrcFile(State state,Data.CrcReadFailure failure)
        {
            return failure!=null&&!String.IsNullOrEmpty(failure.identity)&&state.files!=null&&state.managed!=null&&
                state.files.Any(f=>f!=null&&!f.directory&&!String.IsNullOrWhiteSpace(f.path)&&
                    String.Equals(Data.ObservedPathKey(state.gameRoot,f.path),failure.path,StringComparison.OrdinalIgnoreCase)&&
                    state.managed.Any(n=>n!=null&&String.Equals(n.path,Container(f.path),StringComparison.OrdinalIgnoreCase)));
        }
        internal string SetAsideCrcFile(State approved,Data.CrcReadFailure failure)
        {
            using(var gate=CcmTransitionGate.Enter(Root,approved.gameRoot,false,true))
            {
                ExternalCampaigns.RequireGameClosed(approved.gameRoot);
                if(IsVanillaCcmActive||Directory.Exists(transaction)||!Data.SameState(Current(),approved)||
                    !IsManagedCrcFile(approved,failure))throw new IOException("적용 파일이 변경되었습니다. 다시 선택해 주세요.");
                string relative=approved.files.First(f=>f!=null&&!String.IsNullOrWhiteSpace(f.path)&&
                    String.Equals(Data.ObservedPathKey(approved.gameRoot,f.path),failure.path,StringComparison.OrdinalIgnoreCase)).path;
                var destination=MoveUnreadableFile(approved.gameRoot,relative,failure);
                gate.MarkVerifiedCommit();
                return destination;
            }
        }
        string MoveUnreadableFile(string gameRoot,string relative,Data.CrcReadFailure failure)
        {
                var source=Target(gameRoot,relative);
                ExternalRootOverlay.RequireNoOverlap(Root,gameRoot,new[]{Container(relative)});
                string destination=Data.Under(gameRoot,"Hangar-CRC-"+Guid.NewGuid().ToString("N")+".damaged");
                using(var parents=new VerifiedRecycle.ParentPins(source))
                using(var file=BulkCleanup.OpenZipForRename(source))
                {
                    VerifiedRecycle.RequireOpenedFilePath(file,source);
                    if(BulkCleanup.FileIdentity(file)!=failure.identity)throw new IOException("오류가 발생했던 파일이 교체되었습니다.");
                    parents.Verify();
                    BulkCleanup.RenameVerifiedHandle(file,destination);
                }
                return destination;
        }
        internal void DiscardBrokenApplication(State approved,Action<WorkProgress> progress)
        {
            if(approved==null||String.IsNullOrWhiteSpace(approved.active))throw new ArgumentException("적용 기록을 선택하세요.");
            using(var gate=CcmTransitionGate.Enter(Root,approved.gameRoot,false,true))
            {
                RequireVanillaIdle();
                if(IsVanillaCcmActive)throw new IOException("적용 방식이 변경되었습니다. 다시 선택해 주세요.");
                if(approved.approvedCrc!=null)SetAsideCrcFile(approved,approved.approvedCrc);
                Transition(null,approved.gameRoot,progress,approved);
                gate.MarkVerifiedCommit();
            }
        }
        public void Activate(string id, string gameRoot, bool menuConfirmed
            , string versionKey = null, Action<WorkProgress> progress = null, State replaceBroken = null)
        {
            if(immediateLaunchVerification!=null)immediateLaunchVerification.Clear();
            using(var gate=CcmTransitionGate.Enter(Root,gameRoot,false,true))
            {
            RequireVanillaIdle();
            if (!menuConfirmed) throw new InvalidOperationException("미션을 종료하고 게임 메뉴인지 확인해 주세요.");
            gameRoot = Path.GetFullPath(gameRoot);
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new InvalidOperationException("StarCraft II.exe가 있는 폴더를 선택해 주세요.");
            if (Directory.Exists(transaction)) throw new InvalidOperationException("미완료 전환이 있습니다. 복구 후 다시 시도해 주세요.");
            Campaign item = versionKey == null ? Installed(id) : FindVersion(id,versionKey);
            if (item == null) throw new InvalidOperationException("먼저 ZIP을 설치해 주세요.");
            if(replaceBroken!=null&&(IsVanillaCcmActive||!Data.SameState(Current(),replaceBroken)))
                throw new IOException("선택 후 적용 기록이 변경되었습니다. 다시 선택해 주세요.");
            DedicatedLibrary.ProtectCcm(Root, item);
            var familyPrior=CaptureFamilyHistory();
            if (IsVanillaCcmActive)
            {
                ActivateManagedFromVanilla(item, gameRoot, progress);
                gate.MarkVerifiedCommit();
                RememberFamilyApplication(item,familyPrior);
                return;
            }
            Transition(item, gameRoot, progress,replaceBroken);
            gate.MarkVerifiedCommit();
            RememberFamilyApplication(item,familyPrior);
            }
        }
        static string Container(string relative)
        {
            string[] parts = relative.Split('\\');
            int end = Array.FindIndex(parts, p => p.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase));
            return end < 0 ? relative : String.Join("\\", parts.Take(end + 1));
        }
        // Development-only notes and scripts bundled with some campaign releases
        // remain in the stored ZIP/deploy archive but must not be placed in the game.
        // Files inside a .SC2Map/.SC2Mod container are always runtime content.
        internal static List<OwnedFile> DeploymentFiles(IEnumerable<OwnedFile> contents)
        {
            return contents.Where(file => {
                string[] parts = file.path.Split('\\');
                if (parts.Any(part => part.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) ||
                                      part.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase))) return true;
                if (parts.Any(part => part.Equals("_notes", StringComparison.OrdinalIgnoreCase))) return false;
                string extension = Path.GetExtension(file.path);
                return !new[] { ".md", ".tsv", ".diff", ".patch", ".py", ".sh", ".js" }
                    .Contains(extension, StringComparer.OrdinalIgnoreCase);
            }).ToList();
        }
        static OwnedFile Node(string path, string relative, Dictionary<string,string> observedHashes = null,Func<string,string> hashReader=null)
        {
            // Read every byte, but share one small-file scratch buffer
            // across an entire unpacked map/mod. No digest is cached across
            // distinct verification boundaries or file identities.
            if(hashReader==null&&currentRecoveryHashes!=null)
                hashReader=file=>currentRecoveryHashes.ReadRecoveryFile(file,currentRecoveryStop);
            else if(hashReader==null&&currentRecoveryStop.CanBeCanceled)
                hashReader=file=>{using(var input=File.OpenRead(Data.IoPath(file)))return Data.HashOpen(input,currentRecoveryStop);};
            if(hashReader==null)hashReader=file=>{
                using(var input=new FileStream(Data.IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
                    return Data.HashOpen(input,System.Threading.CancellationToken.None,null,true);
            };
            long count=0;
            return ReadNode(path,relative,observedHashes,hashReader,ref count);
        }
        // Only names returned by direct enumeration are accepted. Pinned
        // ancestors replace repeated parent walks for large local directories.
        static VerifiedRecycle.ParentPins PinLargeScan(string path,int count,VerifiedRecycle.ParentPins parent)
        {
            if(parent!=null)return parent.PinChild(path);
            if(count<3||!Path.IsPathRooted(path)||Path.GetPathRoot(path).Length!=3)return null;
            try{return new VerifiedRecycle.ParentPins(Path.Combine(path,".scan"));}
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
        static OwnedFile ReadNode(string path,string relative,Dictionary<string,string> observedHashes,Func<string,string> hashReader,ref long count,VerifiedRecycle.ParentPins parent=null)
        {
            currentRecoveryStop.ThrowIfCancellationRequested();
            var attributes=Data.CheckedAttributes(path);
            bool directory=attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0;
            string hash = null;
            if (directory)
            {
                // Read-only digest traversal checks every direct child
                // before descending. Do not recursively scan the entire
                // subtree again at each depth.
                var entries = new List<string>();
                var children=Data.Entries(path);
                using(var scan=PinLargeScan(path,children.Length,parent))
                {
                foreach(var p in children.OrderBy(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase))
                {
                    var child=ReadNode(scan==null?Data.Under(path,Path.GetFileName(p)):Path.Combine(path,Path.GetFileName(p)),"",observedHashes,hashReader,ref count,scan);
                    entries.Add((child.directory?"D:":"F:")+Path.GetFileName(p).ToLowerInvariant()+":"+child.hash);
                }
                if(scan!=null)scan.Verify();
                }
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(String.Join("\n", entries)))).Replace("-", "").ToLowerInvariant();
            }
            else if (attributes.HasValue)
            {
                hash = hashReader(path);
                if (observedHashes != null) observedHashes[path] = hash;
                TransitionIoProgress.TreeStep(++count,Path.GetFileName(path));
            }
            return new OwnedFile { path = relative, hash = hash, directory = directory };
        }
        static OwnedFile CaptureOriginalBackup(string source,string destination,string relative)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            if(Data.CheckedAttributes(destination).HasValue)
                throw new IOException("원본 백업 대상에 기존 자료가 있습니다. 덮어쓰지 않습니다: "+relative);
            var expected=Node(source,relative);
            if(expected.hash!=null)CopyVerifiedRecoveryNode(source,destination,expected);
            VerifyNode(source,expected);VerifyNode(destination,expected);
            return expected;
        }
        internal static void CopyNode(string source, string destination)
        {
            RejectCopyLink(source);
            RejectCopyLink(destination);
            if (Directory.Exists(Data.IoPath(source))) CheckRemovalTree(source);
            CopyNodeChecked(source,destination);
        }
        static void RejectCopyLink(string path)
        {
            Data.CheckedAttributes(path);
        }
        static void CopyNodeChecked(string source, string destination)
        {
            var attributes=Data.CheckedAttributes(source);
            RejectCopyLink(destination);
            if(!attributes.HasValue)return;
            if((attributes.Value&FileAttributes.Directory)==0){Data.Copy(source,destination);return;}
            Directory.CreateDirectory(Data.IoPath(destination));
            foreach (string child in Data.Entries(source))
                CopyNodeChecked(Data.Under(source,Path.GetFileName(child)), Data.Under(destination, Path.GetFileName(child)));
        }
        static void RemoveNode(string path)
        {
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue)return;
            if((attributes.Value&FileAttributes.Directory)!=0){CheckRemovalTree(path);Directory.Delete(Data.IoPath(path),true);}
            else File.Delete(Data.IoPath(path));
        }
        static void VerifyNode(string path, OwnedFile expected, Dictionary<string,string> observedHashes = null,Func<string,string> hashReader=null)
        {
            var actual = Node(path, expected.path, observedHashes,hashReader);
            if (actual.hash != expected.hash || actual.directory != expected.directory)
                throw new InvalidOperationException("파일·폴더가 외부에서 변경됐습니다. 보호를 위해 작업을 중단합니다: " + expected.path);
        }
        // Whole-container exchange uses a tagged tree digest. The tag
        // distinguishes files and directories without changing existing
        // serialized flat-file journals or their historical fingerprints.
        internal static string ShapeHash(string path)
        {
            var node=Node(path,"");
            return node.directory?"dir:"+node.hash:node.hash;
        }
        internal static string ShapeHash(OwnedFile node)
        {return node.directory?"dir:"+node.hash:node.hash;}
        internal static void RequireShapeHash(string path,string expected)
        {
            if(ShapeHash(path)!=expected)
                throw new IOException("모드 컨테이너 SHA 또는 구조가 다릅니다: "+path);
        }
        internal static void MoveShapeNode(string source,string destination,string expected)
        {
            Storage.MoveVerifiedInstallShape(source,destination,expected);
            RequireShapeHash(destination,expected);
            RequireShapeHash(source,null);
        }
        internal static void RetireVerifiedShapeNode(string path,string expected)
        {
            if(expected==null)return;
            try
            {
                Storage.RetireExactInstallShape(path,expected);
            }
            catch(IOException){} catch(UnauthorizedAccessException){}
        }
        static void RestoreNode(string source, string destination, OwnedFile snapshot)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            RestoreVerifiedNode(source,destination,snapshot,Node(destination,""));
        }
        static void RestoreVerifiedNode(string source,string destination,OwnedFile snapshot,OwnedFile observed)
        {
            if(!RecoveryDigestValid(snapshot)||!RecoveryDigestValid(observed))
                throw new InvalidDataException("복원 기록의 SHA 또는 구조가 올바르지 않습니다.");
            source=CanonicalMovePath(source);destination=CanonicalMovePath(destination);
            if(String.Equals(source,destination,StringComparison.OrdinalIgnoreCase)||
                source.StartsWith(destination.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||
                destination.StartsWith(source.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("복원 원본과 대상이 겹칩니다.");
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            // An absent snapshot is a recorded absence, not permission to
            // erase a live path when the alleged backup actually exists.
            VerifyNode(source,snapshot);VerifyNode(destination,observed);
            if(ShapeHash(snapshot)==ShapeHash(observed))return;
            string parent=Path.GetDirectoryName(destination);
            Directory.CreateDirectory(Data.IoPath(parent));
            string token=Guid.NewGuid().ToString("N");
            string prepared=Data.Under(parent,".hangar-restore-new-"+token);
            string displaced=Data.Under(parent,".hangar-restore-old-"+token);
            // Prepare and verify a complete independent copy before vacating
            // the destination. Never overwrite a late-arriving target.
            if(snapshot.hash!=null)CopyVerifiedRecoveryNode(source,prepared,snapshot);
            VerifyNode(source,snapshot);VerifyNode(destination,observed);
            try
            {
                if(observed.hash!=null)MoveShapeNode(destination,displaced,ShapeHash(observed));
                if(snapshot.hash!=null)MoveShapeNode(prepared,destination,ShapeHash(snapshot));
                VerifyNode(destination,snapshot);
            }
            catch(Exception failure)
            {
                try
                {
                    if(observed.hash!=null&&!Data.CheckedAttributes(destination).HasValue&&
                        Data.CheckedAttributes(displaced).HasValue)
                        MoveShapeNode(displaced,destination,ShapeHash(observed));
                }
                catch(Exception recovery)
                {
                    throw new IOException("복원 중단 후 이전 파일 복구를 완료하지 못했습니다. 준비·보존 자료를 유지합니다.",
                        new AggregateException(failure,recovery));
                }
                throw;
            }
            // The callers have already recorded the old state in their
            // transition/recovery records. Retire only the verified duplicate;
            // if cleanup cannot prove it, leave it intact.
            if(observed.hash!=null)RetireVerifiedShapeNode(displaced,ShapeHash(observed));
        }
        internal static void CheckLocks(string path)
        {
            CheckLocks(path,true);
        }
        static void CheckLocks(string path,bool allowMissing,VerifiedRecycle.ParentPins parent=null)
        {
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue)
            {
                if(!allowMissing)throw new IOException("잠금 점검 중 파일·폴더가 사라졌습니다: "+path);
                return;
            }
            if((attributes.Value&FileAttributes.Directory)!=0)
            {
                // Read-only lock preflight: traverse checked direct children
                // rather than scan twice and then recurse through raw paths.
                var children=Data.Entries(path);
                using(var scan=PinLargeScan(path,children.Length,parent))
                {
                    foreach(string child in children)
                        CheckLocks(scan==null?Data.Under(path,Path.GetFileName(child)):Path.Combine(path,Path.GetFileName(child)),false,scan);
                    if(scan!=null)scan.Verify();
                }
            }
            else
            {
                // Indexers/scanners can briefly retain a read handle after
                // verification. Only retry Windows sharing/lock violations;
                // do not permit mutation without an exclusive preflight.
                int[] delays={80,160,320};
                for(int attempt=0;;attempt++)
                {
                    try
                    {
                        using(File.Open(Data.IoPath(path),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
                        break;
                    }
                    catch(IOException error)
                    {
                        int code=error.HResult&0xffff;
                        if(code!=32&&code!=33)throw;
                        if(attempt>=delays.Length)
                            throw new IOException("파일이 다른 프로그램에서 사용 중입니다. 게임 또는 해당 파일을 사용하는 프로그램을 닫은 뒤 다시 시도해 주세요: "+path,error);
                        System.Threading.Thread.Sleep(delays[attempt]);
                    }
                }
            }
        }
        string OriginalPath(OwnedFile file) { return Data.Under(Root, file.backup ?? "originals\\" + file.path); }
        void ValidateMovePath(string path, string gameRoot)
        {
            string full = Data.DisplayPath(Data.IoPath(path));
            string prefix = Root.TrimEnd('\\') + "\\";
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            { Data.Under(Root, full.Substring(prefix.Length)); return; }
            prefix = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("복구 이동 경로가 보관소·게임 폴더 밖입니다.");
            Target(gameRoot, full.Substring(prefix.Length));
        }
        static void MoveDeploymentNode(string source, string destination, OwnedFile expected)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            if (Storage.SameVolume(source, destination))
            {
                MoveShapeNode(source,destination,ShapeHash(expected));
            }
            else
                CopyDeploymentNode(source,destination,expected);
        }
        internal static void RecoverRecordedNode(string source,string destination,OwnedFile expected)
        {
            RecoverRecordedNodeWithMover(source,destination,expected,MoveDeploymentNode);
        }
        static void RecoverRecordedNodeWithMover(string source,string destination,OwnedFile expected,
            Action<string,string,OwnedFile> mover,Action<string,string,OwnedFile> removeDuplicate=null)
        {
            if(expected==null||expected.hash==null)throw new InvalidDataException("Missing recovery digest.");
            if(!File.Exists(Data.IoPath(destination))&&!Directory.Exists(Data.IoPath(destination)))
            {
                // An absent destination is safe only if the original source
                // is still exactly the recorded node (not both missing).
                VerifyNode(source,expected);
                return;
            }
            if(File.Exists(Data.IoPath(source))||Directory.Exists(Data.IoPath(source)))
            {
                VerifyNode(destination,expected);
                VerifyNode(source,expected);
                if(removeDuplicate==null)
                {
                    Storage.RetireExactInstallShape(destination,ShapeHash(expected));
                    if(Data.CheckedAttributes(destination).HasValue)
                        throw new IOException("복구 사본의 보호 정리가 완료되지 않았습니다.");
                }
                else removeDuplicate(destination,source,expected);
            }
            else mover(destination,source,expected);
        }
        static string CanonicalMovePath(string path)
        {return Path.GetFullPath(Data.DisplayPath(Data.IoPath(path)));}
        const string CopyStagingPrefix="copy-staging-";
        IEnumerable<string> CopyStagingRecords()
        {
            var attributes=Data.CheckedAttributes(transaction);
            if(!attributes.HasValue)return new string[0];
            if((attributes.Value&FileAttributes.Directory)==0)throw new IOException("전환 기록 폴더가 올바르지 않습니다.");
            return Data.Entries(transaction).Where(p=>Path.GetFileName(p).StartsWith(CopyStagingPrefix,StringComparison.OrdinalIgnoreCase)&&
                Path.GetFileName(p).EndsWith(".json",StringComparison.OrdinalIgnoreCase));
        }
        internal CopyStagingIntent RecordCopyStaging(string source,string destination,OwnedFile expected)
        {
            if(expected==null||String.IsNullOrEmpty(expected.hash))throw new InvalidDataException("Missing copy digest.");
            string token=Guid.NewGuid().ToString("N");
            var record=new CopyStagingIntent{token=token,source=CanonicalMovePath(source),
                destination=CanonicalMovePath(destination),node=expected};
            record.partial=record.destination+".moving-"+token;
            if(Data.CheckedAttributes(record.partial).HasValue)
                throw new IOException("복사 준비 경로가 이미 존재합니다.");
            string path=Data.Under(transaction,CopyStagingPrefix+token+".json");
            // The name is published before creating any scratch bytes.
            // A partial temp for this metadata is never copy authority.
            DurableReviewWriteNew(path,record);
            return record;
        }
        static void CopyNewNode(string source,string destination)
        {
            var attributes=Data.CheckedAttributes(source);
            if(!attributes.HasValue)throw new IOException("복사할 원본이 사라졌습니다.");
            if(Data.CheckedAttributes(destination).HasValue)throw new IOException("복사 준비 경로가 이미 존재합니다.");
            if((attributes.Value&FileAttributes.Directory)==0)
            {
                Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
                File.Copy(Data.IoPath(source),Data.IoPath(destination),false);
                return;
            }
            Directory.CreateDirectory(Data.IoPath(destination));
            foreach(string child in Data.Entries(source))
                CopyNewNode(Data.Under(source,Path.GetFileName(child)),Data.Under(destination,Path.GetFileName(child)));
        }
        static bool CopyPrefixMatches(string partial,string source,byte[] a,byte[] b,bool exactFiles=false)
        {
            var staged=Data.CheckedAttributes(partial);
            var full=Data.CheckedAttributes(source);
            if(!staged.HasValue||!full.HasValue||
                (staged.Value&FileAttributes.Directory)!=(full.Value&FileAttributes.Directory))return false;
            if((staged.Value&FileAttributes.Directory)!=0)
            {
                foreach(string child in Data.Entries(partial))
                    if(!CopyPrefixMatches(Data.Under(partial,Path.GetFileName(child)),Data.Under(source,Path.GetFileName(child)),a,b,exactFiles))
                        return false;
                return true;
            }
            using(var part=new FileStream(Data.IoPath(partial),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var original=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(part.Length>original.Length||(exactFiles&&part.Length!=original.Length))return false;
                int count;
                while((count=part.Read(a,0,a.Length))>0)
                {
                    int received=0;
                    while(received<count)
                    {
                        int n=original.Read(b,received,count-received);
                        if(n==0)return false;
                        received+=n;
                    }
                    for(int i=0;i<count;i++)if(a[i]!=b[i])return false;
                }
                return true;
            }
        }
        static bool IsCurrentCopy(DeploymentMove move,CopyStagingIntent r)
        {
            if(move==null||move.node==null||move.node.hash!=r.node.hash||
                move.node.directory!=r.node.directory)return false;
            string from=CanonicalMovePath(move.source),to=CanonicalMovePath(move.destination);
            return (String.Equals(from,r.source,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(to,r.destination,StringComparison.OrdinalIgnoreCase))||
                (String.Equals(to,r.source,StringComparison.OrdinalIgnoreCase)&&
                    String.Equals(from,r.destination,StringComparison.OrdinalIgnoreCase));
        }
        // A failed recursive delete can leave only some of a directory's
        // children. An exact subtree of the independently verified full
        // copy is redundant; a truncated/changed file or extra child is
        // NOT. Never apply the prefix rule for scratch copies to deletion.
        static void VerifyRedundantSubset(string source,string full)
        {
            if(!CopyPrefixMatches(source,full,new byte[65536],new byte[65536],true))
                throw new IOException("이동 후 남은 원본에 완전한 사본과 다른 파일이 있습니다. 모든 파일을 보존합니다.");
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct DuplicateFileAttributes { internal uint attributes; internal uint reparseTag; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
        static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle,int informationClass,out DuplicateFileAttributes value,uint size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,int informationClass,ref byte value,uint size);
        static Microsoft.Win32.SafeHandles.SafeFileHandle OpenDuplicateFile(string path,bool deleting)
        {
            Data.CheckedAttributes(path);
            // GENERIC_READ | DELETE (source), FILE_SHARE_READ, OPEN_EXISTING,
            // FILE_FLAG_OPEN_REPARSE_POINT. Do not delete by pathname after
            // releasing the verified source handle.
            var handle=CreateFileW(Data.IoPath(path),deleting?0x80010000u:0x80000000u,
                1,IntPtr.Zero,3,0x00200000u,IntPtr.Zero);
            if(handle.IsInvalid)
            {
                int error=System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                handle.Dispose();throw new IOException("중복 파일을 안전하게 열지 못했습니다: "+path,new System.ComponentModel.Win32Exception(error));
            }
            DuplicateFileAttributes attrs;
            if(!GetFileInformationByHandleEx(handle,9,out attrs,8)||
                (attrs.attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            {handle.Dispose();throw new IOException("중복 파일의 실제 핸들 형식이 올바르지 않습니다: "+path);}
            return handle;
        }
        static void DeleteExactDuplicateFile(string source,string full,Storage.RelocationFile sourceExpected=null,string sourceStamp=null,
            Storage.RelocationFile fullExpected=null,string fullStamp=null,Action verifyParents=null,
            VerifiedRecycle.ParentPins borrowedSource=null,VerifiedRecycle.ParentPins borrowedFull=null)
        {
            if(borrowedSource==null)CcmSaveArchive.NoLinks(source);
            if(borrowedFull==null)CcmSaveArchive.NoLinks(full);
            using(var sourceParents=borrowedSource==null?new VerifiedRecycle.ParentPins(source):null)
            using(var fullParents=borrowedFull==null?new VerifiedRecycle.ParentPins(full):null)
            using(var other=OpenDuplicateFile(full,false))
            using(var original=OpenDuplicateFile(source,true))
            using(var completeStream=new FileStream(other,FileAccess.Read,65536,false))
            using(var sourceStream=new FileStream(original,FileAccess.Read,65536,false))
            {
                BulkCleanup.FileIdentity(completeStream);BulkCleanup.FileIdentity(sourceStream);
                if(verifyParents!=null)verifyParents();
                if(sourceExpected!=null&&fullExpected!=null)
                {
                    if(sourceExpected.sha!=fullExpected.sha||sourceExpected.bytes!=fullExpected.bytes)
                        throw new IOException("검증한 이동 사본이 원본과 다릅니다.");
                    VerifiedRecycle.RequireOpenedFilePath(sourceStream,source);
                    VerifiedRecycle.RequireOpenedFilePath(completeStream,full);
                    VerifiedRecycle.VerifyApprovedFile(sourceStream,sourceExpected.bytes,sourceExpected.sha,sourceExpected.identity,sourceStamp);
                    VerifiedRecycle.VerifyApprovedFile(completeStream,fullExpected.bytes,fullExpected.sha,fullExpected.identity,fullStamp);
                }
                else if(sourceStream.Length!=completeStream.Length||
                    Data.HashOpen(sourceStream,System.Threading.CancellationToken.None)!=
                    Data.HashOpen(completeStream,System.Threading.CancellationToken.None))
                    throw new IOException("중복 파일의 실제 내용이 변경되었습니다. 파일을 보존합니다: "+source);
                // FileDispositionInfo: the exact verified object, not a
                // possibly replaced path. A locked/read-only file remains
                // in place; never change its permissions to force deletion.
                byte remove=1;
                if(borrowedSource==null)sourceParents.Verify();else borrowedSource.VerifyDirectParent();
                if(borrowedFull==null)fullParents.Verify();else borrowedFull.VerifyDirectParent();
                if(!SetFileInformationByHandle(original,4,ref remove,1))
                    throw new IOException("검증한 중복 파일을 제거하지 못했습니다: "+source,
                        new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
            }
        }
        static void RemoveRedundantSubset(string source,string full)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(full);
            var attributes=Data.CheckedAttributes(source);
            var reference=Data.CheckedAttributes(full);
            if(!attributes.HasValue||!reference.HasValue||
                (attributes.Value&FileAttributes.Directory)!=(reference.Value&FileAttributes.Directory))
                throw new IOException("중복 파일·폴더 상태가 변경되었습니다.");
            if((attributes.Value&FileAttributes.Directory)==0)
            {DeleteExactDuplicateFile(source,full);return;}
            string sourceIdentity=Storage.InstallDirectoryIdentity(source);
            string fullIdentity=Storage.InstallDirectoryIdentity(full);
            foreach(string child in Data.Entries(source))
            {
                Storage.RequireInstallDirectoryIdentity(source,sourceIdentity);
                Storage.RequireInstallDirectoryIdentity(full,fullIdentity);
                RemoveRedundantSubset(Data.Under(source,Path.GetFileName(child)),Data.Under(full,Path.GetFileName(child)));
            }
            // A new child or access error must prevent directory deletion.
            // Recursive deletion here would bypass the per-file proof.
            Storage.RequireInstallDirectoryIdentity(full,fullIdentity);
            Storage.RemoveEmptyInstallFolder(source,sourceIdentity);
            if(Data.CheckedAttributes(source).HasValue)
                throw new IOException("검증한 중복 폴더 정리가 완료되지 않았습니다.");
        }
        // Normal cross-volume movement has two complete, independently
        // verified inventories. Reopen only the exact recorded objects for
        // deletion; changed stamps get a digest check. Interrupted partial
        // copies still use the stricter recovery subset protocol.
        static void RemoveRecordedDuplicateTree(Storage.InstallShapeProof source,Storage.InstallShapeProof destination)
        {
            if(source.hash!=destination.hash||source.files.Count!=destination.files.Count||
                source.directories.Count!=destination.directories.Count)
                throw new IOException("이동 사본의 파일 목록이 다릅니다.");
            var sourceDirectories=source.directories.ToDictionary(x=>x.Key.Length==0?source.root:Path.Combine(source.root,x.Key),
                x=>x.Value,StringComparer.OrdinalIgnoreCase);
            var destinationDirectories=destination.directories.ToDictionary(x=>x.Key.Length==0?destination.root:Path.Combine(destination.root,x.Key),
                x=>x.Value,StringComparer.OrdinalIgnoreCase);
            foreach(var group in source.files.GroupBy(x=>x.Key.Length==0?"":Path.GetDirectoryName(x.Key)??"",StringComparer.OrdinalIgnoreCase))
            {
                // Packed root files use their original one-file path.
                string first=group.First().Key;
                string firstFrom=first.Length==0?source.root:Path.Combine(source.root,first);
                string firstTo=first.Length==0?destination.root:Path.Combine(destination.root,first);
                using(var fromParents=first.Length==0?null:new VerifiedRecycle.ParentPins(firstFrom))
                using(var toParents=first.Length==0?null:new VerifiedRecycle.ParentPins(firstTo))
                {
                    foreach(var pair in group)
                    {
                        Storage.RelocationFile target;
                        if(!destination.files.TryGetValue(pair.Key,out target))
                            throw new IOException("검증한 이동 사본의 파일이 누락됐습니다.");
                        string from=pair.Key.Length==0?source.root:Path.Combine(source.root,pair.Key);
                        string to=pair.Key.Length==0?destination.root:Path.Combine(destination.root,pair.Key);
                        string a,b;
                        source.contentStamps.TryGetValue(pair.Key,out a);destination.contentStamps.TryGetValue(pair.Key,out b);
                        DeleteExactDuplicateFile(from,to,pair.Value,a,target,b,()=>{
                            if(fromParents==null)
                            {
                                Storage.RequireShapeProofParents(source,pair.Key);
                                Storage.RequireShapeProofParents(destination,pair.Key);
                            }
                            else if(!fromParents.MatchRecordedDirectories(source.root,sourceDirectories)||
                                !toParents.MatchRecordedDirectories(destination.root,destinationDirectories))
                                throw new IOException("이동 사본 상위 폴더가 변경됐습니다.");
                        },fromParents,toParents);
                    }
                }
            }
            foreach(var pair in source.directories.OrderByDescending(p=>p.Key.Length))
            {
                string folder=pair.Key.Length==0?source.root:Path.Combine(source.root,pair.Key);
                Storage.RemoveEmptyInstallFolder(folder,pair.Value);
                if(Data.CheckedAttributes(folder).HasValue)
                    throw new IOException("이동 후 원본 폴더가 비어 있지 않습니다. 남은 파일을 보존합니다.");
            }
        }
        void ReconcileCopyStaging(Journal original,Journal pending,bool preserveChanges=false,string journalSha=null)
        {
            var endpoints=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var moves=new Dictionary<string,List<DeploymentMove>>(StringComparer.OrdinalIgnoreCase);
            foreach(var move in original.moves)
            {
                string source=CanonicalMovePath(move.source),destination=CanonicalMovePath(move.destination);
                endpoints.Add(source);endpoints.Add(destination);
                foreach(string key in new[]{source+"\n"+destination,destination+"\n"+source})
                {
                    List<DeploymentMove> list;
                    if(!moves.TryGetValue(key,out list))moves[key]=list=new List<DeploymentMove>();
                    list.Add(move);
                }
            }
            var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var records=new List<Tuple<string,string,CopyStagingIntent>>();
            foreach(string path in CopyStagingRecords())
            {
                string sha;
                var r=ReadRecoveryRecord<CopyStagingIntent>(path,out sha);
                Guid token;
                if(r==null||r.node==null||!Guid.TryParseExact(r.token,"N",out token)||
                    !String.Equals(Path.GetFileName(path),CopyStagingPrefix+r.token+".json",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("복사 준비 기록의 형식이 올바르지 않습니다.");
                string source=CanonicalMovePath(r.source),dest=CanonicalMovePath(r.destination);
                string expectedPartial=dest+".moving-"+r.token;
                List<DeploymentMove> candidates;
                if(!moves.TryGetValue(source+"\n"+dest,out candidates)||
                    !candidates.Any(m=>m.node.hash==r.node.hash&&m.node.directory==r.node.directory)||
                    !String.Equals(CanonicalMovePath(r.partial),expectedPartial,StringComparison.OrdinalIgnoreCase)||
                    !known.Add(expectedPartial))
                    throw new IOException("복사 준비 기록이 이동 저널과 일치하지 않습니다.");
                ValidateMovePath(source,original.gameRoot);ValidateMovePath(dest,original.gameRoot);
                ValidateMovePath(expectedPartial,original.gameRoot);
                r.source=source;r.destination=dest;r.partial=expectedPartial;
                records.Add(Tuple.Create(path,sha,r));
            }
            // Do not guess ownership of staging names from older builds.
            // Report them explicitly, preserving all bytes for review.
            foreach(var group in endpoints.GroupBy(Path.GetDirectoryName,StringComparer.OrdinalIgnoreCase))
            {
                var attrs=Data.CheckedAttributes(group.Key);
                if(!attrs.HasValue||(attrs.Value&FileAttributes.Directory)==0)continue;
                var names=new HashSet<string>(group.Select(Path.GetFileName),StringComparer.OrdinalIgnoreCase);
                foreach(string child in Data.Entries(group.Key))
                {
                    string name=Path.GetFileName(child);
                    int split=name.LastIndexOf(".moving-",StringComparison.OrdinalIgnoreCase);
                    Guid token;
                    if(split<0||!names.Contains(name.Substring(0,split))||
                        !Guid.TryParseExact(name.Substring(split+8),"N",out token))continue;
                    if(!known.Contains(CanonicalMovePath(child)))
                    {
                        if(!preserveChanges)
                            throw new IOException("소유권 기록이 없는 복사 임시 파일을 보존했습니다. 확인 후 복구하세요: "+child);
                        // Only a sibling with the exact journal endpoint
                        // name and a valid copy token is eligible. Preserve
                        // rather than delete an old build's unknown scratch.
                        ValidateMovePath(child,original.gameRoot);
                        PreserveMoveConflict(child,Node(child,""),null,journalSha);
                    }
                }
            }
            foreach(var record in records)
            {
                var r=record.Item3;
                if(Data.Hash(record.Item1)!=record.Item2)throw new IOException("복사 준비 기록이 변경되었습니다.");
                if(preserveChanges)
                {
                    // The validated sidecar's scratch may contain unique
                    // bytes after an interrupted copy. Keep it and the
                    // intent together; the inverse resolver can recover
                    // an exact node from the preserved copy if necessary.
                    var actual=Node(r.partial,"");
                    PreserveMoveConflict(r.partial,actual,r.node,journalSha);
                    PreserveMoveConflict(record.Item1,new OwnedFile{hash=record.Item2},null,journalSha);
                    continue;
                }
                if(Data.CheckedAttributes(r.partial).HasValue)
                {
                    VerifyNode(r.source,r.node);
                    var observed=Node(r.partial,"");
                    if(!CopyPrefixMatches(r.partial,r.source,new byte[65536],new byte[65536]))
                        throw new IOException("복사 임시 파일에 원본과 다른 데이터가 있습니다. 파일을 보존합니다: "+r.partial);
                    VerifyNode(r.source,r.node);
                    VerifyNode(r.partial,observed);
                    Storage.RetireExactInstallShape(r.partial,ShapeHash(observed));
                    if(Data.CheckedAttributes(r.partial).HasValue)throw new IOException("복사 임시 파일 정리가 완료되지 않았습니다.");
                }
                else
                {
                    // A sidecar can exist with no scratch after publication
                    // but before source cleanup completes. Only the last
                    // pending move can own this destructive cleanup.
                    if(records.Count!=1||!IsCurrentCopy(pending.moves.LastOrDefault(),r))
                        throw new IOException("현재 미완료 이동과 복사 준비 기록이 일치하지 않습니다.");
                    var source=Node(r.source,"");
                    var dest=Node(r.destination,"");
                    if(dest.hash!=null)
                    {
                        VerifyNode(r.destination,r.node);
                        if(source.hash!=null&&(source.hash!=r.node.hash||source.directory!=r.node.directory))
                        {
                            if(!r.node.directory||!source.directory||
                                r.source.StartsWith(r.destination.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||
                                r.destination.StartsWith(r.source.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                                throw new IOException("이동 후 남은 원본이 확인된 폴더 사본과 일치하지 않습니다.");
                            VerifyRedundantSubset(r.source,r.destination);
                            VerifyNode(r.destination,r.node);
                            if(Data.Hash(record.Item1)!=record.Item2)
                                throw new IOException("복사 준비 기록이 변경되었습니다.");
                            RemoveRedundantSubset(r.source,r.destination);
                            VerifyNode(r.destination,r.node);
                            if(Data.CheckedAttributes(r.source).HasValue)
                                throw new IOException("중복 원본 정리가 완료되지 않았습니다.");
                        }
                    }
                    else VerifyNode(r.source,r.node);
                }
                if(Data.Hash(record.Item1)!=record.Item2)throw new IOException("복사 준비 기록이 변경되었습니다.");
                File.Delete(Data.IoPath(record.Item1));
            }
        }
        internal void CopyJournaledNode(string source,string destination,OwnedFile expected)
        {CopyJournaledNode(source,destination,expected,null);}
        void CopyJournaledNode(string source,string destination,OwnedFile expected,CcmVerifiedMoveHashes moveHashes)
        {
            var record=RecordCopyStaging(source,destination,expected);
            string path=Data.Under(transaction,CopyStagingPrefix+record.token+".json");
            string sha=Data.Hash(path);
            CopyDeploymentNodeCore(source,destination,expected,record.partial,true,moveHashes);
            if(Data.CheckedAttributes(record.partial).HasValue||Data.Hash(path)!=sha)
                throw new IOException("복사 준비 기록을 확인하지 못했습니다.");
            File.Delete(Data.IoPath(path));
        }
        void RemoveJournaledDuplicate(string redundant,string full,OwnedFile expected)
        {
            // Rollback itself can be interrupted during duplicate removal.
            // Publish the reverse sidecar before touching any directory.
            var record=RecordCopyStaging(redundant,full,expected);
            string path=Data.Under(transaction,CopyStagingPrefix+record.token+".json");
            string sha=Data.Hash(path);
            VerifyNode(full,expected);VerifyNode(redundant,expected);
            VerifyRedundantSubset(redundant,full);
            RemoveRedundantSubset(redundant,full);
            VerifyNode(full,expected);
            if(Data.CheckedAttributes(redundant).HasValue||
                Data.CheckedAttributes(record.partial).HasValue||Data.Hash(path)!=sha)
                throw new IOException("중복 사본 제거 기록을 확인하지 못했습니다.");
            File.Delete(Data.IoPath(path));
        }
        void MoveJournaledNode(string source,string destination,OwnedFile expected)
        {MoveJournaledNode(source,destination,expected,null);}
        void MoveJournaledNode(string source,string destination,OwnedFile expected,CcmVerifiedMoveHashes moveHashes)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            if(Storage.SameVolume(source,destination))
            {
                // The verified mover already checks both final paths.
                string shape=ShapeHash(expected);
                if(moveHashes!=null&&expected.directory)
                {
                    Storage.MoveFreshJournalDirectory(source,destination,shape,moveHashes.TryReleasedDigest);
                    return;
                }
                var proof=moveHashes==null?null:Storage.CaptureInstallShapeProof(source,shape,moveHashes.TryReleasedDigest);
                var moved=Storage.MoveRecordedInstallShape(source,destination,shape,proof);
                if(currentRecoveryHashes!=null)currentRecoveryHashes.RecordVerifiedCopy(moved);
            }
            else CopyJournaledNode(source,destination,expected,moveHashes);
        }
        // This exact copy/publish/delete branch is also independently exercised
        // on synthetic same-volume paths, without pretending to test a
        // physical cross-volume transition or bypassing the transition gate.
        internal static void CopyDeploymentNode(string source,string destination,OwnedFile expected
            )
        {
            CopyDeploymentNodeCore(source,destination,expected,destination+".moving-"+Guid.NewGuid().ToString("N"),
                false,null
                );
        }
        static void CopyDeploymentNodeCore(string source,string destination,OwnedFile expected,
            string partial,bool tracked,CcmVerifiedMoveHashes moveHashes
            )
        {
            if(expected==null||expected.hash==null)throw new InvalidDataException("Missing deployment digest.");
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            string shape=ShapeHash(expected);
            var sourceProof=moveHashes==null?Storage.CaptureInstallShapeProof(source,shape):
                Storage.CaptureInstallShapeProof(source,shape,moveHashes.TryReleasedDigest);
            Storage.InstallShapeProof destinationProof=null;
            if(File.Exists(Data.IoPath(destination))||Directory.Exists(Data.IoPath(destination)))
                throw new IOException("이동 대상에 파일이 이미 있습니다: "+destination);
            try
            {
                Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(partial)));
                CopyDeploymentTreeNew(source,partial);
                var partialProof=Storage.CaptureInstallShapeProof(partial,shape);
                destinationProof=Storage.MoveRecordedInstallShape(partial,destination,shape,partialProof);
            }
            catch
            {
                // Tracked scratch is retained for the journal recovery check;
                // only proven duplicate bytes may be removed there.
                if(!tracked&&Data.CheckedAttributes(partial).HasValue)
                    Console.Error.WriteLine("Unverified move preparation retained: "+partial);
                throw;
            }
            // Both nodes must still match the journal before removing the
            // original. On failure preserve both; recovery must not discard
            // a divergent node or claim that an interrupted move succeeded.
            destinationProof=Storage.RefreshInstallShapeProof(destination,destinationProof);
            sourceProof=Storage.RefreshInstallShapeProof(source,sourceProof);
            RemoveRecordedDuplicateTree(sourceProof,destinationProof);
            destinationProof=Storage.RefreshInstallShapeProof(destination,destinationProof);
            if(Data.CheckedAttributes(source).HasValue)
                throw new IOException("복사 이동의 중복 원본 정리가 완료되지 않았습니다.");
            if(moveHashes!=null)moveHashes.RecordVerifiedCopy(destinationProof);
        }
        void MoveRecorded(Journal journal, string source, string destination,MoveJournalWriter writer=null,Func<string,string> hashReader=null,Action<string> beforeMove=null,OwnedFile expectedNode=null,CcmVerifiedMoveHashes moveHashes=null)
        {
            var node = Node(source, "",null,hashReader);
            if(expectedNode!=null&&ShapeHash(node)!=ShapeHash(expectedNode))
                throw new IOException("The recorded movement source changed before journaling: "+source);
            if (node.hash == null) return;
            if (File.Exists(Data.IoPath(destination)) || Directory.Exists(Data.IoPath(destination)))
                throw new IOException("이동 대상에 파일이 이미 있습니다: " + destination);
            ValidateMovePath(source, journal.gameRoot); ValidateMovePath(destination, journal.gameRoot);
            var move=new DeploymentMove { source = source, destination = destination, node = node };
            if(writer!=null){writer.Record(move);journal.moves.Add(move);}
            else
            {
                journal.moves.Add(move);
                Data.Write(Path.Combine(transaction, "journal.json"), journal);
            }
            if(beforeMove!=null)beforeMove(source);
            MoveJournaledNode(source, destination, node,moveHashes);
        }
        internal static List<OwnedFile> VerifiedDeploymentNodes(string gameRoot,
            IEnumerable<string> containers,IEnumerable<OwnedFile> files,Func<string,string> hashReader=null)
        {
            var observed=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var managed=containers.Select(relative=>Node(Target(gameRoot,relative),relative,observed,hashReader)).ToList();
            foreach(var file in files)
            {
                string hash;
                if(!observed.TryGetValue(ResolveTarget(gameRoot,file.path,true),out hash)||
                    !String.Equals(hash,file.hash,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("적용 완료 전 파일 검증값이 다릅니다: "+file.path);
            }
            return managed;
        }
        internal static List<string> CreatedDeploymentDirectories(string gameRoot,
            IEnumerable<string> before,IEnumerable<OwnedFile> files)
        {
            var created=new List<string>(before);
            var listed=new HashSet<string>(created,StringComparer.Ordinal);
            var inspected=new HashSet<string>(StringComparer.Ordinal);
            foreach(var file in files)
                for(string parent=Path.GetDirectoryName(file.path);
                    parent!=null&&!parent.Equals(@"Maps\Campaign",StringComparison.OrdinalIgnoreCase)&&
                    !parent.Equals("Mods",StringComparison.OrdinalIgnoreCase);parent=Path.GetDirectoryName(parent))
                {
                    // This is a single pre-move scan, not a long-lived
                    // filesystem cache. Actual move paths are validated again.
                    if(!inspected.Add(parent))break;
                    if(!Directory.Exists(Data.IoPath(Target(gameRoot,parent)))&&listed.Add(parent))
                        created.Add(parent);
                }
            return created;
        }
        // Explicitly create only missing parents outside movable map/mod
        // containers. Existing parents (even those listed in older state)
        // are never adopted as newly owned directories.
        static Dictionary<string,string> PrepareOwnedDeploymentParents(string gameRoot,State before,IEnumerable<OwnedFile> files)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            if(String.Equals(before.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)&&before.createdDirectoryIdentities!=null)
                foreach(var pair in before.createdDirectoryIdentities)result.Add(pair.Key,pair.Value);
            var parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var file in files)
                for(string p=Path.GetDirectoryName(Container(file.path));p!=null&&
                    !p.Equals(@"Maps\Campaign",StringComparison.OrdinalIgnoreCase)&&
                    !p.Equals("Mods",StringComparison.OrdinalIgnoreCase);p=Path.GetDirectoryName(p))
                    parents.Add(p);
            foreach(string relative in parents.OrderBy(p=>p.Length))
            {
                string path=Target(gameRoot,relative);
                CcmSaveArchive.NoLinks(path);
                if(Data.CheckedAttributes(path).HasValue)continue;
                string parent=Path.GetDirectoryName(path);
                CcmSaveArchive.NoLinks(parent);
                Directory.CreateDirectory(Data.IoPath(parent));
                string identity=Storage.TryCreateOwnedInstallDirectory(path);
                if(identity!=null)result[relative]=identity;
            }
            return result;
        }
        void RequireManagedMutationAccess(State before,Campaign item,string gameRoot)
        {
            if(before.active!=null&&!String.Equals(before.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("활성 캠페인의 게임 경로와 다릅니다.");
            // An already deployed identical version has no physical movement.
            if(item!=null&&before.active==item.id&&before.versionKey==item.versionKey&&before.movedDeployment)
                return;
            Storage.RequirePublicationAccess(statePath);
            Storage.RequireTargetMutationAccess(Data.Under(Root,"managed-permission-probe"),false,true,false);
            var incoming=(item==null?new List<OwnedFile>():DeploymentFiles(item.files))
                .ToLookup(f=>Container(f.path),StringComparer.OrdinalIgnoreCase);
            var outgoing=new HashSet<string>(before.files.Select(f=>Container(f.path)),StringComparer.OrdinalIgnoreCase);
            var permissionPaths=outgoing.Concat(incoming.Select(g=>g.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int permissionDone=0;
            TransitionIoProgress.Mark("게임·보관 경로 권한 확인 중",0,permissionPaths.Count);
            foreach(string relative in permissionPaths)
            {
                string target=Target(gameRoot,relative);
                var files=incoming[relative].ToList();
                bool createFile=files.Any(f=>String.Equals(f.path,relative,StringComparison.OrdinalIgnoreCase)&&!f.directory);
                bool createDirectory=files.Any(f=>!String.Equals(f.path,relative,StringComparison.OrdinalIgnoreCase)||f.directory);
                if(files.Count==0&&outgoing.Contains(relative))
                {
                    var original=before.originals.FirstOrDefault(f=>String.Equals(f.path,relative,StringComparison.OrdinalIgnoreCase));
                    if(original!=null&&original.hash!=null)
                    {createDirectory=original.directory;createFile=!original.directory;}
                    else if(before.originals.Any(f=>f.hash!=null&&f.path.StartsWith(relative+"\\",StringComparison.OrdinalIgnoreCase)))
                        createDirectory=true;
                }
                Storage.RequireTargetMutationAccess(target,createFile,createDirectory,true);
                TransitionIoProgress.Step(++permissionDone,permissionPaths.Count,relative);
            }
        }
        void Transition(Campaign item, string gameRoot
            , Action<WorkProgress> progress = null,State replaceBroken=null)
        {
            using(TransitionIoProgress.Enter(progress))
            using(CcmTransitionGate.Enter(Root,gameRoot))
            {
            TransitionIoProgress.Mark("전환 준비 및 적용 상태 확인 중");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var stages = new List<object>();
            string currentStage = "prepare";
            long stageStart = 0;
            Action<string> phase = next => {
                long now = watch.ElapsedMilliseconds;
                stages.Add(new { stage = currentStage, milliseconds = now - stageStart });
                currentStage = next; stageStart = now;
                switch(next)
                {
                    case "verify-locks":TransitionIoProgress.Mark("게임 및 보관 파일 잠금 확인 중");break;
                    case "verify-active-files":TransitionIoProgress.Mark("이전 캠페인 적용 파일 검증 중");break;
                    case "verify-locks-and-originals":TransitionIoProgress.Mark("기존 원본 백업 검증 중");break;
                    case "verify-stored-files":TransitionIoProgress.Mark("새 캠페인 보관 파일 검증 중");break;
                    case "return-previous-deployment":TransitionIoProgress.Mark("이전 캠페인 보관소로 반환 중");break;
                    case "move-new-deployment":TransitionIoProgress.Mark("새 캠페인 이동 중");break;
                    case "restore-originals":TransitionIoProgress.Mark("게임 원본 복원 중");break;
                    case "verify-final-deployment":TransitionIoProgress.Mark("적용 결과 파일 검증 중");break;
                    case "commit-state":TransitionIoProgress.Mark("적용 상태 확정 중");break;
                    case "recover":TransitionIoProgress.Mark("실패한 전환 안전 복구 중");break;
                    case "archive-completed-journal":TransitionIoProgress.Mark("완료 전환 기록 보관 중");break;
                }
            };
            bool completed = false;
            bool gameAndSaveCommitted = false;
            CcmPreparedSaveObservation preparedSaveObservation=null;
            State before=null;
            try
            {
                LastBankSnapshot = null;
                LastBankWarning = null;
                bool? oneShotBackup = BackupThisTransition;
                BackupThisTransition = null;
                bool skipBankSidecars = SkipBankSidecarsThisTransition;
                SkipBankSidecarsThisTransition = false;
                string selectedMode = CampaignApplyMode.Valid(SelectedApplyModeForTransition)
                    ? SelectedApplyModeForTransition : null;
                bool verifiedMenu=VerifiedMenuForNextActivation;
                VerifiedMenuForNextActivation=false;
                before = Current();
                if(replaceBroken!=null)
                {
                    if(!Data.SameState(before,replaceBroken)||String.IsNullOrWhiteSpace(before.active))
                        throw new IOException("선택 후 적용 기록이 변경되었습니다. 다시 선택해 주세요.");
                    CampaignMissionGuard.RefuseIfConfirmed(before,verifiedMenu);
                    before=ReplacementBaseline(before,gameRoot);
                }
                // Known permission failures must precede Save/Bank sidecars,
                // original backups and journal creation. Later permission
                // changes still use the existing recovery transaction.
                RequireManagedMutationAccess(before,item,gameRoot);
                bool transitioning = replaceBroken!=null || before.active != (item == null ? null : item.id) ||
                    (item != null && (before.versionKey != item.versionKey ||
                        selectedMode != null && before.applyMode != selectedMode));
                if (transitioning)
                {
                    // Both entering AND leaving a CCM must have a pinned
                    // Documents source before any map/mod/Bank mutation.
                    // Otherwise RestoreBase/uninstall could silently skip
                    // the outgoing Save backup when the source is unknown.
                    var outgoing=String.IsNullOrWhiteSpace(before.active)||
                        String.IsNullOrWhiteSpace(before.versionKey)?null:
                        FindVersion(before.active,before.versionKey);
                    if(item!=null&&CampaignApplyMode.ForCcm(item)||
                        outgoing!=null&&CampaignApplyMode.ForCcm(outgoing))
                    {
                        if(String.IsNullOrWhiteSpace(CcmSaveDocuments)||
                            !Directory.Exists(CcmSaveDocuments))
                            throw new IOException("CCM 적용·해제 전 Documents 원본 경로를 확인하지 못했습니다. 물리 맵/모드를 변경하지 않고 전환을 거부합니다.");
                        CcmSaveArchive.NoLinks(CcmSaveDocuments);
                    }
                    // Do not block merely because SC2.exe is running. Refuse
                    // only when SC2_x64 actually owns an active CCM map/mod
                    // lock, before any bank checkpoint or custody ledger write.
                    CampaignMissionGuard.RefuseIfConfirmed(before,verifiedMenu);
                    if(replaceBroken==null)CaptureCcmSaves(before.active,before.versionKey);
                    // The baseline must precede all game/Bank deployment.
                    // Persist it in a pending CASE20-managed file first;
                    // publish observation.json only after the new state is
                    // committed. No user Save/Bank file is modified here.
                    if(item!=null&&CampaignApplyMode.ForCcm(item))
                        preparedSaveObservation=CcmSaveArchive.PrepareActivation(
                            Root,CcmSaveDocuments,item);
                    if(skipBankSidecars||replaceBroken!=null)
                    {
                        // Selected "뱅크 백업 없이 진행" means exactly that.
                        // Do not misreport an intentionally skipped backup as
                        // failed, or let a global preference create a copy.
                    }
                    else if(BankSidecarsPaused)
                    {
                        LastBankWarning=String.IsNullOrWhiteSpace(BankPauseReason) ?
                            "뱅크 전환 미완료 기록이 있어 뱅크 작업을 보류했습니다." :
                            BankPauseReason;
                    }
                    else if(BankSidecarsOptional)
                    {
                        try { PrepareBankSidecars(before,item,gameRoot,progress,oneShotBackup,selectedMode); }
                        catch(Exception bankError)
                        {
                            if(bankError is OperationCanceledException ||
                                bankError is OutOfMemoryException) throw;
                            // Never treat a Bank registry, backup, missing
                            // owner or custody error as a game deployment
                            // failure. No live Bank is overwritten here.
                            LastBankSnapshot=null;
                            LastBankWarning=bankError.Message;
                        }
                    }
                    else PrepareBankSidecars(before,item,gameRoot,progress,oneShotBackup,selectedMode);
                }
                IOException archiveError=TransitionCore(item, gameRoot, progress, phase, selectedMode,replaceBroken,before);
                if(preparedSaveObservation!=null)
                {
                    CcmSaveArchive.CommitActivation(preparedSaveObservation);
                }
                else if(transitioning&&item!=null&&!ObserveCcmSaves(item,true))
                    throw new IOException(LastCcmSaveBackup??
                        "CCM 전환 후 세이브 적용 시점 확인 실패. 완료를 표시하지 않습니다.");
                // Do not report the activation as complete before its Save
                // observation has committed. A failed observation leaves a
                // durable pending blocker even if deployment already changed.
                gameAndSaveCommitted=true;
                if(archiveError!=null)
                    throw new IOException((item==null?"기본 캠페인 파일은 정상 복원됐습니다. ":"캠페인 적용 파일과 세이브 기준은 정상 반영됐습니다. ")+"전환 완료 기록만 정리되지 않았습니다. 파일 점유를 해제한 뒤 전환 복구를 실행하세요.",archiveError);
                completed = true;
            }
            catch(Exception operationFailure)
            {
                if(!completed&&!gameAndSaveCommitted&&preparedSaveObservation!=null)
                {
                    try
                    {
                        // Never remove a durable pending baseline if the
                        // deployment transaction/active state is uncertain.
                        // It must block launch rather than manufacture a
                        // later "activation" timestamp.
                        var current=Current();
                        var prior=replaceBroken??before;
                        bool returnedToBefore=!Directory.Exists(transaction)&&
                            current.active==prior.active&&
                            current.versionKey==prior.versionKey&&
                            current.applyMode==prior.applyMode;
                        if(!returnedToBefore)
                            throw new IOException("캠페인 전환 복구 상태가 확정되지 않아 적용 전 세이브 기록을 보존합니다.");
                        CcmSaveArchive.AbortActivation(preparedSaveObservation);
                    }
                    catch(Exception recoveryError)
                    {
                        throw new IOException("캠페인 전환 실패 후 세이브 관찰 보류 상태를 해제하지 못했습니다. 실행을 차단한 채 적용·복구 상태를 확인해야 합니다.",
                            new AggregateException(operationFailure,recoveryError));
                    }
                }
                throw;
            }
            finally
            {
                phase("finished");
                try {
                    string timingPath=Path.Combine(Root,"last-activation-timing.json");
                    WriteBoundJson(timingPath,new {
                        completed = completed, totalMilliseconds = watch.ElapsedMilliseconds, stages = stages },OptionalStateProof(timingPath));
                }
                catch (Exception error) { Console.Error.WriteLine("Activation timing could not be saved: " + error.Message); }
            }
            }
        }
        void PrepareBankSidecars(State before,Campaign item,string gameRoot,
            Action<WorkProgress> progress,bool? oneShotBackup,string selectedMode=null)
        {
            if(selectedMode==CampaignApplyMode.CcmFull)return;
            string documents=BankBackupDocumentsPath;
            bool preparedBankSwitch=BankPlacement.IsFullyPrepared(Root,documents,
                before.active,item==null?null:item.id);
            if(!preparedBankSwitch&&before.applyMode==CampaignApplyMode.CcmFull)return;
            string to=item==null?null:item.id;
            string choice=before.applyMode==CampaignApplyMode.CcmFull||oneShotBackup==false?null:
                BankTransitionBackup.Resolve(Root,before.active,before.applyMode)??
                    (oneShotBackup==true?BankTransitionBackup.Normal:null);
            if(preparedBankSwitch)
                CcmBankCustody.ValidatePreparedHandoff(Root,documents,
                    before.active,to);
            // Direct file-only releases (including a dedicated handoff) still
            // honor opt-in checkpoints, without changing Bank placement.
            if(!preparedBankSwitch&&(selectedMode==CampaignApplyMode.Conflict||
                before.applyMode==CampaignApplyMode.Conflict&&item==null))
            {
                try{
                    string snapshot;
                    BankTransitionBackup.TakeSelected(Root,documents,gameRoot,before.active,to,choice,progress,out snapshot);
                    LastBankSnapshot=snapshot;
                }catch(Exception error){
                    if(error is OperationCanceledException||error is OutOfMemoryException)throw;
                    LastBankWarning=error.Message;
                }
                return;
            }
            // A verified Bank placement already has its own full-account ZIP.
            if(preparedBankSwitch)choice=null;
            bool backupOn=choice!=null&&!String.IsNullOrWhiteSpace(before.active);
            string[] ccmIds=CcmBankScope.InstalledCcmIds(this);
            var leaving=preparedBankSwitch ? new List<CcmBankCustodyItem>() :
                CcmBankCustody.ValidateHandoff(Root,documents,ccmIds,
                    before.active,to,backupOn);
            // Only the outgoing CCM may generate an automatic checkpoint.
            bool backupComplete=false;
            if(backupOn)
            {
                string snapshot;
                backupComplete=BankTransitionBackup.TakeSelected(Root,documents,gameRoot,
                    before.active,to,choice,progress,out snapshot);
                LastBankSnapshot=snapshot;
            }
            if(leaving.Count!=0 && !backupComplete)
                throw new IOException("현재 CCM 뱅크의 무결성 확인 백업이 없습니다. 뱅크만 보류합니다.");
            CcmBankCustody.RecordExit(Root,documents,leaving,item==null?CrossCustodyBeforePublish:null);
        }
        // Null means the verified deployment and its archival housekeeping
        // both completed. A returned IO error is ONLY a verified committed
        // deployment whose completed journal could not be archived.
        State ReplacementBaseline(State recorded,string gameRoot)
        {
            var baseline=new State();
            if(String.IsNullOrWhiteSpace(gameRoot)||!String.Equals(recorded.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase)||
                !File.Exists(Path.Combine(gameRoot,"StarCraft II.exe")))return baseline;
            var paths=new HashSet<string>((recorded.files??new List<OwnedFile>())
                .Where(f=>f!=null&&!String.IsNullOrWhiteSpace(f.path)).Select(f=>Container(f.path)),StringComparer.OrdinalIgnoreCase);
            foreach(var node in recorded.managed??new List<OwnedFile>())
            {
                if(node==null||!paths.Remove(node.path))continue;
                Target(gameRoot,node.path);
                var original=(recorded.originals??new List<OwnedFile>()).FirstOrDefault(f=>f!=null&&
                    String.Equals(f.path,node.path,StringComparison.OrdinalIgnoreCase));
                if(original!=null&&String.IsNullOrEmpty(original.backup))original=null;
                if(original!=null&&original.hash!=null)
                {
                    try { VerifyNode(OriginalPath(original),original); }
                    catch(IOException){original=null;}
                    catch(InvalidDataException){original=null;}
                    catch(InvalidOperationException){original=null;}
                }
                if(original==null)
                {
                    if(node.hash==null||!MatchesNode(Target(gameRoot,node.path),node))continue;
                    original=new OwnedFile{path=node.path,backup="originals-v2\\"+Guid.NewGuid().ToString("N")+"\\"+node.path};
                }
                baseline.originals.Add(original);
                baseline.files.Add(node);
            }
            return baseline;
        }
        IOException TransitionCore(Campaign item, string gameRoot
            , Action<WorkProgress> progress, Action<string> phase, string selectedMode,State replaceBroken,State baseline)
        {
            using(var verifiedMoves=new CcmVerifiedMoveHashes())
            {
            if (Directory.Exists(transaction)) throw new InvalidOperationException("미완료 전환이 있습니다. 복구 후 다시 시도해 주세요.");
            MoveJournalWriter.JournalProof beforeProof;byte[] beforeBytes;
            var predecessor=CaptureActiveState(out beforeProof,out beforeBytes);
            if(replaceBroken!=null&&!Data.SameState(predecessor,replaceBroken))
                throw new IOException("적용 기록이 변경되었습니다. 다시 선택해 주세요.");
            var old=replaceBroken==null?predecessor:baseline;
            if (old.originals.Any(f => f.backup == null))
            {
                // Existing per-file journals/backups are upgraded by the proven legacy path once.
                LegacyTransition(item, gameRoot, progress, selectedMode);
                return null;
            }
            if (old.active != null && !String.Equals(old.gameRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("활성 캠페인의 게임 경로와 다릅니다.");
            var files = item == null ? new List<OwnedFile>() : DeploymentFiles(item.files);
            var oldPaths = old.files.Select(f => Container(f.path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var byContainer=files.ToLookup(f=>Container(f.path),StringComparer.OrdinalIgnoreCase);
            var newPaths = byContainer.Select(g=>g.Key).ToList();
            if(replaceBroken!=null&&item!=null&&item.id==predecessor.active&&item.versionKey==predecessor.versionKey)
            {
                // Active deployments normally have no second copy in deploy/.
                foreach(var node in predecessor.managed??new List<OwnedFile>())
                {
                    if(node==null||!byContainer.Contains(node.path))continue;
                    string destination=StoredPath(item,"deploy\\"+node.path);
                    if(!Data.CheckedAttributes(destination).HasValue&&
                        !TryRestoreFromCampaignPayload(item,node.path,node,destination))
                        throw new InvalidDataException("선택한 버전의 설치 파일이 없습니다. 원본 ZIP을 다시 선택해 주세요: "+node.path);
                }
            }
            var oldPathSet=new HashSet<string>(oldPaths,StringComparer.OrdinalIgnoreCase);
            var affected = oldPaths.Concat(newPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ExternalRootOverlay.RequireNoOverlap(Root,gameRoot,affected);
            phase("verify-locks");
            int lockDone=0,lockTotal=affected.Count+newPaths.Count;
            foreach (string relative in affected)
            {
                CheckLocks(Target(gameRoot,relative));
                TransitionIoProgress.Step(++lockDone,lockTotal,relative);
            }
            foreach (string relative in newPaths)
            {
                CheckLocks(StoredPath(item,"deploy\\"+relative));
                TransitionIoProgress.Step(++lockDone,lockTotal,relative);
            }
            // Lock checks run before our own no-write source leases. Keep the
            // exact verified identities until their journal entries are made;
            // do not re-read multi-gigabyte outgoing content immediately after
            // the same transaction already verified it.
            phase("verify-active-files");
            var observedHashes = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in old.managed) VerifyNode(Target(gameRoot, node.path), node, observedHashes,verifiedMoves.ReadSourceHash);
            if(replaceBroken==null)foreach (var file in old.files)
            {
                string path = Target(gameRoot, file.path), hash;
                if (!observedHashes.TryGetValue(path, out hash) && File.Exists(Data.IoPath(path))) hash = verifiedMoves.ReadSourceHash(path);
                if (!File.Exists(Data.IoPath(path)) || hash != file.hash)
                    throw new InvalidOperationException("이전 활성 파일이 외부에서 변경됐습니다. 보호를 위해 전환하지 않습니다: " + file.path);
            }
            if (item != null && old.active == item.id && old.versionKey == item.versionKey && old.movedDeployment)
            {
                // Files already match; a mode-only change still has to commit
                // after the caller's verified Bank handoff/backup has completed.
                if (selectedMode != null && old.applyMode != selectedMode)
                {
                    old.applyMode = selectedMode;
                    PublishActiveBytes(IdentityBytes(old),beforeProof);
                }
                return null;
            }
            phase("verify-locks-and-originals");
            var originals = old.originals.ToDictionary(f => f.path, f => f, StringComparer.OrdinalIgnoreCase);
            var previous = old.active == null ? null : FindVersion(old.active,old.versionKey);
            if(old.active!=null&&previous==null)throw new InvalidDataException("기존 활성 캠페인의 보관 버전을 찾을 수 없습니다.");
            if (old.movedDeployment)
                foreach (string relative in oldPaths)
                    if (File.Exists(Data.IoPath(StoredPath(previous, "deploy\\" + relative))) ||
                        Directory.Exists(Data.IoPath(StoredPath(previous, "deploy\\" + relative))))
                        throw new IOException("반환할 보관소 위치에 파일이 이미 있습니다: " + relative);
            string backupGroup = "originals-v2\\" + Guid.NewGuid().ToString("N") + "\\";
            foreach (string relative in affected)
            {
                OwnedFile original;
                if (originals.TryGetValue(relative, out original)) { VerifyNode(OriginalPath(original), original); continue; }
                if (progress != null) progress(new WorkProgress("최초 게임 원본 백업 중 · " + relative));
                string backup = Data.Under(Root, backupGroup + relative);
                original=CaptureOriginalBackup(Target(gameRoot,relative),backup,relative);
                original.backup=backupGroup+relative;
                originals.Add(relative, original);
            }
            phase("verify-stored-files");
            var verifyTimer=System.Diagnostics.Stopwatch.StartNew();
            int storedIndex=0;
            string storedRoot=files.Count==0?null:StoredPath(item,"deploy");
            string heldParent=null;
            VerifiedRecycle.ParentPins directoryLease=null;
            try{
            foreach(var file in files)
            {
                storedIndex++;
                if(progress!=null&&(storedIndex==1||storedIndex==files.Count||verifyTimer.ElapsedMilliseconds>=100))
                {
                    progress(new WorkProgress("보관 파일 확인 중 · "+Path.GetFileName(file.path),storedIndex-1,files.Count));
                    verifyTimer.Restart();
                }
                // Validate the whole chain on a directory change. Each open
                // still checks its leaf and the live pinned physical parent.
                string key=Data.ObservedPathKey(storedRoot,file.path);
                string parent=Path.GetDirectoryName(key);
                if(directoryLease==null||!String.Equals(parent,heldParent,StringComparison.Ordinal))
                {
                    if(directoryLease!=null){directoryLease.Dispose();directoryLease=null;}
                    string verified=Data.Under(storedRoot,file.path);
                    if(!String.Equals(verified,key,StringComparison.Ordinal))throw new IOException("설치 경로 불일치");
                    if(Path.GetPathRoot(verified).Length==3&&new DriveInfo(Path.GetPathRoot(verified)).DriveType==DriveType.Fixed)
                        directoryLease=new VerifiedRecycle.ParentPins(verified);
                    heldParent=parent;
                }
                if(directoryLease!=null){
                    directoryLease.VerifyDirectParent();
                    Data.CheckedAttributes(key);
                    verifiedMoves.VerifySource(key,file.hash);
                }else verifiedMoves.VerifySource(StoredPath(item,"deploy\\"+file.path),file.hash);
            }
            }finally{if(directoryLease!=null)directoryLease.Dispose();}
            var journal = new Journal { gameRoot = gameRoot, before = predecessor, paths = affected,
                moves = new List<DeploymentMove>() };
            AttachActiveBefore(journal,beforeProof,beforeBytes);
            RequireActiveBefore(journal);
            var journalWriter=new MoveJournalWriter(Path.Combine(transaction,"journal.json"),journal);
            journalWriter.BeginPreparedDirectory();
            string rootIdentity=Storage.InstallDirectoryIdentity(transaction);
            State committedState=null;
            try
            {
                phase("return-previous-deployment");
                var outgoingPlan=new List<DeploymentMove>();
                bool outgoingBatch=affected.Count>1;
                var outgoingEndpoints=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(outgoingBatch)
                {
                    foreach(string relative in affected)
                    {
                        bool returning=old.movedDeployment&&oldPathSet.Contains(relative);
                        string source=Target(gameRoot,relative),destination=returning?
                            StoredPath(previous,"deploy\\"+relative):Data.Under(transaction,"before\\"+relative);
                        if(!Data.CheckedAttributes(source).HasValue)continue;
                        if(Data.CheckedAttributes(destination).HasValue||!Storage.SameVolume(source,destination)||
                            !outgoingEndpoints.Add(CanonicalMovePath(source))||!outgoingEndpoints.Add(CanonicalMovePath(destination)))
                        {outgoingBatch=false;break;}
                        ValidateMovePath(source,journal.gameRoot);ValidateMovePath(destination,journal.gameRoot);
                        var node=Node(source,"",null,verifiedMoves.ReadSourceHash);
                        if(node.hash==null)throw new IOException("이전 캠페인 이동 원본이 사라졌습니다.");
                        outgoingPlan.Add(new DeploymentMove{source=source,destination=destination,node=node});
                    }
                    if(outgoingBatch)
                        foreach(string endpoint in outgoingEndpoints)
                            for(string parent=Path.GetDirectoryName(endpoint);parent!=null;parent=Path.GetDirectoryName(parent))
                                if(outgoingEndpoints.Contains(parent))outgoingBatch=false;
                }
                if(outgoingBatch&&outgoingPlan.Count>1)
                {
                    journalWriter.RecordRenameBatch(outgoingPlan);
                    journal.moves.AddRange(outgoingPlan);
                    int returned=0;
                    foreach(var move in outgoingPlan)
                    {
                        TransitionIoProgress.Mark("이전 캠페인 보관소로 반환 중",returned++,outgoingPlan.Count,Path.GetFileName(move.source));
                        verifiedMoves.ReleaseSourceForMove(move.source);
                        MoveJournaledNode(move.source,move.destination,move.node,verifiedMoves);
                    }
                }
                else
                {
                    int returned=0;
                    foreach (string relative in affected)
                    {
                        bool returnToLibrary = old.movedDeployment && oldPathSet.Contains(relative);
                        TransitionIoProgress.Mark(returnToLibrary?"이전 캠페인 보관소로 반환 중":"기존 적용 파일 정리 중",returned++,affected.Count,relative);
                        if (progress != null) progress(new WorkProgress(returnToLibrary ? "이전 캠페인 보관소로 반환 중" : "기존 적용 파일 정리 중",returned-1,affected.Count){detail=relative});
                        MoveRecorded(journal, Target(gameRoot, relative), returnToLibrary
                            ? StoredPath(previous, "deploy\\" + relative) : Data.Under(transaction, "before\\" + relative),journalWriter,
                             verifiedMoves.ReadSourceHash,verifiedMoves.ReleaseSourceForMove,moveHashes:verifiedMoves);
                    }
                }
                phase("move-new-deployment");
                var created=CreatedDeploymentDirectories(gameRoot,old.createdDirectories,files);
                var createdIdentities=PrepareOwnedDeploymentParents(gameRoot,old,files);
                int count = 0;
                List<DeploymentMove> renamePlan=null;
                if(newPaths.Count>1&&newPaths.All(relative=>Storage.SameVolume(
                    StoredPath(item,"deploy\\"+relative),Target(gameRoot,relative))))
                {
                    renamePlan=new List<DeploymentMove>();
                    foreach(string relative in newPaths)
                    {
                        string source=StoredPath(item,"deploy\\"+relative),destination=Target(gameRoot,relative);
                        var node=Node(source,"",null,verifiedMoves.ReadSourceHash);
                        if(node.hash==null)throw new IOException("Verified deployment source is missing.");
                        if(Data.CheckedAttributes(destination).HasValue)
                            throw new IOException("이동 대상에 파일이 이미 있습니다: "+destination);
                        ValidateMovePath(source,journal.gameRoot);ValidateMovePath(destination,journal.gameRoot);
                        renamePlan.Add(new DeploymentMove {source=source,destination=destination,node=node});
                    }
                    journalWriter.RecordRenameBatch(renamePlan);
                    journal.moves.AddRange(renamePlan);
                }
                int renameIndex=0;
                foreach (string relative in newPaths)
                {
                    if (progress != null) progress(new WorkProgress("새 캠페인 이동 중", count, files.Count));
                    if(renamePlan==null)
                        MoveRecorded(journal, StoredPath(item, "deploy\\" + relative), Target(gameRoot, relative),journalWriter,verifiedMoves.ReadSourceHash,verifiedMoves.ReleaseDirectorySource,moveHashes:verifiedMoves);
                    else
                    {
                        var move=renamePlan[renameIndex++];
                        verifiedMoves.ReleaseDirectorySource(move.source);
                        MoveJournaledNode(move.source,move.destination,move.node,verifiedMoves);
                    }
                    foreach (var file in byContainer[relative])
                    {
                        count++;
                    }
                }
                phase("restore-originals");
                foreach (string relative in oldPaths.Except(newPaths, StringComparer.OrdinalIgnoreCase))
                {
                    var original = originals[relative];
                    if (original.hash == null) continue;
                    string staged = Data.Under(transaction, "restore\\" + relative);
                    CopyVerifiedRecoveryNode(OriginalPath(original),staged,original);
                    // Keep the staged original write-locked from its expected
                    // SHA check through the durable move journal. Reuse that
                    // same identity for the journal instead of hashing again;
                    // release before rename so rollback/archive stay possible.
                    VerifyNode(staged, original,null,verifiedMoves.ReadSourceHash);
                    MoveRecorded(journal, staged, Target(gameRoot, relative),journalWriter,
                        verifiedMoves.ReadSourceHash,verifiedMoves.ReleaseSourceForMove,moveHashes:verifiedMoves);
                }
                phase("verify-final-deployment");
                var managed = VerifiedDeploymentNodes(gameRoot,newPaths,files,verifiedMoves.ReadFinalHash);
                foreach(string relative in oldPaths.Except(newPaths,StringComparer.OrdinalIgnoreCase))
                    VerifyNode(Target(gameRoot,relative),originals[relative]);
                phase("commit-state");
                committedState = new State { active = item == null ? null : item.id, movedDeployment = item != null,
                    applyMode = item == null ? null : selectedMode,
                    previousActive = item == null ? null : old.active == item.id ? old.previousActive : old.active,
                    versionKey = item == null ? null : item.versionKey, gameRoot = gameRoot,
                    files = files, originals = originals.Values.ToList(), createdDirectories = created, createdDirectoryIdentities=createdIdentities, managed = managed };
                if(item==null&&CrossStateBeforePublish!=null)CrossStateBeforePublish(committedState);
                PublishTransitionState(journal,journalWriter,committedState,beforeProof);
                journalWriter.Commit();
                journal.committed=true;
            }
            catch(Exception operationError)
            {
                // Release final no-delete handles before journal rollback.
                verifiedMoves.Dispose();
                phase("recover");
                if (progress != null) progress(new WorkProgress("이동 전 상태로 복구 중"));
                try { Recover(); }
                catch(Exception recoveryError)
                {
                    throw new IOException("전환 실패 후 복구가 완료되지 않았습니다. 복구 기록과 원본을 보존합니다.",
                        new AggregateException(operationError,recoveryError));
                }
                throw;
            }
            // The file transaction is already durably committed. An
            // antivirus/indexer may deny only the directory rename. Do not
            // convert that housekeeping failure into a false rollback and
            // leave an otherwise valid activation Save baseline uncommitted.
            phase("archive-completed-journal");
            try {
                string name=(item==null?"completed-removal-":"completed-")+Guid.NewGuid().ToString("N");
                string applyIntent=Data.Under(Root,"apply-operation.pending");
                if(item==null&&File.Exists(applyIntent))
                    name=RemovalArchiveName(Data.Hash(applyIntent));
                ArchiveMoveTransaction(name,rootIdentity,journalWriter.VerifiedCurrentSha(),journal.activeAfterSha256);
                RememberCompletedApplyForLaunch(item,gameRoot,verifiedMoves);
                return null;
            }
            catch(IOException archiveError)
            {
                string journalSha;
                var recorded=ReadRecoveryRecord<Journal>(Data.Under(transaction,"journal.json"),out journalSha);
                if(recorded==null||!recorded.committed||
                    Storage.InstallDirectoryIdentity(transaction)!=rootIdentity||
                    journalSha!=journalWriter.VerifiedCurrentSha()||
                    StateProofSha(OptionalStateProof(statePath))!=journal.activeAfterSha256||
                    Data.Json.Serialize(recorded)!=Data.Json.Serialize(journal)||
                    Data.Json.Serialize(Current())!=Data.Json.Serialize(committedState)||
                    CopyStagingRecords().Any())
                    throw new IOException("전환 완료 기록 또는 적용 상태가 변경됐습니다. 복구 증거를 보존합니다.",archiveError);
                foreach(var node in committedState.managed)VerifyNode(Target(gameRoot,node.path),node);
                foreach(string relative in oldPaths.Except(newPaths,StringComparer.OrdinalIgnoreCase))
                    VerifyNode(Target(gameRoot,relative),originals[relative]);
                return archiveError;
            }
            }
        }
        // Private repair/legacy staging never adopts a pre-existing child or
        // recursively removes a pathname on a failed publication.
        internal static void CopyOwnedPreparationFile(Storage.InstallWorkScope scope,string source,string destination,string expected)
        {
            CcmSaveArchive.NoLinks(source);
            scope.PrepareParent(destination);
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var destParents=new VerifiedRecycle.ParentPins(destination))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=BulkCleanup.CreateDownloadStaging(destination,8192))
            {
                BulkCleanup.FileIdentity(input);
                input.CopyTo(output);output.Flush(true);output.Position=0;
                sourceParents.Verify();destParents.Verify();
                string hash=Data.HashOpen(output,System.Threading.CancellationToken.None,null,true);
                scope.RecordOpen(destination,output,hash);
                if(expected!=null&&hash!=expected)
                    throw new IOException("Prepared recovery copy does not match expected bytes.");
            }
        }
        internal static void CopyOwnedPreparationTree(Storage.InstallWorkScope scope,string source,string destination)
        {
            CcmSaveArchive.NoLinks(source);
            var attrs=Data.CheckedAttributes(source);
            if(!attrs.HasValue)return;
            if((attrs.Value&FileAttributes.Directory)==0)
            {
                CopyOwnedPreparationFile(scope,source,destination,null);
                return;
            }
            scope.PrepareDirectory(destination);
            using(var sourceParents=new VerifiedRecycle.ParentPins(Data.Under(source,".guard")))
            {
                foreach(string child in Data.Entries(source))
                    CopyOwnedPreparationTree(scope,Data.Under(source,Path.GetFileName(child)),Data.Under(destination,Path.GetFileName(child)));
                sourceParents.Verify();
            }
        }
        internal static void PublishOwnedPreparation(Storage.InstallWorkScope scope,string destination)
        {
            var proof=scope.CaptureRecordedTree();
            scope.Dispose();
            Storage.MoveRecordedInstallShape(proof.root,destination,proof.hash,proof);
        }
        internal static void CleanupOwnedPreparation(Storage.InstallWorkScope scope)
        {
            // If publication released the pins or moved the root, retain the
            // evidence instead of inferring ownership from a pathname.
            try{scope.Cleanup();}
            catch(IOException){Console.Error.WriteLine("Unverified recovery preparation retained: "+scope.Root);}
            catch(UnauthorizedAccessException){Console.Error.WriteLine("Unverified recovery preparation retained: "+scope.Root);}
        }

        void LegacyTransition(Campaign item, string gameRoot
            , Action<WorkProgress> progress = null, string selectedMode = null)
        {
            if (Directory.Exists(transaction)) throw new InvalidOperationException("미완료 전환이 있습니다. 복구 후 다시 시도해 주세요.");
            MoveJournalWriter.JournalProof beforeProof;byte[] beforeBytes;
            State old=CaptureActiveState(out beforeProof,out beforeBytes);
            if (old.active != null && !String.Equals(old.gameRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("활성 캠페인의 게임 경로와 다릅니다.");
            foreach (var owned in old.files)
            {
                string p = Target(gameRoot, owned.path);
                if (!File.Exists(Data.IoPath(p)) || Data.Hash(p) != owned.hash)
                    throw new InvalidOperationException("이전 활성 파일이 외부에서 변경됐습니다. 보호를 위해 전환하지 않습니다: " + owned.path);
            }
            foreach (var node in old.managed ?? new List<OwnedFile>()) VerifyNode(Target(gameRoot, node.path), node);
            var files = item == null ? new List<OwnedFile>() : DeploymentFiles(item.files);
            foreach (var file in files)
            {
                if (progress != null) progress(new WorkProgress("보관 파일 검증 중 · " + Path.GetFileName(file.path)));
                if (Data.Hash(StoredPath(item, "deploy\\" + file.path)) != file.hash)
                    throw new InvalidDataException("보관 파일의 무결성이 다릅니다.");
            }
            var affected = old.files.Concat(files).Select(f => Container(f.path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ExternalRootOverlay.RequireNoOverlap(Root,gameRoot,affected);
            foreach (string relative in affected) CheckLocks(Target(gameRoot, relative));
            var originals = old.originals.ToDictionary(f => f.path, f => f, StringComparer.OrdinalIgnoreCase);
            string backupGroup = "originals-v2\\" + Guid.NewGuid().ToString("N") + "\\";
            foreach (string relative in affected)
            {
                if (progress != null) progress(new WorkProgress("원본 백업 중 · " + relative));
                OwnedFile original;
                if (originals.TryGetValue(relative, out original))
                {
                    VerifyNode(OriginalPath(original), original);
                    continue;
                }
                // Upgrade legacy per-file backups to one exact map/mod container snapshot.
                string backup = Data.Under(Root, backupGroup + relative);
                CaptureOriginalBackup(Target(gameRoot,relative),backup,relative);
                foreach (var legacy in originals.Values.Where(f => f.path.StartsWith(relative + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    VerifyNode(OriginalPath(legacy), legacy);
                    RestoreNode(OriginalPath(legacy), Data.Under(backup, legacy.path.Substring(relative.Length + 1)), legacy);
                    originals.Remove(legacy.path);
                }
                original = Node(backup, relative); original.backup = backupGroup + relative;
                originals[relative] = original;
            }
            string staging = Path.Combine(Root, "transition-" + Guid.NewGuid().ToString("N"));
            var journal = new Journal { gameRoot = gameRoot, before = old, paths = affected, existed = new List<string>(), snapshots = new List<OwnedFile>(),moves=new List<DeploymentMove>() };
            AttachActiveBefore(journal,beforeProof,beforeBytes);
            var desired=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            var groups=files.ToLookup(f=>Container(f.path),StringComparer.OrdinalIgnoreCase);
            using(var stagingScope=new Storage.InstallWorkScope(staging))
            {
            try
            {
                foreach (string relative in affected)
                {
                    if (progress != null) progress(new WorkProgress("교체 전 상태 백업 중 · " + relative));
                    var snapshot = Node(Target(gameRoot, relative), relative);
                    journal.snapshots.Add(snapshot);
                    CopyOwnedPreparationTree(stagingScope,Target(gameRoot,relative),Data.Under(staging,"before\\"+relative));
                    VerifyNode(Data.Under(staging, "before\\" + relative), snapshot);
                    string replacement=Data.Under(staging,"replacement\\"+relative);
                    if(groups.Contains(relative))
                    {
                        foreach(var f in groups[relative])
                            CopyOwnedPreparationFile(stagingScope,StoredPath(item,"deploy\\"+f.path),Data.Under(staging,"replacement\\"+f.path),f.hash);
                        desired.Add(relative,Node(replacement,relative));
                    }
                    else
                    {
                        var original=originals[relative];
                        CopyOwnedPreparationTree(stagingScope,OriginalPath(original),replacement);
                        VerifyNode(replacement,original);
                        desired.Add(relative,original);
                    }
                }
                foreach(var snapshot in journal.snapshots)VerifyNode(Target(gameRoot,snapshot.path),snapshot);
                foreach(var f in old.files)VerifyNode(Target(gameRoot,f.path),f);
                foreach(var n in old.managed)VerifyNode(Target(gameRoot,n.path),n);
                RequireActiveBefore(journal);
                WriteActiveBeforeBackup(stagingScope,journal);
                WriteOwnedImportBytes(stagingScope,Path.Combine(staging,"journal.json"),IdentityBytes(journal));
                PublishOwnedPreparation(stagingScope,transaction);
            }
            catch { CleanupOwnedPreparation(stagingScope); throw; }
            }
            try
            {
                string rootIdentity=Storage.InstallDirectoryIdentity(transaction);
                var writer=new MoveJournalWriter(Data.Under(transaction,"journal.json"),journal);
                writer.AdoptPrepared(journal);
                foreach(var snapshot in journal.snapshots)VerifyNode(Target(gameRoot,snapshot.path),snapshot);
                var created=CreatedDeploymentDirectories(gameRoot,old.createdDirectories,files);
                var createdIdentities=PrepareOwnedDeploymentParents(gameRoot,old,files);
                int count=0;
                foreach(var snapshot in journal.snapshots)
                {
                    string relative=snapshot.path,target=Target(gameRoot,relative);
                    var next=desired[relative];
                    // Never recursively remove a live path or copy over an
                    // unverified target. Both actual moves have durable intent.
                    MoveRecorded(journal,target,Data.Under(transaction,"displaced\\"+relative),writer,null,null,snapshot);
                    MoveRecorded(journal,Data.Under(transaction,"replacement\\"+relative),target,writer,null,null,next);
                    VerifyNode(target,next);
                    foreach(var f in groups[relative])
                    {
                        VerifyNode(Target(gameRoot,f.path),f);
                        count++;
                        if(progress!=null)progress(new WorkProgress("캠페인 적용·검증 중",count,files.Count));
                    }
                }
                foreach(var pair in desired)VerifyNode(Target(gameRoot,pair.Key),pair.Value);
                var managed=VerifiedDeploymentNodes(gameRoot,groups.Select(g=>g.Key),files);
                var nextState = new State { active = item == null ? null : item.id,
                    applyMode = item == null ? null : selectedMode,
                    previousActive = item == null ? null : old.active == item.id ? old.previousActive : old.active,
                    versionKey = item == null ? null : item.versionKey, gameRoot = gameRoot, files = files, originals = originals.Values.ToList(),
                    createdDirectories = created, createdDirectoryIdentities=createdIdentities, managed = managed };
                if(item==null&&CrossStateBeforePublish!=null)CrossStateBeforePublish(nextState);
                PublishTransitionState(journal,writer,nextState,beforeProof);
                writer.Commit();journal.committed=true;
                ArchiveMoveTransaction((item==null?"completed-removal-":"completed-")+Guid.NewGuid().ToString("N"),
                    rootIdentity,writer.VerifiedCurrentSha(),journal.activeAfterSha256);
            }
            catch
            {
                if (progress != null) progress(new WorkProgress("실패한 전환 복구 중"));
                Recover();
                throw;
            }
        }
    }
}
