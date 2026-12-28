using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace CampaignHangar
{
    public static partial class Storage
    {
        public sealed class RelocationKeep
        {
            public string relative {get;set;}
            public string identity {get;set;}
        }
        public sealed class RelocationRegistry
        {
            public string name {get;set;}
            public string before {get;set;}
            public string after {get;set;}
            public string contents {get;set;}
        }
        public sealed class RelocationPlan
        {
            public int schema {get;set;}
            public string mode {get;set;}
            public string token {get;set;}
            public string preference {get;set;}
            public string before {get;set;}
            public string after {get;set;}
            public StoragePreference next {get;set;}
            public string source {get;set;}
            public string destination {get;set;}
            public string sourceId {get;set;}
            public string targetId {get;set;}
            public string sourceParentId {get;set;}
            public string targetParentId {get;set;}
            public string backupName {get;set;}
            public string holdId {get;set;}
            public string targetDownloadId {get;set;}
            public List<RelocationKeep> targetKeep {get;set;}
            public List<RelocationKeep> keep {get;set;}
            public List<RelocationRegistry> registries {get;set;}
            public List<RelocationFile> files {get;set;}
            public List<RelocationKeep> directories {get;set;}
            public string stageId {get;set;}
            public string partsId {get;set;}
        }
        [StructLayout(LayoutKind.Sequential)]
        struct RelocationNativeInfo
        {
            public uint attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME creation,access,write;
            public uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out RelocationNativeInfo info);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,IntPtr buffer,uint size);
        static string RelocationId(SafeFileHandle handle)
        {
            RelocationNativeInfo i;
            if(!GetFileInformationByHandle(handle,out i)||(i.attributes&(uint)FileAttributes.Directory)==0||
                (i.attributes&(uint)FileAttributes.ReparsePoint)!=0||(i.indexHigh==0&&i.indexLow==0))
                throw new IOException("Cannot verify relocation directory identity.");
            return i.volume.ToString("X8")+":"+i.indexHigh.ToString("X8")+":"+i.indexLow.ToString("X8")+":"+
                ((uint)i.creation.dwHighDateTime).ToString("X8")+":"+((uint)i.creation.dwLowDateTime).ToString("X8");
        }
        static SafeFileHandle OpenRelocationDir(string path,bool move)
        {
            RelocationNoLinks(path);
            var h=CreateFileW(Data.IoPath(path),move?0x10081u:0x81u,3,IntPtr.Zero,3,0x02200000u,IntPtr.Zero);
            if(h.IsInvalid){var error=new Win32Exception(Marshal.GetLastWin32Error());h.Dispose();throw new IOException("Cannot pin relocation directory: "+path,error);}
            return h;
        }
        static string RelocationDirId(string path)
        {
            RelocationNoLinks(path);
            if(!Data.CheckedAttributes(path).HasValue)return null;
            using(var h=OpenRelocationDir(path,false))return RelocationId(h);
        }
        static void RelocationNoLinks(string path)
        {
            for(string p=Path.GetFullPath(path);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
                Data.CheckedAttributes(p);
        }
        static bool RelocationSame(string a,string b)
        {return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static bool RelocationWithin(string parent,string child)
        {return RelocationSame(parent,child)||child.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase);}
        static string RelocationFull(string path)
        {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path))throw new IOException("Absolute relocation path required.");
            string full=Path.GetFullPath(path).TrimEnd('\\');
            if(full.Length<4||full[1]!=':'||full[2]!='\\'||new DriveInfo(Path.GetPathRoot(full)).DriveType!=DriveType.Fixed)
                throw new IOException("Physical relocation recovery requires a local fixed volume.");
            return full;
        }
        internal static void RequireSelectableStorageRoot(string root)
        {
            for(string path=Path.GetFullPath(root);!String.IsNullOrEmpty(path);path=Path.GetDirectoryName(path))
                if(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path)??"",
                    @"(?:\.relocation-[a-f0-9]{32}\.(?:stage|parts)|\.downloads-[a-f0-9]{32}|\.restore-[a-f0-9]{32}|\.author-stage-[a-f0-9]{32})\z",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new IOException("미완료 보관소 이동의 임시 폴더는 일반 보관소로 연결할 수 없습니다.");
        }
        static string RelocationHash(byte[] value)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(value)).Replace("-","").ToLowerInvariant();}
        static string RelocationTextHash(string value){return RelocationHash(Encoding.UTF8.GetBytes(value));}
        static string RelocationFileSha(string path)
        {RelocationNoLinks(path);return Data.CheckedAttributes(path).HasValue?Data.Hash(path):null;}
        internal static string RelocationPendingPath(string preference){return Path.GetFullPath(preference)+".relocation.pending.json";}
        internal static bool HasPendingRelocation(string preference){return Data.CheckedAttributes(RelocationPendingPath(preference)).HasValue;}
        internal static void RequireNoRelocation(string preference)
        {
            if(HasPendingRelocation(preference))
                throw new InvalidOperationException("완료되지 않은 보관소 이동이 있습니다. 격납고를 다시 실행하여 이동 복구를 먼저 확인하세요.");
        }
        static byte[] RelocationEntropy(string preference)
        {return Encoding.UTF8.GetBytes("CampaignHangar.StorageRelocation.v1:"+Path.GetFullPath(preference).ToUpperInvariant());}
        static string ProtectRelocation(RelocationPlan p)
        {return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Data.Json.Serialize(p)),RelocationEntropy(p.preference),DataProtectionScope.CurrentUser));}
        static RelocationPlan ReadRelocation(string preference,out string sha)
        {
            string path=RelocationPendingPath(preference);RelocationNoLinks(path);
            string envelope;
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.FileIdentity(input);
                if(input.Length>16000000)throw new InvalidDataException("Relocation record exceeds supported size.");
                using(var bytes=new MemoryStream())
                {
                    input.CopyTo(bytes);byte[] raw=bytes.ToArray();sha=RelocationHash(raw);envelope=Data.Json.Deserialize<string>(Encoding.UTF8.GetString(raw));
                }
            }
            var p=Data.Json.Deserialize<RelocationPlan>(Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(envelope),RelocationEntropy(preference),DataProtectionScope.CurrentUser)));
            if(p==null||p.schema!=1||!RelocationSame(p.preference,Path.GetFullPath(preference))||
                !System.Text.RegularExpressions.Regex.IsMatch(p.token??"",@"\A[a-f0-9]{32}\z")||p.next==null||p.keep==null||p.registries==null)
                throw new InvalidDataException("Invalid relocation recovery record.");
            return p;
        }
        static string RelocationHold(RelocationPlan p){return p.source+".downloads-"+p.token;}
        static string RelocationBackup(RelocationPlan p)
        {return p.backupName==null?null:Data.Under(Path.GetDirectoryName(p.destination),p.backupName);}
        static List<RelocationKeep> TargetKeeps(RelocationPlan p)
        {return p.targetKeep??(p.targetDownloadId==null?new List<RelocationKeep>():new List<RelocationKeep>{new RelocationKeep{relative="downloads",identity=p.targetDownloadId}});}
        static List<string> CaptureKeepPaths(string root,params string[] configured)
        {
            var paths=new List<string>{"downloads"};
            foreach(string path in configured)
            {
                if(String.IsNullOrWhiteSpace(path))continue;
                string full=Path.GetFullPath(path).TrimEnd('\\');
                if(RelocationSame(full,root))throw new IOException("다운로드 폴더는 보관소와 별도로 지정해 주세요.");
                if(RelocationWithin(root,full))paths.Add(full.Substring(root.Length+1));
            }
            var found=new List<string>();
            foreach(string relative in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string full=Data.Under(root,relative);RelocationNoLinks(full);
                var attrs=Data.CheckedAttributes(full);
                if(!attrs.HasValue)continue;
                if((attrs.Value&FileAttributes.Directory)==0)
                    throw new IOException("다운로드 경로가 폴더가 아닙니다: "+full);
                if(Kept(relative,new[]{"packages","transaction","originals","originals-v2","bank-stash","campaign-save-resume","dedicated","vanilla-transaction","dedicated-ccm-transaction"}))
                    throw new IOException("캠페인 데이터 폴더를 다운로드 폴더로 분리할 수 없습니다: "+full);
                found.Add(relative);
            }
            return found.Where(relative=>!found.Any(other=>!RelocationSame(relative,other)&&Kept(relative,new[]{other}))).ToList();
        }
        static List<RelocationKeep> CaptureTargetKeeps(string source,string dest,List<string> sourceKeeps,params string[] downloads)
        {
            var result=new List<RelocationKeep>();
            var paths=CaptureKeepPaths(dest,downloads);
            if(RelocationDirId(dest)==null)return result;
            foreach(string rel in paths)
            {
                for(string current=rel;!String.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
                {
                    if(Kept(current,sourceKeeps))continue;
                    var attrs=Data.CheckedAttributes(Data.Under(source,current));
                    if(attrs.HasValue&&(RelocationSame(rel,current)||(attrs.Value&FileAttributes.Directory)==0))
                        throw new IOException("이전 보관소 자료와 대상 다운로드 폴더가 겹칩니다. 덮어쓰지 않습니다: "+rel);
                }
                result.Add(new RelocationKeep{relative=rel,identity=RelocationDirId(Data.Under(dest,rel))});
            }
            return result;
        }
        static void RestoreTargetKeeps(RelocationPlan p)
        {
            string backup=RelocationBackup(p);
            foreach(var k in TargetKeeps(p))
            {
                MoveRelocationDir(Data.Under(backup,k.relative),Data.Under(p.destination,k.relative),k.identity);
                RelocationBoundary("restore-target-download-item");
            }
        }
        static string RelocationRemapPath(string path,string source,string dest,IEnumerable<string> keep)
        {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path))throw new InvalidDataException("Invalid registered ZIP path.");
            string full=Path.GetFullPath(path);
            if(full.StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))
            {
                string rel=full.Substring(source.Length+1);
                if(!Kept(rel,keep))return Data.Under(dest,rel);
            }
            return path;
        }
        static List<RelocationRegistry> CaptureRelocationRegistries(string source,string dest,List<string> keep)
        {
            var rows=new List<RelocationRegistry>();
            foreach(string name in new[]{"source-zips.json","auto-downloaded-zip-owners.json"})
            {
                string path=Data.Under(source,name);
                string before=RelocationFileSha(path);
                if(before==null){rows.Add(new RelocationRegistry{name=name});continue;}
                string text=File.ReadAllText(Data.IoPath(path),Encoding.UTF8);
                // Preserve unknown fields, not just fields in this build.
                var values=Data.Json.Deserialize<List<Dictionary<string,object>>>(text);
                if(values==null||values.Any(x=>x==null||!x.ContainsKey("path")||!(x["path"] is string)))
                    throw new InvalidDataException("Invalid relocation ZIP registry.");
                bool changed=false;
                foreach(var value in values)
                {
                    string old=(string)value["path"],next=RelocationRemapPath(old,source,dest,keep);
                    if(old!=next){value["path"]=next;changed=true;}
                }
                string updated=changed?Data.Json.Serialize(values):null;
                if(RelocationFileSha(path)!=before)throw new IOException("ZIP registry changed while preparing move.");
                rows.Add(new RelocationRegistry{name=name,before=before,after=changed?RelocationTextHash(updated):before,contents=updated});
            }
            return rows;
        }
        static void ValidateRelocationPaths(string source,string dest,string preference,string game)
        {
            if(RelocationFull(source)!=source||RelocationFull(dest)!=dest||
                RelocationWithin(source,dest)||RelocationWithin(dest,source)||
                RelocationWithin(source,preference)||RelocationWithin(dest,preference))
                throw new IOException("Overlapping relocation roots or settings.");
            if(!String.IsNullOrWhiteSpace(game))
            {
                game=Path.GetFullPath(game).TrimEnd('\\');
                if(RelocationWithin(game,source)||RelocationWithin(source,game)||
                    RelocationWithin(game,dest)||RelocationWithin(dest,game))
                    throw new IOException("Relocation overlaps the game installation.");
            }
            RelocationNoLinks(source);RelocationNoLinks(dest);RelocationNoLinks(preference);
        }
        static void ValidateRelocationPlan(RelocationPlan p)
        {
            ValidateRelocationPaths(p.source,p.destination,p.preference,p.next.gameRoot);
            bool staged=p.mode=="cross"||p.mode=="copy"||p.mode=="restore";
            if(p.mode!=null&&!staged||!RelocationSame(p.next.path,p.destination)||
                p.mode==null&&!SameVolume(p.source,p.destination)||p.mode=="cross"&&SameVolume(p.source,p.destination)||
                p.sourceParentId!=RelocationDirId(Path.GetDirectoryName(p.source))||
                p.targetParentId!=RelocationDirId(Path.GetDirectoryName(p.destination))||
                p.after!=RelocationTextHash(Data.Json.Serialize(p.next))||String.IsNullOrEmpty(p.sourceId)||
                (p.targetId==null)!=(p.backupName==null)||
                p.backupName!=null&&!System.Text.RegularExpressions.Regex.IsMatch(p.backupName,@"\ACSBackup[0-9]{3,4}\z")||
                !staged&&(p.keep.Count==0)!=(p.holdId==null)||p.registries.Count!=2||
                !new[]{"source-zips.json","auto-downloaded-zip-owners.json"}.All(n=>p.registries.Count(r=>r.name==n)==1))
                throw new IOException("Relocation plan or parent identities do not match.");
            foreach(var k in p.keep)
            {
                if(k==null||String.IsNullOrWhiteSpace(k.relative)||String.IsNullOrEmpty(k.identity)||
                    Data.Under(p.source,k.relative)!=Path.Combine(p.source,k.relative)||
                    p.keep.Any(other=>other!=k&&Kept(k.relative,new[]{other.relative})))
                    throw new InvalidDataException("Invalid retained download folder.");
            }
            foreach(var r in p.registries)
                if(r.contents!=null&&RelocationTextHash(r.contents)!=r.after)
                    throw new InvalidDataException("Invalid registry publication.");
            var targetKeeps=TargetKeeps(p);
            if(targetKeeps.Count!=0&&p.targetId==null)throw new InvalidDataException("Unexpected target download folders.");
            foreach(var k in targetKeeps)
                if(k==null||String.IsNullOrWhiteSpace(k.relative)||String.IsNullOrEmpty(k.identity)||
                    Data.Under(p.destination,k.relative)!=Path.Combine(p.destination,k.relative)||
                    targetKeeps.Any(other=>other!=k&&Kept(k.relative,new[]{other.relative})))
                    throw new InvalidDataException("Invalid target retained download folder.");
            if(staged)ValidateCrossSnapshot(p);
            string current=RelocationFileSha(p.preference);
            if(current!=p.before&&current!=p.after)
                throw new IOException("Storage preference changed after move approval.");
        }
        static void MoveRelocationDir(string from,string to,string expected)
        {
            string a=RelocationDirId(from),b=RelocationDirId(to);
            if(a==null&&b==expected)return;
            if(a!=expected||b!=null)throw new IOException("Relocation directory identity conflict: "+from+" / "+to);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(to)));
            using(var fromParents=new VerifiedRecycle.ParentPins(from))
            using(var toParents=new VerifiedRecycle.ParentPins(to))
            using(var h=OpenRelocationDir(from,true))
            {
                if(RelocationId(h)!=expected||Data.CheckedAttributes(to).HasValue)
                    throw new IOException("Relocation directory changed before move.");
                fromParents.Verify();toParents.Verify();
                byte[] name=Encoding.Unicode.GetBytes(Data.IoPath(to));
                int lengthOffset=IntPtr.Size==8?16:8,nameOffset=lengthOffset+4;
                byte[] buffer=new byte[nameOffset+name.Length+8];
                Array.Copy(BitConverter.GetBytes(name.Length),0,buffer,lengthOffset,4);
                Array.Copy(name,0,buffer,nameOffset,name.Length);
                IntPtr memory=Marshal.AllocHGlobal(buffer.Length);
                try
                {
                    Marshal.Copy(buffer,0,memory,buffer.Length);
                    if(!SetFileInformationByHandle(h,3,memory,(uint)buffer.Length))
                        throw new IOException("Verified directory move failed: "+from,new Win32Exception(Marshal.GetLastWin32Error()));
                }
                finally{Marshal.FreeHGlobal(memory);}
            }
            if(RelocationDirId(from)!=null||RelocationDirId(to)!=expected)
                throw new IOException("Relocation identity changed after move.");
        }
        [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateAuthorStageDirectory(string path,IntPtr attributes);
        // The consumer sees the original directory only after all of its
        // inputs have been verified. An interrupted or foreign tree is not
        // recursively erased or adopted as a later attempt.
        internal sealed class AuthorImportStage:IDisposable
        {
            internal readonly string DirectoryPath;
            readonly string destination,identity;
            VerifiedRecycle.ParentPins pins;
            internal AuthorImportStage(string target)
            {
                destination=Path.GetFullPath(target).TrimEnd('\\');
                RelocationNoLinks(destination);
                if(Data.CheckedAttributes(destination).HasValue)
                    throw new IOException("원본 준비 경로가 이미 있습니다. 기존 자료를 변경하지 않습니다.");
                string parent=Path.GetDirectoryName(destination);
                Directory.CreateDirectory(Data.IoPath(parent));
                DirectoryPath=Data.Under(parent,".author-stage-"+Guid.NewGuid().ToString("N"));
                using(var parentPins=new VerifiedRecycle.ParentPins(DirectoryPath))
                {
                    parentPins.Verify();
                    if(!CreateAuthorStageDirectory(Data.IoPath(DirectoryPath),IntPtr.Zero))
                        throw new IOException("원본 임시 준비 폴더 생성 실패",new Win32Exception(Marshal.GetLastWin32Error()));
                    pins=new VerifiedRecycle.ParentPins(Data.Under(DirectoryPath,".guard"));
                    try{identity=RelocationDirId(DirectoryPath);}
                    catch{pins.Dispose();pins=null;throw;}
                }
            }
            internal void Publish()
            {
                if(pins==null)throw new InvalidOperationException("원본 준비 작업이 이미 종료되었습니다.");
                pins.Verify();
                pins.Dispose();pins=null;
                MoveRelocationDir(DirectoryPath,destination,identity);
            }
            public void Dispose(){if(pins!=null){pins.Dispose();pins=null;}}
        }
        static void RelocationBoundary(string phase)
        {
        }
        static void FinishRelocationRecord(RelocationPlan p,string sha,string outcome)
        {
            string pending=RelocationPendingPath(p.preference),done=p.preference+".relocation-"+p.token+"."+outcome+".json";
            using(var parents=new VerifiedRecycle.ParentPins(pending))
            using(var file=BulkCleanup.OpenZipForRename(pending))
            {
                BulkCleanup.FileIdentity(file);
                if(Data.HashOpen(file,System.Threading.CancellationToken.None)!=sha||Data.CheckedAttributes(done).HasValue)
                    throw new IOException("Relocation recovery record changed.");
                parents.Verify();BulkCleanup.RenameVerifiedHandle(file,done);
            }
        }
        static void CheckRelocationRegistries(RelocationPlan p,string root)
        {
            foreach(var r in p.registries)
            {
                string sha=RelocationFileSha(Data.Under(root,r.name));
                if(sha!=r.before&&sha!=r.after)throw new IOException("ZIP registry changed during relocation: "+r.name);
            }
        }
        static StorageMoveResult ContinueRelocation(RelocationPlan p,string journalSha,Action<WorkProgress> progress)
        {
            ValidateRelocationPlan(p);
            string source=p.source,dest=p.destination,hold=RelocationHold(p),backup=RelocationBackup(p);
            string s=RelocationDirId(source),d=RelocationDirId(dest);
            if(s==p.sourceId)
            {
                if(RelocationFileSha(p.preference)!=p.before||
                    p.holdId!=null&&RelocationDirId(hold)!=p.holdId)
                    throw new IOException("Relocation source or download holding folder changed.");
                CheckRelocationRegistries(p,source);
                foreach(var k in p.keep)MoveRelocationDir(Data.Under(source,k.relative),Data.Under(hold,k.relative),k.identity);
                RelocationBoundary("keep");
                if(backup!=null)MoveRelocationDir(dest,backup,p.targetId);
                else if(d!=null)throw new IOException("Unexpected relocation destination.");
                RelocationBoundary("backup");
                if(progress!=null)progress(new WorkProgress("보관소 폴더 이동 중"));
                MoveRelocationDir(source,dest,p.sourceId);
                RelocationBoundary("source");
            }
            else if(d!=p.sourceId)throw new IOException("Original relocation directory cannot be identified.");
            if(RelocationDirId(dest)!=p.sourceId||backup!=null&&RelocationDirId(backup)!=p.targetId)
                throw new IOException("Relocation destination or backup identity changed.");
            if(p.holdId!=null)
            {
                MoveRelocationDir(hold,source,p.holdId);
                foreach(var k in p.keep)if(RelocationDirId(Data.Under(source,k.relative))!=k.identity)
                    throw new IOException("Retained download directory changed.");
            }
            else if(RelocationDirId(source)!=null)throw new IOException("Unexpected replacement of old storage.");
            RelocationBoundary("restore-keep");
            RestoreTargetKeeps(p);
            RelocationBoundary("restore-target-downloads");
            CheckRelocationRegistries(p,dest);
            if(progress!=null)progress(new WorkProgress("경로 설정 저장 중"));
            RelocationBoundary("before-preference");
            if(RelocationFileSha(p.preference)!=p.after)
                StartupRecords.Replace(p.preference,p.before,p.next,p.preference+".relocation-"+p.token+".previous.json");
            if(RelocationFileSha(p.preference)!=p.after)throw new IOException("Storage preference publication mismatch.");
            RelocationBoundary("preference");
            foreach(var r in p.registries)
            {
                string path=Data.Under(dest,r.name),sha=RelocationFileSha(path);
                if(sha==r.after)continue;
                if(sha!=r.before||r.contents==null)throw new IOException("ZIP registry changed before publication.");
                string temp=Data.Under(dest,".relocation-"+Guid.NewGuid().ToString("N")+".partial");
                byte[] bytes=Encoding.UTF8.GetBytes(r.contents);
                using(var output=BulkCleanup.CreateDownloadStaging(temp)){output.Write(bytes,0,bytes.Length);output.Flush(true);}
                StartupRecords.PublishPrepared(path,r.before,temp,r.after,Data.Under(dest,".relocation-"+p.token+"."+r.name+".previous"));
            }
            RelocationBoundary("remap");
            if(RelocationFileSha(p.preference)!=p.after||RelocationDirId(dest)!=p.sourceId)
                throw new IOException("Relocation completion cannot be verified.");
            foreach(var r in p.registries)if(RelocationFileSha(Data.Under(dest,r.name))!=r.after)
                throw new IOException("ZIP registry completion mismatch.");
            RelocationBoundary("before-complete");
            FinishRelocationRecord(p,journalSha,"complete");
            return new StorageMoveResult{backup=backup};
        }
        static void CheckCurrentRelocationPreference(string source,string preference)
        {
            RequireNoRelocation(preference);
            RelocationNoLinks(preference);
            if(Data.CheckedAttributes(preference).HasValue)
            {
                var old=Data.Read<StoragePreference>(preference);
                if(old==null||String.IsNullOrWhiteSpace(old.path)||
                    !RelocationSame(Path.GetFullPath(old.path).TrimEnd('\\'),source))
                    throw new IOException("현재 연결 설정이 다른 보관소로 변경되었습니다. 새로고침 후 다시 시도해 주세요.");
            }
            RequirePublicationAccess(preference);
        }
        static StorageMoveResult StartSameVolumeRelocation(string source,string dest,string preference,
            StoragePreference old,string gameRoot,string downloads,List<string> keep,Action<WorkProgress> progress,string previousDownloads)
        {
            preference=Path.GetFullPath(preference);
            var next=new StoragePreference{path=dest,gameRoot=gameRoot??old.gameRoot,downloadsPath=downloads};
            ValidateRelocationPaths(source,dest,preference,next.gameRoot);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(dest)));
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(preference)));
            var p=new RelocationPlan{schema=1,token=Guid.NewGuid().ToString("N"),preference=preference,
                source=source,destination=dest,before=RelocationFileSha(preference),next=next,
                after=RelocationTextHash(Data.Json.Serialize(next)),sourceId=RelocationDirId(source),
                targetId=RelocationDirId(dest),sourceParentId=RelocationDirId(Path.GetDirectoryName(source)),
                targetParentId=RelocationDirId(Path.GetDirectoryName(dest)),
                keep=keep.Select(k=>new RelocationKeep{relative=k,identity=RelocationDirId(Data.Under(source,k))}).ToList(),
                registries=CaptureRelocationRegistries(source,dest,keep)};
            if(p.targetId!=null)
            {
                p.backupName=Path.GetFileName(BackupPath(dest));
            }
            p.targetKeep=CaptureTargetKeeps(source,dest,keep,previousDownloads,downloads);
            if(p.keep.Count!=0)
            {
                string hold=RelocationHold(p);
                if(Data.CheckedAttributes(hold).HasValue)throw new IOException("Download hold already exists.");
                Directory.CreateDirectory(Data.IoPath(hold));p.holdId=RelocationDirId(hold);
            }
            ValidateRelocationPlan(p);
            string journal=RelocationPendingPath(preference);
            Library.WriteRecoveryJsonNew(journal,ProtectRelocation(p));
            string journalSha=RelocationFileSha(journal);
            RelocationBoundary("journal");
            try{return ContinueRelocation(p,journalSha,progress);}
            catch
            {
                // An ordinary failure before any move can be retired. Never
                // clear a record if either tree or a retained folder moved.
                if(RelocationDirId(source)==p.sourceId&&RelocationDirId(dest)==p.targetId&&
                    RelocationFileSha(preference)==p.before&&
                    (p.targetId==null||RelocationDirId(RelocationBackup(p))==null)&&
                    p.keep.All(k=>RelocationDirId(Data.Under(source,k.relative))==k.identity))
                    FinishRelocationRecord(p,journalSha,"not-started");
                throw;
            }
        }
        internal static bool RecoverRelocation(string preference,Func<string,bool> approve)
        {return RecoverRelocationWithReport(preference,approve,null);}
        internal static bool RecoverRelocationWithReport(string preference,Func<string,bool> approve,Action<string> report)
        {
            preference=Path.GetFullPath(preference);
            if(!HasPendingRelocation(preference))return true;
            string sha;
            var p=ReadRelocation(preference,out sha);
            ValidateRelocationPlan(p);
            if(approve==null||!approve("중단된 보관소 이동을 복구합니다. 기존 원본과 백업은 덮어쓰지 않습니다.\n이전: "+p.source+"\n대상: "+p.destination))return false;
            using(CcmTransitionGate.EnterRelocationRecovery(p.source,p.destination,preference))
            {
                if(RelocationFileSha(RelocationPendingPath(preference))!=sha)throw new IOException("Relocation approval expired.");
                StorageMoveResult result;
                if(p.mode=="cross"||p.mode=="copy"||p.mode=="restore")
                {
                    try{result=ContinueCrossRelocation(p,sha,null,true);}
                    catch{TryRetireUnpublishedCross(p,sha);throw;}
                }
                else result=ContinueRelocation(p,sha,null);
                if(report!=null&&result.warning!=null)report(result.warning);
                return true;
            }
        }
    }
}

