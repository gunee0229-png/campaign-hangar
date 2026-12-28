using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace CampaignHangar
{
    public static partial class Storage
    {
        public sealed class RelocationFile
        {
            public string relative {get;set;}
            public string identity {get;set;}
            public string sha {get;set;}
            public long bytes {get;set;}
            public long writeTicks {get;set;}
        }
        static string CrossStage(RelocationPlan p){return p.destination+".relocation-"+p.token+".stage";}
        static string CrossParts(RelocationPlan p){return p.destination+".relocation-"+p.token+".parts";}
        static void CrossTree(string root,string relative,List<string> keep,List<string> files,List<string> dirs)
        {
            string folder=relative==""?root:Data.Under(root,relative);
            RelocationNoLinks(folder);
            foreach(string entry in Directory.GetFileSystemEntries(Data.IoPath(folder)).Select(Data.DisplayPath))
            {
                string rel=relative==""?Path.GetFileName(entry):Path.Combine(relative,Path.GetFileName(entry));
                if(Kept(rel,keep))continue;
                var attrs=Data.CheckedAttributes(entry);
                if(!attrs.HasValue)throw new IOException("Storage tree changed during relocation scan.");
                if((attrs.Value&FileAttributes.Directory)!=0){dirs.Add(rel);CrossTree(root,rel,keep,files,dirs);}
                else files.Add(rel);
            }
        }
        static void CrossList(string root,List<string> keep,out List<string> files,out List<string> dirs)
        {
            files=new List<string>();dirs=new List<string>();
            CrossTree(root,"",keep,files,dirs);
            files.Sort(StringComparer.OrdinalIgnoreCase);dirs.Sort(StringComparer.OrdinalIgnoreCase);
        }
        static RelocationFile CaptureCrossFile(string source,string relative)
        {
            string path=Data.Under(source,relative);RelocationNoLinks(path);
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                string identity=BulkCleanup.FileIdentity(input);
                long ticks=File.GetLastWriteTimeUtc(Data.IoPath(path)).Ticks;
                return new RelocationFile{relative=relative,identity=identity,sha=Data.HashOpen(input,System.Threading.CancellationToken.None),bytes=input.Length,writeTicks=ticks};
            }
        }
        static void CheckCrossRelative(string root,string rel)
        {
            if(String.IsNullOrWhiteSpace(rel)||Data.Under(root,rel)!=Path.Combine(root,rel))
                throw new InvalidDataException("Invalid relocation snapshot relative path.");
        }
        static void ValidateCrossSnapshot(RelocationPlan p)
        {
            if(p.files==null||p.directories==null||String.IsNullOrEmpty(p.stageId)||String.IsNullOrEmpty(p.partsId)||
                p.holdId!=null||p.files.Count>250000||p.directories.Count>250000)
                throw new InvalidDataException("Invalid cross-volume relocation snapshot.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keep=p.keep.Select(k=>k.relative).ToList();
            foreach(var file in p.files)
            {
                if(file==null||String.IsNullOrWhiteSpace(file.identity)||file.bytes<0||
                    !System.Text.RegularExpressions.Regex.IsMatch(file.sha??"",@"\A[a-f0-9]{64}\z"))
                    throw new InvalidDataException("Invalid cross-volume file snapshot.");
                CheckCrossRelative(p.source,file.relative);
                if(!names.Add(file.relative)||Kept(file.relative,keep))throw new InvalidDataException("Overlapping relocation files.");
            }
            foreach(var dir in p.directories)
            {
                if(dir==null||String.IsNullOrEmpty(dir.identity))throw new InvalidDataException("Invalid relocation directory snapshot.");
                CheckCrossRelative(p.source,dir.relative);
                if(!names.Add(dir.relative)||Kept(dir.relative,keep))throw new InvalidDataException("Overlapping relocation directories.");
            }
        }
        static string ExpectedCrossSha(RelocationPlan p,RelocationFile f,bool remapped)
        {
            var r=p.registries.FirstOrDefault(x=>RelocationSame(x.name,f.relative));
            return remapped&&r!=null?r.after:f.sha;
        }
        static void VerifyCrossSource(RelocationPlan p)
        {
            if(RelocationDirId(p.source)!=p.sourceId)throw new IOException("Original storage directory changed.");
            List<string> files,dirs;
            CrossList(p.source,p.keep.Select(k=>k.relative).ToList(),out files,out dirs);
            if(!new HashSet<string>(files,StringComparer.OrdinalIgnoreCase).SetEquals(p.files.Select(f=>f.relative))||
                !new HashSet<string>(dirs,StringComparer.OrdinalIgnoreCase).SetEquals(p.directories.Select(d=>d.relative)))
                throw new IOException("Storage files or directories changed during copy. Preserve both trees.");
            foreach(var d in p.directories)
                if(RelocationDirId(Data.Under(p.source,d.relative))!=d.identity)throw new IOException("Original directory changed: "+d.relative);
            foreach(var k in p.keep)
                if(RelocationDirId(Data.Under(p.source,k.relative))!=k.identity)throw new IOException("Retained download folder changed.");
            foreach(var f in p.files)
            {
                string path=Data.Under(p.source,f.relative);
                using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    if(BulkCleanup.FileIdentity(input)!=f.identity||input.Length!=f.bytes||
                        File.GetLastWriteTimeUtc(Data.IoPath(path)).Ticks!=f.writeTicks)
                        throw new IOException("Original file changed during copy: "+f.relative);
            }
        }
        static void VerifyCrossTarget(RelocationPlan p,string root,bool targetDownloads,bool hashes,bool allowRemap)
        {
            if(RelocationDirId(root)!=p.stageId)throw new IOException("Copied storage directory identity changed.");
            List<string> files,dirs;
            var targetKeeps=targetDownloads?TargetKeeps(p).Select(k=>k.relative).ToList():new List<string>();
            CrossList(root,targetKeeps,out files,out dirs);
            // Registry replacement keeps its previous exact bytes as an
            // independent file; exclude only the two known operation receipts.
            var retained=p.registries.Select(r=>".relocation-"+p.token+"."+r.name+".previous").ToList();
            if(allowRemap)files=files.Where(f=>!retained.Contains(f,StringComparer.OrdinalIgnoreCase)).ToList();
            var expectedDirs=new HashSet<string>(p.directories.Select(d=>d.relative),StringComparer.OrdinalIgnoreCase);
            foreach(string relative in targetKeeps)
                for(string parent=Path.GetDirectoryName(relative);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                    expectedDirs.Add(parent);
            if(!new HashSet<string>(files,StringComparer.OrdinalIgnoreCase).SetEquals(p.files.Select(f=>f.relative))||
                !new HashSet<string>(dirs,StringComparer.OrdinalIgnoreCase).SetEquals(expectedDirs))
                throw new IOException("Copied storage tree is incomplete or changed.");
            foreach(var f in p.files)
            {
                string path=Data.Under(root,f.relative);
                using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    BulkCleanup.FileIdentity(input);
                    var r=p.registries.FirstOrDefault(x=>RelocationSame(x.name,f.relative));
                    if(hashes)
                    {
                        string sha=Data.HashOpen(input,System.Threading.CancellationToken.None);
                        if(sha!=f.sha&&!(allowRemap&&r!=null&&sha==r.after))
                            throw new IOException("Copied storage SHA changed: "+f.relative);
                    }
                    else if(input.Length!=f.bytes)
                        throw new IOException("Copied storage length changed: "+f.relative);
                }
            }
        }
        static void CopyCrossFile(RelocationPlan p,RelocationFile f)
        {
            string inputPath=Data.Under(p.source,f.relative),target=Data.Under(CrossStage(p),f.relative);
            string parts=CrossParts(p),temp=Data.Under(parts,Guid.NewGuid().ToString("N")+".partial");
            RelocationNoLinks(inputPath);RelocationNoLinks(target);
            if(RelocationDirId(parts)!=p.partsId||RelocationDirId(CrossStage(p))!=p.stageId)
                throw new IOException("Private relocation copy directory changed.");
            if(Data.CheckedAttributes(target).HasValue)
            {
                using(var existing=new FileStream(Data.IoPath(target),FileMode.Open,FileAccess.Read,FileShare.Read))
                    if(BulkCleanup.FileIdentity(existing)==null||existing.Length!=f.bytes||Data.HashOpen(existing,System.Threading.CancellationToken.None)!=f.sha)
                        throw new IOException("Existing staged copy is not the recorded file: "+f.relative);
                return;
            }
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(target)));
            using(var inputParents=new VerifiedRecycle.ParentPins(inputPath))
            using(var targetParents=new VerifiedRecycle.ParentPins(target))
            using(var tempParents=new VerifiedRecycle.ParentPins(temp))
            using(var input=new FileStream(Data.IoPath(inputPath),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            using(var output=BulkCleanup.CreateDownloadStaging(temp))
            {
                if(BulkCleanup.FileIdentity(input)!=f.identity||input.Length!=f.bytes||
                    File.GetLastWriteTimeUtc(Data.IoPath(inputPath)).Ticks!=f.writeTicks)
                    throw new IOException("Original file changed before copying: "+f.relative);
                input.CopyTo(output,1024*1024);output.Flush(true);output.Position=0;
                if(output.Length!=f.bytes||Data.HashOpen(output,System.Threading.CancellationToken.None)!=f.sha)
                    throw new IOException("Copied file does not match its approved snapshot: "+f.relative);
                inputParents.Verify();targetParents.Verify();tempParents.Verify();
                if(Data.CheckedAttributes(target).HasValue)throw new IOException("Staged destination appeared during copy.");
                BulkCleanup.RenameVerifiedHandle(output,target);
            }
        }
        static bool RemoveCrossOriginal(RelocationPlan p,RelocationFile f)
        {
            string source=Data.Under(p.source,f.relative),target=Data.Under(p.destination,f.relative);
            var registry=p.registries.FirstOrDefault(r=>RelocationSame(r.name,f.relative));
            RelocationNoLinks(target);
            using(var targetParents=new VerifiedRecycle.ParentPins(target))
            using(var copy=new FileStream(Data.IoPath(target),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                BulkCleanup.FileIdentity(copy);
                string hash=Data.HashOpen(copy,System.Threading.CancellationToken.None);
                if(hash!=f.sha&&!(registry!=null&&hash==registry.after))
                    throw new IOException("Copied file is damaged; remaining original files retained: "+f.relative);
                RelocationNoLinks(source);
                if(!Data.CheckedAttributes(source).HasValue)return true;
                // A rewritten ZIP registry is no longer the exact copy of
                // the original. Do not delete its remaining source on retry.
                if(hash!=f.sha)return false;
                try
                {
                    if(RelocationDirId(p.source)!=p.sourceId)return false;
                    using(var sourceParents=new VerifiedRecycle.ParentPins(source))
                    {
                        var handle=CreateFileW(Data.IoPath(source),0x80000000u|DeleteAccess,0,IntPtr.Zero,3,0x08200000u,IntPtr.Zero);
                        if(handle.IsInvalid){handle.Dispose();return false;}
                        using(handle)
                        using(var original=new FileStream(handle,FileAccess.Read,1024*1024,false))
                        {
                            if(BulkCleanup.FileIdentity(original)!=f.identity||original.Length!=f.bytes||
                                Data.HashOpen(original,System.Threading.CancellationToken.None)!=f.sha)return false;
                            byte remove=1;
                            sourceParents.Verify();targetParents.Verify();
                            if(!SetFileInformationByHandle(original.SafeFileHandle,4,ref remove,1))return false;
                        }
                    }
                    return true;
                }
                catch(IOException){return false;}
                catch(UnauthorizedAccessException){return false;}
            }
        }
        static void RemoveCrossEmptyDirectories(RelocationPlan p)
        {
            // Never recursively remove an unrecorded folder or a retained
            // download folder, including empty ones.
            var dirs=p.directories.OrderByDescending(d=>d.relative.Count(c=>c=='\\')).ToList();
            dirs.Add(new RelocationKeep{relative="",identity=p.sourceId});
            foreach(var d in dirs)
            {
                string path=d.relative==""?p.source:Data.Under(p.source,d.relative);
                if(RelocationDirId(path)!=d.identity||Directory.EnumerateFileSystemEntries(Data.IoPath(path)).Any())continue;
                try
                {
                    using(var parents=new VerifiedRecycle.ParentPins(path))
                    using(var h=OpenRelocationDir(path,true))
                    {
                        if(RelocationId(h)!=d.identity||Directory.EnumerateFileSystemEntries(Data.IoPath(path)).Any())continue;
                        byte remove=1;parents.Verify();
                        // Windows refuses to remove a nonempty directory.
                        SetFileInformationByHandle(h,4,ref remove,1);
                    }
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        static bool TryRetireUnpublishedCross(RelocationPlan p,string journalSha)
        {
            string backup=RelocationBackup(p);
            if(RelocationFileSha(p.preference)!=p.before||RelocationDirId(p.source)!=p.sourceId||
                RelocationDirId(p.destination)!=p.targetId||RelocationDirId(CrossStage(p))!=p.stageId||
                backup!=null&&RelocationDirId(backup)!=null)return false;
            // All original trees remain in place; keep the private partial
            // copy and the durable record as evidence, but allow a new attempt.
            FinishRelocationRecord(p,journalSha,"not-started");
            return true;
        }
        static StorageMoveResult ContinueCrossRelocation(RelocationPlan p,string journalSha,Action<WorkProgress> progress,bool recovering)
        {
            ValidateRelocationPlan(p);
            string source=p.source,dest=p.destination,stage=CrossStage(p),backup=RelocationBackup(p);
            string destId=RelocationDirId(dest);
            if(destId!=p.stageId)
            {
                if(RelocationFileSha(p.preference)!=p.before||RelocationDirId(stage)!=p.stageId||
                    RelocationDirId(CrossParts(p))!=p.partsId)
                    throw new IOException("Cross-volume publication state changed.");
                VerifyCrossSource(p);
                foreach(var d in p.directories.OrderBy(x=>x.relative.Length))
                    Directory.CreateDirectory(Data.IoPath(Data.Under(stage,d.relative)));
                int done=0;
                foreach(var f in p.files)
                {
                    if(progress!=null)progress(new WorkProgress("복사 중 · "+Path.GetFileName(f.relative),done,p.files.Count));
                    CopyCrossFile(p,f);
                    if(progress!=null)progress(new WorkProgress("검증 중 · "+Path.GetFileName(f.relative),++done,p.files.Count));else done++;
                    RelocationBoundary("cross-copy-file");
                }
                VerifyCrossSource(p);VerifyCrossTarget(p,stage,false,false,false);
                RelocationBoundary("cross-copy-complete");
                if(backup!=null)MoveRelocationDir(dest,backup,p.targetId);
                else if(RelocationDirId(dest)!=null)throw new IOException("Unexpected target storage.");
                RelocationBoundary("cross-backup");
                MoveRelocationDir(stage,dest,p.stageId);
                RelocationBoundary("cross-target");
            }
            else if(RelocationDirId(stage)!=null)throw new IOException("Duplicate cross-volume stage.");
            if(RelocationDirId(dest)!=p.stageId||backup!=null&&RelocationDirId(backup)!=p.targetId)
                throw new IOException("Cross-volume destination or backup identity changed.");
            RestoreTargetKeeps(p);
            RelocationBoundary("cross-downloads");
            string current=RelocationFileSha(p.preference);
            if(current!=p.after)
            {
                VerifyCrossSource(p);
                // A resumed publication may have been externally edited since
                // its prior copy process; verify every copied SHA before select.
                VerifyCrossTarget(p,dest,true,recovering,false);
                CheckRelocationRegistries(p,dest);
                if(progress!=null)progress(new WorkProgress("경로 설정 저장 중"));
                RelocationBoundary("cross-before-preference");
                StartupRecords.Replace(p.preference,p.before,p.next,p.preference+".relocation-"+p.token+".previous.json");
            }
            if(RelocationFileSha(p.preference)!=p.after)throw new IOException("Cross-volume preference publication mismatch.");
            RelocationBoundary("cross-preference");
            // After a restart, revalidate the full published snapshot before
            // any more originals can be removed. In the uninterrupted path
            // each copy has just been verified; pin/hash it at removal.
            if(recovering)VerifyCrossTarget(p,dest,true,true,true);
            CheckRelocationRegistries(p,dest);
            var retained=new List<string>();
            if(p.mode=="cross")
            {
                string sourceId=RelocationDirId(source);
                if(sourceId!=null&&sourceId!=p.sourceId)throw new IOException("Original storage was replaced; no cleanup authorized.");
                if(progress!=null)progress(new WorkProgress("이전 보관소 정리 중"));
                foreach(var f in p.files)
                {
                    if(RemoveCrossOriginal(p,f))RelocationBoundary("cross-cleanup-file");
                    else retained.Add(f.relative);
                }
                RemoveCrossEmptyDirectories(p);
                if(RelocationDirId(source)==p.sourceId)
                {
                    List<string> remaining,dirs;
                    CrossList(source,p.keep.Select(k=>k.relative).ToList(),out remaining,out dirs);
                    foreach(string extra in remaining)if(!retained.Contains(extra,StringComparer.OrdinalIgnoreCase))retained.Add(extra);
                }
            }
            RelocationBoundary("cross-before-remap");
            PublishCrossRegistries(p);
            RelocationBoundary("cross-remap");
            if(RelocationFileSha(p.preference)!=p.after||RelocationDirId(dest)!=p.stageId)
                throw new IOException("Cross-volume completion cannot be verified.");
            foreach(var r in p.registries)if(RelocationFileSha(Data.Under(dest,r.name))!=r.after)
                throw new IOException("Cross-volume ZIP registry mismatch.");
            RelocationBoundary("cross-before-complete");
            FinishRelocationRecord(p,journalSha,retained.Count==0?"complete":"retained");
            return new StorageMoveResult{backup=backup,warning=retained.Count==0?null:
                "새 보관소를 검증하여 연결했습니다. 이전 위치에서 변경되었거나 사용 중인 파일 "+retained.Count+"개는 삭제하지 않았습니다: "+source};
        }
        static void PublishCrossRegistries(RelocationPlan p)
        {
            foreach(var r in p.registries)
            {
                string path=Data.Under(p.destination,r.name),sha=RelocationFileSha(path);
                if(sha==r.after)continue;
                if(sha!=r.before||r.contents==null)throw new IOException("ZIP registry changed before publication.");
                string temp=Data.Under(CrossParts(p),Guid.NewGuid().ToString("N")+".partial");
                if(RelocationDirId(CrossParts(p))!=p.partsId)throw new IOException("Registry staging directory changed.");
                byte[] bytes=Encoding.UTF8.GetBytes(r.contents);
                using(var output=BulkCleanup.CreateDownloadStaging(temp)){output.Write(bytes,0,bytes.Length);output.Flush(true);}
                StartupRecords.PublishPrepared(path,r.before,temp,r.after,Data.Under(p.destination,".relocation-"+p.token+"."+r.name+".previous"));
            }
        }
        static StorageMoveResult StartStagedRelocation(string source,string dest,string preference,
            StoragePreference old,string gameRoot,string downloads,List<string> keep,Action<WorkProgress> progress,string previousDownloads,string mode)
        {
            preference=Path.GetFullPath(preference);
            var next=new StoragePreference{path=dest,gameRoot=gameRoot??old.gameRoot,downloadsPath=downloads};
            ValidateRelocationPaths(source,dest,preference,next.gameRoot);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(dest)));
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(preference)));
            List<string> files,dirs;
            CrossList(source,keep,out files,out dirs);
            var p=new RelocationPlan{schema=1,mode=mode,token=Guid.NewGuid().ToString("N"),preference=preference,
                source=source,destination=dest,before=RelocationFileSha(preference),next=next,
                after=RelocationTextHash(Data.Json.Serialize(next)),sourceId=RelocationDirId(source),
                targetId=RelocationDirId(dest),sourceParentId=RelocationDirId(Path.GetDirectoryName(source)),
                targetParentId=RelocationDirId(Path.GetDirectoryName(dest)),
                keep=keep.Select(k=>new RelocationKeep{relative=k,identity=RelocationDirId(Data.Under(source,k))}).ToList(),
                directories=dirs.Select(d=>new RelocationKeep{relative=d,identity=RelocationDirId(Data.Under(source,d))}).ToList(),
                files=new List<RelocationFile>(),registries=CaptureRelocationRegistries(source,dest,keep)};
            int count=0;
            foreach(string f in files)
            {
                if(progress!=null)progress(new WorkProgress("원본 확인 중 · "+Path.GetFileName(f),count++,files.Count));
                p.files.Add(CaptureCrossFile(source,f));
            }
            if(p.targetId!=null)
            {
                p.backupName=Path.GetFileName(BackupPath(dest));
            }
            p.targetKeep=CaptureTargetKeeps(source,dest,keep,previousDownloads,downloads);
            foreach(string folder in new[]{CrossStage(p),CrossParts(p)})
            {
                if(Data.CheckedAttributes(folder).HasValue)throw new IOException("Private relocation directory already exists.");
                Directory.CreateDirectory(Data.IoPath(folder));
            }
            p.stageId=RelocationDirId(CrossStage(p));p.partsId=RelocationDirId(CrossParts(p));
            ValidateRelocationPlan(p);VerifyCrossSource(p);
            string journal=RelocationPendingPath(preference);
            Library.WriteRecoveryJsonNew(journal,ProtectRelocation(p));string sha=RelocationFileSha(journal);
            RelocationBoundary("cross-journal");
            try{return ContinueCrossRelocation(p,sha,progress,false);}
            catch{TryRetireUnpublishedCross(p,sha);throw;}
        }
    }
}

