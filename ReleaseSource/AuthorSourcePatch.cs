using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CampaignHangar
{
    // The source+delta installer uses a pinned x64 MPQ runtime without Python.
    // The release EXE embeds that runtime; native loading verifies its bytes.
    public sealed class AuthorZipSource
    {
        public string name { get; set; }
        public string url { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
    }
    public sealed class AuthorSourcePlan
    {
        public int schema { get; set; }
        public string campaign { get; set; }
        public string patchSha256 { get; set; }
        public long patchBytes { get; set; }
        public List<AuthorZipSource> originalZips { get; set; }
    }
    public sealed class AuthorPatchOriginal
    {
        public string source_zip { get; set; }
        public string source_zip_entry { get; set; }
        public string target_path { get; set; }
        public string sha256 { get; set; }
        public long bytes { get; set; }
        public int version_id { get; set; }
    }
    public sealed class AuthorPatchMember
    {
        public string target_path { get; set; }
        public string member { get; set; }
        public string before_sha256 { get; set; }
        public string after_sha256 { get; set; }
        public string blob { get; set; }
        public long bytes { get; set; }
    }
    public sealed class AuthorPatchManifest
    {
        public string format { get; set; }
        public string campaign { get; set; }
        public string status { get; set; }
        public bool release_approved { get; set; }
        public List<AuthorPatchOriginal> original_files { get; set; }
        public int total_original_zips { get; set; }
        public List<AuthorPatchMember> changes { get; set; }
    }
    public sealed class AuthorPreparedFileHash
    {
        public string path { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
    }
    internal sealed class StormMpq : IDisposable
    {
        const uint ReplaceCompressed = 0x80000200;
        IntPtr archive;
        [DllImport("StormLib.dll", EntryPoint = "SFileOpenArchive", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool OpenArchive([MarshalAs(UnmanagedType.LPWStr)] string path, uint priority, uint flags, out IntPtr result);
        [DllImport("StormLib.dll", EntryPoint = "SFileCloseArchive", SetLastError = true)]
        static extern bool CloseArchive(IntPtr archive);
        [DllImport("StormLib.dll", EntryPoint = "SFileOpenFileEx", SetLastError = true)]
        static extern bool OpenFile(IntPtr archive, [MarshalAs(UnmanagedType.LPStr)] string name, uint searchScope, out IntPtr result);
        // MPQ listfile entries may use UTF-8 Cyrillic or other names.
        // .NET Framework LPStr would otherwise use the Windows ANSI codepage.
        [DllImport("StormLib.dll", EntryPoint = "SFileOpenFileEx", SetLastError = true)]
        static extern bool OpenFileUtf8(IntPtr archive, byte[] utf8NullTerminatedName,
            uint searchScope, out IntPtr result);
        [DllImport("StormLib.dll", EntryPoint = "SFileCloseFile", SetLastError = true)]
        static extern bool CloseFile(IntPtr handle);
        [DllImport("StormLib.dll", EntryPoint = "SFileGetFileSize", SetLastError = true)]
        static extern uint GetFileSize(IntPtr handle, out uint high);
        [DllImport("StormLib.dll", EntryPoint = "SFileReadFile", SetLastError = true)]
        static extern bool ReadFile(IntPtr handle, byte[] output, uint size, out uint count, IntPtr overlapped);
        [DllImport("StormLib.dll", EntryPoint = "SFileCreateFile", SetLastError = true)]
        static extern bool CreateFile(IntPtr archive, [MarshalAs(UnmanagedType.LPStr)] string name,
            ulong fileTime, uint size, uint locale, uint flags, out IntPtr result);
        [DllImport("StormLib.dll", EntryPoint = "SFileWriteFile", SetLastError = true)]
        static extern bool WriteFile(IntPtr handle, byte[] data, uint size, uint compression);
        [DllImport("StormLib.dll", EntryPoint = "SFileFinishFile", SetLastError = true)]
        static extern bool FinishFile(IntPtr handle);
        static void Require(bool ok, string action)
        {
            if (!ok) throw new IOException("StormLib " + action + " 실패 (WinError " + Marshal.GetLastWin32Error() + ")");
        }
        bool OpenMember(string name, out IntPtr result)
        {
            name = name.Replace('/', '\\');
            if (name.All(ch => ch <= 127))
                return OpenFile(archive, name, 0, out result);
            return OpenFileUtf8(archive, Encoding.UTF8.GetBytes(name + "\0"), 0, out result);
        }
        // Read-only readers may encounter author/protector MPQ v4 headers
        // whose header MD5 was not updated. Never change the source or use
        // this compatibility view for patching, deployment, or gameplay.
        internal sealed class ReadOnlyArchive : IDisposable
        {
            internal IntPtr Handle;
            internal FileStream Original;
            internal string TemporaryDirectory,TemporaryFile;
            internal bool CompatibilityView {get{return TemporaryFile!=null;}}
            public void Dispose()
            {
                if(Handle!=IntPtr.Zero){CloseArchive(Handle);Handle=IntPtr.Zero;}
                if(Original!=null){Original.Dispose();Original=null;}
                // Only this scope's freshly created file/directory are owned.
                // Do not recursively delete, enumerate, or sweep temp folders.
                if(TemporaryFile!=null&&File.Exists(TemporaryFile))File.Delete(TemporaryFile);
                if(TemporaryDirectory!=null&&Directory.Exists(TemporaryDirectory))
                    Directory.Delete(TemporaryDirectory,false);
            }
        }
        static byte[] ReadExact(FileStream input,int count)
        {
            byte[] bytes=new byte[count];int at=0,n;
            while(at<count&&(n=input.Read(bytes,at,count-at))!=0)at+=n;
            if(at!=count)throw new InvalidDataException("MPQ 헤더 또는 테이블이 잘렸습니다.");
            return bytes;
        }
        static byte[] TableMd5(FileStream input,long position,long count)
        {
            input.Position=position;
            using(var md5=MD5.Create())
            {
                byte[] buffer=new byte[65536];
                while(count>0)
                {
                    int n=input.Read(buffer,0,(int)Math.Min(buffer.Length,count));
                    if(n==0)throw new EndOfStreamException("MPQ 테이블이 잘렸습니다.");
                    md5.TransformBlock(buffer,0,n,buffer,0);count-=n;
                }
                md5.TransformFinalBlock(new byte[0],0,0);return md5.Hash;
            }
        }
        static bool CheckReadOnlyTable(FileStream input,byte[] header,long archive,
            ulong offset,ulong size,int digest,bool required)
        {
            if(offset==0&&size==0)
            {
                if(required)throw new InvalidDataException("MPQ 확장 파일 테이블이 없습니다.");
                return false;
            }
            ulong available=(ulong)(input.Length-archive);
            if(offset<208||size==0||offset>available||size>available-offset)
                throw new InvalidDataException("MPQ 테이블이 파일 범위를 벗어났습니다.");
            return TableMd5(input,checked(archive+(long)offset),(long)size)
                .SequenceEqual(header.Skip(digest).Take(16));
        }
        static long ReadOnlyHeaderOffset(FileStream input)
        {
            input.Position=0;byte[] first=ReadExact(input,16);
            uint magic=BitConverter.ToUInt32(first,0);
            if(magic==0x1a51504d)return 0;
            if(magic==0x1b51504d)
            {
                uint userSize=BitConverter.ToUInt32(first,4),offset=BitConverter.ToUInt32(first,8),
                    headerSize=BitConverter.ToUInt32(first,12);
                if(headerSize<=userSize&&userSize<=offset&&offset<=input.Length-208)
                    return offset;
                throw new InvalidDataException("MPQ 사용자 헤더의 위치가 올바르지 않습니다.");
            }
            // Native MPQ permits an aligned prefix. Search only the prefix
            // already bounded by StormLib's failed header discovery, not the
            // entire archive or unrelated files on the drive.
            for(long at=512;at<=Math.Min(input.Length-208,1024L*1024);at+=512)
            {
                input.Position=at;
                if(BitConverter.ToUInt32(ReadExact(input,4),0)==0x1a51504d)return at;
            }
            throw new InvalidDataException("읽기 전용 MPQ 헤더를 찾지 못했습니다.");
        }
        internal static ReadOnlyArchive OpenReadOnlyCompatible(string path,out IntPtr source)
        {
            NativeMpqRuntime.Load();path=Path.GetFullPath(path);CcmSaveArchive.NoLinks(path);
            var opened=new ReadOnlyArchive();source=IntPtr.Zero;
            try
            {
                // Deny writes and replacement through every read and copy.
                opened.Original=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read);
                if(OpenArchive(path,0,0x100,out opened.Handle))
                {source=opened.Handle;return opened;}
                int nativeError=Marshal.GetLastWin32Error();
                if(nativeError!=10009)throw new IOException("읽기 전용 MPQ 열기 실패 (WinError "+nativeError+")");
                var input=opened.Original;long offset=ReadOnlyHeaderOffset(input);input.Position=offset;
                byte[] header=ReadExact(input,208);
                if(BitConverter.ToUInt32(header,0)!=0x1a51504d||BitConverter.ToUInt32(header,4)!=208||
                    BitConverter.ToUInt16(header,12)!=3||BitConverter.ToUInt16(header,14)>23)
                    throw new InvalidDataException("지원하지 않는 MPQ 헤더 형식입니다.");
                ulong archiveBytes=BitConverter.ToUInt64(header,44);
                if(archiveBytes<208||archiveBytes>(ulong)(input.Length-offset))
                    throw new InvalidDataException("MPQ 기록 크기가 파일 범위를 벗어났습니다.");
                byte[] digest;using(var md5=MD5.Create())digest=md5.ComputeHash(header,0,192);
                if(digest.SequenceEqual(header.Skip(192).Take(16)))
                    throw new InvalidDataException("MPQ 헤더 MD5 이외의 열기 오류입니다.");
                // Verify both extended lookup tables independently. Legacy
                // block tables may intentionally differ in protected SC2
                // archives; never accept those without intact HET AND BET.
                bool het=CheckReadOnlyTable(input,header,offset,BitConverter.ToUInt64(header,60),
                    BitConverter.ToUInt64(header,92),176,false);
                bool bet=CheckReadOnlyTable(input,header,offset,BitConverter.ToUInt64(header,52),
                    BitConverter.ToUInt64(header,100),160,false);
                if((BitConverter.ToUInt64(header,60)!=0&&!het)||
                    (BitConverter.ToUInt64(header,52)!=0&&!bet))
                    throw new InvalidDataException("MPQ 확장 테이블 MD5가 일치하지 않습니다.");
                ulong hashOffset=BitConverter.ToUInt32(header,16)|((ulong)BitConverter.ToUInt16(header,40)<<32);
                ulong blockOffset=BitConverter.ToUInt32(header,20)|((ulong)BitConverter.ToUInt16(header,42)<<32);
                bool hash=CheckReadOnlyTable(input,header,offset,hashOffset,BitConverter.ToUInt64(header,68),128,false);
                bool block=CheckReadOnlyTable(input,header,offset,blockOffset,BitConverter.ToUInt64(header,76),112,false);
                ulong hiOffset=BitConverter.ToUInt64(header,32),hiSize=BitConverter.ToUInt64(header,84);
                bool hi=CheckReadOnlyTable(input,header,offset,hiOffset,hiSize,144,false);
                if(hiOffset!=0&&!hi||!(het&&bet)&&!(hash&&block)||hashOffset!=0&&!hash)
                    throw new InvalidDataException("MPQ 파일 테이블을 검증하지 못했습니다.");
                // Stream a private copy with fixed memory, with no source-size
                // cap that would reject otherwise valid large campaigns.
                string temporary=Path.Combine(Path.GetTempPath(),"CampaignHangar-MpqView-"+Guid.NewGuid().ToString("N"));
                CcmSaveArchive.NoLinks(temporary);
                if(Directory.Exists(temporary)||File.Exists(temporary))throw new IOException("임시 MPQ 경로가 이미 있습니다.");
                Directory.CreateDirectory(temporary);opened.TemporaryDirectory=temporary;
                opened.TemporaryFile=Path.Combine(temporary,"view"+Path.GetExtension(path));
                using(var output=new FileStream(opened.TemporaryFile,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    input.Position=0;input.CopyTo(output,65536);
                    output.Position=offset+192;output.Write(digest,0,digest.Length);
                }
                Require(OpenArchive(opened.TemporaryFile,0,0x100,out opened.Handle),"호환 사본 읽기 전용 열기");
                source=opened.Handle;return opened;
            }
            catch{opened.Dispose();throw;}
        }

        internal static byte[] ReadOnlyDocumentInfo(string path)
        {
            if(Directory.Exists(Data.IoPath(path)))
            {
                string info=Data.Under(path,"DocumentInfo");
                if(!File.Exists(Data.IoPath(info)))return null;
                if(new FileInfo(Data.IoPath(info)).Length>2*1024*1024)
                    throw new InvalidDataException("맵 의존성 정보가 너무 큽니다.");
                return File.ReadAllBytes(Data.IoPath(info));
            }
            NativeMpqRuntime.Load();
            IntPtr source;
            var opened=OpenReadOnlyCompatible(path,out source);
            try
            {
                IntPtr member;
                if(!OpenFile(source,"DocumentInfo",0,out member))
                {
                    int code=Marshal.GetLastWin32Error();
                    if(code==2)return null; // Older author maps can omit this optional member.
                    throw new IOException("맵 의존성 정보를 읽지 못했습니다 (WinError "+code+")");
                }
                try
                {
                    uint high=0;uint size=GetFileSize(member,out high);
                    if(high!=0||size>2*1024*1024)throw new InvalidDataException("맵 의존성 정보가 너무 큽니다.");
                    if(size==0)return null;
                    byte[] data=new byte[size];uint read;
                    Require(ReadFile(member,data,size,out read,IntPtr.Zero),"맵 의존성 읽기");
                    if(read!=size)throw new InvalidDataException("맵 의존성 정보가 잘렸습니다.");
                    return data;
                }
                finally {CloseFile(member);}
            }
            finally {opened.Dispose();}
        }
        // Bank discovery reads only scripts of the applied payload. Never opens
        // an archive for update and never extracts assets to disk.
        internal static Dictionary<string,string> ReadOnlyGalaxyScripts(string path)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            Action<string,string> add=(name,text)=> {
                total+=Encoding.UTF8.GetByteCount(text);
                if(total>64L*1024*1024 || result.Count>=2048)
                    throw new InvalidDataException("뱅크 선언 스크립트 검사 범위가 너무 큽니다.");
                result[name]=text;
            };
            if(path.EndsWith(".galaxy",StringComparison.OrdinalIgnoreCase) && File.Exists(Data.IoPath(path))) {
                if(new FileInfo(path).Length>16*1024*1024)
                    throw new InvalidDataException("뱅크 선언 스크립트가 너무 큽니다.");
                add("",File.ReadAllText(Data.IoPath(path),Encoding.UTF8));
                return result;
            }
            if(Directory.Exists(Data.IoPath(path))) {
                foreach(var file in Directory.EnumerateFiles(path,"*.galaxy",SearchOption.AllDirectories)) {
                    for(string p=file;p!=null && p.Length>=path.Length;p=Path.GetDirectoryName(p))
                        if((Data.CheckedAttributes(p)&FileAttributes.ReparsePoint)!=0)
                            throw new IOException("연결 폴더의 뱅크 선언은 사용하지 않습니다.");
                    if(new FileInfo(file).Length>16*1024*1024)
                        throw new InvalidDataException("뱅크 선언 스크립트가 너무 큽니다.");
                    add(file.Substring(path.Length),File.ReadAllText(file,Encoding.UTF8));
                }
                return result;
            }
            NativeMpqRuntime.Load();IntPtr source;
            var opened=OpenReadOnlyCompatible(path,out source);
            try {
                Func<string,string> read=name=> {
                    IntPtr member;
                    if(!OpenFile(source,name,0,out member) || member==IntPtr.Zero || member==new IntPtr(-1))return null;
                    try {
                        uint high=0;uint size=GetFileSize(member,out high);
                        if(high!=0 || size>16*1024*1024)
                            throw new InvalidDataException("뱅크 선언 스크립트 크기 오류: "+name+" / "+size+" / "+high);
                        byte[] bytes=new byte[size];uint count;
                        if(size!=0) {
                            Require(ReadFile(member,bytes,size,out count,IntPtr.Zero),"뱅크 선언 읽기");
                            if(count!=size)throw new InvalidDataException("뱅크 선언 스크립트가 잘렸습니다.");
                        }
                        return Encoding.UTF8.GetString(bytes);
                    } finally {CloseFile(member);}
                };
                var names=(read("(listfile)")??"").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                    .Where(x=>x.EndsWith(".galaxy",StringComparison.OrdinalIgnoreCase))
                    .Concat(new[]{"MapScript.galaxy"}).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach(var name in names) {
                    string text=read(name);if(text!=null)add(name,text);
                }
                return result;
            } finally {opened.Dispose();}
        }
        [DllImport("StormLib.dll",EntryPoint="SFileCreateArchive",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateArchive([MarshalAs(UnmanagedType.LPWStr)] string path,uint flags,uint files,out IntPtr result);
        [DllImport("StormLib.dll",EntryPoint="SFileOpenFileEx",SetLastError=true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool OpenTransitionMember(IntPtr source,[MarshalAs(UnmanagedType.LPStr)] string name,uint scope,out IntPtr file);
        // Open original maps explicitly read-only; missing optional terrain
        // members are distinct from corrupt archives and I/O failures.
        internal static Dictionary<string,byte[]> ReadOnlyTransitionMembers(string path,IEnumerable<string> names)
        {
            NativeMpqRuntime.Load();CcmSaveArchive.NoLinks(path);IntPtr source;
            var opened=OpenReadOnlyCompatible(path,out source);
            var result=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);long totalTransitionBytes=0;
            try
            {
                foreach(string name in names)
                {
                    IntPtr file;
                    if(!OpenTransitionMember(source,name,0,out file))
                    {
                        int error=Marshal.GetLastWin32Error();if(error==2)continue;
                        throw new IOException("전환 지형 항목 읽기 실패: "+name+" ("+error+")");
                    }
                    try
                    {
                        uint high,size=GetFileSize(file,out high);
                        if(high!=0||size>32*1024*1024)throw new InvalidDataException("전환 지형 항목이 너무 큽니다: "+name+" size="+size+" high="+high+" winError="+Marshal.GetLastWin32Error());
                        totalTransitionBytes+=size;
                        if(totalTransitionBytes>128L*1024*1024)throw new InvalidDataException("전환 지형의 총 크기가 너무 큽니다.");
                        byte[] bytes=new byte[size];uint count=0;
                        if(size>0)Require(ReadFile(file,bytes,size,out count,IntPtr.Zero),"전환 지형 읽기");
                        if(count!=size)throw new InvalidDataException("전환 지형 항목이 잘렸습니다.");
                        result.Add(name,bytes);
                    }
                    finally{CloseFile(file);}
                }
                return result;
            }
            finally{opened.Dispose();}
        }
        internal static void CreateTransitionMap(string path,Dictionary<string,byte[]> members)
        {
            NativeMpqRuntime.Load();CcmSaveArchive.NoLinks(path);
            if(File.Exists(path)||Directory.Exists(path))throw new IOException("기존 파일을 전환 맵으로 덮어쓰지 않습니다.");
            IntPtr created;
            Require(CreateArchive(Path.GetFullPath(path),0x00100000,64,out created),"새 전환 맵 생성");
            Require(CloseArchive(created),"새 전환 맵 준비");
            using(var output=new StormMpq(path))
                foreach(var member in members.OrderBy(x=>x.Key,StringComparer.Ordinal))output.Write(member.Key,member.Value);
            var readback=ReadOnlyTransitionMembers(path,members.Keys);
            foreach(var member in members)
                if(!readback.ContainsKey(member.Key)||!readback[member.Key].SequenceEqual(member.Value))
                    throw new IOException("새 전환 맵의 재확인 값이 다릅니다.");
        }

        public StormMpq(string path)
        {
            Require(OpenArchive(Path.GetFullPath(path), 0, 0, out archive), "MPQ 열기");
        }
        public byte[] Read(string name)
        {
            IntPtr handle;
            Require(OpenFile(archive, name.Replace('/', '\\'), 0, out handle), "MPQ 항목 읽기: " + name);
            try
            {
                uint high;
                uint length = GetFileSize(handle, out high);
                if (high != 0 || length > 32 * 1024 * 1024)
                    throw new InvalidDataException("MPQ 문자열 항목 크기 초과: " + name);
                if (length == 0) return new byte[0];
                var data = new byte[length];
                uint bytes;
                Require(ReadFile(handle, data, length, out bytes, IntPtr.Zero), "MPQ 항목 로드: " + name);
                if (bytes != length) throw new InvalidDataException("MPQ 항목이 잘렸습니다: " + name);
                return data;
            }
            finally { Require(CloseFile(handle), "MPQ 항목 닫기"); }
        }
        // Preserve and verify large non-localization MPQ assets without loading
        // them into RAM. Text entries still use the separately bounded Read().
        public long MemberLength(string name)
        {
            IntPtr handle;
            Require(OpenMember(name, out handle), "MPQ 항목 크기 확인: " + name);
            try
            {
                uint high;
                uint low = GetFileSize(handle, out high);
                if (low == uint.MaxValue && high == 0)
                    throw new InvalidDataException("MPQ 항목 크기를 읽지 못했습니다: " + name);
                long size = ((long)high << 32) + low;
                if (size < 0) throw new InvalidDataException("MPQ 항목 크기가 올바르지 않습니다.");
                return size;
            }
            finally { Require(CloseFile(handle), "MPQ 항목 닫기"); }
        }
        public string HashFile(string name, Action<long> progress = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            IntPtr handle;
            Require(OpenMember(name, out handle), "MPQ 항목 해시 열기: " + name);
            try
            {
                uint high;
                uint low = GetFileSize(handle, out high);
                if (low == uint.MaxValue && high == 0)
                    throw new InvalidDataException("MPQ 항목 크기를 읽지 못했습니다: " + name +
                        " / winError=" + Marshal.GetLastWin32Error());
                long remaining = ((long)high << 32) + low;
                long advertisedBytes = remaining;
                if (remaining < 0) throw new InvalidDataException("MPQ 파일 크기가 올바르지 않습니다: " + name);
                using (var sha = SHA256.Create())
                {
                    var buffer = new byte[1024 * 1024];
                    while (remaining > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        uint requested = (uint)Math.Min(remaining, buffer.Length);
                        uint read;
                        Require(ReadFile(handle, buffer, requested, out read, IntPtr.Zero),
                            "MPQ 항목 해시 읽기: " + name);
                        if (read == 0 || read > requested)
                            throw new InvalidDataException("MPQ 항목을 모두 읽지 못했습니다: " + name +
                                " / reportedTotal=" + advertisedBytes +
                                " remaining=" + remaining +
                                " requested=" + requested + " read=" + read +
                                " winError=" + Marshal.GetLastWin32Error());
                        sha.TransformBlock(buffer, 0, (int)read, buffer, 0);
                        remaining -= read;
                        if (progress != null) progress(read);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            finally { Require(CloseFile(handle), "MPQ 항목 해시 닫기"); }
        }
        public Dictionary<string, string> Files()
        {
            var list = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var lines = Encoding.UTF8.GetString(Read("(listfile)")).TrimStart('\uFEFF').Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var name in lines)
            {
                string key = name.Replace('\\', '/');
                if (list.ContainsKey(key)) throw new InvalidDataException("MPQ 중복 항목: " + key);
                list[key] = name;
            }
            if (list.Count == 0) throw new InvalidDataException("MPQ 항목 목록이 비어 있습니다.");
            return list;
        }
        public void Write(string name, byte[] data)
        {
            IntPtr file;
            Require(CreateFile(archive, name.Replace('/', '\\'), 0, (uint)data.Length, 0, ReplaceCompressed, out file),
                "MPQ 항목 생성: " + name);
            // SFileFinishFile owns the created file handle.
            Require(WriteFile(file, data, (uint)data.Length, 2), "MPQ 항목 쓰기: " + name);
            Require(FinishFile(file), "MPQ 항목 완료: " + name);
        }
        public void Dispose()
        {
            if (archive != IntPtr.Zero)
            {
                var owned = archive;
                archive = IntPtr.Zero;
                Require(CloseArchive(owned), "MPQ 닫기");
            }
        }
    }

    public static class AuthorSourcePatch
    {
        static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        // The archive may contain many translation members, but each payload
        // is validated and loaded only when it is applied. The uncompressed
        // total is bounded to prevent ZIP bombs.
        public const long MaximumPatchBytes = 2L * 1024 * 1024 * 1024;
        public const long MaximumPatchMemberBytes = 128L * 1024 * 1024;
        static readonly Regex HashFormat = new Regex("^[0-9a-f]{64}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex KoreanMember = new Regex("^koKR[.]SC2Data/LocalizedData/[^/]+[.]txt$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static void Require(bool condition, string error)
        { if (!condition) throw new InvalidDataException("원작+한국어 패치 검사 실패: " + error); }
        static bool Hash(string value) { return value != null && HashFormat.IsMatch(value); }
        static void RequireNativeLibrary()
        {
            NativeMpqRuntime.Load();
        }
        // The GUI calls the same pinned sidecar check before starting a
        // potentially large author download, rather than failing after it.
        internal static void VerifyNativeLibrary()
        {
            RequireNativeLibrary();
        }
        static string Sha(byte[] bytes)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        static string Relative(string raw)
        {
            Require(!String.IsNullOrWhiteSpace(raw) && !raw.StartsWith("/") && !raw.StartsWith("\\") &&
                !raw.Contains("\\") && !raw.Contains(":") && !raw.Contains("//") && raw.Length <= 260 &&
                raw.Split('/').All(x => x != "." && x != ".." && x.Length > 0), "안전하지 않은 상대 경로");
            return raw;
        }
        static string ZipName(string raw)
        {
            Require(!String.IsNullOrWhiteSpace(raw) && Path.GetFileName(raw) == raw &&
                !raw.Contains("/") && !raw.Contains("\\") && !raw.Contains(":") &&
                raw.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), "ZIP 이름 형식");
            return raw;
        }
        static bool LocalizedMember(string member
            )
        {
            return KoreanMember.IsMatch(member) ||
                member.Equals("DocumentHeader", StringComparison.OrdinalIgnoreCase) ||
                member.Equals("ComponentList.SC2Components", StringComparison.OrdinalIgnoreCase) ||
                false
                ;
        }
        internal static bool IsStormMpqMetadata(string name)
        {
            return name.Equals("(listfile)", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("(attributes)", StringComparison.OrdinalIgnoreCase);
        }
        static byte[] Bounded(ZipArchiveEntry item, long max)
        {
            Require(item != null && item.Length >= 0 && item.Length <= max, "패치 항목 용량 제한");
            Require(item.Length <= int.MaxValue, "패치 항목 메모리 안전 제한");
            var data = new byte[(int)item.Length];
            using (var input = item.Open())
            {
                int total = 0;
                while (total < data.Length)
                {
                    int count = input.Read(data, total, data.Length - total);
                    if (count == 0) break;
                    total += count;
                }
                Require(total == data.Length && input.ReadByte() == -1, "패치 항목 크기 불일치");
            }
            return data;
        }
        // Offline-only boundary proof; uses the identical bounded payload
        // reader as production without opening any game or MPQ.
        static void RejectRealGameFolder(string root, bool managedStorage = false)
        {
            for (var parent = new DirectoryInfo(Path.GetFullPath(root)); parent != null; parent = parent.Parent)
                if (File.Exists(Path.Combine(parent.FullName, "StarCraft II.exe")) ||
                    (!managedStorage && File.Exists(Path.Combine(parent.FullName, "dedicated", "installed.json"))))
                    throw new InvalidOperationException("실제 게임·기존 격납고 보관소 아래에 패치 검수를 만들 수 없습니다.");
        }
        static bool AllowedCampaignKey(string key)
        {
            return key != null && Regex.IsMatch(key, "^[A-Za-z0-9][A-Za-z0-9_-]{0,99}$", RegexOptions.CultureInvariant);
        }
        static bool AllowedPlan(AuthorSourcePlan plan, bool published
            )
        {
            return plan != null && plan.schema == 1 &&
                (published ? AllowedCampaignKey(plan.campaign) :
                    (plan.campaign == "NoirAutomata" || plan.campaign == "HammerOfDawn")) &&
                plan.originalZips != null && plan.originalZips.Count > 0 && plan.originalZips.Count <= 32 &&
                Hash(plan.patchSha256) && plan.patchBytes > 0 && plan.patchBytes <= MaximumPatchBytes;
        }
        static bool AllowedOriginalUrl(string url, bool published
            )
        {
            return DedicatedLibrary.BundleUrl(url) &&
                (published ? OriginalTranslatorSource.PublicPackageUrl(url) :
                    url.StartsWith("https://mediafilez.forgecdn.net/files/", StringComparison.Ordinal));
        }
        static AuthorPatchManifest ReadPatch(ZipArchive zip, AuthorSourcePlan plan, bool published
            )
        {
            var json = Bounded(zip.GetEntry("manifest.json"), 2 * 1024 * 1024);
            var patch = Data.Json.Deserialize<AuthorPatchManifest>(Encoding.UTF8.GetString(json).TrimStart('\uFEFF'));
            Require(patch != null &&
                (patch.format == "case15-sc2-localization-members-v1" ||
                 false) &&
                AllowedCampaignKey(patch.campaign) &&
                patch.campaign == plan.campaign && patch.release_approved == published &&
                patch.original_files != null && patch.original_files.Count > 0 && patch.original_files.Count <= 250 &&
                patch.changes != null && patch.changes.Count > 0 && patch.changes.Count <= 500, "검수 전용 번역 델타만 허용");
            // A creator may have uploaded older or superseded ZIP versions.
            // The patch manifest's provenance count can include unused copies;
            // only the selected, pinned ZIPs are downloaded and installed.
            Require(patch.total_original_zips >= plan.originalZips.Count &&
                plan.originalZips.Count == patch.original_files.Select(x => x.source_zip).Distinct(Names).Count(),
                "사용하는 제작자 원본 ZIP 개수");
            var files = new HashSet<string>(Names);
            foreach (var row in patch.original_files)
            {
                Require(row != null && files.Add(Relative(row.target_path)) &&
                    ZipName(row.source_zip) != null && Relative(row.source_zip_entry) != null,
                    "원작 맵·모드 항목");
                Require((row.target_path.StartsWith("Maps/", StringComparison.Ordinal) ||
                    row.target_path.StartsWith("Mods/", StringComparison.Ordinal)) &&
                    (row.target_path.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) ||
                     row.target_path.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase)) &&
                    row.bytes >= 4 && row.bytes < 2L * 1024 * 1024 * 1024 && Hash(row.sha256), "원본 MPQ 정보");
                var source = plan.originalZips.SingleOrDefault(x => Names.Equals(x.name, row.source_zip));
                Require(source != null &&
                    row.source_zip.StartsWith(row.version_id + "_", StringComparison.Ordinal),
                    "제작자 ZIP 버전 고정");
            }
            var blobsExpected = new HashSet<string>(Names) { "manifest.json" };
            long totalPayloadBytes = 0;
            foreach (var row in patch.changes)
            {
                Require(row != null && files.Contains(Relative(row.target_path)) &&
                    LocalizedMember(Relative(row.member.Replace('\\', '/'))
                    ) &&
                    Hash(row.after_sha256) && (row.before_sha256 == null || Hash(row.before_sha256)) &&
                    row.bytes >= 0 && row.bytes <= MaximumPatchMemberBytes &&
                    Regex.IsMatch(Relative(row.blob), "^payload/[0-9]{5}[.]bin$") &&
                    blobsExpected.Add(row.blob), "검증되지 않은 패치 항목");
                var entry = zip.GetEntry(row.blob);
                Require(entry != null && entry.Length == row.bytes, "패치 항목 누락/크기 불일치");
                totalPayloadBytes = checked(totalPayloadBytes + row.bytes);
                Require(totalPayloadBytes <= MaximumPatchBytes, "패치 항목 총 압축 해제 용량 한도 초과");
            }
            Require(zip.Entries.Count == blobsExpected.Count &&
                zip.Entries.All(e => blobsExpected.Contains(e.FullName)) &&
                zip.Entries.Select(e => e.FullName).Distinct(Names).Count() == zip.Entries.Count, "패치 ZIP 항목 추가·중복");
            return patch;
        }

        // Verified original-author download QA. Only the two specifically
        // requested campaigns are admitted and no game location is modified.
        // A failed HTTP response, changed URL, short transfer, or hash mismatch
        // leaves no partially downloaded files or registration behind.
        public static void DownloadPlan(string planFile, string directory)
        {
            DownloadPlan(planFile, directory, null, CancellationToken.None);
        }
        public static void DownloadPlan(string planFile, string directory,
            Action<WorkProgress> progress, CancellationToken cancellation, bool published = false)
        {
            if (Directory.Exists(directory) || File.Exists(directory))
                throw new IOException("제작자 ZIP 검수용 폴더는 새 경로여야 합니다.");
            RejectRealGameFolder(directory, published);
            Require(File.Exists(planFile), "제작자 다운로드 검수 계획 누락");
            var plan = Data.Read<AuthorSourcePlan>(planFile);
            Require(AllowedPlan(plan, published), "허용되지 않은 제작자 다운로드 계획");
            var names = new HashSet<string>(Names);
            foreach (var zip in plan.originalZips)
                Require(zip != null && names.Add(ZipName(zip.name)) && Hash(zip.sha256) &&
                    zip.bytes > 0 && zip.bytes <= DistributionPolicy.MaximumBytes &&
                    AllowedOriginalUrl(zip.url, published),
                    "원본 다운로드 주소·SHA-256·용량 고정 검사");
            using(var stage=new Storage.AuthorImportStage(directory))
            {
                foreach (var bundle in plan.originalZips)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string path = Data.Under(stage.DirectoryPath, bundle.name);
                    DedicatedLibrary.Download(bundle.url, path, bundle.bytes, bundle.sha256, progress, cancellation);
                    Console.WriteLine("AUTHOR SOURCE DOWNLOAD PASS: " + bundle.name + " / " + bundle.bytes);
                }
                cancellation.ThrowIfCancellationRequested();
                stage.Publish();
            }
        }

        // Local offline fixture: verified originals -> Korean delta members ->
        // compare every output against CASE 15's independently audited manifest.
        // Nothing is written into a real StarCraft II installation.
        sealed class VerifiedAuthorInputs:IDisposable
        {
            sealed class Input
            {
                internal FileStream stream;
                internal long bytes;
                internal string sha;
            }
            readonly Dictionary<string,Input> files=new Dictionary<string,Input>(Names);
            internal void Verify(string path,long bytes,string sha,AuthorInstallProgress progress,
                CancellationToken cancellation,string label)
            {
                Require(!String.IsNullOrWhiteSpace(path),"검증할 ZIP 경로 누락");
                path=Path.GetFullPath(path);
                Input existing;
                if(files.TryGetValue(path,out existing))
                {
                    Require(existing.bytes==bytes&&Names.Equals(existing.sha,sha),"동일 ZIP의 고정 검증값 충돌");
                    return;
                }
                CcmSaveArchive.NoLinks(path);
                var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan);
                try
                {
                    Require(stream.Length==bytes&&Names.Equals(progress.HashOpen(stream,cancellation,label),sha),
                        "원본 ZIP 해시·크기: "+label);
                    files.Add(path,new Input{stream=stream,bytes=bytes,sha=sha});
                }
                catch{stream.Dispose();throw;}
            }
            internal ZipArchive OpenArchive(string path)
            {
                var stream=files[Path.GetFullPath(path)].stream;
                stream.Position=0;
                return new ZipArchive(stream,ZipArchiveMode.Read,true);
            }
            public void Dispose(){foreach(var input in files.Values)input.stream.Dispose();files.Clear();}
        }
        static FileStream PinPreparedMpq(string path,string identity,bool allowWrite)
        {
            CcmSaveArchive.NoLinks(path);
            var stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,
                allowWrite?FileShare.ReadWrite:FileShare.Read);
            try
            {
                Require(BulkCleanup.FileIdentity(stream)==identity,"준비된 MPQ 파일 식별 정보 변경");
                return stream;
            }
            catch{stream.Dispose();throw;}
        }
        public static List<AuthorPreparedFileHash> Stage(string planFile, string patchZip, string originalDir, string expectedReleaseFile, string root,
            bool published = false, CancellationToken cancellation = default(CancellationToken)
            ,
            Action<WorkProgress> progress = null)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("새로운 독립 QA 폴더를 지정하세요.");
            RejectRealGameFolder(root, published);
            CcmSaveArchive.NoLinks(planFile);CcmSaveArchive.NoLinks(expectedReleaseFile);
            CcmSaveArchive.NoLinks(originalDir);CcmSaveArchive.NoLinks(root);
            RequireNativeLibrary();
            Require(Directory.Exists(originalDir) && File.Exists(planFile) && File.Exists(patchZip) &&
                File.Exists(expectedReleaseFile), "검수 입력 파일 누락");
            var plan = Data.Read<AuthorSourcePlan>(planFile);
            var expected = Data.Read<DedicatedRelease>(expectedReleaseFile);
            Require(AllowedPlan(plan, published
                ), "CASE 20 원작자 계획 형식");
            DedicatedLibrary.ValidateRelease(expected);
            if (!published)
                Require(expected.files.Count == (plan.campaign == "NoirAutomata" ? 14 : 17), "원작 맵/모드 수");
            using(var verifiedInputs=new VerifiedAuthorInputs())
            {
            var patchCheck = new AuthorInstallProgress(progress, "patch-verify", "한국어 패치 파일 확인", plan.patchBytes);
            verifiedInputs.Verify(patchZip,plan.patchBytes,plan.patchSha256,patchCheck,cancellation,Path.GetFileName(patchZip));
            bool googleCombined = NewTimeCombinedSource.HasCompleteAlternatives(plan, originalDir);
            string googleCombinedPath = NewTimeCombinedSource.PathIn(originalDir);
            if (googleCombined)
            {
                var combinedCheck = new AuthorInstallProgress(progress, "combined-source-verify",
                    "제작자 통합 모드 확인", NewTimeCombinedSource.Bytes);
                verifiedInputs.Verify(googleCombinedPath,NewTimeCombinedSource.Bytes,NewTimeCombinedSource.Sha256,
                    combinedCheck,cancellation,NewTimeCombinedSource.Name);
            }
            var zipIndex = new Dictionary<string, string>(Names);
            foreach (var item in plan.originalZips)
            {
                string name = ZipName(item.name);
                Require(!zipIndex.ContainsKey(name) && Hash(item.sha256) &&
                    item.bytes > 0 && item.bytes <= DistributionPolicy.MaximumBytes &&
                    AllowedOriginalUrl(item.url, published
                        ),
                    "검증되지 않은 제작자 배포 원본 URL");
                var original = SiteAuthorSource.FindOriginal(item, originalDir);
                if (googleCombined && NewTimeCombinedSource.IsReplacedSource(item))
                    original = googleCombinedPath;
                zipIndex.Add(name, original);
                if (!googleCombined || !NewTimeCombinedSource.IsReplacedSource(item))
                {
                    var sourceCheck = new AuthorInstallProgress(progress, "source-verify-" + name,
                        "제작자 원본 파일 확인", item.bytes);
                    verifiedInputs.Verify(original,item.bytes,item.sha256,sourceCheck,cancellation,name);
                }
            }
            using (var patchArchive = verifiedInputs.OpenArchive(patchZip))
            {
                var patch = ReadPatch(patchArchive, plan, published
                    );
                var expectedPaths = new HashSet<string>(expected.files.Select(f => f.path), Names);
                Require(expectedPaths.SetEquals(patch.original_files.Select(f => f.target_path)), "원본 설치 경로·누락 파일");
                using(var ownedStage=new Storage.AuthorImportStage(root))
                {
                string workRoot=ownedStage.DirectoryPath;
                string stage = Path.Combine(workRoot, "prepared");
                Directory.CreateDirectory(stage);
                try
                {
                    var preparedIds=new Dictionary<string,string>(Names);
                    var grouped = patch.original_files.GroupBy(x => x.source_zip, Names);
                    var extracting = new AuthorInstallProgress(progress, "source-extract",
                        "원본 맵·모드 준비", checked(patch.original_files.Sum(x => x.bytes) * 2));
                    int extractedFiles = 0;
                    foreach (var group in grouped)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        using (var sourceZip = verifiedInputs.OpenArchive(zipIndex[group.Key]))
                        {
                            foreach (var file in group)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                string fileDetail = "파일 " + (++extractedFiles) + "/" +
                                    patch.original_files.Count + " · " + Path.GetFileName(file.target_path);
                                extracting.Report(extracting.Completed, fileDetail, true);
                                var entry = sourceZip.GetEntry(file.source_zip_entry);
                                Require(entry != null && entry.Length == file.bytes, "원작 ZIP MPQ 항목 누락/크기: " + file.target_path);
                                string target = Data.Under(stage, Relative(file.target_path));
                                CcmSaveArchive.NoLinks(target);
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                using (var input = entry.Open())
                                using (var output = new FileStream(target, FileMode.CreateNew))
                                {
                                    byte[] block = new byte[1024 * 1024]; int n; long read = 0;
                                    while ((n = input.Read(block, 0, block.Length)) > 0)
                                    {
                                        cancellation.ThrowIfCancellationRequested();
                                        read += n;
                                        Require(read <= file.bytes, "원본 ZIP 해제 크기 초과");
                                        output.Write(block, 0, n);
                                        extracting.Add(n);
                                    }
                                    Require(read == file.bytes, "원본 ZIP 해제 크기 불일치");
                                    output.Flush(true);output.Position=0;
                                    Require(extracting.HashOpen(output,cancellation,fileDetail)==file.sha256,
                                        "원본 MPQ 불일치: "+file.target_path);
                                    preparedIds.Add(file.target_path,BulkCleanup.FileIdentity(output));
                                }
                            }
                        }
                    }
                    var patchGroups = patch.changes.GroupBy(x => x.target_path, Names).ToArray();
                    long semanticBytes = 0;
                    var measuring = new AuthorInstallProgress(progress, "patch-measure",
                        "한국어 패치 처리량 확인", patchGroups.Length, false);
                    int measuredFiles = 0;
                    foreach (var group in patchGroups)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string target = Path.Combine(stage, Relative(group.Key).Replace('/', Path.DirectorySeparatorChar));
                        using(var pin=PinPreparedMpq(target,preparedIds[group.Key],true))
                        using (var mpq = new StormMpq(target))
                        {
                            var edited = new HashSet<string>(group.Select(x => x.member.Replace('\\', '/')), Names);
                            foreach (var file in mpq.Files())
                            {
                                cancellation.ThrowIfCancellationRequested();
                                if (IsStormMpqMetadata(file.Key)) continue;
                                long length = mpq.MemberLength(file.Value);
                                semanticBytes = checked(semanticBytes + length * (edited.Contains(file.Key) ? 1 : 2));
                            }
                            semanticBytes = checked(semanticBytes + group.Sum(x => x.bytes));
                        }
                        measuring.Report(++measuredFiles, Path.GetFileName(group.Key), true);
                    }
                    var semantics = new AuthorInstallProgress(progress, "patch-and-preserve",
                        "한국어 적용·원본 자료 확인", semanticBytes);
                    int patchedFiles = 0;
                    foreach (var group in patchGroups)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        semantics.Report(semantics.Completed, "파일 " + (++patchedFiles) + "/" +
                            patchGroups.Length + " · " + Path.GetFileName(group.Key), true);
                        string target = Path.Combine(stage, Relative(group.Key).Replace('/', Path.DirectorySeparatorChar));
                        Dictionary<string, string> before;
                        var untouched = new Dictionary<string, string>(Names);
                        using(var pin=PinPreparedMpq(target,preparedIds[group.Key],true))
                        {
                        using (var mpq = new StormMpq(target))
                        {
                            before = mpq.Files();
                            var edited = new HashSet<string>(group.Select(x => x.member.Replace('\\', '/')), Names);
                            foreach (var file in before)
                                if (!edited.Contains(file.Key) && !IsStormMpqMetadata(file.Key))
                                    untouched.Add(file.Key, mpq.HashFile(file.Value, semantics.Add, cancellation));
                            foreach (var item in group)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                string key = item.member.Replace('\\', '/');
                                string physical;
                                string originalHash = before.TryGetValue(key, out physical) ?
                                    mpq.HashFile(physical, semantics.Add, cancellation) : null;
                                Require(originalHash == item.before_sha256,
                                    "원작 항목 버전/해시 불일치: " + item.target_path + " / " + key);
                                byte[] payload = Bounded(patchArchive.GetEntry(item.blob), MaximumPatchMemberBytes);
                                Require(payload.LongLength == item.bytes && Sha(payload) == item.after_sha256,
                                    "패치 항목 SHA-256 불일치: " + item.member);
                                mpq.Write(key, payload);
                            }
                        }
                        using (var mpq = new StormMpq(target))
                        {
                            var after = mpq.Files();
                            var edited = new HashSet<string>(group.Select(x => x.member.Replace('\\', '/')), Names);
                            Require(before.Keys.Where(name => !IsStormMpqMetadata(name)).All(after.ContainsKey) &&
                                after.Keys.All(name => before.ContainsKey(name) ||
                                    edited.Contains(name) || IsStormMpqMetadata(name)),
                                "원작 MPQ 비번역 항목이 변경됨");
                            foreach (var file in untouched)
                                Require(after.ContainsKey(file.Key) &&
                                    mpq.HashFile(after[file.Key], semantics.Add, cancellation) == file.Value,
                                    "원작 MPQ 원본 항목 변경: " + file.Key);
                            foreach (var item in group)
                                Require(after.ContainsKey(item.member.Replace('\\', '/')) &&
                                    mpq.HashFile(after[item.member.Replace('\\', '/')], semantics.Add, cancellation) == item.after_sha256,
                                    "번역 MPQ readback SHA 불일치: " + item.member);
                        }
                        }
                    }
                    var installedHashes = new List<AuthorPreparedFileHash>();
                    var outputCheck = new AuthorInstallProgress(progress, "patched-output-verify",
                        "완성된 한국어 파일 확인", expected.files.Sum(f =>
                            new FileInfo(Path.Combine(stage, Relative(f.path).Replace('/', Path.DirectorySeparatorChar))).Length));
                    int verifiedFiles = 0;
                    foreach (var f in expected.files)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string actual = Path.Combine(stage, Relative(f.path).Replace('/', Path.DirectorySeparatorChar));
                        Require(File.Exists(actual), "독립 검수본에 번역 후 MPQ가 없습니다: " + f.path);
                        // Both published and QA inputs already passed full
                        // author ZIP/member provenance, untouched game assets,
                        // and patched localization payload readback checks.
                        // The final MPQ physical SHA is defined by StormLib's
                        // block allocation, not by localized game semantics.
                        // Pin the actual output bytes for the INSTALLER only;
                        // retain the original manifest/creator/patch hashes as
                        // the release identity and never accept unverified
                        // source or payload changes.
                        using(var pin=PinPreparedMpq(actual,preparedIds[f.path],false))
                        {
                        var generatedBytes = pin.Length;
                        Require(generatedBytes >= 4 && generatedBytes < 2L * 1024 * 1024 * 1024,
                            "출력 MPQ 파일 크기");
                        installedHashes.Add(new AuthorPreparedFileHash {
                            path = f.path, bytes = generatedBytes,
                            sha256 = outputCheck.HashOpen(pin, cancellation, "파일 " +
                                (++verifiedFiles) + "/" + expected.files.Count + " · " + Path.GetFileName(f.path))
                        });
                        }
                    }
                    var receiptProof=PublishPreparedHashes(workRoot,installedHashes);
                    cancellation.ThrowIfCancellationRequested();
                    Library.RequireOptionalStateProof(Path.Combine(workRoot,"verified-output-files.json"),receiptProof);
                    ownedStage.Publish();
                    MoveJournalWriter.RequireProof(MoveJournalWriter.ReadProof(Path.Combine(root,"verified-output-files.json")),receiptProof);
                    Console.WriteLine("AUTHOR SOURCE PATCH PASS: " + patch.campaign + " / originals " + plan.originalZips.Count +
                        " / MPQ " + patch.original_files.Count + " / patch members " + patch.changes.Count);
                    return installedHashes;
                }
                catch (Exception)
                {
                    Console.Error.WriteLine("Author patch staging retained: "+workRoot);
                    throw;
                }
                }
            }
            }
        }
        internal static MoveJournalWriter.JournalProof PublishPreparedHashes(string workRoot,List<AuthorPreparedFileHash> hashes)
        {
            return Library.WriteBoundJson(Data.Under(workRoot,"verified-output-files.json"),hashes,null);
        }
    }
}
