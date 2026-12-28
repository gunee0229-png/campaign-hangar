using System;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    // Only a demonstrable, unresolved save-state hazard can hold a CCM
    // deployment. Ordinary optional Bank snapshots must never veto a mod.
    internal static class BankHandoffSafety
    {
        internal static string RequiredRestorationError(string storage,
            string documents,BankSwitchPreview plan,string destination,
            bool managedTwoAndTwo,string cause)
        {
            string problem=String.IsNullOrWhiteSpace(cause) ?
                "뱅크 이동을 완료하지 못했습니다." : cause;
            string journal=Path.Combine(storage,"bank-stash","transaction.json");
            if(BankPlacement.HasPending(storage))
                return "실제 뱅크 이동이 미완료이며 복구 기록이 존재합니다. "+
                    "원본과 충돌 파일을 삭제·덮어쓰지 않았습니다. "+
                    "복구 기록: "+journal+" / 원인: "+problem;
            if(plan!=null && plan.restoreCount>0)
                return "복귀 대상 캠페인의 기존 진행 뱅크 "+
                    plan.restoreCount+"개를 원래 Banks 위치에 복원하지 못했습니다. "+
                    "이 상태로 모드만 적용하면 이전 진행이 보이지 않을 수 있습니다. "+
                    "원인: "+problem;
            if(managedTwoAndTwo && plan!=null && plan.HasChanges)
                return "II&II 관리형 모드가 요구하는 기존 뱅크 보관이 완료되지 "+
                    "않았습니다. 이 상태로 II&II만 적용하면 다른 캠페인의 "+
                    "진행 기록과 충돌할 수 있습니다. 원인: "+problem;
            if(!String.IsNullOrWhiteSpace(destination))
            {
                // If a previous Bank exists in the verified stash, do not
                // silently start that campaign with an empty save slot.
                var pendingTarget=BankPlacement.VerifiedEntries(storage,documents)
                    .Values.Where(entry=>String.Equals(entry.owner,destination,
                        StringComparison.Ordinal)).Take(3).ToArray();
                if(pendingTarget.Length>0)
                    return "적용하려는 "+destination+" 캠페인의 기존 뱅크가 "+
                        "보관소에 "+pendingTarget.Length+
                        "개 이상 남아 있습니다. 먼저 원위치 복원해야 합니다: "+
                        String.Join(", ",pendingTarget.Select(x=>x.relative))+
                        " / 원인: "+problem;
            }
            return null;
        }
    }
}
