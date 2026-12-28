using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace CampaignHangar
{
    internal sealed class OfficialDownloadRequiresBrowserException : IOException
    {
        internal OfficialDownloadRequiresBrowserException() :
            base("공식 사이트에서 다운로드 확인이 필요합니다.") { }
    }
    // CASE 20. Site-owned, immutable installation contract for *creator*
    // originals + a separate approved Korean localization delta. The catalogue
    // is only metadata: none of these methods runs when a card is displayed.
    // Only the explicit InstallDedicated button invokes Install.
    internal static class SiteAuthorSource
    {
        static bool Sha(string value)
        {
            return value != null && Regex.IsMatch(value, "^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant);
        }
        internal static bool HasContract(Campaign item)
        {
            return item != null &&
                (!String.IsNullOrWhiteSpace(item.authorSourcePlanUrl) ||
                 !String.IsNullOrWhiteSpace(item.authorPatchUrl) ||
                 !String.IsNullOrWhiteSpace(item.authorSourceCampaignKey) ||
                 !String.IsNullOrWhiteSpace(item.authorSourcePlanSha256) ||
                 !String.IsNullOrWhiteSpace(item.authorPatchSha256) || item.authorPatchBytes != 0);
        }
        internal static bool Ready(Campaign item)
        {
            return HasContract(item) && item.kind == "dedicated" &&
                item.id != "sc-evo" && item.id != "synergy" &&
                item.id != "annihilation" && item.id != "odyssey-ko" &&
                Regex.IsMatch(item.authorSourceCampaignKey ?? "", "^[A-Za-z0-9][A-Za-z0-9_-]{0,99}$") &&
                DistributionPolicy.Https(item.officialPublisherPage) &&
                DedicatedLibrary.ReleaseUrl(item.authorSourcePlanUrl) &&
                DedicatedLibrary.ReleaseUrl(item.authorPatchUrl) &&
                item.authorSourcePlanUrl.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                item.authorPatchUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                Sha(item.authorSourcePlanSha256) && Sha(item.authorPatchSha256) &&
                item.authorPatchBytes > 0 && item.authorPatchBytes <= AuthorSourcePatch.MaximumPatchBytes &&
                DedicatedLibrary.ReleaseUrl(item.dedicatedManifestUrl) &&
                Sha(item.dedicatedManifestSha256) &&
                item.dedicatedInstallerVersion <= DedicatedLibrary.InstallerVersion;
        }
        internal static void Validate(Campaign item)
        {
            if (!Ready(item)) throw new InvalidDataException(
                "사이트 원작+한국어 패치의 승인된 HTTPS 설치 목록·원본 계획·패치 URL/SHA/크기 또는 제작자 출처가 없습니다.");
        }
        // JSON is pinned by the site and hosted as a release asset. No
        // untrusted redirect target is contacted, and no existing file is
        // overwritten. This is called only after an explicit Install click.
        internal static void DownloadPlanManifest(Campaign item, string output, CancellationToken cancellation)
        {
            Validate(item);
            cancellation.ThrowIfCancellationRequested();CcmSaveArchive.NoLinks(output);
            if(Data.CheckedAttributes(output).HasValue)throw new IOException("설치 계획을 기존 파일 위에 쓸 수 없습니다.");
            Uri address=new Uri(item.authorSourcePlanUrl);
            try
            {
            for (int redirect = 0; redirect < 6; redirect++)
            {
                cancellation.ThrowIfCancellationRequested();
                if(!DedicatedLibrary.ManifestResponseUri(address))throw new InvalidDataException("허용되지 않은 설치 계획 주소입니다.");
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.AllowAutoRedirect = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                request.UserAgent = "CampaignHangar-AuthorSource/1.0";
                using (cancellation.Register(() => request.Abort()))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if(!DedicatedLibrary.ManifestResponseUri(response.ResponseUri))
                        throw new InvalidDataException("설치 계획이 승인 배포 서버 밖으로 이동했습니다.");
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        address=DedicatedLibrary.ManifestRedirect(address,(int)response.StatusCode,response.Headers["Location"],redirect);
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > 1024 * 1024)
                        throw new InvalidDataException("설치 계획 다운로드 응답이 올바르지 않습니다.");
                    PinnedInstallMetadata.Receive<AuthorSourcePlan>(response.GetResponseStream,response.ContentLength,
                        output,item.authorSourcePlanSha256,p=>ValidatePlan(item,p),cancellation);
                    return;
                }
            }
            throw new InvalidDataException("설치 계획 리다이렉트가 너무 많습니다.");
            }
            catch{cancellation.ThrowIfCancellationRequested();throw;}
        }
        internal static void ValidatePlan(Campaign item, AuthorSourcePlan plan)
        {
            Validate(item);
            if (plan == null || plan.schema != 1 || plan.campaign != item.authorSourceCampaignKey ||
                !String.Equals(plan.patchSha256, item.authorPatchSha256, StringComparison.OrdinalIgnoreCase) ||
                plan.patchBytes != item.authorPatchBytes || plan.originalZips == null ||
                plan.originalZips.Count < 1 || plan.originalZips.Count > 32)
                throw new InvalidDataException("원본 설치 계획이 사이트의 캠페인·패치 고정값과 다릅니다.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in plan.originalZips)
            {
                if (source == null || String.IsNullOrEmpty(source.name) ||
                    Path.GetFileName(source.name) != source.name ||
                    !source.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    !names.Add(source.name) || source.bytes <= 0 ||
                    source.bytes > DistributionPolicy.MaximumBytes || !Sha(source.sha256) ||
                    !OriginalTranslatorSource.PublicPackageUrl(source.url))
                    throw new InvalidDataException("원작자 ZIP URL·파일명·용량·해시가 안전하지 않습니다.");
            }
        }
        // In a multi-package release every bundle must explicitly identify its
        // source entry -> final game path. Never guess which archive owns a map.
        internal static void ValidatePackageMapping(DedicatedRelease expected)
        {
            DedicatedLibrary.ValidateRelease(expected);
            if (expected.packages.Count > 1 && expected.packages.Any(b => b.entries == null))
                throw new InvalidDataException("여러 설치 ZIP의 파일별 설치 경로 대응표가 누락됐습니다.");
        }
        internal static void BuildTranslatedZipPackage(DedicatedRelease expected, int index,
            string prepared, string output, CancellationToken cancellation,
            Action<WorkProgress> progress = null)
        {
            ValidatePackageMapping(expected);
            CcmSaveArchive.NoLinks(output);
            if (index < 0 || index >= expected.packages.Count || Data.CheckedAttributes(output).HasValue)
                throw new InvalidDataException("설치 ZIP 출력 번호 또는 경로가 올바르지 않습니다.");
            var bundle = expected.packages[index];
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (bundle.entries != null)
                foreach (var entry in bundle.entries)
                    if (names.ContainsKey(entry.Value)) throw new InvalidDataException("패치 설치 항목이 중복됩니다.");
                    else names.Add(entry.Value, entry.Key);
            else
                foreach (var file in expected.files) names.Add(file.path, file.path);
            var files = expected.files.Where(f => names.ContainsKey(f.path))
                .OrderBy(f => f.path, StringComparer.Ordinal).ToArray();
            var work = new AuthorInstallProgress(progress, "translated-package-" + index,
                "한국어 설치 파일 준비", checked(files.Sum(f => f.bytes) * 2));
            int ordinal = 0;
            string part=output+".author-package-"+Guid.NewGuid().ToString("N")+".partial";
            using(var parents=new VerifiedRecycle.ParentPins(output))
            using(var staged=BulkCleanup.CreateDownloadStaging(part))
            {
                bool published=false;
                try
                {
                    using(var archive=new ZipArchive(staged,ZipArchiveMode.Create,true))
                    {
                        foreach(var file in files)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            string detail=(++ordinal)+" / "+files.Length+"개 · "+Path.GetFileName(file.path);
                            string path=Data.Under(Path.Combine(prepared,"prepared"),file.path);
                            CcmSaveArchive.NoLinks(path);
                            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
                            {
                                if(input.Length!=file.bytes||
                                    !String.Equals(work.HashOpen(input,cancellation,detail),file.sha256,StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("완성된 한국어 맵/모드가 검증값과 다릅니다: "+file.path);
                                input.Position=0;
                                var zipEntry=archive.CreateEntry(names[file.path],CompressionLevel.NoCompression);
                                using(var target=zipEntry.Open())
                                {
                                    var buffer=new byte[1024*1024];int n;
                                    while((n=input.Read(buffer,0,buffer.Length))>0)
                                    {
                                        cancellation.ThrowIfCancellationRequested();
                                        target.Write(buffer,0,n);work.Add(n);
                                    }
                                }
                            }
                        }
                    }
                    staged.Flush(true);
                    if(staged.Length<=0||staged.Length>DistributionPolicy.MaximumBytes)
                        throw new InvalidDataException("생성된 설치 ZIP 크기가 올바르지 않습니다.");
                    work.Report(work.Completed,"한국어 설치 파일 준비 완료",true);
                    cancellation.ThrowIfCancellationRequested();
                    parents.Verify();
                    BulkCleanup.RenameVerifiedHandle(staged,output);
                    published=true;
                }
                finally
                {
                    if(!published)
                        try{BulkCleanup.DiscardDownloadStaging(staged);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        internal static void BuildTranslatedZip(DedicatedRelease expected, string prepared, string output,
            CancellationToken cancellation)
        {
            ValidatePackageMapping(expected);
            if (expected.packages.Count != 1)
                throw new InvalidDataException("단일 ZIP 출력에는 단일 설치 패키지가 필요합니다.");
            BuildTranslatedZipPackage(expected, 0, prepared, output, cancellation);
        }
        internal static string ExplainInstallError(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var web = current as WebException;
                if (web != null)
                {
                    var response = web.Response as HttpWebResponse;
                    if (response != null && (response.StatusCode == HttpStatusCode.Forbidden ||
                        response.StatusCode == HttpStatusCode.Unauthorized))
                        return "캠페인 파일을 자동으로 받지 못했습니다. " +
                            "공식 사이트에서 직접 받아 다시 설치해 주세요. 기존 설치 파일은 그대로입니다.";
                    if (TransientWebError(web))
                        return "공식 다운로드 연결이 불안정하여 자동 재시도 후에도 완료되지 않았습니다. " +
                            "기존 설치본은 보존했습니다. 연결 상태를 확인한 뒤 다시 설치해 주세요.";
                }
                var message = current.Message ?? "";
                if (message.Contains("제작자 원본 ZIP의 SHA256") ||
                    message.Contains("원본 ZIP 해시·크기") ||
                    message.Contains("원본 MPQ 불일치") ||
                    message.Contains("원작 항목 버전/해시 불일치"))
                    return "원작 버전이 높아졌거나 변경되어 현재 한국어 패치와 맞지 않습니다. " +
                        "안전한 설치·실행을 진행할 수 없습니다. 문의해 주세요. 기존 설치본은 보존했습니다.";
                if (message.Contains("설치 목록의 SHA256") ||
                    message.Contains("사이트 원본 설치 계획의 SHA-256") ||
                    message.Contains("원본 설치 계획이 사이트의"))
                    return "사이트 설치 정보와 실제 배포 파일의 버전이 일치하지 않습니다. " +
                        "기존 설치본은 그대로 두었습니다. 문의해 주세요.";
                if (message.Contains("다운로드 크기 한도") || message.Contains("다운로드가 끝나기 전에"))
                    return "공식 다운로드가 중간에 끊겼습니다. 기존 설치본은 보존했습니다. 연결 상태를 확인한 뒤 다시 설치해 주세요.";
            }
            return ExplainAuthorSourceDownloadError(error);
        }
        static string ExplainAuthorSourceDownloadError(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var web = current as WebException;
                var response = web == null ? null : web.Response as HttpWebResponse;
                if (response != null && (response.StatusCode == HttpStatusCode.NotFound ||
                    response.StatusCode == HttpStatusCode.Gone))
                    return "원작자의 모드가 삭제되었습니다 문의해주세요";
                var invalid = current as InvalidDataException;
                if (invalid != null &&
                    (invalid.Message.Contains("SHA256") || invalid.Message.Contains("크기")))
                    return "원작자의 모드가 변경되었거나 다운로드 파일이 손상됐습니다. 문의해 주세요.";
            }
            return null;
        }
        internal static bool OfficialAccessDenied(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                if (current is OfficialDownloadRequiresBrowserException) return true;
                var web = current as WebException;
                var response = web == null ? null : web.Response as HttpWebResponse;
                if (response != null && BrowserFallbackStatus(response.StatusCode))
                    return true;
            }
            return false;
        }
        internal static bool BrowserFallbackStatus(HttpStatusCode code)
        {
            return code == HttpStatusCode.Forbidden || code == HttpStatusCode.Unauthorized ||
                (int)code == 429;
        }
        internal static void AcquireOriginals(AuthorSourcePlan plan, string originals,
            Action download, Func<AuthorSourcePlan, string> selectFolder,
            Action<WorkProgress> progress, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            CcmSaveArchive.NoLinks(originals);
            if(Data.CheckedAttributes(originals).HasValue)
                throw new IOException("원본 준비 경로가 이미 있습니다. 기존 자료를 변경하지 않습니다.");
            try { download(); }
            catch (Exception error)
            {
                if (!OfficialAccessDenied(error) || selectFolder == null) throw;
                if(Data.CheckedAttributes(originals).HasValue)
                    throw new IOException("원본 준비 경로에 다른 자료가 있습니다. 자동 삭제하지 않았습니다.",error);
                string selected = selectFolder(plan);
                cancellation.ThrowIfCancellationRequested();
                if (String.IsNullOrWhiteSpace(selected))
                    throw new OperationCanceledException("원작자 원본 ZIP 선택이 취소됐습니다.", cancellation);
                if (progress != null) progress(new WorkProgress("브라우저에서 받은 제작자 ZIP 검증"));
                CopyVerifiedOriginals(plan, selected, originals, cancellation);
            }
        }
        // Receipt names may include an audit date or CurseForge file ID.
        // Locate the exact publisher basename without renaming the user's ZIP.
        // Size is only discovery; every install still verifies the full digest.
        internal static IEnumerable<string> OriginalNames(AuthorZipSource source)
        {
            if (source == null || String.IsNullOrWhiteSpace(source.name)) yield break;
            var names = new List<string> { source.name };
            Uri uri;
            if (Uri.TryCreate(source.url, UriKind.Absolute, out uri) && uri.Scheme == "https")
                names.Add(Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath)));
            var prefix = Regex.Match(source.name, "^[0-9]{4,12}_(.+[.]zip)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (prefix.Success) names.Add(prefix.Groups[1].Value);
            foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
                if (!String.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name &&
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) yield return name;
        }
        internal static string FindOriginal(AuthorZipSource source, string folder)
        {
            foreach (string name in OriginalNames(source))
            {
                string path = Path.Combine(folder, name);
                if (File.Exists(path) && new FileInfo(path).Length == source.bytes) return path;
            }
            return null;
        }
        // UI discovery is only a convenience; the installation path always
        // verifies SHA-256 again before accepting any discovered ZIP.
        internal static bool FolderHasExpectedOriginals(AuthorSourcePlan plan, string folder)
        {
            if (plan == null || plan.originalZips == null || plan.originalZips.Count == 0 ||
                String.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
            if (NewTimeCombinedSource.HasCompleteAlternatives(plan, folder)) return true;
            return plan.originalZips.All(x => FindOriginal(x, folder) != null);
        }
        // A browser-downloaded creator ZIP is not trusted merely because its
        // filename matches. Re-check the pinned length and SHA before staging.
        internal static void CopyVerifiedOriginals(AuthorSourcePlan plan, string userFolder,
            string scratchOriginals, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (plan == null || plan.originalZips == null || plan.originalZips.Count == 0 ||
                String.IsNullOrWhiteSpace(userFolder) || !Directory.Exists(userFolder) ||
                Directory.Exists(scratchOriginals) || File.Exists(scratchOriginals))
                throw new InvalidDataException("받은 파일이 있는 폴더를 찾지 못했습니다. 다운로드 폴더를 다시 선택해 주세요.");
            string sourceRoot=Path.GetFullPath(userFolder).TrimEnd('\\');
            string destRoot=Path.GetFullPath(scratchOriginals).TrimEnd('\\');
            if(String.Equals(sourceRoot,destRoot,StringComparison.OrdinalIgnoreCase)||
                destRoot.StartsWith(sourceRoot+"\\",StringComparison.OrdinalIgnoreCase)||
                sourceRoot.StartsWith(destRoot+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("원본 폴더와 준비 경로가 겹칩니다.");
            CcmSaveArchive.NoLinks(sourceRoot);CcmSaveArchive.NoLinks(destRoot);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var source in plan.originalZips)
            {
                if(source==null||String.IsNullOrEmpty(source.name)||Path.GetFileName(source.name)!=source.name||
                    source.name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||!source.name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)||
                    source.bytes<=0||source.bytes>DistributionPolicy.MaximumBytes||!Sha(source.sha256)||!names.Add(source.name))
                    throw new InvalidDataException("설치에 필요한 파일 정보에 문제가 있습니다.");
            }
            bool googleCombined=NewTimeCombinedSource.HasCompleteAlternatives(plan,userFolder);
            using(var stage=new Storage.AuthorImportStage(destRoot))
            {
                foreach (var source in plan.originalZips)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (googleCombined && NewTimeCombinedSource.IsReplacedSource(source))
                        continue;
                    string input = FindOriginal(source, userFolder);
                    CopyPinnedOriginal(input,Data.Under(stage.DirectoryPath,source.name),
                        source.bytes,source.sha256,cancellation);
                }
                if (googleCombined)
                {
                    string input = NewTimeCombinedSource.PathIn(userFolder);
                    CopyPinnedOriginal(input,NewTimeCombinedSource.PathIn(stage.DirectoryPath),
                        NewTimeCombinedSource.Bytes,NewTimeCombinedSource.Sha256,cancellation);
                }
                cancellation.ThrowIfCancellationRequested();
                stage.Publish();
            }
        }
        static void CopyPinnedOriginal(string input,string output,long bytes,string sha,CancellationToken cancellation)
        {
            if(String.IsNullOrEmpty(input))throw new InvalidDataException("필요한 원본 ZIP을 찾지 못했습니다.");
            CcmSaveArchive.NoLinks(input);CcmSaveArchive.NoLinks(output);
            using(var reader=new FileStream(Data.IoPath(input),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                if(reader.Length!=bytes||!String.Equals(Data.HashOpen(reader,cancellation),sha,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("필요한 파일이 없거나 다른 버전입니다: "+Path.GetFileName(input));
                reader.Position=0;
                string part=output+".copy-"+Guid.NewGuid().ToString("N")+".partial";
                using(var parents=new VerifiedRecycle.ParentPins(output))
                using(var writer=BulkCleanup.CreateDownloadStaging(part))
                {
                    bool published=false;
                    try
                    {
                        var buffer=new byte[1024*1024];int n;
                        while((n=reader.Read(buffer,0,buffer.Length))>0)
                        {cancellation.ThrowIfCancellationRequested();writer.Write(buffer,0,n);}
                        writer.Flush(true);writer.Position=0;
                        if(writer.Length!=bytes||!String.Equals(Data.HashOpen(writer,cancellation),sha,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("원본 ZIP 복사본 검증에 실패했습니다.");
                        cancellation.ThrowIfCancellationRequested();parents.Verify();
                        BulkCleanup.RenameVerifiedHandle(writer,output);published=true;
                    }
                    finally
                    {
                        if(!published)try{BulkCleanup.DiscardDownloadStaging(writer);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
            }
        }
        internal static bool TransientWebError(WebException error)
        {
            if (error == null) return false;
            var response = error.Response as HttpWebResponse;
            if (response != null)
                return (int)response.StatusCode == 408 || (int)response.StatusCode == 429 ||
                    (int)response.StatusCode >= 500;
            return error.Status == WebExceptionStatus.Timeout ||
                error.Status == WebExceptionStatus.ConnectFailure ||
                error.Status == WebExceptionStatus.ReceiveFailure ||
                error.Status == WebExceptionStatus.ConnectionClosed ||
                error.Status == WebExceptionStatus.NameResolutionFailure;
        }
        internal static void RetryTransient(Action action, CancellationToken cancellation,
            Action<WorkProgress> progress, string label, Action cleanPartial = null)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                try { action(); return; }
                catch (WebException error)
                {
                    if (attempt != 0 || !TransientWebError(error)) throw;
                    cancellation.ThrowIfCancellationRequested();
                    if (cleanPartial != null) cleanPartial();
                    if (progress != null) progress(new WorkProgress(label + " · 연결 오류 자동 재시도 (1회)"));
                    if (cancellation.WaitHandle.WaitOne(500)) cancellation.ThrowIfCancellationRequested();
                }
            }
        }
        internal static long EstimateScratchBytes(AuthorSourcePlan plan, DedicatedRelease expected)
        {
            ValidatePackageMapping(expected);
            if (plan == null || plan.originalZips == null || plan.originalZips.Count == 0)
                throw new InvalidDataException("원본 설치 계획의 파일 크기를 확인할 수 없습니다.");
            // ZIP originals + the delta + prepared MPQs + uncompressed local
            // packages + install staging + room for metadata/backups.
            checked
            {
                long originals = plan.originalZips.Sum(x => x.bytes);
                long files = expected.files.Sum(x => x.bytes);
                return originals + plan.patchBytes + files * 3 + 512L * 1024 * 1024;
            }
        }
        static void RequireVolumeSpace(string root, long required)
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady) throw new IOException("설치 저장장치에 접근할 수 없습니다: " + root);
            if (drive.AvailableFreeSpace < required)
                throw new IOException(String.Format("설치할 디스크 여유 공간이 부족합니다. {0}: 약 {1:F1} GiB 필요, {2:F1} GiB 남음. 기존 설치본은 보존했습니다.",
                    root, required / (1024.0 * 1024 * 1024), drive.AvailableFreeSpace / (1024.0 * 1024 * 1024)));
        }
        internal static void CheckFreeSpace(AuthorSourcePlan plan, DedicatedRelease expected, string game, string storage)
        {
            long scratch = EstimateScratchBytes(plan, expected);
            long installed = checked(expected.files.Sum(x => x.bytes) + 256L * 1024 * 1024);
            string storageRoot = Path.GetPathRoot(Path.GetFullPath(storage));
            string gameRoot = Path.GetPathRoot(Path.GetFullPath(game));
            if (String.Equals(storageRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
                RequireVolumeSpace(storageRoot, checked(scratch + installed));
            else
            {
                RequireVolumeSpace(storageRoot, scratch);
                RequireVolumeSpace(gameRoot, installed);
            }
        }
        // Shared final stage for the published source-install path and the
        // development-only private QA catalogue. Both use the same Korean
        // MPQ reapply, generated ZIP verification and dedicated installer.
        internal static void InstallVerifiedPrepared(DedicatedRelease expected,
            string expectedFile, string planFile, string patch, string originals,
            string scratch, string game, string storage, string manifestIdentity,
            Action<WorkProgress> progress, CancellationToken cancellation,
            Func<DedicatedConflict, bool> confirmConflict,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval,
            Action<DedicatedRelease> beforeInstall = null, Storage.InstallWorkScope workScope = null)
        {
            cancellation.ThrowIfCancellationRequested();
            if (progress != null) progress(new WorkProgress("한국어 패치 적용 및 파일 확인"));
            string prepared = Path.Combine(scratch, "translated");
            var stagedHashes=AuthorSourcePatch.Stage(planFile, patch, originals, expectedFile,
                prepared,
                true, cancellation, progress);
            if (stagedHashes == null || stagedHashes.Count != expected.files.Count ||
                stagedHashes.Select(f => f.path).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                expected.files.Count)
                throw new InvalidDataException("재적용한 맵·모드 설치 확인 목록이 일치하지 않습니다.");
            var stagedByPath = stagedHashes.ToDictionary(f => f.path,
                StringComparer.OrdinalIgnoreCase);
            foreach (var target in expected.files)
            {
                AuthorPreparedFileHash verified;
                if (!stagedByPath.TryGetValue(target.path, out verified))
                    throw new InvalidDataException("재적용한 맵·모드가 설치 목록에 없습니다: " + target.path);
                target.bytes = verified.bytes;
                target.sha256 = verified.sha256;
                if(workScope!=null)
                    workScope.RecordVerified(Data.Under(Path.Combine(prepared,"prepared"),verified.path),
                        verified.sha256,cancellation);
            }
            if(workScope!=null)
            {
                string receipt=Path.Combine(prepared,"verified-output-files.json");
                string receiptSha;
                using(var digest=System.Security.Cryptography.SHA256.Create())
                    receiptSha=BitConverter.ToString(digest.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                        Data.Json.Serialize(stagedHashes)))).Replace("-","").ToLowerInvariant();
                workScope.RecordVerified(receipt,receiptSha,cancellation);
            }
            DedicatedLibrary.ValidateRelease(expected);
            string zipFolder = Path.Combine(scratch, "translated-install");
            Directory.CreateDirectory(zipFolder);
            var installedRelease = Data.Json.Deserialize<DedicatedRelease>(Data.Json.Serialize(expected));
            var archives = new List<string>();
            for (int index = 0; index < expected.packages.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                string zip = Path.Combine(zipFolder, "translated-" + (index + 1).ToString("D2") + ".zip");
                BuildTranslatedZipPackage(expected, index, prepared, zip, cancellation, progress);
                CcmSaveArchive.NoLinks(zip);
                using(var generated=new FileStream(Data.IoPath(zip),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    installedRelease.packages[index].bytes=generated.Length;
                    var verify=new AuthorInstallProgress(progress,"translated-zip-check-"+index,
                        "설치 파일 최종 확인",generated.Length);
                    installedRelease.packages[index].sha256=verify.HashOpen(generated,cancellation,
                        "한국어 설치 파일 "+(index+1)+" / "+expected.packages.Count+"개");
                    if(workScope!=null)workScope.RecordOpen(zip,generated,installedRelease.packages[index].sha256);
                }
                archives.Add(zip);
            }
            DedicatedLibrary.ValidateRelease(installedRelease);
            cancellation.ThrowIfCancellationRequested();
            if (progress != null) progress(new WorkProgress("검증 완료 · 안전 설치"));
            if (beforeInstall != null) beforeInstall(installedRelease);
            new DedicatedLibrary(storage).InstallArchives(installedRelease, manifestIdentity,
                archives, game, progress, cancellation
                ,
                confirmConflict, null, confirmRemoval);
        }
        internal static void Install(Campaign item, string game, string storage,
            Action<WorkProgress> progress, CancellationToken cancellation,
            Func<DedicatedConflict, bool> confirmConflict = null,
            Func<IReadOnlyList<DedicatedConflict>, bool> confirmRemoval = null,
            Func<AuthorSourcePlan, string> selectDownloadedOriginalFolder = null)
        {
            Validate(item);
            if (!File.Exists(Path.Combine(game, "StarCraft II.exe")))
                throw new InvalidOperationException("스타크래프트 II 폴더를 먼저 선택해 주세요.");
            ExternalCampaigns.RequireGameClosed(game);
            AuthorSourcePatch.VerifyNativeLibrary();
            string scratch = Data.Under(storage, "author-source-work/" + Guid.NewGuid().ToString("N"));
            using(var workScope=new Storage.InstallWorkScope(scratch))
            {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var library = new DedicatedLibrary(storage);
                if (progress != null) progress(new WorkProgress("승인된 설치 목록 확인"));
                DedicatedRelease expected = null;
                RetryTransient(() => { expected = library.FetchRelease(item, scratch, cancellation); },
                    cancellation, progress, "설치 목록");
                string expectedFile=Path.Combine(scratch,"release.json");
                using(var approvedRelease=PinnedInstallMetadata.Open<DedicatedRelease>(expectedFile,
                    item.dedicatedManifestSha256,r=>{ValidatePackageMapping(r);if(r.id!=item.id)throw new InvalidDataException("다른 캠페인의 설치 목록입니다.");},cancellation))
                {
                expected=DedicatedLibrary.NormalizeOdysseyLayout(approvedRelease.Value);
                workScope.RecordVerified(expectedFile,item.dedicatedManifestSha256,cancellation);
                string planFile = Path.Combine(scratch, "author-plan.json");
                RetryTransient(() => DownloadPlanManifest(item, planFile, cancellation),
                    cancellation, progress, "설치 계획");
                using(var approvedPlan=PinnedInstallMetadata.Open<AuthorSourcePlan>(planFile,
                    item.authorSourcePlanSha256,p=>ValidatePlan(item,p),cancellation))
                {
                var plan=approvedPlan.Value;
                workScope.RecordVerified(planFile,item.authorSourcePlanSha256,cancellation);
                CheckFreeSpace(plan, expected, game, storage);
                string patch = Path.Combine(scratch, "koKR-delta.zip");
                RetryTransient(() => DedicatedLibrary.Download(item.authorPatchUrl, patch, item.authorPatchBytes,
                    item.authorPatchSha256.ToLowerInvariant(), progress, cancellation),
                    cancellation, progress, "한국어 패치");
                workScope.RecordVerified(patch,item.authorPatchSha256,cancellation);
                if (progress != null) progress(new WorkProgress("제작자 공식 ZIP 검증·다운로드"));
                var originals = Path.Combine(scratch, "originals");
                try
                {
                    AcquireOriginals(plan, originals,
                        () => RetryTransient(() => AuthorSourcePatch.DownloadPlan(planFile, originals,
                            progress, cancellation, true), cancellation, progress, "제작자 공식 ZIP"),
                        selectDownloadedOriginalFolder, progress, cancellation);
                }
                catch (InvalidDataException error)
                {
                    if (error.Message.Contains("다운로드 파일의 SHA256"))
                        throw new InvalidDataException("제작자 원본 ZIP의 SHA256이 한국어 패치 대응 버전과 다릅니다.", error);
                    throw;
                }
                // Re-read only the pinned approved plan, not a model that
                // a browser-selection callback could have mutated.
                plan=Data.Read<AuthorSourcePlan>(planFile);
                bool combined=NewTimeCombinedSource.HasCompleteAlternatives(plan,originals);
                foreach(var source in plan.originalZips)
                    if(!combined||!NewTimeCombinedSource.IsReplacedSource(source))
                        workScope.RecordVerified(Data.Under(originals,source.name),source.sha256,cancellation);
                if(combined)
                    workScope.RecordVerified(NewTimeCombinedSource.PathIn(originals),NewTimeCombinedSource.Sha256,cancellation);
                InstallVerifiedPrepared(expected, expectedFile,
                    planFile, patch, originals, scratch, game, storage,
                    item.dedicatedManifestSha256, progress, cancellation,
                    confirmConflict, confirmRemoval
                    , null, workScope);
                }
                }
            }
            catch (Exception error)
            {
                string explanation = ExplainInstallError(error);
                if (explanation != null) throw new IOException(explanation, error);
                throw;
            }
            finally
            {
                try{workScope.Cleanup();}
                catch(IOException error){Console.Error.WriteLine("CASE20 scratch cleanup deferred: "+error.Message);}
                catch(UnauthorizedAccessException error){Console.Error.WriteLine("CASE20 scratch cleanup deferred: "+error.Message);}
            }
            }
        }
    }
}
