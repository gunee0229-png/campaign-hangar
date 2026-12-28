using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed partial class Hangar
    {
        async Task ReviewUnlinkedBanks()
        {
            if (busy || distributionView.DownloadInProgress) return;
            if(BankPlacement.HasPending(root))
            {
                AppDialog.Info(this,
                    "중단된 뱅크 이동·복구 기록을 먼저 확인해야 합니다. "+
                    "그동안 다른 뱅크를 새로 연결·이동·복원하지 않으며 모드 적용은 가능합니다. "+
                    "설정 → 중단된 뱅크 보관·이동 복구를 사용하세요.",
                    "뱅크 작업 일시 중지");
                return;
            }
            if (isolated)
            {
                AppDialog.Info(this,
                    "격리된 UI 미리보기에서는 실제 Windows 계정 뱅크를 읽거나 정리하지 않습니다.\n" +
                    "미연결 분류·연결·선택 보관·복원은 별도 가짜 Banks 회귀 테스트에서 검증합니다.",
                    "미연결 뱅크 정리");
                return;
            }
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            while (!busy)
            {
                List<UnlinkedBankEntry> all;
                try
                {
                    all = await RunWork("미연결 뱅크 목록 읽기 전용 점검",
                        progress => UnlinkedBanks.Scan(root, documents));
                }
                catch (Exception error) { Error(error); return; }
                List<UnlinkedBankEntry> unknown = all
                    .Where(item => String.IsNullOrWhiteSpace(item.campaignId) &&
                        !CampaignBankNames.PossibleBlizzardOriginal(item.relative)).ToList();
                var owners = library.All()
                    .Where(c => !String.IsNullOrWhiteSpace(c.id) &&
                        c.kind != "external" && c.kind != "dedicated" &&
                        c.kind != "resource")
                    .GroupBy(c => c.id, StringComparer.Ordinal).Select(g => g.First())
                    .ToList();
                UnlinkedBankAction requested;
                string[] selected;
                string owner;
                using (var dialog = new UnlinkedBankDialog(unknown, owners))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    requested = dialog.Action;
                    selected = dialog.SelectedBanks;
                    owner = dialog.CampaignId;
                }
                try
                {
                    if (requested == UnlinkedBankAction.Link)
                    {
                        var installedIds = owners.Select(c => c.id).ToArray();
                        await RunWork("선택한 뱅크 캠페인 연결 기록", progress => {
                            UnlinkedBanks.Connect(root, documents, selected, owner, installedIds);
                            return true;
                        });
                        AppDialog.Info(this, "뱅크 " + selected.Length +
                            "개를 선택한 캠페인에 연결했습니다.\n" +
                            "파일은 이동·삭제하지 않았으며 다른 캠페인 뱅크도 그대로입니다.",
                            "미연결 뱅크 연결 완료");
                        continue;
                    }
                    if (requested == UnlinkedBankAction.Archive)
                    {
                        string examples = String.Join("\n", selected.Take(8));
                        if (!AppDialog.Confirm(this,
                            "직접 체크한 미연결 뱅크 " + selected.Length + "개만 별도 보관합니다.\n\n" +
                            examples + (selected.Length > 8 ? "\n그 외 " +
                            (selected.Length - 8) + "개" : "") +
                            "\n\n원본과 동일한 복사본을 보관소에 만들고 SHA-256 검증이 끝나면 " +
                            "선택한 파일만 활성 Banks 폴더에서 제외합니다.\n" +
                            "기존 연결된 뱅크와 선택하지 않은 뱅크는 건드리지 않습니다.\n" +
                            "잘못 보관한 파일은 '기존 보관본 복원'에서 다시 가져올 수 있습니다.",
                            "선택한 미연결 뱅크만 안전 보관",
                            "선택 파일만 보관", "취소")) continue;
                        SetBusy(true);
                        try
                        {
                            string archive = await RunWork("미연결 뱅크 검증·선택 보관",
                                progress => UnlinkedBanks.Archive(root, documents,
                                    game.Text, selected));
                            AppDialog.Info(this, "선택한 " + selected.Length +
                                "개 뱅크를 검증 후 별도 보관했습니다.\n\n" +
                                "보관 위치: " + archive + "\n\n" +
                                "연결된 뱅크와 선택하지 않은 뱅크는 그대로입니다.",
                                "미연결 뱅크 보관 완료");
                        }
                        finally { SetBusy(false); }
                        continue;
                    }
                    if (requested == UnlinkedBankAction.Restore)
                    {
                        string record;
                        using (var picker = new OpenFileDialog {
                            Title = "격납고 뱅크 복구본 manifest.json 선택",
                            Filter = "뱅크 보관 기록 (manifest.json)|manifest.json",
                            InitialDirectory = Path.Combine(root, "unlinked-bank-archive"),
                            CheckFileExists = true
                        })
                        {
                            if (picker.ShowDialog(this) != DialogResult.OK) continue;
                            record = Path.GetDirectoryName(picker.FileName);
                        }
                        var manifest = await RunWork("미연결 뱅크 보관본 검증",
                            progress => UnlinkedBanks.VerifyArchive(record));
                        if (!AppDialog.Confirm(this,
                            "보관본: " + record + "\n파일 " + (manifest.recorded == null ? manifest.files.Count : manifest.recorded.review.copies.Count) +
                            "개\n\n" + (manifest.recorded == null ? "활성 Banks에 없는 파일만 복사합니다.\n" : "실제 Banks/격납고 보관소의 원래 위치로 복원합니다.\n") +
                            "이미 있는 파일과 내용이 다르면 덮어쓰지 않고 중단합니다.",
                            "뱅크 보관본 복원", "누락된 파일만 복원", "취소")) continue;
                        SetBusy(true);
                        try
                        {
                            int restored = await RunWork("미연결 뱅크 안전 복원",
                                progress => UnlinkedBanks.Restore(root, documents,
                                    game.Text, record));
                            AppDialog.Info(this, "누락된 뱅크 " + restored +
                                "개를 복원했습니다. 기존 기록과 보관본을 모두 유지합니다.",
                                "미연결 뱅크 복원 결과");
                        }
                        finally { SetBusy(false); }
                        continue;
                    }
                    return;
                }
                catch (Exception error)
                {
                    Error(error);
                    return;
                }
            }
        }
    }
}
