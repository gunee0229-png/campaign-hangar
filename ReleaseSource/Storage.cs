using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace CampaignHangar
{
    public sealed class StoragePreference
    {
        public string path { get; set; }
        public string gameRoot { get; set; }
        public string downloadsPath { get; set; }
    }
    public sealed class WorkProgress
    {
        public string stage;
        public long completed, total;
        public bool bytes;
        public string phaseKey, detail;
        public WorkProgress(string stage, long completed = 0, long total = 0, bool bytes = false)
        { this.stage = stage; this.completed = completed; this.total = total; this.bytes = bytes; }
    }
    // A transition can spend minutes hashing a single container on a slow disk.
    // Report the real phase and bytes read, without changing the digest or
    // borrowing the cancellation token of a different transaction.
    internal sealed class TransitionIoProgress : IDisposable
    {
        [ThreadStatic] static TransitionIoProgress current;
        readonly TransitionIoProgress previous;
        readonly Action<WorkProgress> report;
        string stage = "전환 준비 중";
        long last;
        TransitionIoProgress(Action<WorkProgress> callback)
        {previous=current;report=callback;current=this;}
        internal static IDisposable Enter(Action<WorkProgress> callback)
        {return callback==null?null:new TransitionIoProgress(callback);}
        internal static Action<WorkProgress> CurrentReporter
        {get{return current==null?null:current.report;}}
        internal static void SetStageWithoutCallback(string text)
        {if(current!=null)current.stage=text;}
        public void Dispose(){if(Object.ReferenceEquals(current,this))current=previous;}
        internal static void Mark(string text,long completed=0,long total=0,string detail=null)
        {
            var value=current;if(value==null)return;
            value.stage=text;
            value.report(new WorkProgress(text,completed,total){phaseKey="transition-phase",detail=detail});
            value.last=System.Diagnostics.Stopwatch.GetTimestamp();
        }
        internal static void Step(long completed,long total,string detail=null)
        {
            var value=current;if(value==null)return;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(completed!=total&&now-value.last<System.Diagnostics.Stopwatch.Frequency/2)return;
            value.last=now;
            value.report(new WorkProgress(value.stage,completed,total){phaseKey="transition-phase",detail=detail});
        }
        internal static void TreeStep(long completed,string detail)
        {
            var value=current;if(value==null)return;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(now-value.last<System.Diagnostics.Stopwatch.Frequency/2)return;
            value.last=now;
            value.report(new WorkProgress(value.stage+" · 컨테이너 검증",completed,0){
                phaseKey="transition-tree",detail=detail});
        }
        internal static Action<long,long> CopyProgress(Stream stream)
        {
            var value=current;var file=stream as FileStream;
            if(value==null||file==null||!file.CanSeek||file.Length<4L*1024*1024)return null;
            string name=Path.GetFileName(Data.DisplayPath(file.Name));
            return (done,total)=>{
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                if(done!=total&&now-value.last<System.Diagnostics.Stopwatch.Frequency/2)return;
                value.last=now;
                value.report(new WorkProgress(value.stage+" · 파일 복사",done,total,true){
                    phaseKey="transition-copy",detail=name});
            };
        }
        internal static Action<long,long> HashProgress(Stream stream)
        {
            var value=current;var file=stream as FileStream;
            if(value==null||file==null||!file.CanSeek||file.Length<4L*1024*1024)return null;
            string name=Path.GetFileName(Data.DisplayPath(file.Name));
            return (done,total)=>{
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                if(now-value.last<System.Diagnostics.Stopwatch.Frequency/2)return;
                value.last=now;
                value.report(new WorkProgress(value.stage+" · 파일 검증",done,total,true){
                    phaseKey="transition-file",detail=name});
            };
        }
    }

    // Report() is called on the worker. Only one UI callback may be pending;
    // its value is the latest *measured* progress, not a simulated counter.
    // Completion closes the dispatcher so a queued callback cannot repaint
    // a completed/next operation.
    internal sealed class WorkProgressDispatch : IDisposable
    {
        readonly object sync=new object();
        readonly Action<Action> schedule;
        readonly Action<WorkProgress> display;
        WorkProgress latest;
        bool queued,closed;
        internal WorkProgressDispatch(Action<Action> schedule,Action<WorkProgress> display)
        {
            if(schedule==null||display==null)throw new ArgumentNullException();
            this.schedule=schedule;this.display=display;
        }
        internal void Report(WorkProgress value)
        {
            if(value==null)return;
            lock(sync)
            {
                if(closed)return;
                latest=value;
                if(queued)return;
                queued=true;
            }
            try{schedule(Drain);}
            catch{lock(sync){queued=false;}throw;}
        }
        void Drain()
        {
            WorkProgress value;
            lock(sync)
            {
                queued=false;value=closed?null:latest;latest=null;
            }
            if(value!=null)display(value);
        }
        public void Dispose()
        {
            lock(sync){closed=true;latest=null;}
        }
    }
    public sealed class StorageMoveResult
    {
        public string backup, warning;
    }
    public sealed class WindowPreference
    {
        public int? left {get;set;}
        public int? top {get;set;}
        public int width { get; set; }
        public int height { get; set; }
        public bool maximized { get; set; }
    }
    public sealed class ApplyPreference
    {
        public bool showConfirmation { get; set; }
        public bool autoApplyAfterInstall { get; set; }
        public bool autoLaunchAfterInstall { get; set; }
        public bool autoRemovePreviousVersions { get; set; }
        public bool autoDeleteDownloadedZip { get; set; }
        public ApplyPreference() { showConfirmation = true; }
        internal static ApplyPreference Load(string path,out MoveJournalWriter.JournalProof proof)
        {
            var value=Library.ReadBoundJson<ApplyPreference>(path,1024*1024,out proof);
            if(proof!=null&&value==null)throw new InvalidDataException("캠페인 적용 설정 형식을 확인해 주세요.");
            return value??new ApplyPreference();
        }
        internal static MoveJournalWriter.JournalProof Save(string path,ApplyPreference value,MoveJournalWriter.JournalProof proof)
        {
            return ResetOwnedArtifact.WriteBoundJson(path,value,"apply-options",proof);
        }
    }
    public static class WindowSize
    {
        public static void Save(Form form, string path)
        {
            var bounds=form.WindowState==FormWindowState.Normal?form.Bounds:form.RestoreBounds;
            string name=Path.GetFileName(path);
            string kind=name=="window.json"?"main-window":name=="work-progress-window.json"?"work-window":"dialog-window";
            ResetOwnedArtifact.WriteJson(path, new WindowPreference {left=bounds.Left,top=bounds.Top,
                width=bounds.Width,height=bounds.Height,maximized=form.WindowState==FormWindowState.Maximized},kind);
        }
        public static void Restore(Form form, string path)
        {
            if (!File.Exists(path)) return;
            Restore(form,Data.Read<WindowPreference>(path));
        }
        public static void Restore(Form form, WindowPreference value)
        {
            if (value.width <= 0 || value.height <= 0) throw new InvalidDataException("저장된 창 크기가 올바르지 않습니다.");
            var saved=new Rectangle(value.left??form.Left,value.top??form.Top,value.width,value.height);
            var screen=(value.left.HasValue&&value.top.HasValue?Screen.FromRectangle(saved):Screen.FromControl(form)).WorkingArea;
            int maxWidth=form.MaximumSize.Width>0?Math.Min(screen.Width,form.MaximumSize.Width):screen.Width;
            int maxHeight=form.MaximumSize.Height>0?Math.Min(screen.Height,form.MaximumSize.Height):screen.Height;
            form.Size = new Size(Math.Max(form.MinimumSize.Width, Math.Min(maxWidth, value.width)),
                Math.Max(form.MinimumSize.Height, Math.Min(maxHeight, value.height)));
            if(value.left.HasValue&&value.top.HasValue){
                form.StartPosition=FormStartPosition.Manual;
                form.Location=new Point(Math.Max(screen.Left,Math.Min(screen.Right-form.Width,value.left.Value)),
                    Math.Max(screen.Top,Math.Min(screen.Bottom-form.Height,value.top.Value)));
            }
            if (value.maximized&&form.MaximizeBox) form.WindowState = FormWindowState.Maximized;
        }
    }
    public static partial class Storage
    {
        public static readonly string LegacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CampaignHangar-Preview");
        public static readonly string PreferenceFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CampaignHangar", "storage.json");
        public static readonly string DownloadPreferenceFile = Path.Combine(Path.GetDirectoryName(PreferenceFile), "downloads.json");
        public const string RelocationWarning = "보관소는 StarCraft II 게임 폴더 안이나 그 하위 폴더로 지정하지 마세요.\n게임과 다른 드라이브로 보관소를 변경하면 캠페인 교체 시간이 오래 걸릴 수 있습니다.";
        public static string[] BankDirectories(string documents)
        {
            if (String.IsNullOrWhiteSpace(documents) || !Path.IsPathRooted(documents))
                throw new ArgumentException("문서 폴더의 전체 경로가 필요합니다.");
            string accounts = Path.Combine(documents, "StarCraft II", "Accounts");
            if (!Directory.Exists(accounts)) return new string[0];
            var result = new List<string>();
            foreach (string account in Directory.GetDirectories(accounts))
                foreach (string profile in Directory.GetDirectories(account))
                {
                    string banks = Path.Combine(profile, "Banks");
                    if (Directory.Exists(banks)) result.Add(banks);
                }
            return result.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        public static string DefaultForGame(string gameRoot)
        {
            gameRoot = Path.GetFullPath(gameRoot);
            if (!File.Exists(Path.Combine(gameRoot, "StarCraft II.exe")))
                throw new IOException("StarCraft II.exe가 있는 게임 폴더를 먼저 선택해 주세요.");
            return Path.Combine(Directory.GetParent(gameRoot.TrimEnd('\\')).FullName, AppChannel.StorageFolder);
        }

        public static string DefaultDownloadsForGame(string gameRoot)
        {
            return Path.Combine(Path.GetFullPath(gameRoot), AppChannel.DownloadsFolder);
        }

        // Permission errors must never silently switch the campaign library
        // or downloads to a different directory. Tell the user how to retry.
        internal static string AccessDeniedGuidance(string storagePath, string downloadsPath)
        {
            return "파일 또는 폴더에 접근하지 못해 작업을 완료하지 못했습니다.\n" +
                "1. 스타2와 해당 파일을 사용하는 프로그램을 닫고 일반 사용자 권한에서 다시 시도하세요. 격납고 전체를 관리자 권한으로 다시 실행하지 않습니다.\n" +
                "2. Windows 보안이나 사용 중인 백신의 보호 기록에서 실제 차단 여부와 " +
                "탐지된 파일명을 확인하세요.\n" +
                "3. 탐지 원인이 확인되기 전에는 백신을 끄거나 검사 예외를 만들지 마세요. " +
                "공식 배포본과 파일 서명을 확인하고 진단 기록을 개발자에게 전달하세요.\n" +
                "4. 계속 접근이 거부되면 관리 담당자에게 필요한 파일·폴더에 한정한 접근 권한을 확인받으세요. 기존 보관소를 삭제하거나 전체 드라이브의 권한을 바꾸지 마세요.\n\n" +
                "5. 전환 복구가 남아 있으면 먼저 복구 자료를 보존하고 설정의 전환 복구를 완료하세요. 실행 파일 자체가 권한 상승을 요구하면 자동 상승하거나 다시 실행하지 않습니다.\n\n" +
                "보관소: " + storagePath + "\n" +
                "다운로드: " + downloadsPath + "\n" +
                "기존 보관소·다운로드 경로·설정은 다른 위치로 자동 변경하지 않았습니다.";
        }
        internal static bool IsAccessFailure(Exception error)
        {
            if (error == null) return false;
            if (error is UnauthorizedAccessException) return true;
            if (error is System.Security.SecurityException) return true;
            var windows = error as Win32Exception;
            if (windows != null &&
                (windows.NativeErrorCode == 5 || windows.NativeErrorCode == 32 || windows.NativeErrorCode == 33 || windows.NativeErrorCode == 740))
                return true;
            if (error is IOException)
            {
                int code = error.HResult & 0xffff;
                if (code == 5 || code == 32 || code == 33 || code == 740) return true;
            }
            var aggregate = error as AggregateException;
            if (aggregate != null && aggregate.InnerExceptions.Any(IsAccessFailure)) return true;
            return error.InnerException != null && IsAccessFailure(error.InnerException);
        }
        // Probe existing handles only; no writes, ACL changes or elevation.
        const uint AddFile=2,AddDirectory=4,DeleteChild=64,DeleteAccess=0x10000;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,
            IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            int informationClass,ref byte information,uint size);
        internal static void RemoveVerifiedRelocationSource(string source,string destination,string expected,
            Action beforeDelete=null,string sourceIdentity=null)
        {
            // Keep the destination read-only and deny rename/delete while
            // verifying and removing the exact original file object.
            CcmSaveArchive.NoLinks(source);CcmSaveArchive.NoLinks(destination);
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var destinationParents=new VerifiedRecycle.ParentPins(destination))
            using(var target=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,
                FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                BulkCleanup.FileIdentity(target);
                if(Data.HashOpen(target,System.Threading.CancellationToken.None)!=expected)
                    throw new IOException("복사본이 변경되었거나 손상되어 원본을 보존합니다: "+destination);
                var handle=CreateFileW(Data.IoPath(source),0x80000000u|DeleteAccess,0,IntPtr.Zero,3,0x08200000u,IntPtr.Zero);
                if(handle.IsInvalid)
                {
                    var error=new Win32Exception(Marshal.GetLastWin32Error());handle.Dispose();
                    throw new IOException("이전 보관소 파일을 안전하게 정리할 수 없습니다: "+source,error);
                }
                using(handle)
                using(var original=new FileStream(handle,FileAccess.Read,1024*1024,false))
                {
                    string identity=BulkCleanup.FileIdentity(original);
                    if(sourceIdentity!=null&&sourceIdentity!=identity)
                        throw new IOException("정리 전 원본 파일의 물리 식별 정보가 변경되었습니다: "+source);
                    if(Data.HashOpen(original,System.Threading.CancellationToken.None)!=expected)
                        throw new IOException("이동 중 원본 파일이 변경됐습니다: "+source);
                    // FILE_DISPOSITION_INFO: BOOLEAN DeleteFile. No pathname
                    // lookup between verification and the removal operation.
                    byte remove=1;
                    sourceParents.Verify();destinationParents.Verify();
                    if(beforeDelete!=null)beforeDelete();
                    if(!SetFileInformationByHandle(original.SafeFileHandle,4,ref remove,1))
                        throw new IOException("검증한 이전 파일을 정리하지 못했습니다: "+source,
                            new Win32Exception(Marshal.GetLastWin32Error()));
                }
            }
        }
        static void DemandMutationAccess(string path,uint rights)
        {DemandHandleAccess(path,rights,"현재 권한으로 교체·복구할 수 없는 위치입니다: ");}
        static void DemandHandleAccess(string path,uint rights,string reason)
        {
            using(var handle=CreateFileW(Data.IoPath(path),rights,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
            {
                if(handle.IsInvalid)
                {
                    var error=new Win32Exception(Marshal.GetLastWin32Error());
                    string operation=rights==AddFile?"파일 만들기":rights==AddDirectory?"폴더 만들기":
                        rights==(AddFile|AddDirectory)?"파일 및 폴더 만들기":rights==DeleteChild?"하위 항목 삭제":
                        rights==DeleteAccess?"항목 삭제":"실행 파일 읽기 및 실행";
                    throw new IOException(reason+path+"\n"+operation+" · Windows "+error.NativeErrorCode+
                        ": "+error.Message,error);
                }
            }
        }
        // Read/execute access is not a process launch or an AppLocker/UAC test.
        internal static void RequireExecutableAccess(string path)
        {
            var attributes=Data.CheckedAttributes(path);
            if(!attributes.HasValue)throw new FileNotFoundException("실행 파일을 찾을 수 없습니다.",path);
            if((attributes.Value&FileAttributes.Directory)!=0)
                throw new InvalidDataException("실행 파일 위치에 폴더가 있습니다: "+path);
            DemandHandleAccess(path,0x80000000u|0x20000000u,"현재 권한으로 실행 파일을 읽거나 실행할 수 없습니다: ");
        }
        internal static string RequireGameSwitcherAccess(string gameRoot)
        {
            foreach(string relative in new[]{@"Support64\SC2Switcher_x64.exe",@"Support\SC2Switcher.exe"})
            {
                string path=Data.Under(gameRoot,relative);
                if(!Data.CheckedAttributes(path).HasValue)continue;
                RequireExecutableAccess(path);
                return path;
            }
            throw new FileNotFoundException("스타2 SC2Switcher 실행기를 찾을 수 없습니다.");
        }
        internal static void RequirePublicationAccess(string target)
        {RequireTargetMutationAccess(target,true,false,Data.CheckedAttributes(target).HasValue);}
        internal static void RequireTargetMutationAccess(string target,bool createFile,bool createDirectory,bool removeExisting)
        {
            if(!Path.IsPathRooted(target))throw new InvalidDataException("교체 대상 전체 경로가 필요합니다.");
            var attributes=Data.CheckedAttributes(target);
            string parent=Path.GetDirectoryName(target);
            if(String.IsNullOrEmpty(parent))throw new InvalidDataException("드라이브 자체는 교체할 수 없습니다.");
            if(removeExisting&&attributes.HasValue)
            {
                bool directory=(attributes.Value&FileAttributes.Directory)!=0;
                if(!directory&&(attributes.Value&FileAttributes.ReadOnly)!=0)
                    throw new IOException("읽기 전용 파일은 변경하지 않습니다: "+target,new Win32Exception(5));
                try{DemandMutationAccess(target,DeleteAccess);}
                catch(IOException error)
                {
                    var native=error.InnerException as Win32Exception;
                    if(native==null||native.NativeErrorCode!=5)throw;
                    // DELETE_CHILD on the parent also authorizes removal.
                    try{DemandMutationAccess(parent,DeleteChild);}
                    catch(IOException parentError)
                    {
                        throw new IOException(error.Message+"\n상위 폴더에서도 삭제 권한을 확인하지 못했습니다.\n"+
                            parentError.Message+"\n위 항목의 속성 → 보안에서 현재 계정의 수정 권한을 확인하세요.",parentError);
                    }
                }
                // Recovery may need to recreate the original node type.
                createDirectory|=directory;createFile|=!directory;
            }
            if(!createFile&&!createDirectory)return;
            string ancestor=parent;
            bool missingParent=false;
            for(;;)
            {
                var present=Data.CheckedAttributes(ancestor);
                if(present.HasValue)
                {
                    if((present.Value&FileAttributes.Directory)==0)
                        throw new IOException("폴더가 필요한 위치에 파일이 있습니다: "+ancestor);
                    break;
                }
                missingParent=true;ancestor=Path.GetDirectoryName(ancestor);
                if(String.IsNullOrEmpty(ancestor))throw new DirectoryNotFoundException(parent);
            }
            uint rights=missingParent?AddDirectory:
                ((createFile?AddFile:0u)|(createDirectory?AddDirectory:0u));
            DemandMutationAccess(ancestor,rights);
        }
        internal static string GamePathFailureGuidance(string gameRoot, string storagePath, string downloadsPath, Exception error)
        {
            string cause = error == null ? "원인을 확인하지 못했습니다." : error.Message;
            return "게임 경로 설정에 실패했습니다.\n" +
                "오류: " + cause + "\n\n" +
                "1. 선택한 폴더에 StarCraft II.exe가 있는지 확인하세요.\n" +
                "2. Battle.net에서 게임 설치 위치를 확인한 뒤 실행 파일을 다시 선택하세요.\n" +
                "3. 경로를 옮겼거나 드라이브 연결을 해제했다면 해당 위치를 먼저 확인하세요.\n\n" +
                "선택 게임 경로: " + gameRoot + "\n보관소(유지): " + storagePath +
                "\n다운로드(유지): " + downloadsPath + "\n" +
                "기존 경로·캠페인·ZIP 파일은 자동 이동하거나 삭제하지 않았습니다.";
        }
        static string BackupPath(string destination)
        {
            string parent = Path.GetDirectoryName(destination);
            for (int number = 1; number < 10000; number++)
            {
                string path = Path.Combine(parent, "CSBackup" + number.ToString("D3"));
                if (!Directory.Exists(path) && !File.Exists(path)) return path;
            }
            throw new IOException("백업 폴더 이름을 만들 수 없습니다.");
        }
        public static string ResolveGame(string preferenceFile, string fallback)
        {
            CcmSaveArchive.NoLinks(preferenceFile);
            string configured = Data.CheckedAttributes(preferenceFile).HasValue ? Data.Read<StoragePreference>(preferenceFile).gameRoot : null;
            return String.IsNullOrWhiteSpace(configured) ? fallback : configured;
        }
        internal static bool HasGameExecutable(string selectedGame, out Exception failure)
        {
            failure = null;
            if (String.IsNullOrWhiteSpace(selectedGame)) return false;
            try
            {
                if (!Path.IsPathRooted(selectedGame)) return false;
                string executable = Path.Combine(Path.GetFullPath(selectedGame), "StarCraft II.exe");
                if ((File.GetAttributes(executable) & FileAttributes.Directory) != 0) return false;
                // Attributes alone can succeed even when Windows denies file access.
                // Open read-only, without reading or writing game content, and allow
                // the game/launcher to retain its own read, write and delete sharing.
                using (var stream = new FileStream(executable, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete)) return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception error) { failure = error; return false; }
        }
        // Discovery is advisory and read-only: no recursive disk search, process
        // launch, registry write, permission probe or automatic preference change.
        internal static string[] FindUsableGameLocations(IEnumerable<string> suggestions)
        {
            var found = new List<string>();
            foreach (string suggestion in (suggestions ?? new string[0]).Take(24))
            {
                if (String.IsNullOrWhiteSpace(suggestion)) continue;
                try
                {
                    string candidate = Environment.ExpandEnvironmentVariables(suggestion.Trim().Trim('"'));
                    if (!Path.IsPathRooted(candidate) || candidate.StartsWith(@"\\") ||
                        candidate.Length < 3 || candidate[1] != ':' || candidate[2] != '\\') continue;
                    candidate = Path.GetFullPath(candidate).TrimEnd('\\');
                    // Never contact a network/removable drive while looking for an install.
                    if (new DriveInfo(Path.GetPathRoot(candidate)).DriveType != DriveType.Fixed) continue;
                    string prefix = Path.GetPathRoot(candidate);
                    bool redirected = false;
                    foreach (string part in candidate.Substring(prefix.Length).Split('\\'))
                    {
                        prefix = Path.Combine(prefix, part);
                        if ((File.GetAttributes(prefix) & FileAttributes.ReparsePoint) != 0)
                        { redirected = true; break; }
                    }
                    if (redirected || (File.GetAttributes(Path.Combine(candidate, "StarCraft II.exe")) &
                        FileAttributes.ReparsePoint) != 0) continue;
                    Exception error;
                    if (HasGameExecutable(candidate, out error) &&
                        !found.Contains(candidate, StringComparer.OrdinalIgnoreCase)) found.Add(candidate);
                }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
            }
            return found.ToArray();
        }
        internal static string[] DiscoverGameLocations()
        {
            var suggestions = new List<string>();
            foreach (var hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                    foreach (string keyName in new[] {
                        @"SOFTWARE\Blizzard Entertainment\StarCraft II",
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\StarCraft II" })
                    {
                        try
                        {
                            using (var registry = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view))
                            using (var key = registry.OpenSubKey(keyName, false))
                                if (key != null)
                                    foreach (string value in new[] { "InstallPath", "InstallLocation" })
                                    {
                                        var location = key.GetValue(value, null,
                                            Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                                        if (!String.IsNullOrWhiteSpace(location)) suggestions.Add(location);
                                    }
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (System.Security.SecurityException) { }
                    }
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string parent = Environment.GetFolderPath(folder);
                if (!String.IsNullOrWhiteSpace(parent)) suggestions.Add(Path.Combine(parent, "StarCraft II"));
            }
            return FindUsableGameLocations(suggestions);
        }
        public static StorageMoveResult SelectGame(string source, string gameRoot, string preferenceFile, Action<WorkProgress> progress = null, bool configureDownloads = true)
        {
            string destination = DefaultForGame(gameRoot);
            source=Path.GetFullPath(source).TrimEnd('\\');
            using(CcmTransitionGate.EnterStorageChange(source,destination,preferenceFile))
            {
            CheckCurrentRelocationPreference(source,preferenceFile);
            string stateFile = Path.Combine(source, "active.json");
            var active = File.Exists(stateFile) ? Data.Read<State>(stateFile) : new State();
            if (active.active != null && !String.Equals(Path.GetFullPath(active.gameRoot).TrimEnd('\\'), Path.GetFullPath(gameRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("다른 게임 폴더에 적용 중인 캠페인을 먼저 해제한 뒤 게임 경로를 변경해 주세요.");
            string downloads = configureDownloads ? DefaultDownloadsForGame(gameRoot) : null;
            if (downloads != null) CheckWritable(downloads);
            return Relocate(source, destination, preferenceFile, progress, true, Path.GetFullPath(gameRoot), downloads);
            }
        }
        // Selecting the StarCraft II executable is NOT permission to relocate
        // the campaign library or write Downloads under Program Files. On
        // normal Windows accounts those default locations are often protected.
        // Keep every previously selected path intact; storage moves remain an
        // explicit, separate Settings operation.
        public static void ConnectGameOnly(string source, string gameRoot, string preferenceFile,
            string downloadPreferenceFile, string currentDownloads = null)
        {
            source = Path.GetFullPath(source).TrimEnd('\\');
            gameRoot = Path.GetFullPath(gameRoot).TrimEnd('\\');
            using(CcmTransitionGate.EnterStorageChange(source,source,preferenceFile))
            {
            CheckCurrentRelocationPreference(source,preferenceFile);
            Exception validationError;
            if (!HasGameExecutable(gameRoot, out validationError))
            {
                if (validationError != null) throw validationError;
                throw new IOException("StarCraft II.exe가 있는 게임 폴더를 먼저 선택해 주세요.");
            }
            if (File.Exists(preferenceFile))
            {
                var existing = Data.Read<StoragePreference>(preferenceFile);
                if (!String.IsNullOrWhiteSpace(existing.path) &&
                    !String.Equals(Path.GetFullPath(existing.path).TrimEnd('\\'), source, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("설정의 보관소 경로가 현재 실행 중인 보관소와 다릅니다. 새로고침 후 다시 시도해 주세요.");
            }
            string activeFile = Path.Combine(source, "active.json");
            var active = File.Exists(activeFile) ? Data.Read<State>(activeFile) : new State();
            if (active.active != null && !String.IsNullOrWhiteSpace(active.gameRoot) &&
                !String.Equals(Path.GetFullPath(active.gameRoot).TrimEnd('\\'), gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("다른 게임 폴더에 적용 중인 캠페인을 먼저 해제한 뒤 게임 경로를 변경해 주세요.");
            ValidateGameBoundary(source, source, preferenceFile, gameRoot);
            // Determine the old effective downloads path before writing the
            // new game root. Otherwise ResolveDownloads would silently switch
            // to the new game's protected Downloads directory on next start.
            string downloads = String.IsNullOrWhiteSpace(currentDownloads)
                ? ResolveDownloads(downloadPreferenceFile, preferenceFile)
                : Path.GetFullPath(currentDownloads);
            Select(source, preferenceFile, gameRoot, downloads);
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumePathName(string path, StringBuilder volumePath, int length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int length);
        static string Volume(string path)
        {
            var directory = new DirectoryInfo(Path.GetFullPath(path));
            while (!directory.Exists) directory = directory.Parent;
            var mount = new StringBuilder(1024); var volume = new StringBuilder(1024);
            if (!GetVolumePathName(directory.FullName, mount, mount.Capacity) ||
                !GetVolumeNameForVolumeMountPoint(mount.ToString(), volume, volume.Capacity))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return volume.ToString();
        }
        internal static bool SameVolume(string source, string destination)
        {
            if (Path.GetFullPath(source).StartsWith(@"\\") || Path.GetFullPath(destination).StartsWith(@"\\")) return false;
            return String.Equals(Volume(source), Volume(destination), StringComparison.OrdinalIgnoreCase);
        }
        internal static string RelocationDescription(string source, string destination)
        {
            return SameVolume(source, destination)
                ? "같은 드라이브에서는 보관소 폴더를 이동합니다. 이전 위치에 복사본은 남기지 않습니다."
                : "다른 드라이브에서는 복사·검증 후 이전 보관소를 정리합니다. 파일이 많으면 오래 걸릴 수 있습니다.";
        }
        static void ValidateGameBoundary(string source, string destination, string preferenceFile, string gameRoot = null)
        {
            gameRoot = gameRoot ?? ResolveGame(preferenceFile, null);
            string active = Path.Combine(source, "active.json");
            if (String.IsNullOrWhiteSpace(gameRoot) && File.Exists(active)) gameRoot = Data.Read<State>(active).gameRoot;
            if (String.IsNullOrWhiteSpace(gameRoot)) return;
            string game = Path.GetFullPath(gameRoot).TrimEnd('\\');
            string target = Path.GetFullPath(destination).TrimEnd('\\');
            string current=Path.GetFullPath(source).TrimEnd('\\');
            if (RelocationWithin(game,target)||RelocationWithin(target,game)||
                RelocationWithin(game,current)||RelocationWithin(current,game))
                throw new IOException("스타2 업데이트를 방해하지 않도록 보관소는 게임 폴더 밖에 지정해 주세요.");
        }
        public static StorageMoveResult Relocate(string source, string destination, string preferenceFile,
            Action<WorkProgress> progress = null, bool allowExisting = false, string gameRoot = null, string downloadsPath = null)
        {
            source = Path.GetFullPath(source).TrimEnd('\\'); destination = Path.GetFullPath(destination).TrimEnd('\\');
            using(CcmTransitionGate.EnterStorageChange(source,destination,preferenceFile))
            {
            CheckCurrentRelocationPreference(source,preferenceFile);
            var old = File.Exists(preferenceFile) ? Data.Read<StoragePreference>(preferenceFile) : new StoragePreference();
            ValidateGameBoundary(source, destination, preferenceFile, gameRoot);
            if (String.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                Select(destination, preferenceFile, gameRoot, downloadsPath);
                return new StorageMoveResult();
            }
            ValidateSelection(source, destination);
            if (String.Equals(source, Path.GetPathRoot(source).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                Path.GetFullPath(preferenceFile).StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("드라이브 전체나 앱 설정을 포함한 폴더는 이동할 수 없습니다.");
            if (!allowExisting && Directory.Exists(destination) && Directory.GetFileSystemEntries(destination).Length != 0)
                throw new IOException("파일이 없는 빈 폴더를 선택해 주세요.");
            ValidateTree(source);
            if (Directory.Exists(destination))
            {
                ValidateTree(destination);
                if (File.Exists(Path.Combine(destination, "transaction", "journal.json")))
                    throw new IOException("대상 보관소의 미완료 전환을 먼저 복구해 주세요.");
            }
            string configuredDownloads = ResolveDownloads(Path.Combine(Path.GetDirectoryName(preferenceFile), "downloads.json"), preferenceFile);
            var keep = CaptureKeepPaths(source,configuredDownloads,downloadsPath);
            if (!SameVolume(source, destination))
                return StartStagedRelocation(source,destination,preferenceFile,old,gameRoot,downloadsPath??configuredDownloads,keep,progress,configuredDownloads,"cross");
            return StartSameVolumeRelocation(source,destination,preferenceFile,old,gameRoot,downloadsPath??configuredDownloads,keep,progress,configuredDownloads);
            }
        }
        static bool Kept(string relative, IEnumerable<string> keep)
        {
            return keep.Any(path => String.Equals(path, relative, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));
        }
        static void RemapZipPaths(string source, string destination, IEnumerable<string> keep)
        {
            string path = Path.Combine(destination, "source-zips.json");
            if (!File.Exists(path)) return;
            var zips = Data.Read<List<RegisteredZip>>(path);
            bool changed = false;
            foreach (var zip in zips)
                if (zip.path.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase) &&
                    !Kept(zip.path.Substring(source.Length + 1), keep))
                { zip.path = Path.Combine(destination, zip.path.Substring(source.Length + 1)); changed = true; }
            if (changed) Data.Write(path, zips);
        }
        static void MoveKept(string source, string destination, IEnumerable<string> keep)
        {
            foreach (string relative in keep)
            {
                string path = Path.Combine(source, relative);
                if (!Directory.Exists(path)) continue;
                string target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                Data.MoveDirectoryWithRetry(path, target);
            }
        }
        static void RemoveEmptyDirectories(string root)
        {
            if (!Directory.Exists(root)) return;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("연결 폴더는 정리하지 않습니다: " + root);
            foreach (string directory in Directory.GetDirectories(root)) RemoveEmptyDirectories(directory);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        public static string ResolveDownloads(string preferenceFile, string storagePreferenceFile = null)
        {
            string gameRoot = null;
            RelocationNoLinks(preferenceFile);
            if(storagePreferenceFile!=null)RelocationNoLinks(storagePreferenceFile);
            if (storagePreferenceFile != null && Data.CheckedAttributes(storagePreferenceFile).HasValue)
            {
                var value = Data.Read<StoragePreference>(storagePreferenceFile);
                var configured = value.downloadsPath;
                if (!String.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
                gameRoot = value.gameRoot;
            }
            return Data.CheckedAttributes(preferenceFile).HasValue ? Path.GetFullPath(Data.Read<StoragePreference>(preferenceFile).path)
                : String.IsNullOrWhiteSpace(gameRoot) ? Path.Combine(LegacyRoot, "downloads") : DefaultDownloadsForGame(gameRoot);
        }
        public static void SelectDownloads(string destination, string preferenceFile, string storagePreferenceFile = null)
        {
            using(CcmTransitionGate.EnterDownloadPreferenceChange(preferenceFile,storagePreferenceFile))
            {
            destination = Path.GetFullPath(destination);
            string record=storagePreferenceFile??preferenceFile;
            RelocationNoLinks(record);
            RequirePublicationAccess(record);
            string expected=RelocationFileSha(record);
            var value=expected!=null?Data.Read<StoragePreference>(record):new StoragePreference{path=LegacyRoot};
            CheckWritable(destination);
            if (storagePreferenceFile != null)
            {
                value.downloadsPath = destination;
            }
            else value=new StoragePreference{path=destination};
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(record)));
            StartupRecords.Replace(record,expected,value,record+".previous-"+Guid.NewGuid().ToString("N"));
            }
        }
        static void CheckWritable(string destination)
        {
            RelocationNoLinks(destination);
            Directory.CreateDirectory(Data.IoPath(destination));
            string probe = Path.Combine(destination, ".hangar-write-" + Guid.NewGuid().ToString("N"));
            using (var file = new FileStream(Data.IoPath(probe), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) file.WriteByte(0);
        }
        public static string Resolve(string preferenceFile)
        {
            RequireNoRelocation(preferenceFile);
            string root=Data.CheckedAttributes(preferenceFile).HasValue ? Path.GetFullPath(Data.Read<StoragePreference>(preferenceFile).path) : LegacyRoot;
            RequireSelectableStorageRoot(root);
            return root;
        }
        internal static bool RecoverAccess(Exception error)
        {return RecoverAccessAt(error,PreferenceFile);}
        internal static bool RecoverAccessAt(Exception error,string preference)
        {
            string source=Resolve(preference);
            string detail=AccessDeniedGuidance(source,"(앱 시작 전 경로 확인 불가)")+"\n상세: "+error.Message;
            if(!Directory.Exists(source)||!File.Exists(preference))
            {
                return AppUninstall.RecoveryChoice("보관소 접근 확인",detail+
                    "\n기존 보관소를 확인할 수 없어 연결을 변경하지 않습니다.","접근 권한 확인 후 다시 시도");
            }
            CcmSaveArchive.NoLinks(preference);
            CcmSaveArchive.NoLinks(source);
            string hash=Data.Hash(preference);
            if(!AppUninstall.RecoveryChoice("보관소 접근 확인",detail+
                "\n기존 자료를 옮기지 않고 선택한 보관소에 연결합니다. 설정은 변경 전에 별도로 보관합니다.","기존 보관소 선택"))return false;
            using(var picker=new HangarFolderDialog("기존 보관소 연결",
                "이미 사용 중인 격납고 보관소를 선택하세요. 캠페인 파일을 옮기거나 합치지 않습니다.",source))
            {
                if(picker.ShowDialog()!=DialogResult.OK)return false;
                ConnectChecked(source,picker.SelectedPath,preference,hash);
                return true;
            }
        }
        public static int ConnectExisting(string source, string destination, string preferenceFile)
        {return ConnectChecked(source,destination,preferenceFile,null);}
        internal static int ConnectChecked(string source,string destination,string preferenceFile,string expected)
        {
            source = Path.GetFullPath(source).TrimEnd('\\');
            destination = Path.GetFullPath(destination).TrimEnd('\\');
            using(CcmTransitionGate.EnterStorageChange(source,destination,preferenceFile))
            {
            ValidateSelection(source, destination);
            CcmSaveArchive.NoLinks(preferenceFile);
            var attributes=Data.CheckedAttributes(preferenceFile);
            if(attributes.HasValue&&(attributes.Value&FileAttributes.Directory)!=0)
                throw new IOException("보관소 연결 설정이 파일이 아닙니다.");
            string previousSha=attributes.HasValue?Data.Hash(preferenceFile):null;
            var previous=attributes.HasValue?Data.Read<StoragePreference>(preferenceFile):new StoragePreference();
            if(previous==null||attributes.HasValue&&
                (String.IsNullOrWhiteSpace(previous.path)||!String.Equals(Path.GetFullPath(previous.path).TrimEnd('\\'),source,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("현재 연결 설정이 다른 보관소로 변경되었습니다. 새로고침 후 다시 시도해 주세요.");
            if(expected!=null&&(previousSha!=expected||!Directory.Exists(Data.IoPath(source))))
                throw new IOException("보관소 또는 설정이 바뀌어 연결하지 않았습니다.");
            string downloads=ResolveDownloads(Path.Combine(Path.GetDirectoryName(preferenceFile),"downloads.json"),preferenceFile);
            var library = Library.InspectExisting(destination);
            var campaigns = library.ReadCampaigns();
            if (campaigns.Count == 0 || campaigns.Any(item => item == null || String.IsNullOrWhiteSpace(item.id) ||
                String.IsNullOrWhiteSpace(item.name) || String.IsNullOrWhiteSpace(item.versionKey) || item.files == null))
                throw new InvalidDataException("인식할 캠페인 목록이 없거나 보관 정보가 올바르지 않습니다.");
            if (campaigns.Select(item => item.id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != campaigns.Count)
                throw new InvalidDataException("보관소의 캠페인 ID가 중복되었습니다.");
            foreach (var item in campaigns)
            {
                var installed=library.ReadInstalled(item.id);
                if (installed==null||!String.Equals(installed.versionKey, item.versionKey, StringComparison.Ordinal) ||
                    !library.Versions(item.id).Any(version => version.versionKey == item.versionKey))
                    throw new InvalidDataException("캠페인의 보관 버전 정보가 일치하지 않습니다.");
                library.VersionFolder(item);
                // Applied versions may have their deployment files moved into the game.
                // Reconnection reads the library metadata; activation validates actual files.
            }
            var active = library.Current();
            string game = ResolveGame(preferenceFile, null);
            if (!String.IsNullOrWhiteSpace(active.gameRoot))
            {
                if (!String.IsNullOrWhiteSpace(game) && active.active != null &&
                    !String.Equals(Path.GetFullPath(game).TrimEnd('\\'), Path.GetFullPath(active.gameRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("적용 기록의 게임 경로가 현재 설정과 다릅니다. 같은 게임 경로를 먼저 선택해 주세요.");
                if (String.IsNullOrWhiteSpace(game)) game = active.gameRoot;
            }
            ValidateGameBoundary(source, destination, preferenceFile, game);
            Library.RequireReconnectable(source);
            Library.RequireReconnectable(destination);
            var next=new StoragePreference{path=destination,gameRoot=game??previous.gameRoot,downloadsPath=downloads};
            if(previousSha==null)
                Library.WriteRecoveryJsonNew(preferenceFile,next);
            else
                StartupRecords.Replace(preferenceFile,previousSha,next,preferenceFile+".previous-"+Guid.NewGuid().ToString("N"));
            return campaigns.Count;
            }
        }
        public static void CopyAndSelect(string source, string destination, string preferenceFile, Action<WorkProgress> progress = null)
        {
            source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
            destination = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
            using(CcmTransitionGate.EnterStorageChange(source,destination,preferenceFile))
            {
            CheckCurrentRelocationPreference(source,preferenceFile);
            ValidateGameBoundary(source, destination, preferenceFile);
            ValidateSelection(source, destination);
            if (Directory.Exists(Data.IoPath(destination)) && Directory.GetFileSystemEntries(Data.IoPath(destination)).Length != 0)
                throw new IOException("파일이 없는 빈 폴더를 선택해 주세요.");
            ValidateTree(source);
            string downloads=ResolveDownloads(Path.Combine(Path.GetDirectoryName(preferenceFile),"downloads.json"),preferenceFile);
            var old=Data.CheckedAttributes(preferenceFile).HasValue?Data.Read<StoragePreference>(preferenceFile):new StoragePreference();
            StartStagedRelocation(source,destination,preferenceFile,old,null,downloads,CaptureKeepPaths(source,downloads),progress,downloads,"copy");
            }
        }
        public static string RestoreDefault(string source, string preferenceFile, string defaultRoot, string gameRoot = null,
            Action<WorkProgress> progress = null, string downloadsPath = null)
        {
            source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
            string destination = Path.GetFullPath(defaultRoot).TrimEnd(Path.DirectorySeparatorChar);
            using(CcmTransitionGate.EnterStorageChange(source,destination,preferenceFile))
            {
            CheckCurrentRelocationPreference(source,preferenceFile);
            ValidateGameBoundary(source, destination, preferenceFile, gameRoot);
            if (String.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                if (gameRoot != null||downloadsPath!=null) Select(destination, preferenceFile, gameRoot, downloadsPath);
                return null;
            }
            ValidateSelection(source, destination);
            if (progress != null) progress(new WorkProgress("보관소 파일 확인 중"));
            ValidateTree(source);
            if (Directory.Exists(destination))
            {
                if (File.Exists(Path.Combine(destination, "transaction", "journal.json")))
                    throw new IOException("기본 보관소에 미완료 전환이 있습니다. 해당 보관소를 먼저 복구해 주세요.");
                ValidateTree(destination);
            }
            string downloads=ResolveDownloads(Path.Combine(Path.GetDirectoryName(preferenceFile),"downloads.json"),preferenceFile);
            var old=Data.CheckedAttributes(preferenceFile).HasValue?Data.Read<StoragePreference>(preferenceFile):new StoragePreference();
            return StartStagedRelocation(source,destination,preferenceFile,old,gameRoot,downloadsPath??downloads,
                CaptureKeepPaths(source,downloads,downloadsPath),progress,downloads,"restore").backup;
            }
        }
        static void ValidateSelection(string source, string destination)
        {
            if (String.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
                destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(destination, Path.GetPathRoot(destination).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new IOException("현재 저장소와 겹치거나 드라이브 최상위인 경로는 선택할 수 없습니다.");
            if (File.Exists(Path.Combine(source, "transaction", "journal.json")))
                throw new IOException("진행 중인 전환을 먼저 복구한 뒤 저장소를 변경해 주세요.");
            RelocationNoLinks(source);RelocationNoLinks(destination);
        }
        static void Select(string destination, string preferenceFile, string gameRoot = null, string downloadsPath = null)
        {
            using(CcmTransitionGate.EnterPreferenceChange(preferenceFile))
            {
            RelocationNoLinks(preferenceFile);RequirePublicationAccess(preferenceFile);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(preferenceFile)));
            string expected=RelocationFileSha(preferenceFile);
            var old = expected!=null ? Data.Read<StoragePreference>(preferenceFile) : new StoragePreference();
            var next=new StoragePreference { path = destination, gameRoot = gameRoot ?? old.gameRoot,
                downloadsPath = downloadsPath ?? old.downloadsPath };
            StartupRecords.Replace(preferenceFile,expected,next,preferenceFile+".previous-"+Guid.NewGuid().ToString("N"));
            }
        }
        static void ValidateTree(string directory)
        {
            RelocationNoLinks(directory);
            foreach (string entry in Directory.GetFileSystemEntries(Data.IoPath(directory)).Select(Data.DisplayPath))
            {
                var attrs=Data.CheckedAttributes(entry);
                if(!attrs.HasValue)throw new IOException("Storage tree changed during validation.");
                if ((attrs.Value&FileAttributes.Directory)!=0) ValidateTree(entry);
            }
        }
        static void CopyVerified(string source, string destination, Action<WorkProgress> progress)
        {
            string excluded = Path.Combine(source, "downloads");
            foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                if (!String.Equals(directory, excluded, StringComparison.OrdinalIgnoreCase) &&
                    !directory.StartsWith(excluded + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    Directory.CreateDirectory(Path.Combine(destination, directory.Substring(source.Length).TrimStart('\\')));
            var files = StorageFiles(source).ToList();
            int copied = 0;
            foreach (string file in files)
            {
                string output = Path.Combine(destination, file.Substring(source.Length).TrimStart('\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                if (progress != null) progress(new WorkProgress("복사 중 · " + Path.GetFileName(file), copied, files.Count));
                File.Copy(file, output, false);
                if (progress != null) progress(new WorkProgress("검증 중 · " + Path.GetFileName(file), copied, files.Count));
                if (Data.Hash(file) != Data.Hash(output)) throw new IOException("복사한 파일 검증에 실패했습니다. 기존 저장소를 유지합니다.");
                copied++;
                if (progress != null) progress(new WorkProgress("파일 복사·검증", copied, files.Count));
            }
        }
        static IEnumerable<string> StorageFiles(string source, bool storageRoot = true)
        {
            foreach (string file in Directory.GetFiles(source)) yield return file;
            foreach (string directory in Directory.GetDirectories(source))
            {
                if (storageRoot && String.Equals(Path.GetFileName(directory), "downloads", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string file in StorageFiles(directory, false)) yield return file;
            }
        }
    }
}
