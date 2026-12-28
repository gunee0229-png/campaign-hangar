using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    // Original SC2CCM map/mod model: clear the selected campaign branch and
    // copy the selected archive content in place. Bank handling is a separate
    // safety handoff: verified registered Banks are restored to their original
    // Accounts\\...\\Banks folders without routine full-account ZIP backups.
    // Reference: 7thAce/GiantGrantGames SC2CCM, CCM/FormMain.cs (MIT).
    //
    // The small local record below is Hangar bookkeeping, not an extra
    // "safe mode": it keeps right-click selections, current version display,
    // updates, and raw->managed mode transitions coherent.
    public sealed class VanillaCcmBranch
    {
        public string slot { get; set; }
        public string campaign { get; set; }
        public string versionKey { get; set; }
        public string applyMode { get; set; }
        public List<string> copied { get; set; }
    }
    public sealed class VanillaCcmState
    {
        public int schema { get; set; }
        public string gameRoot { get; set; }
        public List<VanillaCcmBranch> branches { get; set; }
        public List<VanillaCcmDependency> dependencies { get; set; }
        public List<VanillaCcmDependency> maps { get; set; }
        public List<string> installedVersions { get; set; }
        public List<OwnedFile> preservedMods { get; set; }
        public VanillaCcmState()
        {
            branches = new List<VanillaCcmBranch>();
            dependencies = new List<VanillaCcmDependency>();
            maps = new List<VanillaCcmDependency>();
            installedVersions = new List<string>();
            preservedMods = new List<OwnedFile>();
        }
    }
    public sealed partial class Library
    {
        string VanillaStateFile { get { return Path.Combine(Root, "vanilla-ccm-active.json"); } }
        // Every raw CCM path must pin the same Documents tree used by the
        // Save archive before it can mutate Maps/Mods or Bank custody. The
        // normal Hangar UI sets this to the user's Documents; isolated QA
        // sets it to a private fixture tree. Missing/linked roots fail closed.
        internal void RequireVanillaCcmSaveDocuments()
        {
            if(String.IsNullOrWhiteSpace(CcmSaveDocuments)||
                !Directory.Exists(CcmSaveDocuments))
                throw new IOException("CCM 적용·해제 전 Documents/Save 원본 경로를 확인할 수 없습니다. 물리 파일을 변경하지 않고 중단했습니다.");
            CcmSaveArchive.NoLinks(CcmSaveDocuments);
        }
        public bool IsVanillaCcmActive { get { return File.Exists(VanillaStateFile); } }
        public VanillaCcmState VanillaActive()
        {
            var active = File.Exists(VanillaStateFile)
                ? Data.Read<VanillaCcmState>(VanillaStateFile) : new VanillaCcmState();
            if (active.branches == null) active.branches = new List<VanillaCcmBranch>();
            if (active.dependencies == null) active.dependencies = new List<VanillaCcmDependency>();
            if (active.maps == null) active.maps = new List<VanillaCcmDependency>();
            if (active.installedVersions == null) active.installedVersions = new List<string>();
            if(active.preservedMods==null)active.preservedMods=new List<OwnedFile>();
            if (active.schema < 2)
            {
                // Upgrade v96 bookkeeping in memory. The last installed
                // branch owns a shared dependency, as in upstream CCM.
                foreach (var branch in active.branches)
                {
                    var package = FindVersion(branch.campaign, branch.versionKey);
                    if (package == null) throw new InvalidDataException("기존 CCM 보관 버전을 찾을 수 없습니다.");
                    foreach (var relative in (branch.copied ?? new List<string>())
                        .Where(VanillaMod).Select(Container).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        active.dependencies.RemoveAll(d => String.Equals(d.node.path, relative,
                            StringComparison.OrdinalIgnoreCase));
                        active.dependencies.Add(new VanillaCcmDependency {
                            campaign = branch.campaign, versionKey = branch.versionKey,
                            node = Node(StoredPath(package, "deploy\\" + relative), relative)
                        });
                    }
                    active.installedVersions.Add(branch.campaign + "/" + branch.versionKey);
                }
                active.schema = 2;
            }
            if (active.schema < 3)
            {
                foreach (var branch in active.branches)
                {
                    var package = FindVersion(branch.campaign, branch.versionKey);
                    if (package == null) throw new InvalidDataException("기존 CCM 보관 버전을 찾을 수 없습니다.");
                    foreach (var file in DeploymentFiles(package.files).Where(f => !VanillaMod(f.path)))
                        if ((branch.copied ?? new List<string>()).Contains(file.path,StringComparer.OrdinalIgnoreCase))
                            active.maps.Add(new VanillaCcmDependency {
                                campaign=branch.campaign,versionKey=branch.versionKey,node=file
                            });
                }
                active.schema = 3;
            }
            return active;
        }
        public bool IsVanillaCcmApplied(Campaign campaign)
        {
            if (campaign == null || !IsVanillaCcmActive) return false;
            return VanillaActive().branches.Any(branch =>
                branch.campaign == campaign.id && branch.versionKey == campaign.versionKey);
        }
        public bool IsVanillaCcmFullActive
        {
            get { return IsVanillaCcmActive && VanillaActive().branches.Any(branch =>
                branch.applyMode == CampaignApplyMode.CcmFull); }
        }
        public string VanillaApplyMode(Campaign campaign)
        {
            if (campaign == null || !IsVanillaCcmActive) return null;
            var branch = VanillaActive().branches.FirstOrDefault(item =>
                String.Equals(item.campaign,campaign.id,StringComparison.OrdinalIgnoreCase) &&
                String.Equals(item.versionKey,campaign.versionKey,StringComparison.OrdinalIgnoreCase));
            // Branches written by the deployed version predate applyMode and
            // are therefore the original CCM+Hangar compatibility selection.
            return branch == null ? null :
                CampaignApplyMode.Valid(branch.applyMode) ? branch.applyMode : CampaignApplyMode.Ccm;
        }
        // A saved family preference or surviving raw branch is not proof that
        // its map and shared Mods still contain the selected release's bytes.
        // Other families can legitimately replace same-named dependencies.
        // Refuse launching such a branch until it has been safely re-applied.
        internal bool VanillaBranchPhysicallyReady(Campaign campaign,string gameRoot,
            bool insideOwnedTransition=false)
        {return VanillaBranchPhysicallyReady(campaign,gameRoot,insideOwnedTransition,null);}
        internal bool VanillaBranchPhysicallyReady(Campaign campaign,string gameRoot,
            bool insideOwnedTransition,Func<string,string> verifiedHash)
        {
            if(campaign==null||String.IsNullOrWhiteSpace(gameRoot)||
                !IsVanillaCcmActive||
                (HasPendingVanillaOperation&&!insideOwnedTransition))return false;
            try
            {
                var active=VanillaActive();
                if(!String.Equals(active.gameRoot,Path.GetFullPath(gameRoot),
                    StringComparison.OrdinalIgnoreCase))return false;
                if(!active.branches.Any(b=>b.campaign==campaign.id&&
                    b.versionKey==campaign.versionKey&&b.slot==campaign.slot))return false;
                foreach(var file in DeploymentFiles(campaign.files))
                {
                    string path=Target(gameRoot,file.path);
                    if(!File.Exists(Data.IoPath(path))&&!Directory.Exists(Data.IoPath(path)))
                        return false;
                    VerifyNode(path,file,null,verifiedHash);
                    if(!VanillaMod(file.path)&&!active.maps.Any(m=>
                        m.campaign==campaign.id&&m.versionKey==campaign.versionKey&&
                        String.Equals(m.node.path,file.path,StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            }
            catch(IOException){return false;}
            catch(InvalidDataException){return false;}
            catch(InvalidOperationException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        List<Campaign> VanillaDependencyPackages(Campaign selected,
            IEnumerable<string> dependencyCampaignIds=null)
        {
            // Normal full-CCM application reads and deploys only the selected
            // archive, regardless of how many installed campaigns use CCM.
            // Explicit dependency IDs are reserved for verified required input;
            // do not enumerate All(), even to filter unrelated packages later.
            var packages=new Dictionary<string,Campaign>(StringComparer.OrdinalIgnoreCase);
            foreach(string id in (dependencyCampaignIds??new[]{selected.id})
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if(String.Equals(id,selected.id,StringComparison.OrdinalIgnoreCase))continue;
                var dependency=Installed(id);
                if(dependency==null||!CampaignApplyMode.ForCcm(dependency))
                    throw new IOException("필요한 의존 캠페인의 설치 자료가 없습니다: "+id);
                packages[id]=dependency;
            }
            packages[selected.id]=selected;
            // Safety override of upstream folder order: the selected branch
            // must own its same-named Mod at the end of the switch. Earlier
            // branches might require a reapply before they can run again.
            return packages.Values.Where(c=>c.id!=selected.id)
                .OrderBy(c=>c.id,StringComparer.OrdinalIgnoreCase)
                .Concat(new[]{selected}).ToList();
        }

        static string VanillaModPlanKey(Campaign package,string relative)
        {return package.id+"/"+package.versionKey+"/"+relative;}
        Dictionary<string,OwnedFile> PlanVanillaModWrites(List<Campaign> packages,
            VanillaCcmState existing,string gameRoot,out List<string> writes,Action<WorkProgress> progress)
        {
            writes=new List<string>();
            var nodes=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            var owners=existing.dependencies.ToDictionary(d=>d.node.path,d=>d.node,StringComparer.OrdinalIgnoreCase);
            var installed=new HashSet<string>(existing.installedVersions,StringComparer.OrdinalIgnoreCase);
            var created=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var managed=Current();
            foreach(var package in packages)
            {
                bool previouslyInstalled=installed.Contains(package.id+"/"+package.versionKey);
                foreach(string relative in DeploymentFiles(package.files).Where(f=>VanillaMod(f.path))
                    .Select(f=>Container(f.path)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if(progress!=null)progress(new WorkProgress("변경할 모드 확인 중 · "+Path.GetFileName(relative)));
                    var node=Node(VanillaSource(package,relative,managed),relative);
                    nodes.Add(VanillaModPlanKey(package,relative),node);
                    OwnedFile owner;
                    bool reuse=previouslyInstalled&&owners.TryGetValue(relative,out owner)&&
                        owner.hash==node.hash&&owner.directory==node.directory&&
                        (created.Contains(relative)||ExistsNode(Target(gameRoot,relative)));
                    if(!reuse)
                    {
                        writes.Add(relative);owners[relative]=node;created.Add(relative);
                    }
                }
                installed.Add(package.id+"/"+package.versionKey);
            }
            writes=writes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return nodes;
        }

        static bool PreserveOriginalCcmDirectory(string directory)
        {
            // Exact upstream clearDir predicate, including descendants of the
            // three campaign branches and the voidprologue prefix.
            return directory.Contains(@"Campaign\swarm") ||
                directory.Contains(@"Campaign\void") || directory.Contains(@"Campaign\nova");
        }
        // Calculate the expected post-RestoreBase tree from the already
        // verified rollback snapshot and recorded original containers, not
        // from whatever currently happens to occupy the live path.
        OwnedFile ProjectVanillaBranchNode(string snapshot,string relative,Dictionary<string,OwnedFile> replacements)
        {
            OwnedFile replacement;
            if(replacements.TryGetValue(relative,out replacement))return replacement;
            var descendants=replacements.Keys.Where(p=>WithinCcmDirectory(p,relative)).ToList();
            if(descendants.Count==0)return Node(snapshot,relative);
            var attr=Data.CheckedAttributes(snapshot);
            if(attr.HasValue&&(attr.Value&FileAttributes.Directory)==0)
                throw new IOException("CCM branch snapshot shape conflicts with managed originals.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(attr.HasValue)foreach(string entry in Data.Entries(snapshot))names.Add(Path.GetFileName(entry));
            foreach(string path in descendants)names.Add(path.Substring(relative.Length+1).Split('\\')[0]);
            var entries=new List<string>();
            foreach(string name in names.OrderBy(n=>n,StringComparer.OrdinalIgnoreCase))
            {
                var child=ProjectVanillaBranchNode(Data.Under(snapshot,name),relative+"\\"+name,replacements);
                if(child.hash!=null)entries.Add((child.directory?"D:":"F:")+name.ToLowerInvariant()+":"+child.hash);
            }
            // Ordinary restore keeps existing parent directories.
            if(!attr.HasValue&&entries.Count==0)return new OwnedFile{path=relative};
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return new OwnedFile{path=relative,directory=true,hash=BitConverter.ToString(
                    sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(String.Join("\n",entries)))).Replace("-","").ToLowerInvariant()};
        }
        Dictionary<string,OwnedFile> PlanVanillaBranchClear(string gameRoot,string slot,State initial,bool restoreManaged)
        {
            RequireVanillaRecord(vanillaTrackedRootIdentity,vanillaTrackedJournalProof);
            if(vanillaTrackedTransaction==null||!String.Equals(vanillaTrackedTransaction.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("CCM branch cleanup is outside the recorded transaction.");
            string relative=CampaignPath(slot);
            var plan=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            var replacements=new Dictionary<string,OwnedFile>(StringComparer.OrdinalIgnoreCase);
            if(restoreManaged)
            {
                var managed=(initial.managed??new List<OwnedFile>()).Select(n=>n.path).Concat(
                    (initial.files??new List<OwnedFile>()).Select(n=>Container(n.path))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach(var n in initial.originals??new List<OwnedFile>())
                    if(WithinCcmDirectory(n.path,relative)&&managed.Any(p=>String.Equals(p,n.path,StringComparison.OrdinalIgnoreCase)||WithinCcmDirectory(n.path,p)))
                        replacements.Add(n.path,n);
            }
            var roots=vanillaTrackedTransaction.game.Where(n=>WithinCcmDirectory(n.path,relative)&&
                n.path.Substring(relative.Length+1).IndexOf('\\')<0).ToDictionary(n=>n.path,StringComparer.OrdinalIgnoreCase);
            var names=new HashSet<string>(roots.Keys,StringComparer.OrdinalIgnoreCase);
            foreach(string p in replacements.Keys)names.Add(relative+"\\"+p.Substring(relative.Length+1).Split('\\')[0]);
            foreach(string p in names)
            {
                string snapshot=Data.Under(VanillaTransactionPath,"game\\"+p);
                OwnedFile prior;
                if(!roots.TryGetValue(p,out prior))
                {
                    // Managed descendants of a protected sibling (swarm, void,
                    // voidprologue, nova) can create a snapshot container even
                    // though the directory itself is never a clear target.
                    // Only skip that synthetic parent. A live file will still
                    // be rejected by the complete clear-set preflight below.
                    var attr=Data.CheckedAttributes(snapshot);
                    if(attr.HasValue&&(attr.Value&FileAttributes.Directory)!=0&&
                        PreserveOriginalCcmDirectory(p)&&replacements.Keys.Any(k=>WithinCcmDirectory(k,p)))continue;
                    prior=new OwnedFile{path=p};
                }
                VerifyNode(snapshot,prior);
                var next=ProjectVanillaBranchNode(snapshot,p,replacements);
                plan.Add(p,next);
            }
            RequireVanillaRecord(vanillaTrackedRootIdentity,vanillaTrackedJournalProof);
            return plan;
        }
        void ClearVanillaBranch(string gameRoot,string slot,Dictionary<string,OwnedFile> plan)
        {
            RequireVanillaRecord(vanillaTrackedRootIdentity,vanillaTrackedJournalProof);
            string relative=CampaignPath(slot),branch=Data.Under(gameRoot,relative);
            CcmSaveArchive.NoLinks(branch);
            Directory.CreateDirectory(Data.IoPath(branch));
            var entries=Data.Entries(branch).Select(Data.DisplayPath).ToList();
            // Preflight the entire clear set before retiring any entry.
            var retire=new List<OwnedFile>();
            foreach(string path in entries)
            {
                var attr=Data.CheckedAttributes(path);
                if(!attr.HasValue)continue;
                bool directory=(attr.Value&FileAttributes.Directory)!=0;
                if(directory?PreserveOriginalCcmDirectory(path):
                    String.Equals(Path.GetExtension(path),".md",StringComparison.OrdinalIgnoreCase))continue;
                string rel=relative+"\\"+Path.GetFileName(path);
                OwnedFile expected;
                if(!plan.TryGetValue(rel,out expected)||expected.hash==null)
                    throw new IOException("Unrecorded CCM branch entry; retained: "+rel);
                VerifyNode(path,expected);retire.Add(expected);
            }
            foreach(var expected in retire)
            {
                RequireVanillaRecord(vanillaTrackedRootIdentity,vanillaTrackedJournalProof);
                RetireVanillaNode(Target(gameRoot,expected.path),expected);
            }
        }
        static string RecordedVanillaMapShape(string root,List<OwnedFile> files)
        {
            var exact=files.Where(f=>String.Equals(f.path,root,StringComparison.OrdinalIgnoreCase)).ToList();
            var children=files.Where(f=>WithinCcmDirectory(f.path,root)).ToList();
            if(exact.Count!=0)
            {
                if(exact.Count!=1||children.Count!=0||exact[0].hash==null)return null;
                return ShapeHash(exact[0]);
            }
            if(children.Count==0)return null;
            var rows=new List<string>();
            foreach(var group in children.GroupBy(f=>f.path.Substring(root.Length+1).Split('\\')[0],
                StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase))
            {
                string shape=RecordedVanillaMapShape(root+"\\"+group.Key,group.ToList());
                if(shape==null)return null;
                bool dir=shape.StartsWith("dir:",StringComparison.Ordinal);
                rows.Add((dir?"D:":"F:")+group.Key.ToLowerInvariant()+":"+(dir?shape.Substring(4):shape));
            }
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return "dir:"+BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    String.Join("\n",rows)))).Replace("-","").ToLowerInvariant();
        }
        void RetainForeignVanillaBranchSnapshots(Dictionary<string,OwnedFile> plan,State initial,VanillaCcmState active)
        {
            RequireVanillaRecord(vanillaTrackedRootIdentity,vanillaTrackedJournalProof);
            var maps=(active.maps??new List<VanillaCcmDependency>()).Where(d=>d.node!=null).Select(d=>d.node).ToList();
            foreach(var snapshot in vanillaTrackedTransaction.game)
            {
                OwnedFile clearing;
                if(snapshot.hash==null||!plan.TryGetValue(snapshot.path,out clearing)||clearing.hash==null)continue;
                if(clearing.directory?PreserveOriginalCcmDirectory(Target(vanillaTrackedTransaction.gameRoot,clearing.path)):
                    String.Equals(Path.GetExtension(clearing.path),".md",StringComparison.OrdinalIgnoreCase))continue;
                bool managed=(initial.managed??new List<OwnedFile>()).Any(n=>String.Equals(n.path,snapshot.path,StringComparison.OrdinalIgnoreCase)&&
                    ShapeHash(n)==ShapeHash(snapshot));
                if(managed||RecordedVanillaMapShape(snapshot.path,maps)==ShapeHash(snapshot))continue;
                VerifyNode(Data.Under(VanillaTransactionPath,"game\\"+snapshot.path),snapshot);
                if(vanillaTrackedTransaction.retainedForeignGamePaths==null)
                    vanillaTrackedTransaction.retainedForeignGamePaths=new List<string>();
                vanillaTrackedTransaction.retainedForeignGamePaths.Add(snapshot.path);
            }
        }
        // Raw CCM map/mod deployment follows the upstream clear-and-copy path.
        // Registered Bank restoration is handled by its separate no-full-ZIP
        // transaction before this preflight; these checks still refuse an
        // unrelated pending journal, a foreign Mod or a corrupt stored source.

        // Approval is scoped to one activation and exact foreign Mod roots.
        // The permanent receipt is separate from the transient rollback journal.
        List<OwnedFile> approvedForeignMods;
        MoveJournalWriter.JournalProof foreignManifestProof;
        HashSet<string> replacedForeignMods;
        public string LastForeignModBackup { get; private set; }
        internal string[] PreviewForeignVanillaMods(string id,string gameRoot,string versionKey,
            IEnumerable<string> dependencyIds=null)
        {
            RequireVanillaIdle();
            var candidate=FindVersion(id,versionKey);
            if(candidate==null||!CampaignApplyMode.ForCcm(candidate))
                throw new InvalidOperationException("설치된 CCM 캠페인을 선택하세요.");
            var state=Current();var active=VanillaActive();
            return VanillaDependencyPackages(candidate,dependencyIds)
                .SelectMany(c=>DeploymentFiles(c.files)).Select(f=>Container(f.path))
                .Where(VanillaMod).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p=>ForeignVanillaMod(p,gameRoot,active,state))
                .OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        bool ForeignVanillaMod(string relative,string gameRoot,VanillaCcmState existing,State managed)
        {
            if(!ExistsNode(Target(gameRoot,relative)))return false;
            if(existing.dependencies.Any(d=>String.Equals(d.node.path,relative,StringComparison.OrdinalIgnoreCase)))return false;
            return !(!IsVanillaCcmActive&&managed.active!=null&&
                (managed.managed??new List<OwnedFile>()).Any(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase))&&
                (managed.originals??new List<OwnedFile>()).Any(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase)&&n.hash==null));
        }
        void PrepareForeignVanillaMods(Campaign candidate,string gameRoot,IEnumerable<string> dependencies,
            IEnumerable<string> approved,Action<WorkProgress> progress=null)
        {
            approvedForeignMods=null;replacedForeignMods=null;LastForeignModBackup=null;foreignManifestProof=null;
            var requested=new HashSet<string>(approved??new string[0],StringComparer.OrdinalIgnoreCase);
            if(requested.Count==0)return;
            var conflicts=PreviewForeignVanillaMods(candidate.id,gameRoot,candidate.versionKey,dependencies);
            if(conflicts.Any(p=>!requested.Contains(p)))
                throw new IOException("확인 후 충돌 모드가 추가됐습니다. 원본은 변경하지 않았습니다. 적용을 다시 눌러 새 목록을 확인해 주세요.");
            // A stale approval never authorizes an arbitrary path or another target.
            if(requested.Except(conflicts,StringComparer.OrdinalIgnoreCase).Any())
                throw new IOException("충돌 목록이 바뀌었습니다. 원본은 변경하지 않았습니다. 적용을 다시 눌러 확인해 주세요.");
            string bundle=Data.Under(Root,"user-mod-backups\\"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Data.IoPath(bundle));LastForeignModBackup=bundle;
            var records=new List<OwnedFile>();
            string manifest=Path.Combine(bundle,"manifest.json");
            var proof=Library.WriteBoundJson(manifest,new {schema=1,complete=false,gameRoot=gameRoot,campaign=candidate.id,files=records},null);
            var initial=Current();
            int preservedCount=0;
            foreach(var relative in conflicts)
            {
                if(progress!=null)progress(new WorkProgress("기존 모드 보존·검증 중 · "+Path.GetFileName(relative)+"",preservedCount,conflicts.Length));
                string current=Target(gameRoot,relative);CheckLocks(current);
                var observed=Node(current,relative);
                var original=(initial.originals??new List<OwnedFile>()).FirstOrDefault(n=>
                    String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase)&&n.hash!=null);
                bool restoredByManaged=!IsVanillaCcmActive&&initial.active!=null&&
                    (initial.managed??new List<OwnedFile>()).Any(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                var expected=restoredByManaged&&original!=null?original:observed;
                string source=restoredByManaged&&original!=null?OriginalPath(original):current;
                string preserved;
                // Reuse an immutable, verified original if it already contains
                // the exact bytes. Never reuse based on the file name alone.
                if(original!=null&&original.hash==expected.hash&&original.directory==expected.directory)
                {preserved=OriginalPath(original);VerifyNode(preserved,expected);}
                else
                {
                    preserved=Data.Under(bundle,"files\\"+relative);
                    CopyVerifiedRecoveryNode(source,preserved,expected);VerifyNode(preserved,expected);
                }
                VerifyNode(source,expected);VerifyNode(current,observed);
                preservedCount++;
                records.Add(new OwnedFile {path=relative,hash=expected.hash,directory=expected.directory,
                    backup=preserved.Substring(Root.TrimEnd('\\').Length+1)});
                proof=Library.WriteBoundJson(manifest,new {schema=1,complete=false,gameRoot=gameRoot,campaign=candidate.id,files=records},proof);
            }
            if(progress!=null)progress(new WorkProgress("기존 모드 보존·검증 완료",conflicts.Length,conflicts.Length));
            foreignManifestProof=Library.WriteBoundJson(manifest,new {schema=1,complete=true,gameRoot=gameRoot,campaign=candidate.id,files=records},proof);
            approvedForeignMods=records;replacedForeignMods=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        bool ApprovedForeignVanillaMod(string relative)
        {return approvedForeignMods!=null&&approvedForeignMods.Any(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));}
        void VerifyForeignVanillaReplacement(string relative,string destination)
        {
            if(!ApprovedForeignVanillaMod(relative)||replacedForeignMods.Contains(relative))return;
            Library.RequireOptionalStateProof(Path.Combine(LastForeignModBackup,"manifest.json"),foreignManifestProof);
            var original=approvedForeignMods.First(n=>String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
            VerifyNode(OriginalPath(original),original);
            VerifyNode(destination,original); // external changes after consent fail closed
            replacedForeignMods.Add(relative);
        }
        void RememberForeignVanillaMods(VanillaCcmState active)
        {
            if(approvedForeignMods!=null&&approvedForeignMods.Count>0)
                Library.RequireOptionalStateProof(Path.Combine(LastForeignModBackup,"manifest.json"),foreignManifestProof);
            foreach(var original in approvedForeignMods??new List<OwnedFile>())
                if(!active.preservedMods.Any(n=>String.Equals(n.path,original.path,StringComparison.OrdinalIgnoreCase)))
                    active.preservedMods.Add(original);
        }
        void RestoreForeignVanillaMods(VanillaCcmState saved,string gameRoot)
        {
            // Caller has already verified owned dependencies and holds the
            // rollback journal, so a failed restore is recoverable as one unit.
            foreach(var original in saved.preservedMods??new List<OwnedFile>())
            {VerifyNode(OriginalPath(original),original);RestoreNode(OriginalPath(original),Target(gameRoot,original.path),original);}
        }

        void PreflightVanilla(Campaign candidate, string gameRoot,
            List<OwnedFile> files, VanillaCcmState existing, State managed,bool applying)
        {
            RequireVanillaIdle();
            if (Directory.Exists(transaction) || BankPlacement.HasPending(Root) && !BankSidecarsPaused)
                throw new InvalidOperationException(
                    "복구가 필요한 이전 작업이 있습니다. 원래 설치 상태를 먼저 확인해 주세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            foreach (var file in files)
            {
                Target(gameRoot, file.path);
                VerifyNode(VanillaSource(candidate, file.path, managed), file);
            }
            var alreadyOwned = new HashSet<string>(existing.dependencies.Select(d => d.node.path),
                StringComparer.OrdinalIgnoreCase);
            foreach (string mod in files.Select(f => Container(f.path))
                .Where(p => p.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string current = Data.Under(gameRoot, mod);
                var dependency = existing.dependencies.FirstOrDefault(d =>
                    String.Equals(d.node.path, mod, StringComparison.OrdinalIgnoreCase));
                if (dependency != null && (File.Exists(current) || Directory.Exists(current)))
                {
                    if(applying&&String.Equals(existing.gameRoot,gameRoot,StringComparison.OrdinalIgnoreCase))
                        VerifyOrPreserveVanilla(gameRoot,dependency.node);
                    else VerifyNode(current, dependency.node);
                }
                // Managed Hangar deployments are removed by RestoreBase before
                // raw CCM copy. Permit that transition only when the protected
                // snapshot says the slot was originally empty; if a real user
                // Mod would be restored there, refuse to overwrite it.
                bool transientManaged = !IsVanillaCcmActive && managed.active != null &&
                    (managed.managed ?? new List<OwnedFile>()).Any(x =>
                        String.Equals(x.path, mod, StringComparison.OrdinalIgnoreCase)) &&
                    (managed.originals ?? new List<OwnedFile>()).Any(x =>
                        String.Equals(x.path, mod, StringComparison.OrdinalIgnoreCase) &&
                        x.hash == null);
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    !alreadyOwned.Contains(mod) && !transientManaged && !ApprovedForeignVanillaMod(mod))
                    throw new InvalidOperationException(
                        "기존 사용자 모드와 설치 위치가 겹칩니다. 모드·맵 충돌방지 방식에서 설치하거나 " +
                        "적용을 다시 눌러 기존 모드 백업 후 적용을 선택해 주세요. 파일은 변경하지 않았습니다. ("+mod+")");
            }
        }
        internal BankSwitchPreview PreviewVanillaCcmBanks(string gameRoot,
            bool approvedConflicts=false)
        {
            gameRoot=Path.GetFullPath(gameRoot);
            if(!File.Exists(Path.Combine(gameRoot,"StarCraft II.exe")))
                throw new DirectoryNotFoundException("StarCraft II.exe가 있는 게임 폴더를 선택하세요.");
            RequireVanillaIdle();
            if(Directory.Exists(transaction)||BankPlacement.HasPending(Root))
                throw new InvalidOperationException("이전 뱅크·캠페인 전환 복구가 남아 있습니다. 먼저 복구하세요.");
            string documents=BankBackupDocumentsPath;
            string[] installed=CcmBankScope.InstalledCcmIds(this);
            var linked=CcmBankScope.Linked(Root,documents,installed);
            bool hasStash=File.Exists(Path.Combine(Root,"bank-stash","state.json"));
            if(File.Exists(Path.Combine(Root,"bank-owner-links.json")))
            {
                var problems=new List<string>();
                foreach(string campaignId in installed)
                {
                    var audit=UnlinkedBanks.AuditConnection(Root,documents,campaignId);
                    if(audit.invalid>0)
                        problems.Add(campaignId+" · 잘못된 소유 연결 "+audit.invalid+"개 · "+audit.sampleInvalid);
                    if(audit.missing>0)
                        problems.Add(campaignId+" · 원본과 검증 보관본 모두 미발견 "+audit.missing+"개 · 원래 복원 위치: "+audit.sampleMissing);
                    if(audit.unreadable>0)
                        problems.Add(campaignId+" · 읽기/해시 검증 실패 "+audit.unreadable+"개 · "+audit.sampleUnreadable);
                }
                if(problems.Count>0)
                    throw new IOException("연결된 CCM 뱅크 중 원본 위치·보관본·소유권을 확인하지 못한 파일이 있습니다. " +
                        "완전 CCM 적용을 중단했습니다. 사용자 백업이 있다면 표시된 원래 Banks 위치에 수동 복사한 뒤 다시 검사하세요.\n"+
                        String.Join("\n",problems)+"\n기존 파일은 덮어쓰거나 삭제하지 않았습니다.");
            }
            // No registered links and no stash means there is nothing for this
            // CCM operation to move. Avoid scanning unrelated Windows Documents
            // Banks in fresh installs and isolated tests.
            if(linked.Count==0&&!hasStash)
                return new BankSwitchPreview { fromCampaign=Current().active,
                    toCampaign=null,actions=new List<BankMoveStep>(),examples=new string[0],
                    unavailableExamples=new string[0],conflicts=new List<BankRestoreConflict>() };
            // Original CCM supports several campaign families at once. Do not
            // stash the previously selected branch on every click: restore ALL
            // known CCM Banks from the verified stash, leaving distinct Bank
            // files together in the real Accounts\\...\\Banks folders.
            return BankPlacement.Preview(Root,documents,gameRoot,
                Current().active,null,false,approvedConflicts);
        }
        void ValidateVanillaCcmBankPreview(BankSwitchPreview preview,string gameRoot)
        {
            if(preview==null)return;
            if(!String.Equals(preview.fromCampaign,Current().active,StringComparison.Ordinal)||
                preview.toCampaign!=null)
                throw new InvalidOperationException("CCM 뱅크 복원 계획이 현재 적용 상태와 다릅니다. 다시 확인하세요.");
            if(preview.unavailableCount>0)
                throw new IOException(BankPlacement.UnavailableGuidance(preview,Root,
                    BankBackupDocumentsPath));
        }
        BankSwitchJournal BeginVanillaCcmBankHandoff(string gameRoot,
            BankSwitchPreview preview)
        {
            if(preview==null||!preview.HasChanges)return null;
            string documents=BankBackupDocumentsPath;
            var journal=BankPlacement.Begin(Root,documents,gameRoot,preview
                ,false,CrossBankBeforePublish);
            if(journal!=null)BankPlacement.Commit(Root,documents,journal
                ,true);
            return journal;
        }
        void CompleteVanillaCcmBankHandoff(BankSwitchJournal journal)
        {
            if(journal==null)return;
            string documents=BankBackupDocumentsPath;
            BankPlacement.CompleteDeployment(Root,documents,journal,null);
        }
        void RollbackVanillaCcmBankHandoff(BankSwitchJournal journal,
            Exception failure,bool gameCompleted)
        {
            if(journal==null || !BankPlacement.HasPending(Root))return;
            string documents=BankBackupDocumentsPath;
            if(gameCompleted)
                throw new IOException("CCM 맵·모드 적용은 끝났지만 뱅크 이동 확정이 남아 있습니다. " +
                    "뱅크를 임의로 덮어쓰지 말고 아래 원본 위치와 복원 위치를 확인하세요."+
                    Environment.NewLine+BankPlacement.ManualRecoveryGuidance(Root,documents),failure);
            try { BankPlacement.Rollback(Root,documents); }
            catch(Exception recovery)
            {
                throw new IOException("CCM 적용 실패 후 뱅크 자동 복구도 완료하지 못했습니다. " +
                    "두 파일을 삭제하거나 덮어쓰지 말고 아래 경로를 따라 수동 복구하세요."+
                    Environment.NewLine+BankPlacement.ManualRecoveryGuidance(Root,documents),
                    new AggregateException(failure,recovery));
            }
        }
        void PreflightVanillaCleanup(string gameRoot, VanillaCcmBranch branch)
        {
            var package = FindVersion(branch.campaign, branch.versionKey);
            if (package == null)
                throw new InvalidDataException("순정 CCM 적용에 사용한 보관 버전이 없습니다.");
            var sourceHashes = DeploymentFiles(package.files)
                .Where(f => f.path.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(f => f.path, StringComparer.OrdinalIgnoreCase);
            foreach (var relative in (branch.copied ?? new List<string>())
                .Where(p => p.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase)))
            {
                OwnedFile original;
                if (!sourceHashes.TryGetValue(relative, out original))
                    throw new InvalidDataException("모드 정리 기록과 보관 버전이 일치하지 않습니다.");
                string deployed = Data.Under(gameRoot, relative);
                if (File.Exists(deployed) || Directory.Exists(deployed))
                    VerifyNode(deployed, original);
            }
        }
        public void ActivateVanillaCcm(string id, string gameRoot, string versionKey = null
            , BankSwitchPreview bankPreview = null,
            IEnumerable<string> dependencyCampaignIds=null, IEnumerable<string> approvedUserMods=null,Action<WorkProgress> progress=null)
        {
            using(var gate=CcmTransitionGate.Enter(Root,gameRoot,false,true))
            {
            gameRoot = Path.GetFullPath(gameRoot);
            var candidate = versionKey == null ? Installed(id) :
                FindVersion(id, versionKey);
            if (candidate == null) throw new InvalidOperationException("설치된 캠페인을 선택하세요.");
            // These are not Hangar safeguards; the original CCM needs a valid
            // campaign family and game folder to perform the folder copy.
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new DirectoryNotFoundException("StarCraft II.exe가 있는 게임 폴더를 선택하세요.");
            if (!CampaignApplyMode.ForCcm(candidate))
                throw new InvalidOperationException("전용 캠페인은 CCM 방식으로 설치하지 않습니다.");
            CampaignPath(candidate.slot);
            RequireVanillaCcmSaveDocuments();
            var initial = Current();
            var familyPrior=CaptureFamilyHistory();
            var existing = VanillaActive();
            var selected = DeploymentFiles(candidate.files);
            var dependencyPackages=VanillaDependencyPackages(candidate,dependencyCampaignIds);
            try
            {
            PrepareForeignVanillaMods(candidate,gameRoot,dependencyCampaignIds,approvedUserMods,progress);
            if(progress!=null)progress(new WorkProgress("설치 자료 무결성 확인 중"));
            ValidateVanillaCandidate(id, gameRoot, candidate.versionKey,dependencyCampaignIds,true);
            // Complete CCM does not initiate a Bank preview or handoff.
            bankPreview=null;
            List<string> changedMods;
            var plannedModNodes=PlanVanillaModWrites(dependencyPackages,existing,gameRoot,out changedMods,progress);
            RequireVanillaApplyAccess(gameRoot,candidate,initial,selected,plannedModNodes,changedMods);
            var paths = VanillaBranchPaths(gameRoot, candidate.slot)
                .Concat(selected.Where(f=>!VanillaMod(f.path)).Select(f=>Container(f.path)))
                .Concat(changedMods)
                // Only a managed collision deployment is physically removed by
                // RestoreBase. Existing CCM branches in other families stay
                // in place; do not snapshot their maps on every selection.
                .Concat(IsVanillaCcmActive?Enumerable.Empty<string>():
                    initial.files.Select(f => Container(f.path)));
            BankSwitchJournal bankJournal=null;
            bool gameCompleted=false;
            bool bankCompleted=false;
            CcmPreparedSaveObservation preparedSave=null;
            try
            {
                bankJournal=BeginVanillaCcmBankHandoff(gameRoot,bankPreview);
                if(progress!=null)progress(new WorkProgress("교체 전 복구 자료 준비 중"));
                RunVanillaOperation(gameRoot, paths, MovedPackagePaths(initial), delegate {
                    ActivateVanillaCore(candidate, gameRoot, selected, dependencyPackages, initial,
                        CampaignApplyMode.CcmFull,prepared=>preparedSave=prepared,progress,plannedModNodes);
                });
                gameCompleted=true;
                CompleteVanillaCcmBankHandoff(bankJournal);
                bankCompleted=true;
                CcmSaveArchive.CommitActivation(preparedSave);
                gate.MarkVerifiedCommit();
                RememberFamilyApplication(candidate,familyPrior);
            }
            catch(Exception failure)
            {
                if(!bankCompleted)
                    RollbackVanillaCcmBankHandoff(bankJournal,failure,gameCompleted);
                if(!gameCompleted&&preparedSave!=null&&!HasPendingVanillaOperation)
                {
                    var after=Current();
                    if(after.active==initial.active&&after.versionKey==initial.versionKey&&
                        after.applyMode==initial.applyMode)
                        CcmSaveArchive.AbortActivation(preparedSave);
                }
                if(BankPlacement.HasPending(Root))
                    throw new IOException("CCM 적용 중 뱅크 복구가 대기 중입니다."+
                        Environment.NewLine+BankPlacement.ManualRecoveryGuidance(Root,
                            BankBackupDocumentsPath),failure);
                throw;
            }
            } finally {approvedForeignMods=null;replacedForeignMods=null;}
            }
        }
        // Deployed 0.2.6.2 compatibility path. Preserve the old selected-
        // package dependency behavior and do not run the new Bank handoff.
        public void ActivateVanillaCcmCompatibility(string id, string gameRoot,
            string versionKey = null
            , IEnumerable<string> approvedUserMods=null,Action<WorkProgress> progress=null)
        {
            using(var gate=CcmTransitionGate.Enter(Root,gameRoot,false,true))
            {
            gameRoot = Path.GetFullPath(gameRoot);
            var candidate = versionKey == null ? Installed(id) : FindVersion(id, versionKey);
            if (candidate == null) throw new InvalidOperationException("설치된 캠페인을 선택하세요.");
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new DirectoryNotFoundException("StarCraft II.exe가 있는 게임 폴더를 선택하세요.");
            if (!CampaignApplyMode.ForCcm(candidate))
                throw new InvalidOperationException("전용 캠페인은 CCM+격납고 호환 방식으로 설치하지 않습니다.");
            CampaignPath(candidate.slot);
            RequireVanillaCcmSaveDocuments();
            var initial = Current();
            var familyPrior=CaptureFamilyHistory();
            var selected = DeploymentFiles(candidate.files);
            var compatibilityDependencies = new List<Campaign> { candidate };
            try
            {
            PrepareForeignVanillaMods(candidate,gameRoot,new[]{candidate.id},approvedUserMods,progress);
            if(progress!=null)progress(new WorkProgress("설치 자료 무결성 확인 중"));
            ValidateVanillaCandidate(id, gameRoot, candidate.versionKey, new[] { candidate.id },true);
            List<string> changedMods;
            var plannedModNodes=PlanVanillaModWrites(compatibilityDependencies,VanillaActive(),gameRoot,out changedMods,progress);
            RequireVanillaApplyAccess(gameRoot,candidate,initial,selected,plannedModNodes,changedMods);
            var paths = VanillaBranchPaths(gameRoot, candidate.slot)
                .Concat(selected.Where(f=>!VanillaMod(f.path)).Select(f=>Container(f.path)))
                .Concat(changedMods)
                // Only a managed collision deployment is physically removed by
                // RestoreBase. Existing CCM branches in other families stay
                // in place; do not snapshot their maps on every selection.
                .Concat(IsVanillaCcmActive?Enumerable.Empty<string>():
                    initial.files.Select(f => Container(f.path)));
            CcmPreparedSaveObservation preparedSave=null;
            bool gameCompleted=false;
            try
            {
                if(progress!=null)progress(new WorkProgress("교체 전 복구 자료 준비 중"));
                RunVanillaOperation(gameRoot, paths, MovedPackagePaths(initial), delegate {
                    ActivateVanillaCore(candidate, gameRoot, selected, compatibilityDependencies,
                        initial, CampaignApplyMode.Ccm,prepared=>preparedSave=prepared,progress,plannedModNodes);
                });
                gameCompleted=true;
                CcmSaveArchive.CommitActivation(preparedSave);
                gate.MarkVerifiedCommit();
                RememberFamilyApplication(candidate,familyPrior);
            }
            catch
            {
                if(!gameCompleted&&preparedSave!=null&&!HasPendingVanillaOperation)
                {
                    var after=Current();
                    if(after.active==initial.active&&after.versionKey==initial.versionKey&&
                        after.applyMode==initial.applyMode)
                        CcmSaveArchive.AbortActivation(preparedSave);
                }
                throw;
            }
            } finally {approvedForeignMods=null;replacedForeignMods=null;}
            }
        }
        void ActivateVanillaCore(Campaign candidate, string gameRoot,
            List<OwnedFile> selected,List<Campaign> dependencyPackages,
            State initial
            , string applyMode,
            Action<CcmPreparedSaveObservation> onPrepared,Action<WorkProgress> progress=null,
            Dictionary<string,OwnedFile> plannedModNodes=null)
        {
            RequireVanillaCcmSaveDocuments();
            bool restoreManaged=!IsVanillaCcmActive&&Current().active!=null;
            var clearPlan=PlanVanillaBranchClear(gameRoot,candidate.slot,initial,restoreManaged);
            if (restoreManaged)
            {
                // Switching *to* original CCM mode must not accidentally run
                // Hangar's existing optional Bank sidecar while returning the
                // previous managed map/mod files.
                bool previousSkip = SkipBankSidecarsThisTransition;
                SkipBankSidecarsThisTransition = true;
                try { RestoreBase(); }
                finally { SkipBankSidecarsThisTransition = previousSkip; }
            }
            var old = Current();
            var active = VanillaActive();
            if (IsVanillaCcmActive && !String.Equals(active.gameRoot, gameRoot,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("기존 CCM 순정 적용본의 게임 폴더와 다릅니다.");
            active.gameRoot = gameRoot;
            var leavingBranch=active.branches.FirstOrDefault(x=>x.slot==candidate.slot);
            if(leavingBranch!=null)CaptureCcmSaves(leavingBranch.campaign,leavingBranch.versionKey);
            // Both RestoreBase and the old branch's Save Capture must finish
            // before preparing the new baseline. During a mode switch they
            // may legitimately touch the SAME campaign/version archive as
            // the target; preparing it earlier would lock those safe steps.
            // Nothing below has yet copied the new campaign files.
            if(onPrepared!=null)
                onPrepared(CcmSaveArchive.PrepareActivation(Root,CcmSaveDocuments,candidate));
            int copied = 0;
            // Upstream handleDependencies scans ALL installed campaign folders
            // and moves every .SC2Mod into the one global Mods directory. It
            // does not remove unique dependencies from other campaigns. A
            // same-name dependency is replaced by the later folder in scan
            // order, and reselecting an already-moved old campaign does not
            // reinstall its older shared dependency.
            foreach(var dependencyPackage in dependencyPackages)
            {
                string installedKey=dependencyPackage.id+"/"+dependencyPackage.versionKey;
                bool previouslyInstalled=active.installedVersions.Contains(installedKey);
                foreach (var relative in DeploymentFiles(dependencyPackage.files).Where(f => VanillaMod(f.path))
                    .Select(f => Container(f.path)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if(progress!=null)progress(new WorkProgress("공유 모드 적용·검증 중 · "+Path.GetFileName(relative)));
                    string source = StoredPath(dependencyPackage, "deploy\\" + relative);
                    OwnedFile node;
                    if(plannedModNodes==null||!plannedModNodes.TryGetValue(VanillaModPlanKey(dependencyPackage,relative),out node))
                        node=Node(source,relative);
                    string destination = Target(gameRoot, relative);
                    var owned=active.dependencies.FirstOrDefault(d=>
                        String.Equals(d.node.path,relative,StringComparison.OrdinalIgnoreCase));
                    if(previouslyInstalled&&owned!=null&&owned.node.hash==node.hash&&
                        (File.Exists(Data.IoPath(destination))||Directory.Exists(Data.IoPath(destination))))
                    {
                        VerifyNode(destination,node);
                        continue;
                    }
                    var approved=(approvedForeignMods??new List<OwnedFile>()).FirstOrDefault(n=>
                        String.Equals(n.path,relative,StringComparison.OrdinalIgnoreCase));
                    bool firstApproved=approved!=null&&!replacedForeignMods.Contains(relative);
                    VerifyForeignVanillaReplacement(relative,destination);
                    var expected=firstApproved?approved:(owned==null?new OwnedFile{path=relative}:owned.node);
                    RetireVanillaNode(destination,expected);
                    CopyVerifiedRecoveryNode(source,destination,node);
                    VerifyNode(destination, node);
                    active.dependencies.RemoveAll(d => String.Equals(d.node.path, relative,
                        StringComparison.OrdinalIgnoreCase));
                    active.dependencies.Add(new VanillaCcmDependency {
                        campaign = dependencyPackage.id, versionKey = dependencyPackage.versionKey, node = node
                    });
                    copied++;
                }
                if(!previouslyInstalled)active.installedVersions.Add(installedKey);
            }
            var maps = selected.Where(f => !VanillaMod(f.path)).ToList();
            var branch = new VanillaCcmBranch {
                slot = candidate.slot, campaign = candidate.id,
                versionKey = candidate.versionKey,
                applyMode = applyMode,
                copied = maps.Select(x => x.path).ToList()
            };
            active.branches.RemoveAll(x => x.slot == candidate.slot);
            active.branches.Add(branch);
            RetainForeignVanillaBranchSnapshots(clearPlan,initial,active);
            ClearVanillaBranch(gameRoot,candidate.slot,clearPlan);
            active.maps.RemoveAll(m => !File.Exists(Data.IoPath(Target(gameRoot,m.node.path))) &&
                !Directory.Exists(Data.IoPath(Target(gameRoot,m.node.path))));
            foreach (var file in maps)
            {
                if(progress!=null)progress(new WorkProgress("캠페인 맵 적용·검증 중 · "+Path.GetFileName(file.path)));
                string source = StoredPath(candidate, "deploy\\" + file.path);
                string destination = Data.Under(gameRoot, file.path);
                CopyVerifiedRecoveryNode(source,destination,file);
                VerifyNode(destination, file);
                active.maps.RemoveAll(m => String.Equals(m.node.path,file.path,StringComparison.OrdinalIgnoreCase));
                active.maps.Add(new VanillaCcmDependency {
                    campaign=candidate.id,versionKey=candidate.versionKey,node=file
                });
                copied++;
            }
            RememberForeignVanillaMods(active);
            PublishVanillaMetadata(active);
            PublishVanillaActiveState(new State {
                active = candidate.id, versionKey = candidate.versionKey,
                applyMode = applyMode,
                previousActive = initial.active == candidate.id ? initial.previousActive :
                    initial.active ?? initial.previousActive,
                gameRoot = gameRoot, files = maps,
                originals = old.originals ?? new List<OwnedFile>(),
                managed = new List<OwnedFile>(),
                movedDeployment = false
            });
            // The journal belongs to THIS active transition until its outer
            // wrapper commits. Outside callers must still refuse any pending
            // journal; inside this verified owner can check the bytes safely.
            if(!VanillaBranchPhysicallyReady(candidate,gameRoot,true))
                throw new IOException("선택한 CCM의 맵·공유 모드 무결성을 확인하지 못했습니다. 변경을 복구하고 재적용해야 합니다.");
            // The target Save baseline is now durably prepared BEFORE this
            // operation and committed by the outer wrapper only after the
            // compatibility/full CCM transition succeeds.
        }
        public void RestoreVanillaCcm()
        {
            if (IsVanillaCcmFullActive)
                RestoreVanillaCcm((BankSwitchPreview)null,skipBankManagement:true);
            else RestoreVanillaCcmCompatibility();
        }
        // The deployed compatibility mode did not move or restore Banks.
        internal void RestoreVanillaCcmCompatibility(string preparedTarget = null)
        {
            if (!IsVanillaCcmActive) return;
            var saved = VanillaActive();
            string gameRoot = saved.gameRoot;
            if (!File.Exists(Data.IoPath(Path.Combine(gameRoot, "StarCraft II.exe"))))
                throw new DirectoryNotFoundException("기존 CCM 적용 게임 폴더를 찾을 수 없습니다.");
            RequireVanillaIdle();
            RequireVanillaCcmSaveDocuments();
            bool prepared = preparedTarget != null && BankPlacement.IsFullyPrepared(Root,
                BankBackupDocumentsPath,
                Current().active, preparedTarget);
            if (Directory.Exists(transaction) || BankPlacement.HasPending(Root) && !prepared)
                throw new InvalidOperationException("복구가 필요한 작업이 있습니다. 먼저 기존 기록을 복구하세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            foreach (var dependency in saved.dependencies)
                VerifyOrPreserveVanilla(gameRoot,dependency.node);
            VerifyVanillaMaps(gameRoot, saved.maps);
            RequireVanillaRestoreAccess(saved);
            CaptureAllVanillaCcmSaves(saved);
            RunVanillaOperation(gameRoot, VanillaAllPaths(saved), new string[0], delegate {
                foreach (var dependency in saved.dependencies)
                    RetireVanillaNode(Target(gameRoot,dependency.node.path),dependency.node);
                RemoveVanillaMaps(gameRoot, saved.maps);
                RestoreForeignVanillaMods(saved,gameRoot);
                var old = Current();
                var nextState = new State {
                    gameRoot = gameRoot, previousActive = old.active ?? old.previousActive,
                    originals = old.originals ?? new List<OwnedFile>(),
                    managed = new List<OwnedFile>(), movedDeployment = false
                };
                if(CrossStateBeforePublish!=null)CrossStateBeforePublish(nextState);
                PublishVanillaActiveState(nextState);
                DeleteVanillaMetadata();
            });
        }
        internal void RestoreVanillaCcm(BankSwitchPreview bankPreview, Action<BankSwitchJournal> retainBank=null, bool skipBankManagement=false)
        {
            if(!IsVanillaCcmActive)return;
            var saved=VanillaActive();
            string gameRoot=saved.gameRoot;
            if(!File.Exists(Data.IoPath(Path.Combine(gameRoot,"StarCraft II.exe"))))
                throw new DirectoryNotFoundException("기존 CCM 적용 게임 폴더를 찾을 수 없습니다.");
            RequireVanillaIdle();
            RequireVanillaCcmSaveDocuments();
            if(Directory.Exists(transaction)||BankPlacement.HasPending(Root)&&!skipBankManagement)
                throw new InvalidOperationException("복구가 필요한 작업이 있습니다. 먼저 기존 기록을 복구하세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if(skipBankManagement)bankPreview=null;
            else {
                if(bankPreview==null)bankPreview=PreviewVanillaCcmBanks(gameRoot,false);
                ValidateVanillaCcmBankPreview(bankPreview,gameRoot);
            }
            foreach(var dependency in saved.dependencies)
                if(File.Exists(Data.IoPath(Target(gameRoot,dependency.node.path)))||
                    Directory.Exists(Data.IoPath(Target(gameRoot,dependency.node.path))))
                    VerifyOrPreserveVanilla(gameRoot,dependency.node);
            VerifyVanillaMaps(gameRoot,saved.maps);
            RequireVanillaRestoreAccess(saved);
            BankSwitchJournal bankJournal=null;
            CaptureAllVanillaCcmSaves(saved);
            bool gameCompleted=false;
            try
            {
                bankJournal=BeginVanillaCcmBankHandoff(gameRoot,bankPreview);
                if(retainBank!=null&&bankJournal!=null)retainBank(bankJournal);
                RunVanillaOperation(gameRoot,VanillaAllPaths(saved),new string[0],delegate {
                    foreach(var dependency in saved.dependencies)
                        RetireVanillaNode(Target(gameRoot,dependency.node.path),dependency.node);
                    RemoveVanillaMaps(gameRoot,saved.maps);
                    RestoreForeignVanillaMods(saved,gameRoot);
                    var old=Current();
                    var nextState=new State {
                        gameRoot=gameRoot,previousActive=old.active??old.previousActive,
                        originals=old.originals??new List<OwnedFile>(),
                        managed=new List<OwnedFile>(),movedDeployment=false
                    };
                    if(CrossStateBeforePublish!=null)CrossStateBeforePublish(nextState);
                    PublishVanillaActiveState(nextState);
                    DeleteVanillaMetadata();
                });
                gameCompleted=true;
                if(retainBank==null)CompleteVanillaCcmBankHandoff(bankJournal);
            }
            catch(Exception failure)
            {
                RollbackVanillaCcmBankHandoff(bankJournal,failure,gameCompleted);
                if(BankPlacement.HasPending(Root))
                    throw new IOException("CCM 해제 중 뱅크 복구가 대기 중입니다."+
                        Environment.NewLine+BankPlacement.ManualRecoveryGuidance(Root,
                            BankBackupDocumentsPath),failure);
                throw;
            }
        }
        // A managed transition may already have a complete, hash-verified Bank
        // handoff. Only that exact from/to journal is accepted; an unrelated or
        // incomplete pending operation still blocks cleanup.
        void RestoreVanillaCcm(string preparedTarget)
        {
            if (!IsVanillaCcmActive) return;
            var saved = VanillaActive();
            string gameRoot = saved.gameRoot;
            if (!File.Exists(Data.IoPath(Path.Combine(gameRoot, "StarCraft II.exe"))))
                throw new DirectoryNotFoundException("기존 CCM 적용 게임 폴더를 찾을 수 없습니다.");
            RequireVanillaIdle();
            RequireVanillaCcmSaveDocuments();
            bool prepared = preparedTarget != null && BankPlacement.IsFullyPrepared(Root,
                BankBackupDocumentsPath,
                Current().active, preparedTarget);
            if (Directory.Exists(transaction) || BankPlacement.HasPending(Root) && !prepared && !BankSidecarsPaused)
                throw new InvalidOperationException("복구가 필요한 작업이 있습니다.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            foreach (var dependency in saved.dependencies)
                VerifyOrPreserveVanilla(gameRoot,dependency.node);
            VerifyVanillaMaps(gameRoot,saved.maps);
            RequireVanillaRestoreAccess(saved);
            CaptureAllVanillaCcmSaves(saved);
            RunVanillaOperation(gameRoot, VanillaAllPaths(saved), new string[0], delegate {
                foreach (var dependency in saved.dependencies)
                    RetireVanillaNode(Target(gameRoot,dependency.node.path),dependency.node);
                RemoveVanillaMaps(gameRoot,saved.maps);
                RestoreForeignVanillaMods(saved,gameRoot);
                var old = Current();
                PublishVanillaActiveState(new State {
                    gameRoot = gameRoot, previousActive = old.active ?? old.previousActive,
                    originals = old.originals ?? new List<OwnedFile>(),
                    managed = new List<OwnedFile>(), movedDeployment = false
                });
                DeleteVanillaMetadata();
            });
        }
    }
}
