using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace CampaignHangar
{
    // Windows Shell is a path-based recycle service, not a file-handle
    // deletion API. Keep the verified read handle until its pre-delete
    // callback, pin the entire parent chain, and require the returned
    // recycled object. Never retry via permanent deletion.
    internal static class VerifiedRecycle
    {
        const int E_ABORT=unchecked((int)0x80004004);
        const uint RecycleFlags=0x00080000u|0x40u|0x4000u|0x0400u|0x00100000u|0x4u|0x2000u|0x1000u;
        const uint RecycleTransfer=0x80u, FileSystemPath=0x80058000u;
        [StructLayout(LayoutKind.Sequential)]
        struct NativeInfo
        {
            public uint attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME creation,access,write;
            public uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileBasicInfo
        {
            internal long creation,access,write,change;
            internal uint attributes;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int infoClass,out FileBasicInfo info,uint size);
        // NTFS ChangeTime is maintained by the filesystem even when a
        // writer restores LastWriteTime. On other filesystems or an
        // unsupported query, fall back to a full digest.
        internal static bool SupportsContentStamp(string path)
        {
            try{return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Data.DisplayPath(path)))).DriveFormat=="NTFS";}
            catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}catch(ArgumentException){return false;}
        }
        internal static string ContentStamp(FileStream stream)
        {
            FileBasicInfo i;
            if(!GetFileInformationByHandleEx(stream.SafeFileHandle,0,out i,(uint)Marshal.SizeOf(typeof(FileBasicInfo)))||
                i.change<=0||i.write<=0||(i.attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)return null;
            // Two writes can share an NTFS clock tick. Require a file
            // change sequence as well, or let the caller recompute SHA.
            string sequence=Hangar.CcmLaunchHandleUsnStamp(stream.SafeFileHandle,"local",0);
            return sequence==null?null:sequence+":"+i.change.ToString("X16")+":"+i.write.ToString("X16");
        }
        internal static void VerifyApprovedFile(FileStream file,long bytes,string sha,string identity,string stamp)
        {
            if(file.Length!=bytes||BulkCleanup.FileIdentity(file)!=identity)
                throw new IOException("승인한 파일이 교체되었습니다.");
            if(stamp==null||ContentStamp(file)!=stamp)
                BulkCleanup.VerifyArtifact(file,bytes,sha,identity);
        }
        [StructLayout(LayoutKind.Sequential,Pack=8)]
        struct RecycleInfo {public uint size;public long bytes,items;}
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out NativeInfo info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHQueryRecycleBinW(string root,ref RecycleInfo info);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path,IntPtr bind,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out ShellItem item);
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr bind,ref Guid handler,ref Guid iid,out IntPtr value);
            [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)]out ShellItem parent);
            [PreserveSig] int GetDisplayName(uint kind,out IntPtr value);
            [PreserveSig] int GetAttributes(uint mask,out uint attrs);
            [PreserveSig] int Compare(ShellItem other,uint hint,out int order);
        }
        [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ProgressSink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int result);
            [PreserveSig] int PreRenameItem(uint flags,ShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name);
            [PreserveSig] int PostRenameItem(uint flags,ShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,ShellItem created);
            [PreserveSig] int PreMoveItem(uint flags,ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name);
            [PreserveSig] int PostMoveItem(uint flags,ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,ShellItem created);
            [PreserveSig] int PreCopyItem(uint flags,ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name);
            [PreserveSig] int PostCopyItem(uint flags,ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,ShellItem created);
            [PreserveSig] int PreDeleteItem(uint flags,ShellItem item);
            [PreserveSig] int PostDeleteItem(uint flags,ShellItem item,int result,ShellItem created);
            [PreserveSig] int PreNewItem(uint flags,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name);
            [PreserveSig] int PostNewItem(uint flags,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,uint attrs,int result,ShellItem created);
            [PreserveSig] int UpdateProgress(uint total,uint soFar);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }
        [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface FileOperation
        {
            [PreserveSig] int Advise(ProgressSink sink,out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)]string message);
            [PreserveSig] int SetProgressDialog(IntPtr dialog);
            [PreserveSig] int SetProperties(IntPtr properties);
            [PreserveSig] int SetOwnerWindow(IntPtr owner);
            [PreserveSig] int ApplyPropertiesToItem(ShellItem item);
            [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
            [PreserveSig] int RenameItem(ShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name,ProgressSink sink);
            [PreserveSig] int RenameItems(IntPtr items,[MarshalAs(UnmanagedType.LPWStr)]string name);
            [PreserveSig] int MoveItem(ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name,ProgressSink sink);
            [PreserveSig] int MoveItems(IntPtr items,ShellItem folder);
            [PreserveSig] int CopyItem(ShellItem item,ShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string name,ProgressSink sink);
            [PreserveSig] int CopyItems(IntPtr items,ShellItem folder);
            [PreserveSig] int DeleteItem(ShellItem item,ProgressSink sink);
            [PreserveSig] int DeleteItems(IntPtr items);
            [PreserveSig] int NewItem(ShellItem folder,uint attributes,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,ProgressSink sink);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
        }
        static void RequireOk(int hr,string step)
        {if(hr!=0)throw new IOException(step+" (HRESULT 0x"+hr.ToString("X8")+")");}
        static string Full(string p)
        {return Path.GetFullPath(Data.DisplayPath(p)).TrimEnd('\\');}
        static bool Same(string a,string b)
        {return !String.IsNullOrWhiteSpace(a)&&!String.IsNullOrWhiteSpace(b)&&String.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase);}
        static string ItemPath(ShellItem item)
        {
            if(item==null)throw new IOException("Windows Shell returned no file item.");
            IntPtr value=IntPtr.Zero;
            try
            {
                RequireOk(item.GetDisplayName(FileSystemPath,out value),"Shell item has no filesystem path");
                string path=Marshal.PtrToStringUni(value);
                if(!Path.IsPathRooted(path??""))throw new IOException("Shell item has no absolute filesystem path.");
                return path;
            }
            finally{if(value!=IntPtr.Zero)Marshal.FreeCoTaskMem(value);}
        }
        static string FinalPath(SafeFileHandle handle)
        {
            // Most Windows paths fit in a small buffer. Allocating and
            // marshalling 64 KiB for EVERY ancestor of EVERY file made
            // multi-thousand-member archives spend far more time checking
            // names than reading their contents. Keep long-path support.
            var name=new StringBuilder(512);
            uint n=GetFinalPathNameByHandleW(handle,name,(uint)name.Capacity,0);
            if(n>=name.Capacity&&n<32768)
            {
                name=new StringBuilder((int)n+1);
                n=GetFinalPathNameByHandleW(handle,name,(uint)name.Capacity,0);
            }
            if(n==0||n>=name.Capacity)throw new IOException("Cannot resolve pinned path.");
            return name.ToString();
        }
        internal static void RequireOpenedFilePath(FileStream file,string path)
        {
            if(!Same(FinalPath(file.SafeFileHandle),path))
                throw new IOException("열린 파일의 실제 위치가 승인 경로와 다릅니다.");
        }
        // Every ancestor is opened without FILE_SHARE_DELETE. If the
        // filesystem or an existing handle will not permit that, stop.
        internal sealed class ParentPins:IDisposable
        {
            readonly List<KeyValuePair<string,SafeFileHandle>> pins=new List<KeyValuePair<string,SafeFileHandle>>();
            internal ParentPins(string file)
            {
                try
                {
                    string root=Path.GetPathRoot(Path.GetFullPath(file));
                    if(String.IsNullOrWhiteSpace(root)||root.Length!=3||root[1]!=':'||new DriveInfo(root).DriveType!=DriveType.Fixed)
                        throw new IOException("휴지통 검증은 로컬 고정 볼륨에서만 지원합니다.");
                    var parents=new Stack<string>();
                    for(string dir=Path.GetDirectoryName(Path.GetFullPath(file));!Same(dir,root);dir=Path.GetDirectoryName(dir))
                    {
                        if(String.IsNullOrWhiteSpace(dir))throw new IOException("Invalid parent path.");
                        parents.Push(dir);
                    }
                    parents.Push(root);
                    foreach(string dir in parents)PinDirectory(dir);
                }
                catch{Dispose();throw;}
            }
            ParentPins(){}
            // Scope is nested inside the live parent during a single tree walk.
            internal ParentPins PinChild(string child)
            {
                VerifyDirectParent();
                string full=Path.GetFullPath(child);
                if(!Same(Path.GetDirectoryName(full),pins[pins.Count-1].Key))
                    throw new IOException("검증된 상위 경로와 일치하지 않습니다.");
                var result=new ParentPins();
                try{result.PinDirectory(full);return result;}
                catch{result.Dispose();throw;}
            }
            void PinDirectory(string dir)
            {
                        // The preceding ancestors are already pinned and
                        // individually verified from the root down. Rewalking
                        // the whole chain at each depth is redundant.
                        Data.CheckedAttributes(dir);
                        // READ_ATTRIBUTES alone does not participate in the
                        // share access check. LIST_DIRECTORY prevents a
                        // concurrent directory rename with no SHARE_DELETE.
                        var h=CreateFileW(Data.IoPath(dir),0x81u,3,IntPtr.Zero,3,0x02200000u,IntPtr.Zero);
                        if(h.IsInvalid){int error=Marshal.GetLastWin32Error();h.Dispose();throw new IOException("상위 폴더 고정 실패: "+error);}
                        pins.Add(new KeyValuePair<string,SafeFileHandle>(dir,h));
                        VerifyDirectory(dir,h);
            }
            static NativeInfo VerifyDirectory(string path,SafeFileHandle h)
            {
                NativeInfo info;
                if(!GetFileInformationByHandle(h,out info)||(info.attributes&(uint)FileAttributes.Directory)==0||
                    (info.attributes&(uint)FileAttributes.ReparsePoint)!=0||!Same(FinalPath(h),path))
                    throw new IOException("상위 폴더가 이동되었거나 연결 경로입니다.");
                return info;
            }
            internal void Verify(){foreach(var p in pins)VerifyDirectory(p.Key,p.Value);}
            internal void VerifyDirectParent()
            {
                if(pins.Count==0)throw new IOException("상위 폴더 보호 핸들이 없습니다.");
                var last=pins[pins.Count-1];
                VerifyDirectory(last.Key,last.Value);
            }
            internal bool MatchRecordedDirectories(string root,IDictionary<string,string> known)
            {
                bool foundRoot=false;
                foreach(var pair in pins)
                {
                    // Every ancestor remains pinned without SHARE_DELETE.
                    // Inspect the same live handles and recorded identities,
                    // resolving the full physical path only at the deepest
                    // parent; that resolution covers the complete chain.
                    NativeInfo i;
                    if(!GetFileInformationByHandle(pair.Value,out i)||
                        (i.attributes&(uint)FileAttributes.Directory)==0||
                        (i.attributes&(uint)FileAttributes.ReparsePoint)!=0)
                        throw new IOException("상위 폴더가 변경되었습니다.");
                    bool isRoot=String.Equals(pair.Key,root,StringComparison.OrdinalIgnoreCase);
                    if(!isRoot&&!pair.Key.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))continue;
                    if(isRoot)foundRoot=true;
                    string id;
                    if(i.indexHigh==0&&i.indexLow==0||
                        !known.TryGetValue(pair.Key,out id)||
                        id!=i.volume.ToString("X8")+":"+i.indexHigh.ToString("X8")+":"+i.indexLow.ToString("X8")+":"+
                            ((uint)i.creation.dwHighDateTime).ToString("X8")+":"+((uint)i.creation.dwLowDateTime).ToString("X8"))
                        return false;
                }
                VerifyDirectParent();
                return foundRoot;
            }
            public void Dispose(){for(int i=pins.Count-1;i>=0;i--)pins[i].Value.Dispose();pins.Clear();}
        }
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        sealed class Sink:ProgressSink,IDisposable
        {
            readonly string source,staged,sha,identity;
            readonly long bytes;
            readonly ParentPins parents;
            readonly Action<string,string> handoff;
            FileStream pin;
            readonly Storage.InstallShapeProof folderProof;
            readonly string approvedFolderIdentity;
            readonly string approvedFileStamp;
            ParentPins folderPin;
            internal int PreCount,PostCount;
            internal string RecycledPath;
            internal Exception Failure;
            internal Sink(string source,string staged,long bytes,string sha,string identity,ParentPins parents,Action<string,string> handoff,Storage.InstallShapeProof folderProof=null,string approvedFolderIdentity=null,string approvedFileStamp=null)
            {
                this.source=source;this.staged=staged;this.bytes=bytes;this.sha=sha;this.identity=identity;this.parents=parents;this.handoff=handoff;
                this.folderProof=folderProof;
                this.approvedFolderIdentity=approvedFolderIdentity;
                this.approvedFileStamp=approvedFileStamp;
                CcmSaveArchive.NoLinks(staged);
                try
                {
                    if(folderProof!=null||approvedFolderIdentity!=null)
                    {
                        folderPin=new ParentPins(Data.Under(staged,".recycle-anchor"));
                        // The destructive callback below checks the complete
                        // tree, while this initial pin checks the directory
                        // identity. There is no mutation before PreDelete.
                        Storage.RequireInstallDirectoryIdentity(staged,approvedFolderIdentity??folderProof.directories[""]);
                    }
                    else
                    {
                        pin=new FileStream(Data.IoPath(staged),FileMode.Open,FileAccess.Read,FileShare.Read);
                        VerifyApprovedFile(pin,bytes,sha,identity,approvedFileStamp);
                        if(!Same(FinalPath(pin.SafeFileHandle),staged))throw new IOException("Verified handle is not at staged path.");
                    }
                }
                catch{Dispose();throw;}
            }
            int Refuse(Exception error){if(Failure==null)Failure=error;return E_ABORT;}
            int Unexpected(){return Refuse(new IOException("Unexpected Shell file operation."));}
            public int StartOperations(){return 0;}
            public int FinishOperations(int result){return 0;}
            public int PreDeleteItem(uint flags,ShellItem item)
            {
                try
                {
                    if(++PreCount!=1||(pin==null&&folderPin==null)||(flags&RecycleTransfer)==0||!Same(ItemPath(item),staged))
                        throw new IOException("휴지통이 아닌 삭제 요청 또는 다른 파일을 거부했습니다.");
                    if(approvedFolderIdentity==null&&handoff!=null)handoff(source,staged);
                    parents.Verify();
                    if(Data.CheckedAttributes(source).HasValue)
                        throw new IOException("휴지통 인계 직전 원래 경로가 변경됐습니다.");
                    CcmSaveArchive.NoLinks(staged);
                    if(folderProof!=null||approvedFolderIdentity!=null)
                    {
                        folderPin.Verify();
                        if(approvedFolderIdentity!=null)
                        {
                            TransitionIoProgress.Mark("삭제 경로 및 연결 폴더 확인");
                            // The user explicitly approved the complete
                            // registered installation folder, even if its
                            // contents are corrupt. Do not read payloads.
                            RequirePlainRemovalTree(staged);
                            if(handoff!=null)handoff(source,staged);
                            Storage.RequireInstallDirectoryIdentity(staged,approvedFolderIdentity);
                        }
                        else
                        {
                            TransitionIoProgress.Mark("휴지통 이동 직전 보관 파일 검증");
                            Storage.RequireSameShapeProof(folderProof,Storage.CaptureInstallShapeProof(staged,folderProof.hash));
                        }
                        folderPin.Verify();
                        TransitionIoProgress.SetStageWithoutCallback("Windows 휴지통 이동 중");
                        folderPin.Dispose();folderPin=null;
                        return 0;
                    }
                    if(!Same(FinalPath(pin.SafeFileHandle),staged)||BulkCleanup.FileIdentity(pin)!=identity||pin.Length!=bytes)
                        throw new IOException("휴지통 인계 직전 파일이 변경됐습니다.");
                    TransitionIoProgress.SetStageWithoutCallback("Windows 휴지통 이동 중");
                    // No application I/O or callbacks after releasing the
                    // deny-write/delete pin and returning to the Shell.
                    pin.Dispose();pin=null;
                    return 0;
                }
                catch(Exception error){return Refuse(error);}
            }
            public int PostDeleteItem(uint flags,ShellItem item,int result,ShellItem created)
            {
                try
                {
                    // RecycleItem may report COPYENGINE_S_DONT_PROCESS_CHILDREN
                    // (0x00270008) even for a file. Accept only the known
                    // successful results, and still prove the returned object.
                    if(++PostCount!=1||PreCount!=1||Failure!=null||(result!=0&&result!=0x00270008)||created==null)
                        throw new IOException("Windows가 정상 휴지통 항목을 반환하지 않았습니다. (0x"+result.ToString("X8")+")");
                    string path=ItemPath(created);
                    if(Same(path,staged)||Same(path,source)||!Same(Path.GetPathRoot(path),Path.GetPathRoot(staged)))
                        throw new IOException("휴지통 대상 위치가 일치하지 않습니다.");
                    // A same-volume recycle must return the exact object,
                    // not merely a matching filename or a missing source.
                    CcmSaveArchive.NoLinks(path);
                    TransitionIoProgress.Mark("휴지통 이동 결과 검증");
                    if(approvedFolderIdentity!=null)
                        Storage.RequireInstallDirectoryIdentity(path,approvedFolderIdentity);
                    else if(folderProof!=null)
                        Storage.RequireSameShapeProof(folderProof,Storage.CaptureInstallShapeProof(path,folderProof.hash));
                    else using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        if(approvedFileStamp!=null)
                        {
                            if(f.Length!=bytes||BulkCleanup.FileIdentity(f)!=identity)
                                throw new IOException("휴지통의 파일 식별 정보가 다릅니다.");
                        }
                        else BulkCleanup.VerifyArtifact(f,bytes,sha,identity);
                    }
                    RecycledPath=path;
                    return 0;
                }
                catch(Exception error){return Refuse(error);}
            }
            public int PreRenameItem(uint f,ShellItem i,string n){return Unexpected();}
            public int PostRenameItem(uint f,ShellItem i,string n,int r,ShellItem c){return Unexpected();}
            public int PreMoveItem(uint f,ShellItem i,ShellItem d,string n){return Unexpected();}
            public int PostMoveItem(uint f,ShellItem i,ShellItem d,string n,int r,ShellItem c){return Unexpected();}
            public int PreCopyItem(uint f,ShellItem i,ShellItem d,string n){return Unexpected();}
            public int PostCopyItem(uint f,ShellItem i,ShellItem d,string n,int r,ShellItem c){return Unexpected();}
            public int PreNewItem(uint f,ShellItem d,string n){return Unexpected();}
            public int PostNewItem(uint f,ShellItem d,string n,string t,uint a,int r,ShellItem c){return Unexpected();}
            public int UpdateProgress(uint total,uint soFar)
            {if(total>0&&soFar<=total)TransitionIoProgress.Step(soFar,total);return 0;}
            public int ResetTimer(){return 0;}
            public int PauseTimer(){return 0;}
            public int ResumeTimer(){return 0;}
            public void Dispose(){if(pin!=null){pin.Dispose();pin=null;}if(folderPin!=null){folderPin.Dispose();folderPin=null;}}
        }
        internal static void RequireAvailable(string path)
        {
            string root=Path.GetPathRoot(Path.GetFullPath(path));
            if(root==null||root.Length!=3||new DriveInfo(root).DriveType!=DriveType.Fixed)
                throw new IOException("로컬 고정 볼륨의 휴지통만 지원합니다.");
            var info=new RecycleInfo{size=(uint)Marshal.SizeOf(typeof(RecycleInfo))};
            RequireOk(SHQueryRecycleBinW(root,ref info),"휴지통을 확인할 수 없습니다");
        }
        // Directory entries carry their attributes: one metadata walk,
        // no per-member stream opens, no content hashes, no recursive
        // traversal through a junction, and no permanent-delete fallback.
        static void RequirePlainRemovalTree(string root)
        {
            var pending=new Stack<string>();pending.Push(root);
            long count=0;
            while(pending.Count>0)
            {
                string dir=pending.Pop();
                var a=Data.CheckedAttributes(dir);
                if(!a.HasValue||(a.Value&FileAttributes.Directory)==0)
                    throw new IOException("삭제 대상 폴더가 변경되었습니다.");
                foreach(var child in new DirectoryInfo(Data.IoPath(dir)).EnumerateFileSystemInfos())
                {
                    var attrs=child.Attributes;
                    if((attrs&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("연결 경로가 포함된 설치 폴더는 삭제하지 않았습니다: "+Data.DisplayPath(child.FullName));
                    if((attrs&FileAttributes.Directory)!=0)pending.Push(Data.DisplayPath(child.FullName));
                    TransitionIoProgress.TreeStep(++count,child.Name);
                }
            }
        }
        internal static string Send(string source,string staged,long bytes,string sha,string identity,ParentPins parents,Action<string,string> handoff)
        {return SendCore(source,staged,bytes,sha,identity,parents,handoff,null);}
        internal static string SendApprovedFile(string source,string staged,long bytes,string sha,string identity,ParentPins parents,Action<string,string> handoff,string stamp)
        {return SendCore(source,staged,bytes,sha,identity,parents,handoff,null,null,stamp);}
        internal static string SendDirectory(string source,string staged,Storage.InstallShapeProof proof,ParentPins parents
            )
        {
            if(proof==null||!Same(proof.root,staged)||!proof.directories.ContainsKey(""))
                throw new IOException("휴지통으로 보낼 폴더의 승인 기록이 없습니다.");
            return SendCore(source,staged,0,proof.hash,proof.directories[""],parents,
                null,
                proof);
        }
        internal static string SendApprovedDirectory(string source,string staged,string identity,ParentPins parents,Action<string,string> handoff)
        {
            if(String.IsNullOrWhiteSpace(identity))throw new IOException("삭제 폴더 식별 정보가 없습니다.");
            return SendCore(source,staged,0,null,null,parents,handoff,null,identity);
        }
        static string SendCore(string source,string staged,long bytes,string sha,string identity,ParentPins parents,Action<string,string> handoff,Storage.InstallShapeProof folderProof,string approvedFolderIdentity=null,string approvedFileStamp=null)
        {
            string recycled=null;Exception failure=null;
            Action run=delegate{
                try{recycled=SendSta(source,staged,bytes,sha,identity,parents,handoff,folderProof,approvedFolderIdentity,approvedFileStamp);}
                catch(Exception error){failure=error;}
            };
            if(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA)run();
            else
            {
                var report=TransitionIoProgress.CurrentReporter;
                var thread=new Thread(()=>{
                    using(TransitionIoProgress.Enter(report))
                    {TransitionIoProgress.Mark("Windows 휴지통 작업 준비 중");run();}
                });thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
            }
            if(failure!=null)throw new IOException("안전한 휴지통 인계 실패: "+staged,failure);
            return recycled;
        }
        static string SendSta(string source,string staged,long bytes,string sha,string identity,ParentPins parents,Action<string,string> handoff,Storage.InstallShapeProof folderProof,string approvedFolderIdentity,string approvedFileStamp)
        {
            RequireAvailable(staged);parents.Verify();
            if(Data.CheckedAttributes(source).HasValue)throw new IOException("Original path was recreated.");
            ShellItem item=null;FileOperation operation=null;
            using(var sink=new Sink(source,staged,bytes,sha,identity,parents,handoff,folderProof,approvedFolderIdentity,approvedFileStamp))
            try
            {
                var iid=typeof(ShellItem).GUID;
                RequireOk(SHCreateItemFromParsingName(staged,IntPtr.Zero,ref iid,out item),"Create Shell item");
                operation=(FileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true));
                RequireOk(operation.SetOperationFlags(RecycleFlags),"Set recycle-only flags");
                RequireOk(operation.DeleteItem(item,sink),"Queue verified recycle");
                int hr=operation.PerformOperations();
                if(sink.Failure!=null)throw new IOException("Shell recycle callback refused or could not verify the operation.",sink.Failure);
                RequireOk(hr,"Perform verified recycle");
                bool aborted;RequireOk(operation.GetAnyOperationsAborted(out aborted),"Read Shell completion");
                if(aborted||sink.PreCount!=1||sink.PostCount!=1||String.IsNullOrWhiteSpace(sink.RecycledPath))
                    throw new IOException("휴지통 결과 확인 실패 또는 취소.");
                return sink.RecycledPath;
            }
            finally
            {
                if(operation!=null)Marshal.FinalReleaseComObject(operation);
                if(item!=null)Marshal.FinalReleaseComObject(item);
                GC.KeepAlive(sink);
            }
        }
    }
}
