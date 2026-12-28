using System;
using System.IO;

namespace CampaignHangar
{
    internal sealed class BankConnectionAudit
    {
        internal int recorded,available,identicalCopies,stashed,missing,invalid,unreadable,duplicate;
        internal string sampleMissing,sampleUnreadable,sampleInvalid,sampleDuplicate;
    }
    // Stable failure categories with an actionable next step, rather than
    // another generic error popup or a settings-page redirect.
    internal static class BankRepairGuidance
    {
        internal static string Kind(Exception error)
        {
            for(Exception e=error;e!=null;e=e.InnerException)
            {
                string message=e.Message??"";
                if(message.Contains("스타2 게임과 실행 전환기를 모두 종료"))return "game-running";
                if(message.Contains("다른 격납고 프로세스"))return "busy";
                int code=e.HResult&0xffff;
                var win=e as System.ComponentModel.Win32Exception;
                if(win!=null)code=win.NativeErrorCode;
                if(code==32||code==33)return "locked";
                if(code==112||code==39)return "disk-full";
                if(e is UnauthorizedAccessException||e is System.Security.SecurityException||code==5||code==740)return "access";
                if(e is FileNotFoundException||e is DirectoryNotFoundException||code==2||code==3)return "missing";
                if(message.Contains("다른 Windows")||message.Contains("프로필"))return "profile";
                if(e is InvalidDataException||message.Contains("SHA")||message.Contains("무결성"))return "integrity";
                if(message.Contains("변경")||message.Contains("바뀌"))return "changed";
            }
            return "unknown";
        }
        internal static string Advice(string kind)
        {
            switch(kind)
            {
                case "game-running":return "스타2와 실행 전환기를 정상 종료한 뒤 '다시 검사'를 누르세요. 게임을 강제로 종료하지 않습니다.";
                case "busy":return "다른 격납고에서 진행 중인 작업을 끝내고 '다시 검사'를 누르세요.";
                case "locked":return "해당 파일을 열고 있는 게임·편집기·동기화 작업을 닫은 뒤 '다시 검사'를 누르세요.";
                case "disk-full":return "보관소 드라이브의 여유 공간을 확보한 뒤 '다시 검사'를 누르세요. 뱅크나 복구본은 임의 삭제하지 않습니다.";
                case "access":return "폴더 열기로 실제 위치를 확인하고 읽기·쓰기 권한 또는 보안 프로그램의 차단을 확인한 뒤 다시 검사하세요. 권한을 임의로 변경하지 않습니다.";
                case "missing":return "누락된 원본 또는 동일한 검증 보관본이 필요합니다. 기존 파일을 찾으면 원래 위치에 복사한 뒤 다시 검사하세요.";
                case "integrity":return "보관본 또는 원장 검증에 실패했습니다. 원본을 삭제하거나 덮어쓰지 말고 검증 가능한 이전 사본을 확인하세요.";
                case "profile":return "뱅크를 만들었던 Windows 문서/스타2 계정 위치를 확인한 뒤 다시 검사하세요. 다른 계정의 진행을 가져오지 않습니다.";
                case "changed":return "검사 중 파일 또는 적용 상태가 바뀌었습니다. 진행 중인 작업을 종료하고 다시 검사하세요.";
                default:return "관련 폴더를 열어 현재 파일과 보관본을 확인하거나 진단 내용을 복사하세요. 원본을 확인한 뒤 다시 검사할 수 있습니다.";
            }
        }
    }
    internal sealed class BankConnectionHealth
    {
        public string state {get;set;}
        public string campaignId {get;set;}
        public string campaignName {get;set;}
        public string label {get;set;}
        public string description {get;set;}
        public int count {get;set;}
        // A verified archived Bank is evidence of prior progress, not evidence
        // that SC2 can read that progress from its current Accounts directory.
        // Read-only: this must never perform a restoration or infer ownership.
        internal static string ExistingProgressWarning(string storage,string documents,
            string campaignId)
        {
            try
            {
                if(BankPlaySafety.HasUnresolvedMove(storage))
                    return "뱅크 이동 또는 정리 복구 기록이 남아 있습니다. 기존 진행이 현재 게임 위치에서 "+
                        "안전하게 읽힐지 확인하지 못했습니다. 뱅크 관리에서 복구 상태를 먼저 확인하세요. "+
                        "이 안내 자체는 뱅크를 이동하거나 덮어쓰지 않습니다.";
                var audit=UnlinkedBanks.AuditRepairConnection(storage,documents,campaignId);
                if(audit.recorded==0)return null;
                if(audit.stashed==0 && audit.missing==0 && audit.invalid==0 &&
                    audit.unreadable==0 && audit.duplicate==0 &&
                    audit.available==audit.recorded)
                    return null;
                return "이 캠페인의 기존 뱅크가 현재 게임 위치에서 모두 확인되지 않았습니다.\n\n"+
                    "연결 기록 "+audit.recorded+"개 · 현재 위치 "+audit.available+
                    "개 · 별도 보관 "+audit.stashed+"개 · 미발견 "+audit.missing+
                    "개 · 소유 오류 "+audit.invalid+"개 · 읽기 오류 "+audit.unreadable+
                    "개 · 충돌 "+audit.duplicate+"개.\n\n"+
                    "모드·맵 충돌방지 방식은 뱅크를 자동 복원하지 않습니다. "+
                    "기존 진행 복귀나 모드 내부 재능 저장을 보장할 수 없습니다. "+
                    "뱅크 관리에서 연결 및 복구 상태를 먼저 확인하세요. "+
                    "이 안내 자체는 기존 뱅크를 이동하거나 덮어쓰지 않습니다.";
            }
            catch(Exception error)
            {
                if(error is OutOfMemoryException || error is OperationCanceledException)throw;
                return "기존 뱅크 기록의 안전한 읽기·소유 검증을 완료하지 못했습니다. "+
                    "이전 진행 복귀를 보장할 수 없습니다. 뱅크 관리에서 확인하세요. "+
                    "기존 파일을 이동하거나 덮어쓰지 않았습니다.";
            }
        }
        internal static BankConnectionHealth Inspect(string storage,string documents,
            string campaignId,string lastIssue=null)
        {return InspectCore(storage,documents,campaignId,lastIssue,null);}
        internal static BankConnectionHealth InspectForMode(string storage,string documents,
            string campaignId,string applyMode,string lastIssue=null)
        {return InspectCore(storage,documents,campaignId,lastIssue,applyMode??"");}
        static BankConnectionHealth InspectCore(string storage,string documents,
            string campaignId,string lastIssue,string applyMode)
        {
            if(BankPlaySafety.HasUnresolvedMove(storage))
                return new BankConnectionHealth {state="error",label="오류",
                    description="중단된 뱅크 이동·정리 복구 기록이 남아 있어 자동 뱅크 작업을 "+
                        "일시 중지했습니다. 모드 파일 적용은 가능하지만 기존 "+
                        "세이브가 게임에서 보인다는 보장이 없습니다. "+
                        "복구 기록: "+
                        (UnlinkedBanks.HasPendingRecordedCleanup(storage)?Path.Combine(storage,"recorded-bank-cleanup-pending.json"):
                            Path.Combine(storage,"bank-stash",BankPlacement.HasPendingRepair(storage)?
                            "repair.pending.json":"transaction.json"))+
                        " · 오류 버튼을 눌러 검증된 복구를 실행하세요."};
            if(String.IsNullOrWhiteSpace(campaignId))
                return new BankConnectionHealth {state="unlinked",label="적용 전",
                    description="현재 적용된 캠페인이 없습니다. 캠페인을 적용하면 해당 뱅크 연결 상태를 확인합니다."};
            try
            {
                bool supported=applyMode==null||
                    BankTransitionBackup.Supports(storage,campaignId,applyMode);
                var audit=UnlinkedBanks.AuditRepairConnection(storage,documents,campaignId);
                if(audit.invalid>0 || audit.missing>0 || supported&&audit.stashed>0 ||
                    audit.duplicate>0 ||
                    audit.unreadable>0)
                    return new BankConnectionHealth {state="error",label="오류",
                        description="현재 게임 Banks 위치에 연결된 뱅크 "+audit.available+
                            "개 / SHA 검증된 별도 보관본 "+audit.stashed+
                            "개(복귀 필요) / 실제 파일·보관본 미발견 "+audit.missing+
                            "개 / 잘못된 소유 연결 "+audit.invalid+
                            "개 / 읽기·무결성 확인 불가 "+audit.unreadable+
                            "개 / 보관본과 현재 경로 중복 "+audit.duplicate+
                            "개. 적용·게임 실행·격납고 사용은 가능합니다. 현재 파일과 보관본은 모두 유지합니다. "+
                            "오류 버튼을 누르면 검증된 보관본 복원과 충돌 정리를 시도합니다. "+
                            (audit.sampleMissing==null?"":"미발견 경로: "+audit.sampleMissing+" · ")+
                            (audit.sampleUnreadable==null?"":"검사 실패 경로: "+audit.sampleUnreadable+" · ")+
                            (audit.sampleInvalid==null?"":"잘못된 소유 연결 경로: "+audit.sampleInvalid+" · ")+
                            (audit.sampleDuplicate==null?"":"충돌 가능 경로: "+audit.sampleDuplicate),
                        count=audit.available};
                if(!supported)
                    return new BankConnectionHealth {state="unsupported",label="미지원",
                        description=applyMode==CampaignApplyMode.CcmFull?
                            "완전 CCM 방식은 격납고의 자동 뱅크 백업·이동·복원을 지원하지 않습니다. 기존 파일과 보관본은 유지합니다.":
                            "이 적용 방식에서 뱅크 백업을 사용하지 않습니다. 상시 백업 또는 캠페인별 백업 방식을 설정할 수 있습니다. 기존 파일과 보관본은 유지합니다.",
                        count=audit.available};
                // Connection status is factual: a newly verified link should
                // turn green even when an earlier optional backup was skipped.
                // The older backup warning stays in the separate job log.
                if(audit.available>0)
                    return new BankConnectionHealth {state="linked",label="정상",
                        description="현재 CCM 소유권과 원래 Banks 경로의 파일 "+
                            audit.available+"개를 읽고 변경 없는 해시를 확인했습니다. "+
                            (audit.identicalCopies>0?
                            "이 중 "+audit.identicalCopies+"개는 동일 SHA-256의 검증된 보관본도 있으며 원본을 유지합니다. ":"")+
                            "이는 파일 연결 정상이며 스타2 인게임 세이브 로드 "+
                            "성공을 검증한 결과는 아닙니다.",count=audit.available};
                if(!String.IsNullOrWhiteSpace(lastIssue))
                    return new BankConnectionHealth {state="error",label="오류",
                        description="최근 뱅크 작업만 보류됨: "+lastIssue+
                            " · 모드는 적용됐으며 뱅크는 별도 확인이 필요합니다.",
                        count=audit.available};
                int candidates=UnlinkedBanks.AutoLinkCandidates(storage,documents,campaignId)
                    .FindAll(x=>String.IsNullOrWhiteSpace(x.campaignId)).Count;
                int unknown=UnlinkedBanks.RootUnknownCandidates(storage,documents).Count;
                bool automatic=BankAutoLinkOptions.Enabled(storage);
                return new BankConnectionHealth {state="unlinked",
                    label=candidates>0 ? "확인 필요" : "연결 대기",
                    description="뱅크 미연결은 게임 저장 실패나 파일 삭제를 뜻하지 않습니다. "+
                        (candidates>0 ?
                        "이 캠페인의 뱅크 이름과 일치하는 기존 파일 "+candidates+
                        "개가 있지만 격납고의 소유 연결은 아직 확인되지 않았습니다. "+
                        (automatic ? "자동 연결은 실제 임무 또는 이 캠페인에서 새로 만든 저장의 소속을 확인한 뒤 처리합니다. " :
                        "현재 자동 연결 설정이 꺼져 있습니다. ") :
                        unknown>0 ? "현재 캠페인의 전용 뱅크는 아직 확인되지 않았습니다. 다른 캠페인의 파일일 수도 있는 미확인 뱅크 "+unknown+
                        "개가 있습니다. 이름 규칙만으로 현재 캠페인에 연결하지 않습니다. " :
                        "현재 캠페인에 연결된 뱅크가 없습니다. 뱅크를 쓰지 않는 모드도 있으며, 첫 진행 저장 후 생성되는 모드도 있습니다. ")+
                        (automatic ? "진행을 새로 저장하고 게임을 종료하면 해당 저장을 기준으로 자동 연결을 다시 확인합니다. " : "자동 연결 설정은 현재 꺼져 있습니다. ")+
                        "미연결 상태에서도 적용·게임 실행·격납고 사용은 가능합니다. 기존 파일은 유지하며, 소속을 확인한 파일은 설정 → 미연결 뱅크 정리에서도 연결할 수 있습니다."};
            }
            catch(Exception error)
            {
                return new BankConnectionHealth {state="error",label="오류",
                    description="뱅크 연결 상태를 확인할 수 없습니다. 모드 적용은 가능합니다: "+
                        error.Message};
            }
        }
    }
}
