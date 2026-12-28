using System;

namespace CampaignHangar
{
    // Only existing Library version identity and the explicitly linked site
    // entry are authoritative. A ZIP SHA/versionKey is NOT a display version.
    internal sealed class HubVersionFacts
    {
        internal string installedVersion, activeVersion, siteVersion, siteVersionState, updateState;
        internal bool activeCampaign;

        internal static HubVersionFacts Resolve(Campaign installed, Campaign site,
            Campaign actuallyApplied, bool isInstalled, bool isActive,
            bool siteRefreshed, bool online)
        {
            var facts = new HubVersionFacts {
                activeCampaign=isActive,
                installedVersion=isInstalled?Clean(installed==null?null:installed.version):null,
                activeVersion=isActive?Clean(actuallyApplied==null?null:actuallyApplied.version):null,
                siteVersion=Clean(site==null?null:site.version),
                updateState="unknown"
            };
            facts.siteVersionState = !online ? "offline" :
                !siteRefreshed ? (site == null ? "unavailable" : "cached") :
                site == null ? "unlinked" :
                facts.siteVersion == null ? "unavailable" : "fresh";
            if(facts.siteVersionState=="fresh")
            {
                // An update badge offers a newer download, so compare the
                // installed archive version even while an older version is
                // applied. Keep activeVersion independent: the existing Apply
                // action and version display still expose that difference.
                string comparable=facts.installedVersion;
                if(comparable!=null)
                {
                    if(Catalogue.SameVersion(facts.siteVersion,comparable))
                        facts.updateState="current";
                    else if(Catalogue.NewerVersion(facts.siteVersion,comparable))
                        facts.updateState="available";
                }
            }
            return facts;
        }
        static string Clean(string version)
        {
            return String.IsNullOrWhiteSpace(version)?null:version.Trim();
        }
    }
}
