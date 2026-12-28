using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Security.Cryptography;

namespace CampaignHangar
{
    public sealed class DedicatedBundle
    {
        public string url { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
        public Dictionary<string, string> entries { get; set; }
    }
    public sealed class DedicatedFile
    {
        public string path { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
    }
    public sealed class DedicatedLaunch
    {
        public string label { get; set; }
        public string path { get; set; }
    }
    public sealed class DedicatedRelease
    {
        public int schema { get; set; }
        public string id { get; set; }
        public string name { get; set; }
        public string version { get; set; }
        public string voice { get; set; }
        public List<DedicatedBundle> packages { get; set; }
        public List<DedicatedFile> files { get; set; }
        public List<DedicatedLaunch> launches { get; set; }
    }
    public sealed class DedicatedInstalled
    {
        public string id { get; set; }
        public string version { get; set; }
        public string manifestSha256 { get; set; }
        public DedicatedRelease release { get; set; }
    }
    public sealed class DedicatedOriginal
    {
        public string path { get; set; }
        public string sha256 { get; set; }
        public string backup { get; set; }
    }
    public sealed class DedicatedState
    {
        public string gameRoot { get; set; }
        // Installed campaign whose incompatible shared SCMR cinematics version
        // is currently deployed. Other campaigns remain registered.
        public string activeVariantId { get; set; }
        public List<DedicatedInstalled> installed { get; set; }
        public List<DedicatedOriginal> originals { get; set; }
        public DedicatedState()
        {
            installed = new List<DedicatedInstalled>();
            originals = new List<DedicatedOriginal>();
        }
    }
    public sealed class DedicatedChange
    {
        public string path { get; set; }
        public string beforeHash { get; set; }
        public string afterHash { get; set; }
        public bool identityBound { get; set; }
        public DedicatedNodeProof beforeProof { get; set; }
        public DedicatedNodeProof backupProof { get; set; }
        public DedicatedNodeProof preparedProof { get; set; }
    }
    public sealed class DedicatedNodeProof
    {
        public Dictionary<string,string> directories { get; set; }
        public Dictionary<string,Storage.RelocationFile> files { get; set; }
    }
    internal sealed class DedicatedFileMutationProof
    {
        public string path { get; set; }
        public string sha256 { get; set; }
        public string identity { get; set; }
    }
    public sealed class DedicatedJournal
    {
        public string gameRoot { get; set; }
        public DedicatedState before { get; set; }
        public DedicatedState after { get; set; }
        public string committedUtc { get; set; }
        public List<DedicatedChange> changes { get; set; }
        public bool committed { get; set; }
        public bool ledgerIdentityBound { get; set; }
        public string ledgerBeforeSha { get; set; }
        public string ledgerBeforeIdentity { get; set; }
    }

    public sealed class DedicatedConflict
    {
        public readonly string campaignId, campaignName, path;
        public DedicatedConflict(string campaignId, string campaignName, string path)
        { this.campaignId = campaignId; this.campaignName = campaignName; this.path = path; }
    }

    // This is an installation-state failure, not a CCM transition failure.
    public sealed class DedicatedDamageException : IOException
    {
        public readonly string TargetPath;
        public DedicatedDamageException(string path) : base(
            "전용 캠페인 설치 파일이 누락되거나 외부에서 변경됐습니다: " + path) { TargetPath = path; }
    }

    // Standalone files are managed independently; CCM restoration requires an explicit conflict decision.
    public sealed partial class DedicatedLibrary
    {
        public const string ReleasePrefix = "https://github.com/gunee0229-png/sc2-dedicated-campaigns-ko/releases/download/";
        public const int InstallerVersion = 4;
        readonly string root, statePath, transaction;
        // A dedicated install can invoke a CCM transition through a fresh
        // Library. Preserve the owning isolated UI's Documents boundary.
        internal string IsolatedUiDocuments;
        internal string TransitionDocuments;
        [ThreadStatic] static string deferredHandoffRoot;
        // Consent is bounded to one synchronous worker operation, exact storage,
        // game directory and campaign. It is never stored as a global preference.
        [ThreadStatic] static RepairApproval repairApproval;
        sealed class RepairApproval : IDisposable
        {
            internal string storage, game, id;
            internal RepairApproval previous;
            public void Dispose() { repairApproval = previous; }
        }
        internal static IDisposable ApproveRepair(string storage, string game, string id, bool approved)
        {
            if (!approved) return null;
            Identity(id);
            var scope = new RepairApproval {
                storage = Path.GetFullPath(Path.Combine(storage, "dedicated")),
                game = Path.GetFullPath(game), id = id, previous = repairApproval
            };
            repairApproval = scope;
            return scope;
        }
        bool RepairApproved(string game, string id)
        {
            return repairApproval != null && id != null &&
                String.Equals(repairApproval.id, id, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(repairApproval.storage, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) &&
                String.Equals(repairApproval.game, Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase);
        }
        readonly Dictionary<string, DedicatedRelease> checkedReleases = new Dictionary<string, DedicatedRelease>();
        // Test-only injection keeps CCM overlap regression inside its own
        // Documents fixture.
        const string SwitchableCinematics = "Mods/SCMRcinematics.SC2Mod";
        static bool VariantPath(string path) { return String.Equals(path, SwitchableCinematics, StringComparison.OrdinalIgnoreCase); }
        // The pinned Odyssey Korean ZIP contains act-specific packaging folders,
        // but its launcher loads missions from Maps/Odyssey directly. The
        // signed manifest preserves the ZIP entry names while this client
        // normalizes only their installed destinations after SHA verification.
        const string OdysseyTarget = "Maps/Odyssey/";
        static readonly string[] OdysseyWrappers = {
            "Maps/Odyssey/Odyssey Campaign Act I + Launcher/",
            "Maps/Odyssey/Odyssey Campaign Act II 01-13 + Launcher/"
        };
        static string OdysseyGamePath(string path)
        {
            if (path == null) return null;
            foreach (var wrapper in OdysseyWrappers)
                if (path.StartsWith(wrapper, StringComparison.OrdinalIgnoreCase))
                    return OdysseyTarget + path.Substring(wrapper.Length);
            return path;
        }
        internal static bool HasLegacyOdysseyLayout(DedicatedRelease release)
        {
            return release != null && release.id == "odyssey-ko" && release.files != null &&
                release.files.Any(f => f != null && !String.Equals(f.path, OdysseyGamePath(f.path), StringComparison.OrdinalIgnoreCase));
        }
        internal static DedicatedRelease NormalizeOdysseyLayout(DedicatedRelease release)
        {
            if (!HasLegacyOdysseyLayout(release)) return release;
            ValidateRelease(release);
            var fixedRelease = Data.Json.Deserialize<DedicatedRelease>(Data.Json.Serialize(release));
            var unique = new Dictionary<string, DedicatedFile>(StringComparer.OrdinalIgnoreCase);
            var normalized = new List<DedicatedFile>();
            foreach (var file in fixedRelease.files)
            {
                string target = OdysseyGamePath(file.path);
                DedicatedFile previous;
                if (unique.TryGetValue(target, out previous))
                {
                    if (!String.Equals(target, OdysseyTarget + "Odyssey Campaign Launcher.SC2Map", StringComparison.OrdinalIgnoreCase) ||
                        previous.bytes != file.bytes || !String.Equals(previous.sha256, file.sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("오디세이 설치 파일 경로가 중복되거나 두 런처 내용이 다릅니다: " + target);
                    continue;
                }
                file.path = target;
                unique.Add(target, file);
                normalized.Add(file);
            }
            fixedRelease.files = normalized;
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bundle in fixedRelease.packages)
            {
                if (bundle.entries == null)
                    throw new InvalidDataException("오디세이 ZIP의 원본 파일과 설치 경로 대응표가 없습니다.");
                var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in bundle.entries)
                {
                    string target = OdysseyGamePath(entry.Value);
                    if (!mapped.Add(target))
                    {
                        if (!String.Equals(target, OdysseyTarget + "Odyssey Campaign Launcher.SC2Map", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("오디세이 ZIP 설치 경로가 중복됐습니다: " + target);
                        // Both acts ship the same launcher bytes. Install one
                        // verified copy and ignore the redundant ZIP member.
                        continue;
                    }
                    entries.Add(entry.Key, target);
                }
                bundle.entries = entries;
            }
            foreach (var launch in fixedRelease.launches)
                launch.path = OdysseyGamePath(launch.path);
            ValidateRelease(fixedRelease);
            return fixedRelease;
        }
        static void CleanupLegacyOdysseyEmptyFolders(string gameRoot)
        {
            // The transaction removed the previously owned map files. Only
            // prune the two exact empty wrapper folders; never recurse or
            // remove an unknown user file, folder, Bank or Save.
            foreach (var wrapper in OdysseyWrappers)
            {
                string directory = Data.Under(gameRoot, wrapper.TrimEnd('/'));
                try
                {
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory, false);
                }
                catch (IOException) { /* Another process may have opened the directory. */ }
                catch (UnauthorizedAccessException) { /* Installed map files already passed validation. */ }
            }
        }
        string VariantBackup(string hash)
        {
            if (!HashText(hash)) throw new InvalidDataException("공용 모드의 검증값이 올바르지 않습니다.");
            return Data.Under(root, "variants/" + hash + ".SC2Mod");
        }
        void RememberVariant(string source, string expectedHash)
        {
            string cached = VariantBackup(expectedHash);
            CcmSaveArchive.NoLinks(cached);
            if (File.Exists(cached))
            {
                if (Data.Hash(cached) != expectedHash) throw new IOException("공용 모드 보관본의 검증값이 다릅니다: " + cached);
                return;
            }
            if (!File.Exists(source) || Data.Hash(source) != expectedHash)
                throw new IOException("공용 모드 원본 파일의 SHA256 검증에 실패했습니다: " + source);
            Directory.CreateDirectory(Path.GetDirectoryName(cached));
            string temporary = cached + ".new-" + Guid.NewGuid().ToString("N");
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(temporary);
            VariantCacheOwner owner=null;
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new FileStream(Data.IoPath(temporary),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1024*1024,FileOptions.WriteThrough))
            {
                input.CopyTo(output,1024*1024);output.Flush(true);output.Position=0;
                if(Data.HashOpen(output,CancellationToken.None)!=expectedHash)
                    throw new IOException("공용 모드 보관본의 SHA256 검증에 실패했습니다.");
                owner=CaptureNewVariantOwner(cached,expectedHash,output);
            }
            // No cleanup by a temporary filename if publishing fails. The
            // verified staging file remains available as recovery evidence.
            File.Move(temporary,cached);
            TryRecordVariantOwner(owner);
        }
        public DedicatedLibrary(string storage)
        {
            root = Data.Under(storage, "dedicated");
            statePath = Path.Combine(root, "installed.json");
            transaction = Path.Combine(root, "transaction");
        }
        static bool HashText(string value) { return value != null && Regex.IsMatch(value, "^[a-f0-9]{64}$"); }
        static void Identity(string id)
        {
            if (id == null || !Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{0,99}$")) throw new InvalidDataException("전용 캠페인 ID가 올바르지 않습니다.");
        }
        public static bool ReleaseUrl(string value)
        {
            if (!DistributionPolicy.Https(value) || !value.StartsWith(ReleasePrefix, StringComparison.Ordinal)) return false;
            var uri = new Uri(value);
            return String.IsNullOrEmpty(uri.Query) && String.IsNullOrEmpty(uri.Fragment) &&
                !value.Contains("%") && !value.Substring(ReleasePrefix.Length).Split('/').Any(p => p == "." || p == "..") &&
                Regex.IsMatch(value.Substring(ReleasePrefix.Length), "^[a-zA-Z0-9._-]+/[a-zA-Z0-9._-]+\\z");
        }
        static string Relative(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length > 220 || path.Contains("\\") || path.Contains(":") ||
                path.Split('/').Any(p => p == "" || p == "." || p == ".." || p.EndsWith(".") || p.EndsWith(" ") ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                path.StartsWith("Maps/Campaign/", StringComparison.OrdinalIgnoreCase) ||
                !(path.StartsWith("Maps/", StringComparison.Ordinal) || path.StartsWith("Mods/", StringComparison.Ordinal)) ||
                !(path.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase) ||
                    DirectoryModMember(path)))
                throw new InvalidDataException("전용 캠페인의 설치 경로가 올바르지 않습니다: " + path);
            return path;
        }
        static bool DirectoryModMember(string path)
        {
            if (!Regex.IsMatch(path, "^Mods/[^/]+[.]SC2Mod/.+", RegexOptions.IgnoreCase)) return false;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            return new[] { ".dds", ".txt", ".xml", ".galaxy", ".sc2style", ".version", ".sc2layout", ".sc2components" }.Contains(extension) ||
                (extension == "" && new[] { "Changelog", "DocumentHeader", "DocumentInfo", "Triggers" }.Contains(Path.GetFileName(path)));
        }
        // SC2 maps can begin with MPQ\x1A (ordinary archive) or MPQ\x1B
        // (MPQ user-data header). StormLib successfully opened a real
        // Scattered SC2Map with the latter in isolated CASE20 QA.
        internal static bool Sc2MpqHeader(Stream stream)
        {
            if (stream.ReadByte() != 77 || stream.ReadByte() != 80 ||
                stream.ReadByte() != 81) return false;
            int marker = stream.ReadByte();
            return marker == 26 || marker == 27;
        }
        public static bool BundleUrl(string value)
        {
            if (ReleaseUrl(value)) return true;
            if (!DistributionPolicy.Https(value)) return false;
            var uri = new Uri(value);
            if (!String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment) || !String.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return false;
            // BundleUrl is the single generic policy for every dedicated
            // campaign. The allowlisted provider path (not a campaign ID or a
            // cached KnownArchiveUrl exception) determines whether a URL is
            // acceptable. Drive's /file/d/{id}/view form intentionally has no
            // .zip suffix; its response must still be a real ZIP with the
            // manifest-pinned full-file size and SHA-256.
            return OriginalTranslatorSource.PublicPackageUrl(value);
        }
        static string Target(string game, string path) { return Data.Under(game, Relative(path)); }
        static string CurrentHash(string path)
        {
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue)return null;
            if((attributes.Value&FileAttributes.Directory)!=0)
                throw new IOException("전용 캠페인 파일 위치에 폴더가 있습니다. 폴더를 보존하고 작업을 중단합니다: "+path);
            return Data.Hash(path);
        }
        static bool DirectoryHash(string hash)
        {return hash!=null&&Regex.IsMatch(hash,@"\Adir:[a-f0-9]{64}\z");}
        internal static string ShapeRoot(string path)
        {
            var parts=Relative(path.Replace('\\','/')).Split('/');
            return parts.Length>=2&&parts[0]=="Mods"&&parts[1].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)
                ?parts[0]+"/"+parts[1]:null;
        }
        static bool InShape(string path,string shape)
        {
            path=path.Replace('\\','/');
            return String.Equals(path,shape,StringComparison.OrdinalIgnoreCase)||
                path.StartsWith(shape+"/",StringComparison.OrdinalIgnoreCase);
        }
        static HashSet<string> ShapeConflicts(IEnumerable<string> before,IEnumerable<string> after)
        {
            var prior=before.Select(p=>p.Replace('\\','/')).ToArray();
            var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string raw in after)
            {
                string path=raw.Replace('\\','/');
                if(!prior.Any(p=>p.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase)||
                    path.StartsWith(p+"/",StringComparison.OrdinalIgnoreCase)))continue;
                string shape=ShapeRoot(path);
                if(shape==null)throw new IOException("Unsupported non-Mod container shape change: "+path);
                result.Add(shape);
            }
            return result;
        }
        [ThreadStatic] static HashSet<string> deferredShapeRoots;
        static bool ShapeChange(DedicatedChange c)
        {return DirectoryHash(c.beforeHash)||DirectoryHash(c.afterHash);}
        static bool ValidChangeHash(string value,string path)
        {
            return value==null||HashText(value)||DirectoryHash(value)&&
                String.Equals(ShapeRoot(path),path,StringComparison.OrdinalIgnoreCase);
        }
        static string ChangeHash(string path,DedicatedChange c)
        {return ShapeChange(c)?Library.ShapeHash(path):CurrentHash(path);}
        static string OwnerShapeHash(Dictionary<string,string> files,string shape)
        {
            var rows=files.Where(f=>InShape(f.Key,shape)).ToArray();
            if(rows.Length==0)return null;
            string packed;
            if(files.TryGetValue(shape,out packed))
            {
                if(rows.Length!=1)throw new InvalidDataException("Mixed packed and directory ownership.");
                return packed;
            }
            return "dir:"+OwnerTreeHash(rows.ToDictionary(f=>f.Key.Substring(shape.Length+1),f=>f.Value,StringComparer.OrdinalIgnoreCase));
        }
        static string OwnerTreeHash(Dictionary<string,string> files)
        {
            var children=files.GroupBy(f=>f.Key.Split('/')[0],StringComparer.OrdinalIgnoreCase)
                .OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).Select(g=>{
                var leaf=g.Where(f=>f.Key.IndexOf('/')<0).ToArray();
                if(leaf.Length!=0)
                {
                    if(g.Count()!=1||!HashText(leaf[0].Value))throw new InvalidDataException("Invalid container leaf.");
                    return "F:"+g.Key.ToLowerInvariant()+":"+leaf[0].Value;
                }
                return "D:"+g.Key.ToLowerInvariant()+":"+OwnerTreeHash(g.ToDictionary(
                    f=>f.Key.Substring(g.Key.Length+1),f=>f.Value,StringComparer.OrdinalIgnoreCase));
            });
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(String.Join("\n",children)))).Replace("-","").ToLowerInvariant();
        }
        void RequireOwnedShapeRoot(DedicatedState state,Dictionary<string,string> files,string shape,string game)
        {
            if(state.originals.Count(f=>String.Equals(f.path,shape,StringComparison.OrdinalIgnoreCase))!=1||
                state.originals.Any(f=>InShape(f.path,shape)&&!String.Equals(f.path,shape,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("컨테이너 전체 원본 소유 기록이 없어 구조를 변경하지 않습니다: "+shape);
            Library.RequireShapeHash(Target(game,shape),OwnerShapeHash(files,shape));
        }
        void RequireShapeAccess(string game,string shape)
        {
            string target=Target(game,shape);
            if(!Storage.SameVolume(root,target))
                throw new IOException("파일·폴더 교체에는 같은 볼륨의 복구 보관소가 필요합니다: "+shape);
            Library.CheckLocks(target);
            Storage.RequireTargetMutationAccess(target,true,true,Data.CheckedAttributes(target).HasValue);
            // The vacated live container must be movable into a private
            // transaction directory. Check the storage parent as well as the
            // game parent before releasing an active CCM.
            Storage.RequireTargetMutationAccess(Data.Under(root,"shape-permission-probe"),false,true,false);
        }
        void RequireShapeOriginal(DedicatedOriginal original,string shape)
        {
            if(original==null||!String.Equals(original.path,shape,StringComparison.OrdinalIgnoreCase)||
                !ValidChangeHash(original.sha256,shape))
                throw new InvalidDataException("컨테이너 원본 소유 기록이 올바르지 않습니다.");
            if(original.sha256==null)
            {
                if(original.backup!=null)throw new InvalidDataException("없는 컨테이너의 원본 경로가 기록됐습니다.");
                return;
            }
            if(String.IsNullOrEmpty(original.backup)||
                !Regex.IsMatch(original.backup,@"\Aoriginals/[a-f0-9]{32}/"+Regex.Escape(shape)+@"\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new InvalidDataException("컨테이너 원본 보관 경로가 소유권과 일치하지 않습니다.");
            Library.RequireShapeHash(Data.Under(root,original.backup),original.sha256);
        }
        // A well-formed digest is not authorization to replace a directory.
        // Derive the expected whole-node pair from the manifest owners and
        // original registry; require the same original across owner changes.
        HashSet<string> RequireShapeJournalOwnership(DedicatedJournal journal,IEnumerable<string> forced=null)
        {
            if(journal==null||journal.before==null||journal.changes==null)
                throw new InvalidDataException("컨테이너 복구 기록이 없습니다.");
            var shapes=new HashSet<string>(forced??Enumerable.Empty<string>(),StringComparer.OrdinalIgnoreCase);
            foreach(var row in journal.changes)
            {
                if(row==null)throw new InvalidDataException("빈 복구 대상입니다.");
                if(ShapeChange(row))shapes.Add(row.path);
            }
            foreach(var state in new[]{journal.before,journal.after})
            {
                if(state==null)continue;
                if(state.originals==null||state.installed==null)
                    throw new InvalidDataException("설치 소유권 기록이 없습니다.");
                var owners=state.installed.SelectMany(c=>c.release.files).Select(f=>f.path).ToArray();
                foreach(var original in state.originals)
                {
                    if(original==null)throw new InvalidDataException("빈 원본 기록입니다.");
                    string shape=ShapeRoot(original.path);
                    if(shape!=null&&String.Equals(shape,original.path,StringComparison.OrdinalIgnoreCase)&&
                        (DirectoryHash(original.sha256)||owners.Any(p=>InShape(p,shape)&&
                            !String.Equals(p,shape,StringComparison.OrdinalIgnoreCase))))
                        shapes.Add(shape);
                }
            }
            if(shapes.Count==0)return shapes;
            if(journal.after==null||!Path.IsPathRooted(journal.gameRoot??"")||
                !String.Equals(journal.after.gameRoot,journal.gameRoot,StringComparison.OrdinalIgnoreCase)||
                journal.before.installed.Count!=0&&!String.Equals(journal.before.gameRoot,journal.gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("컨테이너 복구의 게임·설치 소유 기록이 다릅니다.");
            var before=Owned(journal.before);var after=Owned(journal.after);
            RequireDisjointShapeChanges(journal.changes);
            foreach(string shape in shapes)
            {
                if(shape==null||!String.Equals(ShapeRoot(shape),shape,StringComparison.OrdinalIgnoreCase)||
                    !Storage.SameVolume(root,Target(journal.gameRoot,shape)))
                    throw new InvalidDataException("컨테이너 복구 경로 또는 볼륨이 올바르지 않습니다.");
                string oldOwner=OwnerShapeHash(before,shape),newOwner=OwnerShapeHash(after,shape);
                if(oldOwner==null&&newOwner==null)throw new InvalidDataException("소유자 없는 컨테이너 복구 대상입니다.");
                var prior=journal.before.originals.Where(f=>InShape(f.path,shape)).ToArray();
                var next=journal.after.originals.Where(f=>InShape(f.path,shape)).ToArray();
                if(prior.Length!=(oldOwner==null?0:1)||next.Length!=(newOwner==null?0:1))
                    throw new InvalidDataException("컨테이너 원본과 설치 소유 기록이 일치하지 않습니다.");
                var original=prior.FirstOrDefault()??next.FirstOrDefault();
                RequireShapeOriginal(original,shape);
                if(prior.Length==1&&next.Length==1)
                {
                    RequireShapeOriginal(next[0],shape);
                    if(!Data.SameState(prior[0],next[0]))
                        throw new InvalidDataException("교체 전후 컨테이너 원본 기록이 다릅니다.");
                }
                string expectedBefore=oldOwner??original.sha256,expectedAfter=newOwner??original.sha256;
                var rows=journal.changes.Where(c=>InShape(c.path,shape)).ToArray();
                if(expectedBefore==expectedAfter)
                {
                    if(rows.Length!=0)throw new InvalidDataException("변경 없는 컨테이너의 복구 기록이 있습니다.");
                }
                else if(rows.Length!=1||!String.Equals(rows[0].path,shape,StringComparison.OrdinalIgnoreCase)||
                    rows[0].beforeHash!=expectedBefore||rows[0].afterHash!=expectedAfter)
                    throw new InvalidDataException("컨테이너 복구 SHA가 설치 소유권 및 원본과 일치하지 않습니다.");
            }
            return shapes;
        }
        static DedicatedJournal ShapePlan(DedicatedJournal journal)
        {
            return new DedicatedJournal {gameRoot=journal.gameRoot,before=journal.before,after=journal.after,
                changes=journal.changes,committed=false,committedUtc=null,
                ledgerIdentityBound=journal.ledgerIdentityBound,ledgerBeforeSha=journal.ledgerBeforeSha,
                ledgerBeforeIdentity=journal.ledgerBeforeIdentity};
        }
        void RequireShapePlan(DedicatedJournal journal,IEnumerable<string> forced=null)
        {
            var shapes=RequireShapeJournalOwnership(journal,forced);
            string plan=Data.Under(transaction,"shape-plan.json");
            if(shapes.Count==0&&!Data.CheckedAttributes(plan).HasValue)return;
            if(!File.Exists(plan)||!Data.SameState(Data.Read<DedicatedJournal>(plan),ShapePlan(journal)))
                throw new IOException("컨테이너의 독립 준비 기록이 누락되었거나 변경되었습니다. 복구 자료를 보존합니다.");
        }
        public DedicatedState Current()
        {
            CcmSaveArchive.NoLinks(statePath);
            return Data.CheckedAttributes(statePath).HasValue ? Data.Read<DedicatedState>(statePath) : new DedicatedState();
        }
        static bool AllFilesMissing(DedicatedState state,DedicatedInstalled saved)
        {
            if(saved==null||saved.release==null||saved.release.files==null||saved.release.files.Count==0||
                !Path.IsPathRooted(state.gameRoot??""))return false;
            return saved.release.files.All(file=>!Data.CheckedAttributes(Target(state.gameRoot,file.path)).HasValue);
        }
        internal DedicatedState VisibleInstallations()
        {
            var state=Current();
            state.installed.RemoveAll(saved=>AllFilesMissing(state,saved));
            return state;
        }
        internal string ArchiveClientState(IEnumerable<Campaign> catalogue)
        {
            // One fresh snapshot for this projection only. Never keep this
            // snapshot across an install, removal, refresh or launch.
            var state=VisibleInstallations();
            var byId=catalogue.ToLookup(item=>item.id,StringComparer.Ordinal);
            var installed=state.installed.ToDictionary(c=>c.id,StringComparer.Ordinal);
            return Data.Json.Serialize(state.installed.Select(c=>{
                var saved=installed[c.id];
                bool repair=NeedsRepair(state,saved);
                return new {
                    id=c.id,version=c.version,manifestSha256=c.manifestSha256,voice=c.release.voice??"ko",
                    needsUpdate=byId[c.id].Any(item=>NeedsUpdate(item,state,saved,repair)),
                    needsRepair=repair,
                    launches=c.release.launches.Select(launch=>launch.label).ToArray()
                };
            }).ToArray());
        }
        static DedicatedInstalled Present(DedicatedState state,string id)
        {
            var saved=state.installed.SingleOrDefault(c=>c.id==id);
            return AllFilesMissing(state,saved)?null:saved;
        }
        public DedicatedInstalled Installed(string id) { return Present(Current(),id); }
        public static bool Ready(Campaign item)
        {
            return item != null && item.kind == "dedicated" &&
                ReleaseUrl(item.dedicatedManifestUrl) &&
                HashText(item.dedicatedManifestSha256) && item.dedicatedInstallerVersion <= InstallerVersion &&
                (!SiteAuthorSource.HasContract(item) || SiteAuthorSource.Ready(item));
        }
        public bool IsInstalled(Campaign item) { return Installed(item.id) != null; }
        public static bool HasVoiceOptions(Campaign item)
        {
            return item != null && item.id == "sc-evo" && ReleaseUrl(item.dedicatedEnglishManifestUrl) &&
                HashText(item.dedicatedEnglishManifestSha256);
        }
        public static Campaign VoiceVariant(Campaign item, bool english)
        {
            if (!english) return item;
            if (!HasVoiceOptions(item)) throw new InvalidOperationException("검증된 영어 음성 설치 정보가 없습니다.");
            var selected = Data.Json.Deserialize<Campaign>(Data.Json.Serialize(item));
            selected.dedicatedManifestUrl = item.dedicatedEnglishManifestUrl;
            selected.dedicatedManifestSha256 = item.dedicatedEnglishManifestSha256;
            return selected;
        }
        public string Voice(Campaign item)
        {
            var saved = Installed(item.id);
            return saved != null && saved.release.voice == "en" ? "en" : "ko";
        }
        public string VoiceLabel(Campaign item) { return Voice(item) == "en" ? "영어" : "한국어"; }
        Campaign InstalledVariant(Campaign item) { return VoiceVariant(item, HasVoiceOptions(item) && Voice(item) == "en"); }
        static Campaign InstalledVariant(Campaign item,DedicatedInstalled saved)
        {
            return VoiceVariant(item,HasVoiceOptions(item)&&saved!=null&&saved.release.voice=="en");
        }
        public bool NeedsUpdate(Campaign item)
        {
            var state=Current();
            return NeedsUpdate(item,state,Present(state,item.id),null);
        }
        bool NeedsUpdate(Campaign item,DedicatedState state,DedicatedInstalled saved,bool? knownRepair)
        {
            var selected = InstalledVariant(item,saved);
            if (!HashText(selected.dedicatedManifestSha256)) return false;
            if (saved != null && SiteAuthorSource.Ready(selected))
                return !(knownRepair??NeedsRepair(state,saved)) && !String.Equals(saved.manifestSha256,
                    selected.dedicatedManifestSha256, StringComparison.OrdinalIgnoreCase);
            if (saved == null || !Ready(selected) || saved.manifestSha256 == selected.dedicatedManifestSha256 ||
                (knownRepair??NeedsRepair(state,saved))) return false;
            DedicatedRelease latest;
            lock (checkedReleases)
                if (!checkedReleases.TryGetValue(selected.dedicatedManifestSha256, out latest)) return false;
            var files = latest.files.ToDictionary(f => f.path, StringComparer.OrdinalIgnoreCase);
            return saved.release.files.Count != files.Count || saved.release.files.Any(f => {
                DedicatedFile other;
                return !files.TryGetValue(f.path, out other) || f.bytes != other.bytes ||
                    !String.Equals(f.sha256, other.sha256, StringComparison.OrdinalIgnoreCase);
            }) || !saved.release.launches.Select(l => l.path).SequenceEqual(latest.launches.Select(l => l.path), StringComparer.OrdinalIgnoreCase);
        }
        public bool NeedsRepair(Campaign item)
        {
            var state = Current();
            return NeedsRepair(state,Present(state,item.id));
        }
        static bool NeedsRepair(DedicatedState state,DedicatedInstalled saved)
        {
            return saved != null && (HasLegacyOdysseyLayout(saved.release) ||
                saved.release.files.Any(f => {
                    string path = Target(state.gameRoot, f.path);
                    if (!File.Exists(path)) return true;
                    // Shared cinematics can legitimately have another owner's size.
                    return !VariantPath(f.path) && new FileInfo(path).Length != f.bytes;
                }));
        }
        internal void RememberRelease(Campaign item, DedicatedRelease release)
        {
            ValidateRelease(release);
            if (release.id != item.id) throw new InvalidDataException("다른 캠페인의 설치 목록입니다.");
            release = NormalizeOdysseyLayout(release);
            lock (checkedReleases) checkedReleases[item.dedicatedManifestSha256] =
                Data.Json.Deserialize<DedicatedRelease>(Data.Json.Serialize(release));
        }
        public void RefreshUpdateInfo(IEnumerable<Campaign> catalogue, CancellationToken cancellation)
        {
            DedicatedState state=null;
            foreach (var item in catalogue.Where(c => c.kind == "dedicated"))
            {
                // No private QA release, and no background fetch for creator
                // source + delta items. Their pinned SHA already flags updates.
                if (SiteAuthorSource.HasContract(item)) continue;
                // This scan only fetches immutable, SHA-pinned release
                // metadata. The real install and launch paths still re-read
                // current state and enforce their existing safety guards.
                if(state==null)state=Current();
                var saved = Present(state,item.id);
                if (saved == null) continue;
                var selected = InstalledVariant(item,saved);
                if (!Ready(selected) || !HashText(selected.dedicatedManifestSha256) ||
                    saved.manifestSha256 == selected.dedicatedManifestSha256) continue;
                lock (checkedReleases)
                    if (checkedReleases.ContainsKey(selected.dedicatedManifestSha256)) continue;
                cancellation.ThrowIfCancellationRequested();
                string work = Path.Combine(root, "check-" + Guid.NewGuid().ToString("N"));
                UseVerifiedReleaseWork(selected,work,cancellation,FetchRelease,null);
            }
        }
        // Both metadata-only call sites own only their verified release file.
        // A failed fetch, an unrelated file or a substituted directory is not
        // permission to recursively erase the surrounding work path.
        internal static void UseVerifiedReleaseWork(Campaign item,string work,CancellationToken cancellation,
            Func<Campaign,string,CancellationToken,DedicatedRelease> fetch,Action<DedicatedRelease> consume)
        {
            cancellation.ThrowIfCancellationRequested();
            using(var scope=new Storage.InstallWorkScope(work))
            {
                try
                {
                    var release=fetch(item,work,cancellation);
                    scope.RecordVerified(Data.Under(work,"release.json"),item.dedicatedManifestSha256,cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if(consume!=null)consume(release);
                }
                finally
                {
                    try{scope.Cleanup();}
                    catch(IOException error){Console.Error.WriteLine("Release work cleanup retained: "+error.Message);}
                    catch(UnauthorizedAccessException error){Console.Error.WriteLine("Release work cleanup retained: "+error.Message);}
                    catch(InvalidDataException error){Console.Error.WriteLine("Release work cleanup retained: "+error.Message);}
                }
            }
        }
        public string Version(Campaign item)
        {
            var saved = Installed(item.id); return saved == null ? item.version : saved.version;
        }
        public static void ValidateRelease(DedicatedRelease release)
        {
            if (release == null) throw new InvalidDataException("설치 목록이 없습니다.");
            if (release.voice != null && (release.id != "sc-evo" || release.voice != "en"))
                throw new InvalidDataException("지원하지 않는 음성 설치 정보입니다.");
            Identity(release.id);
            if (release.schema != 1 || String.IsNullOrWhiteSpace(release.version) || release.version.Length > 160 ||
                release.files == null || release.files.Count == 0 || release.files.Count > 1000 ||
                release.packages == null || release.packages.Count == 0 || release.packages.Count > 32 ||
                release.launches == null || release.launches.Count == 0 || release.launches.Count > 3)
                throw new InvalidDataException("전용 캠페인 설치 목록 형식이 올바르지 않습니다.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in release.files)
            {
                if (file == null || !paths.Add(Relative(file.path)) || !HashText(file.sha256) || file.bytes < 4 || file.bytes > 2L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("설치 파일이 중복되거나 검증 정보가 올바르지 않습니다.");
            }
            if (release.files.Sum(f => f.bytes) > 32L * 1024 * 1024 * 1024) throw new InvalidDataException("전용 캠페인 설치 용량 한도를 초과했습니다.");
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool allExplicit = release.packages.All(bundle => bundle != null && bundle.entries != null);
            foreach (var bundle in release.packages)
            {
                if (bundle == null || !BundleUrl(bundle.url) ||
                    !HashText(bundle.sha256) || bundle.bytes <= 0 ||
                    bundle.bytes > DistributionPolicy.MaximumBytes)
                    throw new InvalidDataException("검증된 ZIP 배포 정보가 필요합니다.");
                if (bundle.entries == null) continue;
                if (bundle.entries.Count == 0 || bundle.entries.Count > release.files.Count) throw new InvalidDataException("ZIP 설치 경로 목록이 올바르지 않습니다.");
                foreach (var entry in bundle.entries)
                {
                    ArchiveEntry(entry.Key);
                    if (!paths.Contains(Relative(entry.Value)) || !mapped.Add(entry.Value))
                        throw new InvalidDataException("ZIP 설치 대상이 누락되거나 중복됐습니다.");
                }
            }
            if (allExplicit && mapped.Count != paths.Count)
                throw new InvalidDataException("ZIP 설치 경로 대응표에 빠진 게임 파일이 있습니다.");
            foreach (var launch in release.launches)
                if (launch == null || String.IsNullOrWhiteSpace(launch.label) || launch.label.Length > 80 ||
                    !paths.Contains(launch.path) || !launch.path.StartsWith("Maps/", StringComparison.Ordinal) ||
                    !launch.path.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("실행 맵이 설치 파일 목록에 없습니다.");
        }
        // Shared by every dedicated ZIP package, regardless of campaign ID or
        // publisher registration. A URL suffix never proves a response is ZIP data.
        internal static bool ZipSignature(byte[] prefix,int count)
        {
            return prefix!=null&&count>=4&&prefix.Length>=4&&prefix[0]==(byte)'P'&&
                prefix[1]==(byte)'K'&&((prefix[2]==3&&prefix[3]==4)||
                    (prefix[2]==5&&prefix[3]==6)||(prefix[2]==7&&prefix[3]==8));
        }
        static bool DriveResponseHost(Uri uri)
        {
            if(uri==null||!uri.IsAbsoluteUri||uri.Scheme!="https"||!uri.IsDefaultPort||
                !String.IsNullOrEmpty(uri.UserInfo))return false;
            string host=uri.Host;
            return host.Equals("drive.google.com",StringComparison.OrdinalIgnoreCase)||
                host.Equals("drive.usercontent.google.com",StringComparison.OrdinalIgnoreCase)||
                host.Equals("googleusercontent.com",StringComparison.OrdinalIgnoreCase)||
                host.EndsWith(".googleusercontent.com",StringComparison.OrdinalIgnoreCase);
        }
        static string HtmlInputValue(string html,string name)
        {
            if(String.IsNullOrEmpty(html)||String.IsNullOrEmpty(name))return null;
            string pattern="<input\\b(?=[^>]*\\bname\\s*=\\s*['\\\"]"+
                Regex.Escape(name)+"['\\\"])(?=[^>]*\\bvalue\\s*=\\s*['\\\"]"+
                "(?<value>[A-Za-z0-9_-]{1,256})['\\\"])[^>]*>";
            var match=Regex.Match(html,pattern,RegexOptions.IgnoreCase|RegexOptions.Singleline|RegexOptions.CultureInvariant);
            return match.Success?match.Groups["value"].Value:null;
        }
        internal static string DriveConfirmationUrl(string fileId,string html,
            System.Net.CookieCollection cookies)
        {
            if(!Regex.IsMatch(fileId??"",@"\A[A-Za-z0-9_-]{10,120}\z",RegexOptions.CultureInvariant))return null;
            string token=null;
            if(cookies!=null)
                foreach(System.Net.Cookie cookie in cookies)
                    if(cookie!=null&&cookie.Name.StartsWith("download_warning",StringComparison.OrdinalIgnoreCase)&&
                        Regex.IsMatch(cookie.Value??"",@"\A[A-Za-z0-9_-]{1,256}\z",RegexOptions.CultureInvariant))
                    {token=cookie.Value;break;}
            string formToken=HtmlInputValue(html,"confirm");
            if(formToken!=null)token=formToken;
            if(token==null)
            {
                var query=Regex.Match(html??"",@"(?:[?&]|&amp;)confirm=([A-Za-z0-9_-]{1,256})",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                if(query.Success)token=query.Groups[1].Value;
            }
            if(token==null)return null;
            string uuid=HtmlInputValue(html,"uuid");
            var builder=new UriBuilder("https://drive.usercontent.google.com/download");
            builder.Query="id="+Uri.EscapeDataString(fileId)+"&export=download&confirm="+
                Uri.EscapeDataString(token)+(uuid==null?"":"&uuid="+Uri.EscapeDataString(uuid));
            return builder.Uri.AbsoluteUri;
        }
        static string ReadDriveConfirmationHtml(Stream source)
        {
            const int limit=1024*1024;
            using(var memory=new MemoryStream())
            {
                var buffer=new byte[8192];int count;
                while((count=source.Read(buffer,0,buffer.Length))>0)
                {
                    if(memory.Length+count>limit)
                        throw new InvalidDataException("Google Drive 확인 페이지가 허용된 크기를 초과했습니다.");
                    memory.Write(buffer,0,count);
                }
                return Encoding.UTF8.GetString(memory.ToArray());
            }
        }
        internal static void Download(string url, string output, long bytes, string sha256, Action<WorkProgress> progress, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!BundleUrl(url)) throw new InvalidDataException("허용된 배포 주소가 아닙니다.");
            string driveId = OriginalTranslatorSource.DriveFileId(url);
            string address = driveId == null ? url :
                "https://drive.usercontent.google.com/download?id=" + driveId + "&export=download&confirm=t";
            var driveCookies=driveId==null?null:new CookieContainer();
            var confirmedAddresses=new HashSet<string>(StringComparer.Ordinal);
            try
            {
              for (int redirect = 0; redirect < 6; redirect++)
              {
                cancellation.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.AllowAutoRedirect = false; request.Timeout = 30000; request.ReadWriteTimeout = 30000;
                request.ServicePoint.ConnectionLimit = Math.Max(request.ServicePoint.ConnectionLimit, 3);
                request.UserAgent = "CampaignHangar-Dedicated/1.0";
                if(driveCookies!=null)request.CookieContainer=driveCookies;
                using(cancellation.Register(delegate{try{request.Abort();}catch{}}))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        var next = new Uri(new Uri(address), response.Headers["Location"]);
                        bool publisherRedirect = next.Host == "github.com" || next.Host == "release-assets.githubusercontent.com" ||
                            next.Host == "objects.githubusercontent.com" || next.Host == "mediafilez.forgecdn.net" ||
                            next.Host == "edge.forgecdn.net" || next.Host == "media.forgecdn.net";
                        bool driveRedirect = driveId != null && DriveResponseHost(next);
                        if (next.Scheme != "https" || !next.IsDefaultPort || !String.IsNullOrEmpty(next.UserInfo) ||
                            !(publisherRedirect || driveRedirect))
                            throw new InvalidDataException("허용된 배포 서버 밖으로 이동하는 다운로드입니다.");
                        address = next.AbsoluteUri; continue;
                    }
                    if (response.StatusCode == HttpStatusCode.OK &&
                        ((response.ContentType ?? "").StartsWith("text/html", StringComparison.OrdinalIgnoreCase) ||
                         (response.ContentType ?? "").StartsWith("application/xhtml", StringComparison.OrdinalIgnoreCase)))
                    {
                        if(driveId!=null&&DriveResponseHost(response.ResponseUri))
                        {
                            string html=ReadDriveConfirmationHtml(response.GetResponseStream());
                            string confirmed=DriveConfirmationUrl(driveId,html,
                                driveCookies.GetCookies(response.ResponseUri));
                            if(String.IsNullOrWhiteSpace(confirmed)||!confirmedAddresses.Add(confirmed))
                                throw new InvalidDataException("Google Drive 확인 페이지에서 유효한 대용량 다운로드 토큰을 확인하지 못했습니다.");
                            address=confirmed;
                            continue;
                        }
                        throw new OfficialDownloadRequiresBrowserException();
                    }
                    if (response.StatusCode != HttpStatusCode.OK || (response.ContentLength>=0&&response.ContentLength!=bytes))
                        throw new InvalidDataException("다운로드 응답 크기가 설치 정보와 다릅니다.");
                    if (driveId != null && (response.ContentType == null ||
                        !(response.ContentType.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
                          response.ContentType.StartsWith("application/zip", StringComparison.OrdinalIgnoreCase)) ||
                        !(response.Headers["Content-Disposition"] ?? "").StartsWith("attachment", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Google Drive 공유 페이지/확인 화면입니다. 공식 ZIP 데이터만 설치합니다.");
                    Data.WriteDownloadedZipVerified(response.GetResponseStream,bytes,output,progress,cancellation,sha256);
                    return;
                }
              }
              throw new InvalidDataException("다운로드 이동 횟수가 너무 많습니다.");
            }
            catch
            {
                if (cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation);
                throw;
            }
        }
        internal static bool ManifestResponseUri(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" &&
                uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) &&
                (uri.Host == "github.com" || uri.Host == "release-assets.githubusercontent.com" ||
                 uri.Host == "objects.githubusercontent.com");
        }
        internal static Uri ManifestRedirect(Uri current, int status, string location, int redirect)
        {
            Uri next;
            if (redirect >= 5 || !(status == 301 || status == 302 || status == 303 || status == 307 || status == 308) ||
                String.IsNullOrWhiteSpace(location) || !Uri.TryCreate(current, location, out next) ||
                !ManifestResponseUri(next))
                throw new InvalidDataException("설치 목록의 허용되지 않은 이동입니다.");
            return next;
        }
        public DedicatedRelease FetchRelease(Campaign item, string directory, CancellationToken cancellation)
        {
            if (!Ready(item)) throw new InvalidOperationException("이 캠페인의 검증된 설치본이 아직 등록되지 않았습니다.");
            Identity(item.id);
            // Manifests are small; a strict ceiling also bounds the JSON parser.
            string file = Path.Combine(directory, "release.json");
            var address = new Uri(item.dedicatedManifestUrl);
            cancellation.ThrowIfCancellationRequested();
            CcmSaveArchive.NoLinks(file);
            if(Data.CheckedAttributes(file).HasValue)throw new IOException("설치 목록 경로에 기존 파일이 있습니다.");
            try
            {
                for (int redirect = 0; ; redirect++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!ManifestResponseUri(address)) throw new InvalidDataException("허용되지 않은 설치 목록 주소입니다.");
                    var request = (HttpWebRequest)WebRequest.Create(address);
                    request.AllowAutoRedirect = false; request.Timeout = 30000; request.ReadWriteTimeout = 30000;
                    using (cancellation.Register(delegate { try { request.Abort(); } catch { } }))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (!ManifestResponseUri(response.ResponseUri))
                            throw new InvalidDataException("설치 목록이 GitHub 배포 서버 밖으로 이동했습니다.");
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400)
                        {
                            address = ManifestRedirect(address, status, response.Headers["Location"], redirect);
                            continue;
                        }
                        if (status != 200 || response.ContentLength > 1024 * 1024)
                            throw new InvalidDataException("설치 목록 응답이 올바르지 않습니다.");
                        var release=PinnedInstallMetadata.Receive<DedicatedRelease>(response.GetResponseStream,
                            response.ContentLength,file,item.dedicatedManifestSha256,r=>{
                                ValidateRelease(r);
                                if(r.id!=item.id)throw new InvalidDataException("다른 캠페인의 설치 목록입니다.");
                            },cancellation);
                        release=NormalizeOdysseyLayout(release);
                        RememberRelease(item,release);
                        return release;
                    }
                }
            }
            catch
            {
                cancellation.ThrowIfCancellationRequested();
                throw;
            }
        }
        // CASE 20: install the translator's own ZIP after comparing EVERY map/mod
        // file with the pinned public manifest. The translator's ZIP is not
        // rehosted or repackaged; no executable from it is run. If a publisher
        // changed content, abort before touching StarCraft II.
        internal static DedicatedRelease MatchOfficialTranslatorZip(DedicatedRelease pinned, string sourceZip,
            OriginalTranslatorSource official, CancellationToken cancellation, Action<WorkProgress> progress)
        {
            ValidateRelease(pinned);
            if (official == null || !String.Equals(official.CampaignId, pinned.id, StringComparison.Ordinal))
                throw new InvalidOperationException("이 캠페인은 제작자 공식 ZIP 설치 대상으로 등록되지 않았습니다.");
            string officialUrl = official.DownloadPage;
            var info = new FileInfo(sourceZip);
            if (!info.Exists || !String.Equals(info.Extension, ".zip", StringComparison.OrdinalIgnoreCase) ||
                info.Length < 1 || info.Length > DistributionPolicy.MaximumBytes)
                throw new InvalidDataException("최대 4GiB의 실제 공식 ZIP 파일만 선택할 수 있습니다.");
            // The creator-hosted Antioch ZIP differs from the older mirrored
            // Hangar edition in all 38 MPQ hashes. It is still independently
            // safe to install AS-IS because we verified the original publisher
            // archive's whole-file SHA256. Never rewrite it to match the mirror.
            if (!String.IsNullOrEmpty(official.VerifiedSha256))
            {
                string verifiedHash = Data.Hash(sourceZip, cancellation);
                if (info.Length != official.VerifiedBytes ||
                    !String.Equals(verifiedHash, official.VerifiedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("공식 제작자 ZIP의 배포 버전 또는 SHA-256이 다릅니다. 게임 설치를 변경하지 않았습니다.");
                var expected = pinned.files.ToDictionary(f => f.path, StringComparer.OrdinalIgnoreCase);
                var found = new Dictionary<string, DedicatedFile>(StringComparer.OrdinalIgnoreCase);
                var sourceEntries = new Dictionary<string, string>(StringComparer.Ordinal);
                using (var archive = Data.OpenCampaignZip(sourceZip))
                {
                    if (archive.Entries.Count == 0 || archive.Entries.Count > 100000)
                        throw new InvalidDataException("공식 ZIP의 파일 수가 안전 범위를 벗어납니다.");
                    foreach (var entry in archive.Entries)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                        ArchiveEntry(entry.FullName);
                        DedicatedFile referenced;
                        if (!expected.TryGetValue(entry.FullName, out referenced)) continue;
                        if (entry.Length < 4 || entry.Length > 2L * 1024 * 1024 * 1024 ||
                            found.ContainsKey(referenced.path))
                            throw new InvalidDataException("공식 ZIP에 비정상적이거나 중복된 게임 파일이 있습니다.");
                        string contentHash;
                        using (var stream = entry.Open())
                        using (var digest = SHA256.Create())
                            contentHash = BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                        found.Add(referenced.path, new DedicatedFile {
                            path = referenced.path, bytes = entry.Length, sha256 = contentHash });
                        sourceEntries.Add(entry.FullName, referenced.path);
                        if (progress != null && found.Count % 8 == 0)
                            progress(new WorkProgress("제작자 원본 파일 검증", found.Count, expected.Count, true));
                    }
                }
                if (found.Count != expected.Count)
                    throw new InvalidDataException("공식 원본 ZIP에 현재 캠페인의 시작 맵 또는 의존성 " +
                        (expected.Count - found.Count) + "개가 없습니다. 게임 설치는 변경하지 않았습니다.");
                var originalRelease = Data.Json.Deserialize<DedicatedRelease>(Data.Json.Serialize(pinned));
                originalRelease.files = pinned.files.Select(f => found[f.path]).ToList();
                originalRelease.packages = new List<DedicatedBundle> { new DedicatedBundle {
                    url = officialUrl, bytes = info.Length, sha256 = verifiedHash, entries = sourceEntries } };
                ValidateRelease(originalRelease);
                return originalRelease;
            }
            var remaining = pinned.files.GroupBy(f => f.bytes).ToDictionary(g => g.Key, g => g.ToList());
            var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var archive = Data.OpenCampaignZip(sourceZip))
            {
                if (archive.Entries.Count == 0 || archive.Entries.Count > 100000)
                    throw new InvalidDataException("공식 ZIP의 파일 수가 안전 범위를 벗어납니다.");
                int scanned = 0;
                foreach (var entry in archive.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    ArchiveEntry(entry.FullName);
                    List<DedicatedFile> candidates;
                    if (!remaining.TryGetValue(entry.Length, out candidates) || candidates.Count == 0) continue;
                    string fingerprint;
                    using (var stream = entry.Open())
                    using (var digest = SHA256.Create())
                        fingerprint = BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    var matches = candidates.Where(f => String.Equals(f.sha256, fingerprint, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 0) continue;
                    // Identical content at multiple paths must be associated by
                    // its original location, never assigned to an arbitrary map.
                    var matchingPath = matches.Where(f => entry.FullName.EndsWith(f.path, StringComparison.OrdinalIgnoreCase) ||
                        entry.FullName.EndsWith("/" + Path.GetFileName(f.path), StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matchingPath.Count == 1) matches = matchingPath;
                    if (matches.Count != 1)
                        throw new InvalidDataException("원본 ZIP의 동일한 데이터가 여러 설치 경로에 해당합니다: " + entry.FullName);
                    mapping.Add(entry.FullName, matches[0].path);
                    candidates.Remove(matches[0]);
                    scanned++;
                    if (progress != null && scanned % 8 == 0)
                        progress(new WorkProgress("원 배포 파일 대조", scanned, pinned.files.Count, true));
                }
            }
            var missing = remaining.Values.SelectMany(x => x).ToList();
            if (missing.Count > 0)
                throw new InvalidDataException("원 배포 ZIP이 현재 한국어 설치본과 일치하지 않습니다. " +
                    missing.Count + "개 파일이 누락되거나 수정되었습니다: " +
                    String.Join(", ", missing.Take(5).Select(f => f.path)) +
                    ". 기존 게임 설치와 원본 ZIP은 변경하지 않았습니다.");
            var release = Data.Json.Deserialize<DedicatedRelease>(Data.Json.Serialize(pinned));
            release.packages = new List<DedicatedBundle> {
                new DedicatedBundle { url = officialUrl, bytes = info.Length,
                    sha256 = Data.Hash(sourceZip, cancellation), entries = mapping }
            };
            ValidateRelease(release);
            return release;
        }
        public void InstallOfficialTranslatorZip(Campaign item, string sourceZip, string game,
            Action<WorkProgress> progress, CancellationToken cancellation,
            Func<DedicatedConflict, bool> confirmConflict,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval)
        {
            var original = OriginalTranslatorSource.For(item);
            if (original == null || !Ready(item))
                throw new InvalidOperationException("이 캠페인의 원 배포처 설치를 지원하지 않습니다.");
            CcmSaveArchive.NoLinks(sourceZip);
            using(var parents=new VerifiedRecycle.ParentPins(sourceZip))
            using(var approved=new FileStream(Data.IoPath(sourceZip),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
            string work = Data.Under(root, "original-source-verify-" + Guid.NewGuid().ToString("N"));
            UseVerifiedReleaseWork(item,work,cancellation,FetchRelease,pinned=>{
                var verified = MatchOfficialTranslatorZip(pinned, sourceZip, original, cancellation, progress);
                parents.Verify();
                InstallArchives(verified, item.dedicatedManifestSha256, new[] { sourceZip }, game,
                    progress, cancellation
                    , confirmConflict, null, confirmRemoval);
            });
            }
        }
        public void Install(Campaign item, string gameRoot, Action<WorkProgress> progress, CancellationToken cancellation,
            Func<DedicatedConflict, bool> confirmConflict = null,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval = null)
        {
            InstallRestored(item, gameRoot, progress, cancellation, confirmConflict, null, confirmRemoval);
        }
        void InstallRestored(Campaign item, string gameRoot, Action<WorkProgress> progress, CancellationToken cancellation,
            Func<DedicatedConflict, bool> confirmConflict, Dictionary<string, string> restoredFiles,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval = null)
        {
            RequireGame(gameRoot);
            Directory.CreateDirectory(root);
            string work = Path.Combine(root, "download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var release = FetchRelease(item, work, cancellation);
            InstallSnapshot(release, item.dedicatedManifestSha256, work, gameRoot, progress, cancellation,
                Download, confirmConflict, restoredFiles, confirmRemoval);
        }
        internal void InstallSnapshot(DedicatedRelease release, string manifestHash, string work, string gameRoot,
            Action<WorkProgress> progress, CancellationToken cancellation,
            Action<string, string, long, string, Action<WorkProgress>, CancellationToken> download,
            Func<DedicatedConflict, bool> confirmConflict = null, Dictionary<string, string> restoredFiles = null,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval = null)
        {
            var initialState = RequireGame(gameRoot);
            release = NormalizeOdysseyLayout(release); ValidateRelease(release);
            var conflicts = InstallConflicts(release, initialState);
            string approvedState = null;
            if (conflicts.Count > 0)
            {
                if (confirmRemoval == null)
                    throw new InvalidOperationException(InstallConflictMessage(conflicts));
                string beforeConsent = Data.Json.Serialize(initialState);
                cancellation.ThrowIfCancellationRequested();
                if (!confirmRemoval(conflicts)) throw new OperationCanceledException("기존 전용 캠페인 설치 제거를 취소했습니다.");
                if (!Data.SameJson(Data.Json.Serialize(Current()),beforeConsent))
                    throw new IOException("선택 도중 전용 캠페인 설치 상태가 변경됐습니다. 설치를 다시 확인해 주세요.");
                approvedState = beforeConsent;
            }
            // Removing an overlapping owner later can remove even an identical
            // reused file. Stage those affected files from the verified ZIP.
            var atRisk = initialState.installed
                .Where(c => conflicts.Any(x => x.campaignId == c.id))
                .SelectMany(c => c.release.files).Select(f => f.path).ToArray();
            var reusable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var ccmLibrary = new Library(Path.GetDirectoryName(root));
            var ccm = ccmLibrary.Current();
            bool activeHere = ccm.active != null && String.Equals(ccm.gameRoot, Path.GetFullPath(gameRoot), StringComparison.OrdinalIgnoreCase);
            var ccmPaths=ccm.files.Select(f=>f.path).ToList();
            if(activeHere&&ccmLibrary.IsVanillaCcmActive)
            {
                var vanilla=ccmLibrary.VanillaActive();
                ccmPaths.AddRange(vanilla.dependencies.Concat(vanilla.maps).Select(f=>f.node.path));
            }
            long scanned = 0, total = release.files.Sum(f => f.bytes);
            foreach (var file in release.files)
            {
                cancellation.ThrowIfCancellationRequested();
                string path = Target(gameRoot, file.path);
                bool conflict = activeHere && Overlap(new[] { file.path },ccmPaths) != null;
                if (!conflict && !atRisk.Any(p => Overlap(new[] { file.path }, new[] { p }) != null) &&
                    File.Exists(path) && new FileInfo(path).Length == file.bytes &&
                    Data.Hash(path, cancellation, progress == null ? null : new Action<long, long>((done, size) =>
                        progress(new WorkProgress("기존 파일 확인", scanned + done, total, true)))) == file.sha256)
                    reusable.Add(file.path, file.sha256);
                scanned += file.bytes;
                if (progress != null) progress(new WorkProgress("기존 파일 확인", scanned, total, true));
            }
            bool allReused = reusable.Count == release.files.Count;
            var needed = Enumerable.Range(0, release.packages.Count).Where(i => !allReused &&
                (release.packages[i].entries == null || release.packages[i].entries.Values.Any(path => !reusable.ContainsKey(path)))).ToArray();
            if (progress != null) progress(new WorkProgress(allReused ? "기존 파일 일치 · 다운로드 생략" :
                "기존 파일 " + reusable.Count + "/" + release.files.Count + "개 재사용", 0, needed.Sum(i => release.packages[i].bytes), true));
            var paths = new string[release.packages.Count];
            var completed = new long[release.packages.Count];
            long downloadBytes = needed.Sum(i => release.packages[i].bytes);
            object gate = new object();
            try
            {
                Parallel.ForEach(needed, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellation }, i => {
                    var bundle = release.packages[i];
                    string path = Path.Combine(work, i + ".zip");
                    download(bundle.url, path, bundle.bytes, bundle.sha256, progress == null ? null : new Action<WorkProgress>(value => {
                        lock (gate)
                        {
                            completed[i] = value.completed;
                            progress(new WorkProgress("필요한 파일 다운로드", completed.Sum(), downloadBytes, true));
                        }
                    }), cancellation);
                    paths[i] = path;
                });
            }
            catch (AggregateException error)
            {
                var failures = error.Flatten().InnerExceptions;
                if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
                throw;
            }
            cancellation.ThrowIfCancellationRequested();
            InstallPrepared(release, manifestHash, paths, gameRoot, progress, cancellation
                ,
                confirmConflict, restoredFiles, reusable, confirmRemoval, approvedState);
        }
        static bool PreviousGame(DedicatedState state,string game)
        {
            if(state.installed.Count==0||String.Equals(state.gameRoot,Path.GetFullPath(game),StringComparison.OrdinalIgnoreCase))
                return false;
            if(!state.installed.All(saved=>AllFilesMissing(state,saved)))
                throw new InvalidOperationException("전용 캠페인이 다른 게임 경로에 설치돼 있습니다.");
            return true;
        }
        DedicatedState RequireGame(string game)
        {
            if (!Path.IsPathRooted(game) || !File.Exists(Path.Combine(game, "StarCraft II.exe")))
                throw new InvalidOperationException("스타2 게임 경로를 먼저 선택해 주세요.");
            ExternalCampaigns.RequireGameClosed(game);
            if (Directory.Exists(transaction)) throw new InvalidOperationException("전용 캠페인의 미완료 설치를 먼저 복구해 주세요.");
            var state=Current();
            return PreviousGame(state,game)?new DedicatedState():state;
        }
        public void InstallArchives(DedicatedRelease release, string manifestHash, IList<string> archives, string game,
            Action<WorkProgress> progress, CancellationToken cancellation
            ,
            Func<DedicatedConflict, bool> confirmConflict = null, Dictionary<string, string> restoredFiles = null,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval = null)
        {
            InstallPrepared(release, manifestHash, archives, game, progress, cancellation
                ,
                confirmConflict, restoredFiles, null, confirmRemoval, null);
        }
        void InstallPrepared(DedicatedRelease release, string manifestHash, IList<string> archives, string game,
            Action<WorkProgress> progress, CancellationToken cancellation
            ,
            Func<DedicatedConflict, bool> confirmConflict, Dictionary<string, string> restoredFiles,
            Dictionary<string, string> reusable, Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval,
            string approvedState)
        {
            RequireGame(game); release = NormalizeOdysseyLayout(release); ValidateRelease(release);
            if (!HashText(manifestHash) || archives.Count != release.packages.Count) throw new InvalidDataException("설치 자료가 누락됐습니다.");
            string work = Path.Combine(root, "stage-" + Guid.NewGuid().ToString("N"));
            using(var workScope=new Storage.InstallWorkScope(work))
            {
            string archivedState=null;
            try
            {
            var declared = release.files.ToDictionary(f => f.path, StringComparer.OrdinalIgnoreCase);
            var extracted = new HashSet<string>(reusable == null ? Enumerable.Empty<string>() : reusable.Keys, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var variantDonors=new List<VariantArchiveDonor>();
            var extractBuffer=new byte[1024*1024];
            for (int i = 0; i < archives.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var bundle = release.packages[i];
                var packageTargets=bundle.entries==null?null:
                    new HashSet<string>(bundle.entries.Values,StringComparer.Ordinal);
                if (archives[i] == null)
                {
                    if (reusable == null || (bundle.entries == null ? reusable.Count != release.files.Count :
                        bundle.entries.Values.Any(path => !reusable.ContainsKey(path))))
                        throw new InvalidDataException("필요한 설치 ZIP이 누락됐습니다.");
                    continue;
                }
                var zipCheck = new AuthorInstallProgress(progress, "dedicated-zip-check-" + i,
                    "설치 ZIP 확인", bundle.bytes);
                // Keep the verified ZIP open until extraction completes.
                // Prevent a second path open from reading different bytes.
                using(var archiveFile=new FileStream(Data.IoPath(archives[i]),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                if (archiveFile.Length != bundle.bytes ||
                    zipCheck.HashOpen(archiveFile, cancellation, "설치 ZIP " + (i + 1) + " / " + archives.Count + "개") != bundle.sha256)
                    throw new InvalidDataException("설치 ZIP의 크기 또는 SHA256이 다릅니다.");
                archiveFile.Position=0;
                long extractBytes = release.files.Where(f =>
                    (packageTargets == null || packageTargets.Contains(f.path)) &&
                    (reusable == null || !reusable.ContainsKey(f.path))).Sum(f => f.bytes);
                var extractWork = new AuthorInstallProgress(progress, "dedicated-extract-" + i,
                    "캠페인 파일 확인·준비", extractBytes);
                using (var zip = Data.OpenCampaignZip(archiveFile))
                {
                    foreach (var entry in zip.Entries)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (bundle.entries != null)
                        {
                            ArchiveEntry(entry.FullName.TrimEnd('/'));
                            if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                            if (!bundle.entries.ContainsKey(entry.FullName)) continue;
                        }
                        if (entry.FullName == "LICENSE-RPS.txt" || entry.FullName == "SOURCE.txt") continue;
                        DedicatedFile file;
                        string relative = Relative(bundle.entries == null ? entry.FullName : bundle.entries[entry.FullName]);
                        if (!declared.TryGetValue(relative, out file) || !seen.Add(relative) || entry.Length != file.bytes)
                            throw new InvalidDataException("ZIP 내용이 검증된 설치 파일 목록과 다릅니다: " + relative);
                        if (reusable != null && reusable.ContainsKey(relative)) continue;
                        extracted.Add(relative);
                        extractWork.Report(extractWork.Completed,
                            "파일 " + extracted.Count + "/" + release.files.Count + " · " + Path.GetFileName(relative));
                        string target = Data.Under(work, relative);
                        workScope.PrepareParent(target);
                        using (var input = entry.Open())
                        using (var output = BulkCleanup.CreateDownloadStaging(target))
                        using (var digest = SHA256.Create())
                        {
                            bool verified=false;
                            try
                            {
                            var buffer = extractBuffer; int count; long total = 0;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                cancellation.ThrowIfCancellationRequested(); total += count;
                                if (total > file.bytes) throw new InvalidDataException("압축 파일이 선언된 크기를 초과했습니다.");
                                output.Write(buffer, 0, count);
                                digest.TransformBlock(buffer, 0, count, buffer, 0);
                                extractWork.Add(count);
                            }
                            if (total != file.bytes) throw new InvalidDataException("압축 파일이 잘렸습니다.");
                            digest.TransformFinalBlock(new byte[0], 0, 0);
                            if (BitConverter.ToString(digest.Hash).Replace("-", "").ToLowerInvariant() != file.sha256)
                                throw new InvalidDataException("설치 파일의 SHA256이 다릅니다: " + relative);
                            output.Flush(true);output.Position=0;
                            if (!DirectoryModMember(relative)&&!Sc2MpqHeader(output))
                                throw new InvalidDataException("SC2 MPQ 형식이 아닙니다: " + relative);
                            workScope.RecordOpen(target,output,file.sha256);verified=true;
                            }
                            finally
                            {
                                if(!verified)try{BulkCleanup.DiscardDownloadStaging(output);}
                                catch(IOException){}catch(UnauthorizedAccessException){}
                            }
                        }
                        if(VariantPath(relative))
                        {
                            var donor=CaptureVariantArchiveDonor(archiveFile,archives[i],bundle,entry.FullName,file);
                            if(donor!=null)variantDonors.Add(donor);
                        }
                        extractWork.Report(extractWork.Completed);
                    }
                }
                }
            }
            if (extracted.Count != release.files.Count) throw new InvalidDataException("ZIP에 필요한 파일이 누락됐습니다.");
            // All ZIPs are now verified. Only now may a user-approved removal
            // change the installed state. A canceled or failed download never
            // removes an existing campaign.
            cancellation.ThrowIfCancellationRequested();
            var prior = Current();
            if(PreviousGame(prior,game))
            {
                // Never transfer the old game's original-file ownership to the new game.
                var proof=Library.OptionalStateProof(statePath);
                if(proof==null||!Data.SameState(Current(),prior)||Data.CheckedAttributes(transaction).HasValue)
                    throw new IOException("설치 준비 전 설치 목록이 변경되었습니다.");
                Library.RequireOptionalStateProof(statePath,proof);
                string archive=Path.Combine(root,"installed-previous-"+Guid.NewGuid().ToString("N")+".json");
                File.Move(statePath,archive);
                archivedState=archive;
                prior=new DedicatedState();
            }
            var conflicts = InstallConflicts(release, prior);
            var removedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = Data.Json.Deserialize<DedicatedState>(Data.Json.Serialize(prior));
            if (conflicts.Count > 0)
            {
                string beforeConsent = Data.Json.Serialize(prior);
                if (approvedState == null)
                {
                    if (confirmRemoval == null)
                        throw new InvalidOperationException(InstallConflictMessage(conflicts));
                    cancellation.ThrowIfCancellationRequested();
                    if (!confirmRemoval(conflicts)) throw new OperationCanceledException("기존 전용 캠페인 설치 제거를 취소했습니다.");
                    approvedState = beforeConsent;
                }
                if (!Data.SameJson(approvedState,beforeConsent) || !Data.SameJson(Data.Json.Serialize(Current()),approvedState))
                    throw new IOException("확인한 전용 캠페인 설치 상태가 바뀌었습니다. 자동 제거하지 않았습니다.");
                // Check all selected installed owners before touching the first
                // one: one edited/blocked owner must not strand a previous
                // owner in the uninstalled state.
                var ownedBefore = Owned(prior);
                var affectedOwners = prior.installed
                    .Where(c => conflicts.Any(x => x.campaignId == c.id))
                    .SelectMany(c => c.release.files).Select(f => f.path)
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var path in affectedOwners)
                {
                    string expected;
                    if (!ownedBefore.TryGetValue(path, out expected) ||
                        CurrentHash(Target(game, path)) != expected)
                        throw new IOException("기존 전용 캠페인 파일이 외부에서 변경되어 설치 제거를 진행하지 않았습니다: " + path);
                    removedFiles.Add(path);
                }
                var owners=conflicts.Select(conflict=>conflict.campaignId).Distinct(StringComparer.Ordinal).ToArray();
                var shapes=ShapeConflicts(removedFiles,release.files.Select(f=>f.path));
                foreach(var shape in shapes)
                {
                    RequireOwnedShapeRoot(prior,ownedBefore,shape,game);
                    RequireShapeAccess(game,shape);
                }
                var removedPaths=RequireConflictRemovalAccess(prior,owners,game);
                RequireDedicatedIncomingAccess(game,release.files.Where(f=>!shapes.Any(s=>InShape(f.path,s))).Select(f=>
                    new KeyValuePair<string,string>(f.path,f.sha256)),removedPaths);
                foreach (var owner in owners)
                {
                    cancellation.ThrowIfCancellationRequested();
                    next=WithoutOwner(next,owner);
                }
                if (InstallConflicts(release, next).Count != 0)
                    throw new IOException("다른 전용 캠페인과 파일 충돌이 남아 새 설치를 중단했습니다.");
            }
            else if (approvedState != null && !Data.SameJson(Data.Json.Serialize(Current()),approvedState))
                throw new IOException("설치 상태가 변경되어 승인된 설치를 계속하지 않았습니다.");
            // The old state is kept intact until ONE transaction publishes
            // the entire approved replacement, including owner removals.
            var old = prior;
            if(!Data.SameState(Current(),old))
                throw new IOException("설치 상태가 변경되어 교체를 중단했습니다.");
            next.gameRoot = Path.GetFullPath(game);
            next.installed.RemoveAll(c => c.id == release.id);
            next.installed.Add(new DedicatedInstalled { id = release.id, version = release.version, manifestSha256 = manifestHash, release = release });
            if (release.files.Any(f => VariantPath(f.path))) next.activeVariantId = release.id;
            var affected = release.files.Select(f => f.path).Concat(old.installed.Where(c => c.id == release.id)
                .SelectMany(c => c.release.files).Select(f => f.path)).Concat(removedFiles);
            Change(old, next, game, work, cancellation, affected, confirmConflict, progress, restoredFiles, reusable, repairId: release.id,strictBeforePaths:removedFiles);
            if (old.installed.Any(c => c.id == release.id && HasLegacyOdysseyLayout(c.release)))
                CleanupLegacyOdysseyEmptyFolders(game);
            foreach(var donor in variantDonors)TryRecordVariantDonor(donor);
            }
            catch
            {
                if(archivedState!=null&&!Data.CheckedAttributes(transaction).HasValue&&!Data.CheckedAttributes(statePath).HasValue)
                    File.Move(archivedState,statePath);
                throw;
            }
            finally
            {
                // The staged MPQ copies are no longer needed after the
                // committed transaction. Retain them only while recovery may
                // require a pending dedicated transaction.
                if (!Data.CheckedAttributes(transaction).HasValue)
                {
                    try { workScope.Cleanup(); }
                    catch (IOException) { /* A locked staging file is never a reason to undo a commit. */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
            }
        }
        sealed class InstalledPathIndex
        {
            readonly Dictionary<string,List<DedicatedFile>> exact=new Dictionary<string,List<DedicatedFile>>(StringComparer.OrdinalIgnoreCase);
            readonly string[] ordered;
            internal InstalledPathIndex(IEnumerable<DedicatedFile> files)
            {
                foreach(var file in files)
                {
                    string path=file.path.Replace('\\','/');List<DedicatedFile> matches;
                    if(!exact.TryGetValue(path,out matches))exact.Add(path,matches=new List<DedicatedFile>());
                    matches.Add(file);
                }
                ordered=exact.Keys.OrderBy(path=>path,StringComparer.OrdinalIgnoreCase).ToArray();
            }
            internal bool Conflicts(DedicatedFile incoming)
            {
                string path=incoming.path.Replace('\\','/');List<DedicatedFile> same;
                if(exact.TryGetValue(path,out same)&&same.Any(existing=>
                    !String.Equals(existing.path,incoming.path,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(existing.sha256,incoming.sha256,StringComparison.OrdinalIgnoreCase)))return true;
                // Packed containers conflict with descendants; matching shared
                // files remain reusable. Preserve exact separator/hash rules.
                for(int slash=path.LastIndexOf('/');slash>0;slash=path.LastIndexOf('/',slash-1))
                    if(exact.ContainsKey(path.Substring(0,slash)))return true;
                string prefix=path+"/";
                int position=Array.BinarySearch(ordered,prefix,StringComparer.OrdinalIgnoreCase);
                if(position<0)position=~position;
                return position<ordered.Length&&ordered[position].StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
            }
        }
        internal static List<DedicatedConflict> InstallConflicts(DedicatedRelease release, DedicatedState state)
        {
            ValidateRelease(release);
            var found = new List<DedicatedConflict>();
            foreach (var installed in state.installed.Where(c => c.id != release.id))
            {
                var index=new InstalledPathIndex(installed.release.files);
                var conflicts=release.files.Where(index.Conflicts).Select(file=>file.path)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path=>path,StringComparer.OrdinalIgnoreCase).ToArray();
                string name=String.IsNullOrWhiteSpace(installed.release.name)?installed.id:installed.release.name;
                foreach(string path in conflicts)
                    found.Add(new DedicatedConflict(installed.id,name,path));
            }
            return found;
        }
        static string InstallConflictMessage(IReadOnlyList<DedicatedConflict> conflicts)
        {
            return "설치된 전용 캠페인과 파일 경로·버전이 겹칩니다: " +
                String.Join("; ", conflicts.GroupBy(c=>c.campaignId,StringComparer.Ordinal)
                    .Select(group=>group.First().campaignName+" ("+group.Count()+"개: "+
                        String.Join(", ",group.Select(c=>c.path))+ ")")) +
                ". 기존 전용 캠페인을 자동으로 제거하지 않았습니다.";
        }
        static DedicatedState WithoutOwner(DedicatedState old,string id)
        {
            var next = Data.Json.Deserialize<DedicatedState>(Data.Json.Serialize(old));
            next.installed.RemoveAll(c => c.id == id);
            if (next.activeVariantId == id)
            {
                var remainingVariant = next.installed.LastOrDefault(c => c.release.files.Any(f => VariantPath(f.path)));
                next.activeVariantId = remainingVariant == null ? null : remainingVariant.id;
            }
            return next;
        }
        internal static void RequireCompatibleConflictLayout(IEnumerable<string> before,IEnumerable<string> after)
        {
            var previous=before.Select(Relative).ToArray();
            foreach(string path in after.Select(Relative))
                if(previous.Any(p=>p.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase)||
                    path.StartsWith(p+"/",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("파일형·폴더형 모드 사이의 교체는 자동 충돌 제거로 처리하지 않습니다. 기존 캠페인과 파일을 보존했습니다. 먼저 기존 작품을 별도로 제거한 뒤 새 설치를 진행해 주세요: "+path);
        }
        static List<string> RequireConflictRemovalAccess(DedicatedState initial,IEnumerable<string> owners,string game)
        {
            var removed=new List<string>();
            var current=initial;
            foreach(string id in owners)
            {
                var before=Owned(current);
                var next=WithoutOwner(current,id);
                var after=Owned(next);
                foreach(string path in current.installed.Single(c=>c.id==id).release.files.Select(f=>f.path))
                {
                    string oldHash,newHash;
                    before.TryGetValue(path,out oldHash);
                    after.TryGetValue(path,out newHash);
                    if(oldHash==newHash)continue;
                    bool restoreOriginal=newHash==null&&current.originals.Any(f=>
                        String.Equals(f.path,path,StringComparison.OrdinalIgnoreCase)&&f.sha256!=null);
                    Storage.RequireTargetMutationAccess(Target(game,path),newHash!=null||restoreOriginal,false,true);
                    removed.Add(path);
                }
                current=next;
            }
            return removed;
        }
        static void RequireDedicatedIncomingAccess(string game,IEnumerable<KeyValuePair<string,string>> incoming,
            IEnumerable<string> removedPaths)
        {
            var removed=removedPaths.ToArray();
            foreach(var file in incoming)
            {
                string path=Target(game,file.Key);
                bool replaced=Overlap(new[]{file.Key},removed)!=null;
                var attributes=Data.CheckedAttributes(path);
                if(!replaced&&attributes.HasValue&&(attributes.Value&FileAttributes.Directory)==0&&
                    CurrentHash(path)==file.Value)continue;
                // A packed container scheduled to be removed can become a
                // directory. Probe that existing ancestor, not an impossible
                // child of the still-present packed file.
                string relative=file.Key.Replace('\\','/');
                string packed=removed.Select(x=>x.Replace('\\','/')).Where(x=>
                    relative.StartsWith(x+"/",StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x=>x.Length).FirstOrDefault(x=>File.Exists(Target(game,x)));
                if(packed!=null)
                    Storage.RequireTargetMutationAccess(Target(game,packed),false,true,true);
                else Storage.RequireTargetMutationAccess(path,true,false,attributes.HasValue);
            }
        }
        public void Uninstall(string id, string game, Action<WorkProgress> progress = null)
        {
            var old = RequireGame(game); Identity(id);
            if (!old.installed.Any(c => c.id == id)) return;
            var next=WithoutOwner(old,id);
            Change(old, next, game, null, CancellationToken.None,
                old.installed.Single(c => c.id == id).release.files.Select(f => f.path), null, progress, null, null, repairId: id);
        }
        static Dictionary<string, string> Owned(DedicatedState state)
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!String.IsNullOrWhiteSpace(state.activeVariantId) &&
                !state.installed.Any(c => c.id == state.activeVariantId))
                throw new InvalidDataException("공용 모드 선택 기록이 설치 캠페인과 일치하지 않습니다.");
            foreach (var campaign in state.installed)
            {
                ValidateRelease(campaign.release);
                foreach (var file in campaign.release.files)
                {
                    string hash;
                    if (files.TryGetValue(file.path, out hash) && hash != file.sha256)
                    {
                        if (!VariantPath(file.path) || String.IsNullOrWhiteSpace(state.activeVariantId))
                            throw new InvalidOperationException("다른 전용 캠페인이 같은 공용 파일의 다른 버전을 사용합니다: " + file.path);
                        if (campaign.id == state.activeVariantId) files[file.path] = file.sha256;
                        continue;
                    }
                    files[file.path] = file.sha256;
                }
            }
            return files;
        }
        void Change(DedicatedState old, DedicatedState next, string game, string stage, CancellationToken cancellation
            ,
            IEnumerable<string> affectedPaths,
            Func<DedicatedConflict, bool> confirmConflict = null, Action<WorkProgress> progress = null,
            Dictionary<string, string> restoredFiles = null, Dictionary<string, string> reusable = null,
            bool allowMissingRemoval = false, string repairId = null,IEnumerable<string> strictBeforePaths=null)
        {
            var after = Owned(next);
            var affected = new HashSet<string>(affectedPaths, StringComparer.OrdinalIgnoreCase);
            ProtectDedicated(affected,game,confirmConflict,progress,cancellation,
                after.Where(f=>affected.Contains(f.Key)),restored=>{
                ChangeProtected(old,next,game,stage,cancellation
                    ,affected,progress,restored??restoredFiles,reusable,allowMissingRemoval,repairId,strictBeforePaths);
                return true;
            });
        }
        void ChangeProtected(DedicatedState old,DedicatedState next,string game,string stage,CancellationToken cancellation
            ,HashSet<string> affected,Action<WorkProgress> progress,Dictionary<string,string> restored,
            Dictionary<string,string> reusable,bool allowMissingRemoval,string repairId,IEnumerable<string> strictBeforePaths)
        {
            var before=Owned(old);var after=Owned(next);
            var stateEntry=Library.OptionalStateProof(statePath);
            var trackedState=stateEntry;
            if(!Data.SameState(Current(),old))throw new IOException("설치 준비 전 설치 목록이 변경되었습니다.");
            Library.RequireOptionalStateProof(statePath,stateEntry);
            var shapes=ShapeConflicts(before.Keys,after.Keys);
            foreach(var original in old.originals)
            {
                string shape=ShapeRoot(original.path);
                if(shape!=null&&String.Equals(shape,original.path,StringComparison.OrdinalIgnoreCase)&&
                    affected.Any(p=>InShape(p,shape))&&
                    (DirectoryHash(original.sha256)||before.Keys.Any(p=>InShape(p,shape)&&
                        !String.Equals(p,shape,StringComparison.OrdinalIgnoreCase))))
                    shapes.Add(shape);
            }
            if(deferredShapeRoots!=null&&String.Equals(deferredHandoffRoot,root,StringComparison.OrdinalIgnoreCase))
                shapes.UnionWith(deferredShapeRoots.Where(s=>affected.Any(p=>InShape(p,s))));
            Func<string,bool> inShape=p=>shapes.Any(s=>InShape(p,s));
            foreach(var shape in shapes)
            {
                if(before.Keys.Any(p=>InShape(p,shape)))RequireOwnedShapeRoot(old,before,shape,game);
                RequireShapeAccess(game,shape);
            }
            bool approved = RepairApproved(game, repairId);
            var absent = stage==null ? null : old.installed.SingleOrDefault(c=>c.id==repairId);
            var missingPaths = AllFilesMissing(old,absent)
                ? new HashSet<string>(absent.release.files.Select(f=>f.path),StringComparer.OrdinalIgnoreCase) : null;
            var damaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var strict=new HashSet<string>(strictBeforePaths??Enumerable.Empty<string>(),StringComparer.OrdinalIgnoreCase);
            var currentHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var checkingFiles = before.Where(file => affected.Contains(file.Key)&&!inShape(file.Key)).ToArray();
            var checking = new AuthorInstallProgress(progress, "dedicated-before-change",
                "설치 파일 확인", checkingFiles.Sum(f => File.Exists(Target(game, f.Key)) ?
                    new FileInfo(Target(game, f.Key)).Length : 0L));
            foreach (var file in checkingFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                string expected;
                if (restored == null || !restored.TryGetValue(file.Key, out expected)) expected = file.Value;
                string checkingPath = Target(game, file.Key);
                if (Directory.Exists(checkingPath))
                    throw new IOException("파일 위치에 폴더형 모드가 있어 자동으로 변경하지 않습니다: " + file.Key);
                bool exists = File.Exists(checkingPath);
                bool freshInstall = !exists && missingPaths!=null && missingPaths.Contains(file.Key);
                if ((approved || allowMissingRemoval || freshInstall) && !exists)
                {
                    // File.Exists also returns false for denied access. Only
                    // confirmed absence may be interpreted as a missing file.
                    try { File.GetAttributes(checkingPath);
                        throw new IOException("설치 파일 상태를 확인할 수 없습니다: " + file.Key); }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
                string hash = exists ? checking.HashFile(checkingPath,
                    cancellation, Path.GetFileName(checkingPath)) : null;
                currentHashes[file.Key] = hash;
                if (hash != expected && !(allowMissingRemoval && stage == null && hash == null && !after.ContainsKey(file.Key)))
                {
                    if ((!approved&&!freshInstall)||strict.Contains(file.Key)) throw new DedicatedDamageException(file.Key);
                    // Do not infer original ownership from damaged bytes.
                    if (!old.originals.Any(x => String.Equals(x.path, file.Key, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("원본 소유 기록이 없어 안전한 자동 복구를 중단했습니다: " + file.Key);
                    damaged.Add(file.Key);
                }
            }
            if (reusable != null)
                foreach (var file in reusable)
                {
                    if(inShape(file.Key))continue;
                    cancellation.ThrowIfCancellationRequested();
                    string hash;
                    if (!currentHashes.TryGetValue(file.Key, out hash))
                        currentHashes[file.Key] = hash = CurrentHash(Target(game, file.Key));
                    if (hash != file.Value) throw new IOException("재사용할 파일이 확인 후 변경돼 설치를 중단했습니다: " + file.Key);
                }
            // A handful of Mass Recall editions share a fixed filename but
            // require incompatible cinematics bytes. Preserve both SHA-pinned
            // variants outside the SC2 install before any replacement. Every
            // other shared-file version conflict remains a hard error.
            foreach (string path in before.Keys.Concat(after.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!VariantPath(path) || !affected.Contains(path)) continue;
                if(inShape(path))throw new IOException("공용 버전 변형 파일은 컨테이너 교체를 지원하지 않습니다.");
                string beforeHash, afterHash;
                before.TryGetValue(path, out beforeHash);
                after.TryGetValue(path, out afterHash);
                if (String.Equals(beforeHash, afterHash, StringComparison.OrdinalIgnoreCase)) continue;
                if (beforeHash != null)
                {
                    string live = Target(game, path);
                    if (allowMissingRemoval && afterHash == null && !Data.CheckedAttributes(live).HasValue) continue;
                    if (CurrentHash(live) != beforeHash)
                    {
                        if (!damaged.Contains(path)) throw new DedicatedDamageException(path);
                        // If another remaining installation needs this old
                        // variant, require an already verified cache.
                        if (next.installed.Any(c => c.release.files.Any(f => VariantPath(f.path) && f.sha256 == beforeHash)) &&
                            (!File.Exists(VariantBackup(beforeHash)) || Data.Hash(VariantBackup(beforeHash)) != beforeHash))
                            throw new IOException("다른 캠페인용 공용 모드의 검증된 보관본이 없어 변경하지 않았습니다: " + path);
                    }
                    else RememberVariant(live, beforeHash);
                }
                if (afterHash != null)
                {
                    string incoming = stage == null ? null : Data.Under(stage, path);
                    if (incoming != null && File.Exists(incoming)) RememberVariant(incoming, afterHash);
                    else if (!File.Exists(VariantBackup(afterHash)) ||
                        Data.Hash(VariantBackup(afterHash)) != afterHash)
                        throw new IOException("공용 모드의 검증된 보관본이 없어 버전 전환을 중단했습니다. 해당 캠페인을 다시 설치해 주세요: " + path);
                }
            }
            var changes = new List<DedicatedChange>();
            var originals = next.originals.ToDictionary(f => f.path, StringComparer.OrdinalIgnoreCase);
            string backupGroup = "originals/" + Guid.NewGuid().ToString("N");
            string preparation = Path.Combine(root, "prepare-" + Guid.NewGuid().ToString("N"));
            Storage.InstallWorkScope preparationScope=null,originalScope=null;
            try
            {
            preparationScope=new Storage.InstallWorkScope(preparation);
            if(shapes.Count!=0)
            {
                foreach(string shape in shapes.OrderBy(s=>s,StringComparer.OrdinalIgnoreCase))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string live=Target(game,shape),hash=Library.ShapeHash(live);
                    string wanted=OwnerShapeHash(after,shape);
                    DedicatedOriginal original;
                    if(!originals.TryGetValue(shape,out original))
                    {
                        if(originals.Keys.Any(p=>InShape(p,shape)))
                            throw new IOException("기존 개별 파일 원본 기록과 컨테이너 원본 기록이 섞였습니다.");
                        original=new DedicatedOriginal{path=shape,sha256=hash};
                        if(hash!=null)
                        {
                            original.backup=backupGroup+"/"+shape;
                            string backup=Data.Under(root,original.backup);
                            if(originalScope==null)originalScope=new Storage.InstallWorkScope(Data.Under(root,backupGroup));
                            Library.CopyOwnedPreparationTree(originalScope,live,backup);Library.RequireShapeHash(backup,hash);
                        }
                        originals.Add(shape,original);
                    }
                    RequireShapeOriginal(original,shape);
                    string prepared=Data.Under(preparation,"after/"+shape);
                    if(wanted==null)
                    {
                        wanted=original.sha256;
                        if(wanted!=null)Library.CopyOwnedPreparationTree(preparationScope,Data.Under(root,original.backup),prepared);
                    }
                    else
                    {
                        foreach(var file in after.Where(f=>InShape(f.Key,shape)))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            string source=stage==null?null:Data.Under(stage,file.Key);
                            if(source==null||!File.Exists(source))
                            {
                                string oldHash;
                                if(!before.TryGetValue(file.Key,out oldHash)||oldHash!=file.Value)
                                    throw new IOException("컨테이너의 검증된 설치 소스가 없습니다: "+file.Key);
                                source=Target(game,file.Key);
                            }
                            if(CurrentHash(source)!=file.Value)
                                throw new IOException("컨테이너 설치 소스 SHA가 다릅니다: "+file.Key);
                            string dest=Data.Under(preparation,"after/"+file.Key);
                            Library.CopyOwnedPreparationFile(preparationScope,source,dest,file.Value);
                            if(CurrentHash(dest)!=file.Value)
                                throw new IOException("컨테이너 준비 파일 SHA가 다릅니다: "+file.Key);
                        }
                    }
                    Library.RequireShapeHash(prepared,wanted);
                    Library.RequireShapeHash(live,hash);
                    if(hash!=wanted)
                    {
                        var originalProof=hash==null?null:Storage.CaptureInstallShapeProof(live,hash);
                        if(hash!=null)
                        {
                            string backup=Data.Under(preparation,"before/"+shape);
                            Library.CopyOwnedPreparationTree(preparationScope,live,backup);Library.RequireShapeHash(backup,hash);
                        }
                        changes.Add(new DedicatedChange{path=shape,beforeHash=hash,afterHash=wanted,identityBound=true,
                            beforeProof=NodeProof(originalProof),
                            backupProof=NodeProof(preparationScope.RecordedSubtree(Data.Under(preparation,"before/"+shape),hash)),
                            preparedProof=NodeProof(preparationScope.RecordedSubtree(prepared,wanted))});
                    }
                }
            }
            foreach (string path in before.Keys.Concat(after.Keys).Where(path => affected.Contains(path)&&!inShape(path)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string destination = Target(game, path);
                if (Directory.Exists(destination)) throw new IOException("같은 위치에 폴더형 모드가 있어 자동으로 교체하지 않습니다: " + path);
                string hash;
                if (!currentHashes.TryGetValue(path, out hash)) hash = CurrentHash(destination);
                string wanted; bool remains = after.TryGetValue(path, out wanted);
                // Removing one damaged campaign must never remove or replace
                // a shared file still registered to another identical owner.
                // A later verified reinstall repairs that shared file.
                string priorHash;
                if (stage == null && damaged.Contains(path) && remains &&
                    before.TryGetValue(path, out priorHash) && wanted == priorHash) continue;
                if (!originals.ContainsKey(path))
                {
                    var original = new DedicatedOriginal { path = path, sha256 = hash };
                    if (hash != null)
                    {
                        original.backup = backupGroup + "/" + path;
                        if(originalScope==null)originalScope=new Storage.InstallWorkScope(Data.Under(root,backupGroup));
                        Library.CopyOwnedPreparationFile(originalScope,destination,Data.Under(root,original.backup),hash);
                        if (Data.Hash(Data.Under(root, original.backup)) != hash) throw new IOException("최초 파일 백업 검증에 실패했습니다.");
                    }
                    originals.Add(path, original);
                }
                if (!remains)
                {
                    var original = originals[path]; wanted = original.sha256;
                    if (wanted != null && Data.Hash(Data.Under(root, original.backup)) != wanted) throw new IOException("복원할 원본 백업이 변경됐습니다.");
                }
                if (hash != wanted) changes.Add(new DedicatedChange { path = path, beforeHash = hash, afterHash = wanted });
            }
            cancellation.ThrowIfCancellationRequested();
            Storage.RequirePublicationAccess(statePath);
            ExternalRootOverlay.RequireNoOverlap(Path.GetDirectoryName(root),game,changes.Select(c=>c.path));
            foreach(var change in changes)
                if(inShape(change.path))RequireShapeAccess(game,change.path);
                else Storage.RequireTargetMutationAccess(Target(game,change.path),change.afterHash!=null,false,change.beforeHash!=null);
            var preparedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            long preparationBytes = 0;
            foreach (var change in changes)
            {
                if(inShape(change.path))continue;
                change.identityBound=true;
                if (change.beforeHash != null)
                    preparationBytes = checked(preparationBytes + new FileInfo(Target(game, change.path)).Length);
                if (change.afterHash == null) continue;
                string source;
                if (!after.ContainsKey(change.path)) source = Data.Under(root, originals[change.path].backup);
                else if (stage != null && File.Exists(Data.Under(stage, change.path))) source = Data.Under(stage, change.path);
                else if (VariantPath(change.path)) source = VariantBackup(change.afterHash);
                else throw new IOException("전용 캠페인 교체 소스 파일이 없습니다: " + change.path);
                preparedSources.Add(change.path, source);
                preparationBytes = checked(preparationBytes + new FileInfo(source).Length * 2);
            }
            var prepareWork = new AuthorInstallProgress(progress, "dedicated-transaction-prepare",
                stage == null ? "제거·복원 준비" : "안전한 설치 준비", preparationBytes);
            foreach (var change in changes)
            {
                if(inShape(change.path))continue;
                prepareWork.Report(prepareWork.Completed, Path.GetFileName(change.path), true);
                if (change.beforeHash != null)
                {
                    string backup = Data.Under(preparation, "before/" + change.path);
                    string originalId=prepareWork.CopyFileOwned(preparationScope,Target(game,change.path),backup,change.beforeHash,cancellation,false);
                    change.backupProof=NodeProof(preparationScope.RecordedSubtree(backup,change.beforeHash));
                    var member=change.backupProof.files[""];
                    change.beforeProof=new DedicatedNodeProof{directories=new Dictionary<string,string>(),
                        files=new Dictionary<string,Storage.RelocationFile>{{"",new Storage.RelocationFile{
                            identity=originalId,bytes=member.bytes,sha=member.sha}}}};
                }
                if (change.afterHash != null)
                {
                    string source = preparedSources[change.path], target = Data.Under(preparation, "after/" + change.path);
                    prepareWork.CopyFileOwned(preparationScope,source,target,change.afterHash,cancellation,true);
                    change.preparedProof=NodeProof(preparationScope.RecordedSubtree(target,change.afterHash));
                }
                prepareWork.Report(prepareWork.Completed, null, true);
            }
            next.originals = originals.Values.Where(f => after.ContainsKey(f.path)||
                (shapes.Contains(f.path)||String.Equals(ShapeRoot(f.path),f.path,StringComparison.OrdinalIgnoreCase))&&
                after.Keys.Any(p=>InShape(p,f.path))).ToList();
            var journal = new DedicatedJournal { gameRoot = Path.GetFullPath(game), before = old, after = next, changes = changes,
                ledgerIdentityBound=true,ledgerBeforeSha=stateEntry==null?null:stateEntry.sha,
                ledgerBeforeIdentity=stateEntry==null?null:stateEntry.identity };
            var shapeEvidence=RequireShapeJournalOwnership(journal,shapes);
            string preparedJournal=Path.Combine(preparation,"journal.json");
            preparationScope.WriteRecord(preparedJournal,journal);
            string journalSha;
            if(!Data.SameState(ReadPinnedInstallRecord<DedicatedJournal>(preparedJournal,out journalSha),journal))
                throw new IOException("설치 준비 저널이 변경되었습니다.");
            string journalIdentity=preparationScope.RecordedSubtree(preparedJournal,journalSha).files[""].identity;
            string transactionIdentity=Storage.InstallFolderIdentity(preparation);
            if(shapeEvidence.Count!=0)
            {
                string plan=Data.Under(preparation,"shape-plan.json");
                preparationScope.WriteRecord(plan,ShapePlan(journal));
            }
            if (damaged.Count > 0)
                preparationScope.WriteRecord(Path.Combine(preparation, "repair-8808.json"), new {
                    campaign = repairId, operation = stage == null ? "remove" : "reinstall",
                    files = damaged.Select(path => new {
                        path = path, expected = before[path], actual = currentHashes[path],
                        changed = changes.Any(c => String.Equals(c.path, path, StringComparison.OrdinalIgnoreCase)),
                        backup = changes.Any(c => String.Equals(c.path, path, StringComparison.OrdinalIgnoreCase) && c.beforeHash != null)
                            ? "before/" + path : null
                    }).ToArray()
                });
            cancellation.ThrowIfCancellationRequested();
            if(!Data.SameState(Current(),old))
                throw new IOException("교체 준비 중 설치 상태가 변경되었습니다.");
            Library.RequireOptionalStateProof(statePath,stateEntry);
            if(originalScope!=null)
            {
                originalScope.RequireRecordedTree(true);
                originalScope.Dispose();originalScope=null;
            }
            Library.PublishOwnedPreparation(preparationScope,transaction);preparationScope=null;
            string journalPath=Data.Under(transaction,"journal.json");
            try
            {
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                RequireShapePlan(journal,shapeEvidence);
                var applyWork = new AuthorInstallProgress(progress, "dedicated-commit",
                    stage == null ? "설치 제거·원본 복원" : "캠페인 설치", changes.Count, false);
                int appliedCount = 0;
                foreach (var change in changes)
                {
                    applyWork.Report(appliedCount, Path.GetFileName(change.path), true);
                    cancellation.ThrowIfCancellationRequested();
                    RequireInstallRecord(journalPath,journalSha,journalIdentity);
                    string destination = Target(game, change.path);
                    if (ChangeHash(destination,change) != change.beforeHash) throw new IOException("설치 도중 게임 파일이 변경됐습니다: " + change.path);
                    if(ShapeChange(change))ApplyShapeChange(destination,change);
                    else
                    {
                        var previous=RequireFileProof(destination,change.beforeHash);
                        if(change.identityBound)RequireBoundFile(previous,change.beforeProof,change.beforeHash);
                        if(change.identityBound&&change.beforeHash!=null)
                            RequireBoundFile(RequireFileProof(Data.Under(transaction,"before/"+change.path),change.beforeHash),
                                change.backupProof,change.beforeHash);
                        if(change.afterHash==null)
                            Storage.DeleteExactInstallFile(destination,change.beforeHash,previous.identity);
                        else
                        {
                            string source=Data.Under(transaction,"after/"+change.path);
                            var prepared=RequireFileProof(source,change.afterHash);
                            if(change.identityBound)RequireBoundFile(prepared,change.preparedProof,change.afterHash);
                            PublishBoundTransactionFile(source,destination,change.afterHash,change.beforeHash,false,
                                null,previous,prepared,change.identityBound?
                                    (Action<MoveJournalWriter.JournalProof>)(proof=>RecordMutationProof(change,"apply",proof)):null);
                        }
                    }
                    if (ChangeHash(destination,change) != change.afterHash) throw new IOException("설치 결과가 검증값과 다릅니다.");
                    applyWork.Report(++appliedCount, null, true);
                }
                cancellation.ThrowIfCancellationRequested();
                if(!Data.SameState(Current(),old))
                    throw new IOException("교체 확정 전 설치 상태가 변경되었습니다.");
                foreach(var change in changes)
                    RequireTerminalChange(game,change,true);
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                RequireShapePlan(journal,shapeEvidence);
                trackedState=PublishInstalledState(old,next,stateEntry,journal,true);
                // The outer CCM handoff decides BOTH commits. Leave the
                // dedicated rollback payload and the uncommitted journal
                // intact until its outer durable decision has been written.
                if(String.Equals(deferredHandoffRoot,root,StringComparison.OrdinalIgnoreCase))return;
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                journal.committed = true; journal.committedUtc = DateTime.UtcNow.ToString("o");
                var written=StartupRecords.ReplaceBound(journalPath,new MoveJournalWriter.JournalProof{sha=journalSha,identity=journalIdentity},
                    journal,Data.Under(transaction,"journal-previous-"+Guid.NewGuid().ToString("N")+".json"));
                journalSha=written.published.sha;journalIdentity=written.published.identity;
                // Once the transaction is durably committed, its before/after
                // staging files are no longer needed for recovery: Recover()
                // acts only on an uncommitted transaction, while any genuine
                // pre-existing user files remain protected under originals/.
                // Keep the new completed journal and its SHA history, but do
                // not accumulate multiple multi-GiB copies on every reinstall.
                // Never touch older completed checkpoints.
                string completed = Path.Combine(root, "completed-" + Guid.NewGuid().ToString("N"));
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                Storage.MoveExactInstallFolder(transaction,completed,transactionIdentity);
                foreach(var change in changes.Where(ShapeChange))
                    RetireRecordedNode(Data.Under(completed,"shape-displaced/"+change.path),change.beforeHash,
                        change.beforeProof,true,change.identityBound);
                foreach (string part in new[] { "before", "after" })
                {
                    // The transaction now also serves as the user's explicit
                    // recovery backup. Never discard changed live bytes.
                    if (part == "before" && changes.Any(c => damaged.Contains(c.path) && c.beforeHash != null)) continue;
                    RetireCommittedPayload(completed,part,changes);
                }
            }
            catch
            {
                // Never adopt a journal changed during this invocation as
                // fresh authorization to roll back files.
                if(Data.CheckedAttributes(transaction).HasValue)
                {
                    RequireInstallRecord(journalPath,journalSha,journalIdentity);
                    Library.RequireOptionalStateProof(statePath,trackedState);
                    RecoverPreservingFiles();
                }
                throw;
            }
            }
            finally
            {
                if(preparationScope!=null)
                    try{Library.CleanupOwnedPreparation(preparationScope);}
                    finally{preparationScope.Dispose();}
                // A separately created original backup is evidence; retain
                // it on failed preparation rather than infer deletion authority.
                if(originalScope!=null)originalScope.Dispose();
            }
        }
        void RecoveryBoundary(string phase,string path)
        {
        }
        static string VerifyRecoveryCurrent(string target,DedicatedChange change)
        {
            string current=CurrentHash(target);
            if(current!=change.beforeHash&&current!=change.afterHash)
                throw new IOException("복구 대상이 외부에서 변경됐습니다. 원본을 보존한 뒤 확인해 주세요: "+change.path);
            return current;
        }
        static DedicatedNodeProof NodeProof(Storage.InstallShapeProof proof)
        {
            return proof==null?null:new DedicatedNodeProof{directories=proof.directories,files=proof.files};
        }
        static Storage.InstallShapeProof BoundShape(string path,string hash,DedicatedNodeProof proof)
        {
            if(hash==null)return null;
            if(proof==null||proof.directories==null||proof.files==null)
                throw new IOException("전용 캠페인의 물리 파일 검증 기록이 없습니다.");
            return new Storage.InstallShapeProof{root=Path.GetFullPath(path),hash=hash,
                directories=new Dictionary<string,string>(proof.directories,StringComparer.OrdinalIgnoreCase),
                files=new Dictionary<string,Storage.RelocationFile>(proof.files,StringComparer.OrdinalIgnoreCase)};
        }
        static bool SameFileIndex(string a,string b)
        {
            if(a==null||b==null)return false;
            var x=a.Split(':');var y=b.Split(':');
            return x.Length==5&&y.Length==5&&x.Take(3).SequenceEqual(y.Take(3));
        }
        static Storage.InstallShapeProof RequireNodeProof(string path,string hash,DedicatedNodeProof expected,bool moved)
        {
            if(hash==null){Library.RequireShapeHash(path,null);return null;}
            var recorded=BoundShape(path,hash,expected);
            var actual=Storage.CaptureInstallShapeProof(path,hash);
            if(moved&&recorded.directories.Count==0&&recorded.files.Count==1&&recorded.files.ContainsKey("")&&
                actual.directories.Count==0&&actual.files.Count==1&&actual.files.ContainsKey(""))
            {
                var a=actual.files[""];var b=recorded.files[""];
                if(a.sha!=b.sha||a.bytes!=b.bytes||!SameFileIndex(a.identity,b.identity))
                    throw new IOException("이동된 전용 캠페인 파일이 외부에서 교체되었습니다: "+path);
            }
            else Storage.RequireSameShapeProof(recorded,actual);
            return actual;
        }
        static MoveJournalWriter.JournalProof RequireFileProof(string path,string hash)
        {
            var attributes=Data.CheckedAttributes(path);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                throw new IOException("전용 캠페인 파일 위치에 다른 폴더가 있습니다: "+path);
            var proof=Library.OptionalStateProof(path);
            if((proof==null?null:proof.sha)!=hash)throw new IOException("전용 캠페인 파일의 확인값이 다릅니다: "+path);
            return proof;
        }
        static void RequireBoundFile(MoveJournalWriter.JournalProof current,DedicatedNodeProof expected,string hash)
        {
            if(hash==null)
            {
                if(current!=null)throw new IOException("비어 있어야 할 전용 캠페인 파일이 있습니다.");
                return;
            }
            if(expected==null||expected.files==null||expected.directories==null||expected.directories.Count!=0||
                expected.files.Count!=1||!expected.files.ContainsKey("")||current==null||current.sha!=hash||
                expected.files[""].sha!=hash||current.identity!=expected.files[""].identity)
                throw new IOException("전용 캠페인 파일의 물리 식별 정보가 변경되었습니다.");
        }
        string MutationProofFolder(DedicatedChange change,string phase)
        {return Data.Under(transaction,"physical-"+phase+"/"+change.path);}
        void RecordMutationProof(DedicatedChange change,string phase,MoveJournalWriter.JournalProof proof)
        {
            string folder=MutationProofFolder(change,phase);
            CcmSaveArchive.NoLinks(folder);Directory.CreateDirectory(Data.IoPath(folder));
            string file=Data.Under(folder,Guid.NewGuid().ToString("N")+".json");
            StartupRecords.Replace(file,null,new DedicatedFileMutationProof{path=change.path,sha256=proof.sha,identity=proof.identity},null);
        }
        bool MatchesMutationProof(DedicatedChange change,string phase,MoveJournalWriter.JournalProof proof)
        {
            if(proof==null)return false;
            string folder=MutationProofFolder(change,phase);
            CcmSaveArchive.NoLinks(folder);
            if(!Data.CheckedAttributes(folder).HasValue)return false;
            bool match=false;
            foreach(string entry in Data.Entries(folder))
            {
                Guid id;
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(entry),"N",out id)||
                    !String.Equals(Path.GetExtension(entry),".json",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("전용 캠페인 파일 게시 증거의 구조가 변경되었습니다.");
                string sha;
                var row=ReadPinnedInstallRecord<DedicatedFileMutationProof>(entry,out sha);
                if(row.path!=change.path||row.sha256!=(phase.EndsWith("apply",StringComparison.Ordinal)?change.afterHash:change.beforeHash)||
                    String.IsNullOrEmpty(row.identity))
                    throw new IOException("전용 캠페인 파일 게시 증거가 올바르지 않습니다.");
                if(row.sha256==proof.sha&&SameFileIndex(row.identity,proof.identity))match=true;
            }
            return match;
        }
        MoveJournalWriter.JournalProof RequireKnownOrdinaryFile(string target,DedicatedChange change)
        {
            var attributes=Data.CheckedAttributes(target);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                throw new IOException("전용 캠페인 파일 위치에 다른 폴더가 있습니다: "+target);
            var current=Library.OptionalStateProof(target);
            string hash=current==null?null:current.sha;
            if(hash!=change.beforeHash&&hash!=change.afterHash)
                throw new IOException("복구 대상이 외부에서 변경됐습니다: "+change.path);
            if(!change.identityBound||current==null)return current;
            if(hash==change.beforeHash)
            {
                if(change.beforeProof!=null&&change.beforeProof.files!=null&&change.beforeProof.files.ContainsKey("")&&
                    current.identity==change.beforeProof.files[""].identity)return current;
                if(MatchesMutationProof(change,"rollback",current))return current;
            }
            if(hash==change.afterHash&&MatchesMutationProof(change,"apply",current))return current;
            throw new IOException("동일한 SHA의 외부 교체 파일을 복구하거나 삭제하지 않습니다: "+change.path);
        }
        void RequireTerminalChange(string game,DedicatedChange change,bool applied)
        {
            string path=Target(game,change.path);
            string expected=applied?change.afterHash:change.beforeHash;
            if(ShapeChange(change))
            {
                if(change.identityBound)RequireNodeProof(path,expected,applied?change.preparedProof:change.beforeProof,true);
                else Library.RequireShapeHash(path,expected);
            }
            else
            {
                var proof=RequireKnownOrdinaryFile(path,change);
                if((proof==null?null:proof.sha)!=expected)
                    throw new IOException("전용 캠페인 완료 파일이 변경되었습니다: "+change.path);
            }
        }
        string ShapeScratch(string area,DedicatedChange change)
        {return Data.Under(transaction,area+"/"+change.path);}
        void ApplyShapeChange(string target,DedicatedChange change)
        {
            Library.RequireShapeHash(target,change.beforeHash);
            string before=ShapeScratch("before",change),after=ShapeScratch("after",change),
                displaced=ShapeScratch("shape-displaced",change);
            Library.RequireShapeHash(before,change.beforeHash);
            Library.RequireShapeHash(after,change.afterHash);
            Library.RequireShapeHash(displaced,null);
            if(change.identityBound)RequireNodeProof(before,change.beforeHash,change.backupProof,false);
            if(change.beforeHash!=null)
            {
                if(change.identityBound)
                    Storage.MoveRecordedInstallShape(target,displaced,change.beforeHash,
                        RequireNodeProof(target,change.beforeHash,change.beforeProof,false));
                else Library.MoveShapeNode(target,displaced,change.beforeHash);
            }
            if(change.afterHash!=null)
            {
                if(change.identityBound)
                    Storage.MoveRecordedInstallShape(after,target,change.afterHash,
                        RequireNodeProof(after,change.afterHash,change.preparedProof,false));
                else Library.MoveShapeNode(after,target,change.afterHash);
            }
            Library.RequireShapeHash(target,change.afterHash);
        }
        void RequireShapeRollback(string target,DedicatedChange change)
        {
            if(change.beforeHash==change.afterHash)throw new InvalidDataException("No-op shape change.");
            string prior=ShapeScratch("before",change),staged=ShapeScratch("after",change),
                displaced=ShapeScratch("shape-displaced",change),returned=ShapeScratch("shape-rollback-displaced",change);
            Library.RequireShapeHash(prior,change.beforeHash);
            string live=Library.ShapeHash(target),old=Library.ShapeHash(displaced),
                next=Library.ShapeHash(staged),removed=Library.ShapeHash(returned);
            if(old!=null&&old!=change.beforeHash||next!=null&&next!=change.afterHash||
                removed!=null&&removed!=change.afterHash||live!=null&&live!=change.beforeHash&&live!=change.afterHash)
                throw new IOException("컨테이너 복구 대상 또는 보관 자료가 외부에서 변경되었습니다.");
            if(change.identityBound)
            {
                RequireNodeProof(prior,change.beforeHash,change.backupProof,false);
                if(live!=null)RequireNodeProof(target,live,live==change.beforeHash?change.beforeProof:change.preparedProof,true);
                if(old!=null)RequireNodeProof(displaced,old,change.beforeProof,true);
                if(next!=null)RequireNodeProof(staged,next,change.preparedProof,false);
                if(removed!=null)RequireNodeProof(returned,removed,change.preparedProof,true);
            }
            if(live==change.beforeHash&&old==null&&
                (change.afterHash==null||next==change.afterHash&&removed==null||removed==change.afterHash&&next==null))return;
            if(change.beforeHash!=null&&old!=change.beforeHash)
                throw new IOException("이동된 이전 컨테이너를 확인하지 못했습니다.");
            if(live==change.afterHash&&next==null&&removed==null)return;
            if(live==null&&(next==change.afterHash&&removed==null||
                removed==change.afterHash&&next==null))return;
            throw new IOException("컨테이너 교체 중간 상태의 정확한 복구 증거가 없습니다.");
        }
        void RollbackShapeChange(string target,DedicatedChange change)
        {
            RequireShapeRollback(target,change);
            string live=Library.ShapeHash(target);
            if(live==change.beforeHash)return;
            if(live!=null)
            {
                if(change.identityBound)
                    Storage.MoveRecordedInstallShape(target,ShapeScratch("shape-rollback-displaced",change),change.afterHash,
                        RequireNodeProof(target,change.afterHash,change.preparedProof,true));
                else Library.MoveShapeNode(target,ShapeScratch("shape-rollback-displaced",change),change.afterHash);
                RecoveryBoundary("shape-rollback-vacated",change.path);
            }
            if(change.beforeHash!=null)
            {
                string displaced=ShapeScratch("shape-displaced",change);
                if(change.identityBound)
                    Storage.MoveRecordedInstallShape(displaced,target,change.beforeHash,
                        RequireNodeProof(displaced,change.beforeHash,change.beforeProof,true));
                else Library.MoveShapeNode(displaced,target,change.beforeHash);
            }
            Library.RequireShapeHash(target,change.beforeHash);
        }
        void RequireShapeRollbackAccess(string game,DedicatedChange change)
        {
            string target=Target(game,change.path),live=Library.ShapeHash(target);
            if(live==change.beforeHash)return;
            RequireShapeAccess(game,change.path);
            if(live!=null)
                Storage.RequireTargetMutationAccess(ShapeScratch("shape-rollback-displaced",change),
                    !DirectoryHash(live),DirectoryHash(live),false);
            if(change.beforeHash!=null)
            {
                string displaced=ShapeScratch("shape-displaced",change);
                Library.CheckLocks(displaced);
                Storage.RequireTargetMutationAccess(displaced,false,false,true);
            }
        }
        public void Recover()
        {
            try {
                using(CcmTransitionGate.Enter(Path.GetDirectoryName(root),null,true))
                {
                    var library=CreateTransitionLibrary();
                    if(library.HasPendingDedicatedCcmHandoff)library.RecoverDedicatedCcmHandoff(this);
                    else RecoverPreservingFiles();
                }
            }
            catch(Exception error)
            {
                if(!(error is IOException || error is ArgumentException || error is InvalidOperationException))throw;
                throw new IOException("전용 캠페인 전환 복구를 완료하지 못했습니다. 원본 파일과 복구 자료는 보존했습니다.\n"+
                    error.Message+"\n\n복구 자료 위치: "+transaction+
                    "\n게임과 격납고를 종료한 뒤 이 폴더 전체를 별도 위치에 복사해 보존하세요."+
                    "\njournal.json의 소유 기록과 before 폴더의 SHA-256 확인 전에는 파일 이동·삭제 또는 강제 재설치를 하지 마세요."+
                    "\n잠금·접근 오류라면 해당 프로그램을 종료하거나 경로 접근 권한을 확인한 뒤 전환 복구를 다시 실행하세요."+
                    "\n저널 손상·누락 또는 백업 불일치는 보존한 복구 자료와 오류 내용을 기준으로 수동 소유권 복구가 필요합니다.",error);
            }
        }
        void RecoverPreservingFiles()
        {
            if (!Directory.Exists(transaction)) return;
            if (Data.RecoverEmptyTransaction(transaction)) return;
            string journalPath=Data.Under(transaction,"journal.json");
            MoveJournalWriter.JournalProof journalProof;
            var journal=ReadPinnedInstallRecordProof<DedicatedJournal>(journalPath,out journalProof);
            string journalSha=journalProof.sha,journalIdentity=journalProof.identity;
            string transactionIdentity=Storage.InstallFolderIdentity(transaction);
            var stateEntry=Library.OptionalStateProof(statePath);
            if(journal==null||String.IsNullOrWhiteSpace(journal.gameRoot)||journal.before==null||journal.changes==null)
                throw new InvalidDataException("전용 캠페인 복구 기록이 올바르지 않습니다.");
            ExternalCampaigns.RequireGameClosed(journal.gameRoot);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var change in journal.changes)
            {
                if(change==null||!ValidChangeHash(change.beforeHash,change.path)||
                    !ValidChangeHash(change.afterHash,change.path)||
                    !paths.Add(Target(journal.gameRoot,change.path)))
                    throw new InvalidDataException("전용 캠페인 복구 파일 기록이 올바르지 않습니다.");
            }
            RequireDisjointShapeChanges(journal.changes);
            RequireShapePlan(journal);
            if(journal.committed)
            {
                // A committed journal is not permission to discard evidence
                // of an independently changed state or installation file.
                if(journal.after==null||
                    !Data.SameState(Current(),journal.after))
                    throw new IOException("완료된 설치 기록과 현재 설치 상태가 다릅니다. 복구 자료를 보존합니다.");
                RequireKnownRecoveryState(journal);
                foreach(var change in journal.changes)
                    RequireTerminalChange(journal.gameRoot,change,true);
            }
            if (!journal.committed)
            {
                RequireKnownRecoveryState(journal);
                // Check everything before restoring anything; unknown edits remain protected.
                var currentProofs=new Dictionary<string,MoveJournalWriter.JournalProof>(StringComparer.OrdinalIgnoreCase);
                var backupProofs=new Dictionary<string,MoveJournalWriter.JournalProof>(StringComparer.OrdinalIgnoreCase);
                int preflightIndex=0;
                foreach (var change in journal.changes)
                {
                    TransitionIoProgress.Mark("전용 캠페인 복구 원본 검증 중",preflightIndex++,journal.changes.Count,change.path);
                    if(ShapeChange(change)){RequireShapeRollback(Target(journal.gameRoot,change.path),change);continue;}
                    currentProofs.Add(change.path,RequireKnownOrdinaryFile(Target(journal.gameRoot,change.path),change));
                    if(change.beforeHash!=null)
                    {
                        var backup=RequireFileProof(Data.Under(transaction,"before/"+change.path),change.beforeHash);
                        if(change.identityBound)RequireBoundFile(backup,change.backupProof,change.beforeHash);
                        backupProofs.Add(change.path,backup);
                    }
                }
                // Validate the ledger publication and every changed target
                // before starting the first inverse operation, including
                // ordinary maps alongside whole-container changes.
                Storage.RequirePublicationAccess(statePath);
                foreach(var change in journal.changes)
                {
                    if(ShapeChange(change)){RequireShapeRollbackAccess(journal.gameRoot,change);continue;}
                    string target=Target(journal.gameRoot,change.path);
                    var currentProof=currentProofs[change.path];
                    string current=currentProof==null?null:currentProof.sha;
                    if(current!=change.beforeHash)
                        Storage.RequireTargetMutationAccess(target,change.beforeHash!=null,false,current!=null);
                }
                RecoveryBoundary("after-preflight",null);
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                Library.RequireOptionalStateProof(statePath,stateEntry);
                RequireKnownRecoveryState(journal);
                int restoreIndex=0;
                foreach (var change in journal.changes)
                {
                    TransitionIoProgress.Mark("전용 캠페인 파일 복구 중",restoreIndex++,journal.changes.Count,change.path);
                    RequireInstallRecord(journalPath,journalSha,journalIdentity);
                    Library.RequireOptionalStateProof(statePath,stateEntry);
                    string target = Target(journal.gameRoot, change.path);
                    if(ShapeChange(change))
                    {
                        RollbackShapeChange(target,change);
                        RecoveryBoundary("after-restore",change.path);
                        continue;
                    }
                    var currentProof=currentProofs[change.path];
                    Library.RequireOptionalStateProof(target,currentProof);
                    string current=currentProof==null?null:currentProof.sha;
                    if(current!=change.beforeHash)
                    {
                        if(change.beforeHash==null)
                        {
                            RecoveryBoundary("before-delete",change.path);
                            RequireInstallRecord(journalPath,journalSha,journalIdentity);
                            Library.RequireOptionalStateProof(target,currentProof);
                            if(currentProof!=null)Storage.DeleteExactInstallFile(target,currentProof.sha,currentProof.identity);
                        }
                        else PublishBoundTransactionFile(Data.Under(transaction,"before/"+change.path),target,change.beforeHash,current,true,()=>{
                            RecoveryBoundary("before-replace",change.path);
                            RequireInstallRecord(journalPath,journalSha,journalIdentity);
                            Library.RequireOptionalStateProof(target,currentProof);
                        },currentProof,backupProofs[change.path],change.identityBound?
                            (Action<MoveJournalWriter.JournalProof>)(proof=>RecordMutationProof(change,"rollback",proof)):null);
                    }
                    if(CurrentHash(target)!=change.beforeHash)
                        throw new IOException("전용 캠페인 복구 결과가 원본과 다릅니다: "+change.path);
                    RecoveryBoundary("after-restore",change.path);
                }
                RecoveryBoundary("before-state",null);
                RequireInstallRecord(journalPath,journalSha,journalIdentity);
                RequireKnownRecoveryState(journal);
                foreach(var change in journal.changes)
                    RequireTerminalChange(journal.gameRoot,change,false);
                var currentState=Current();
                if(journal.after!=null&&!Data.SameState(currentState,journal.before)&&!Data.SameState(currentState,journal.after))
                    throw new IOException("복구 중 설치 목록이 변경되었습니다.");
                PublishInstalledState(currentState,journal.before,stateEntry,journal,false);
            }
            RequireInstallRecord(journalPath,journalSha,journalIdentity);
            Storage.MoveExactInstallFolder(transaction,Path.Combine(root,"recovered-"+Guid.NewGuid().ToString("N")),transactionIdentity);
        }
        internal void RollbackCrossInstall(string before,string game,Dictionary<string,string> releasedShapes=null)
        {
            if(Data.CheckedAttributes(transaction).HasValue)
            {
                var journal=Data.Read<DedicatedJournal>(Data.Under(transaction,"journal.json"));
                if(journal==null||journal.committed||!Data.SameJson(Data.Json.Serialize(journal.before),before)||
                    !String.Equals(journal.gameRoot,game,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("교차 전환의 전용 설치 복구 기록이 일치하지 않습니다.");
                RequireCrossShapeRelease(journal,releasedShapes);
                RecoverPreservingFiles();
            }
            if(!Data.SameJson(Data.Json.Serialize(Current()),before))
                throw new IOException("교차 전환의 이전 전용 설치 상태가 일치하지 않습니다.");
        }
        static string CrossJournalFingerprint(DedicatedJournal journal)
        {
            // Older outer CCM transactions already contain the fingerprint
            // of the three-field DedicatedChange representation.
            object plan=journal.changes.All(x=>!x.identityBound)?
                (object)new {gameRoot=journal.gameRoot,before=journal.before,after=journal.after,
                    committedUtc=(string)null,changes=journal.changes.Select(x=>new {path=x.path,beforeHash=x.beforeHash,afterHash=x.afterHash}).ToList(),
                    committed=false}:new {gameRoot=journal.gameRoot,before=journal.before,after=journal.after,
                    committedUtc=(string)null,changes=journal.changes,committed=false};
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    Data.Json.Serialize(plan)))).Replace("-","").ToLowerInvariant();
        }
        internal string PreparedCrossInstall(string before,out string after,string game=null,
            Dictionary<string,string> releasedShapes=null)
        {
            List<DedicatedChange> ignored;
            return PreparedCrossInstall(before,out after,out ignored,game,releasedShapes);
        }
        internal string PreparedCrossInstall(string before,out string after,out List<DedicatedChange> changes,
            string game=null,Dictionary<string,string> releasedShapes=null)
        {
            var journal=Data.Read<DedicatedJournal>(Data.Under(transaction,"journal.json"));
            if(journal==null||journal.committed||journal.after==null||journal.changes==null||
                !Data.SameJson(Data.Json.Serialize(journal.before),before)||
                game!=null&&!String.Equals(journal.gameRoot,game,StringComparison.OrdinalIgnoreCase))
                throw new IOException("확정할 교차 전환의 전용 설치 저널이 없습니다.");
            RequireShapePlan(journal);
            RequireCrossShapeRelease(journal,releasedShapes);
            after=Data.Json.Serialize(journal.after);
            if(!Data.SameJson(Data.Json.Serialize(Current()),after))
                throw new IOException("전용 캠페인 설치 기록이 확정 대상과 다릅니다.");
            foreach(var change in journal.changes)
                RequireTerminalChange(journal.gameRoot,change,true);
            changes=journal.changes;
            return CrossJournalFingerprint(journal);
        }
        void RequireCrossShapeRelease(DedicatedJournal journal,Dictionary<string,string> released)
        {
            if(released==null||released.Count==0)return;
            RequireShapePlan(journal,released.Keys);
            var before=Owned(journal.before);var after=Owned(journal.after);
            foreach(var shape in released)
            {
                if(OwnerShapeHash(before,shape.Key)!=null||OwnerShapeHash(after,shape.Key)==null)
                    throw new IOException("교차 전환 컨테이너의 설치 소유권이 일치하지 않습니다.");
                var original=journal.after.originals.SingleOrDefault(f=>
                    String.Equals(f.path,shape.Key,StringComparison.OrdinalIgnoreCase));
                if(original==null||original.sha256!=shape.Value)
                    throw new IOException("전용 캠페인 원본 SHA가 CCM 해제 증거와 일치하지 않습니다.");
            }
        }
        internal void VerifyCrossCommittedInstall(string before,string after,string fingerprint,string game,List<DedicatedChange> changes)
        {
            var next=Data.Json.Deserialize<DedicatedState>(after);
            var prior=Data.Json.Deserialize<DedicatedState>(before);
            if(next==null||prior==null||changes==null||
                !String.Equals(next.gameRoot,game,StringComparison.OrdinalIgnoreCase)||
                CrossJournalFingerprint(new DedicatedJournal {gameRoot=game,before=prior,after=next,changes=changes})!=fingerprint||
                !Data.SameJson(Data.Json.Serialize(Current()),after))
                throw new IOException("교차 전환의 전용 캠페인 확정 증거가 일치하지 않습니다.");
            RequireDisjointShapeChanges(changes);
            RequireShapeJournalOwnership(new DedicatedJournal {gameRoot=game,before=prior,after=next,changes=changes});
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var change in changes)
            {
                if(change==null||!paths.Add(Target(game,change.path))||
                    !ValidChangeHash(change.beforeHash,change.path)||
                    !ValidChangeHash(change.afterHash,change.path)||
                    ChangeHash(Target(game,change.path),change)!=change.afterHash)
                    throw new IOException("교차 전환 확정 파일이 외부에서 변경됐습니다.");
            }
            foreach(var file in Owned(next))
                if(CurrentHash(Target(game,file.Key))!=file.Value)
                    throw new IOException("교차 전환 설치 소유 파일이 외부에서 변경됐습니다: "+file.Key);
        }
        internal void FinishCrossInstall(string before,string after,string fingerprint,string game,List<DedicatedChange> changes=null)
        {
            if(changes!=null)VerifyCrossCommittedInstall(before,after,fingerprint,game,changes);
            if(!Data.SameJson(Data.Json.Serialize(Current()),after))
                throw new IOException("교차 전환에서 확정한 전용 캠페인 설치 기록이 외부에서 변경됐습니다.");
            if(!Data.CheckedAttributes(transaction).HasValue)
            {
                foreach(var file in Owned(Current()))
                    if(CurrentHash(Target(game,file.Key))!=file.Value)
                        throw new IOException("교차 전환 확정 파일이 외부에서 변경됐습니다: "+file.Key);
                return;
            }
            string path=Data.Under(transaction,"journal.json");
            MoveJournalWriter.JournalProof journalProof;
            var journal=ReadPinnedInstallRecordProof<DedicatedJournal>(path,out journalProof);
            string transactionIdentity=Storage.InstallFolderIdentity(transaction);
            if(journal==null||journal.changes==null||!Data.SameJson(Data.Json.Serialize(journal.before),before)||
                !Data.SameJson(Data.Json.Serialize(journal.after),after)||
                !String.Equals(journal.gameRoot,game,StringComparison.OrdinalIgnoreCase)||
                CrossJournalFingerprint(journal)!=fingerprint)
                throw new IOException("교차 전환의 전용 설치 확정 기록이 일치하지 않습니다.");
            RequireShapePlan(journal);
            RequireKnownRecoveryState(journal);
            foreach(var change in journal.changes)
                RequireTerminalChange(game,change,true);
            journal.committed=true;
            journal.committedUtc=DateTime.UtcNow.ToString("o");
            var written=StartupRecords.ReplaceBound(path,journalProof,journal,
                Data.Under(transaction,"journal-previous-"+Guid.NewGuid().ToString("N")+".json"));
            string completed=Path.Combine(root,"completed-"+Guid.NewGuid().ToString("N"));
            RequireInstallRecord(path,written.published.sha,written.published.identity);
            Storage.MoveExactInstallFolder(transaction,completed,transactionIdentity);
            foreach(var change in journal.changes.Where(ShapeChange))
                RetireRecordedNode(Data.Under(completed,"shape-displaced/"+change.path),change.beforeHash,
                    change.beforeProof,true,change.identityBound);
            foreach(string part in new[]{"before","after"})
            {
                if(part=="before"&&File.Exists(Path.Combine(completed,"repair-8808.json")))continue;
                RetireCommittedPayload(completed,part,journal.changes);
            }
        }
        internal Dictionary<string,string> CrossInstalledFiles(){return Owned(Current());}
        static void RequireDisjointShapeChanges(List<DedicatedChange> changes)
        {
            foreach(var shape in changes.Where(ShapeChange))
                if(changes.Any(c=>c!=shape&&InShape(c.path,shape.path)))
                    throw new InvalidDataException("컨테이너와 내부 개별 파일의 중복 복구 기록.");
        }
        void RequireKnownRecoveryState(DedicatedJournal journal)
        {
            // Legacy journals without an after state retain their original
            // recovery behavior. For complete journals, never overwrite a
            // third, independently modified installation state.
            if(journal.after==null)return;
            // Legacy standalone state and nested journal objects can enumerate
            // identical properties in a different order after deserialization.
            // Match every value and array position, not serializer member order;
            // existing file SHA and journal fingerprint checks remain exact.
            var current=Current();
            if(!Data.SameState(current,journal.before)&&!Data.SameState(current,journal.after))
                throw new IOException("복구 중 설치 목록이 외부에서 변경되었습니다. 복구 기록을 보존합니다.");
            if(journal.ledgerIdentityBound)
            {
                var actual=Library.OptionalStateProof(statePath);
                if(actual==null&&journal.ledgerBeforeSha==null&&journal.ledgerBeforeIdentity==null)return;
                if(actual!=null&&actual.sha==journal.ledgerBeforeSha&&actual.identity==journal.ledgerBeforeIdentity)return;
                var ledger=LedgerChange(journal);
                if(MatchesMutationProof(ledger,"ledger-apply",actual)||MatchesMutationProof(ledger,"ledger-rollback",actual))return;
                throw new IOException("설치 목록의 물리 식별 정보가 변경되었습니다. 복구 자료를 보존합니다.");
            }
        }
        static DedicatedChange LedgerChange(DedicatedJournal journal)
        {
            return new DedicatedChange{path="installed.json",beforeHash=InstallRecordSha(journal.before),
                afterHash=InstallRecordSha(journal.after)};
        }
        static string InstallRecordSha(object value)
        {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Data.Json.Serialize(value)))).Replace("-","").ToLowerInvariant();
        }
        static T ReadPinnedInstallRecord<T>(string path,out string sha)
        {
            MoveJournalWriter.JournalProof proof;
            T result=ReadPinnedInstallRecordProof<T>(path,out proof);
            sha=proof.sha;return result;
        }
        static T ReadPinnedInstallRecordProof<T>(string path,out MoveJournalWriter.JournalProof proof)
        {
            CcmSaveArchive.NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var file=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                proof=new MoveJournalWriter.JournalProof{identity=BulkCleanup.FileIdentity(file),sha=Data.HashOpen(file,CancellationToken.None)};
                file.Position=0;
                using(var reader=new StreamReader(file,System.Text.Encoding.UTF8,true))
                {
                    var result=Data.Json.Deserialize<T>(reader.ReadToEnd());
                    if(Object.ReferenceEquals(result,null))throw new InvalidDataException("설치 기록이 비어 있습니다.");
                    parents.Verify();return result;
                }
            }
        }
        static void RequireInstallRecord(string path,string expected,string identity=null)
        {
            CcmSaveArchive.NoLinks(path);
            var actual=Library.OptionalStateProof(path);
            if(actual==null||actual.sha!=expected||identity!=null&&actual.identity!=identity)
                throw new IOException("설치 중 복구 기록이 변경되었습니다. 자료를 보존합니다: "+path);
        }
        MoveJournalWriter.JournalProof PublishInstalledState(DedicatedState before,DedicatedState next,
            MoveJournalWriter.JournalProof expected,DedicatedJournal journal,bool apply)
        {
            CcmSaveArchive.NoLinks(statePath);
            Library.RequireOptionalStateProof(statePath,expected);
            MoveJournalWriter.JournalProof actual=null;
            var current=Data.CheckedAttributes(statePath).HasValue?
                ReadPinnedInstallRecordProof<DedicatedState>(statePath,out actual):new DedicatedState();
            if(!Data.SameState(current,before))
                throw new IOException("설치 목록이 확정 전 변경되었습니다.");
            Library.RequireOptionalStateProof(statePath,expected);
            return StartupRecords.ReplaceBound(statePath,expected,next,
                Data.Under(transaction,"state-previous-"+Guid.NewGuid().ToString("N")+".json"),
                journal.ledgerIdentityBound?(Action<MoveJournalWriter.JournalProof>)(proof=>
                    RecordMutationProof(LedgerChange(journal),apply?"ledger-apply":"ledger-rollback",proof)):null).published;
        }
        static void RetireRecordedNode(string path,string expected,DedicatedNodeProof proof,bool moved,bool bound)
        {
            if(!bound||expected==null||!Data.CheckedAttributes(path).HasValue)return;
            try
            {
                var actual=RequireNodeProof(path,expected,proof,moved);
                Storage.RetireRecordedInstallShape(path,actual);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        static void RetireCommittedPayload(string completed,string part,IEnumerable<DedicatedChange> changes)
        {
            string payload=Data.Under(completed,part);
            foreach(var change in changes)
            {
                string expected=part=="before"?change.beforeHash:change.afterHash;
                if(expected==null)continue;
                string path=Data.Under(payload,change.path);
                RetireRecordedNode(path,expected,part=="before"?change.backupProof:change.preparedProof,false,change.identityBound);
            }
        }
        static void PublishTransactionFile(string source,string destination,string expected,string expectedOld,
            bool preserveSource,Action beforePublish=null)
        {PublishBoundTransactionFile(source,destination,expected,expectedOld,preserveSource,beforePublish,null,null,null);}
        static void PublishBoundTransactionFile(string source,string destination,string expected,string expectedOld,
            bool preserveSource,Action beforePublish,MoveJournalWriter.JournalProof oldProof,
            MoveJournalWriter.JournalProof sourceProof,Action<MoveJournalWriter.JournalProof> recordCandidate)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            if(oldProof==null&&expectedOld!=null)oldProof=RequireFileProof(destination,expectedOld);
            if(sourceProof==null)sourceProof=RequireFileProof(source,expected);
            Library.RequireOptionalStateProof(destination,oldProof);
            Library.RequireOptionalStateProof(source,sourceProof);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            bool sameVolume;
            try{sameVolume=Storage.SameVolume(source,destination);}
            catch(System.ComponentModel.Win32Exception){sameVolume=false;}
            string candidate=source,candidateId=null;
            bool copied=preserveSource||!sameVolume;
            if(copied)
            {
                candidate=Data.Under(Path.GetDirectoryName(destination),".hangar-install-"+Guid.NewGuid().ToString("N")+".partial");
                using(var parents=new VerifiedRecycle.ParentPins(candidate))
                using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var output=BulkCleanup.CreateDownloadStaging(candidate))
                {
                    bool verified=false;
                    try
                    {
                        if(BulkCleanup.FileIdentity(input)!=sourceProof.identity)
                            throw new IOException("전용 캠페인 준비 원본이 변경되었습니다.");
                        input.CopyTo(output,1024*1024);output.Flush(true);output.Position=0;
                        if(Data.HashOpen(output,CancellationToken.None)!=expected)
                            throw new IOException("교체 준비 파일의 검증값이 다릅니다.");
                        candidateId=BulkCleanup.FileIdentity(output);parents.Verify();verified=true;
                    }
                    finally
                    {
                        if(!verified)try{BulkCleanup.DiscardDownloadStaging(output);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
            }
            string displaced=expectedOld==null?null:Data.Under(Path.GetDirectoryName(candidate),
                ".hangar-displaced-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                if(beforePublish!=null)beforePublish();
                var candidateProof=copied?new MoveJournalWriter.JournalProof{sha=expected,identity=candidateId}:sourceProof;
                Library.RequireOptionalStateProof(source,sourceProof);
                if(recordCandidate!=null)recordCandidate(candidateProof);
                var publication=StartupRecords.PublishPreparedWithProof(destination,expectedOld,candidate,expected,displaced,oldProof,candidateProof);
                // The exact prior bytes already exist in the durable BEFORE
                // tree. Only the duplicate displaced file can be retired.
                if(displaced!=null)
                    try{Storage.DeleteExactInstallFile(displaced,expectedOld,publication.displaced.identity);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
            }
            finally
            {
                if(copied&&Data.CheckedAttributes(candidate).HasValue)
                    try{Storage.DeleteExactInstallFile(candidate,expected,candidateId);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        // The transaction's verified AFTER file is expendable once placed.
        // Recovery reads BEFORE files only. On the same volume publish it
        // atomically without a second full copy. Keep cross-volume and
        // rollback sources on the original copy-and-verify path.
        internal static void PublishPreparedVerified(string source,string destination,string expected)
        {
            PublishTransactionFile(source,destination,expected,CurrentHash(destination),false);
        }
        public ProcessStartInfo LaunchInfo(Campaign item, string game, int episode = 0,
            Func<DedicatedConflict, bool> confirmConflict = null, Action<WorkProgress> progress = null,
            Action<Dictionary<string, string>> reapply = null)
        {
            item = InstalledVariant(item);
            var saved = Installed(item.id);
            if (saved == null) throw new InvalidOperationException("전용 캠페인을 먼저 설치해 주세요.");
            var state = Current();
            if (!String.Equals(state.gameRoot, Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("설치된 게임 경로와 다릅니다.");
            if (Directory.Exists(transaction)) throw new InvalidOperationException("미완료 전용 설치를 먼저 복구해 주세요.");
            Owned(state);
            // A rejected launch request must never restore the active CCM.
            int selected = episode == 0 ? 0 : episode - 1;
            if (selected < 0 || selected >= saved.release.launches.Count) throw new InvalidOperationException("실행할 항목이 없습니다.");
            Storage.RequireGameSwitcherAccess(game);
            return ProtectDedicated(saved.release.files.Select(f=>f.path),game,confirmConflict,progress,CancellationToken.None,
                saved.release.files.Select(f=>new KeyValuePair<string,string>(f.path,f.sha256)),restored=>{
            if (restored != null)
            {
                if (reapply == null) InstallRestored(item, game, progress, CancellationToken.None, null, restored);
                else reapply(restored);
                saved = Installed(item.id);
                if (saved == null) throw new IOException("전용 캠페인을 다시 설치하지 못해 실행을 중단했습니다.");
            }
            state = Current();
            if (saved.release.files.Any(f => VariantPath(f.path)) &&
                !String.Equals(state.activeVariantId, item.id, StringComparison.Ordinal))
            {
                ExternalCampaigns.RequireGameClosed(game);
                var switched = Data.Json.Deserialize<DedicatedState>(Data.Json.Serialize(state));
                switched.activeVariantId = item.id;
                Change(state, switched, game, null, CancellationToken.None,
                    saved.release.files.Select(f => f.path), confirmConflict, progress);
            }
            foreach (var file in saved.release.files)
                if (CurrentHash(Target(game, file.path)) != file.sha256) throw new DedicatedDamageException(file.path);
            var connected = new Campaign { kind = "external", launchMode = "map", launcherMap = Target(game, saved.release.launches[selected].path) };
            return ExternalCampaigns.LaunchInfo(connected, game);
            });
        }
        public static void ProtectCcm(string storage, Campaign item)
        {
            var owned = Owned(new DedicatedLibrary(storage).Current());
            string conflict = Overlap(item.files.Select(f => f.path), owned.Keys);
            if (conflict != null)
                throw new InvalidOperationException("설치된 전용 캠페인과 같은 파일을 사용하여 모드 적용을 중단했습니다: " + conflict);
        }
        internal Library CreateTransitionLibrary()
        {
            var library = new Library(Path.GetDirectoryName(root));
            if(TransitionDocuments!=null)library.CcmSaveDocuments=TransitionDocuments;
            if(IsolatedUiDocuments!=null)
            {
                if(!Path.IsPathRooted(IsolatedUiDocuments)||!Directory.Exists(IsolatedUiDocuments))
                    throw new IOException("Isolated dedicated transition requires its fixture Documents.");
                CcmSaveArchive.NoLinks(IsolatedUiDocuments);
                library.CcmSaveDocuments=IsolatedUiDocuments;
            }
            return library;
        }
        T ProtectDedicated<T>(IEnumerable<string> paths, string game, Func<DedicatedConflict, bool> confirmConflict,
            Action<WorkProgress> progress, CancellationToken cancellation,IEnumerable<KeyValuePair<string,string>> incoming,
            Func<Dictionary<string,string>,T> operation)
        {
            var library = CreateTransitionLibrary();
            using(CcmTransitionGate.Enter(library.Root,game))
            {
            var active = library.Current();
            if (active.active == null || !String.Equals(active.gameRoot, Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase)) return operation(null);
            string activeSha=Data.Hash(Data.Under(library.Root,"active.json"));
            var targets = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // The original/full and compatibility CCM registry lists maps in
            // Current().files, but its shared mods live in VanillaActive().
            // Treat every registered branch/dependency as an active owner.
            var vanilla = library.IsVanillaCcmActive ? library.VanillaActive() : null;
            string vanillaSha=vanilla==null?null:Data.Hash(Data.Under(library.Root,"vanilla-ccm-active.json"));
            if (vanilla != null && !String.Equals(vanilla.gameRoot,active.gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("CCM 적용 기록의 게임 경로가 일치하지 않아 전환하지 않습니다.");
            var activePaths = active.files.Select(f=>f.path).Concat(vanilla==null
                ? Enumerable.Empty<string>()
                : vanilla.dependencies.Concat(vanilla.maps).Select(f=>f.node.path)).ToArray();
            string conflict = Overlap(targets, activePaths);
            if (conflict == null) return operation(null);
            var campaign = library.Installed(active.active);
            string name = campaign == null ? active.active : campaign.name;
            if (confirmConflict == null)
                throw new InvalidOperationException("현재 사용 중인 '" + name + "' 모드와 같은 파일을 사용하여 작업을 중단했습니다.\n겹치는 파일: " +
                    conflict + "\n현재 모드를 유지하려면 이 작업을 취소하세요. 기존 모드는 자동으로 해제하지 않습니다.");
            cancellation.ThrowIfCancellationRequested();
            if (!confirmConflict(new DedicatedConflict(active.active, name, conflict))) throw new OperationCanceledException();
            cancellation.ThrowIfCancellationRequested();
            var current = library.Current();
            if (!Data.SameState(current,active) ||Data.Hash(Data.Under(library.Root,"active.json"))!=activeSha||
                library.IsVanillaCcmActive != (vanilla!=null) ||
                vanilla!=null && (!Data.SameState(library.VanillaActive(),vanilla)||
                    Data.Hash(Data.Under(library.Root,"vanilla-ccm-active.json"))!=vanillaSha))
                throw new InvalidOperationException("확인 중 현재 캠페인 모드가 바뀌었습니다. 아무 모드도 해제하지 않았습니다. 다시 확인해 주세요.");
            var incomingFiles=incoming.ToArray();
            var shapes=ShapeConflicts(activePaths,incomingFiles.Select(f=>f.Key));
            var originals=vanilla==null?active.originals:vanilla.preservedMods;
            foreach(var file in incomingFiles)
            {
                string shape=ShapeRoot(file.Key);
                if(shape==null||Overlap(new[]{shape},activePaths)==null)continue;
                bool folder=!String.Equals(file.Key,shape,StringComparison.OrdinalIgnoreCase);
                string live=Target(game,shape);
                var original=originals.SingleOrDefault(n=>String.Equals(n.path.Replace('\\','/'),shape,StringComparison.OrdinalIgnoreCase));
                if((Directory.Exists(live)&&!folder)||(File.Exists(live)&&folder)||
                    original!=null&&original.hash!=null&&original.directory!=folder)
                    shapes.Add(shape);
            }
            foreach(string shape in shapes)
            {
                // Both the active CCM and another registered dedicated owner
                // cannot be authoritative for the same container.
                if(Owned(Current()).Keys.Any(p=>InShape(p,shape))||
                    !activePaths.Any(p=>InShape(p,shape))||
                    originals.Any(n=>InShape(n.path,shape)&&!String.Equals(n.path.Replace('\\','/'),shape,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("컨테이너 전체의 독립 소유권을 확인하지 못했습니다: "+shape);
                RequireShapeAccess(game,shape);
            }
            foreach(var file in incomingFiles)
            {
                if(shapes.Any(s=>InShape(file.Key,s)))continue;
                string relative=file.Key.Replace('\\','/');
                // Non-Mod shape changes and unproven containers stay on the
                // conservative flat-file refusal path.
                if(activePaths.Select(p=>p.Replace('\\','/')).Any(p=>
                    p.StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase)||
                    relative.StartsWith(p+"/",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("CCM과 전용 캠페인의 파일·폴더 구조가 겹칩니다. 기존 적용 상태를 보존했습니다: "+file.Key);
                if(originals.Any(n=>n.hash!=null&&n.directory&&
                    String.Equals(n.path.Replace('\\','/'),relative,StringComparison.OrdinalIgnoreCase)) ||
                    originals.Any(n=>n.hash!=null&&!n.directory&&
                    relative.StartsWith(n.path.Replace('\\','/')+"/",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("CCM 해제 후 복원할 원본과 전용 캠페인의 파일 구조가 충돌합니다. 기존 적용 상태를 보존했습니다: "+file.Key);
                if(Overlap(new[]{file.Key},activePaths)==null&&Directory.Exists(Target(game,file.Key)))
                    throw new IOException("전용 캠페인 파일 위치에 기존 폴더가 있습니다. CCM을 해제하지 않았습니다: "+file.Key);
            }
            RequireDedicatedIncomingAccess(game,incomingFiles.Where(f=>!shapes.Any(s=>InShape(f.Key,s))),activePaths);
            Storage.RequirePublicationAccess(statePath);
            Storage.RequireTargetMutationAccess(Data.Under(root,"dedicated-permission-probe"),false,true,false);
            return library.RunDedicatedCcmHandoff(this,active,vanilla,game,progress,cancellation,()=>{
                cancellation.ThrowIfCancellationRequested();
                var restored=targets.Where(path=>!shapes.Any(s=>InShape(path,s))&&Overlap(new[]{path},activePaths)!=null)
                    .ToDictionary(path=>path,path=>CurrentHash(Target(game,path)),StringComparer.OrdinalIgnoreCase);
                string previous=deferredHandoffRoot;
                var previousShapes=deferredShapeRoots;
                deferredHandoffRoot=root;
                deferredShapeRoots=shapes;
                try {return operation(restored);}
                finally {deferredHandoffRoot=previous;deferredShapeRoots=previousShapes;}
            },shapes,activeSha,vanillaSha);
            }
        }
        static string Overlap(IEnumerable<string> paths, IEnumerable<string> otherPaths)
        {
            var other = otherPaths.Select(p => p.Replace('\\', '/')).ToArray();
            return paths.Select(p => p.Replace('\\', '/')).FirstOrDefault(path => other.Any(p =>
                String.Equals(p, path, StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)));
        }
        static void ArchiveEntry(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 400 || name.Contains("\\") || name.Contains(":") ||
                name.Split('/').Any(p => p == "" || p == "." || p == ".." || p.EndsWith(".") || p.EndsWith(" ") ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("ZIP 내부 경로가 올바르지 않습니다: " + name);
        }
    }
}
