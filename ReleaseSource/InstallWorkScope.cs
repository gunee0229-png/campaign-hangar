using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace CampaignHangar
{
    public static partial class Storage
    {
        // No recursive cleanup of a pathname, even a freshly generated GUID.
        // Record only known outputs; remove only unchanged file objects and
        // verified empty directories. Unrecognized or substituted data stays.
        internal sealed class InstallWorkScope:IDisposable
        {
            internal readonly string Root;
            readonly Dictionary<string,string> dirs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string,RelocationFile> files=new Dictionary<string,RelocationFile>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string,string> contentStamps=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            // Only fresh CREATE_NEW exclusive import streams are eligible.
            // A duplicated handle prolongs the same exclusive file object;
            // no reopened path, timestamp or prior installation is trusted.
            readonly Dictionary<string,FileStream> sealedOutputs=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
            [DllImport("kernel32.dll")]
            static extern bool DuplicateHandle(IntPtr sourceProcess,Microsoft.Win32.SafeHandles.SafeFileHandle source,IntPtr targetProcess,
                out Microsoft.Win32.SafeHandles.SafeFileHandle target,uint access,bool inherit,uint options);
            internal void SealExtracted(string path,FileStream source)
            {
                if(!reuseContentStamps||source.Length<131072||sealedOutputs.Count>=12288)return;
                Microsoft.Win32.SafeHandles.SafeFileHandle copy;
                var self=new IntPtr(-1);
                if(!DuplicateHandle(self,source.SafeFileHandle,self,out copy,0,false,2))return;
                try{sealedOutputs.Add(path,new FileStream(copy,FileAccess.Read,1,false));}
                catch{copy.Dispose();throw;}
            }
            internal void ReleaseExtracted(string path)
            {
                FileStream stream;
                if(sealedOutputs.TryGetValue(path,out stream)){sealedOutputs.Remove(path);stream.Dispose();}
            }
            void ReleaseAllExtracted()
            {
                foreach(var stream in sealedOutputs.Values)stream.Dispose();
                sealedOutputs.Clear();
            }
            readonly bool reuseContentStamps;
            VerifiedRecycle.ParentPins rootPins;
            // Bounded, operation-local directory leases. A file import
            // alternates between the payload and deployment directories.
            // Keep those physical parent handles rather than reopen each
            // ancestor several times per small file. Identity and path are
            // still verified against the original creation record.
            readonly Dictionary<string,VerifiedRecycle.ParentPins> parentCache=
                new Dictionary<string,VerifiedRecycle.ParentPins>(StringComparer.OrdinalIgnoreCase);
            readonly Queue<string> parentOrder=new Queue<string>();
            internal InstallWorkScope(string root,bool allowFreshImportReuse=false)
            {
                Root=Path.GetFullPath(root).TrimEnd('\\');
                reuseContentStamps=allowFreshImportReuse&&VerifiedRecycle.SupportsContentStamp(Root);
                RelocationNoLinks(Root);
                if(Data.CheckedAttributes(Root).HasValue)throw new IOException("설치 작업 폴더가 이미 있습니다.");
                Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(Root)));
                using(var parents=new VerifiedRecycle.ParentPins(Root))
                {
                    parents.Verify();
                    if(!CreateAuthorStageDirectory(Data.IoPath(Root),IntPtr.Zero))
                        throw new IOException("설치 작업 폴더 생성 실패",new Win32Exception(Marshal.GetLastWin32Error()));
                    rootPins=new VerifiedRecycle.ParentPins(Data.Under(Root,".guard"));
                    try{dirs.Add(Root,RelocationDirId(Root));}
                    catch{Dispose();throw;}
                }
            }
            string CheckedFile(string path,bool checkAncestors=true)
            {
                string full=Path.GetFullPath(path);
                if(!full.StartsWith(Root+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("설치 작업 폴더 외부 경로입니다.");
                if(checkAncestors)RelocationNoLinks(full);
                else Data.CheckedAttributes(full);
                return full;
            }
            IEnumerable<string> Ancestors(string path)
            {
                var stack=new Stack<string>();
                for(string p=Path.GetDirectoryName(path);!RelocationSame(p,Root);p=Path.GetDirectoryName(p))
                    stack.Push(p);
                stack.Push(Root);return stack;
            }
            void CheckRoot()
            {
                if(rootPins==null)throw new IOException("설치 작업 폴더가 이미 종료되었습니다.");
                if(!rootPins.MatchRecordedDirectories(Root,dirs))throw new IOException("설치 작업 폴더가 변경되었습니다.");
            }
            VerifiedRecycle.ParentPins RecordedParentPin(string path)
            {
                if(rootPins==null)throw new ObjectDisposedException("InstallWorkScope");
                string parent=Path.GetDirectoryName(path);
                if(RelocationSame(parent,Root))return rootPins;
                VerifiedRecycle.ParentPins pin;
                if(parentCache.TryGetValue(parent,out pin))return pin;
                if(parentCache.Count>=12)
                {
                    string old=parentOrder.Dequeue();
                    parentCache[old].Dispose();parentCache.Remove(old);
                }
                pin=new VerifiedRecycle.ParentPins(path);
                parentCache.Add(parent,pin);parentOrder.Enqueue(parent);return pin;
            }
            internal void PrepareParent(string path)
            {
                path=CheckedFile(path,false);
                if(dirs.ContainsKey(Path.GetDirectoryName(path)))
                {
                    if(!ParentsMatch(path))throw new IOException("설치 작업 하위 폴더가 변경되었습니다.");
                    return;
                }
                CheckRoot();
                foreach(string dir in Ancestors(path))
                {
                    string id;
                    if(dirs.TryGetValue(dir,out id))
                    {
                        if(RelocationDirId(dir)!=id)throw new IOException("설치 작업 하위 폴더가 변경되었습니다.");
                        continue;
                    }
                    using(var parents=new VerifiedRecycle.ParentPins(dir))
                    {
                        parents.Verify();
                        if(Data.CheckedAttributes(dir).HasValue||!CreateAuthorStageDirectory(Data.IoPath(dir),IntPtr.Zero))
                            throw new IOException("소유하지 않은 설치 작업 하위 폴더를 사용하지 않습니다: "+dir);
                        dirs.Add(dir,RelocationDirId(dir));
                    }
                }
            }
            internal void PrepareDirectory(string path)
            {
                PrepareParent(Data.Under(path,".scope-anchor"));
            }
            void RecordParents(string path)
            {
                if(dirs.ContainsKey(Path.GetDirectoryName(path)))
                {
                    if(!ParentsMatch(path))throw new IOException("설치 작업 하위 폴더가 변경되었습니다.");
                    return;
                }
                CheckRoot();
                foreach(string dir in Ancestors(path))
                {
                    string existing,current=RelocationDirId(dir);
                    if(current==null||dirs.TryGetValue(dir,out existing)&&existing!=current)
                        throw new IOException("설치 작업 하위 폴더가 변경되었습니다.");
                    dirs[dir]=current;
                }
            }
            internal void RecordOpen(string path,FileStream input,string sha)
            {
                path=CheckedFile(path,false);
                // The same live parent handles were checked by PrepareParent.
                // The open file's canonical path and identity are checked below.
                VerifiedRecycle.ParentPins held;
                if(parentCache.TryGetValue(Path.GetDirectoryName(path),out held))held.VerifyDirectParent();
                else RecordParents(path);
                string id=BulkCleanup.FileIdentity(input);
                VerifiedRecycle.RequireOpenedFilePath(input,path);
                if(files.ContainsKey(path))throw new IOException("중복 설치 작업 파일.");
                files.Add(path,new RelocationFile{identity=id,bytes=input.Length,sha=sha});
                if(reuseContentStamps)contentStamps[path]=VerifiedRecycle.ContentStamp(input);
            }
            internal void WriteRecord(string path,object value)
            {
                PrepareParent(path);
                byte[] bytes=new System.Text.UTF8Encoding(false,true).GetBytes(Data.Json.Serialize(value));
                using(var output=BulkCleanup.CreateDownloadStaging(path,4096))
                {
                    bool recorded=false;
                    try
                    {
                        output.Write(bytes,0,bytes.Length);output.Flush(true);output.Position=0;
                        RecordOpen(path,output,Data.HashOpen(output,CancellationToken.None));recorded=true;
                    }
                    finally
                    {
                        if(!recorded)try{BulkCleanup.DiscardDownloadStaging(output);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
            }
            internal void RecordVerified(string path,string sha,CancellationToken cancellation)
            {
                path=CheckedFile(path);
                using(var parents=new VerifiedRecycle.ParentPins(path))
                using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(!String.Equals(Data.HashOpen(input,cancellation),sha,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("검증한 설치 작업 파일이 변경되었습니다: "+path);
                    parents.Verify();RecordOpen(path,input,sha.ToLowerInvariant());
                }
            }
            internal void RequireRecordedFile(string path,FileStream input,string sha=null)
            {
                path=CheckedFile(path,false);
                RelocationFile expected;
                if(!files.TryGetValue(path,out expected)||!ParentsMatch(path)||
                    BulkCleanup.FileIdentity(input)!=expected.identity||input.Length!=expected.bytes||
                    sha!=null&&sha!=expected.sha)
                    throw new IOException("기록되지 않았거나 변경된 설치 작업 파일입니다: "+path);
                VerifiedRecycle.RequireOpenedFilePath(input,path);
                if(reuseContentStamps&&sha!=null)contentStamps[path]=VerifiedRecycle.ContentStamp(input);
            }
            // Only fresh, operation-owned NTFS files can reuse a digest.
            // Identity, parent ownership and the opened physical path are
            // still checked. A changed/unsupported stamp requires a new read.
            internal string ReusableRecordedDigest(string path,FileStream input)
            {
                path=Path.GetFullPath(path);
                RequireRecordedFile(path,input);
                if(!reuseContentStamps)return null;
                string stamp;
                return contentStamps.TryGetValue(path,out stamp)&&stamp!=null&&
                    stamp==VerifiedRecycle.ContentStamp(input)?files[path].sha:null;
            }
            internal string[] RecordedFilesUnder(string directory)
            {
                string prefix=CheckedFile(directory).TrimEnd('\\')+"\\";
                return files.Keys.Where(path=>path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            internal void RequireRecordedTree(bool verifyHashes,Action<WorkProgress> progress=null)
            {
                CheckRoot();
                int fileCount=0,dirCount=0;
                long last=0;
                byte[] scratch=verifyHashes?new byte[1024*1024]:null;
                string stage=verifyHashes?"설치 자료 전체 무결성 검증 중":"압축 해제 자료 구조·식별 검증 중";
                if(progress!=null)progress(new WorkProgress(stage,0,files.Count));
                var pending=new Stack<string>();pending.Push(Root);
                while(pending.Count!=0)
                {
                    string dir=pending.Pop(),identity;
                    if(!dirs.TryGetValue(dir,out identity)||RelocationDirId(dir)!=identity)
                        throw new IOException("기록되지 않았거나 변경된 설치 작업 폴더입니다: "+dir);
                    dirCount++;
                    // The directory and its ancestors cannot be renamed during this
                    // batch. Check their recorded identities at both boundaries.
                    var batch=RecordedParentPin(Path.Combine(dir,".inventory"));
                    if(!batch.MatchRecordedDirectories(Root,dirs))throw new IOException("설치 폴더 식별 정보가 변경되었습니다.");
                    foreach(string child in Data.Entries(dir))
                    {
                        string path=Path.Combine(dir,Path.GetFileName(child));
                        var attrs=Data.CheckedAttributes(path);
                        if(!attrs.HasValue)throw new IOException("설치 작업 자료가 사라졌습니다.");
                        if((attrs.Value&FileAttributes.Directory)!=0){pending.Push(path);continue;}
                        FileStream held;
                        if(sealedOutputs.TryGetValue(path,out held))
                        {
                            RelocationFile record;
                            if(!files.TryGetValue(path,out record)||held.Length!=record.bytes||
                                BulkCleanup.FileIdentity(held)!=record.identity)throw new IOException("설치 파일이 변경되었습니다: "+path);
                            VerifiedRecycle.RequireOpenedFilePath(held,path);
                        }
                        else
                        using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
                        {
                            RelocationFile expected;
                            if(!files.TryGetValue(path,out expected)||BulkCleanup.FileIdentity(input)!=expected.identity||
                                input.Length!=expected.bytes)throw new IOException("설치 검증 중 파일이 변경되었습니다: "+path);
                            VerifiedRecycle.RequireOpenedFilePath(input,path);
                            string stamp;
                            if(verifyHashes&&(!reuseContentStamps||!contentStamps.TryGetValue(path,out stamp)||
                                stamp==null||stamp!=VerifiedRecycle.ContentStamp(input))&&
                                Data.HashOpen(input,CancellationToken.None,null,true,scratch)!=expected.sha)
                                throw new IOException("설치 검증 중 내용이 변경되었습니다: "+path);
                        }
                        fileCount++;
                        long now=System.Diagnostics.Stopwatch.GetTimestamp();
                        if(progress!=null&&(fileCount==files.Count||now-last>=System.Diagnostics.Stopwatch.Frequency/2))
                        {
                            last=now;
                            progress(new WorkProgress(stage,fileCount,files.Count){detail=Path.GetFileName(path)});
                        }
                    }
                    if(!batch.MatchRecordedDirectories(Root,dirs))throw new IOException("설치 폴더가 검증 중 변경되었습니다.");
                }
                if(fileCount!=files.Count||dirCount!=dirs.Count)
                    throw new IOException("설치 작업 파일 또는 폴더 목록이 변경되었습니다.");
                CheckRoot();
            }
            internal InstallShapeProof CaptureRecordedTree()
            {
                // A single physical/hash tree walk produces the exact
                // proof that the guarded rename will verify again. Compare
                // every captured member with the original creation record,
                // not merely a root hash or an enumerated path.
                CheckRoot();
                var proof=new InstallShapeProof{root=Root};
                proof.hash=CaptureInstallShape(proof,Root,"",new byte[1024*1024]);
                if(proof.files.Count!=files.Count||proof.directories.Count!=dirs.Count)
                    throw new IOException("설치 작업 파일 또는 폴더 목록이 변경되었습니다.");
                foreach(var pair in proof.directories)
                {
                    string expected;
                    if(!dirs.TryGetValue(ShapeProofPath(proof,pair.Key),out expected)||expected!=pair.Value)
                        throw new IOException("설치 작업 폴더가 변경되었습니다.");
                }
                foreach(var pair in proof.files)
                {
                    RelocationFile expected;
                    if(!files.TryGetValue(ShapeProofPath(proof,pair.Key),out expected)||
                        expected.identity!=pair.Value.identity||expected.bytes!=pair.Value.bytes||expected.sha!=pair.Value.sha)
                        throw new IOException("설치 작업 파일이 변경되었습니다.");
                }
                CheckRoot();return proof;
            }
            internal InstallShapeProof RecordedSubtree(string path,string expected)
            {
                CheckRoot();path=CheckedFile(path);
                if(expected==null)return null;
                var proof=new InstallShapeProof{root=path,hash=expected};
                string prefix=path+"\\";
                foreach(var entry in dirs)
                    if(RelocationSame(entry.Key,path)||entry.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                        proof.directories.Add(RelocationSame(entry.Key,path)?"":entry.Key.Substring(prefix.Length),entry.Value);
                foreach(var entry in files)
                    if(RelocationSame(entry.Key,path)||entry.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                        proof.files.Add(RelocationSame(entry.Key,path)?"":entry.Key.Substring(prefix.Length),entry.Value);
                if(!proof.directories.ContainsKey("")&&!proof.files.ContainsKey(""))
                    throw new IOException("설치 준비 소유권 기록을 찾지 못했습니다: "+path);
                return proof;
            }
            bool ParentsMatch(string path)
            {
                return RecordedParentPin(path).MatchRecordedDirectories(Root,dirs);
            }
            internal void Cleanup()
            {
                ReleaseAllExtracted();
                CheckRoot();
                foreach(var pair in files)
                {
                    try
                    {
                        if(!ParentsMatch(pair.Key)||!Data.CheckedAttributes(pair.Key).HasValue)continue;
                        using(var parents=new VerifiedRecycle.ParentPins(pair.Key))
                        using(var input=BulkCleanup.OpenZipForRename(pair.Key))
                        {
                            if(!ParentsMatch(pair.Key)||BulkCleanup.FileIdentity(input)!=pair.Value.identity||
                                input.Length!=pair.Value.bytes)continue;
                            string stamp;
                            if(!reuseContentStamps||!contentStamps.TryGetValue(pair.Key,out stamp)||stamp==null||
                                stamp!=VerifiedRecycle.ContentStamp(input))
                                if(Data.HashOpen(input,CancellationToken.None)!=pair.Value.sha)continue;
                            parents.Verify();BulkCleanup.DiscardDownloadStaging(input);
                        }
                    }
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
                // Root pin must be released before removing that empty root.
                Dispose();
                foreach(var pair in dirs.OrderByDescending(p=>p.Key.Length))
                {
                    try
                    {
                        if(RelocationDirId(pair.Key)!=pair.Value)continue;
                        using(var parents=new VerifiedRecycle.ParentPins(pair.Key))
                        using(var h=OpenRelocationDir(pair.Key,true))
                        {
                            if(RelocationId(h)!=pair.Value||Directory.EnumerateFileSystemEntries(Data.IoPath(pair.Key)).Any())continue;
                            byte remove=1;parents.Verify();
                            SetFileInformationByHandle(h,4,ref remove,1);
                        }
                    }
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
                if(Directory.Exists(Data.IoPath(Root)))Console.Error.WriteLine("Unverified or locked installation work retained: "+Root);
            }
            // Child handles deny directory rename. Keep the root pinned for
            // cleanup and retain the recorded identities across the move.
            internal void ReleaseChildrenForPublish()
            {
                CheckRoot();
                ReleaseChildHandles();
            }
            void ReleaseChildHandles()
            {
                ReleaseAllExtracted();
                foreach(var pin in parentCache.Values)pin.Dispose();
                parentCache.Clear();parentOrder.Clear();
            }
            public void Dispose()
            {
                ReleaseChildHandles();
                if(rootPins!=null){rootPins.Dispose();rootPins=null;}
            }
        }
        internal static void DeleteExactInstallFile(string path,string expectedSha,string expectedIdentity=null)
        {
            RelocationNoLinks(path);
            if(String.IsNullOrWhiteSpace(expectedSha))throw new IOException("삭제할 파일의 검증값이 없습니다.");
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var input=BulkCleanup.OpenZipForRename(path))
            {
                string identity=BulkCleanup.FileIdentity(input);
                if(expectedIdentity!=null&&identity!=expectedIdentity)
                    throw new IOException("삭제 전 설치 파일의 식별 정보가 변경되었습니다: "+path);
                if(Data.HashOpen(input,CancellationToken.None)!=expectedSha)
                    throw new IOException("삭제 전 설치 파일이 변경되었습니다: "+path);
                parents.Verify();BulkCleanup.DiscardDownloadStaging(input);
            }
        }
        internal static void RemoveEmptyInstallFolder(string path,string expectedIdentity=null)
        {
            RelocationNoLinks(path);
            string identity=RelocationDirId(path);
            if(identity==null)return;
            if(expectedIdentity!=null&&identity!=expectedIdentity)
                throw new IOException("정리할 폴더가 변경되었습니다: "+path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var handle=OpenRelocationDir(path,true))
            {
                if(RelocationId(handle)!=identity||Directory.EnumerateFileSystemEntries(Data.IoPath(path)).Any())return;
                byte remove=1;parents.Verify();
                SetFileInformationByHandle(handle,4,ref remove,1);
            }
        }
        // Snapshot every exact member of a verified whole-container tree.
        // A directory hash alone is not authority to recursively erase the
        // path after a later substitution or addition.
        internal sealed class InstallShapeProof
        {
            internal string root,hash;
            internal Dictionary<string,string> directories=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            internal Dictionary<string,RelocationFile> files=new Dictionary<string,RelocationFile>(StringComparer.OrdinalIgnoreCase);
            // In-memory only; unchanged NTFS file bytes can be reused
            // through a guarded same-volume rename. No persistent cache.
            internal Dictionary<string,string> contentStamps=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        }
        static string CaptureInstallShape(InstallShapeProof proof,string path,string relative,byte[] scratch,VerifiedRecycle.ParentPins parentPin=null,
            InstallShapeProof previous=null,bool contentStampSupported=false,Func<string,FileStream,string,string> existingHash=null,
            bool parallelBranch=false)
        {
            // The live parent lease already denies ancestor replacement.
            // CheckedAttributes still rejects a reparse point at this child.
            if(parentPin==null)RelocationNoLinks(path);
            var attrs=Data.CheckedAttributes(path);
            if(!attrs.HasValue)throw new IOException("검증 중 컨테이너가 사라졌습니다: "+path);
            if((attrs.Value&FileAttributes.Directory)==0)
            {
                // The containing directory walk already owns a pin on every
                // ancestor. Reuse it for direct children rather than reopen
                // the entire chain for each file. Never borrow a pin across
                // containers or across the rename boundary.
                using(var ownedParents=parentPin==null?new VerifiedRecycle.ParentPins(path):null)
                {
                    var parents=parentPin??ownedParents;
                    // The enclosing directory walk owns all ancestor pins.
                    // Verify the pinned parent once at entry and exit
                    // and the actual opened file, not every ancestor's
                    // complete path twice for every small file.
                    if(parentPin==null)parents.Verify();
                    using(var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan))
                    {
                        string identity=BulkCleanup.FileIdentity(stream);
                        VerifiedRecycle.RequireOpenedFilePath(stream,path);
                        string stamp=contentStampSupported?VerifiedRecycle.ContentStamp(stream):null;
                        string oldStamp;RelocationFile prior;
                        string sha=stamp!=null&&previous!=null&&
                            previous.contentStamps.TryGetValue(relative,out oldStamp)&&oldStamp==stamp&&
                            previous.files.TryGetValue(relative,out prior)&&prior.identity==identity&&prior.bytes==stream.Length?
                            prior.sha:null;
                        if(sha==null&&existingHash!=null)sha=existingHash(path,stream,stamp);
                        if(sha==null)sha=Data.HashOpen(stream,CancellationToken.None,null,true,scratch);
                        if(parentPin==null)parents.Verify();
                        int count;
                        lock(proof)
                        {
                            proof.files.Add(relative,new RelocationFile{identity=identity,bytes=stream.Length,sha=sha});
                            if(stamp!=null)proof.contentStamps.Add(relative,stamp);
                            count=proof.files.Count;
                        }
                        TransitionIoProgress.TreeStep(count,Path.GetFileName(path));
                        return sha;
                    }
                }
            }
            string directoryId=RelocationDirId(path);
            lock(proof)proof.directories.Add(relative,directoryId);
            string[] entries;
            using(var pin=parentPin==null?new VerifiedRecycle.ParentPins(Data.Under(path,".shape-anchor")):parentPin.PinChild(path))
            {
                var names=Data.Entries(path).Select(Path.GetFileName).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
                entries=new string[names.Length];
                // Keep the parent pinned until all reads finish. Hash in the original sorted order.
                const int readers=4;
                bool parallel=!parallelBranch&&scratch==null&&names.Length>=readers&&(previous!=null||existingHash!=null);
                Action<int> read=i=>{
                    string name=names[i];
                    string suffix=relative.Length==0?name:Path.Combine(relative,name);
                    string digest=CaptureInstallShape(proof,Path.Combine(path,name),suffix,scratch,pin,previous,contentStampSupported,existingHash,parallelBranch||parallel);
                    bool dir=digest.StartsWith("dir:",StringComparison.Ordinal);
                    entries[i]=(dir?"D:":"F:")+name.ToLowerInvariant()+":"+(dir?digest.Substring(4):digest);
                };
                if(!parallel)for(int i=0;i<names.Length;i++)read(i);
                else try
                {
                    System.Threading.Tasks.Parallel.For(0,names.Length,
                        new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=readers},read);
                }
                catch(AggregateException error)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.GetBaseException()).Throw();
                    throw;
                }
                pin.Verify();
                if(RelocationDirId(path)!=directoryId)throw new IOException("컨테이너 폴더가 변경되었습니다.");
            }
            return "dir:"+RelocationTextHash(String.Join("\n",entries));
        }
        internal static InstallShapeProof CaptureInstallShapeProof(string root,string expected)
        {
            if(String.IsNullOrWhiteSpace(expected))throw new InvalidDataException("컨테이너 검증값이 없습니다.");
            var proof=CaptureInstallShapeProof(root);
            if(proof.hash!=expected)throw new IOException("모드 컨테이너 SHA 또는 구조가 다릅니다: "+root);
            return proof;
        }
        internal static InstallShapeProof CaptureInstallShapeProof(string root,string expected,Func<string,FileStream,string,string> existingHash)
        {
            if(String.IsNullOrWhiteSpace(expected))throw new InvalidDataException("Missing container digest.");
            var proof=new InstallShapeProof{root=Path.GetFullPath(root)};
            proof.hash=CaptureInstallShape(proof,proof.root,"",null,null,null,
                VerifiedRecycle.SupportsContentStamp(root),existingHash);
            if(proof.hash!=expected)throw new IOException("Container changed before verified movement: "+root);
            return proof;
        }
        internal static InstallShapeProof CaptureInstallShapeProof(string root)
        {
            var proof=new InstallShapeProof{root=Path.GetFullPath(root)};
            proof.hash=CaptureInstallShape(proof,proof.root,"",null,null,null,
                VerifiedRecycle.SupportsContentStamp(root));return proof;
        }
        internal static InstallShapeProof RefreshInstallShapeProof(string root,InstallShapeProof previous)
        {
            var proof=new InstallShapeProof{root=Path.GetFullPath(root)};
            // Callers must compare the entire inventory and identity, not
            // merely the cached digest. Unsupported volumes rehash normally.
            proof.hash=CaptureInstallShape(proof,proof.root,"",null,null,previous,
                VerifiedRecycle.SupportsContentStamp(root));
            RequireSameShapeProof(previous,proof);return proof;
        }
        static string ShapeProofPath(InstallShapeProof proof,string relative)
        {return relative.Length==0?proof.root:Data.Under(proof.root,relative);}
        static bool ShapeProofParentsMatch(InstallShapeProof proof,string relative)
        {
            if(!proof.directories.ContainsKey(""))return relative.Length==0;
            string parent=relative;
            while(parent.Length!=0)
            {
                parent=Path.GetDirectoryName(parent)??"";
                string identity;
                if(!proof.directories.TryGetValue(parent,out identity)||RelocationDirId(ShapeProofPath(proof,parent))!=identity)
                    return false;
            }
            return RelocationDirId(proof.root)==proof.directories[""];
        }
        internal static void RequireShapeProofParents(InstallShapeProof proof,string relative)
        {
            if(!ShapeProofParentsMatch(proof,relative))
                throw new IOException("검증한 컨테이너의 상위 폴더가 변경되었습니다.");
        }
        internal static void RequireSameShapeProof(InstallShapeProof expected,InstallShapeProof actual)
        {
            if(expected.hash!=actual.hash||expected.directories.Count!=actual.directories.Count||
                expected.files.Count!=actual.files.Count)
                throw new IOException("컨테이너 검증 이후 자료가 변경되었습니다.");
            foreach(var pair in expected.directories)
            {
                string identity;
                if(!actual.directories.TryGetValue(pair.Key,out identity)||identity!=pair.Value)
                    throw new IOException("컨테이너 하위 폴더가 교체되었습니다.");
            }
            foreach(var pair in expected.files)
            {
                RelocationFile current;
                if(!actual.files.TryGetValue(pair.Key,out current)||current.identity!=pair.Value.identity||
                    current.bytes!=pair.Value.bytes||current.sha!=pair.Value.sha)
                    throw new IOException("컨테이너 파일이 교체되었습니다.");
            }
        }
        static void InstallShapeBoundary(string phase,string path)
        {
        }
        static bool SameInstallFileIndex(string left,string right)
        {
            if(left==null||right==null)return false;
            var a=left.Split(':');var b=right.Split(':');
            return a.Length==5&&b.Length==5&&a.Take(3).SequenceEqual(b.Take(3));
        }
        internal static void RequireNewDeploymentDirectory(string path)
        {
            if(Data.CheckedAttributes(path).HasValue||!CreateAuthorStageDirectory(Data.IoPath(path),IntPtr.Zero))
                throw new IOException("배포 복사 폴더를 새로 생성하지 못했습니다: "+path);
        }
        internal static void MoveVerifiedInstallShape(string source,string destination,string expected)
        {MoveRecordedInstallShape(source,destination,expected,null);}
        // Recycle staging is a reversible, same-volume directory rename.
        // It is followed immediately by the Shell's verified PreDelete
        // callback; do not hash the same tree a second time between them.
        // This special path is never used for application or permanent
        // deletion, and still compares full contents immediately before
        // the rename AND immediately before/after recycle.
        internal static InstallShapeProof StageDirectoryForVerifiedRecycle(string source,string destination,InstallShapeProof proof)
        {
            if(proof==null||!RelocationSame(Path.GetFullPath(source),proof.root)||!proof.directories.ContainsKey(""))
                throw new IOException("휴지통 이동의 보관 폴더 검증 기록이 없습니다.");
            RelocationNoLinks(source);RelocationNoLinks(destination);
            if(!SameVolume(source,destination)||Data.CheckedAttributes(destination).HasValue)
                throw new IOException("휴지통 보호 이동 경로가 올바르지 않습니다.");
            InstallShapeBoundary("before-move",source);
            RequireSameShapeProof(proof,CaptureInstallShapeProof(source,proof.hash));
            MoveRelocationDir(source,destination,proof.directories[""]);
            RequireInstallDirectoryIdentity(destination,proof.directories[""]);
            if(Data.CheckedAttributes(source).HasValue)throw new IOException("이전 위치에 새 자료가 있습니다.");
            return new InstallShapeProof{root=Path.GetFullPath(destination),hash=proof.hash,
                directories=proof.directories,files=proof.files};
        }
        internal static string InstallFolderIdentity(string path)
        {return RelocationDirId(path);}
        internal static void MoveExactInstallFolder(string source,string destination,string identity)
        {
            if(String.IsNullOrEmpty(identity))throw new IOException("설치 폴더의 식별 기록이 없습니다.");
            MoveRelocationDir(source,destination,identity);
        }
        // Only for a journaled directory with no earlier inventory to compare.
        // Capture once at the last pre-rename boundary, then verify the complete
        // destination against that exact inventory. Never accept a stale receipt.
        internal static void MoveFreshJournalDirectory(string source,string destination,string expected,
            Func<string,FileStream,string,string> existingHash)
        {
            RelocationNoLinks(source);RelocationNoLinks(destination);
            if(existingHash==null||!SameVolume(source,destination)||Data.CheckedAttributes(destination).HasValue||
                expected==null||!expected.StartsWith("dir:",StringComparison.Ordinal))
                throw new IOException("Invalid journal directory move.");
            string identity=RelocationDirId(source);
            if(String.IsNullOrEmpty(identity))throw new IOException("Missing directory identity.");
            InstallShapeBoundary("before-move",source);
            var proof=CaptureInstallShapeProof(source,expected,existingHash);
            if(proof.directories[""]!=identity||Data.CheckedAttributes(destination).HasValue)
                throw new IOException("Journal directory changed before move.");
            MoveRelocationDir(source,destination,identity);
            RefreshInstallShapeProof(destination,proof);
            if(Data.CheckedAttributes(source).HasValue)throw new IOException("Source occupied after move.");
        }
        internal static InstallShapeProof MoveRecordedInstallShape(string source,string destination,string expected,InstallShapeProof recorded)
        {
            RelocationNoLinks(source);RelocationNoLinks(destination);
            if(!SameVolume(source,destination))throw new IOException("파일·폴더 구조 교체에는 같은 볼륨의 복구 보관소가 필요합니다.");
            if(Data.CheckedAttributes(destination).HasValue)throw new IOException("컨테이너 이동 대상이 이미 있습니다.");
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            var attrs=Data.CheckedAttributes(source);
            if(!attrs.HasValue||String.IsNullOrWhiteSpace(expected))
                throw new IOException("컨테이너 원본 또는 검증값이 없습니다.");
            InstallShapeProof proof;
            if(recorded!=null&&(!RelocationSame(recorded.root,Path.GetFullPath(source))||recorded.hash!=expected))
                throw new IOException("컨테이너 이동 검증 경로 또는 확인값이 다릅니다.");
            if((attrs.Value&FileAttributes.Directory)!=0)
            {
                if(recorded!=null)
                {
                    if(!recorded.directories.ContainsKey(""))throw new IOException("컨테이너 구조가 다릅니다.");
                    proof=recorded;
                }
                else proof=CaptureInstallShapeProof(source,expected);
            }
            else
            {
                // Capture physical identity before the mutation boundary.
                // The exclusive rename handle below checks the complete
                // expected SHA before any rename, so a separate preliminary
                // whole-file read would duplicate the same integrity check.
                if(expected.StartsWith("dir:",StringComparison.Ordinal))
                    throw new IOException("컨테이너 파일·폴더 구조가 다릅니다.");
                proof=new InstallShapeProof{root=Path.GetFullPath(source),hash=expected};
                using(var parents=new VerifiedRecycle.ParentPins(source))
                using(var stream=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    proof.files.Add("",new RelocationFile{identity=BulkCleanup.FileIdentity(stream),bytes=stream.Length,sha=expected});
                    string recordedStamp;
                    if(recorded!=null&&recorded.contentStamps.TryGetValue("",out recordedStamp))
                        proof.contentStamps[""]=recordedStamp;
                    parents.Verify();
                }
            }
            if(recorded!=null&&!Object.ReferenceEquals(recorded,proof))RequireSameShapeProof(recorded,proof);
            InstallShapeBoundary("before-move",source);
            if(proof.directories.ContainsKey(""))
            {
                proof=RefreshInstallShapeProof(source,proof);
                MoveRelocationDir(source,destination,proof.directories[""]);
                proof=RefreshInstallShapeProof(destination,proof);
            }
            else
            {
                using(var fromParents=new VerifiedRecycle.ParentPins(source))
                using(var toParents=new VerifiedRecycle.ParentPins(destination))
                using(var input=BulkCleanup.OpenZipForRename(source))
                {
                    string beforeStamp;
                    proof.contentStamps.TryGetValue("",out beforeStamp);
                    VerifiedRecycle.VerifyApprovedFile(input,proof.files[""].bytes,expected,proof.files[""].identity,beforeStamp);
                    fromParents.Verify();toParents.Verify();
                    if(Data.CheckedAttributes(destination).HasValue)throw new IOException("컨테이너 이동 대상이 변경되었습니다.");
                    BulkCleanup.RenameVerifiedHandle(input,destination);
                    // Windows filename tunneling can transfer a prior creation
                    // time to the same file on rename. Read the new identity
                    // from the still-exclusive handle, not from a reopened path.
                    string renamedIdentity=BulkCleanup.FileIdentity(input);
                    if(!SameInstallFileIndex(proof.files[""].identity,renamedIdentity)||
                        input.Length!=proof.files[""].bytes)
                        throw new IOException("컨테이너 이동 핸들의 식별 정보가 다릅니다.");
                    proof.files[""].identity=renamedIdentity;
                    string renamedStamp=VerifiedRecycle.SupportsContentStamp(destination)?VerifiedRecycle.ContentStamp(input):null;
                    if(renamedStamp!=null)proof.contentStamps[""]=renamedStamp;
                    fromParents.Verify();toParents.Verify();
                }
                proof=RefreshInstallShapeProof(destination,proof);
            }
            if(Data.CheckedAttributes(source).HasValue)throw new IOException("이동한 컨테이너의 이전 위치에 다른 자료가 있습니다.");
            return proof;
        }
        internal static void RetireExactInstallShape(string path,string expected)
        {
            if(expected==null||!Data.CheckedAttributes(path).HasValue)return;
            var proof=CaptureInstallShapeProof(path,expected);
            RetireRecordedInstallShape(path,proof);
        }
        internal static void RetireRecordedInstallShape(string path,InstallShapeProof proof)
        {
            if(proof==null)throw new IOException("정리할 설치 자료의 검증 기록이 없습니다.");
            if(!RelocationSame(Path.GetFullPath(path),proof.root))throw new IOException("설치 자료 검증 경로가 다릅니다.");
            if(!Data.CheckedAttributes(path).HasValue)return;
            InstallShapeBoundary("before-retire",path);
            RequireSameShapeProof(proof,CaptureInstallShapeProof(path,proof.hash));
            foreach(var pair in proof.files)
            {
                try
                {
                    if(!ShapeProofParentsMatch(proof,pair.Key))continue;
                    DeleteExactInstallFile(ShapeProofPath(proof,pair.Key),pair.Value.sha,pair.Value.identity);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            foreach(var pair in proof.directories.OrderByDescending(x=>x.Key.Length))
            {
                try
                {
                    if(!ShapeProofParentsMatch(proof,pair.Key))continue;
                    RemoveEmptyInstallFolder(ShapeProofPath(proof,pair.Key),pair.Value);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        internal static string TryCreateOwnedInstallDirectory(string path)
        {
            RelocationNoLinks(path);
            using(var parents=new VerifiedRecycle.ParentPins(path))
            {
                parents.Verify();
                if(Data.CheckedAttributes(path).HasValue)return null;
                if(!CreateAuthorStageDirectory(Data.IoPath(path),IntPtr.Zero))
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==183&&Data.CheckedAttributes(path).HasValue)return null;
                    throw new IOException("Deployment parent creation failed.",new Win32Exception(error));
                }
                using(var created=new VerifiedRecycle.ParentPins(Data.Under(path,".guard")))
                {
                    parents.Verify();created.Verify();return RelocationDirId(path);
                }
            }
        }
        internal static string InstallDirectoryIdentity(string path)
        {
            return RelocationDirId(path);
        }
        internal static void RequireInstallDirectoryIdentity(string path,string expected)
        {
            if(expected==null||RelocationDirId(path)!=expected)
                throw new IOException("복구 보관 폴더가 교체되었습니다: "+path);
        }
        internal static void MoveOwnedInstallDirectory(string source,string destination,string identity)
        {
            RelocationNoLinks(source);RelocationNoLinks(destination);
            RequireInstallDirectoryIdentity(source,identity);
            if(Data.CheckedAttributes(destination).HasValue)throw new IOException("Archive destination already exists.");
            MoveRelocationDir(source,destination,identity);
            RequireInstallDirectoryIdentity(destination,identity);
        }
        internal static string ArchiveInstallDirectory(string source,string destination,string journalSha)
        {
            RelocationNoLinks(source);RelocationNoLinks(destination);
            string identity=RelocationDirId(source);
            RequireInstallDirectoryIdentity(source,identity);
            string journal=Data.Under(source,"journal.json");
            if(Data.Hash(journal)!=journalSha)
                throw new IOException("복구 기록이 보관 전 변경되었습니다.");
            MoveRelocationDir(source,destination,identity);
            RequireInstallDirectoryIdentity(destination,identity);
            if(Data.Hash(Data.Under(destination,"journal.json"))!=journalSha)
                throw new IOException("복구 기록이 보관 중 변경되었습니다. 자료를 보존합니다.");
            return identity;
        }
    }
}
