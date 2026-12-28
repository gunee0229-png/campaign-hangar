using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CampaignHangar
{
    public static class DistributionPolicy
    {
        // All archive paths use Int64 byte accounting and streaming SHA-256.
        // The 6 GiB ceiling is per ZIP, not the cumulative size of a campaign.
        public const long MaximumBytes = 6L * 1024 * 1024 * 1024;
        public static bool Https(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo);
        }
        public static List<CampaignDownload> Links(Campaign campaign)
        {
            if (campaign == null || campaign.kind == "resource") return new List<CampaignDownload>();
            return new[] { new CampaignDownload { url = campaign.download, label = "배포 파일" } }
                .Concat(campaign.downloads ?? new List<CampaignDownload>()).Where(link => link != null && Https(link.url))
                .GroupBy(link => new Uri(link.url).GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped), StringComparer.Ordinal)
                .Select(group => group.First()).ToList();
        }
        public static Campaign Resolve(IEnumerable<Campaign> catalogue, string url, string campaignId)
        {
            if (!Https(url)) return null;
            string target = new Uri(url).GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
            var items = catalogue.Where(c => c.kind != "resource" && (String.IsNullOrEmpty(campaignId) || c.id == campaignId) &&
                Links(c).Any(link => new Uri(link.url).GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped) == target))
                .GroupBy(c => c.id).Select(g => g.First()).ToList();
            return items.Count == 1 ? items[0] : null;
        }
        public static bool DrivePage(string value)
        {
            if (!Https(value)) return false;
            return new[] { "drive.google.com", "docs.google.com", "accounts.google.com", "drive.usercontent.google.com" }.Contains(new Uri(value).Host);
        }
        public static bool DriveDownload(string source, string download, string filename)
        {
            if (!DrivePage(source) || !Https(download) || !String.Equals(Path.GetExtension(filename), ".zip", StringComparison.OrdinalIgnoreCase)) return false;
            string host = new Uri(download).Host;
            return DrivePage(download) || host == "googleusercontent.com" || host.EndsWith(".googleusercontent.com", StringComparison.Ordinal);
        }
    }

    // CASE 20: links to translation archives hosted by their original publishers.
    // This registry is client-owned. It does NOT edit the separately maintained
    // CASE 7 website and never makes a private patch or a GitHub mirror.
    public sealed class OriginalTranslatorSource
    {
        public readonly string CampaignId, PublisherPage, DownloadPage, FileName;
        public readonly long VerifiedBytes;
        public readonly string VerifiedSha256;
        OriginalTranslatorSource(string id, string publisherPage, string downloadPage, string fileName,
            long verifiedBytes = 0, string verifiedSha256 = null)
        {
            CampaignId = id; PublisherPage = publisherPage; DownloadPage = downloadPage; FileName = fileName;
            VerifiedBytes = verifiedBytes; VerifiedSha256 = verifiedSha256;
        }

        static readonly OriginalTranslatorSource[] Sources = {
            new OriginalTranslatorSource(
                "mass-allies",
                "https://gall.dcinside.com/mgallery/board/view/?id=sc2campaign&no=2666",
                "https://drive.google.com/file/d/18PyeN5w4NGy5IR0b2HGhKWL82YRtlCz0/view",
                "Mass Recall With Allies - Korean.zip",
                2842277809L, "30474893e7bf6fce2e85778b4cba17794859d4b9b316be488dc3e26cbd064d07"),
            new OriginalTranslatorSource(
                "antioch-chronicles",
                "https://www.curseforge.com/sc2/maps/thoughts-in-chaos/files/3137001",
                "https://mediafilez.forgecdn.net/files/3137/1/Antioch%20Chronicle%20Remastered%2BEp3%28Korean%29.zip",
                "Antioch Chronicle Remastered+Ep3(Korean).zip",
                972887268, "e29d07db89e6f3d6625d3ca84124f87200d090b6cf4201d1597f841aff411494")
        };

        public static OriginalTranslatorSource For(Campaign item)
        {
            if (item == null || item.kind != "dedicated") return null;
            // The publisher, archive and SHA are site data. The executable
            // does not need a new id-specific rule for another verified title.
            if (!String.IsNullOrWhiteSpace(item.officialDownloadUrl))
            {
                string name = item.officialZipFileName;
                if (!DistributionPolicy.Https(item.officialPublisherPage) ||
                    !PublicPackageUrl(item.officialDownloadUrl) ||
                    String.IsNullOrWhiteSpace(name) ||
                    !String.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
                    !String.Equals(Path.GetExtension(name), ".zip", StringComparison.OrdinalIgnoreCase) ||
                    item.officialZipBytes <= 0 || item.officialZipBytes > DistributionPolicy.MaximumBytes ||
                    String.IsNullOrWhiteSpace(item.officialZipSha256) ||
                    !Regex.IsMatch(item.officialZipSha256, "^[0-9a-fA-F]{64}$"))
                    throw new InvalidDataException("사이트 공식 원본 배포 정보(URL, ZIP 파일명, 크기, SHA-256)가 올바르지 않습니다.");
                return new OriginalTranslatorSource(item.id, item.officialPublisherPage,
                    item.officialDownloadUrl, name, item.officialZipBytes,
                    item.officialZipSha256.ToLowerInvariant());
            }
            return Sources.SingleOrDefault(s => s.CampaignId == item.id);
        }
        public static bool PublicPackageUrl(string url)
        {
            if (!DistributionPolicy.Https(url)) return false;
            var uri = new Uri(url);
            if (!String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment)) return false;
            // These original-author endpoints are never mirrored. The signed
            // author plan still pins the exact content hash and file size.
            if (String.Equals(url, "https://playlifeforce.com/Campaign_Download.zip",
                StringComparison.OrdinalIgnoreCase)) return true;
            if (uri.Host.Equals("www.curseforge.com", StringComparison.OrdinalIgnoreCase))
                return Regex.IsMatch(uri.AbsolutePath,
                    "^/sc2/maps/[a-z0-9-]+/files/[0-9]+/download$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            // Public Google Drive *view* URL is a publisher link, not a ZIP URL.
            // Resolve it only after a pinned SHA and byte count are supplied;
            // never accept arbitrary Drive query strings or download forms.
            if (DriveFileId(url) != null) return true;
            // A versioned ForgeCDN ZIP or public GitHub release asset is
            // permitted only with the site-pinned full-file SHA-256.
            if (uri.Host.Equals("mediafilez.forgecdn.net", StringComparison.OrdinalIgnoreCase))
                return Regex.IsMatch(uri.AbsolutePath, "^/files/[0-9]+/[0-9]+/[A-Za-z0-9._%+()-]+[.]zip$", RegexOptions.IgnoreCase) &&
                    !Uri.UnescapeDataString(uri.AbsolutePath).Contains("..");
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                return Regex.IsMatch(uri.AbsolutePath,
                    "^/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/releases/download/[A-Za-z0-9_.+-]+/[A-Za-z0-9_.%+()-]+[.]zip$",
                    RegexOptions.IgnoreCase) && !Uri.UnescapeDataString(uri.AbsolutePath).Contains("..");
            return false;
        }
        public static string DriveFileId(string url)
        {
            if (!DistributionPolicy.Https(url)) return null;
            var uri = new Uri(url);
            if (uri.Host != "drive.google.com" || !String.IsNullOrEmpty(uri.Query) ||
                !String.IsNullOrEmpty(uri.Fragment)) return null;
            var match = Regex.Match(uri.AbsolutePath,
                "^/file/d/([A-Za-z0-9_-]{10,120})/view/?$", RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }
        public static bool KnownArchiveUrl(string url)
        {
            return url != null && Sources.Any(s => String.Equals(s.DownloadPage, url, StringComparison.OrdinalIgnoreCase));
        }
        public static bool AllowedBrowserUrl(Campaign campaign, string url)
        {
            var source = For(campaign);
            return source != null &&
                (String.Equals(source.DownloadPage, url, StringComparison.OrdinalIgnoreCase) ||
                 (DistributionPolicy.DrivePage(source.DownloadPage) && DistributionPolicy.DrivePage(url)));
        }
        public static bool ExpectedDownload(Campaign campaign, string browserUrl, string downloadUrl, string fileName)
        {
            var source = For(campaign);
            if (source == null || !String.Equals(Path.GetExtension(fileName), ".zip", StringComparison.OrdinalIgnoreCase))
                return false;
            if (DistributionPolicy.DrivePage(source.DownloadPage))
                return DistributionPolicy.DriveDownload(browserUrl, downloadUrl, fileName);
            return String.Equals(source.DownloadPage, downloadUrl, StringComparison.OrdinalIgnoreCase) &&
                   String.Equals(source.FileName, fileName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
