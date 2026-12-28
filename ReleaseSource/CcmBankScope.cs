using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CampaignHangar
{
    /// <summary>
    /// A Bank is in scope ONLY if a user made an explicit owner link AND the
    /// owner ID is among the registered CCM campaign IDs supplied by Library.
    /// Never infer ownership from filename, timestamps or login-time changes.
    /// Other SC2, dedicated and non-CCM Banks remain out of scope.
    /// </summary>
    public static class CcmBankScope
    {
        public static string[] InstalledCcmIds(Library library)
        {
            if (library == null) throw new ArgumentNullException("library");
            return library.All().Where(item => item != null &&
                !String.IsNullOrWhiteSpace(item.id) &&
                item.kind != "external" && item.kind != "dedicated" &&
                item.kind != "resource")
                .Select(item => item.id).Distinct(StringComparer.Ordinal).ToArray();
        }
        public static List<UnlinkedBankEntry> Linked(string storage, string documents,
            IEnumerable<string> ccmCampaignIds)
        {
            var allowed = new HashSet<string>(
                (ccmCampaignIds ?? Enumerable.Empty<string>())
                .Where(id => !String.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
            if (allowed.Count == 0) return new List<UnlinkedBankEntry>();
            // Owner links already contain the exact paths. Opening 50+ other
            // Banks for an unrelated campaign would be wasted work.
            return UnlinkedBanks.Linked(storage, documents, allowed);
        }
    }
}
