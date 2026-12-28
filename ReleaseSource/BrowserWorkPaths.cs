using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Microsoft.Web.WebView2.Core;
using System.Threading.Tasks;

namespace CampaignHangar
{
    // Chromium and native download APIs can still enforce MAX_PATH even when
    // managed MPQ IO supports extended paths. Keep only browser working data
    // short; campaign storage and user originals retain their selected paths.
    internal static class BrowserWorkPaths
    {
        static string Key(string scope)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    Path.GetFullPath(scope).TrimEnd('\\').ToUpperInvariant())))
                    .Replace("-", "").Substring(0, 16).ToLowerInvariant();
        }
        static string Compact(string scope, string suffix, int maximum)
        {
            string key = Key(scope);
            string candidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web", key, suffix);
            if (candidate.Length <= maximum) return candidate;
            candidate = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "CampaignHangar", "web", key, suffix);
            if (candidate.Length > maximum)
                throw new PathTooLongException("격납고 작업 폴더 경로가 너무 깁니다. 더 짧은 경로를 선택해 주세요.");
            return candidate;
        }
        internal static string Profile(string preferred)
        {
            return preferred.Length <= 180 ? preferred : Compact(preferred, "p", 180);
        }
        // Reset changes the hub profile namespace. Even a legacy
        // compact UDF outside the selected profile is never reopened after
        // reset; unknown files remain at their original locations.
        internal const string GenerationFile="browser-reset-generation.txt";
        internal static string HubPreferred(string profileRoot)
        {return GeneratedPreferred(profileRoot,"ui-hub-webview");}
        static string GeneratedPreferred(string profileRoot,string name)
        {
            string marker=Data.Under(profileRoot,GenerationFile);
            CcmSaveArchive.NoLinks(marker);
            var attributes=Data.CheckedAttributes(marker);
            if(!attributes.HasValue)return Data.Under(profileRoot,name);
            using(var f=new FileStream(Data.IoPath(marker),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length!=32)throw new IOException("Invalid browser reset generation.");
                using(var r=new StreamReader(f,new UTF8Encoding(false,true),false))
                {
                    string id=r.ReadToEnd();
                    if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-f0-9]{32}\z"))
                        throw new IOException("Invalid browser reset generation.");
                    return Data.Under(profileRoot,name+"-"+id);
                }
            }
        }
        internal static void PublishGeneration(string profileRoot,string generation)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(generation??"",@"\A[a-f0-9]{32}\z"))
                throw new IOException("Invalid browser reset generation.");
            string path=Data.Under(profileRoot,GenerationFile);
            EnsureDirectory(profileRoot);CcmSaveArchive.NoLinks(path);
            byte[] bytes=Encoding.ASCII.GetBytes(generation);
            string partial=Data.Under(profileRoot,".generation-"+Guid.NewGuid().ToString("N")+".partial");
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var f=BulkCleanup.CreateDownloadStaging(partial))
            {
                f.Write(bytes,0,bytes.Length);f.Flush(true);f.Position=0;
                byte[] actual=new byte[bytes.Length];
                int read=0,n;
                while(read<actual.Length&&(n=f.Read(actual,read,actual.Length-read))>0)read+=n;
                if(read!=bytes.Length||f.Length!=bytes.Length||!actual.SequenceEqual(bytes))
                    throw new IOException("브라우저 세대 기록 검증 실패");
                parents.Verify();
                if(Data.CheckedAttributes(path).HasValue)
                    throw new IOException("이미 브라우저 세대 기록이 존재합니다.");
                BulkCleanup.RenameVerifiedHandle(f,path);
            }
        }
        internal sealed class OwnedProfile
        {
            public int schema {get;set;}
            public string preferred {get;set;}
            public string actual {get;set;}
            public string directoryIdentity {get;set;}
        }
        const string OwnerFile=".hangar-webview-owner.bin";
        static readonly byte[] OwnerEntropy=Encoding.UTF8.GetBytes("CampaignHangar.WebViewProfileOwnership.v1");
        [StructLayout(LayoutKind.Sequential)]
        struct DirectoryInfoNative
        {
            public uint attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME creation,access,write;
            public uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectoryW(string path,IntPtr attributes);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
            uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out DirectoryInfoNative info);
        static string Full(string p){return Path.GetFullPath(p).TrimEnd('\\');}
        internal static bool Same(string a,string b)
        {return !String.IsNullOrWhiteSpace(a)&&!String.IsNullOrWhiteSpace(b)&&String.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase);}
        static SafeFileHandle PinDirectory(string path)
        {
            CcmSaveArchive.NoLinks(path);
            var h=CreateFileW(Data.IoPath(path),0x80u,3,IntPtr.Zero,3,0x02200000u,IntPtr.Zero);
            if(h.IsInvalid){int error=Marshal.GetLastWin32Error();h.Dispose();throw new IOException("WebView directory identity unavailable: "+error);}
            return h;
        }
        static string DirectoryIdentity(SafeFileHandle h)
        {
            DirectoryInfoNative i;
            if(!GetFileInformationByHandle(h,out i)||(i.attributes&(uint)FileAttributes.Directory)==0||
                (i.attributes&(uint)FileAttributes.ReparsePoint)!=0||(i.indexHigh==0&&i.indexLow==0))
                throw new IOException("WebView directory identity is not safe.");
            return i.volume.ToString("X8")+":"+i.indexHigh.ToString("X8")+":"+i.indexLow.ToString("X8")+":"+
                ((uint)i.creation.dwHighDateTime).ToString("X8")+":"+((uint)i.creation.dwLowDateTime).ToString("X8");
        }
        static bool ExpectedPath(string preferred,string actual)
        {
            return Same(preferred,actual)||Same(Profile(preferred),actual);
        }
        // Only a newly created directory is registered. A pre-existing or
        // legacy path is usable by the browser but is never adopted for cleanup.
        internal static void PrepareProfile(string preferred,string actual)
        {
            if(!ExpectedPath(preferred,actual))throw new IOException("Unexpected WebView profile path.");
            CcmSaveArchive.NoLinks(actual);
            if(Data.CheckedAttributes(actual).HasValue){EnsureDirectory(actual);return;}
            EnsureDirectory(Path.GetDirectoryName(Full(actual)));
            if(!CreateDirectoryW(Data.IoPath(actual),IntPtr.Zero))
            {
                int error=Marshal.GetLastWin32Error();
                if(error==183){EnsureDirectory(actual);return;}
                throw new IOException("WebView directory creation failed: "+error);
            }
            try
            {
                using(var pin=PinDirectory(actual))
                {
                    if(Data.Entries(actual).Any())return;
                    var receipt=new OwnedProfile{schema=1,preferred=Full(preferred),actual=Full(actual),directoryIdentity=DirectoryIdentity(pin)};
                    byte[] plain=Encoding.UTF8.GetBytes(Data.Json.Serialize(receipt));
                    byte[] cipher=ProtectedData.Protect(plain,OwnerEntropy,DataProtectionScope.CurrentUser);
                    string marker=Data.Under(actual,OwnerFile);
                    CcmSaveArchive.NoLinks(marker);
                    using(var f=new FileStream(Data.IoPath(marker),FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
                    {f.Write(cipher,0,cipher.Length);f.Flush(true);}
                }
            }
            catch(Exception error)
            {
                if(!(error is IOException||error is UnauthorizedAccessException||error is CryptographicException||
                    error is InvalidDataException||error is ArgumentException||error is InvalidOperationException))throw;
                // Browser remains usable, but ownership is unproven.
                System.Diagnostics.Trace.WriteLine("WebView ownership receipt unavailable: "+error.GetType().Name);
            }
        }
        internal static OwnedProfile CaptureOwnedProfile(string preferred,string actual)
        {
            try
            {
                if(!ExpectedPath(preferred,actual))return null;
                using(var pin=PinDirectory(actual))
                {
                    string marker=Data.Under(actual,OwnerFile);CcmSaveArchive.NoLinks(marker);
                    using(var f=new FileStream(Data.IoPath(marker),FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        if(f.Length<16||f.Length>8192)return null;
                        byte[] cipher=new byte[(int)f.Length];int offset=0;
                        while(offset<cipher.Length){int n=f.Read(cipher,offset,cipher.Length-offset);if(n==0)return null;offset+=n;}
                        byte[] plain=ProtectedData.Unprotect(cipher,OwnerEntropy,DataProtectionScope.CurrentUser);
                        var receipt=Data.Json.Deserialize<OwnedProfile>(new UTF8Encoding(false,true).GetString(plain));
                        return receipt!=null&&receipt.schema==1&&Same(receipt.preferred,preferred)&&
                            Same(receipt.actual,actual)&&receipt.directoryIdentity==DirectoryIdentity(pin)?receipt:null;
                    }
                }
            }
            catch(Exception error)
            {
                if(!(error is IOException||error is UnauthorizedAccessException||error is CryptographicException||
                    error is InvalidDataException||error is ArgumentException||error is InvalidOperationException||error is NotSupportedException))throw;
                return null;
            }
        }
        internal static async Task ClearApprovedDiskCache(OwnedProfile approved,CoreWebView2 core)
        {
            if(approved==null||core==null||!Same(core.Environment.UserDataFolder,approved.actual))
                throw new IOException("WebView runtime profile does not match approval.");
            // Pin the directory name against replacement for the duration of
            // the engine call. Only the engine's DiskCache is cleared; never
            // call Delete(), AllProfile, or recursively delete cache paths.
            using(var pin=PinDirectory(approved.actual))
            {
                var current=CaptureOwnedProfile(approved.preferred,approved.actual);
                if(current==null||!Data.SameState(current,approved)||DirectoryIdentity(pin)!=approved.directoryIdentity)
                    throw new IOException("WebView profile ownership has changed.");
                string path=Full(core.Profile.ProfilePath);
                if(!path.StartsWith(Full(approved.actual)+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("WebView runtime profile is outside the approved directory.");
                CcmSaveArchive.NoLinks(path);
                // Do not delegate a cache operation through a junction or
                // a profile tree that cannot be bounded. The root is pinned;
                // this is conservative preflight, not a sandbox against a
                // concurrent same-user process modifying descendant paths.
                // A live Chromium cache can retire a temporary entry while
                // enumerating. Retry only the read-only inspection once;
                // never retry a cache mutation or a link/identity failure.
                bool retry=false;
                try{await Task.Run(()=>RequireLinkFreeProfile(approved.actual));}
                catch(ProfileTreeChangedException){retry=true;}
                if(retry)
                {
                    await Task.Delay(150);
                    current=CaptureOwnedProfile(approved.preferred,approved.actual);
                    if(current==null||!Data.SameState(current,approved)||
                        DirectoryIdentity(pin)!=approved.directoryIdentity||
                        !Same(core.Environment.UserDataFolder,approved.actual)||
                        !Same(core.Profile.ProfilePath,path))
                        throw new IOException("WebView profile identity changed before retry.");
                    await Task.Run(()=>RequireLinkFreeProfile(approved.actual));
                }
                if(DirectoryIdentity(pin)!=approved.directoryIdentity)
                    throw new IOException("WebView directory identity changed.");
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
            }
        }
        static void RequireLinkFreeProfile(string root)
        {
            int count=0;
            InspectProfileTree(root,0,ref count);
        }
        sealed class ProfileTreeChangedException:IOException
        {
            internal ProfileTreeChangedException():base("WebView profile changed during inspection."){}
        }
        static void InspectProfileTree(string folder,int depth,ref int count)
        {
            if(depth>64||++count>32768)throw new IOException("WebView profile exceeds cleanup inspection limits.");
            CcmSaveArchive.NoLinks(folder);
            foreach(var entry in Data.Entries(folder))
            {
                string path=Data.Under(folder,Path.GetFileName(entry));
                var attr=Data.CheckedAttributes(path);
                if(!attr.HasValue)throw new ProfileTreeChangedException();
                if((attr.Value&FileAttributes.Directory)!=0)InspectProfileTree(path,depth+1,ref count);
                else if(++count>32768)throw new IOException("WebView profile exceeds cleanup inspection limits.");
            }
        }
        internal static void EnsureDirectory(string path)
        {
            for (var node = new DirectoryInfo(Path.GetFullPath(path)); node != null; node = node.Parent)
                if (node.Exists && (node.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("연결 폴더에는 브라우저 작업 파일을 만들 수 없습니다.");
            Directory.CreateDirectory(path);
        }
        internal static string NewDownloadFolder(string storage, AuthorSourcePlan plan)
        {
            int longest = Math.Max(NewTimeCombinedSource.Name.Length,
                plan.originalZips.SelectMany(SiteAuthorSource.OriginalNames).Max(x => x.Length));
            int maximum = 248 - Math.Max(longest + ".partial".Length,
                AuthorOriginalBrowser.OriginalPartialNameLength) - 1;
            string key = Guid.NewGuid().ToString("N").Substring(0, 12);
            string folder = Path.Combine(storage, "downloads", "author", key);
            if (folder.Length > maximum)
                folder = Compact(storage, Path.Combine("d", key), maximum);
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new IOException("다운로드 작업 폴더가 이미 있습니다. 다시 시도해 주세요.");
            EnsureDirectory(folder);
            return folder;
        }
    }
}
