using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CampaignHangar
{
    public sealed class ManagedCleanupInventory
    {
        public string gameRoot { get; set; }
        public int ccmBranches { get; set; }
        public int dedicatedCampaigns { get; set; }
        public int recoveredCampaigns { get; set; }
        public List<string> managed { get; set; }
        public List<string> missing { get; set; }
        public List<string> unowned { get; set; }
        public List<string> issues { get; set; }
    }
    public sealed class ManagedCleanupResult
    {
        public ManagedCleanupInventory before { get; set; }
        public ManagedCleanupInventory after { get; set; }
        public bool afterVerified { get; set; }
        public List<string> completed { get; set; }
        public List<string> failed { get; set; }
        public string report { get; set; }
    }
    public sealed partial class DedicatedLibrary
    {
        // A committed after-state is an ownership receipt, independent of the
        // displayed registry. Legacy journals without it are never guessed.
        internal DedicatedState CleanupState(string game, out int recovered)
        {
            string receiptPath;MoveJournalWriter.JournalProof receiptProof;
            return CleanupState(game,out recovered,out receiptPath,out receiptProof);
        }
        DedicatedState CleanupState(string game,out int recovered,out string receiptPath,out MoveJournalWriter.JournalProof receiptProof)
        {
            recovered = 0;
            receiptPath=null;receiptProof=null;
            if (Directory.Exists(transaction)) throw new IOException("전용 모드의 미완료 복구 기록이 있습니다.");
            var current = Current();
            if (current == null || current.installed == null || current.originals == null)
                throw new InvalidDataException("전용 모드 설치 기록을 읽을 수 없습니다.");
            foreach (var group in current.installed.GroupBy(x => x.id, StringComparer.Ordinal))
                if (group.Select(x => Data.Json.Serialize(x)).Distinct().Count() != 1)
                    throw new InvalidDataException("동일 모드의 서로 다른 설치 기록이 있습니다: " + group.Key);
            current.installed = current.installed.GroupBy(x => x.id, StringComparer.Ordinal).Select(x => x.First()).ToList();
            foreach (var group in current.originals.GroupBy(x => x.path, StringComparer.OrdinalIgnoreCase))
                if (group.Select(x => Data.Json.Serialize(x)).Distinct().Count() != 1)
                    throw new InvalidDataException("원본 복구 기록이 충돌합니다: " + group.Key);
            current.originals = current.originals.GroupBy(x => x.path, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
            if (current.installed.Count > 0 && !String.Equals(Path.GetFullPath(game), current.gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("선택한 게임과 설치 기록의 게임 경로가 다릅니다.");
            string latest = Directory.Exists(root) ? Directory.GetDirectories(root, "completed-*")
                .Select(x => Data.Under(x, "journal.json")).Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
            if (latest == null) return current;
            MoveJournalWriter.JournalProof candidateProof;
            var receipt = ReadPinnedInstallRecordProof<DedicatedJournal>(latest,out candidateProof);
            if (!receipt.committed || receipt.after == null ||
                !String.Equals(receipt.gameRoot, Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase)) return current;
            var saved = receipt.after;
            if (saved.installed == null || saved.originals == null) throw new InvalidDataException("완료된 설치 영수증이 손상됐습니다.");
            // Never replace a newer/different registration with an old receipt.
            if (current.installed.Any(x => !saved.installed.Any(y => x.id == y.id &&
                Data.Json.Serialize(x) == Data.Json.Serialize(y))) ||
                current.originals.Any(x => !saved.originals.Any(y => x.path == y.path &&
                Data.Json.Serialize(x) == Data.Json.Serialize(y)))) return current;
            recovered = saved.installed.Select(x => x.id).Except(current.installed.Select(x => x.id)).Count();
            if(recovered>0){receiptPath=latest;receiptProof=candidateProof;}
            return recovered == 0 ? current : Data.Json.Deserialize<DedicatedState>(Data.Json.Serialize(saved));
        }
        internal int UninstallAllManaged(string game, Action<WorkProgress> progress = null
            )
        {
            RequireGame(game);
            using(var gate=CcmTransitionGate.Enter(Path.GetDirectoryName(root),game))
            {
            var stateProof=Library.OptionalStateProof(statePath);
            var persisted=Current();
            int recovered;
            string receiptPath;MoveJournalWriter.JournalProof receiptProof;
            var old = CleanupState(game,out recovered,out receiptPath,out receiptProof);
            Library.RequireOptionalStateProof(statePath,stateProof);
            var owned = Owned(old);
            foreach (string path in owned.Keys)
            {
                if (!old.originals.Any(x => String.Equals(x.path, path, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("최초 원본 기록이 없어 정리를 보류했습니다: " + path);
                string file = Target(game, path);
                if (File.Exists(file)) using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            if (old.installed.Count == 0) return 0;
            // A recovered/normalized inventory is not the currently stored
            // ledger. Repair the exact approved predecessor before Change;
            // never bypass ChangeProtected's strict state identity check.
            if(!Data.SameState(persisted,old))
            {
                if(recovered>0)
                {
                    if(receiptPath==null||receiptProof==null)throw new IOException("복구할 완료 설치 기록을 확인할 수 없습니다.");
                    Library.RequireOptionalStateProof(receiptPath,receiptProof);
                }
                foreach(var file in owned)
                {
                    if(CurrentHash(Target(game,file.Key))!=file.Value)
                        throw new IOException("복구할 설치 기록과 실제 파일 SHA가 다릅니다: "+file.Key);
                    var original=old.originals.Single(x=>String.Equals(x.path,file.Key,StringComparison.OrdinalIgnoreCase));
                    if(original.sha256!=null)
                    {
                        if(String.IsNullOrEmpty(original.backup)||!System.Text.RegularExpressions.Regex.IsMatch(
                            original.backup,@"\Aoriginals/[a-f0-9]{32}/"+System.Text.RegularExpressions.Regex.Escape(file.Key)+@"\z",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                            throw new IOException("복구 원본의 소유 경로가 올바르지 않습니다.");
                        Library.RequireShapeHash(Data.Under(root,original.backup),original.sha256);
                    }
                }
                ExternalRootOverlay.RequireNoOverlap(Path.GetDirectoryName(root),game,owned.Keys);
                Storage.RequirePublicationAccess(statePath);
                Library.RequireOptionalStateProof(statePath,stateProof);
                if(receiptProof!=null)Library.RequireOptionalStateProof(receiptPath,receiptProof);
                var repaired=Library.PublishProtectedStateBytes(statePath,Library.IdentityBytes(old),stateProof,true);
                Library.RequireOptionalStateProof(statePath,repaired);
                if(!Data.SameState(Current(),old))throw new IOException("설치 기록 복구 확인 실패");
            }
            var next = Data.Json.Deserialize<DedicatedState>(Data.Json.Serialize(old));
            next.installed.Clear(); next.activeVariantId = null;
            Change(old, next, game, null, CancellationToken.None, owned.Keys.ToArray(),
                null, progress, null, null, true);
            if (Current().installed.Count != 0) throw new IOException("전용 모드 정리 후 설치 기록이 남았습니다.");
            foreach (var original in old.originals.Where(x => owned.ContainsKey(x.path)))
                if (CurrentHash(Target(game, original.path)) != original.sha256)
                    throw new IOException("전용 모드 정리 후 원본과 디스크가 일치하지 않습니다: " + original.path);
            return old.installed.Count;
            }
        }
    }
    internal static class ManagedCleanup
    {
        internal static ManagedCleanupInventory Scan(Library library, DedicatedLibrary dedicated, string game)
        {
            if (String.IsNullOrWhiteSpace(game)) throw new InvalidOperationException("게임 경로를 먼저 지정하세요.");
            string full = Path.GetFullPath(game);
            var result = new ManagedCleanupInventory { gameRoot = full, managed = new List<string>(),
                missing = new List<string>(), unowned = new List<string>(), issues = new List<string>() };
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = relative => {
                string path = Data.Under(full, relative);
                if (Directory.Exists(path))
                    foreach (string file in Data.FilesRecursively(path, "*"))
                        owned.Add(Data.DisplayPath(file).Substring(full.TrimEnd('\\').Length + 1));
                else owned.Add(relative.Replace('/', '\\'));
            };
            var active = library.Current();
            if (!library.IsVanillaCcmActive && !String.IsNullOrWhiteSpace(active.active))
            {
                if (!String.Equals(active.gameRoot, full, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("적용 기록의 게임 경로가 현재 선택과 다릅니다.");
                result.ccmBranches++;
                foreach (var file in active.files) add(file.path);
            }
            if (library.IsVanillaCcmActive)
            {
                var ccm = library.VanillaActive();
                if (!String.Equals(ccm.gameRoot, full, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("완전 CCM 기록의 게임 경로가 현재 선택과 다릅니다.");
                result.ccmBranches += ccm.branches.Count;
                foreach (var file in ccm.maps.Concat(ccm.dependencies)) add(file.node.path);
            }
            int recovered;
            var installed = dedicated.CleanupState(full, out recovered);
            result.recoveredCampaigns = recovered;
            result.dedicatedCampaigns = installed.installed.Count;
            foreach (var item in installed.installed)
            {
                DedicatedLibrary.ValidateRelease(item.release);
                foreach (var file in item.release.files) add(file.path);
            }
            foreach (string relative in owned.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                result.managed.Add(relative);
                if (!File.Exists(Data.Under(full, relative))) result.missing.Add(relative);
            }
            // Inventory the actual disk, including unregistered leftovers.
            // A filename or an identical hash alone never grants ownership.
            foreach (string name in new[] { "Maps", "Mods" })
            {
                string folder = Data.Under(full, name);
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Data.FilesRecursively(folder, "*"))
                {
                    string relative = Data.DisplayPath(file).Substring(full.TrimEnd('\\').Length + 1);
                    if (!owned.Contains(relative)) result.unowned.Add(relative);
                }
            }
            return result;
        }
        internal static ManagedCleanupResult Run(Library library, DedicatedLibrary dedicated, string game,
            Action<WorkProgress> progress = null
            )
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            if (library.HasPendingVanillaOperation || BankPlacement.HasPending(library.Root))
                throw new IOException("미완료 CCM/Bank 복구가 있어 전체 정리를 시작하지 않았습니다.");
            var result = new ManagedCleanupResult { before = Scan(library, dedicated, game),
                completed = new List<string>(), failed = new List<string>() };
            if (result.before.ccmBranches > 0)
            {
                try { library.RestoreBase(progress); result.completed.Add("CCM/적용 모드 원본 복원"); }
                catch (Exception error) { result.failed.Add("CCM/적용 모드: " + error.Message); }
            }
            if (result.before.dedicatedCampaigns > 0)
            {
                try {
                    int count = dedicated.UninstallAllManaged(game, progress);
                    result.completed.Add("전용 모드 " + count + "개 원본 복원");
                }
                catch (Exception error) { result.failed.Add("전용 모드: " + error.Message); }
            }
            try { result.after = Scan(library, dedicated, game); result.afterVerified = true; }
            catch (Exception error) {
                result.after = Data.Json.Deserialize<ManagedCleanupInventory>(Data.Json.Serialize(result.before));
                result.after.issues.Add("정리 후 재조사 미완료: " + error.Message);
                result.failed.Add("복구 후 재조사 필요: " + error.Message);
            }
            if (result.failed.Count == 0 && (result.after.ccmBranches != 0 || result.after.dedicatedCampaigns != 0))
                result.failed.Add("정리 후 설치 기록이 남았습니다.");
            string folder = Data.Under(library.Root, "cleanup-reports"); Directory.CreateDirectory(folder);
            result.report = Path.Combine(folder, "modes-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".json");
            Library.WriteBoundJson(result.report,result,null);
            return result;
        }
    }
}
