using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    public sealed class VanillaCcmDependency
    {
        public string campaign { get; set; }
        public string versionKey { get; set; }
        public OwnedFile node { get; set; }
    }
    public sealed class VanillaCcmTransaction
    {
        public string gameRoot { get; set; }
        public List<OwnedFile> game { get; set; }
        public List<OwnedFile> storage { get; set; }
        public bool hadState { get; set; }
        public bool hadVanilla { get; set; }
        public string activeBeforeSha256 { get; set; }
        public string vanillaBeforeSha256 { get; set; }
        public string activeSettledSha256 { get; set; }
        public string vanillaSettledSha256 { get; set; }
        public List<string> retainedForeignGamePaths { get; set; }
        public bool committed { get; set; }
    }
    public sealed class VanillaRecoveryConflict
    {
        public string role { get; set; }
        public string originalPath { get; set; }
        public string backupPath { get; set; }
        public string expectedSha256 { get; set; }
        public string preservedSha256 { get; set; }
        public bool directory { get; set; }
    }
    public sealed class DedicatedCcmHandoffEntry
    {
        public string role { get; set; }
        public OwnedFile before { get; set; }
        public OwnedFile released { get; set; }
        public OwnedFile committed { get; set; }
        public string rollbackSha { get; set; }
    }
    public sealed class DedicatedCcmHandoff
    {
        public int schema { get; set; }
        public string phase { get; set; }
        public string gameRoot { get; set; }
        public string documentsRoot { get; set; }
        public State activeBefore { get; set; }
        public string dedicatedBefore { get; set; }
        public string dedicatedAfter { get; set; }
        public string innerFingerprint { get; set; }
        public string bankSha { get; set; }
        public string bankPlanSha { get; set; }
        public string intentSha { get; set; }
        public List<DedicatedChange> dedicatedChanges { get; set; }
        public List<string> shapeRoots { get; set; }
        public List<DedicatedCcmHandoffEntry> entries { get; set; }
    }
    public sealed class VanillaManualExitFile
    {
        public string path { get; set; }
        public string backupPath { get; set; }
        public string expectedSha256 { get; set; }
        public string preservedSha256 { get; set; }
        public bool directory { get; set; }
        public bool existed { get; set; }
    }
    internal sealed class VanillaRecoveryManualRequiredException : IOException
    {
        internal string BundlePath { get; private set; }
        internal string TargetPath { get; private set; }
        internal VanillaRecoveryManualRequiredException(string message, string targetPath, string bundlePath)
            : base(message)
        { TargetPath = targetPath; BundlePath = bundlePath; }
    }
    public sealed partial class Library
    {
        bool vanillaOperationActive;
        VanillaCcmTransaction vanillaTrackedTransaction;
        string vanillaTrackedRootIdentity;
        MoveJournalWriter.JournalProof vanillaTrackedJournalProof;
        string VanillaTransactionPath { get { return Path.Combine(Root, "vanilla-transaction"); } }
        public string LastVanillaRecoveryBackup { get; private set; }
        public string LastVanillaManualExitBundle { get; private set; }
        public bool HasPendingVanillaOperation
        {
            get { return Directory.Exists(VanillaTransactionPath); }
        }
        static bool VanillaMod(string path)
        {
            return path.StartsWith(@"Mods\", StringComparison.OrdinalIgnoreCase);
        }
        internal static List<string> DistinctRoots(IEnumerable<string> paths)
        {
            var sorted = paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.Length).ToList();
            var result = new List<string>();
            var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in sorted)
            {
                bool covered=false;
                for(int i=path.LastIndexOf('\\');i>=0;i=i==0?-1:path.LastIndexOf('\\',i-1))
                    if(accepted.Contains(path.Substring(0,i))){covered=true;break;}
                if(!covered){result.Add(path);accepted.Add(path);}
            }
            return result;
        }
        IEnumerable<string> VanillaBranchPaths(string gameRoot, string slot)
        {
            string relative = CampaignPath(slot), branch = Data.Under(gameRoot, relative);
            if (!Directory.Exists(branch)) yield break;
            foreach (var entry in Directory.GetFileSystemEntries(branch))
            {
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry) && PreserveOriginalCcmDirectory(entry)) continue;
                yield return Path.Combine(relative, name);
            }
        }
        IEnumerable<string> VanillaAllPaths(VanillaCcmState state)
        {
            return state.branches.SelectMany(b => VanillaBranchPaths(state.gameRoot, b.slot))
                .Concat(state.dependencies.Select(d => d.node.path))
                .Concat(state.maps.Select(d => d.node.path))
                .Concat((state.preservedMods??new List<OwnedFile>()).Select(n=>n.path));
        }
        // Use actual mutation roots rather than every rollback snapshot:
        // some snapshots include user documents that are never deleted.
        void RequireVanillaMutationAccess(string gameRoot,IEnumerable<string> outgoing,IEnumerable<OwnedFile> incoming)
        {
            var writes=(incoming??Enumerable.Empty<OwnedFile>()).ToLookup(n=>Container(n.path),StringComparer.OrdinalIgnoreCase);
            foreach(string relative in outgoing.Concat(writes.Select(g=>g.Key)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string target=Target(gameRoot,relative);
                bool file=writes[relative].Any(n=>!n.directory&&String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                bool directory=writes[relative].Any(n=>n.directory||!String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                Storage.RequireTargetMutationAccess(target,file,directory,true);
            }
        }
        void RequireVanillaRestoreAccess(VanillaCcmState saved)
        {
            var originals=saved.preservedMods??new List<OwnedFile>();
            RequireVanillaMutationAccess(saved.gameRoot,saved.dependencies.Select(d=>d.node.path)
                .Concat(saved.maps.Select(d=>d.node.path)).Concat(originals.Select(n=>n.path)),
                originals.Where(n=>n.hash!=null));
        }
        void RequireVanillaApplyAccess(string gameRoot,Campaign candidate,State initial,
            IEnumerable<OwnedFile> selected,Dictionary<string,OwnedFile> plannedModNodes,IEnumerable<string> changedMods)
        {
            if(!IsVanillaCcmActive&&initial.active!=null)
                RequireManagedMutationAccess(initial,null,gameRoot);
            var changed=new HashSet<string>(changedMods,StringComparer.OrdinalIgnoreCase);
            var branch=VanillaBranchPaths(gameRoot,candidate.slot).Where(relative=>
                !String.Equals(Path.GetExtension(relative),".md",StringComparison.OrdinalIgnoreCase)||
                Directory.Exists(Data.IoPath(Target(gameRoot,relative))));
            RequireVanillaMutationAccess(gameRoot,branch,
                selected.Where(n=>!VanillaMod(n.path)).Concat(plannedModNodes.Values.Where(n=>changed.Contains(n.path))));
            string branchPath=Data.Under(gameRoot,CampaignPath(candidate.slot));
            if(!Data.CheckedAttributes(branchPath).HasValue)
                Storage.RequireTargetMutationAccess(branchPath,false,true,false);
        }
        internal Func<string,bool> ConfirmVanillaPreservation;
        internal Action<string> VanillaPreserved;
        void VerifyOrPreserveVanilla(string gameRoot,OwnedFile expected)
        {
            var path=Target(gameRoot,expected.path);
            if(!ExistsNode(path))return;
            OwnedFile actual;
            try { actual=Node(path,expected.path); }
            catch(Data.CrcReadFailure error)
            {
                if(ConfirmVanillaPreservation==null||expected.directory||String.IsNullOrEmpty(error.identity)||
                    !String.Equals(Data.ObservedPathKey(gameRoot,expected.path),error.path,StringComparison.OrdinalIgnoreCase))throw;
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!ConfirmVanillaPreservation(error.Message+"\n게임 폴더에 .damaged 파일로 따로 둡니다."))
                    throw new OperationCanceledException("CRC 파일 분리를 취소했습니다.");
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                var saved=MoveUnreadableFile(gameRoot,expected.path,error);
                if(VanillaPreserved!=null)VanillaPreserved(saved);
                return;
            }
            if(actual.hash==expected.hash&&actual.directory==expected.directory)return;
            if(ConfirmVanillaPreservation==null)
                throw new InvalidOperationException("적용 파일이 변경되었습니다: "+path);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            ExternalRootOverlay.RequireNoOverlap(Root,gameRoot,new[]{Container(expected.path)});
            if(!ConfirmVanillaPreservation(path))throw new OperationCanceledException("변경된 파일을 그대로 두고 작업을 취소했습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            VerifyNode(path,actual);
            string folder=null;
            PreserveVanillaNode(path,"game",expected,ref folder,new VanillaConflictWorkspace());
            if(folder!=null&&VanillaPreserved!=null)VanillaPreserved(folder);
        }
        void VerifyVanillaMaps(string gameRoot,IEnumerable<VanillaCcmDependency> maps)
        {
            foreach(var map in maps)
            {
                VerifyOrPreserveVanilla(gameRoot,map.node);
            }
        }
        static void RetireVanillaNode(string path,OwnedFile expected)
        {
            CcmSaveArchive.NoLinks(path);
            if(!Data.CheckedAttributes(path).HasValue)return;
            VerifyNode(path,expected);
            if(expected.hash==null)throw new IOException("Unexpected CCM target.");
            Storage.RetireExactInstallShape(path,ShapeHash(expected));
            if(Data.CheckedAttributes(path).HasValue)
                throw new IOException("CCM target changed or could not be retired: "+expected.path);
        }
        static void RemoveVanillaMaps(string gameRoot,IEnumerable<VanillaCcmDependency> maps)
        {
            foreach(var map in maps.OrderByDescending(m=>m.node.path.Length))
                RetireVanillaNode(Target(gameRoot,map.node.path),map.node);
            // Raw CCM never recorded parent-directory ownership. Leave
            // empty unproved parents rather than delete a user's directory.
        }
        string VanillaSource(Campaign candidate, string relative, State current = null)
        {
            string stored = StoredPath(candidate, "deploy\\" + relative);
            current = current ?? Current();
            if (!File.Exists(stored) && !Directory.Exists(stored) &&
                current.movedDeployment && current.active == candidate.id &&
                current.versionKey == candidate.versionKey)
                return Target(current.gameRoot, relative);
            return stored;
        }
        IEnumerable<string> MovedPackagePaths(State state)
        {
            if (!state.movedDeployment || String.IsNullOrEmpty(state.active)) return new string[0];
            var package = FindVersion(state.active, state.versionKey);
            if (package == null) throw new InvalidDataException("이전 적용 버전을 찾을 수 없습니다.");
            return PackagePaths(package);
        }
        IEnumerable<string> PackagePaths(Campaign package)
        {
            return DeploymentFiles(package.files).Select(f => Container(f.path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(p => StoredPath(package, "deploy\\" + p).Substring(Root.TrimEnd('\\').Length + 1));
        }
        void RequireVanillaIdle()
        {
            if (!vanillaOperationActive && HasPendingVanillaOperation)
                throw new InvalidOperationException("중단된 CCM 방식 전환이 있습니다. 설정에서 이전 상태를 복구해 주세요.");
        }
        string DedicatedCcmHandoffPath { get { return Data.Under(Root,"dedicated-ccm-transaction"); } }
        internal bool HasPendingDedicatedCcmHandoff
        { get { return Data.CheckedAttributes(DedicatedCcmHandoffPath).HasValue; } }
        static readonly string[] CrossMetadata={
            "active.json","vanilla-ccm-active.json","ccm-bank-custody.json",
            "bank-stash\\state.json","bank-owner-links.json"
        };
        Action<State> CrossStateBeforePublish;
        Action<CcmBankCustodyState> CrossCustodyBeforePublish;
        Action<BankSwitchJournal> CrossBankBeforePublish;
        string crossTrackedRootIdentity;
        MoveJournalWriter.JournalProof crossTrackedJournalProof;
        void CrossBoundary(string phase)
        {
        }
        static string CrossJsonSha(object value)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    Data.Json.Serialize(value)))).Replace("-","").ToLowerInvariant();
        }
        static OwnedFile CrossNode(string relative,OwnedFile node)
        {return new OwnedFile {path=relative,hash=node==null?null:node.hash,directory=node!=null&&node.directory};}
        string CrossTarget(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry entry)
        {
            if(entry==null||entry.before==null||String.IsNullOrWhiteSpace(entry.before.path))
                throw new InvalidDataException("CCM 교차 전환 대상 기록이 없습니다.");
            string path=entry.before.path;
            if(path.Contains("/")||path.Split('\\').Any(p=>p==""||p=="."||p==".."))
                throw new InvalidDataException("CCM 교차 전환 상대 경로가 올바르지 않습니다.");
            if(entry.role=="game")return Target(j.gameRoot,path);
            if(entry.role=="meta"&&CrossMetadata.Contains(path,StringComparer.Ordinal))
                return Data.Under(Root,path);
            string prefix="packages\\"+Id(j.activeBefore.active)+"\\versions\\"+
                Id(j.activeBefore.versionKey)+"\\deploy\\";
            if(entry.role=="storage"&&path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            {
                Target(j.gameRoot,path.Substring(prefix.Length));
                return Data.Under(Root,path);
            }
            throw new InvalidDataException("CCM 교차 전환 복구 범위를 벗어난 대상입니다.");
        }
        static string CrossBackup(string folder,DedicatedCcmHandoffEntry entry)
        {return Data.Under(folder,entry.role+"\\"+entry.before.path);}
        static DedicatedCcmHandoffEntry CrossMeta(DedicatedCcmHandoff j,string path)
        {return j.entries.Single(e=>e.role=="meta"&&e.before.path==path);}
        static bool CrossShapeEntry(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry e)
        {
            if(j.shapeRoots==null||e.role=="meta")return false;
            string relative=e.before.path.Replace('\\','/');
            return j.shapeRoots.Any(s=>e.role=="game"?
                String.Equals(relative,s,StringComparison.OrdinalIgnoreCase):
                e.role=="storage"&&relative.EndsWith("/deploy/"+s,StringComparison.OrdinalIgnoreCase));
        }
        void CrossAdd(DedicatedCcmHandoff j,Storage.InstallWorkScope scope,string role,string path,OwnedFile released)
        {
            var e=new DedicatedCcmHandoffEntry {role=role,before=new OwnedFile{path=path},released=released};
            string target=CrossTarget(j,e);
            CheckLocks(target);
            e.before=Node(target,path);
            string backup=CrossBackup(scope.Root,e);
            CopyOwnedPreparationTree(scope,target,backup);
            VerifyNode(backup,e.before);
            VerifyNode(target,e.before);
            if((e.before.directory&&released!=null&&released.hash!=null&&!released.directory||
                released!=null&&released.directory&&e.before.hash!=null&&!e.before.directory)&&!CrossShapeEntry(j,e))
                throw new IOException("CCM 교차 전환의 파일·폴더 구조 변경은 별도 복구가 필요합니다: "+path);
            j.entries.Add(e);
        }
        void CrossCapture(DedicatedCcmHandoff j,VanillaCcmState vanilla,Storage.InstallWorkScope scope)
        {
            var active=j.activeBefore;
            var originals=vanilla==null?active.originals:vanilla.preservedMods;
            var roots=DistinctRoots(vanilla==null?active.files.Select(f=>Container(f.path)):
                vanilla.dependencies.Concat(vanilla.maps).Select(f=>f.node.path)
                    .Concat(originals.Select(n=>n.path)));
            // Verify the existing deployment and its exact rollback source
            // before we pin snapshots. Do not legitimize an external edit.
            if(vanilla==null)
            {
                foreach(var file in active.files.Concat(active.managed))
                    VerifyNode(Target(j.gameRoot,file.path),file);
            }
            else
                foreach(var file in vanilla.dependencies.Concat(vanilla.maps))
                    VerifyNode(Target(j.gameRoot,file.node.path),file.node);
            var prior=active.movedDeployment?FindVersion(active.active,active.versionKey):null;
            if(active.movedDeployment&&prior==null)
                throw new IOException("교차 전환에서 반환할 이전 버전을 찾지 못했습니다.");
            foreach(string relative in roots)
            {
                var original=originals.SingleOrDefault(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                if(vanilla==null&&original==null)
                    throw new IOException("교차 전환에서 검증할 컨테이너 원본 기록이 없습니다: "+relative);
                if(originals.Any(n=>n.path.StartsWith(relative+"\\",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("교차 전환에서 중첩 원본 구조를 별도로 확인해야 합니다: "+relative);
                if(original!=null)VerifyNode(OriginalPath(original),original);
                CrossAdd(j,scope,"game",relative,CrossNode(relative,original));
                if(prior!=null)
                {
                    string deploy=StoredPath(prior,"deploy\\"+relative).Substring(Root.TrimEnd('\\').Length+1);
                    CrossAdd(j,scope,"storage",deploy,CrossNode(deploy,j.entries.Last().before));
                    if(j.entries.Last().before.hash!=null)
                        throw new IOException("교차 전환의 반환 보관소 위치가 비어 있지 않습니다: "+relative);
                }
            }
            foreach(string relative in CrossMetadata)
            {
                CrossAdd(j,scope,"meta",relative,null);
                var e=j.entries.Last();
                e.released=CrossNode(relative,e.before);
            }
        }
        static void CrossValidateNode(OwnedFile node,string path)
        {
            if(node==null||node.path!=path||
                (node.hash!=null&&!System.Text.RegularExpressions.Regex.IsMatch(node.hash,@"\A[0-9a-f]{64}\z"))||
                (node.hash==null&&node.directory))
                throw new InvalidDataException("CCM 교차 전환 해시 기록이 올바르지 않습니다.");
        }
        static object CrossShapePlan(DedicatedCcmHandoff j)
        {
            // Only immutable pre-release information. Mutable Bank and
            // active-state publication evidence stays in the main journal.
            return new {j.schema,j.gameRoot,j.documentsRoot,j.intentSha,j.activeBefore,
                j.dedicatedBefore,j.shapeRoots,
                entries=j.entries.Where(e=>e.role!="meta")
                    .Select(e=>new {e.role,e.before,e.released}).ToArray()};
        }
        static Dictionary<string,string> CrossReleasedShapes(DedicatedCcmHandoff j)
        {
            return j.entries.Where(e=>e.role=="game"&&CrossShapeEntry(j,e)).ToDictionary(
                e=>e.before.path.Replace('\\','/'),e=>ShapeHash(e.released),StringComparer.OrdinalIgnoreCase);
        }
        void CrossValidate(DedicatedCcmHandoff j,string archived=null,string intentPath=null)
        {
            RequireVanillaCcmSaveDocuments();
            if(j==null||(j.schema!=1&&j.schema!=2)||!new[]{"prepared","released","commit"}.Contains(j.phase)||
                j.activeBefore==null||String.IsNullOrWhiteSpace(j.activeBefore.active)||
                String.IsNullOrWhiteSpace(j.activeBefore.versionKey)||j.entries==null||
                !Path.IsPathRooted(j.gameRoot??"")||
                !String.Equals(j.gameRoot,j.activeBefore.gameRoot,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(j.documentsRoot,Path.GetFullPath(CcmSaveDocuments),StringComparison.OrdinalIgnoreCase)||
                !String.Equals(j.documentsRoot,Path.GetFullPath(BankBackupDocumentsPath),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CCM 교차 전환 기록과 현재 게임·Documents 경로가 일치하지 않습니다.");
            if(j.schema==2)
            {
                intentPath=intentPath??Data.Under(Root,"apply-operation.pending");
                MoveJournalWriter.JournalProof intentProof;
                var intent=ReadBoundJson<CcmMutationIntent>(intentPath,65536,out intentProof);
                if(!System.Text.RegularExpressions.Regex.IsMatch(j.intentSha??"",@"\A[0-9a-f]{64}\z")||
                    intentProof==null||intentProof.sha!=j.intentSha)
                    throw new IOException("교차 전환 적용 시작 표식의 SHA가 일치하지 않습니다.");
                if(String.Equals(intentPath,Data.Under(Root,"apply-operation.pending"),StringComparison.OrdinalIgnoreCase))
                {
                    var marker=CaptureReviewMarker(intentPath);
                    MoveJournalWriter.RequireProof(new MoveJournalWriter.JournalProof{
                        sha=marker.sha256,identity=marker.identity},intentProof);
                }
                if(intent==null||intent.schema!=1||intent.caseId!="CASE20"||
                    intent.operation!="in-flight-mutation"||
                    !String.Equals(intent.storage,Root,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(intent.gameRoot,j.gameRoot,StringComparison.OrdinalIgnoreCase)||
                    intent.activeBeforeSha256!=CrossMeta(j,"active.json").before.hash||
                    intent.vanillaBeforeSha256!=CrossMeta(j,"vanilla-ccm-active.json").before.hash||
                    intent.bankRecoveryPendingBefore!=false||intent.saveObservationPendingBefore!=false)
                    throw new IOException("교차 전환 적용 시작 표식과 이전 상태가 다릅니다.");
            }
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(!File.Exists(Path.Combine(j.gameRoot,"StarCraft II.exe")))
                throw new IOException("교차 전환의 원래 게임 폴더가 없습니다.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in j.entries)
            {
                string target=CrossTarget(j,e);
                if(!seen.Add(e.role+"|"+target))throw new InvalidDataException("교차 전환 복구 대상이 중복됩니다.");
                CrossValidateNode(e.before,e.before.path);
                if(j.phase!="prepared"||e.role!="meta"||e.released!=null)
                    CrossValidateNode(e.released,e.before.path);
                if(j.phase=="commit")CrossValidateNode(e.committed,e.before.path);
                if(e.role=="meta"&&(e.before.directory||e.released!=null&&e.released.directory||
                    e.committed!=null&&e.committed.directory))
                    throw new InvalidDataException("교차 전환 상태 파일이 폴더로 변경되었습니다.");
                if(archived==null||e.role=="meta")
                    VerifyNode(CrossBackup(archived??DedicatedCcmHandoffPath,e),e.before);
            }
            foreach(string role in new[]{"game","storage"})
            {
                var paths=j.entries.Where(e=>e.role==role).Select(e=>e.before.path).ToArray();
                if(DistinctRoots(paths).Count!=paths.Length)
                    throw new InvalidDataException("교차 전환 복구 경로가 중첩됩니다.");
            }
            foreach(string meta in CrossMetadata)CrossMeta(j,meta);
            if(j.entries.Count(e=>e.role=="meta")!=CrossMetadata.Length||
                !Data.SameState(Data.Read<State>(CrossBackup(archived??DedicatedCcmHandoffPath,CrossMeta(j,"active.json"))),j.activeBefore))
                throw new InvalidDataException("교차 전환 이전 활성 상태가 복구 스냅샷과 다릅니다.");
            var prior=j.activeBefore;
            var vanillaEntry=CrossMeta(j,"vanilla-ccm-active.json");
            var vanilla=vanillaEntry.before.hash==null?null:
                Data.Read<VanillaCcmState>(CrossBackup(archived??DedicatedCcmHandoffPath,vanillaEntry));
            if(vanilla!=null&&(vanilla.schema<3||
                !String.Equals(vanilla.gameRoot,j.gameRoot,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("이전 원본 CCM 소유 기록을 안전하게 확인할 수 없습니다.");
            var originals=vanilla==null?prior.originals:vanilla.preservedMods;
            var roots=DistinctRoots(vanilla==null?prior.files.Select(f=>Container(f.path)):
                vanilla.dependencies.Concat(vanilla.maps).Select(f=>f.node.path).Concat(originals.Select(n=>n.path)));
            var expectedStorage=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gameEntries=j.entries.Where(e=>e.role=="game").ToDictionary(e=>e.before.path,StringComparer.OrdinalIgnoreCase);
            if(!new HashSet<string>(roots,StringComparer.OrdinalIgnoreCase).SetEquals(gameEntries.Keys))
                throw new InvalidDataException("교차 전환의 게임 복구 대상이 이전 소유 기록과 다릅니다.");
            if(j.shapeRoots!=null)
            {
                var distinct=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(string shape in j.shapeRoots)
                {
                    if(shape==null||!String.Equals(DedicatedLibrary.ShapeRoot(shape),shape,StringComparison.OrdinalIgnoreCase)||
                        !distinct.Add(shape)||!gameEntries.ContainsKey(shape.Replace('/','\\'))||
                        !Storage.SameVolume(Root,Target(j.gameRoot,shape.Replace('/','\\'))))
                        throw new IOException("교차 전환 컨테이너의 전체 복구 범위 또는 볼륨이 올바르지 않습니다.");
                    string relative=shape.Replace('/','\\');
                    var owned=(vanilla==null?prior.managed:vanilla.dependencies.Concat(vanilla.maps).Select(f=>f.node))
                        .Where(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(owned.Length!=1||!CrossMatches(gameEntries[relative].before,owned[0]))
                        throw new IOException("교차 전환 컨테이너 스냅샷이 이전 CCM 전체 소유권과 다릅니다.");
                }
            }
            string shapePlan=Data.Under(archived??DedicatedCcmHandoffPath,"shape-plan.json");
            if(j.shapeRoots!=null&&j.shapeRoots.Count!=0||Data.CheckedAttributes(shapePlan).HasValue)
            {
                if(!File.Exists(shapePlan)||!Data.SameJson(File.ReadAllText(shapePlan,System.Text.Encoding.UTF8),
                    Data.Json.Serialize(CrossShapePlan(j))))
                    throw new IOException("교차 전환 구조 변경 준비 기록이 누락되었거나 변경되었습니다.");
            }
            foreach(string relative in roots)
            {
                var original=originals.SingleOrDefault(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                var gameEntry=gameEntries[relative];
                if(vanilla==null&&original==null||!CrossMatches(gameEntry.released,CrossNode(relative,original)))
                    throw new InvalidDataException("교차 전환 원본 복원 해시가 이전 소유 기록과 다릅니다.");
                if(gameEntry.before.hash!=null&&gameEntry.released.hash!=null&&
                    gameEntry.before.directory!=gameEntry.released.directory&&!CrossShapeEntry(j,gameEntry))
                    throw new IOException("교차 전환 구조 변경의 전체 복구 범위가 누락됐습니다.");
                if(original!=null)VerifyNode(OriginalPath(original),original);
                if(prior.movedDeployment)
                {
                    string deploy="packages\\"+Id(prior.active)+"\\versions\\"+Id(prior.versionKey)+"\\deploy\\"+relative;
                    expectedStorage.Add(deploy);
                    var stored=j.entries.Single(e=>e.role=="storage"&&e.before.path==deploy);
                    if(stored.before.hash!=null||!CrossMatches(stored.released,gameEntry.before))
                        throw new InvalidDataException("교차 전환 반환 보관소의 이전·이후 해시가 다릅니다.");
                }
            }
            if(!expectedStorage.SetEquals(j.entries.Where(e=>e.role=="storage").Select(e=>e.before.path)))
                throw new InvalidDataException("교차 전환 반환 보관소 대상이 이전 적용 버전과 다릅니다.");
            if(j.phase=="commit"&&(String.IsNullOrWhiteSpace(j.dedicatedAfter)||
                !System.Text.RegularExpressions.Regex.IsMatch(j.innerFingerprint??"",@"\A[0-9a-f]{64}\z")))
                throw new InvalidDataException("교차 전환 확정 저널의 지문이 올바르지 않습니다.");
        }
        void CrossAdoptJournal(DedicatedCcmHandoff j)
        {
            string path=Data.Under(DedicatedCcmHandoffPath,"journal.json");
            string identity=Storage.InstallDirectoryIdentity(DedicatedCcmHandoffPath);
            var proof=MoveJournalWriter.ReadProof(path);
            if(proof.sha!=ImportBytesSha(IdentityBytes(j)))
                throw new IOException("CCM cross prepared journal changed.");
            Storage.RequireInstallDirectoryIdentity(DedicatedCcmHandoffPath,identity);
            crossTrackedRootIdentity=identity;crossTrackedJournalProof=proof;
        }
        void CrossRequireTrackedJournal()
        {
            if(crossTrackedJournalProof==null)throw new IOException("CCM cross journal has no writer proof.");
            Storage.RequireInstallDirectoryIdentity(DedicatedCcmHandoffPath,crossTrackedRootIdentity);
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(Data.Under(DedicatedCcmHandoffPath,"journal.json")),crossTrackedJournalProof);
        }
        void CrossWrite(DedicatedCcmHandoff j)
        {
            CrossRequireTrackedJournal();
            string path=Data.Under(DedicatedCcmHandoffPath,"journal.json");
            byte[] bytes=IdentityBytes(j);
            PublishProtectedStateBytes(path,bytes,crossTrackedJournalProof);
            Storage.RequireInstallDirectoryIdentity(DedicatedCcmHandoffPath,crossTrackedRootIdentity);
            var proof=MoveJournalWriter.ReadProof(path);
            if(proof.sha!=ImportBytesSha(bytes))throw new IOException("CCM cross journal changed after publication.");
            crossTrackedJournalProof=proof;
        }
        BankSwitchJournal CrossBank(DedicatedCcmHandoff j,string archived=null)
        {
            BankSwitchJournal plan=null;
            if(j.bankPlanSha!=null)
            {
                string planned=Data.Under(archived??DedicatedCcmHandoffPath,"bank.plan.json");
                if(Data.Hash(planned)!=j.bankPlanSha)
                    throw new IOException("교차 전환의 이동 전 Bank 계획 SHA가 다릅니다.");
                plan=Data.Read<BankSwitchJournal>(planned);
                BankPlacement.RequireCrossReleasePlan(Root,j.documentsRoot,plan,j.activeBefore.active);
                if(BankPlacement.HasPending(Root))
                {
                    var actual=BankPlacement.Pending(Root,j.documentsRoot);
                    BankPlacement.RequireSameCrossReleasePlan(Root,j.documentsRoot,plan,actual,j.activeBefore.active);
                }
            }
            if(j.bankSha==null)
            {
                if(plan==null&&BankPlacement.HasPending(Root))throw new IOException("연결되지 않은 Bank 복구 기록이 남아 있습니다.");
                return plan;
            }
            string saved=Data.Under(archived??DedicatedCcmHandoffPath,"bank.before-commit.json");
            if(Data.Hash(saved)!=j.bankSha)
                throw new IOException("교차 전환 Bank 저널 SHA가 다릅니다.");
            if(BankPlacement.HasPending(Root)&&Data.Hash(Data.Under(Root,"bank-stash\\transaction.json"))!=j.bankSha)
                throw new IOException("현재 Bank 저널이 교차 전환에 연결된 저널과 다릅니다.");
            var retained=Data.Read<BankSwitchJournal>(saved);
            if(plan!=null)BankPlacement.RequireSameCrossReleasePlan(Root,j.documentsRoot,plan,retained,j.activeBefore.active);
            return retained;
        }
        void CrossPlanBank(DedicatedCcmHandoff j,BankSwitchJournal plan)
        {
            BankPlacement.RequireCrossReleasePlan(Root,j.documentsRoot,plan,j.activeBefore.active);
            foreach(string name in new[]{"bank-stash\\state.json","ccm-bank-custody.json","bank-owner-links.json"})
            {
                var e=CrossMeta(j,name);VerifyNode(CrossTarget(j,e),e.before);
            }
            string saved=Data.Under(DedicatedCcmHandoffPath,"bank.plan.json");
            DurableReviewWriteNew(saved,plan);
            j.bankPlanSha=Data.Hash(saved);
            var stash=CrossMeta(j,"bank-stash\\state.json");
            stash.released=new OwnedFile{path=stash.before.path,hash=CrossJsonSha(plan.after)};
            stash.rollbackSha=CrossJsonSha(plan.before);
            CrossWrite(j);
            CrossBoundary("bank-planned");
        }
        void CrossPinReleaseState(DedicatedCcmHandoff j,State next)
        {
            if(next.active!=null||next.versionKey!=null||next.applyMode!=null||next.movedDeployment||
                next.files.Count!=0||next.managed.Count!=0||
                !String.Equals(next.gameRoot,j.gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("교차 전환의 CCM 해제 예정 상태가 올바르지 않습니다.");
            var active=CrossMeta(j,"active.json");
            VerifyNode(CrossTarget(j,active),active.before);
            active.released=new OwnedFile{path=active.before.path,hash=CrossJsonSha(next)};
            var vanilla=CrossMeta(j,"vanilla-ccm-active.json");
            VerifyNode(CrossTarget(j,vanilla),vanilla.before);
            vanilla.released=new OwnedFile{path=vanilla.before.path};
            CrossWrite(j);
            CrossBoundary("release-state-pinned");
        }
        void CrossPinCustody(DedicatedCcmHandoff j,CcmBankCustodyState next)
        {
            var e=CrossMeta(j,"ccm-bank-custody.json");
            VerifyNode(CrossTarget(j,e),e.before);
            e.released=new OwnedFile{path=e.before.path,hash=CrossJsonSha(next)};
            CrossWrite(j);
            CrossBoundary("custody-pinned");
        }
        void CrossRetainBank(DedicatedCcmHandoff j,BankSwitchJournal bank)
        {
            string source=Data.Under(Root,"bank-stash\\transaction.json");
            string saved=Data.Under(DedicatedCcmHandoffPath,"bank.before-commit.json");
            var pinned=BankPlacement.Pending(Root,j.documentsRoot);
            if(pinned==null||pinned.id!=bank.id)throw new IOException("교차 전환 Bank 인계 기록이 없습니다.");
            if(j.schema==2)
            {
                var plan=CrossBank(j);
                if(plan==null)throw new IOException("교차 전환 Bank 이동 전 계획이 없습니다.");
                BankPlacement.RequireSameCrossReleasePlan(Root,j.documentsRoot,plan,pinned,j.activeBefore.active);
                foreach(string name in new[]{"bank-stash\\state.json","ccm-bank-custody.json"})
                {var e=CrossMeta(j,name);VerifyNode(CrossTarget(j,e),e.released);}
            }
            var expected=Node(source,"bank.before-commit.json");
            if(expected.hash==null||expected.directory||
                !Data.SameState(Data.Read<BankSwitchJournal>(source),pinned))
                throw new IOException("교차 전환 Bank 저널이 변경됐습니다.");
            CopyVerifiedRecoveryNode(source,saved,expected);
            VerifyNode(source,expected);
            j.bankSha=expected.hash;
            CrossMeta(j,"bank-stash\\state.json").rollbackSha=CrossJsonSha(pinned.before);
            if(pinned.custodyPublishStarted&&pinned.custodyPreviouslyExisted)
                CrossMeta(j,"ccm-bank-custody.json").rollbackSha=CrossJsonSha(pinned.custodyBefore);
            foreach(string name in new[]{"bank-stash\\state.json","ccm-bank-custody.json"})
            {
                var e=CrossMeta(j,name);e.released=Node(CrossTarget(j,e),name);
            }
            CrossWrite(j);
        }
        static bool CrossMatches(OwnedFile a,OwnedFile b)
        {return a!=null&&b!=null&&a.hash==b.hash&&a.directory==b.directory;}
        bool CrossLocalScratch(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry e)
        {
            return !Storage.SameVolume(DedicatedCcmHandoffPath,CrossTarget(j,e));
        }
        string CrossShapeScratch(DedicatedCcmHandoff j,string area,DedicatedCcmHandoffEntry e)
        {
            if(!CrossLocalScratch(j,e))
                return Data.Under(DedicatedCcmHandoffPath,area+"\\"+e.role+"\\"+e.before.path);
            // A different-volume game cannot rename into storage. Keep
            // the restart-addressable scratch next to the target and bind
            // its name to this physical transaction and exact entry.
            string token=CrossJsonSha(new {transaction=Storage.InstallDirectoryIdentity(DedicatedCcmHandoffPath),
                j.intentSha,e.role,e.before.path});
            return Data.Under(Path.GetDirectoryName(CrossTarget(j,e)),".hangar-cross-"+token.Substring(0,32)+"-"+area);
        }
        void CrossRequireShapeKnown(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry e)
        {
            string target=CrossTarget(j,e),before=ShapeHash(e.before),released=ShapeHash(e.released);
            string live=ShapeHash(target),staged=ShapeHash(CrossShapeScratch(j,"shape-restore-stage",e)),
                displaced=ShapeHash(CrossShapeScratch(j,"shape-restore-displaced",e));
            if(staged!=null&&staged!=before||displaced!=null&&displaced!=released)
                throw new IOException("교차 전환 컨테이너 복구 자료가 변경되었습니다.");
            if(live==before||live==released&&displaced==null)return;
            if(live==null&&displaced!=null&&displaced==released&&staged==before)return;
            throw new IOException("교차 전환 컨테이너의 중간 상태가 일치하지 않습니다.");
        }
        void CrossRequireKnown(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry e)
        {
            if(e.role!="meta"){CrossRequireShapeKnown(j,e);return;}
            var current=Node(CrossTarget(j,e),e.before.path);
            if(CrossMatches(current,e.before)||CrossMatches(current,e.released)||
                e.role=="meta"&&e.rollbackSha!=null&&!current.directory&&current.hash==e.rollbackSha)return;
            throw new IOException("교차 전환 복구 대상이 외부에서 변경됐습니다. 자료를 보존합니다: "+e.before.path);
        }
        void CrossRestore(DedicatedCcmHandoff j,DedicatedCcmHandoffEntry e)
        {
            string target=CrossTarget(j,e),backup=CrossBackup(DedicatedCcmHandoffPath,e);
            CrossRequireKnown(j,e);VerifyNode(backup,e.before);
            if(e.role!="meta")
            {
                string before=ShapeHash(e.before),released=ShapeHash(e.released),
                    stage=CrossShapeScratch(j,"shape-restore-stage",e),
                    displaced=CrossShapeScratch(j,"shape-restore-displaced",e);
                if(!MatchesNode(target,e.before))
                {
                if(before!=null&&ShapeHash(stage)==null)
                {
                    CopyVerifiedRecoveryNode(backup,stage,e.before);
                    RequireShapeHash(stage,before);
                }
                CrossRequireShapeKnown(j,e);
                if(ShapeHash(target)!=null)
                {
                    MoveShapeNode(target,displaced,released);
                    CrossBoundary("shape-outer-vacated");
                }
                if(before!=null)MoveShapeNode(stage,target,before);
                VerifyNode(target,e.before);
                CrossBoundary("restored:"+e.role+":"+e.before.path);
                }
                // Same-volume scratch is retired by the transaction archive.
                // A target-local cross-volume scratch must be settled before
                // the journal is archived; failed retirement leaves it pending.
                if(CrossLocalScratch(j,e))
                {
                    CrossRequireShapeKnown(j,e);
                    if(ShapeHash(stage)!=null)Storage.RetireExactInstallShape(stage,before);
                    if(ShapeHash(displaced)!=null)Storage.RetireExactInstallShape(displaced,released);
                }
                return;
            }
            if(MatchesNode(target,e.before))return;
            var observed=Node(target,e.before.path);
            if(!CrossMatches(observed,e.before)&&!CrossMatches(observed,e.released)&&
                !(e.role=="meta"&&e.rollbackSha!=null&&!observed.directory&&observed.hash==e.rollbackSha))
                throw new IOException("CCM cross restore target changed.");
            if(e.role=="meta"&&e.before.hash!=null&&!e.before.directory&&observed.hash!=null&&!observed.directory)
            {
                var proof=MoveJournalWriter.ReadProof(target);
                if(proof.sha!=observed.hash)throw new IOException("CCM cross restore target changed.");
                byte[] bytes=File.ReadAllBytes(Data.IoPath(backup));
                if(ImportBytesSha(bytes)!=e.before.hash)throw new IOException("CCM cross restore backup changed.");
                PublishProtectedStateBytes(target,bytes,proof);
            }
            else RestoreVerifiedNode(backup,target,e.before,observed);
            VerifyNode(target,e.before);
            CrossBoundary("restored:"+e.role+":"+e.before.path);
        }
        void CrossArchive(DedicatedCcmHandoff j,bool committed)
        {
            string archive=Data.Under(Root,committed&&j.schema==2?
                "dedicated-ccm-completed-"+j.intentSha:
                "dedicated-ccm-"+(committed?"completed-":"recovered-")+Guid.NewGuid().ToString("N"));
            string identity=ArchiveCcmRecord(DedicatedCcmHandoffPath,archive,j);
            CrossBoundary("archived");
            var retired=new List<KeyValuePair<string,string>>();
            foreach(var e in j.entries.Where(e=>e.role!="meta"))
            {
                retired.Add(new KeyValuePair<string,string>("shape-restore-stage\\"+e.role+"\\"+e.before.path,ShapeHash(e.before)));
                retired.Add(new KeyValuePair<string,string>("shape-restore-displaced\\"+e.role+"\\"+e.before.path,ShapeHash(e.released)));
            }
            foreach(var e in j.entries.Where(e=>e.role=="game"||e.role=="storage"))
                retired.Add(new KeyValuePair<string,string>(e.role+"\\"+e.before.path,ShapeHash(e.before)));
            RetireCcmArchivePayload(archive,identity,retired);
        }
        static string ArchiveCcmRecord<T>(string source,string destination,T expected)
        {
            string path=Data.Under(source,"journal.json"),sha;
            CcmSaveArchive.NoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(stream);
                sha=Data.HashOpen(stream,System.Threading.CancellationToken.None);stream.Position=0;
                using(var reader=new StreamReader(stream,System.Text.Encoding.UTF8,true))
                    if(!Data.SameState(Data.Json.Deserialize<T>(reader.ReadToEnd()),expected))
                        throw new IOException("복구 완료 기록이 변경되었습니다. 기존 자료를 보존합니다.");
                parents.Verify();
            }
            return Storage.ArchiveInstallDirectory(source,destination,sha);
        }
        static void RetireCcmArchivePayload(string archive,string identity,
            IEnumerable<KeyValuePair<string,string>> recorded)
        {
            var dirs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in recorded)
            {
                if(row.Value==null)continue;
                try
                {
                    Storage.RequireInstallDirectoryIdentity(archive,identity);
                    string path=Data.Under(archive,row.Key);
                    for(string parent=Path.GetDirectoryName(path);!String.Equals(parent,archive,StringComparison.OrdinalIgnoreCase);parent=Path.GetDirectoryName(parent))
                    {
                        string id=Storage.InstallDirectoryIdentity(parent);
                        if(id!=null&&!dirs.ContainsKey(parent))dirs.Add(parent,id);
                    }
                    Storage.RetireExactInstallShape(path,row.Value);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            }
            foreach(var dir in dirs.OrderByDescending(x=>x.Key.Length))
                try
                {
                    Storage.RequireInstallDirectoryIdentity(archive,identity);
                    Storage.RemoveEmptyInstallFolder(dir.Key,dir.Value);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
        }
        internal void RecoverDedicatedCcmHandoff(DedicatedLibrary dedicated)
        {
            if(!HasPendingDedicatedCcmHandoff)return;
            if(crossTrackedJournalProof!=null)CrossRequireTrackedJournal();
            var j=Data.Read<DedicatedCcmHandoff>(Data.Under(DedicatedCcmHandoffPath,"journal.json"));
            CrossValidate(j);
            using(CcmTransitionGate.Enter(Root,j.gameRoot,true))
            {
                if(Directory.Exists(transaction)||HasPendingVanillaOperation||BankPlaySafety.HasUnresolvedMove(Root)&&!BankPlacement.HasPending(Root))
                    throw new IOException("먼저 기존 CCM·Bank 내부 복구를 완료해야 합니다.");
                var bank=CrossBank(j);
                if(j.phase=="commit")
                {
                    foreach(var e in j.entries)VerifyNode(CrossTarget(j,e),e.committed);
                    dedicated.FinishCrossInstall(j.dedicatedBefore,j.dedicatedAfter,j.innerFingerprint,j.gameRoot,j.dedicatedChanges);
                    CrossBoundary("dedicated-finalized");
                    if(bank!=null)
                    {
                        BankPlacement.VerifyCrossHandoffPlacement(Root,j.documentsRoot,bank,false);
                        if(BankPlacement.HasPending(Root))BankPlacement.CompleteDeployment(Root,j.documentsRoot,bank,null);
                    }
                    CrossBoundary("bank-finalized");
                    CrossArchive(j,true);return;
                }
                dedicated.RollbackCrossInstall(j.dedicatedBefore,j.gameRoot,CrossReleasedShapes(j));
                // Before the released phase an inner CCM failure must have
                // returned its deployment to the previous state. Uncertain
                // release/commit boundaries are kept blocked for review.
                foreach(var e in j.entries)
                {
                if(j.schema==1&&j.phase=="prepared"&&(e.role!="meta"||e.before.path=="active.json"||e.before.path=="vanilla-ccm-active.json"))
                        VerifyNode(CrossTarget(j,e),e.before);
                    else CrossRequireKnown(j,e);
                }
                // Validate permissions for all restoration
                // destinations before changing Bank placement or metadata.
                foreach(var e in j.entries)
                {
                    string target=CrossTarget(j,e);
                    if(MatchesNode(target,e.before))continue;
                    CheckLocks(target);
                    Storage.RequireTargetMutationAccess(target,e.before.hash!=null&&!e.before.directory,
                        e.before.hash!=null&&e.before.directory,Data.CheckedAttributes(target).HasValue);
                    if(e.role=="meta")continue;
                    if(Data.CheckedAttributes(target).HasValue)
                        Storage.RequireTargetMutationAccess(CrossShapeScratch(j,"shape-restore-displaced",e),
                            !e.released.directory,e.released.directory,false);
                    if(e.before.hash!=null)
                    {
                        string stage=CrossShapeScratch(j,"shape-restore-stage",e);
                        Storage.RequireTargetMutationAccess(stage,!e.before.directory,e.before.directory,false);
                        CheckLocks(stage);
                    }
                }
                if(bank!=null)
                {
                    if(BankPlacement.HasPending(Root))BankPlacement.Rollback(Root,j.documentsRoot);
                    BankPlacement.VerifyCrossHandoffPlacement(Root,j.documentsRoot,bank,true);
                }
                foreach(var e in j.entries)CrossRestore(j,e);
                foreach(var e in j.entries)VerifyNode(CrossTarget(j,e),e.before);
                if(bank!=null)BankPlacement.VerifyCrossHandoffPlacement(Root,j.documentsRoot,bank,true);
                CrossArchive(j,false);
            }
        }
        internal T RunDedicatedCcmHandoff<T>(DedicatedLibrary dedicated,State active,VanillaCcmState vanilla,
            string game,Action<WorkProgress> progress,System.Threading.CancellationToken cancellation,Func<T> operation,
            IEnumerable<string> shapeRoots=null,string activeSha=null,string vanillaSha=null)
        {
            using(var gate=CcmTransitionGate.Enter(Root,game,false,true))
            {
                RequireVanillaCcmSaveDocuments();
                if(!String.Equals(Path.GetFullPath(CcmSaveDocuments),Path.GetFullPath(BankBackupDocumentsPath),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("교차 전환 Save·Bank Documents 경로가 다릅니다.");
                if(HasPendingDedicatedCcmHandoff||Directory.Exists(transaction)||HasPendingVanillaOperation||
                    BankPlacement.HasPending(Root)||BankPlaySafety.HasUnresolvedMove(Root)||
                    Data.CheckedAttributes(Data.Under(Root,"dedicated\\transaction")).HasValue)
                    throw new IOException("기존 전환 복구를 먼저 완료해야 합니다.");
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                if(!Data.SameState(Current(),active)||activeSha!=null&&Data.Hash(statePath)!=activeSha||
                    IsVanillaCcmActive!=(vanilla!=null)||
                    vanilla!=null&&(!Data.SameState(VanillaActive(),vanilla)||
                    vanillaSha!=null&&Data.Hash(VanillaStateFile)!=vanillaSha))
                    throw new IOException("CCM 교차 전환 승인 이후 적용 상태가 바뀌었습니다.");
                if(vanilla!=null&&Data.Read<VanillaCcmState>(VanillaStateFile).schema<3)
                    throw new IOException("이전 CCM 소유 기록 형식을 먼저 정상 적용 경로에서 갱신해야 합니다. 기존 파일을 변경하지 않았습니다.");
                var j=new DedicatedCcmHandoff {schema=2,phase="prepared",gameRoot=Path.GetFullPath(game),
                    documentsRoot=Path.GetFullPath(CcmSaveDocuments),activeBefore=active,
                    intentSha=CaptureReviewMarker(Data.Under(Root,"apply-operation.pending")).sha256,
                    dedicatedBefore=Data.Json.Serialize(dedicated.Current()),entries=new List<DedicatedCcmHandoffEntry>(),
                    shapeRoots=shapeRoots==null?null:shapeRoots.OrderBy(s=>s,StringComparer.OrdinalIgnoreCase).ToList()};
                string staging=Data.Under(Root,"dedicated-ccm-staging-"+Guid.NewGuid().ToString("N"));
                using(var scope=new Storage.InstallWorkScope(staging))
                {
                try
                {
                    CrossCapture(j,vanilla,scope);
                    cancellation.ThrowIfCancellationRequested();
                    if(j.shapeRoots!=null&&j.shapeRoots.Count!=0)
                    {
                        string plan=Data.Under(staging,"shape-plan.json");
                        WriteOwnedImportBytes(scope,plan,IdentityBytes(CrossShapePlan(j)));
                    }
                    string stagedJournal=Data.Under(staging,"journal.json");
                    WriteOwnedImportBytes(scope,stagedJournal,IdentityBytes(j));
                    foreach(var e in j.entries)VerifyNode(CrossTarget(j,e),e.before);
                if(!Data.SameJson(Data.Json.Serialize(dedicated.Current()),j.dedicatedBefore))
                        throw new IOException("CCM 교차 전환 준비 중 전용 설치 상태가 변경됐습니다.");
                    PublishOwnedPreparation(scope,DedicatedCcmHandoffPath);
                }
                catch
                {
                    CleanupOwnedPreparation(scope);
                    throw;
                }
                }
                CrossAdoptJournal(j);
                try
                {
                    CrossValidate(j);
                    CrossBoundary("prepared");
                    CrossStateBeforePublish=next=>CrossPinReleaseState(j,next);
                    CrossCustodyBeforePublish=next=>CrossPinCustody(j,next);
                    CrossBankBeforePublish=plan=>CrossPlanBank(j,plan);
                    try
                    {
                        if(vanilla!=null&&IsVanillaCcmFullActive)
                        {
                            // Full CCM remains unsupported for automatic Bank backups.
                            // When leaving it for a dedicated campaign, restore only a
                            // previously verified stash via the existing no-full-backup
                            // placement transaction. Do not start a new Bank backup.
                            string stashState=Data.Under(Root,"bank-stash\\state.json");
                            if(Data.CheckedAttributes(stashState).HasValue&&
                                BankPlacement.VerifiedEntries(Root,j.documentsRoot).Count!=0)
                            {
                                var restore=PreviewVanillaCcmBanks(j.gameRoot,false);
                                if(restore.HasChanges)
                                    RestoreVanillaCcm(restore,retainedBank=>CrossRetainBank(j,retainedBank));
                                else RestoreVanillaCcm((BankSwitchPreview)null,skipBankManagement:true);
                            }
                            else RestoreVanillaCcm((BankSwitchPreview)null,skipBankManagement:true);
                        }
                        else RestoreBase(progress);
                    }
                    finally
                    {
                        CrossStateBeforePublish=null;CrossCustodyBeforePublish=null;CrossBankBeforePublish=null;
                    }
                    CrossBoundary("release-returned");
                    if(Current().active!=null||IsVanillaCcmActive||Directory.Exists(transaction)||HasPendingVanillaOperation)
                        throw new IOException("CCM 해제 결과가 확정되지 않았습니다.");
                    foreach(var e in j.entries)
                    {
                        string target=CrossTarget(j,e);
                        VerifyNode(target,e.released);
                    }
                    j.phase="released";CrossWrite(j);
                    CrossBoundary("released");
                    cancellation.ThrowIfCancellationRequested();
                    T result=operation();
                    string after;
                    List<DedicatedChange> changes;
                    j.innerFingerprint=dedicated.PreparedCrossInstall(j.dedicatedBefore,out after,out changes,j.gameRoot,CrossReleasedShapes(j));
                    j.dedicatedAfter=after;
                    j.dedicatedChanges=changes;
                    var installed=dedicated.CrossInstalledFiles().ToDictionary(
                        f=>f.Key.Replace('/','\\'),f=>f.Value,StringComparer.OrdinalIgnoreCase);
                    foreach(var e in j.entries)
                    {
                        string hash;
                        if(CrossShapeEntry(j,e)&&e.role=="game")
                        {
                            var shape=changes.SingleOrDefault(c=>String.Equals(c.path.Replace('/','\\'),e.before.path,StringComparison.OrdinalIgnoreCase));
                            if(shape!=null)
                            {
                                bool directory=shape.afterHash!=null&&shape.afterHash.StartsWith("dir:",StringComparison.Ordinal);
                                e.committed=new OwnedFile{path=e.before.path,directory=directory,
                                    hash=directory?shape.afterHash.Substring(4):shape.afterHash};
                            }
                            else e.committed=e.released;
                        }
                        else e.committed=e.role=="game"&&installed.TryGetValue(e.before.path,out hash)?
                            new OwnedFile{path=e.before.path,hash=hash}:e.released;
                        VerifyNode(CrossTarget(j,e),e.committed);
                    }
                    CrossBoundary("before-commit");
                    cancellation.ThrowIfCancellationRequested();
                    // Verify after the final cancellation/fault boundary.
                    string confirmed;
                    if(dedicated.PreparedCrossInstall(j.dedicatedBefore,out confirmed,j.gameRoot,CrossReleasedShapes(j))!=j.innerFingerprint||confirmed!=after)
                        throw new IOException("교차 전환 확정 직전 전용 설치 기록이 변경됐습니다.");
                    foreach(var e in j.entries)VerifyNode(CrossTarget(j,e),e.committed);
                    var bank=CrossBank(j);
                    if(bank!=null)BankPlacement.VerifyCrossHandoffPlacement(Root,j.documentsRoot,bank,false);
                    cancellation.ThrowIfCancellationRequested();
                    j.phase="commit";CrossWrite(j);
                    CrossBoundary("outer-committed");
                    RecoverDedicatedCcmHandoff(dedicated);
                    gate.MarkVerifiedCommit();
                    return result;
                }
                catch(Exception failure)
                {
                    try {RecoverDedicatedCcmHandoff(dedicated);}
                    catch(Exception recovery)
                    {throw new IOException("CCM 교차 전환을 완료하지 못했습니다. 기존 파일 및 복구 저널을 보존했습니다.",
                        new AggregateException(failure,recovery));}
                    throw;
                }
                finally
                {
                    crossTrackedRootIdentity=null;crossTrackedJournalProof=null;
                }
            }
        }
        // Reuse the existing explicit approval/anchored review protocol.
        // The committed cross journal proves the inactive CCM registry AND
        // the new dedicated file ownership, including absent removed paths.
        void RequireCrossCommittedReview(State current,CcmReviewTransaction review,bool selecting,string intentPath)
        {
            var marker=review.markers.SingleOrDefault(m=>m.name=="apply-operation.pending");
            if(marker==null)throw new IOException("교차 전환 적용 시작 표식이 없습니다.");
            string name="dedicated-ccm-completed-"+marker.sha256;
            if(!CcmTransitionGate.CrossArchiveAllowed(name,marker.sha256)||
                !selecting&&review.removalArchive!=name)
                throw new IOException("교차 전환 완료 증거 경로가 올바르지 않습니다.");
            string folder=Data.Under(Root,name),path=Data.Under(folder,"journal.json");
            string sha=Data.Hash(path);
            if(!selecting&&review.removalJournalSha256!=sha)
                throw new IOException("교차 전환 완료 증거 SHA가 바뀌었습니다.");
            var j=Data.Read<DedicatedCcmHandoff>(path);
            if(j==null||j.schema!=2||j.phase!="commit"||j.intentSha!=marker.sha256||
                current.active!=null||!String.Equals(j.gameRoot,current.gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("확정된 교차 전환의 CCM·전용 캠페인 상태가 다릅니다.");
            CrossValidate(j,folder,intentPath);
            foreach(var e in j.entries)VerifyNode(CrossTarget(j,e),e.committed);
            new DedicatedLibrary(Root).VerifyCrossCommittedInstall(j.dedicatedBefore,j.dedicatedAfter,
                j.innerFingerprint,j.gameRoot,j.dedicatedChanges);
            var bank=CrossBank(j,folder);
            if(bank!=null)BankPlacement.VerifyCrossHandoffPlacement(Root,j.documentsRoot,bank,false);
            if(Data.Hash(path)!=sha||Data.Hash(intentPath)!=marker.sha256)
                throw new IOException("교차 전환 복구 확인 중 증거가 변경됐습니다.");
            if(selecting){review.removalArchive=name;review.removalJournalSha256=sha;}
        }
        bool vanillaStateTracking;
        MoveJournalWriter.JournalProof vanillaTrackedActive,vanillaTrackedMetadata;
        void RequireVanillaStatePair()
        {
            if(!vanillaStateTracking)throw new IOException("CCM state publication is outside its transaction.");
            RequireOptionalStateProof(statePath,vanillaTrackedActive);
            RequireOptionalStateProof(VanillaStateFile,vanillaTrackedMetadata);
        }
        void PublishVanillaActiveState(State next)
        {
            RequireVanillaStatePair();
            PublishActiveBytes(IdentityBytes(next),vanillaTrackedActive);
            RequireVanillaStatePair();
        }
        void PublishVanillaMetadata(VanillaCcmState next)
        {
            RequireVanillaStatePair();
            byte[] bytes=IdentityBytes(next);
            PublishProtectedStateBytes(VanillaStateFile,bytes,vanillaTrackedMetadata);
            vanillaTrackedMetadata=OptionalStateProof(VanillaStateFile);
            if(StateProofSha(vanillaTrackedMetadata)!=ImportBytesSha(bytes))
                throw new IOException("CCM metadata changed after publication.");
            RequireVanillaStatePair();
        }
        void DeleteVanillaMetadata()
        {
            RequireVanillaStatePair();
            if(vanillaTrackedMetadata!=null)
                Storage.DeleteExactInstallFile(VanillaStateFile,vanillaTrackedMetadata.sha,vanillaTrackedMetadata.identity);
            vanillaTrackedMetadata=null;
            RequireVanillaStatePair();
        }
        void RequireSettledVanillaStates(VanillaCcmTransaction journal)
        {
            if(journal.activeSettledSha256!=null&&StateProofSha(OptionalStateProof(statePath))!=journal.activeSettledSha256||
                journal.vanillaSettledSha256!=null&&StateProofSha(OptionalStateProof(VanillaStateFile))!=journal.vanillaSettledSha256)
                throw new IOException("CCM settled state changed; transaction retained.");
        }
        void RequireVanillaRecord(string rootIdentity,MoveJournalWriter.JournalProof proof)
        {
            Storage.RequireInstallDirectoryIdentity(VanillaTransactionPath,rootIdentity);
            MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(Data.Under(VanillaTransactionPath,"journal.json")),proof);
        }
        MoveJournalWriter.JournalProof PublishVanillaRecord(string rootIdentity,MoveJournalWriter.JournalProof prior,VanillaCcmTransaction journal)
        {
            RequireVanillaRecord(rootIdentity,prior);
            string path=Data.Under(VanillaTransactionPath,"journal.json");
            string temp=Data.Under(VanillaTransactionPath,"record-"+Guid.NewGuid().ToString("N")+".tmp");
            string displaced=temp+".previous";
            byte[] bytes=IdentityBytes(journal);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            {
                WriteImportNew(temp,bytes);
                var next=MoveJournalWriter.ReadProof(temp);
                if(next.sha!=ImportBytesSha(bytes))throw new IOException("Prepared CCM record changed.");
                RequireVanillaRecord(rootIdentity,prior);parents.Verify();
                if(Data.CheckedAttributes(displaced).HasValue)throw new IOException("CCM journal predecessor already exists.");
                File.Replace(Data.IoPath(temp),Data.IoPath(path),Data.IoPath(displaced));
                var old=MoveJournalWriter.ReadProof(displaced);
                MoveJournalWriter.RequireProof(old,prior,true);
                var current=MoveJournalWriter.ReadProof(path);
                MoveJournalWriter.RequireProof(current,next,true);
                try{Storage.DeleteExactInstallFile(displaced,old.sha,old.identity);}
                catch(IOException){}catch(UnauthorizedAccessException){}
                return current;
            }
        }
        void RunVanillaOperation(string gameRoot, IEnumerable<string> gamePaths,
            IEnumerable<string> storagePaths, Action operation)
        {
            using(CcmTransitionGate.Enter(Root,gameRoot,false,true))
            {
            if (vanillaOperationActive) { operation(); return; }
            RequireVanillaIdle();
            ExternalRootOverlay.RequireNoOverlap(Root,gameRoot,gamePaths);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            Storage.RequirePublicationAccess(statePath);
            Storage.RequirePublicationAccess(VanillaStateFile);
            Storage.RequireTargetMutationAccess(Data.Under(Root,"vanilla-permission-probe"),false,true,false);
            string staging = Path.Combine(Root, "vanilla-staging-" + Guid.NewGuid().ToString("N"));
            var activeBefore=OptionalStateProof(statePath);
            var vanillaBefore=OptionalStateProof(VanillaStateFile);
            var journal = new VanillaCcmTransaction {
                gameRoot = gameRoot, game = new List<OwnedFile>(), storage = new List<OwnedFile>(),
                hadState=activeBefore!=null,hadVanilla=vanillaBefore!=null,
                activeBeforeSha256=activeBefore==null?null:activeBefore.sha,
                vanillaBeforeSha256=vanillaBefore==null?null:vanillaBefore.sha
            };
            using(var scope=new Storage.InstallWorkScope(staging))
            {
            try
            {
                foreach (var relative in DistinctRoots(gamePaths))
                {
                    string source = Target(gameRoot, relative);
                    CheckLocks(source);
                    var node = Node(source, relative);
                    journal.game.Add(node);
                    CopyOwnedPreparationTree(scope,source,Data.Under(staging,"game\\"+relative));
                    VerifyNode(Data.Under(staging, "game\\" + relative), node);
                }
                foreach (var relative in DistinctRoots(storagePaths))
                {
                    if (!relative.StartsWith("packages\\", StringComparison.OrdinalIgnoreCase) ||
                        relative.IndexOf("\\deploy\\", StringComparison.OrdinalIgnoreCase) < 0)
                        throw new InvalidDataException("CCM 복구 보관 경로가 잘못되었습니다.");
                    string source = Data.Under(Root, relative);
                    CheckLocks(source);
                    var node = Node(source, relative);
                    journal.storage.Add(node);
                    CopyOwnedPreparationTree(scope,source,Data.Under(staging,"storage\\"+relative));
                    VerifyNode(Data.Under(staging, "storage\\" + relative), node);
                }
                if(journal.hadState)
                    CopyOwnedPreparationFile(scope,statePath,Data.Under(staging,"active.before"),activeBefore.sha);
                if(journal.hadVanilla)
                    CopyOwnedPreparationFile(scope,VanillaStateFile,Data.Under(staging,"vanilla.before"),vanillaBefore.sha);
                foreach(var node in journal.game)VerifyNode(Target(gameRoot,node.path),node);
                foreach(var node in journal.storage)VerifyNode(Data.Under(Root,node.path),node);
                RequireOptionalStateProof(statePath,activeBefore);
                RequireOptionalStateProof(VanillaStateFile,vanillaBefore);
                WriteOwnedImportBytes(scope,Data.Under(staging,"journal.json"),IdentityBytes(journal));
                PublishOwnedPreparation(scope,VanillaTransactionPath);
            }
            catch
            {
                CleanupOwnedPreparation(scope);
                throw;
            }
            }
            string rootIdentity=Storage.InstallDirectoryIdentity(VanillaTransactionPath);
            var journalProof=MoveJournalWriter.ReadProof(Data.Under(VanillaTransactionPath,"journal.json"));
            if(journalProof.sha!=ImportBytesSha(IdentityBytes(journal)))throw new IOException("CCM prepared journal changed.");
            vanillaOperationActive=true;
            vanillaTrackedTransaction=journal;vanillaTrackedRootIdentity=rootIdentity;vanillaTrackedJournalProof=journalProof;
            vanillaTrackedActive=activeBefore;vanillaTrackedMetadata=vanillaBefore;vanillaStateTracking=true;
            try
            {
                RequireVanillaRecord(rootIdentity,journalProof);
                RequireOptionalStateProof(statePath,activeBefore);
                RequireOptionalStateProof(VanillaStateFile,vanillaBefore);
                operation();
                RequireVanillaRecord(rootIdentity,journalProof);
                RequireVanillaStatePair();
                journal.activeSettledSha256=StateProofSha(vanillaTrackedActive);
                journal.vanillaSettledSha256=StateProofSha(vanillaTrackedMetadata);
                journal.committed=true;
                journalProof=PublishVanillaRecord(rootIdentity,journalProof,journal);
            }
            catch (Exception failure)
            {
                vanillaStateTracking=false;
                try
                {
                    // An external replacement is not an authorized rollback journal.
                    RequireVanillaRecord(rootIdentity,journalProof);
                    RecoverVanillaOperation();
                }
                catch (Exception recovery)
                {
                    Console.Error.WriteLine("CCM rollback recovery failed after an operation error: " + recovery);
                    throw new IOException("CCM 전환을 완료하지 못했고 이전 상태 복구도 중단되었습니다. " +
                        "설정의 전환 복구에서 계속할 수 있습니다. 복구 자료는 보존했습니다. 복구 오류: " + recovery.Message,
                        new AggregateException(failure, recovery));
                }
                throw;
            }
            finally {vanillaOperationActive=false;vanillaStateTracking=false;vanillaTrackedActive=null;vanillaTrackedMetadata=null;
                vanillaTrackedTransaction=null;vanillaTrackedRootIdentity=null;vanillaTrackedJournalProof=null;}
            // Retire ordinary rollback snapshots. Pre-existing unowned
            // campaign content displaced by the original CCM clear is retained
            // from the already-created snapshot, without an extra copy.
            FinishVanillaTransactionVerified(rootIdentity,journalProof);
            }
        }
        void TryFinishVanillaTransaction()
        {FinishVanillaTransactionVerified(null,null);}
        void FinishVanillaTransactionVerified(string rootIdentity,MoveJournalWriter.JournalProof proof)
        {
            try
            {
                if(!Data.CheckedAttributes(VanillaTransactionPath).HasValue)return;
                string path=Data.Under(VanillaTransactionPath,"journal.json");
                if(rootIdentity==null)rootIdentity=Storage.InstallDirectoryIdentity(VanillaTransactionPath);
                if(proof==null)proof=MoveJournalWriter.ReadProof(path);
                RequireVanillaRecord(rootIdentity,proof);
                string observedSha;
                var journal=ReadRecoveryRecord<VanillaCcmTransaction>(path,out observedSha);
                if(observedSha!=proof.sha)throw new IOException("CCM journal changed before cleanup.");
                if(journal==null||!journal.committed||journal.game==null||journal.storage==null)
                    throw new IOException("확정되지 않은 CCM 복구 자료를 삭제하지 않습니다.");
                var recorded=new List<KeyValuePair<string,string>>();
                var retained=new HashSet<string>(journal.retainedForeignGamePaths??new List<string>(),StringComparer.OrdinalIgnoreCase);
                if(retained.Any(p=>!journal.game.Any(n=>n.path==p&&n.hash!=null&&
                    p.StartsWith(@"Maps\Campaign\",StringComparison.OrdinalIgnoreCase))))
                    throw new IOException("CCM retained foreign map record is invalid.");
                foreach(var node in journal.game)
                    if(!retained.Contains(node.path))
                        recorded.Add(new KeyValuePair<string,string>("game\\"+node.path,ShapeHash(node)));
                    else VerifyNode(Data.Under(VanillaTransactionPath,"game\\"+node.path),node);
                foreach(var node in journal.storage)
                    recorded.Add(new KeyValuePair<string,string>("storage\\"+node.path,ShapeHash(node)));
                if(journal.hadState&&!String.IsNullOrWhiteSpace(journal.activeBeforeSha256))
                    recorded.Add(new KeyValuePair<string,string>("active.before",journal.activeBeforeSha256));
                if(journal.hadVanilla&&!String.IsNullOrWhiteSpace(journal.vanillaBeforeSha256))
                    recorded.Add(new KeyValuePair<string,string>("vanilla.before",journal.vanillaBeforeSha256));
                string archive=Data.Under(Root,"vanilla-completed-"+Guid.NewGuid().ToString("N"));
                RequireVanillaRecord(rootIdentity,proof);
                RequireSettledVanillaStates(journal);
                var activeProof=OptionalStateProof(statePath);
                var metadataProof=OptionalStateProof(VanillaStateFile);
                Storage.MoveOwnedInstallDirectory(VanillaTransactionPath,archive,rootIdentity);
                try
                {
                    MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(Data.Under(archive,"journal.json")),proof);
                    RequireOptionalStateProof(statePath,activeProof);
                    RequireOptionalStateProof(VanillaStateFile,metadataProof);
                    RequireSettledVanillaStates(journal);
                }
                catch
                {
                    if(!Data.CheckedAttributes(VanillaTransactionPath).HasValue&&Storage.InstallDirectoryIdentity(archive)==rootIdentity)
                        Storage.MoveOwnedInstallDirectory(archive,VanillaTransactionPath,rootIdentity);
                    throw;
                }
                RetireCcmArchivePayload(archive,rootIdentity,recorded);
            }
            catch (IOException error) { Console.Error.WriteLine("CCM temporary cleanup pending: " + error.Message); }
            catch (UnauthorizedAccessException error) { Console.Error.WriteLine("CCM temporary cleanup pending: " + error.Message); }
            catch (InvalidDataException error) { Console.Error.WriteLine("CCM temporary cleanup pending: " + error.Message); }
        }
        static bool ExistsNode(string path)
        {
            return File.Exists(Data.IoPath(path)) || Directory.Exists(Data.IoPath(path));
        }
        static bool MatchesNode(string path, OwnedFile expected)
        {
            var actual = Node(path, expected.path);
            return String.Equals(actual.hash, expected.hash, StringComparison.OrdinalIgnoreCase) &&
                actual.directory == expected.directory;
        }
        sealed class VanillaConflictWorkspace:List<VanillaRecoveryConflict>
        {
            internal string rootIdentity;
            internal MoveJournalWriter.JournalProof manifestProof;
        }
        string EnsureVanillaConflictRoot(ref string conflictRoot,VanillaConflictWorkspace conflicts)
        {
            if(conflictRoot==null)
            {
                string folder=Data.Under(Root,"recovery-conflicts");
                CcmSaveArchive.NoLinks(folder);
                Directory.CreateDirectory(Data.IoPath(folder));
                string candidate=Data.Under(folder,"vanilla-"+Guid.NewGuid().ToString("N"));
                string identity=Storage.TryCreateOwnedInstallDirectory(candidate);
                if(identity==null)throw new IOException("Recovery evidence directory already exists.");
                conflicts.rootIdentity=identity;conflictRoot=candidate;
            }
            Storage.RequireInstallDirectoryIdentity(conflictRoot,conflicts.rootIdentity);
            return conflictRoot;
        }
        void WriteVanillaConflictManifest(string conflictRoot,VanillaConflictWorkspace conflicts)
        {
            using(var pins=new VerifiedRecycle.ParentPins(Data.Under(conflictRoot,".guard")))
            {
                Storage.RequireInstallDirectoryIdentity(conflictRoot,conflicts.rootIdentity);
                string path=Data.Under(conflictRoot,"manifest.json");
                byte[] bytes=IdentityBytes(new{
                    schema=1,createdUtc=DateTime.UtcNow,kind="vanilla-ccm-recovery",
                    conflicts=conflicts.ToList()
                });
                PublishProtectedStateBytes(path,bytes,conflicts.manifestProof);
                var next=MoveJournalWriter.ReadProof(path);
                if(next.sha!=ImportBytesSha(bytes))throw new IOException("Recovery evidence manifest changed.");
                pins.Verify();Storage.RequireInstallDirectoryIdentity(conflictRoot,conflicts.rootIdentity);
                conflicts.manifestProof=next;
            }
        }
        void PreserveVanillaNode(string path, string role, OwnedFile expected,
            ref string conflictRoot, VanillaConflictWorkspace conflicts)
        {
            if (!ExistsNode(path)) return;
            var actual = Node(path, expected.path);
            string root = EnsureVanillaConflictRoot(ref conflictRoot,conflicts);
            string relative = String.IsNullOrWhiteSpace(expected.path) ? Path.GetFileName(path) : expected.path;
            string backup = Data.Under(root, "preserved\\" + role + "\\" + relative);
            if (ExistsNode(backup)) throw new IOException("기존 복구 백업을 덮어쓰지 않았습니다: " + backup);
            CheckLocks(path);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(backup)));
            if (Storage.SameVolume(path, backup))
                MoveDeploymentNode(path, backup, actual);
            else
            {
                CopyVerifiedRecoveryNode(path,backup,actual);
                VerifyNode(backup,actual);
                VerifyNode(path,actual);
                RetireVanillaNode(path,actual);
            }
            VerifyNode(backup, actual);
            conflicts.Add(new VanillaRecoveryConflict {
                role = role, originalPath = path, backupPath = backup,
                expectedSha256 = expected.hash, preservedSha256 = actual.hash,
                directory = actual.directory
            });
            WriteVanillaConflictManifest(root, conflicts);
        }
        bool TryRestoreFromCampaignPayload(Campaign version, string relative, OwnedFile expected, string staging)
        {
            if (version == null || version.files == null) return false;
            string payload = StoredPath(version, "payload");
            if (!Directory.Exists(Data.IoPath(payload))) return false;
            CheckRemovalTree(payload);
            var contained = version.files.Where(f =>
                String.Equals(Container(f.path), relative, StringComparison.OrdinalIgnoreCase)||
                (!expected.directory&&String.Equals(f.path,relative,StringComparison.OrdinalIgnoreCase))).ToList();
            if (contained.Count == 0) return false;
            if (ExistsNode(staging)) throw new IOException("복구 준비 파일이 이미 존재합니다: " + staging);
            string[] candidates = Data.FilesRecursively(payload, "*")
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!expected.directory)
            {
                var file = contained.FirstOrDefault(f => !f.directory &&
                    String.Equals(f.hash, expected.hash, StringComparison.OrdinalIgnoreCase));
                if (file == null) return false;
                string archived;
                try { archived = ArchivedActiveFile(payload, file, candidates, hashes); }
                catch (InvalidDataException) { return false; }
                CopyVerifiedRecoveryNode(archived,staging,expected);
                VerifyNode(staging,expected);
                return true;
            }
            // Resolve every archive member before creating any public
            // recovery path. A failed candidate must not erase another
            // process's files or leave a partial tree for the next candidate.
            var planned=new Dictionary<string,Tuple<string,OwnedFile>>(StringComparer.OrdinalIgnoreCase);
            foreach(var file in contained)
            {
                string suffix=file.path.Length>relative.Length
                    ? file.path.Substring(relative.Length).TrimStart('\\'):Path.GetFileName(file.path);
                if(String.IsNullOrEmpty(suffix))continue;
                if(file.directory||!RecoveryDigestValid(file)||file.hash==null)
                    throw new InvalidDataException("Invalid archived recovery member.");
                string destination=Data.Under(staging,suffix);
                if(planned.ContainsKey(destination))throw new InvalidDataException("Duplicate recovery member: "+suffix);
                string archived;
                try{archived=ArchivedActiveFile(payload,file,candidates,hashes);}
                catch(InvalidDataException){return false;}
                planned.Add(destination,Tuple.Create(archived,file));
            }
            if(Data.CheckedAttributes(staging).HasValue)throw new IOException("Recovery target already exists.");
            string preparation=staging+".prepare-"+Guid.NewGuid().ToString("N");
            using(var scope=new Storage.InstallWorkScope(preparation))
            {
                try
                {
                    foreach(var entry in planned)
                    {
                        string suffix=entry.Key.Substring(staging.TrimEnd('\\').Length+1);
                        string destination=Data.Under(preparation,suffix);
                        CopyOwnedPreparationFile(scope,entry.Value.Item1,destination,entry.Value.Item2.hash);
                    }
                    VerifyNode(preparation,expected);
                    PublishOwnedPreparation(scope,staging);
                    VerifyNode(staging,expected);
                    return true;
                }
                catch{CleanupOwnedPreparation(scope);throw;}
            }
        }
        bool TryRestoreStorageNode(OwnedFile node, string staging)
        {
            if (String.IsNullOrWhiteSpace(node.path) ||
                !node.path.StartsWith("packages\\", StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = node.path.Split('\\');
            if (parts.Length < 6 || !String.Equals(parts[2], "versions", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(parts[4], "deploy", StringComparison.OrdinalIgnoreCase)) return false;
            string relative = String.Join("\\", parts.Skip(5).ToArray());
            var version = FindVersion(parts[1], parts[3]);
            return version != null && TryRestoreFromCampaignPayload(version, relative, node, staging);
        }
        bool TryRestoreGameNode( VanillaCcmTransaction journal, OwnedFile node, string staging)
        {
            string vanillaBefore = Path.Combine(VanillaTransactionPath, "vanilla.before");
            if (journal.hadVanilla && File.Exists(vanillaBefore) &&
                (String.IsNullOrWhiteSpace(journal.vanillaBeforeSha256) ||
                 String.Equals(Data.Hash(vanillaBefore), journal.vanillaBeforeSha256, StringComparison.OrdinalIgnoreCase)))
            {
                VanillaCcmState before = null;
                try { before = Data.Read<VanillaCcmState>(vanillaBefore); }
                catch (Exception) { before = null; }
                if (before != null && (String.IsNullOrWhiteSpace(before.gameRoot) ||
                    String.Equals(Path.GetFullPath(before.gameRoot), Path.GetFullPath(journal.gameRoot), StringComparison.OrdinalIgnoreCase)))
                {
                    var references = (before.dependencies ?? new List<VanillaCcmDependency>())
                        .Concat(before.maps ?? new List<VanillaCcmDependency>());
                    foreach (var reference in references)
                    {
                        if (reference.node == null || reference.node.hash != node.hash ||
                            reference.node.directory != node.directory ||
                            !String.Equals(reference.node.path, node.path, StringComparison.OrdinalIgnoreCase)) continue;
                        var version = FindVersion(reference.campaign, reference.versionKey);
                        if (TryRestoreFromCampaignPayload(version, node.path, node, staging)) return true;
                    }
                }
            }
            string activeBefore = Path.Combine(VanillaTransactionPath, "active.before");
            if (journal.hadState && File.Exists(activeBefore) &&
                (String.IsNullOrWhiteSpace(journal.activeBeforeSha256) ||
                 String.Equals(Data.Hash(activeBefore), journal.activeBeforeSha256, StringComparison.OrdinalIgnoreCase)))
            {
                State before = null;
                try { before = Data.Read<State>(activeBefore); }
                catch (Exception) { before = null; }
                if (before != null && (String.IsNullOrWhiteSpace(before.gameRoot) ||
                    String.Equals(Path.GetFullPath(before.gameRoot), Path.GetFullPath(journal.gameRoot), StringComparison.OrdinalIgnoreCase)))
                {
                    if (!String.IsNullOrWhiteSpace(before.active) && !String.IsNullOrWhiteSpace(before.versionKey))
                    {
                        var version = FindVersion(before.active, before.versionKey);
                        if (TryRestoreFromCampaignPayload(version, node.path, node, staging)) return true;
                    }
                    foreach (var original in before.originals ?? new List<OwnedFile>())
                    {
                        if (!String.Equals(original.path, node.path, StringComparison.OrdinalIgnoreCase) ||
                            !String.Equals(original.hash, node.hash, StringComparison.OrdinalIgnoreCase) ||
                            original.directory != node.directory) continue;
                        string backup = OriginalPath(original);
                        if (!MatchesNode(backup, node)) continue;
                        CopyVerifiedRecoveryNode(backup,staging,node); VerifyNode(staging,node); return true;
                    }
                }
            }
            string originalsRoot = Path.Combine(Root, "originals-v2");
            if (Directory.Exists(originalsRoot))
                foreach (string group in Directory.GetDirectories(originalsRoot))
                {
                    string backup = Data.Under(group, node.path);
                    if (!MatchesNode(backup, node)) continue;
                    CopyVerifiedRecoveryNode(backup,staging,node); VerifyNode(staging,node); return true;
                }
            // A map/dependency may still be recoverable from another immutable
            // imported version even when its active-state record was interrupted.
            foreach (var campaign in All())
                foreach (var version in Versions(campaign.id))
                    if (TryRestoreFromCampaignPayload(version, node.path, node, staging)) return true;
            return false;
        }
        string CreateVanillaManualRecoveryBundle(VanillaCcmTransaction journal,
            string role, OwnedFile node, string target, string conflictRoot)
        {
            string bundle=Data.Under(Root,"recovery-manual-"+Guid.NewGuid().ToString("N"));
            string prepare=Data.Under(Root,".manual-evidence-"+Guid.NewGuid().ToString("N")+".prepare");
            using(var scope=new Storage.InstallWorkScope(prepare))
            {
            try
            {
            var inputs=new List<Tuple<string,string,OwnedFile>>();
            inputs.Add(Tuple.Create(VanillaTransactionPath,"vanilla-transaction",Node(VanillaTransactionPath,"vanilla-transaction")));
            if(inputs[0].Item3.hash==null)throw new IOException("Recovery transaction missing.");
            if(!String.IsNullOrWhiteSpace(conflictRoot)&&ExistsNode(conflictRoot))
                inputs.Add(Tuple.Create(conflictRoot,"preserved-conflicts",Node(conflictRoot,"preserved-conflicts")));
            if(ExistsNode(target))inputs.Add(Tuple.Create(target,"current-target",Node(target,"current-target")));
            foreach(var input in inputs)
            {
                if(input.Item3.directory)CheckRemovalTree(input.Item1);
                string destination=Data.Under(prepare,input.Item2);
                CopyOwnedPreparationTree(scope,input.Item1,destination);
                VerifyNode(destination,input.Item3);VerifyNode(input.Item1,input.Item3);
            }
            string instructions =
                "CASE20 CCM 수동 복구 자료\r\n\r\n" +
                "복구 대기 기록은 안전을 위해 원래 위치에 그대로 남아 있습니다.\r\n" +
                "게임 파일이나 보관 파일을 무작정 삭제하지 마세요.\r\n\r\n" +
                "구분: " + role + "\r\n" +
                "복원 대상: " + target + "\r\n" +
                "기대 SHA-256: " + (node.hash ??
                    (role.IndexOf("state", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "(구버전 저널에 해시가 없음 — 원본 상태 파일 내용을 별도 백업에서 확인해야 함)"
                        : "(파일이 없어야 함)")) + "\r\n\r\n" +
                "해당 파일을 이전 상태의 정상 원본으로 직접 복원한 뒤 격납고의 '실패한 전환 복구'를 다시 실행하세요.\r\n" +
                "복원 대상이 기대 SHA-256과 일치하면 손상된 임시 스냅샷을 사용하지 않고 복구를 완료합니다.\r\n" +
                "보존된 변경 파일은 preserved-conflicts 폴더에도 복사되어 있습니다.\r\n";
            WriteOwnedImportBytes(scope,Data.Under(prepare,"README-recovery.txt"),new System.Text.UTF8Encoding(false).GetBytes(instructions));
            WriteOwnedImportBytes(scope,Data.Under(prepare,"manifest.json"),IdentityBytes(new{
                schema=1,createdUtc=DateTime.UtcNow,role=role,
                target=target,expected=node,journal=journal
            }));
            foreach(var input in inputs)VerifyNode(input.Item1,input.Item3);
            PublishOwnedPreparation(scope,bundle);
            return bundle;
            }
            catch{CleanupOwnedPreparation(scope);throw;}
            }
        }
        void RestoreVanillaStateBackup(bool existed, string backupName, string target,
            string expectedHash, string role, ref string conflictRoot,
            VanillaConflictWorkspace conflicts, VanillaCcmTransaction journal)
        {
            if (!existed)
            {
                if (File.Exists(target))
                {
                    var current = Node(target, Path.GetFileName(target));
                    PreserveVanillaNode(target, role, current, ref conflictRoot, conflicts);
                }
                return;
            }
            string backup = Path.Combine(VanillaTransactionPath, backupName);
            if (!File.Exists(backup))
            {
                string bundle = CreateVanillaManualRecoveryBundle(journal, role, new OwnedFile {
                    path = Path.GetFileName(target), hash = expectedHash, directory = false
                }, target, conflictRoot);
                throw new VanillaRecoveryManualRequiredException(
                    "복구에 필요한 상태 스냅샷이 없습니다. 파일을 변경하지 않았습니다. 수동 복구 자료를 확인하세요: " + bundle,
                    target, bundle);
            }
            if (!String.IsNullOrWhiteSpace(expectedHash) &&
                !String.Equals(Data.Hash(backup), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                var snapshot = Node(backup, Path.GetFileName(target));
                PreserveVanillaNode(backup, role + "-snapshot", snapshot, ref conflictRoot, conflicts);
                var expected = new OwnedFile { path = Path.GetFileName(target), hash = expectedHash, directory = false };
                string bundle = CreateVanillaManualRecoveryBundle(journal, role, expected, target, conflictRoot);
                throw new VanillaRecoveryManualRequiredException(
                    "복구 상태 스냅샷의 SHA-256이 다릅니다. 현재 파일과 스냅샷을 보존했습니다. 수동 복구 자료: " + bundle,
                    target, bundle);
            }
            // Older journals do not contain state-file hashes. Deserialize and
            // validate the game-root identity before trusting those snapshots.
            // A hash-valid but malformed JSON snapshot is still untrusted: keep
            // it and the current target, then give the user a manual escape.
            try
            {
                if (String.Equals(backupName, "active.before", StringComparison.OrdinalIgnoreCase))
                {
                    var before = Data.Read<State>(backup);
                    if (before == null || before.gameRoot != null &&
                        !String.Equals(Path.GetFullPath(before.gameRoot), Path.GetFullPath(journal.gameRoot), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("이전 적용 상태 스냅샷의 게임 경로가 올바르지 않습니다.");
                }
                else
                {
                    var before = Data.Read<VanillaCcmState>(backup);
                    if (before == null || before.gameRoot != null &&
                        !String.Equals(Path.GetFullPath(before.gameRoot), Path.GetFullPath(journal.gameRoot), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("이전 CCM 상태 스냅샷의 게임 경로가 올바르지 않습니다.");
                }
            }
            catch (Exception error)
            {
                var snapshot = Node(backup, Path.GetFileName(target));
                PreserveVanillaNode(backup, role + "-invalid-snapshot", snapshot, ref conflictRoot, conflicts);
                var expected = new OwnedFile {
                    path = Path.GetFileName(target), hash = expectedHash, directory = false
                };
                string bundle = CreateVanillaManualRecoveryBundle(journal, role, expected, target, conflictRoot);
                throw new VanillaRecoveryManualRequiredException(
                    "복구 상태 스냅샷을 읽거나 검증하지 못했습니다. 현재 상태 파일은 덮어쓰지 않았습니다.\n" +
                    "세부 오류: " + error.Message + "\n수동 복구 자료: " + bundle, target, bundle);
            }
            if (File.Exists(target) && !String.Equals(Data.Hash(target), Data.Hash(backup), StringComparison.OrdinalIgnoreCase))
            {
                var current = Node(target, Path.GetFileName(target));
                PreserveVanillaNode(target, role + "-current", current, ref conflictRoot, conflicts);
            }
            var expectedState=new OwnedFile{path=Path.GetFileName(target),hash=Data.Hash(backup)};
            if(!MatchesNode(target,expectedState))
                CopyVerifiedRecoveryNode(backup,target,expectedState);
            if (!String.IsNullOrWhiteSpace(expectedHash) &&
                !String.Equals(Data.Hash(target), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("이전 상태 파일 복원 검증에 실패했습니다: " + target);
        }
        void RestoreVanillaNode(VanillaCcmTransaction journal, OwnedFile node, string role,
            string snapshot, string target, bool preserveCorrupt, ref string conflictRoot,
            VanillaConflictWorkspace conflicts, int index,System.Threading.CancellationToken stop)
        {
            bool snapshotMatches,targetMatches;
            var prior=currentRecoveryStop;
            try{
                currentRecoveryStop=stop;
                snapshotMatches=MatchesNode(snapshot,node);
                targetMatches=MatchesNode(target,node);
                stop.ThrowIfCancellationRequested();
            }finally{currentRecoveryStop=prior;}
            if (!snapshotMatches)
            {
                if (!preserveCorrupt) { VerifyNode(snapshot, node); return; }
                PreserveVanillaNode(snapshot, "corrupt-snapshot-" + role, node, ref conflictRoot, conflicts);
                if (targetMatches) return;
                if (node.hash == null)
                {
                    if (ExistsNode(target)) PreserveVanillaNode(target, "current-" + role, node,
                        ref conflictRoot, conflicts);
                    return;
                }
                string root = EnsureVanillaConflictRoot(ref conflictRoot,conflicts);
                string staging = Data.Under(root, "staging\\" + role + "-" + index.ToString("D4"));
                bool found = role == "storage"
                    ? TryRestoreStorageNode(node, staging)
                    : TryRestoreGameNode(journal, node, staging);
                if (!found)
                {
                    string bundle = CreateVanillaManualRecoveryBundle(journal, role, node, target, conflictRoot);
                    throw new VanillaRecoveryManualRequiredException(
                        "손상된 복구 스냅샷의 대체 원본을 찾지 못했습니다. 게임 파일은 덮어쓰지 않았습니다.\n" +
                        "복원 대상: " + target + "\n기대 SHA-256: " + node.hash +
                        "\n정상 원본을 직접 복원한 뒤 '실패한 전환 복구'를 다시 실행하세요.\n" +
                        "수동 복구 자료: " + bundle, target, bundle);
                }
                if (ExistsNode(target)) PreserveVanillaNode(target, "current-" + role, node,
                    ref conflictRoot, conflicts);
                CopyVerifiedRecoveryNode(staging,target,node); VerifyNode(target,node);
                return;
            }
            if (targetMatches) return;
            if (ExistsNode(target)) PreserveVanillaNode(target, "current-" + role, node,
                ref conflictRoot, conflicts);
            RestoreNode(snapshot, target, node);
            VerifyNode(target, node);
        }
        static void CopyVanillaEvidenceFile(string source,string destination,bool required)
        {
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            var expected=Node(source,Path.GetFileName(source));
            if(expected.hash==null)
            {
                if(required)throw new IOException("Recovery evidence source missing.");
                if(ExistsNode(destination))throw new IOException("Unexpected evidence file retained.");
                return;
            }
            if(expected.directory)throw new IOException("Recovery evidence source is not a file.");
            if(!ExistsNode(destination))CopyVerifiedRecoveryNode(source,destination,expected);
            // Do not adopt a foreign context merely because the name exists.
            if(!MatchesNode(destination,expected))throw new IOException("Recovery evidence destination differs; retained.");
            VerifyNode(source,expected);
        }
        void CopyVanillaRecoveryContext(string conflictRoot,string journalPath,VanillaConflictWorkspace conflicts)
        {
            if(conflicts.Count==0)return;
            using(var pins=new VerifiedRecycle.ParentPins(Data.Under(conflictRoot,".guard")))
            {
                Storage.RequireInstallDirectoryIdentity(conflictRoot,conflicts.rootIdentity);
                CopyVanillaEvidenceFile(journalPath,Data.Under(conflictRoot,"journal.json"),true);
                foreach(string name in new[]{"active.before","vanilla.before"})
                    CopyVanillaEvidenceFile(Data.Under(VanillaTransactionPath,name),Data.Under(conflictRoot,name),false);
                pins.Verify();Storage.RequireInstallDirectoryIdentity(conflictRoot,conflicts.rootIdentity);
                WriteVanillaConflictManifest(conflictRoot,conflicts);
            }
        }
        public void RecoverVanillaOperation()
        {
            RecoverVanillaOperation(false);
        }
        public string RecoverVanillaOperationPreservingChanges()
        {
            return RecoverVanillaOperation(true);
        }
        string RecoverVanillaOperation(bool preserveCorrupt,System.Threading.CancellationToken stop=default(System.Threading.CancellationToken))
        {
            using(CcmTransitionGate.Enter(Root,null,true))
            {
            LastVanillaRecoveryBackup = null;
            if (!HasPendingVanillaOperation) return null;
            string path = Path.Combine(VanillaTransactionPath, "journal.json");
            if (!File.Exists(path)) throw new InvalidDataException("CCM 전환 복구 기록을 읽을 수 없습니다.");
            string rootIdentity=Storage.InstallDirectoryIdentity(VanillaTransactionPath);
            var proof=MoveJournalWriter.ReadProof(path);
            string observedSha;
            var journal=ReadRecoveryRecord<VanillaCcmTransaction>(path,out observedSha);
            if(journal==null||observedSha!=proof.sha)throw new IOException("CCM recovery journal changed.");
            RequireVanillaRecord(rootIdentity,proof);
            if(journal.committed){FinishVanillaTransactionVerified(rootIdentity,proof);return null;}
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if (Directory.Exists(transaction))
                throw new InvalidOperationException("모드·맵 전환 복구를 먼저 완료해 주세요.");
            if (journal.game == null || journal.storage == null || String.IsNullOrWhiteSpace(journal.gameRoot) ||
                !Path.IsPathRooted(journal.gameRoot))
                throw new InvalidDataException("CCM 복구 대상 목록이 없습니다.");
            string gameRoot = Path.GetFullPath(journal.gameRoot);
            using(CcmTransitionGate.Enter(Root,gameRoot,true))
            {
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new DirectoryNotFoundException("중단된 CCM 전환의 원래 스타크래프트 II 폴더를 찾지 못했습니다. 게임 경로를 원래 위치로 복원한 뒤 다시 시도하세요: " + gameRoot);
            var gamePaths = journal.game.Select(node => node == null ? null : node.path).ToList();
            if (gamePaths.Any(String.IsNullOrWhiteSpace) || DistinctRoots(gamePaths).Count != gamePaths.Count)
                throw new InvalidDataException("CCM 복구 게임 파일 목록이 중복되거나 올바르지 않습니다.");
            foreach (var node in journal.game) Target(gameRoot, node.path);
            foreach (var node in journal.storage)
            {
                if (node == null || String.IsNullOrWhiteSpace(node.path))
                    throw new InvalidDataException("CCM 복구 보관 파일 목록이 올바르지 않습니다.");
                string normalized = node.path.Replace('/', '\\');
                string[] parts = normalized.Split('\\');
                if (parts.Length < 6 || !String.Equals(parts[0], "packages", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(parts[2], "versions", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(parts[4], "deploy", StringComparison.OrdinalIgnoreCase) ||
                    parts.Any(part => String.IsNullOrWhiteSpace(part) || part == "." || part == ".." || part.Contains(":")))
                    throw new InvalidDataException("CCM 복구 보관 경로가 잘못되었습니다.");
                Id(parts[1]); Id(parts[3]);
                Data.Under(Root, normalized);
            }
            // Preflight all known game/storage rollback targets before
            // preserving or replacing the first one. A future external ACL
            // change still relies on the existing recovery journal.
            string conflictRoot = null;
            var conflicts=new VanillaConflictWorkspace();
            var priorHashes=currentRecoveryHashes;
            using(var hashes=new CcmVerifiedMoveHashes())
            try{
            currentRecoveryHashes=hashes;
            int preflightIndex=0,preflightTotal=journal.game.Count+journal.storage.Count;
            foreach(var node in journal.game.Concat(journal.storage))
            {
                TransitionIoProgress.Mark("CCM 복구 대상 무결성 및 잠금 확인 중",preflightIndex++,preflightTotal,node.path);
                string target=preflightIndex<=journal.game.Count?Target(gameRoot,node.path):Data.Under(Root,node.path);
                stop.ThrowIfCancellationRequested();
                var prior=currentRecoveryStop;
                try{currentRecoveryStop=stop;if(MatchesNode(target,node))continue;}
                finally{currentRecoveryStop=prior;}
                CheckLocks(target);
                Storage.RequireTargetMutationAccess(target,node.hash!=null&&!node.directory,
                    node.hash!=null&&node.directory,Data.CheckedAttributes(target).HasValue);
            }
            RequireStateRestoreAccess(statePath,journal.hadState?journal.activeBeforeSha256:ActiveAbsent);
            RequireStateRestoreAccess(VanillaStateFile,journal.hadVanilla?journal.vanillaBeforeSha256:ActiveAbsent);
            int index = 0;
            using(var pins=new VerifiedRecycle.ParentPins(path))
            using(var locked=File.Open(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
            RequireVanillaRecord(rootIdentity,proof);
            foreach (var node in journal.game)
            {
                TransitionIoProgress.Mark("CCM 게임 파일 복구 중",index,preflightTotal,node.path);
                stop.ThrowIfCancellationRequested();
                Storage.RequireInstallDirectoryIdentity(VanillaTransactionPath,rootIdentity);
                string target = Target(journal.gameRoot, node.path);
                string snapshot = Data.Under(VanillaTransactionPath, "game\\" + node.path);
                RestoreVanillaNode(journal, node, "game", snapshot, target,
                    preserveCorrupt, ref conflictRoot, conflicts, index++,stop);
            }
            foreach (var node in journal.storage)
            {
                if (!node.path.StartsWith("packages\\", StringComparison.OrdinalIgnoreCase) ||
                    node.path.IndexOf("\\deploy\\", StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidDataException("CCM 복구 보관 경로가 잘못되었습니다.");
                TransitionIoProgress.Mark("CCM 보관 파일 복구 중",index,preflightTotal,node.path);
                stop.ThrowIfCancellationRequested();
                Storage.RequireInstallDirectoryIdentity(VanillaTransactionPath,rootIdentity);
                string target = Data.Under(Root, node.path);
                string snapshot = Data.Under(VanillaTransactionPath, "storage\\" + node.path);
                RestoreVanillaNode(journal, node, "storage", snapshot, target,
                    preserveCorrupt, ref conflictRoot, conflicts, index++,stop);
            }
            int verifyIndex=0;
            foreach (var node in journal.storage)
            {TransitionIoProgress.Mark("CCM 복구 결과 검증 중",verifyIndex++,preflightTotal,node.path);VerifyRecoveryNode(Data.Under(Root, node.path), node,stop);}
            foreach (var node in journal.game)
            {TransitionIoProgress.Mark("CCM 복구 결과 검증 중",verifyIndex++,preflightTotal,node.path);VerifyRecoveryNode(Target(journal.gameRoot, node.path), node,stop);}
            pins.Verify();
            stop.ThrowIfCancellationRequested();
            }
            }finally{currentRecoveryHashes=priorHashes;}
            RequireVanillaRecord(rootIdentity,proof);
            RestoreVanillaStateBackup(journal.hadState, "active.before", statePath,
                journal.activeBeforeSha256, "active-state", ref conflictRoot, conflicts, journal);
            RequireVanillaRecord(rootIdentity,proof);
            RestoreVanillaStateBackup(journal.hadVanilla, "vanilla.before", VanillaStateFile,
                journal.vanillaBeforeSha256, "vanilla-state", ref conflictRoot, conflicts, journal);
            if (conflicts.Count > 0)
            {
                CopyVanillaRecoveryContext(conflictRoot, path, conflicts);
                LastVanillaRecoveryBackup = conflictRoot;
            }
            // Unrecorded conflict workspace content is never recursively erased.
            RequireVanillaRecord(rootIdentity,proof);
            journal.activeSettledSha256=StateProofSha(OptionalStateProof(statePath));
            journal.vanillaSettledSha256=StateProofSha(OptionalStateProof(VanillaStateFile));
            journal.committed=true;
            proof=PublishVanillaRecord(rootIdentity,proof,journal);
            FinishVanillaTransactionVerified(rootIdentity,proof);
            return LastVanillaRecoveryBackup;
            }
            }
        }

        void ActivateManagedFromVanilla(Campaign candidate, string gameRoot
            , Action<WorkProgress> progress)
        {
            var vanilla = VanillaActive();
            var before = Current();
            if (!String.Equals(vanilla.gameRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("현재 CCM 방식의 게임 폴더와 다릅니다.");
            var selected = DeploymentFiles(candidate.files);
            foreach (var file in selected) VerifyNode(StoredPath(candidate, "deploy\\" + file.path), file);
            RequireVanillaRestoreAccess(vanilla);
            RequireVanillaMutationAccess(gameRoot,new string[0],selected);
            bool prepared = BankPlacement.IsFullyPrepared(Root,
                BankBackupDocumentsPath,
                before.active, candidate.id);
            RunVanillaOperation(gameRoot, VanillaAllPaths(vanilla).Concat(
                selected.Select(f => Container(f.path))), PackagePaths(candidate), delegate {
                if (vanilla.branches.Any(branch => branch.applyMode == CampaignApplyMode.CcmFull))
                    RestoreVanillaCcm(prepared ? candidate.id : null);
                else RestoreVanillaCcmCompatibility(prepared ? candidate.id : null);
                bool previousSkip = SkipBankSidecarsThisTransition;
                // The original from/to handoff has already been verified. Do
                // not reclassify it against the temporary empty game state.
                if (prepared) SkipBankSidecarsThisTransition = true;
                try { Transition(candidate, gameRoot, progress); }
                finally { SkipBankSidecarsThisTransition = previousSkip; }
                var applied = Current();
                applied.previousActive = before.active == candidate.id ? before.previousActive :
                    before.active ?? before.previousActive;
                PublishVanillaActiveState(applied);
            });
        }
        internal void RemoveVanillaCampaign(string id, string versionKey, bool allVersions)
        {
            if (!IsVanillaCcmActive) return;
            RequireVanillaIdle();
            var saved = VanillaActive();
            var removed = saved.branches.Where(branch => branch.campaign == id &&
                (allVersions || branch.versionKey == versionKey)).ToList();
            var removedMaps=saved.maps.Where(m=>m.campaign==id&&
                (allVersions||m.versionKey==versionKey)).ToList();
            if (removed.Count == 0 && removedMaps.Count == 0) return;
            RequireVanillaCcmSaveDocuments();
            if (Directory.Exists(transaction) || BankPlacement.HasPending(Root))
                throw new InvalidOperationException("이전 전환 복구 후 캠페인을 제거해 주세요.");
            RequireVanillaMutationAccess(saved.gameRoot,removedMaps.Select(m=>m.node.path),null);
            foreach(var branch in removed)CaptureCcmSaves(branch.campaign,branch.versionKey);
            RunVanillaOperation(saved.gameRoot,
                removedMaps.Select(m=>m.node.path),
                new string[0], delegate {
                    VerifyVanillaMaps(saved.gameRoot,removedMaps);
                    RemoveVanillaMaps(saved.gameRoot,removedMaps);
                    foreach(var map in removedMaps)saved.maps.Remove(map);
                    foreach (var branch in removed)
                    {
                        saved.branches.Remove(branch);
                        saved.installedVersions.Remove(branch.campaign + "/" + branch.versionKey);
                    }
                    // Original CCM removes the selected campaign maps only.
                    // Its global Mods may still be used by another branch.
                    var old = Current();
                    if (removed.Any(branch => branch.campaign == old.active &&
                        branch.versionKey == old.versionKey))
                    {
                        var remaining = saved.branches.LastOrDefault();
                        var package = remaining == null ? null :
                            FindVersion(remaining.campaign, remaining.versionKey);
                        PublishVanillaActiveState(new State {
                            active = remaining == null ? null : remaining.campaign,
                            versionKey = remaining == null ? null : remaining.versionKey,
                            applyMode = remaining == null ? null :
                                (CampaignApplyMode.Valid(remaining.applyMode) ? remaining.applyMode : CampaignApplyMode.Ccm),
                            previousActive = old.active, gameRoot = saved.gameRoot,
                            originals = old.originals,
                            files = package == null ? new List<OwnedFile>() :
                                DeploymentFiles(package.files).Where(f => !VanillaMod(f.path)).ToList()
                        });
                    }
                    PublishVanillaMetadata(saved);
                });
        }
        internal void ValidateVanillaCandidate(string id, string gameRoot, string versionKey,
            IEnumerable<string> dependencyCampaignIds=null,bool applying=false)
        {
            RequireVanillaIdle();
            var candidate = FindVersion(id, versionKey);
            if (candidate == null || !CampaignApplyMode.ForCcm(candidate))
                throw new InvalidOperationException("설치된 CCM 캠페인을 선택하세요.");
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new DirectoryNotFoundException("게임 폴더를 확인해 주세요.");
            var current = Current();
            if (current.active != null && !String.Equals(current.gameRoot,
                Path.GetFullPath(gameRoot), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("현재 적용 게임 폴더와 다릅니다.");
            var existing=VanillaActive();
            foreach(var dependencyPackage in VanillaDependencyPackages(candidate,dependencyCampaignIds))
                PreflightVanilla(dependencyPackage,gameRoot,
                    DeploymentFiles(dependencyPackage.files).Where(f=>dependencyPackage.id==candidate.id||VanillaMod(f.path)).ToList(),existing,current,applying);
        }
    }
}
