using System;
using System.IO;

namespace CampaignHangar
{
    // Separate wall clock: the dashboard counts every running SC2 process,
    // independently of the current campaign's mission-only clock.
    public sealed class ProcessTimeState
    {
        public double seconds { get; set; }
    }
    public sealed class ProcessTimeStore
    {
        sealed class SavedTime
        {
            public double? seconds { get; set; }
        }
        readonly string file;
        MoveJournalWriter.JournalProof recordProof;
        string lastProcess;
        double lastTick, pending, seconds;
        bool initialized;
        public ProcessTimeStore(string storage, double historicalSeconds)
        {
            file = Path.Combine(storage, "sc2-process-total.json");
            var saved = Library.ReadBoundJson<SavedTime>(file,1024*1024,out recordProof);
            bool exists=recordProof!=null;
            if (exists && (saved == null || !saved.seconds.HasValue))
                throw new InvalidDataException("전체 실행시간 기록에 시간 값이 없습니다.");
            if (saved != null && (Double.IsInfinity(saved.seconds.Value) ||
                Double.IsNaN(saved.seconds.Value) || saved.seconds.Value < 0))
                throw new InvalidDataException("스타2 전체 시간 기록이 손상됐습니다.");
            seconds = Math.Max(historicalSeconds, saved == null ? 0 : saved.seconds.Value);
        }
        public sealed class StartupCanceledException : OperationCanceledException
        {
            public StartupCanceledException() : base("실행시간 기록 복구를 취소했습니다. 원본 기록은 변경하지 않았습니다.") { }
        }
        public static ProcessTimeStore OpenForStartup(string storage, double historicalSeconds,
            Func<string, bool> confirmRecovery, Action<string> notify)
        {
            try { return new ProcessTimeStore(storage, historicalSeconds); }
            catch (Exception error)
            {
                // Only malformed data is recoverable here. Access and IO failures
                // must reach startup diagnostics without resetting any statistics.
                if (!IsMalformedRecord(error)) throw;
                string file = Path.Combine(storage, "sc2-process-total.json");
                CcmSaveArchive.NoLinks(file);
                string backup = file + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") +
                    "-" + Guid.NewGuid().ToString("N");
                MoveJournalWriter.JournalProof originalProof;
                byte[] damaged=Library.ReadProtectedStateBytes(file,1024*1024,out originalProof);
                if(originalProof==null)throw new IOException("실행시간 원본 기록이 사라졌습니다.");
                var backupProof=Library.PublishProtectedStateBytes(backup,damaged,null);
                Library.RequireOptionalStateProof(file,originalProof);
                if (Double.IsNaN(historicalSeconds) || Double.IsInfinity(historicalSeconds) || historicalSeconds < 0)
                    throw new InvalidDataException("캠페인별 시간 합계가 올바르지 않아 복구하지 않았습니다. 원본 백업: " + backup, error);
                string question = "스타2 전체 실행시간 기록을 읽을 수 없습니다. 손상 원본을 백업했습니다.\n\n" +
                    backup + "\n\n기존 캠페인별 플레이시간 합계(" + historicalSeconds.ToString("0") +
                    "초)를 기준으로 복구하고 실행할까요?\n" +
                    "캠페인 밖에서 실행한 시간 등이 빠져 손상 전 전체 시간과 다를 수 있습니다.\n" +
                    "캠페인별 기록·게임·Bank·Save는 변경하지 않습니다. 취소하면 원본 기록을 그대로 둡니다.";
                if (confirmRecovery == null || !confirmRecovery(question)) throw new StartupCanceledException();
                Library.RequireOptionalStateProof(backup,backupProof);
                StartupRecords.ReplaceBound(file,originalProof,new ProcessTimeState { seconds = historicalSeconds },
                    file+".previous-"+Guid.NewGuid().ToString("N"));
                var recovered = new ProcessTimeStore(storage, historicalSeconds);
                if (notify != null) notify("캠페인별 플레이시간 합계로 전체 실행시간을 복구했습니다. 손상 전 전체 시간과 다를 수 있습니다.\n원본 백업: " + backup);
                return recovered;
            }
        }
        static bool IsMalformedRecord(Exception error)
        {
            // JavaScriptSerializer wraps numeric conversion failures in a plain
            // Exception whose inner exception is FormatException/OverflowException.
            for (Exception current = error; current != null; current = current.InnerException)
            {
                if (current is IOException && !(current is InvalidDataException)) return false;
                if (current is UnauthorizedAccessException) return false;
                if (current is ArgumentException || current is InvalidOperationException ||
                    current is InvalidDataException || current is FormatException || current is OverflowException) return true;
            }
            return false;
        }
        public double Seconds { get { return seconds; } }
        public void Observe(string process, double now)
        {
            if (initialized && process != null && process == lastProcess && now >= lastTick)
            {
                double delta = now - lastTick;
                seconds += delta; pending += delta;
            }
            bool ended = initialized && lastProcess != null && process != lastProcess;
            lastProcess = process;
            lastTick = now;
            initialized = true;
            if (pending >= 60 || (ended && pending > 0)) Flush();
        }
        public void Flush()
        {
            if (pending <= 0) return;
            recordProof=ResetOwnedArtifact.WriteBoundJson(file,new ProcessTimeState { seconds = seconds },"process-time",recordProof);
            pending = 0;
        }
    }
    internal static class StartupRecords
    {
        static string Digest(byte[] bytes)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal static void Replace(string path,string expected,object value,string preserved)
        {
            CcmSaveArchive.NoLinks(path);
            var prior=expected==null?null:MoveJournalWriter.ReadProof(path);
            if(prior!=null&&prior.sha!=expected)throw new IOException("교체할 이전 기록이 변경되었습니다.");
            ReplaceBound(path,prior,value,preserved);
        }
        internal static PublicationProof ReplaceBound(string path,MoveJournalWriter.JournalProof prior,object value,string preserved,
            Action<MoveJournalWriter.JournalProof> recordCandidate=null)
        {
            Library.RequireOptionalStateProof(path,prior);
            string temp=Data.Under(Path.GetDirectoryName(path),".record-"+Guid.NewGuid().ToString("N")+".tmp");
            byte[] data=System.Text.Encoding.UTF8.GetBytes(Data.Json.Serialize(value));
            MoveJournalWriter.JournalProof candidate;
            using(var output=BulkCleanup.CreateDownloadStaging(temp))
            {
                output.Write(data,0,data.Length);output.Flush(true);
                candidate=new MoveJournalWriter.JournalProof{sha=Digest(data),identity=BulkCleanup.FileIdentity(output)};
            }
            if(recordCandidate!=null)recordCandidate(candidate);
            return PublishPreparedWithProof(path,prior==null?null:prior.sha,temp,candidate.sha,preserved,prior,candidate);
        }
        static void VerifyOpen(FileStream stream,string expected)
        {
            stream.Position=0;
            BulkCleanup.FileIdentity(stream);
            if(Data.HashOpen(stream,System.Threading.CancellationToken.None)!=expected)
                throw new IOException("교체할 기록의 SHA가 변경됐습니다. 기록을 보존합니다.");
        }
        static void VerifyNamed(string path,string expected,string identity)
        {
            CcmSaveArchive.NoLinks(path);
            using(var file=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if(BulkCleanup.FileIdentity(file)!=identity)
                    throw new IOException("교체할 기록의 실제 파일이 변경됐습니다.");
                VerifyOpen(file,expected);
            }
        }
        // The replacement preserves the actual displaced file, not just a
        // copy of what was read earlier. Cooperating preference writers are
        // excluded by the caller's shared lock. A noncooperating rename in
        // the last OS-call window is detected by the displaced SHA; neither
        // the displaced bytes nor the earlier approved copy is discarded.
        internal static void PublishPrepared(string path,string expectedOld,string prepared,string expectedNew,string displaced)
        {PublishPreparedWithProof(path,expectedOld,prepared,expectedNew,displaced,null,null);}
        internal sealed class PublicationProof
        {
            internal MoveJournalWriter.JournalProof published,displaced;
        }
        internal static PublicationProof PublishPreparedWithProof(string path,string expectedOld,string prepared,string expectedNew,string displaced,
            MoveJournalWriter.JournalProof oldProof,MoveJournalWriter.JournalProof preparedProof)
        {
            CcmSaveArchive.NoLinks(path);CcmSaveArchive.NoLinks(prepared);
            var result=new PublicationProof();
            using(var pathParents=new VerifiedRecycle.ParentPins(path))
            using(var preparedParents=new VerifiedRecycle.ParentPins(prepared))
            {
                if(expectedOld==null)
                {
                    using(var candidate=BulkCleanup.OpenZipForRename(prepared))
                    {
                        VerifyOpen(candidate,expectedNew);
                        string identity=BulkCleanup.FileIdentity(candidate);
                        if(preparedProof!=null&&preparedProof.identity!=identity)
                            throw new IOException("교체 준비 파일의 식별 정보가 변경되었습니다.");
                        pathParents.Verify();preparedParents.Verify();
                        if(Data.CheckedAttributes(path).HasValue)
                            throw new IOException("새 설정 경로에 다른 기록이 생겼습니다. 덮어쓰지 않습니다.");
                        BulkCleanup.RenameVerifiedHandle(candidate,path);
                        result.published=new MoveJournalWriter.JournalProof{sha=expectedNew,identity=BulkCleanup.FileIdentity(candidate)};
                    }
                }
                else
                {
                    if(String.IsNullOrWhiteSpace(displaced))
                        throw new IOException("이전 기록을 보존할 경로가 필요합니다.");
                    CcmSaveArchive.NoLinks(displaced);
                    using(var displacedParents=new VerifiedRecycle.ParentPins(displaced))
                    using(var original=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                    {
                        VerifyOpen(original,expectedOld);
                        string originalId=BulkCleanup.FileIdentity(original);
                        if(oldProof!=null&&originalId!=oldProof.identity)
                            throw new IOException("교체 대상 원본의 식별 정보가 변경되었습니다.");
                        string preparedId;
                        using(var candidate=new FileStream(Data.IoPath(prepared),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                        {
                            VerifyOpen(candidate,expectedNew);
                            preparedId=BulkCleanup.FileIdentity(candidate);
                            if(preparedProof!=null&&preparedId!=preparedProof.identity)
                                throw new IOException("교체 준비 파일의 식별 정보가 변경되었습니다.");
                        }
                        if(Data.CheckedAttributes(displaced).HasValue)
                            throw new IOException("이전 기록 보존 경로가 이미 존재합니다.");
                        pathParents.Verify();preparedParents.Verify();displacedParents.Verify();
                        VerifyNamed(path,expectedOld,originalId);
                        VerifyNamed(prepared,expectedNew,preparedId);
                        File.Replace(Data.IoPath(prepared),Data.IoPath(path),Data.IoPath(displaced));
                        result.published=MoveJournalWriter.ReadProof(path);
                        result.displaced=MoveJournalWriter.ReadProof(displaced);
                        MoveJournalWriter.RequireProof(result.published,
                            new MoveJournalWriter.JournalProof{sha=expectedNew,identity=preparedId},true);
                        MoveJournalWriter.RequireProof(result.displaced,
                            new MoveJournalWriter.JournalProof{sha=expectedOld,identity=originalId},true);
                    }
                }
                MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(path),result.published);
                if(Data.CheckedAttributes(prepared).HasValue)
                    throw new IOException("새 기록의 게시 상태가 변경됐습니다. 기존 보존 기록을 확인하세요.");
            }
            return result;
        }
    }
    // Failure-only diagnostics: no periodic writes, uploads or automatic resets.
    internal static class StartupDiagnostics
    {
        internal static string BuildReport(Exception error)
        {
            return "CampaignHangar startup\r\nUTC: " + DateTime.UtcNow.ToString("o") +
                "\r\nExecutable: " + System.Windows.Forms.Application.ExecutablePath +
                "\r\nCLR: " + Environment.Version + "\r\n\r\n" + error;
        }
        internal static string WriteLog(string directory, string report)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "startup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") +
                "-" + Guid.NewGuid().ToString("N") + ".txt");
            ResetOwnedArtifact.WriteNewLog(path,report);
            return path;
        }
        internal static string SaveReport(string primary, string fallback, string report)
        {
            try { return WriteLog(primary, report); }
            catch (Exception first)
            {
                try { return WriteLog(fallback, report); }
                catch (Exception second) { return "로그 저장 실패: " + first.Message + " / " + second.Message; }
            }
        }
        internal static void Show(Exception error)
        {
            string report = BuildReport(error);
            string log = SaveReport(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppChannel.Profile, "startup-diagnostics"), Path.Combine(Path.GetTempPath(), "CampaignHangar-startup-diagnostics"), report);
            using (var form = new System.Windows.Forms.Form { Text = "격납고 실행 오류", Width = 760, Height = 480,
                StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen, MinimizeBox = false })
            {
                var details = new System.Windows.Forms.TextBox { Multiline = true, ReadOnly = true,
                    ScrollBars = System.Windows.Forms.ScrollBars.Both, WordWrap = false, Dock = System.Windows.Forms.DockStyle.Fill,
                    Text = "격납고를 실행하지 못했습니다.\r\n개인 폴더 경로가 포함될 수 있으니 공개 게시 전 확인하세요.\r\n" +
                        "로그: " + log + "\r\n\r\n" + report };
                var buttons = new System.Windows.Forms.FlowLayoutPanel { Dock = System.Windows.Forms.DockStyle.Bottom, Height = 48 };
                var copy = new System.Windows.Forms.Button { Text = "오류 내용 복사", AutoSize = true };
                copy.Click += delegate { try { System.Windows.Forms.Clipboard.SetText(details.Text); }
                    catch (Exception e) { System.Windows.Forms.MessageBox.Show("복사 실패: " + e.Message); } };
                var safe = new System.Windows.Forms.Button { Text = "안전 모드로 진단", AutoSize = true };
                safe.Click += delegate { AppUninstall.ShowSafeMode(AppDomain.CurrentDomain.BaseDirectory); };
                var close = new System.Windows.Forms.Button { Text = "닫기", AutoSize = true, DialogResult = System.Windows.Forms.DialogResult.Cancel };
                buttons.Controls.Add(safe); buttons.Controls.Add(copy); buttons.Controls.Add(close); form.Controls.Add(details); form.Controls.Add(buttons);
                form.CancelButton = close; form.ShowDialog();
            }
        }
    }

}
