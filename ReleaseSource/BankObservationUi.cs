using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed partial class Hangar
    {
        async Task ReviewBankObservation()
        {
            if (busy || distributionView.DownloadInProgress) return;
            if(BankPlacement.HasPending(root))
            {
                AppDialog.Info(this,
                    "중단된 뱅크 이동·복구 기록이 있어 관찰 기준점 갱신도 보류합니다. "+
                    "원본과 복구 기록을 보존하며 모드 적용은 계속 가능합니다.",
                    "뱅크 관찰 일시 중지");
                return;
            }
            if (isolated)
            {
                AppDialog.Info(this, "격리 UI에서는 실제 Windows 뱅크를 검사하지 않습니다. 별도 가짜 Banks 회귀 테스트를 사용합니다.",
                    "뱅크 변경 관찰");
                return;
            }
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            try
            {
                ExternalCampaigns.RequireAllBankGameProcessesClosed();
                var pending = BankObservation.Pending(root);
                if (pending == null)
                {
                    if (!AppDialog.Confirm(this,
                        "SC2를 완전히 종료한 상태에서 기존 뱅크 목록·SHA-256 기준점을 기록합니다.\n\n" +
                        "이후 CCM 캠페인을 직접 실행·플레이하고, SC2를 완전히 종료한 뒤 이 버튼으로 변경 후보를 확인하세요.\n\n" +
                        "이미 CCM에 명시 연결된 뱅크만 관찰합니다. 스타2 기본·논CCM·소속 불명 파일은 검사 대상에서 제외합니다.\n" +
                        "배틀넷 동기화 변화는 캠페인 소유 증거가 아니며 자동 연결·이동·삭제하지 않습니다.\n" +
                        "이 기능은 원본 뱅크를 백업하지 않습니다. 필요한 경우 별도 백업을 확인하세요.",
                        "뱅크 관찰 기준점 만들기", "기준점 기록", "취소")) return;
                    var started = await RunWork("뱅크 변경 기준점 SHA-256 검사",
                        progress => BankObservation.Begin(root, documents, game.Text,
                            CcmBankScope.InstalledCcmIds(library)));
                    AppDialog.Info(this, "기준점 " + started.files.Count +
                        "개 기록 완료.\n\nSC2를 플레이하고 완전히 종료한 뒤 이 버튼을 다시 눌러 결과를 확인하세요.\n" +
                        "캠페인 소유권은 어떤 파일에도 자동 등록되지 않습니다.",
                        "뱅크 관찰 시작");
                    return;
                }
                if (AppDialog.Confirm(this,
                    "관찰 시작: " + pending.startedUtc + "\n기준 파일 " + pending.files.Count +
                    "개\n\nSC2가 완전히 종료된 상태에서 최종 파일 해시를 비교합니다. " +
                    "새 파일·수정·누락은 모두 검토 후보이며 캠페인 소속으로 확정되지 않습니다.",
                    "뱅크 변경 후보 확인", "종료 후 비교", "취소")) 
                {
                    var result = await RunWork("뱅크 변경 후보 SHA-256 비교",
                        progress => BankObservation.Complete(root, documents, game.Text,pending));
                    var created = result.changes.Count(x => x.kind == "created");
                    var modified = result.changes.Count(x => x.kind == "modified");
                    var missing = result.changes.Count(x => x.kind == "missing");
                    string detail = String.Join("\n", result.changes.Take(20)
                        .Select(x => "[" + x.kind + "] " + x.relative +
                            (String.IsNullOrEmpty(x.linkedCampaign) ? "" :
                            " (기존 연결: " + x.linkedCampaign + ")")));
                    AppDialog.Info(this,
                        "기준 " + result.beforeCount + "개 → 종료 후 " + result.afterCount +
                        "개\n신규 " + created + " · 변경 " + modified + " · 누락 " + missing +
                        "\n\n" + detail + (result.changes.Count > 20 ? "\n...그 외 " +
                            (result.changes.Count - 20) + "개" : "") +
                        "\n\n검토 결과: " + result.resultPath +
                        "\n\nBattle.net 동기화 등으로도 발생합니다. 소유 캠페인은 자동 연결되지 않았습니다.",
                        "뱅크 변경 관찰 결과 · 확정 아님");
                }
            }
            catch (Exception error) { Error(error); }
        }
    }
}
