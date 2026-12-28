using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    public sealed class BankObservationFile
    {
        public string relative { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public string linkedCampaign { get; set; }
    }
    public sealed class BankObservationSession
    {
        public string id { get; set; }
        public string startedUtc { get; set; }
        public string documentsRoot { get; set; }
        public string gameRoot { get; set; }
        public List<string> ccmCampaignIds { get; set; }
        public List<BankObservationFile> files { get; set; }
        public int proofSchema {get;set;}
        public string recordIdentity {get;set;}
        internal MoveJournalWriter.JournalProof proof;
    }
    public sealed class BankObservationChange
    {
        public string relative { get; set; }
        public string kind { get; set; }
        public string previousSha256 { get; set; }
        public string currentSha256 { get; set; }
        public string linkedCampaign { get; set; }
    }
    public sealed class BankObservationResult
    {
        public string id { get; set; }
        public string startedUtc { get; set; }
        public string finishedUtc { get; set; }
        public string documentsRoot { get; set; }
        public string gameRoot { get; set; }
        public string resultPath { get; set; }
        public int beforeCount { get; set; }
        public int afterCount { get; set; }
        public List<BankObservationChange> changes { get; set; }
    }
    /// <summary>
    /// Explicit, read-only comparison window across a game session. Differences
    /// are leads, never proof of ownership: SC2/Battle.net may touch unrelated
    /// Banks at authentication before a custom map is played.
    ///
    /// Only metadata/hashes are stored in Hangar's separate library, never
    /// original Bank contents. No automatic ownership link, movement or restore.
    /// </summary>
    public static class BankObservation
    {
        const int MaxFiles = 50000;
        const long MaxBytes = 8L * 1024 * 1024 * 1024;
        static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
        static string Full(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidDataException("뱅크 관찰에는 전체 폴더 경로가 필요합니다.");
            return Path.GetFullPath(path).TrimEnd('\\');
        }
        static bool Overlaps(string a, string b)
        {
            return String.Equals(a, b, Ignore) || a.StartsWith(b + "\\", Ignore) ||
                b.StartsWith(a + "\\", Ignore);
        }
        static string Folder(string storage)
        {
            return Data.Under(Full(storage), "bank-observations");
        }
        static string PendingPath(string storage)
        {
            return Data.Under(Folder(storage), "pending.json");
        }
        static string Validate(string storage, string documents, string game)
        {
            string folder = Folder(storage);
            string accounts = Path.Combine(Full(documents), "StarCraft II", "Accounts");
            if (Overlaps(folder, accounts) || Overlaps(folder, Full(game)))
                throw new InvalidDataException("뱅크 관찰 기록 폴더가 게임/계정 원본과 겹칩니다.");
            return folder;
        }
        public static BankObservationSession Pending(string storage)
        {
            string path = PendingPath(storage);
            MoveJournalWriter.JournalProof proof;
            var session=Library.ReadBoundJson<BankObservationSession>(path,64L*1024*1024,out proof);
            if(session==null)return null;
            if(session.proofSchema!=0&&(session.proofSchema!=2||
                !BankRecordProof.SameNode(session.recordIdentity,proof.identity)))
                throw new IOException("Bank observation record was physically replaced.");
            session.proof=proof;return session;
        }
        static void PublishPending(string storage,BankObservationSession session)
        {
            string path=PendingPath(storage);
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(path)));
            session.proofSchema=2;
            session.proof=Library.PublishProtectedStateWithIntent(path,identity=>{
                session.recordIdentity=identity;return Library.IdentityBytes(session);
            },null,null);
        }
        static void RequireApproved(string storage,BankObservationSession session,BankObservationSession approved)
        {
            if(session==null||session.proof==null)throw new IOException("Missing approved Bank observation.");
            if(approved!=null)
            {
                if(session.id!=approved.id||approved.proof==null)
                    throw new IOException("Bank observation changed since approval.");
                MoveJournalWriter.RequireProof(session.proof,approved.proof);
            }
            Library.RequireOptionalStateProof(PendingPath(storage),session.proof);
        }
        static void DeletePending(string storage,BankObservationSession session)
        {
            RequireApproved(storage,session,null);
            Storage.DeleteExactInstallFile(PendingPath(storage),session.proof.sha,session.proof.identity);
        }
        static List<BankObservationFile> Capture(string storage, string documents,
            IEnumerable<string> ccmCampaignIds)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var files = CcmBankScope.Linked(storage, documents, ccmCampaignIds);
            if (files.Count > MaxFiles)
                throw new IOException("뱅크 관찰은 파일 5만 개까지 지원합니다.");
            long total = 0;
            var output = new List<BankObservationFile>();
            int index = 0;
            foreach (var file in files)
            {
                if ((index++ & 63) == 0)
                    ExternalCampaigns.RequireAllBankGameProcessesClosed();
                long length = new FileInfo(file.path).Length;
                total = checked(total + length);
                if (total > MaxBytes)
                    throw new IOException("뱅크 8GB 초과 상태에서는 관찰을 시작하지 않습니다.");
                string sha = Data.Hash(file.path);
                if (!File.Exists(file.path) || new FileInfo(file.path).Length != length)
                    throw new IOException("검사 도중 뱅크가 변경됐습니다. 관찰 기록을 확정하지 않습니다.");
                output.Add(new BankObservationFile {
                    relative = file.relative, bytes = length,
                    sha256 = sha, linkedCampaign = file.campaignId
                });
            }
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            return output;
        }
        static List<BankObservationFile> StableCapture(string storage, string documents,
            IEnumerable<string> ccmCampaignIds)
        {
            var first = Capture(storage, documents, ccmCampaignIds);
            var second = Capture(storage, documents, ccmCampaignIds);
            if (first.Count != second.Count || first.Where((item, index) =>
                !String.Equals(item.relative, second[index].relative, Ignore) ||
                item.bytes != second[index].bytes ||
                !String.Equals(item.linkedCampaign,second[index].linkedCampaign,StringComparison.Ordinal) ||
                !String.Equals(item.sha256, second[index].sha256, Ignore)).Any())
                throw new IOException("뱅크 파일이 검사 도중 변했습니다. SC2/동기화를 종료한 뒤 다시 확인해 주세요.");
            return second;
        }
        public static BankObservationSession Begin(string storage, string documents, string game,
            IEnumerable<string> ccmCampaignIds = null)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            Validate(storage, documents, game);
            if (Pending(storage) != null)
                throw new InvalidOperationException("이미 진행 중인 뱅크 관찰 기록이 있습니다. 먼저 결과를 확인하거나 관찰 기록만 취소하세요.");
            var allowed = (ccmCampaignIds ?? Enumerable.Empty<string>())
                .Where(id => !String.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal).ToList();
            var before = StableCapture(storage, documents, allowed);
            if (before.Count == 0)
                throw new InvalidOperationException(
                    "CCM에 명시적으로 연결된 뱅크가 없습니다. 미연결 뱅크 정리에서 CCM 소속이 확인된 파일만 먼저 연결하세요.");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            var session = new BankObservationSession {
                id = Guid.NewGuid().ToString("N"), startedUtc = DateTime.UtcNow.ToString("o"),
                documentsRoot = Full(documents), gameRoot = Full(game),
                ccmCampaignIds = allowed, files = before
            };
            PublishPending(storage,session);
            return session;
        }
        public static BankObservationResult Complete(string storage, string documents, string game,
            BankObservationSession approved=null)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            string folder = Validate(storage, documents, game);
            var session = Pending(storage);
            if (session == null || String.IsNullOrWhiteSpace(session.id) || session.files == null)
                throw new InvalidOperationException("관찰 시작 기록이 없습니다.");
            RequireApproved(storage,session,approved);
            if (session.ccmCampaignIds == null)
                throw new InvalidOperationException("CCM 전용 관찰 기록이 아닙니다. 기존 기록은 보존하고 별도로 확인해 주세요.");
            if (!String.Equals(session.documentsRoot, Full(documents), Ignore) ||
                !String.Equals(session.gameRoot, Full(game), Ignore))
                throw new InvalidOperationException("관찰 시작 당시의 Windows/SC2 경로와 다릅니다. 기록을 변경하지 않았습니다.");
            var before = session.files.ToDictionary(f => f.relative,
                StringComparer.OrdinalIgnoreCase);
            var now = StableCapture(storage, documents, session.ccmCampaignIds);
            var after = now.ToDictionary(f => f.relative, StringComparer.OrdinalIgnoreCase);
            var changes = new List<BankObservationChange>();
            foreach (string path in before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                BankObservationFile oldFile, newFile;
                bool oldExists = before.TryGetValue(path, out oldFile);
                bool newExists = after.TryGetValue(path, out newFile);
                string kind = !oldExists ? "created" : !newExists ? "missing" :
                    oldFile.bytes != newFile.bytes ||
                    !String.Equals(oldFile.sha256, newFile.sha256, Ignore) ? "modified" : null;
                if (kind == null) continue;
                changes.Add(new BankObservationChange {
                    relative = path, kind = kind,
                    previousSha256 = oldExists ? oldFile.sha256 : null,
                    currentSha256 = newExists ? newFile.sha256 : null,
                    linkedCampaign = newExists ? newFile.linkedCampaign : oldFile.linkedCampaign
                });
            }
            var result = new BankObservationResult {
                id = session.id, startedUtc = session.startedUtc,
                finishedUtc = DateTime.UtcNow.ToString("o"),
                documentsRoot = Full(documents), gameRoot = Full(game),
                beforeCount = before.Count, afterCount = after.Count, changes = changes
            };
            string pathResult = Path.Combine(folder, "result-" +
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" +
                Guid.NewGuid().ToString("N") + ".json");
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            result.resultPath = pathResult;
            RequireApproved(storage,session,approved);
            Library.WriteBoundJson(pathResult,result,null);
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            DeletePending(storage,session); // Hangar's exact approved observation marker only.
            return result;
        }
        public static void Cancel(string storage, string documents, string game,
            BankObservationSession approved=null)
        {
            ExternalCampaigns.RequireAllBankGameProcessesClosed();
            Validate(storage, documents, game);
            var session = Pending(storage);
            if (session == null) return;
            if (!String.Equals(session.documentsRoot, Full(documents), Ignore) ||
                !String.Equals(session.gameRoot, Full(game), Ignore))
                throw new InvalidOperationException("다른 경로의 관찰 기록은 취소할 수 없습니다.");
            RequireApproved(storage,session,approved);
            DeletePending(storage,session); // Never touches .SC2Bank files
        }
    }
}
