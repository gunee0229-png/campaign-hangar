using System;

namespace CampaignHangar
{
    // The accumulated play clock is independent of SC2Bank ownership and
    // progress parsing. Never count a mere SC2 process/menu or a stale PID.
    internal static class MissionPlaytimeGate
    {
        internal static string CountableCampaign(string processIdentity,
            string externalCampaign, string activeCampaign,
            CampaignMissionGuard.Evidence evidence)
        {
            if (String.IsNullOrWhiteSpace(processIdentity) || evidence == null)
                return null;
            int colon = processIdentity.IndexOf(':');
            int pid;
            if (colon <= 0 || !Int32.TryParse(processIdentity.Substring(0, colon), out pid) ||
                pid != evidence.processId)
                return null;
            string id = !String.IsNullOrWhiteSpace(externalCampaign)
                ? externalCampaign : activeCampaign;
            return String.IsNullOrWhiteSpace(id) ? null : id;
        }
        // Non-CCM/direct map sessions retain the legacy process clock.
        // CCM ownership still requires a real map/mod lock in the SAME PID;
        // that lock normally covers briefing, loading and mission summaries.
        internal static string CountableWithLegacyNonCcm(string processIdentity,
            string externalCampaign, string activeCampaign,
            CampaignMissionGuard.Evidence evidence)
        {
            if (String.IsNullOrWhiteSpace(processIdentity)) return null;
            if (!String.IsNullOrWhiteSpace(externalCampaign)) return externalCampaign;
            return CountableCampaign(processIdentity, null, activeCampaign, evidence);
        }
    }
}
