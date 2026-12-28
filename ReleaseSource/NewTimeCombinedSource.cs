using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace CampaignHangar
{
    // Exact creator-published Google Drive MOD bundle. Equivalent to the two
    // CurseForge MOD split archives for NewTime 1.0 only. The 12 source MPQs
    // were independently SHA256-matched against the CASE15 original receipts.
    // Never allow a renamed ZIP or a newer author version to pass by name.
    internal static class NewTimeCombinedSource
    {
        internal const string Name = "[Mods] New Time Mods (1.0).zip";
        internal const string FileId = "1gjSzupJtW1uaHb2dNcaFjAdCLaXGQ6rc";
        internal const long Bytes = 2378581918L;
        internal const string Sha256 =
            "9fa4d4b9aa9d27649ea4bc502de8c357dc6ddf6887ed96ee7c5e5ea34784a53b";
        internal const string DownloadUrl = "https://drive.usercontent.google.com/download?id=" +
            FileId + "&export=download&confirm=t";
        internal const string OfficialPageUrl = "https://drive.google.com/file/d/" +
            FileId + "/view?usp=sharing";

        static readonly string[] ModNames = {
            "7649723_[Mods] New Time Mods (1.0) 1.zip",
            "7649924_[Mods] New Time Mods (1.0) 2.zip"
        };
        static readonly long[] ModBytes = { 1117852046L, 1260731250L };
        static readonly string[] ModSha256 = {
            "d49a40dd2561760bd4c35617b6e9f127d57f60f064a0755e6e63f709449489a0",
            "cb0567d761f4308ccd23d817477c19a2a1dfe224ccd7abfa0b12fdb2f34545da"
        };

        internal static bool Applies(AuthorSourcePlan plan)
        {
            if (plan == null || !String.Equals(plan.campaign, "NewTime",
                StringComparison.Ordinal) || plan.originalZips == null ||
                plan.originalZips.Count != 3) return false;
            for (int i = 0; i < 2; i++)
            {
                var match = plan.originalZips.Where(x => x != null &&
                    String.Equals(x.name, ModNames[i], StringComparison.Ordinal)).ToArray();
                if (match.Length != 1 || match[0].bytes != ModBytes[i] ||
                    !String.Equals(match[0].sha256, ModSha256[i],
                        StringComparison.OrdinalIgnoreCase)) return false;
            }
            return plan.originalZips.Count(x => x != null && !IsReplacedSource(x)) == 1 &&
                plan.originalZips.Any(x => x != null &&
                    x.name == "7649148_[Campaign] Iron will (1.0).zip" &&
                    x.bytes == 3646419L &&
                    String.Equals(x.sha256,
                        "53cdda99aafa7d3a5a0a832a1598f92b1d1acf3ec9144def35d5969d9b224c41",
                        StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsReplacedSource(AuthorZipSource source)
        {
            return source != null && ModNames.Any(x =>
                String.Equals(x, source.name, StringComparison.Ordinal));
        }

        internal static string PathIn(string folder)
        {
            return Path.Combine(folder, Name);
        }

        internal static bool Verify(string path, CancellationToken cancellation,
            Action<long, long> progress = null)
        {
            cancellation.ThrowIfCancellationRequested();
            CcmSaveArchive.NoLinks(path);
            if (!Data.CheckedAttributes(path).HasValue) return false;
            using (var stream = new FileStream(Data.IoPath(path), FileMode.Open,
                FileAccess.Read, FileShare.Read))
                return stream.Length == Bytes &&
                    String.Equals(Data.HashOpen(stream, cancellation, progress), Sha256,
                        StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasCompleteAlternatives(AuthorSourcePlan plan, string folder)
        {
            if (!Applies(plan) || !Directory.Exists(folder) ||
                !File.Exists(PathIn(folder)) ||
                new FileInfo(PathIn(folder)).Length != Bytes) return false;
            return plan.originalZips.Where(x => !IsReplacedSource(x)).All(x =>
                SiteAuthorSource.FindOriginal(x, folder) != null);
        }

        // Google Drive's public file is larger than its preview limit. Its
        // author-shared file endpoint accepts the normal confirmation flag.
        // Download only this exact pinned public blob, without arbitrary
        // redirects, user cookies or account permissions. Never use a
        // user-writable filename as proof of source authenticity.
        internal static string DownloadPinned(string targetFolder,
            Action<long, long> onProgress, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            CcmSaveArchive.NoLinks(targetFolder);
            if (!Directory.Exists(targetFolder))
                throw new DirectoryNotFoundException("안전한 원본 저장 폴더가 없습니다.");
            string output = PathIn(targetFolder);
            CcmSaveArchive.NoLinks(output);
            if (Data.CheckedAttributes(output).HasValue)
                throw new IOException("기존 원본 ZIP 파일은 덮어쓰지 않습니다.");
            var request = (HttpWebRequest)WebRequest.Create(DownloadUrl);
            request.Method = "GET";
            request.AllowAutoRedirect = false;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 35000;
            request.UserAgent = "CampaignHangar-OfficialCreator/1.0";
                using (cancellation.Register(delegate { request.Abort(); }))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK ||
                        response.ContentLength != Bytes ||
                        String.IsNullOrWhiteSpace(response.ContentType) ||
                        !response.ContentType.StartsWith("application/octet-stream",
                            StringComparison.OrdinalIgnoreCase) ||
                        String.IsNullOrWhiteSpace(response.Headers["Content-Disposition"]) ||
                        !response.Headers["Content-Disposition"].Contains(Name))
                        throw new InvalidDataException("공식 통합 모드 ZIP의 파일 정보가 다릅니다.");
                    PublishPinnedResponse(() => response.GetResponseStream(), Bytes,
                        Sha256, output, onProgress, cancellation);
                }
            return output;
        }

        internal static void PublishPinnedResponse(Func<Stream> openResponse, long bytes,
            string sha, string destination, Action<long, long> onProgress,
            CancellationToken cancellation)
        {
            if (bytes <= 0 || !System.Text.RegularExpressions.Regex.IsMatch(
                sha ?? "", @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("공식 ZIP 검증 정보가 올바르지 않습니다.");
            long lastNotified = 0;
            Data.WriteDownloadedZipVerified(openResponse, bytes, destination, p => {
                if (onProgress != null && (p.completed - lastNotified >= 64L * 1024 * 1024 ||
                    p.completed == bytes))
                {
                    lastNotified = p.completed;
                    onProgress(p.completed, bytes);
                }
            }, cancellation, sha);
        }
    }
}
