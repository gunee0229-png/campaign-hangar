using System;
using System.Linq;

namespace CampaignHangar
{
    // Proven CCM map use is necessary for *automatic ownership*, not for
    // remembering an already-linked Bank or taking a later outgoing checkpoint.
    internal static class BankMissionGate
    {
        internal static bool Allows(State state, string processIdentity,
            string externalCampaign, CampaignMissionGuard.Evidence evidence)
        {
            if(state==null || String.IsNullOrWhiteSpace(state.active) ||
                !String.IsNullOrWhiteSpace(externalCampaign) ||
                evidence==null ||
                !CampaignMissionGuard.IsCampaignMapPath(evidence.relativePath) ||
                state.files==null ||
                !state.files.Any(file=>file!=null &&
                    (String.Equals(file.path,evidence.relativePath,
                        StringComparison.OrdinalIgnoreCase) ||
                    (evidence.relativePath.StartsWith(file.path+"\\",
                        StringComparison.OrdinalIgnoreCase) &&
                     file.path.EndsWith(".SC2Map",
                        StringComparison.OrdinalIgnoreCase)))))
                return false;
            return String.Equals(
                MissionPlaytimeGate.CountableCampaign(processIdentity,null,state.active,evidence),
                state.active,StringComparison.Ordinal);
        }
    }
}
