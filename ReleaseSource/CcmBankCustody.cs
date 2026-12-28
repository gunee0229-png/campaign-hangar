using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    public sealed class CcmBankCustodyItem
    {
        public string campaignId { get; set; }
        public string relative { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public string logicalSha256 { get; set; }
        public string checkedUtc { get; set; }
    }
    public sealed class CcmBankCustodyState
    {
        public int version { get; set; }
        public string documentsRoot { get; set; }
        public List<CcmBankCustodyItem> items { get; set; }
    }
    /// <summary>
    /// Non-destructive cross-CCM handoff protection.
    /// A campaign's explicitly linked Banks are pinned by SHA on exit.
    /// If another campaign/game session changes one before re-entry, refuse
    /// to activate the owner until the conflicting value is reviewed.
    /// We do not overwrite either the live Bank or a checkpoint.
    /// </summary>
    public static class CcmBankCustody
    {
        static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
        static string LedgerPath(string storage)
        {
            return Data.Under(storage, "ccm-bank-custody.json");
        }
        static CcmBankCustodyState Read(string storage, string documents)
        {MoveJournalWriter.JournalProof proof;return ReadBound(storage,documents,out proof);}
        static CcmBankCustodyState ReadBound(string storage,string documents,out MoveJournalWriter.JournalProof proof)
        {
            string path = LedgerPath(storage);
            var state=Library.ReadBoundJson<CcmBankCustodyState>(path,32L*1024*1024,out proof);
            if(proof==null)state=new CcmBankCustodyState {
                    version = 1, documentsRoot = Path.GetFullPath(documents),
                    items = new List<CcmBankCustodyItem>() };
            if (state == null || state.version != 1 || state.items == null ||
                !String.Equals(Path.GetFullPath(state.documentsRoot),
                    Path.GetFullPath(documents), Ignore))
                throw new InvalidDataException("CCM 뱅크 이전 상태 검증이 불가능합니다. 자동 전환을 중단합니다.");
            if (state.items.Any(x => x == null ||
                String.IsNullOrWhiteSpace(x.relative) ||
                String.IsNullOrWhiteSpace(x.campaignId) ||
                String.IsNullOrWhiteSpace(x.sha256)) ||
                state.items.Select(x => x.relative).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count() != state.items.Count)
                throw new InvalidDataException("CCM 뱅크 소유/해시 원장에 중복·누락이 있습니다.");
            return state;
        }
        static string LegacyLogicalDigest(string storage, CcmBankCustodyItem pinned)
        {
            // Compatibility with older CASE20 ledgers: the immutable pooled
            // checkpoint still contains the exact bytes of the pinned SHA.
            // Never trust an unverified archive object.
            if (String.IsNullOrWhiteSpace(pinned.sha256) ||
                pinned.sha256.Length != 64 || pinned.sha256.Any(c => !Uri.IsHexDigit(c)))
                return null;
            string hash = pinned.sha256.ToLowerInvariant();
            string objectPath = Path.Combine(storage, "bank-snapshots", "objects",
                hash.Substring(0, 2), hash + ".bank");
            if (!File.Exists(objectPath) ||
                new FileInfo(objectPath).Length != pinned.bytes ||
                !String.Equals(Data.Hash(objectPath), hash, Ignore))
                return null;
            return BankLogicalDigest.TryCompute(objectPath);
        }
        static bool MatchesPinned(string storage, CcmBankCustodyItem pinned,
            UnlinkedBankEntry current)
        {
            string before = Data.Hash(current.path);
            if (current.bytes == pinned.bytes &&
                String.Equals(before, pinned.sha256, Ignore))
                return true;
            string expected = !String.IsNullOrWhiteSpace(pinned.logicalSha256)
                ? pinned.logicalSha256 : LegacyLogicalDigest(storage, pinned);
            if (String.IsNullOrWhiteSpace(expected)) return false;
            string actual = BankLogicalDigest.TryCompute(current.path);
            // The game may be writing Banks while this check runs.
            // Never accept a fingerprint from an unstable source.
            string after = Data.Hash(current.path);
            if (!String.Equals(before, after, Ignore))
                throw new IOException("뱅크 검사 중 파일이 다시 변경됐습니다: " +
                    pinned.relative);
            return !String.IsNullOrWhiteSpace(actual) &&
                String.Equals(actual, expected, Ignore);
        }
        public static List<CcmBankCustodyItem> ValidateHandoff(string storage,
            string documents, IEnumerable<string> ccmIds, string from, string to,
            bool backupsEnabled)
        {
            if (String.Equals(from, to, StringComparison.Ordinal)) return new List<CcmBankCustodyItem>();
            var records = CcmBankScope.Linked(storage, documents, ccmIds);
            var state = Read(storage, documents);
            Dictionary<string,StashedBank> stash=null;
            Func<CcmBankCustodyItem,bool> isStashed=pinned=>{
                if(stash==null)stash=BankPlacement.VerifiedEntries(storage,documents);
                return BankPlacement.ContainsVerified(stash,pinned.relative,
                    pinned.campaignId,pinned.sha256);
            };
            if (records.Count == 0)
            {
                foreach(var pinned in state.items)
                {
                    // A stale pin for an unrelated campaign cannot veto a
                    // B->C switch. Enforce it when returning to its owner.
                    if(!String.Equals(pinned.campaignId,from,StringComparison.Ordinal) &&
                       !String.Equals(pinned.campaignId,to,StringComparison.Ordinal))
                        continue;
                    if(!isStashed(pinned) &&
                        !BankPlacement.IsUnresolvedExternalBackup(storage,documents,
                            pinned.relative,pinned.campaignId,pinned.sha256))
                        throw new InvalidOperationException("기존 CCM 뱅크가 연결 해제/누락됐고 검증된 "+
                            "보관본도 없습니다. 전환할 수 없습니다: "+pinned.relative);
                    if(String.Equals(pinned.campaignId,to,StringComparison.Ordinal))
                    {
                        // A user may have exported this Bank to a private
                        // backup. It cannot be restored automatically, but
                        // it must not block a different campaign/first run.
                        if(BankPlacement.IsUnresolvedExternalBackup(storage,documents,
                            pinned.relative,pinned.campaignId,pinned.sha256))
                            continue;
                        throw new InvalidOperationException("대상 캠페인의 뱅크가 보관소에 "+
                            "남아 있습니다. 먼저 복원·검증해야 합니다: "+pinned.relative);
                    }
                }
                return new List<CcmBankCustodyItem>();
            }
            var map = records.ToDictionary(x => x.relative, StringComparer.OrdinalIgnoreCase);
            foreach (var pinned in state.items)
            {
                if(!String.Equals(pinned.campaignId,from,StringComparison.Ordinal) &&
                   !String.Equals(pinned.campaignId,to,StringComparison.Ordinal))
                    continue;
                UnlinkedBankEntry current;
                if (!map.TryGetValue(pinned.relative, out current))
                {
                    if(isStashed(pinned) &&
                        !String.Equals(pinned.campaignId,to,StringComparison.Ordinal))
                        continue;
                    if(BankPlacement.IsUnresolvedExternalBackup(storage,documents,
                        pinned.relative,pinned.campaignId,pinned.sha256))
                        continue;
                    throw new InvalidOperationException("기존 CCM 뱅크가 사라졌거나 "+
                        "대상 캠페인 뱅크 복원이 누락됐습니다: "+pinned.relative);
                }
                if(!String.Equals(current.campaignId,pinned.campaignId,StringComparison.Ordinal))
                    throw new InvalidOperationException("기존 CCM 뱅크 소유 연결이 바뀌었습니다: "+
                        pinned.relative);
                if (String.Equals(pinned.campaignId, to, StringComparison.Ordinal))
                {
                    if (!MatchesPinned(storage, pinned, current))
                        throw new InvalidOperationException(
                            "이전 CCM 플레이 종료 후 뱅크 저장 키/값이 변경됐습니다. " +
                            "자동 덮어쓰기 없이 캠페인 전환을 취소합니다: " + pinned.relative +
                            " (이전 백업과 현재 뱅크 모두 보존)");
                }
            }
            // A first-run CCM has no bank yet. Do not force auto-backup ON or
            // demand an impossible pre-existing owner link for a new campaign.
            // Existing pinned custody still must pass collision verification.
            // When backup is OFF, never create or update any custody entry.
            if (!backupsEnabled) return new List<CcmBankCustodyItem>();
            var leaving = records.Where(x => String.Equals(x.campaignId, from,
                StringComparison.Ordinal)).ToList();
            return leaving.Select(file => new CcmBankCustodyItem {
                campaignId = file.campaignId, relative = file.relative,
                bytes = file.bytes, sha256 = Data.Hash(file.path),
                logicalSha256 = BankLogicalDigest.TryCompute(file.path),
                checkedUtc = DateTime.UtcNow.ToString("o")
            }).ToList();
        }
        // BankPlacement has already moved verified Banks, so the regular
        // Linked(...) scan cannot describe the complete previous owner state.
        // Still enforce any recorded target-owner digest before accepting a
        // switch. A prepared stash is NOT an excuse to bypass past conflicts.
        public static void ValidatePreparedHandoff(string storage,string documents,
            string from,string to)
        {
            if(String.Equals(from,to,StringComparison.Ordinal) ||
                String.IsNullOrWhiteSpace(to)) return;
            var state=Read(storage,documents);
            if(state.items.Count==0)return;
            var files=UnlinkedBanks.Scan(storage,documents)
                .ToDictionary(x=>x.relative,StringComparer.OrdinalIgnoreCase);
            Dictionary<string,StashedBank> stash=null;
            foreach(var pinned in state.items.Where(x=>
                String.Equals(x.campaignId,to,StringComparison.Ordinal)))
            {
                UnlinkedBankEntry current;
                if(files.TryGetValue(pinned.relative,out current) &&
                    String.Equals(current.campaignId,to,StringComparison.Ordinal))
                {
                    if(!MatchesPinned(storage,pinned,current))
                        throw new InvalidOperationException("복구 대상 캠페인의 마지막 뱅크 저장값이 "+
                            "변경됐습니다. 덮어쓰지 않고 전환을 취소합니다: "+pinned.relative);
                }
                else
                {
                    if(stash==null)stash=BankPlacement.VerifiedEntries(storage,documents);
                    if(!BankPlacement.ContainsVerified(stash,pinned.relative,
                        pinned.campaignId,pinned.sha256) &&
                        !BankPlacement.IsUnresolvedExternalBackup(storage,documents,
                            pinned.relative,pinned.campaignId,pinned.sha256))
                        throw new InvalidOperationException("이전 저장된 캠페인 뱅크의 원본 및 "+
                            "검증된 보관본을 찾지 못했습니다: "+pinned.relative);
                }
            }
        }
        public static void RecordExit(string storage, string documents,
            IEnumerable<CcmBankCustodyItem> leaving,Action<CcmBankCustodyState> beforePublish=null)
        {
            var entries = (leaving ?? Enumerable.Empty<CcmBankCustodyItem>()).ToArray();
            if (entries.Length == 0) return;
            // Recheck the live bytes immediately before committing custody.
            var current = UnlinkedBanks.Scan(storage, documents)
                .ToDictionary(x => x.relative, StringComparer.OrdinalIgnoreCase);
            foreach (var item in entries)
            {
                UnlinkedBankEntry actual;
                if (!current.TryGetValue(item.relative, out actual) ||
                    !String.Equals(actual.campaignId, item.campaignId, StringComparison.Ordinal) ||
                    actual.bytes != item.bytes ||
                    !String.Equals(Data.Hash(actual.path), item.sha256, Ignore))
                    throw new IOException("전환 준비 중 CCM 뱅크 값이 바뀌었습니다. 전환하지 않습니다: " + item.relative);
            }
            MoveJournalWriter.JournalProof proof;
            var state=ReadBound(storage,documents,out proof);
            var paths = new HashSet<string>(entries.Select(x => x.relative),
                StringComparer.OrdinalIgnoreCase);
            state.items.RemoveAll(x => paths.Contains(x.relative));
            state.items.AddRange(entries);
            if(beforePublish!=null)beforePublish(state);
            Library.WriteBoundJson(LedgerPath(storage),state,proof);
        }
        public static CcmBankCustodyState CaptureLedger(string storage,string documents)
        {
            // Capture is read-only. A failed Bank move must not alter the
            // last-good ownership/serialization ledger.
            return Read(storage,documents);
        }
        internal static CcmBankCustodyState CaptureLedger(string storage,string documents,
            out MoveJournalWriter.JournalProof proof)
        {return ReadBound(storage,documents,out proof);}
        public static void RecordStashedExit(string storage,string documents,
            IEnumerable<CcmBankCustodyItem> leaving)
        {
            var entries=(leaving??Enumerable.Empty<CcmBankCustodyItem>()).ToArray();
            if(entries.Length==0)return;
            MoveJournalWriter.JournalProof proof;
            ReadBound(storage,documents,out proof);
            var state=PrepareStashedExit(storage,documents,entries,proof);
            Library.WriteBoundJson(LedgerPath(storage),state,proof);
        }
        internal static CcmBankCustodyState PrepareStashedExit(string storage,string documents,
            IEnumerable<CcmBankCustodyItem> leaving,MoveJournalWriter.JournalProof expected)
        {
            var entries=(leaving??Enumerable.Empty<CcmBankCustodyItem>()).ToArray();
            var verified=BankPlacement.VerifiedEntries(storage,documents);
            foreach(var item in entries)
            {
                if(item==null || !BankPlacement.ContainsVerified(verified,
                    item.relative,item.campaignId,item.sha256))
                    throw new IOException("전환 후 보관된 CCM 뱅크의 소유·해시 검증 실패: "+
                        (item==null?"(empty)":item.relative));
            }
            MoveJournalWriter.JournalProof proof;
            var state=ReadBound(storage,documents,out proof);
            Library.RequireOptionalStateProof(LedgerPath(storage),expected);
            if(expected!=null)MoveJournalWriter.RequireProof(proof,expected);
            else if(proof!=null)throw new IOException("Bank custody ledger appeared.");
            var paths=new HashSet<string>(entries.Select(x=>x.relative),
                StringComparer.OrdinalIgnoreCase);
            state.items.RemoveAll(x=>paths.Contains(x.relative));
            state.items.AddRange(entries);
            return state;
        }
    }
}
