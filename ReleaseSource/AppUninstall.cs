using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CampaignHangar
{
    internal sealed class AppOwnedFile
    {
        public string name { get; set; }
        public string sha256 { get; set; }
    }
    internal sealed class AppInstallReceipt
    {
        public int schema { get; set; }
        public string root { get; set; }
        public string product { get; set; }
        public string version { get; set; }
        public List<AppOwnedFile> files { get; set; }
    }
    internal sealed class AppRemovalJob
    {
        public string target { get; set; }
        public string receiptSha256 { get; set; }
        public string receiptIdentity { get; set; }
        public Dictionary<string,string> approvedIdentities { get; set; }
        public int parentPid { get; set; }
        public long parentTicks { get; set; }
    }
    internal sealed class AppRemovalFile
    {
        public string name { get; set; }
        public string sha256 { get; set; }
        public string identity { get; set; }
    }
    internal sealed class AppRemovalPlan
    {
        public int schema { get; set; }
        public string root { get; set; }
        public string backup { get; set; }
        public List<AppRemovalFile> files { get; set; }
    }
    internal sealed class AppUpdateRecoveryRecord
    {
        public int schema { get; set; }
        public string id { get; set; }
        public string root { get; set; }
        public string channel { get; set; }
        public Dictionary<string,string> oldFiles { get; set; }
        public Dictionary<string,string> newFiles { get; set; }
        public Dictionary<string,string> oldIdentities { get; set; }
        public Dictionary<string,string> backupIdentities { get; set; }
        public string oldReceipt { get; set; }
        public string newReceipt { get; set; }
        public string newVersion { get; set; }
        public string helperSha256 { get; set; }
        public bool metadata { get; set; }
        public bool registered { get; set; }
        public string location { get; set; }
        public string oldVersion { get; set; }
        public int oldVersionKind { get; set; }
        internal Dictionary<string,AppUpdate.ProductFileProof> liveProofs;
        internal Dictionary<string,AppUpdate.ProductFileProof> backupProofs;
    }
    internal sealed class AppUpdatePhysicalProof
    {
        public string transaction {get;set;}
        public string phase {get;set;}
        public string name {get;set;}
        public string sha256 {get;set;}
        public string identity {get;set;}
    }
    internal static class AppUninstall
    {
        internal const string ReceiptName="campaign-hangar-installed-files.json";
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer { MaxJsonLength=1024*1024 };
        static string Full(string path) { return Path.GetFullPath(path).TrimEnd('\\'); }
        static bool Same(string a,string b) { return String.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase); }
        static void NoLinks(string path)
        {
            for(string current=path;!String.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
                if((File.Exists(current)||Directory.Exists(current)) &&
                    (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("연결된 앱 폴더나 파일은 제거하지 않습니다.");
        }
        static string OwnedPath(string root,string name)
        {
            if(!AppUpdate.InstallFiles.Contains(name,StringComparer.Ordinal))
                throw new InvalidDataException("앱 파일 목록에 없는 제거 경로입니다.");
            string result=Path.Combine(root,name.Replace('/',Path.DirectorySeparatorChar));
            NoLinks(result);return result;
        }
        internal static AppInstallReceipt ReadReceipt(string root)
        {
            AppUpdate.ProductFileProof proof;
            return ReadReceiptSnapshot(root,out proof);
        }
        static AppInstallReceipt ReadReceiptSnapshot(string root,out AppUpdate.ProductFileProof proof)
        {
            root=Full(root);NoLinks(root);
            if(root.Length<4 || Same(root,Path.GetPathRoot(root)))
                throw new InvalidDataException("앱 설치 폴더를 확인할 수 없습니다.");
            string path=Path.Combine(root,ReceiptName);NoLinks(path);
            byte[] bytes=AppUpdate.ReadProductFile(path,1024*1024,out proof);
            if(bytes==null)
                throw new InvalidDataException("설치 기록이 없어 앱 소유 파일을 확인할 수 없습니다.");
            return ParseReceipt(root,bytes);
        }
        static AppInstallReceipt ParseReceipt(string root,byte[] bytes)
        {
            var receipt=Json.Deserialize<AppInstallReceipt>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            if(receipt==null||receipt.schema!=1||!Same(receipt.root,root)||
                receipt.product!="CampaignHangar."+AppChannel.Id||
                receipt.files==null||receipt.files.Count!=AppUpdate.InstallFiles.Length||
                receipt.files.Select(x=>x.name).Distinct(StringComparer.Ordinal).Count()!=AppUpdate.InstallFiles.Length)
                throw new InvalidDataException("앱 설치 파일 기록이 올바르지 않습니다.");
            foreach(var file in receipt.files)
            {
                OwnedPath(root,file.name);
                if(!Regex.IsMatch(file.sha256??"","^[a-f0-9]{64}$"))
                    throw new InvalidDataException("앱 설치 파일의 확인값이 올바르지 않습니다.");
            }
            return receipt;
        }
        static AppInstallReceipt BuildReceipt(string root,IDictionary<string,string> authenticatedHashes,string authenticatedVersion)
        {
            root=Full(root);NoLinks(root);
            string main=OwnedPath(root,"CampaignHangar.exe");
            var info=FileVersionInfo.GetVersionInfo(main);
            if(info.ProductName!="CampaignHangar."+AppChannel.Id)
                throw new InvalidDataException("격납고 설치본의 구분이 다릅니다.");
            if(authenticatedHashes!=null&&(authenticatedVersion!=info.FileVersion||
                authenticatedHashes.Count!=AppUpdate.InstallFiles.Length||
                AppUpdate.InstallFiles.Any(n=>!authenticatedHashes.ContainsKey(n)||!RecoveryHash(authenticatedHashes[n]))))
                throw new InvalidDataException("인증된 설치 버전 또는 파일 목록이 일치하지 않습니다.");
            var receipt=new AppInstallReceipt {schema=1,root=root,product=info.ProductName,
                version=info.FileVersion,files=new List<AppOwnedFile>()};
            foreach(string name in AppUpdate.InstallFiles)
            {
                var proof=AppUpdate.CaptureProductFile(OwnedPath(root,name));
                if(proof==null)throw new IOException("설치 파일이 없습니다: "+name);
                string actual=proof.hash;
                if(authenticatedHashes!=null&&actual!=authenticatedHashes[name])
                    throw new InvalidDataException("인증된 설치 파일이 변경되어 기록을 확정하지 않습니다: "+name);
                receipt.files.Add(new AppOwnedFile{name=name,sha256=authenticatedHashes==null?actual:authenticatedHashes[name]});
            }
            return receipt;
        }
        internal static void WriteReceipt(string root,IDictionary<string,string> authenticatedHashes=null,string authenticatedVersion=null,bool requireAbsent=false)
        {
            root=Full(root);NoLinks(root);
            var authenticated=authenticatedHashes==null?null:new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            var receipt=BuildReceipt(root,authenticated,authenticatedVersion);
            string receiptFile=Path.Combine(root,ReceiptName);
            NoLinks(receiptFile);
            AppUpdate.ProductFileProof prior=AppUpdate.CaptureProductFile(receiptFile);
            if(requireAbsent&&prior!=null)throw new IOException("신규 설치 중 다른 설치 기록이 생겼습니다. 기존 기록은 유지합니다.");
            if(prior!=null)
            {
                AppUpdate.ProductFileProof read;
                ReadReceiptSnapshot(root,out read);
                if(!AppUpdate.SameProductFile(read,prior))throw new IOException("설치 기록이 변경되었습니다.");
            }
            var bytes=new UTF8Encoding(false).GetBytes(Json.Serialize(receipt));
            AppUpdate.PublishProductBytes(receiptFile,bytes,prior,()=>{
                if(Json.Serialize(BuildReceipt(root,authenticated,authenticatedVersion))!=Json.Serialize(receipt))
                    throw new IOException("설치 파일이 기록 준비 중 변경되었습니다.");
            });
        }
        // The public 0.2.6.3 release had 67 owned files. Its updater
        // cannot extract the 84-file release. An explicitly selected
        // authenticated installer may migrate that exact legacy receipt.
        // Only the external installer can also remove this pinned legacy release.
        const string Public0263MainSha="9e4fad6c2b82851c3368d1566b878c6676371fe1040ddb31035a6dea2cac9ffe";
        const string Public0263NamesSha="c8666e7f0c53f29a2947cdcbf57a647a574ed446ebed5f4e9f940709a14c7785";
        internal sealed class InstallerReceiptApproval
        {
            internal string root;
            internal AppUpdate.ProductFileProof prior;
            internal AppUpdate.ProductFileProof legacyMain;
            internal HashSet<string> legacyNames;
        }
        internal static InstallerReceiptApproval ApproveInstallerReceipt(string root)
        {
            root=Full(root);CheckUpdateRoot(root);
            string path=Path.Combine(root,ReceiptName);
            AppUpdate.ProductFileProof prior;
            byte[] bytes=AppUpdate.ReadProductFile(path,1024*1024,out prior);
            var approval=new InstallerReceiptApproval{root=root,prior=prior};
            if(bytes==null)return approval;
            var r=Json.Deserialize<AppInstallReceipt>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            if(r!=null&&r.files!=null&&r.files.Count==AppUpdate.InstallFiles.Length)
            {
                ParseReceipt(root,bytes);return approval;
            }
            if(AppChannel.IsDevelopment||r==null||r.schema!=1||String.IsNullOrWhiteSpace(r.root)||
                !Same(r.root,root)||r.product!="CampaignHangar.release"||r.version!="0.2.6.3"||
                r.files==null||r.files.Count!=67||r.files.Any(x=>x==null||
                    !AppUpdate.InstallFiles.Contains(x.name,StringComparer.Ordinal)||!RecoveryHash(x.sha256))||
                r.files.Select(x=>x.name).Distinct(StringComparer.Ordinal).Count()!=67||
                BytesHash(Encoding.UTF8.GetBytes(String.Join("\n",r.files.Select(x=>x.name)
                    .OrderBy(n=>n,StringComparer.Ordinal))))!=Public0263NamesSha)
                throw new InvalidDataException("지원되는 이전 앱 설치 기록이 아닙니다. 기존 파일을 보존합니다.");
            var main=AppUpdate.CaptureProductFile(OwnedPath(root,"CampaignHangar.exe"));
            if(main==null||main.hash!=Public0263MainSha||
                r.files.Single(x=>x.name=="CampaignHangar.exe").sha256!=main.hash)
                throw new InvalidDataException("공개 0.2.6.3 설치 파일을 확인할 수 없습니다.");
            approval.legacyMain=main;
            approval.legacyNames=new HashSet<string>(r.files.Select(x=>x.name),StringComparer.Ordinal);
            return approval;
        }
        internal static void CommitInstallerReceipt(string root,string backup,
            IDictionary<string,string> authenticatedHashes,string authenticatedVersion,
            InstallerReceiptApproval approval)
        {
            root=Full(root);NoLinks(root);
            if(approval==null||!Same(root,approval.root))
                throw new InvalidDataException("설치 기록 승인 대상이 변경됐습니다.");
            string path=Path.Combine(root,ReceiptName);
            if(!AppUpdate.SameProductFile(AppUpdate.CaptureProductFile(path),approval.prior))
                throw new IOException("설치 전 승인한 기록이 변경되어 교체하지 않습니다.");
            if(approval.legacyMain!=null&&
                AppUpdate.Hash(Path.Combine(backup,"CampaignHangar.exe"))!=approval.legacyMain.hash)
                throw new IOException("이전 버전 실행 파일의 백업이 승인된 파일과 다릅니다.");
            var authenticated=new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            var next=BuildReceipt(root,authenticated,authenticatedVersion);
            if(approval.prior!=null)
                AppUpdate.CopyVerifiedNewFile(path,Path.Combine(backup,ReceiptName),
                    approval.prior.hash,approval.prior.identity);
            var bytes=new UTF8Encoding(false).GetBytes(Json.Serialize(next));
            AppUpdate.PublishProductBytes(path,bytes,approval.prior,()=>{
                if(Json.Serialize(BuildReceipt(root,authenticated,authenticatedVersion))!=Json.Serialize(next))
                    throw new IOException("설치 파일이 기록 준비 중 변경되었습니다.");
            });
        }
        // Stage the authenticated receipt with the FINAL directory identity.
        // A newly published directory therefore contains its receipt from the
        // first instant it becomes visible at the selected installation path.
        internal static string PrepareNewInstallReceipt(string staged,string target,
            IDictionary<string,string> authenticatedHashes,string authenticatedVersion)
        {
            if(authenticatedHashes==null)throw new InvalidDataException("인증된 설치 파일 확인값이 없습니다.");
            staged=Full(staged);target=Full(target);NoLinks(staged);NoLinks(target);
            var receipt=BuildReceipt(staged,authenticatedHashes,authenticatedVersion);
            receipt.root=target;
            var bytes=new UTF8Encoding(false).GetBytes(Json.Serialize(receipt));
            string path=Path.Combine(staged,ReceiptName);
            DurableWrite(path,bytes);
            string expected=BytesHash(bytes);
            if(HashOrAbsent(path)!=expected)throw new IOException("준비된 설치 기록의 확인값이 다릅니다.");
            return expected;
        }
        internal static void ValidateNewInstallReceipt(string directory,string expectedReceipt,
            IDictionary<string,string> authenticatedHashes,string authenticatedVersion)
        {
            BuildReceipt(directory,authenticatedHashes,authenticatedVersion);
            AppUpdate.RequireCurrentFile(Path.Combine(directory,ReceiptName),expectedReceipt);
        }
        internal static void RequireExactNewInstallTree(string root)
        {
            root=Full(root);NoLinks(root);
            var expected=new HashSet<string>(AppUpdate.InstallFiles.Select(n=>n.Replace('/',Path.DirectorySeparatorChar)),
                StringComparer.OrdinalIgnoreCase);
            expected.Add(ReceiptName);
            var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var name in expected)
                for(string parent=Path.GetDirectoryName(name);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                    folders.Add(parent);
            var pending=new Stack<string>();pending.Push(root);
            while(pending.Count>0)
            {
                foreach(string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    AppUpdate.RejectReparsePath(entry);
                    string rel=entry.Substring(root.Length+1);
                    if(Directory.Exists(entry))
                    {
                        if(!folders.Remove(rel))throw new IOException("준비 폴더에 허용되지 않은 디렉터리가 있습니다: "+rel);
                        pending.Push(entry);
                    }
                    else if(!expected.Remove(rel))throw new IOException("준비 폴더에 허용되지 않은 파일이 있습니다: "+rel);
                }
            }
            if(expected.Count!=0||folders.Count!=0)throw new IOException("준비된 신규 설치 파일 목록이 일치하지 않습니다.");
        }
        internal static string RegistryPath(string root)
        {
            byte[] value=Encoding.UTF8.GetBytes(Full(root).ToUpperInvariant());
            string hash;
            using(var sha=System.Security.Cryptography.SHA256.Create())
                hash=BitConverter.ToString(sha.ComputeHash(value)).Replace("-","").Substring(0,20);
            return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CampaignHangar."+AppChannel.Id+"."+hash;
        }
        internal static void Register(string root)
        {
            var receipt=ReadReceipt(root);
            using(var old=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
                if(old!=null&&!Same(Convert.ToString(old.GetValue("InstallLocation")),root))
                    throw new IOException("다른 설치본의 앱 제거 등록은 변경하지 않습니다.");
            using(var key=Registry.CurrentUser.CreateSubKey(RegistryPath(root)))
            {
                key.SetValue("DisplayName","커캠 격납고"+(AppChannel.IsDevelopment?" (개발판)":""));
                key.SetValue("DisplayVersion",receipt.version);
                key.SetValue("Publisher","커캠 격납고");
                key.SetValue("InstallLocation",Full(root));
                key.SetValue("DisplayIcon",Path.Combine(root,"CampaignHangar.exe"));
                key.SetValue("UninstallString","\""+Path.Combine(root,"CampaignHangarSetup.exe")+"\" --uninstall");
                key.SetValue("NoModify",1,RegistryValueKind.DWord);
                key.SetValue("NoRepair",1,RegistryValueKind.DWord);
            }
        }
        internal static void RequireAuthenticatedInstalledRelease(string root,
            IDictionary<string,string> authenticatedHashes,string authenticatedVersion)
        {
            if(authenticatedHashes==null)throw new InvalidDataException("인증된 설치 파일 확인값이 없습니다.");
            if(HasInterruptedUpdate(root))throw new IOException("중단된 업데이트를 먼저 복구해 주세요.");
            var expected=BuildReceipt(root,authenticatedHashes,authenticatedVersion);
            var actual=ReadReceipt(root);
            if(actual.version!=expected.version||expected.files.Any(f=>
                !actual.files.Any(a=>a.name==f.name&&a.sha256==f.sha256)))
                throw new InvalidDataException("인증된 설치 기록과 현재 설치 파일이 일치하지 않습니다.");
        }
        internal static void RefreshAfterUpdate(string root)
        {
            if(RetirementGuardExists(root))return;
            RefreshReceipt(root);
        }
        const string UpdatePendingName=".chu-pending";
        const string RetirementGuardName=".chu-retirement-pending";
        static string UpdatePending(string root)
        {
            root=Full(root);
            string first=Path.Combine(root,UpdatePendingName);
            if(!Directory.Exists(root))return first;
            AppUpdate.RejectReparsePath(root);
            var slots=new HashSet<string>(Directory.GetFileSystemEntries(root,UpdatePendingName+"*")
                .Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^\.chu-pending(?:\.[1-9][0-9]*)?$",RegexOptions.IgnoreCase)),
                StringComparer.OrdinalIgnoreCase);
            for(int i=0;;i++)
            {
                string path=i==0?first:first+"."+i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if(slots.Count==0)return path;
                if(!slots.Remove(path))throw InvalidUpdateRecovery();
                AppUpdate.RejectReparsePath(path);
                string marker=Path.Combine(path,"retirement-guard.json");
                AppUpdate.RejectReparsePath(marker);
                if(!File.Exists(marker))
                {
                    if(slots.Count!=0||Directory.Exists(marker))throw InvalidUpdateRecovery();
                    return path;
                }
                // Only a retired guard bound to this exact manifest can advance the slot.
                using(var guard=RecoveryDirectoryPin.OpenGuardFile(marker,true))
                using(var manifest=OpenRecoveryManifestAt(path))
                {
                    string sha,identity;
                    Guid id=ReadGuardBinding(guard,out sha,out identity);
                    if(ManifestHash(manifest)!=sha||RecoveryDirectoryPin.ManifestIdentity(manifest)!=identity)
                        throw InvalidUpdateRecovery();
                    manifest.Position=0;
                    using(var reader=new StreamReader(manifest,new UTF8Encoding(false,true)))
                    {
                        var record=Json.Deserialize<AppUpdateRecoveryRecord>(reader.ReadToEnd());
                        if(record==null||record.id!=id.ToString("N")||record.channel!=AppChannel.Id||
                            !String.Equals(record.root,root,StringComparison.OrdinalIgnoreCase))throw InvalidUpdateRecovery();
                    }
                }
            }
        }
        static string RetirementGuardPath(string root){return Path.Combine(Full(root),RetirementGuardName);}
        static bool RetirementGuardExists(string root)
        {
            string path=RetirementGuardPath(root);
            AppUpdate.RejectReparsePath(path);
            // A malformed, empty, or directory-shaped guard also means the
            // final verification cannot be trusted. Never auto-clear it.
            try{File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        static void RequireNoRetirementGuard(string root)
        {
            if(RetirementGuardExists(root))
                throw new IOException("업데이트 이력의 최종 확인이 중단되었습니다. 격납고를 일반 권한으로 다시 실행하여 안전 복구를 시도해 주세요. 보호 기록은 삭제하지 마세요.");
        }
        internal static bool HasInterruptedUpdate(string root)
        {
            RequireNoRetirementGuard(root);
            string pending=UpdatePending(root);
            AppUpdate.RejectReparsePath(pending);
            try{File.GetAttributes(pending);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        static void LogArchiveFailure(int code,string status)
        {
            try
            {
                string log=Path.Combine(Path.GetTempPath(),"CampaignHangar-archive-"+Guid.NewGuid().ToString("N")+".log");
                using(var file=new FileStream(log,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
                using(var writer=new StreamWriter(file))
                    writer.WriteLine("{0:o} pid={1} Windows={2} {3}",DateTime.UtcNow,Process.GetCurrentProcess().Id,code,status);
            }
            catch(Exception e){Trace.WriteLine(e.Message);}
        }
        sealed class ArchiveMoveFailure : IOException
        {
            internal ArchiveMoveFailure(string stage,int code)
                :base(stage+" 실패 (Windows "+code+"). 기존 기록과 백업을 유지합니다.\n"+
                    "설치 폴더를 사용하는 프로그램을 닫고 다시 시도하세요. 계속되면 이 오류 코드를 알려 주세요.",
                    new System.ComponentModel.Win32Exception(code)){}
        }
        static InvalidDataException InvalidUpdateRecovery()
        {return new InvalidDataException("업데이트 복구 기록 또는 파일 확인값이 다릅니다. 원본과 복구 기록을 보존합니다.");}
        static bool RecoveryHash(string s){return s!=null&&Regex.IsMatch(s,"^[a-f0-9]{64}$");}
        static string HashOrAbsent(string file)
        {
            AppUpdate.RejectReparsePath(file);
            if(Directory.Exists(file))throw InvalidUpdateRecovery();
            return File.Exists(file)?AppUpdate.Hash(file):null;
        }
        static string OldHash(AppUpdateRecoveryRecord r,string name)
        {string value;return r.oldFiles.TryGetValue(name,out value)?value:null;}
        static void DurableCopy(string source,string target,string hash)
        {
            AppUpdate.RejectReparsePath(source);AppUpdate.RejectReparsePath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {input.CopyTo(output);output.Flush(true);}
            if(AppUpdate.Hash(target)!=hash)throw InvalidUpdateRecovery();
        }
        static byte[] ReceiptBytes(string root,string version,Dictionary<string,string> hashes)
        {
            var r=new AppInstallReceipt{schema=1,root=root,product="CampaignHangar."+AppChannel.Id,
                version=version,files=AppUpdate.InstallFiles.Select(name=>new AppOwnedFile{name=name,sha256=hashes[name]}).ToList()};
            return new UTF8Encoding(false).GetBytes(Json.Serialize(r));
        }
        static string BytesHash(byte[] bytes)
        {
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static void DurableWrite(string file,byte[] bytes)
        {
            AppUpdate.RejectReparsePath(file);
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
        }
        static void CheckUpdateRoot(string root)
        {
            if(root.Length<4||Same(root,Path.GetPathRoot(root)))throw InvalidUpdateRecovery();
            AppUpdate.RejectReparsePath(root);
            if(!Directory.Exists(root))throw InvalidUpdateRecovery();
        }
        // Keep the recovery directory itself, and its ancestors, from being
        // substituted while the manifest is checked and restored. On Windows
        // the manifest must be closed before retiring its containing folder.
        // Rename the already opened directory object, never reopen its name
        // for the final rename. This does not make every child file immutable
        // after its own read handle is released.
        internal sealed class ProductParentPins:IDisposable
        {
            readonly List<KeyValuePair<string,SafeFileHandle>> pins=new List<KeyValuePair<string,SafeFileHandle>>();
            readonly RecoveryDirectoryPin recovery;
            internal ProductParentPins(string file,RecoveryDirectoryPin recovery=null)
            {
                this.recovery=recovery;
                try
                {
                    var parents=new Stack<string>();
                    for(string parent=Path.GetDirectoryName(Path.GetFullPath(file));!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                        parents.Push(parent);
                    while(parents.Count>0)
                    {
                        string parent=parents.Pop();
                        // A recovery already owns a DELETE-capable handle
                        // on the pending directory. Reuse that exact verified
                        // handle rather than opening a competing share mode.
                        if(recovery==null||!recovery.CoversDirectory(parent))
                            pins.Add(new KeyValuePair<string,SafeFileHandle>(parent,RecoveryDirectoryPin.Open(parent,false)));
                    }
                }
                catch{Dispose();throw;}
            }
            internal void Verify()
            {
                if(recovery!=null)recovery.VerifyPinnedDirectories();
                foreach(var pin in pins)RecoveryDirectoryPin.Verify(pin.Key,pin.Value);
            }
            public void Dispose()
            {
                for(int i=pins.Count-1;i>=0;i--)pins[i].Value.Dispose();
                pins.Clear();
            }
        }
        internal sealed class RecoveryDirectoryPin:IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            struct NativeInfo
            {
                public uint attributes;
                public System.Runtime.InteropServices.ComTypes.FILETIME creation,access,write;
                public uint volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
            static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
                uint disposition,uint flags,IntPtr template);
            [DllImport("kernel32.dll",SetLastError=true)]
            static extern bool GetFileInformationByHandle(SafeFileHandle handle,out NativeInfo info);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
            static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
            [DllImport("kernel32.dll",SetLastError=true)]
            static extern bool SetFileInformationByHandle(SafeFileHandle handle,int type,IntPtr buffer,uint size);
            readonly List<KeyValuePair<string,SafeFileHandle>> parents=new List<KeyValuePair<string,SafeFileHandle>>();
            readonly string pendingPath;
            string currentPath;
            SafeFileHandle pending;
            static IOException NativeFailure(string message)
            {return new IOException(message,new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));}
            static string Normal(string path)
            {
                if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path.Substring(8);
                else if(path.StartsWith(@"\\?\",StringComparison.OrdinalIgnoreCase))path=path.Substring(4);
                return Path.GetFullPath(path).TrimEnd('\\');
            }
            internal static void Verify(string path,SafeFileHandle handle)
            {
                NativeInfo info;
                if(!GetFileInformationByHandle(handle,out info))throw NativeFailure("복구 폴더 정보를 확인하지 못했습니다.");
                if((info.attributes&(uint)FileAttributes.Directory)==0||
                    (info.attributes&(uint)FileAttributes.ReparsePoint)!=0)throw InvalidUpdateRecovery();
                VerifyFinalPath(path,handle);
            }
            internal static void VerifyFinalPath(string path,SafeFileHandle handle)
            {
                var resolved=new StringBuilder(32768);
                uint length=GetFinalPathNameByHandleW(handle,resolved,(uint)resolved.Capacity,0);
                if(length==0||length>=resolved.Capacity)throw NativeFailure("복구 폴더의 실제 경로를 확인하지 못했습니다.");
                if(!String.Equals(Normal(path),Normal(resolved.ToString()),StringComparison.OrdinalIgnoreCase))
                    throw InvalidUpdateRecovery();
            }
            internal static string ManifestIdentity(FileStream stream)
            {
                NativeInfo info;
                if(!GetFileInformationByHandle(stream.SafeFileHandle,out info))
                    throw NativeFailure("복구 원장 파일 정보를 확인하지 못했습니다.");
                if((info.attributes&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))!=0||
                    info.links!=1||(info.indexHigh==0&&info.indexLow==0))throw InvalidUpdateRecovery();
                return info.volume.ToString("X8")+":"+info.indexHigh.ToString("X8")+info.indexLow.ToString("X8");
            }
            internal static string ProductFileIdentity(FileStream stream)
            {
                NativeInfo info;
                if(!GetFileInformationByHandle(stream.SafeFileHandle,out info))
                    throw NativeFailure("설치 파일의 식별 정보를 확인하지 못했습니다.");
                if((info.attributes&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))!=0||
                    info.links!=1||(info.indexHigh==0&&info.indexLow==0))
                    throw new IOException("연결 또는 다중 링크 설치 파일은 변경하지 않습니다.");
                return info.volume.ToString("X8")+":"+info.indexHigh.ToString("X8")+":"+info.indexLow.ToString("X8")+":"+
                    ((uint)info.creation.dwHighDateTime).ToString("X8")+":"+((uint)info.creation.dwLowDateTime).ToString("X8");
            }
            internal static SafeFileHandle Open(string path,bool retirement)
            {
                AppUpdate.RejectReparsePath(path);
                // FILE_LIST_DIRECTORY makes the handle participate in share
                // access checks. A metadata-only READ_ATTRIBUTES handle
                // can allow a concurrent rename even without SHARE_DELETE.
                // Only our own DELETE-capable handle may perform retirement.
                var handle=CreateFileW(path,retirement?0x10081u:0x81u,3u,IntPtr.Zero,3u,0x02200000u,IntPtr.Zero);
                try
                {
                    if(handle.IsInvalid)throw NativeFailure("복구 폴더를 고정하지 못했습니다.");
                    Verify(path,handle);
                    return handle;
                }
                catch{handle.Dispose();throw;}
            }
            // Open only. Match DeleteExactProductFile's access without changing
            // content or ACLs. Sharing errors are not permission failures.
            internal static bool RemovalAccessDenied(string path,bool exclusive)
            {
                AppUpdate.RejectReparsePath(path);
                using(var handle=CreateFileW(path,0x80010000u,exclusive?0u:7u,
                    IntPtr.Zero,3u,0x00200000u,IntPtr.Zero))
                {
                    if(!handle.IsInvalid)return false;
                    int code=Marshal.GetLastWin32Error();
                    if(code==5)return true;
                    if(!exclusive&&(code==32||code==33))return false;
                    throw new IOException("제거할 파일을 확인할 수 없습니다. 실행 중인 프로그램을 닫고 다시 시도하세요: "+
                        Path.GetFileName(path),new System.ComponentModel.Win32Exception(code));
                }
            }
            internal static void DeleteExactProductFile(string path,string expectedHash,string expectedIdentity)
            {
                if(String.IsNullOrEmpty(expectedHash)||String.IsNullOrEmpty(expectedIdentity))
                    throw new IOException("설치 파일의 삭제 증거가 없습니다.");
                using(var parents=new ProductParentPins(path))
                {
                    AppUpdate.RejectReparsePath(path);
                    var handle=CreateFileW(path,0x80010000u,0u,IntPtr.Zero,3u,0x08200000u,IntPtr.Zero);
                    if(handle.IsInvalid){var failure=NativeFailure("설치 파일의 독점 정리 권한을 확보하지 못했습니다.");handle.Dispose();throw failure;}
                    using(var stream=new FileStream(handle,FileAccess.Read))
                    {
                        VerifyFinalPath(path,stream.SafeFileHandle);
                        if(ProductFileIdentity(stream)!=expectedIdentity||AppUpdate.HashStream(stream)!=expectedHash)
                            throw new IOException("설치 파일이 변경되어 정리하지 않습니다: "+Path.GetFileName(path));
                        parents.Verify();
                        IntPtr info=Marshal.AllocHGlobal(1);
                        try
                        {
                            Marshal.WriteByte(info,1);
                            if(!SetFileInformationByHandle(stream.SafeFileHandle,4,info,1))
                                throw NativeFailure("검증한 설치 파일의 정리에 실패했습니다.");
                        }
                        finally{Marshal.FreeHGlobal(info);}
                    }
                }
            }
            // exFAT file IDs are directory-entry based. Follow both open handles
            // through the rename and record the final ID before releasing either.
            internal static string PublishExFat(string temporary,string target,string displaced,
                AppUpdate.ProductFileProof prepared,AppUpdate.ProductFileProof prior,Action<AppUpdate.ProductFileProof> record,out string savedId)
            {
                using(var next=OpenProductForMove(temporary,prepared))
                using(var old=prior==null?null:OpenProductForMove(target,prior))
                {
                    savedId=null;
                    bool saved=false,published=false;
                    try
                    {
                        if(old!=null)
                        {
                            RenameHandle(old.SafeFileHandle,displaced);
                            saved=true;
                            VerifyFinalPath(displaced,old.SafeFileHandle);
                            savedId=ProductFileIdentity(old);
                        }
                        RenameHandle(next.SafeFileHandle,target);
                        published=true;
                        VerifyFinalPath(target,next.SafeFileHandle);
                        next.Position=0;
                        if(AppUpdate.HashStream(next)!=prepared.hash)throw InvalidUpdateRecovery();
                        var live=new AppUpdate.ProductFileProof{hash=prepared.hash,identity=ProductFileIdentity(next)};
                        if(record!=null)record(live);
                        return live.identity;
                    }
                    catch(Exception failure)
                    {
                        try
                        {
                            if(published)
                            {
                                // The old staging name is no longer reserved. If it
                                // was reused, keep the uncommitted file separately.
                                try{RenameHandle(next.SafeFileHandle,temporary);}
                                catch(IOException move)
                                {
                                    var native=move.InnerException as System.ComponentModel.Win32Exception;
                                    if(native==null||(native.NativeErrorCode!=80&&native.NativeErrorCode!=183))throw;
                                    string retained=Path.Combine(Path.GetDirectoryName(target),
                                        ".chu-"+Guid.NewGuid().ToString("N")+".uncommitted");
                                    RenameHandle(next.SafeFileHandle,retained);
                                }
                            }
                            if(saved)
                            {
                                RenameHandle(old.SafeFileHandle,target);
                                VerifyFinalPath(target,old.SafeFileHandle);
                                old.Position=0;
                                if(AppUpdate.HashStream(old)!=prior.hash)throw InvalidUpdateRecovery();
                            }
                        }
                        catch(Exception restore)
                        {
                            throw new AggregateException("설치 파일 복원을 완료하지 못했습니다. 복구 기록과 백업을 보존합니다.",failure,restore);
                        }
                        throw;
                    }
                }
            }
            static FileStream OpenProductForMove(string path,AppUpdate.ProductFileProof proof)
            {
                var h=CreateFileW(path,0x80010000u,0u,IntPtr.Zero,3u,0x08200000u,IntPtr.Zero);
                if(h.IsInvalid){var e=NativeFailure("설치 파일 이동 권한을 확보하지 못했습니다.");h.Dispose();throw e;}
                FileStream stream=null;
                try
                {
                    stream=new FileStream(h,FileAccess.Read);
                    VerifyFinalPath(path,h);
                    if(ProductFileIdentity(stream)!=proof.identity||AppUpdate.HashStream(stream)!=proof.hash)
                        throw InvalidUpdateRecovery();
                    return stream;
                }
                catch{if(stream!=null)stream.Dispose();else h.Dispose();throw;}
            }
            internal static void MoveExactProductFile(string from,string to,string expectedHash,string expectedIdentity)
            {
                using(var sourceParents=new ProductParentPins(from))
                using(var targetParents=new ProductParentPins(to))
                {
                    AppUpdate.RejectReparsePath(from);AppUpdate.RejectReparsePath(to);
                    var handle=CreateFileW(from,0x80010000u,0u,IntPtr.Zero,3u,0x08200000u,IntPtr.Zero);
                    if(handle.IsInvalid){var failure=NativeFailure("설치 파일의 독점 이동 권한을 확보하지 못했습니다.");handle.Dispose();throw failure;}
                    using(var stream=new FileStream(handle,FileAccess.Read))
                    {
                        VerifyFinalPath(from,stream.SafeFileHandle);
                        if(ProductFileIdentity(stream)!=expectedIdentity||AppUpdate.HashStream(stream)!=expectedHash)
                            throw new IOException("설치 파일이 이동 전에 변경되었습니다.");
                        sourceParents.Verify();targetParents.Verify();
                        RenameHandle(stream.SafeFileHandle,to);
                        VerifyFinalPath(to,stream.SafeFileHandle);
                    }
                }
            }
            internal RecoveryDirectoryPin(string path):this(path,false){}
            internal RecoveryDirectoryPin(string path,bool allowRetired):this(path,allowRetired,false){}
            internal RecoveryDirectoryPin(string path,bool allowRetired,bool inspection)
            {
                currentPath=Path.GetFullPath(path);
                pendingPath=UpdatePending(Path.GetDirectoryName(currentPath));
                Guid retiredId;
                string name=Path.GetFileName(currentPath);
                if(!Same(currentPath,pendingPath)&&!(allowRetired&&name.StartsWith(".chu-h-",StringComparison.Ordinal)&&
                    Guid.TryParseExact(name.Substring(7),"N",out retiredId)))
                    throw InvalidUpdateRecovery();
                try
                {
                    var chain=new Stack<string>();
                    for(string p=Path.GetDirectoryName(pendingPath);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
                        chain.Push(p);
                    foreach(string p in chain)parents.Add(new KeyValuePair<string,SafeFileHandle>(p,Open(p,false)));
                    pending=Open(currentPath,!inspection);
                }
                catch{Dispose();throw;}
            }
            internal void MoveTo(string history)
            {
                history=Path.GetFullPath(history);
                Guid id;
                string name=Path.GetFileName(history);
                if(!Same(Path.GetDirectoryName(pendingPath),Path.GetDirectoryName(history))||
                    !name.StartsWith(".chu-h-",StringComparison.OrdinalIgnoreCase)||
                    !Guid.TryParseExact(name.Substring(7),"N",out id)||!Same(currentPath,pendingPath))throw InvalidUpdateRecovery();
                RenameTo(history);
            }
            internal bool CoversDirectory(string directory)
            {
                if(Same(directory,currentPath)){Verify(currentPath,pending);return true;}
                foreach(var parent in parents)
                    if(Same(directory,parent.Key)){Verify(parent.Key,parent.Value);return true;}
                return false;
            }
            internal void VerifyPinnedDirectories()
            {
                foreach(var parent in parents)Verify(parent.Key,parent.Value);
                Verify(currentPath,pending);
            }
            internal void RestorePending()
            {
                if(!Same(currentPath,pendingPath))RenameTo(pendingPath);
            }
            void RenameTo(string destination)
            {
                foreach(var parent in parents)Verify(parent.Key,parent.Value);
                Verify(currentPath,pending);
                RenameHandle(pending,destination,Same(destination,pendingPath)?"복구 폴더 원위치 이동":"복구 기록 폴더 보관");
                currentPath=destination;
                Verify(destination,pending);
            }
            static void RenameHandle(SafeFileHandle handle,string destination,string stage=null)
            {
                AppUpdate.RejectReparsePath(destination);
                // FileRenameInfo (3), ReplaceIfExists=false. All three
                // application executables are built for x64.
                if(IntPtr.Size!=8)throw new PlatformNotSupportedException("복구 폴더 이동은 x64에서 지원합니다.");
                byte[] bytes=Encoding.Unicode.GetBytes(destination);
                IntPtr buffer=Marshal.AllocHGlobal(20+bytes.Length+2);
                try
                {
                    for(int i=0;i<20;i++)Marshal.WriteByte(buffer,i,0);
                    Marshal.WriteInt32(buffer,16,bytes.Length);
                    Marshal.Copy(bytes,0,IntPtr.Add(buffer,20),bytes.Length);
                    Marshal.WriteInt16(buffer,20+bytes.Length,0);
                    if(!SetFileInformationByHandle(handle,3,buffer,(uint)(20+bytes.Length+2)))
                    {
                        int code=Marshal.GetLastWin32Error();
                        if(stage!=null)throw new ArchiveMoveFailure(stage,code);
                        throw new IOException("설치 파일 이동 실패 (Windows "+code+").",new System.ComponentModel.Win32Exception(code));
                    }
                }
                finally{Marshal.FreeHGlobal(buffer);}
            }
            internal FileStream CreateRetirementGuard(string history,string manifestSha,string manifestIdentity)
            {
                if(!Same(currentPath,pendingPath)||
                    !Same(Path.GetDirectoryName(pendingPath),Path.GetDirectoryName(history))||
                    !RecoveryHash(manifestSha))throw InvalidUpdateRecovery();
                foreach(var parent in parents)Verify(parent.Key,parent.Value);
                Verify(pendingPath,pending);
                string path=RetirementGuardPath(Path.GetDirectoryName(pendingPath));
                AppUpdate.RejectReparsePath(path);
                // CREATE_NEW, read/write/delete access, no write or delete
                // sharing. The guard is an owned audit file, never a cleanup
                // target. Keep it on every failure; only archive this exact
                // handle after the terminal state has been revalidated.
                var handle=CreateFileW(path,0xC0010000u,1u,IntPtr.Zero,1u,0x80200000u,IntPtr.Zero);
                FileStream stream=null;
                try
                {
                    if(handle.IsInvalid)throw NativeFailure("업데이트 최종 확인 기록을 만들지 못했습니다.");
                    stream=new FileStream(handle,FileAccess.ReadWrite);
                    ManifestIdentity(stream);
                    VerifyFinalPath(path,stream.SafeFileHandle);
                    byte[] data=new UTF8Encoding(false).GetBytes(Json.Serialize(new{
                        schema=1,channel=AppChannel.Id,history=Path.GetFileName(history),
                        manifestSha256=manifestSha,manifestIdentity=manifestIdentity,
                        createdUtc=DateTime.UtcNow.ToString("o")}));
                    stream.Write(data,0,data.Length);stream.Flush(true);
                    return stream;
                }
                catch{if(stream!=null)stream.Dispose();else handle.Dispose();throw;}
            }
            internal void ArchiveRetirementGuard(FileStream guard,string history)
            {
                if(!Same(currentPath,history))throw InvalidUpdateRecovery();
                foreach(var parent in parents)Verify(parent.Key,parent.Value);
                Verify(history,pending);
                ManifestIdentity(guard);
                VerifyFinalPath(RetirementGuardPath(Path.GetDirectoryName(pendingPath)),guard.SafeFileHandle);
                // Last successful action. A process stop before this rename
                // leaves the guard at the installation root, not a falsely
                // clean installation. No existing file can be overwritten.
                string destination=Path.Combine(history,"retirement-guard.json");
                for(int attempt=0;;attempt++)
                {
                    try
                    {
                        RenameHandle(guard.SafeFileHandle,destination,"최종 보호 기록 보관");
                        return;
                    }
                    catch(ArchiveMoveFailure e)
                    {
                        int code=((System.ComponentModel.Win32Exception)e.InnerException).NativeErrorCode;
                        if(code!=32||attempt==4)
                        {
                            LogArchiveFailure(code,"failed");
                            throw;
                        }
                        if(attempt==0)LogArchiveFailure(code,"retry");
                        System.Threading.Thread.Sleep(100<<attempt);
                        VerifyPinnedDirectories();
                        VerifyFinalPath(RetirementGuardPath(Path.GetDirectoryName(pendingPath)),guard.SafeFileHandle);
                    }
                }
            }
            internal static FileStream OpenRetirementGuard(string root,bool inspection=false)
            {return OpenGuardFile(RetirementGuardPath(root),inspection);}
            internal static FileStream OpenGuardFile(string path,bool inspection)
            {
                AppUpdate.RejectReparsePath(path);
                var handle=CreateFileW(path,inspection?0x80000000u:0x80010000u,1u,IntPtr.Zero,3u,0x00200000u,IntPtr.Zero);
                FileStream stream=null;
                try
                {
                    if(handle.IsInvalid)
                    {
                        var error=new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                        if(error.NativeErrorCode==32)
                            throw new RecoveryBusy("다른 프로그램이 업데이트 보호 기록을 사용 중입니다. (Windows 32)",error);
                        throw new IOException("업데이트 보호 기록을 읽을 수 없습니다.",error);
                    }
                    stream=new FileStream(handle,FileAccess.Read);
                    ManifestIdentity(stream);
                    VerifyFinalPath(path,stream.SafeFileHandle);
                    if(stream.Length<=0||stream.Length>4096)throw InvalidUpdateRecovery();
                    return stream;
                }
                catch{if(stream!=null)stream.Dispose();else handle.Dispose();throw;}
            }
            public void Dispose()
            {
                if(pending!=null){pending.Dispose();pending=null;}
                for(int i=parents.Count-1;i>=0;i--)parents[i].Value.Dispose();
                parents.Clear();
            }
        }
        static void CaptureRegistration(string root,AppUpdateRecoveryRecord r)
        {
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
            {
                r.registered=key!=null;
                if(key==null)return;
                r.location=key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                object value=key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(value==null)return;
                r.oldVersion=value as string;
                var kind=key.GetValueKind("DisplayVersion");
                if(r.oldVersion==null||(kind!=RegistryValueKind.String&&kind!=RegistryValueKind.ExpandString))
                    throw InvalidUpdateRecovery();
                r.oldVersionKind=(int)kind;
            }
        }
        static bool OwnedRegistration(AppUpdateRecoveryRecord r)
        {return r.registered&&!String.IsNullOrWhiteSpace(r.location)&&Path.IsPathRooted(r.location)&&Same(r.location,r.root);}
        // Publish the journal by renaming a fully written directory BEFORE
        // touching any installed file. Paths are derived from the install
        // root and the fixed allowlist; the journal never supplies a path.
        static AppUpdateRecoveryRecord PrepareInterruptedUpdate(string root,string staged,string backup,
            Dictionary<string,string> oldHashes,Dictionary<string,string> newHashes,string recoveryHelper,string authenticatedVersion,
            bool requireNewerInstalledVersion,Dictionary<string,string> oldIdentities,Dictionary<string,string> backupIdentities)
        {
            return PrepareInterruptedUpdateCore(root,staged,backup,oldHashes,newHashes,recoveryHelper,
                authenticatedVersion,requireNewerInstalledVersion,oldIdentities,backupIdentities,null);
        }
        static AppUpdateRecoveryRecord PrepareInterruptedUpdateCore(string root,string staged,string backup,
            Dictionary<string,string> oldHashes,Dictionary<string,string> newHashes,string recoveryHelper,string authenticatedVersion,
            bool requireNewerInstalledVersion,Dictionary<string,string> oldIdentities,Dictionary<string,string> backupIdentities,
            InstallerReceiptApproval installerApproval)
        {
            root=Full(root);CheckUpdateRoot(root);
            if(HasInterruptedUpdate(root))throw new IOException("먼저 중단된 앱 업데이트를 복구해 주세요.");
            var r=new AppUpdateRecoveryRecord{schema=2,id=Guid.NewGuid().ToString("N"),root=root,
                channel=AppChannel.Id,oldFiles=oldHashes,newFiles=newHashes,
                oldIdentities=new Dictionary<string,string>(oldIdentities,StringComparer.Ordinal),
                backupIdentities=new Dictionary<string,string>(StringComparer.Ordinal),
                newVersion=authenticatedVersion??FileVersionInfo.GetVersionInfo(Path.Combine(staged,"CampaignHangar.exe")).FileVersion,
                metadata=!File.Exists(Path.Combine(root,"campaign-compile.rsp"))};
            if(!oldHashes.ContainsKey("CampaignHangar.exe")||
                FileVersionInfo.GetVersionInfo(Path.Combine(backup,"CampaignHangar.exe")).ProductName!="CampaignHangar."+AppChannel.Id)
                throw InvalidUpdateRecovery();
            // Recheck the byte-exact previous executable before publishing
            // the recovery transaction. Replace also compares each live
            // target with the corresponding old hash before writing it.
            if(requireNewerInstalledVersion)
                AppUpdate.RequireNewerInstallVersion(Path.Combine(backup,"CampaignHangar.exe"),
                    authenticatedVersion,oldHashes["CampaignHangar.exe"]);
            if(installerApproval!=null)
            {
                if(!Same(root,installerApproval.root)||!AppUpdate.SameProductFile(
                    AppUpdate.CaptureProductFile(Path.Combine(root,ReceiptName)),installerApproval.prior))
                    throw InvalidUpdateRecovery();
                if(installerApproval.legacyMain!=null&&
                    (!AppUpdate.SameProductFile(AppUpdate.CaptureProductFile(OwnedPath(root,"CampaignHangar.exe")),
                        installerApproval.legacyMain)||
                    oldHashes.Keys.Any(n=>!installerApproval.legacyNames.Contains(n))))
                    throw new IOException("이전 설치본에 새 버전 전용 경로의 파일이 있습니다. 사용자 파일을 보존하고 설치를 중단합니다.");
                Version priorVersion,incoming;
                if(!Version.TryParse(FileVersionInfo.GetVersionInfo(Path.Combine(backup,"CampaignHangar.exe")).FileVersion,out priorVersion)||
                    !Version.TryParse(authenticatedVersion,out incoming)||incoming<priorVersion)
                    throw new InvalidDataException("현재 설치본보다 이전 버전은 설치하지 않습니다.");
            }
            string building=Path.Combine(root,".chu-p-"+r.id);
            AppUpdate.RejectReparsePath(building);
            if(Directory.Exists(building)||File.Exists(building))throw InvalidUpdateRecovery();
            Directory.CreateDirectory(building);
            foreach(string name in AppUpdate.InstallFiles)
            {
                string old=OldHash(r,name);
                AppUpdate.RequireCurrentFile(OwnedPath(root,name),old,old==null?null:oldIdentities[name]);
                if(old!=null)r.backupIdentities.Add(name,AppUpdate.CopyVerifiedNewFile(
                    OwnedPath(backup,name),OwnedPath(building,name),old,backupIdentities[name]));
            }
            if(r.metadata)
            {
                string receipt=Path.Combine(root,ReceiptName);
                var prior=AppUpdate.CaptureProductFile(receipt);
                r.oldReceipt=prior==null?null:prior.hash;
                if(prior!=null)
                {
                    if(installerApproval==null)
                    {
                        AppUpdate.ProductFileProof read;
                        ReadReceiptSnapshot(root,out read);
                        if(!AppUpdate.SameProductFile(prior,read))throw InvalidUpdateRecovery();
                    }
                    else if(!AppUpdate.SameProductFile(prior,installerApproval.prior))throw InvalidUpdateRecovery();
                    r.oldIdentities.Add(ReceiptName,prior.identity);
                    r.backupIdentities.Add(ReceiptName,AppUpdate.CopyVerifiedNewFile(receipt,
                        Path.Combine(building,ReceiptName),r.oldReceipt,prior.identity));
                }
                r.newReceipt=BytesHash(ReceiptBytes(root,r.newVersion,newHashes));
                CaptureRegistration(root,r);
            }
            if(recoveryHelper!=null)
            {
                AppUpdate.RejectReparsePath(recoveryHelper);
                if(FileVersionInfo.GetVersionInfo(recoveryHelper).ProductName!="CampaignHangar."+AppChannel.Id)
                    throw InvalidUpdateRecovery();
                var helper=AppUpdate.CaptureProductFile(recoveryHelper);
                if(helper==null)throw InvalidUpdateRecovery();
                r.helperSha256=helper.hash;
                r.backupIdentities.Add("recovery-helper.exe",AppUpdate.CopyVerifiedNewFile(recoveryHelper,
                    Path.Combine(building,"recovery-helper.exe"),helper.hash,helper.identity));
            }
            DurableWrite(Path.Combine(building,"manifest.json"),new UTF8Encoding(false).GetBytes(Json.Serialize(r)));
            Directory.Move(building,UpdatePending(root));
            return r;
        }
        static FileStream OpenUpdateRecoveryManifest(string root)
        {
            root=Full(root);CheckUpdateRoot(root);
            return OpenRecoveryManifestAt(UpdatePending(root));
        }
        static FileStream OpenRecoveryManifestAt(string directory)
        {
            string manifest=Path.Combine(directory,"manifest.json");
            AppUpdate.RejectReparsePath(manifest);
            // Keep this read handle open across the recovery operation.
            // No write/delete sharing: do not let another file or edited
            // journal become the receipt of work performed from this one.
            var stream=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                RecoveryDirectoryPin.VerifyFinalPath(manifest,stream.SafeFileHandle);
                RecoveryDirectoryPin.ManifestIdentity(stream);
                if(stream.Length<=0||stream.Length>1024*1024)throw InvalidUpdateRecovery();
                return stream;
            }
            catch{stream.Dispose();throw;}
        }
        static AppUpdateRecoveryRecord ReadUpdateRecovery(string root)
        {
            RequireNoRetirementGuard(root);
            using(var manifest=OpenUpdateRecoveryManifest(root))
                return ReadPinnedUpdateRecovery(root,manifest);
        }
        static string UpdateHash(AppUpdateRecoveryRecord r,string name,bool next)
        {
            if(name==ReceiptName)return next?r.newReceipt:r.oldReceipt;
            return next?r.newFiles[name]:OldHash(r,name);
        }
        static void RecordUpdatePhysicalProof(AppUpdateRecoveryRecord r,string name,string phase,
            AppUpdate.ProductFileProof proof,RecoveryDirectoryPin directory=null)
        {
            if(r==null||r.schema!=2||proof==null||
                (phase!="apply"&&phase!="rollback")||
                !RemovalIdentity(proof.identity)||proof.hash!=UpdateHash(r,name,phase=="apply"))
                throw InvalidUpdateRecovery();
            string file=Path.Combine(UpdatePending(r.root),"physical-"+Guid.NewGuid().ToString("N")+".json");
            byte[] bytes=new UTF8Encoding(false).GetBytes(Json.Serialize(new AppUpdatePhysicalProof{
                transaction=r.id,phase=phase,name=name,sha256=proof.hash,identity=proof.identity}));
            using(var parents=new ProductParentPins(file,directory))
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                RecoveryDirectoryPin.VerifyFinalPath(file,stream.SafeFileHandle);
                RecoveryDirectoryPin.ProductFileIdentity(stream);
                stream.Write(bytes,0,bytes.Length);stream.Flush(true);parents.Verify();
            }
        }
        static List<AppUpdatePhysicalProof> ReadUpdatePhysicalProofs(AppUpdateRecoveryRecord r,string pending,
            RecoveryDirectoryPin directory)
        {
            var records=new List<AppUpdatePhysicalProof>();
            if(r.schema!=2)return records;
            var allowed=new HashSet<string>(AppUpdate.InstallFiles,StringComparer.Ordinal);
            if(r.metadata)allowed.Add(ReceiptName);
            var names=new HashSet<string>(r.oldFiles.Keys,StringComparer.Ordinal);
            if(r.metadata&&r.oldReceipt!=null)names.Add(ReceiptName);
            if(r.oldIdentities==null||r.backupIdentities==null||!names.SetEquals(r.oldIdentities.Keys)||
                r.oldIdentities.Values.Any(x=>!RemovalIdentity(x)))throw InvalidUpdateRecovery();
            if(r.helperSha256!=null)names.Add("recovery-helper.exe");
            if(!names.SetEquals(r.backupIdentities.Keys)||r.backupIdentities.Values.Any(x=>!RemovalIdentity(x)))
                throw InvalidUpdateRecovery();
            foreach(string path in Directory.EnumerateFileSystemEntries(pending,"physical-*"))
            {
                Guid id;
                if(!Path.GetFileName(path).EndsWith(".json",StringComparison.Ordinal)||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).Substring("physical-".Length),"N",out id)||
                    records.Count>=8192)throw InvalidUpdateRecovery();
                AppUpdate.ProductFileProof fileProof;
                byte[] bytes=AppUpdate.ReadPinnedProductFile(path,4096,directory,out fileProof);
                if(bytes==null)throw InvalidUpdateRecovery();
                var row=Json.Deserialize<AppUpdatePhysicalProof>(new UTF8Encoding(false,true).GetString(bytes));
                if(row==null||row.transaction!=r.id||row.name==null||!allowed.Contains(row.name)||
                    (row.phase!="apply"&&row.phase!="rollback")||!RecoveryHash(row.sha256)||
                    row.sha256!=UpdateHash(r,row.name,row.phase=="apply")||!RemovalIdentity(row.identity))
                    throw InvalidUpdateRecovery();
                records.Add(row);
            }
            return records;
        }
        static void CheckUpdatePhysicalFile(AppUpdateRecoveryRecord r,string name,string pending,string live,
            List<AppUpdatePhysicalProof> records,RecoveryDirectoryPin directory)
        {
            string old=UpdateHash(r,name,false),next=UpdateHash(r,name,true);
            var current=AppUpdate.CaptureProductFile(live);
            var copy=AppUpdate.CapturePinnedProductFile(Path.Combine(pending,name),directory);
            string currentHash=current==null?null:current.hash;
            if((copy==null?null:copy.hash)!=old||(currentHash!=old&&currentHash!=next))
                throw InvalidUpdateRecovery();
            if(r.schema==2)
            {
                if(copy!=null&&copy.identity!=r.backupIdentities[name])throw InvalidUpdateRecovery();
                if(current!=null)
                {
                    string prior;
                    bool original=current.hash==old&&r.oldIdentities.TryGetValue(name,out prior)&&prior==current.identity;
                    if(!original&&!records.Any(row=>row.name==name&&
                        AppUpdate.SameProductFile(current,new AppUpdate.ProductFileProof{hash=row.sha256,identity=row.identity},true)))
                        throw InvalidUpdateRecovery();
                }
            }
            r.liveProofs.Add(name,current);r.backupProofs.Add(name,copy);
        }
        static AppUpdateRecoveryRecord ReadPinnedUpdateRecovery(string root,FileStream manifest,RecoveryDirectoryPin directory=null)
        {return ReadPinnedUpdateRecoveryAt(root,UpdatePending(root),manifest,directory);}
        static AppUpdateRecoveryRecord ReadPinnedUpdateRecoveryAt(string root,string pending,FileStream manifest,RecoveryDirectoryPin directory=null)
        {
            root=Full(root);CheckUpdateRoot(root);
            manifest.Position=0;
            string contents;
            using(var buffer=new MemoryStream())
            {
                AppUpdate.CopyBounded(manifest,buffer,1024*1024);
                contents=new UTF8Encoding(false,true).GetString(buffer.ToArray()).TrimStart('\uFEFF');
            }
            var r=Json.Deserialize<AppUpdateRecoveryRecord>(contents);
            Guid id;Version version;
            if(r==null||(r.schema!=1&&r.schema!=2)||!Guid.TryParseExact(r.id,"N",out id)||
                !String.Equals(r.root,root,StringComparison.OrdinalIgnoreCase)||r.channel!=AppChannel.Id||
                !Version.TryParse(r.newVersion,out version)||r.oldFiles==null||r.newFiles==null||
                r.newFiles.Count!=AppUpdate.InstallFiles.Length||
                !r.oldFiles.ContainsKey("CampaignHangar.exe")||
                r.oldFiles.Concat(r.newFiles).Any(x=>!AppUpdate.InstallFiles.Contains(x.Key,StringComparer.Ordinal)||!RecoveryHash(x.Value))||
                r.metadata==File.Exists(Path.Combine(root,"campaign-compile.rsp"))||
                (r.helperSha256!=null&&!RecoveryHash(r.helperSha256))||
                (r.metadata&&(!RecoveryHash(r.newReceipt)||(r.oldReceipt!=null&&!RecoveryHash(r.oldReceipt))||
                    r.newReceipt!=BytesHash(ReceiptBytes(root,r.newVersion,r.newFiles))))||
                (r.oldVersion!=null&&r.oldVersionKind!=(int)RegistryValueKind.String&&r.oldVersionKind!=(int)RegistryValueKind.ExpandString))
                throw InvalidUpdateRecovery();
            var records=ReadUpdatePhysicalProofs(r,pending,directory);
            r.liveProofs=new Dictionary<string,AppUpdate.ProductFileProof>(StringComparer.Ordinal);
            r.backupProofs=new Dictionary<string,AppUpdate.ProductFileProof>(StringComparer.Ordinal);
            var helperProof=AppUpdate.CapturePinnedProductFile(Path.Combine(pending,"recovery-helper.exe"),directory);
            if((helperProof==null?null:helperProof.hash)!=r.helperSha256||
                (r.schema==2&&helperProof!=null&&helperProof.identity!=r.backupIdentities["recovery-helper.exe"]))
                throw InvalidUpdateRecovery();
            foreach(string name in AppUpdate.InstallFiles)
                CheckUpdatePhysicalFile(r,name,pending,OwnedPath(root,name),records,directory);
            if(FileVersionInfo.GetVersionInfo(OwnedPath(pending,"CampaignHangar.exe")).ProductName!="CampaignHangar."+AppChannel.Id)
                throw InvalidUpdateRecovery();
            if(r.metadata)
            {
                CheckUpdatePhysicalFile(r,ReceiptName,pending,Path.Combine(root,ReceiptName),records,directory);
                using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
                {
                    if((key!=null)!=r.registered)throw InvalidUpdateRecovery();
                    if(key!=null)
                    {
                        object location=key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        object value=key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if(!Object.Equals(location,r.location)||
                            (!Object.Equals(value,r.oldVersion)&&!(OwnedRegistration(r)&&Object.Equals(value,r.newVersion))))
                            throw InvalidUpdateRecovery();
                    }
                }
            }
            return r;
        }
        static string ManifestHash(FileStream manifest)
        {
            manifest.Position=0;
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(manifest)).Replace("-","").ToLowerInvariant();
        }
        static bool NewRegistrationMatches(AppUpdateRecoveryRecord r)
        {
            if(!r.metadata||!r.registered)return true;
            if(!OwnedRegistration(r))return false;
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(r.root)))
                return key!=null&&Object.Equals(key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames),r.newVersion);
        }
        static void RestoreRegistration(AppUpdateRecoveryRecord r)
        {
            if(!r.metadata||!OwnedRegistration(r))return;
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(r.root),true))
            {
                if(key==null||!Object.Equals(key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames),r.location))
                    throw InvalidUpdateRecovery();
                object value=key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(Object.Equals(value,r.oldVersion))return;
                if(!Object.Equals(value,r.newVersion))throw InvalidUpdateRecovery();
                if(r.oldVersion==null)key.DeleteValue("DisplayVersion",false);
                else key.SetValue("DisplayVersion",r.oldVersion,(RegistryValueKind)r.oldVersionKind);
                key.Flush();
                if(!Object.Equals(key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames),r.oldVersion))
                    throw InvalidUpdateRecovery();
            }
        }
        static void RequireTerminalRecovery(string root,AppUpdateRecoveryRecord r,bool committed)
        {
            foreach(var entry in r.liveProofs)
            {
                string expected=UpdateHash(r,entry.Key,committed);
                var proof=entry.Value;
                if((proof==null?null:proof.hash)!=expected)throw InvalidUpdateRecovery();
                AppUpdate.RequireCurrentFile(Path.Combine(root,entry.Key),expected,proof==null?null:proof.identity);
            }
            if(committed&&!NewRegistrationMatches(r))
                throw InvalidUpdateRecovery();
            if(!committed&&r.metadata&&r.registered)
                using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
                    if(key==null||!Object.Equals(key.GetValue("DisplayVersion",null,
                        RegistryValueOptions.DoNotExpandEnvironmentNames),r.oldVersion))throw InvalidUpdateRecovery();
        }
        // Resume ONLY the final verification of an already terminal transaction.
        // Do not restore a mixed state or execute a journal-provided helper.
        internal static string RecoverRetirementGuard(string root)
        {
            return CheckRetirementGuard(root,false);
        }
        static string CheckRetirementGuard(string root,bool inspection)
        {
            return VerifyGuard(root,inspection,null);
        }
        static Guid ReadGuardBinding(FileStream guard,out string sha,out string identity)
        {
                Dictionary<string,object> g;
                using(var bytes=new MemoryStream())
                {
                    AppUpdate.CopyBounded(guard,bytes,4096);
                    try{g=Json.Deserialize<Dictionary<string,object>>(new UTF8Encoding(false,true).GetString(bytes.ToArray()));}
                    catch(ArgumentException){throw InvalidUpdateRecovery();}
                }
                var fields=new[]{"schema","channel","history","manifestSha256","manifestIdentity","createdUtc"};
                if(g==null||g.Count!=fields.Length||fields.Any(n=>!g.ContainsKey(n))||
                    !Object.Equals(g["schema"],1)||!Object.Equals(g["channel"],AppChannel.Id))
                    throw InvalidUpdateRecovery();
                string name=g["history"] as string;
                sha=g["manifestSha256"] as string;
                identity=g["manifestIdentity"] as string;
                Guid id;DateTimeOffset created;
                if(name==null||!name.StartsWith(".chu-h-",StringComparison.Ordinal)||
                    !Guid.TryParseExact(name.Substring(7),"N",out id)||!RecoveryHash(sha)||
                    identity==null||!Regex.IsMatch(identity,"^[A-F0-9]{8}:[A-F0-9]{16}$")||
                    !DateTimeOffset.TryParseExact(g["createdUtc"] as string,"o",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,out created))
                    throw InvalidUpdateRecovery();
                return id;
        }
        static string VerifyGuard(string root,bool inspection,Action<string> beforeArchive)
        {
            root=Full(root);CheckUpdateRoot(root);RequireClosed(root);
            using(var guard=RecoveryDirectoryPin.OpenRetirementGuard(root,inspection))
            {
                string sha,identity;
                Guid id=ReadGuardBinding(guard,out sha,out identity);
                string pending=UpdatePending(root),history=Path.Combine(root,".chu-h-"+id.ToString("N"));
                AppUpdate.RejectReparsePath(pending);AppUpdate.RejectReparsePath(history);
                bool hasPending=Directory.Exists(pending),hasHistory=Directory.Exists(history);
                if(hasPending==hasHistory||File.Exists(pending)||File.Exists(history))throw InvalidUpdateRecovery();
                string source=hasPending?pending:history;
                using(var directory=new RecoveryDirectoryPin(source,true,inspection))
                {
                    bool committed;
                    using(var manifest=OpenRecoveryManifestAt(source))
                    {
                        var record=ReadGuardedManifest(root,source,manifest,id,sha,identity,directory);
                        committed=AppUpdate.InstallFiles.All(n=>HashOrAbsent(OwnedPath(root,n))==record.newFiles[n])&&
                            (!record.metadata||HashOrAbsent(Path.Combine(root,ReceiptName))==record.newReceipt)&&NewRegistrationMatches(record);
                        RequireTerminalRecovery(root,record,committed);
                        if(File.Exists(Path.Combine(source,"retirement-guard.json"))||
                            Directory.Exists(Path.Combine(source,"retirement-guard.json")))throw InvalidUpdateRecovery();
                        // A diagnostic never renames anything. The normal
                        // startup must perform all validation again.
                        if(inspection)return committed?"committed":"rolled-back";
                        if(beforeArchive!=null)beforeArchive(source);
                        if(!hasPending)
                        {
                            directory.ArchiveRetirementGuard(guard,history);
                            return committed?"committed":"rolled-back";
                        }
                    }
                    history=RetireDirectory(directory,pending,history);
                    using(var manifest=OpenRecoveryManifestAt(history))
                    {
                        var record=ReadGuardedManifest(root,history,manifest,id,sha,identity,directory);
                        RequireTerminalRecovery(root,record,committed);
                        directory.ArchiveRetirementGuard(guard,history);
                    }
                    return committed?"committed":"rolled-back";
                }
            }
        }
        static string RetireDirectory(RecoveryDirectoryPin directory,string pending,string history)
        {
            try{directory.MoveTo(history);return history;}
            catch(ArchiveMoveFailure failure)
            {
                int code=((System.ComponentModel.Win32Exception)failure.InnerException).NativeErrorCode;
                if((code!=5&&code!=32)||Directory.Exists(history)||File.Exists(history))throw;
                directory.VerifyPinnedDirectories();
                // An open child can prevent a directory rename. Revalidate in place
                // before the final atomic guard move; never copy or delete a backup.
                return pending;
            }
        }
        static AppUpdateRecoveryRecord ReadGuardedManifest(string root,string source,FileStream manifest,
            Guid id,string sha,string identity,RecoveryDirectoryPin directory)
        {
            if(ManifestHash(manifest)!=sha||RecoveryDirectoryPin.ManifestIdentity(manifest)!=identity)
                throw InvalidUpdateRecovery();
            var record=ReadPinnedUpdateRecoveryAt(root,source,manifest,directory);
            if(record.id!=id.ToString("N"))throw InvalidUpdateRecovery();
            return record;
        }
        // Reentrant recovery: only the two known file states are accepted.
        // If all new files AND metadata committed, retain them; otherwise
        // restore the original set. A conflict leaves the journal in place.
        internal static string RecoverInterruptedUpdate(string root
            )
        {
            return RecoverInterruptedUpdateCore(root
                );
        }
        static string RecoverInterruptedUpdateCore(string root
            )
        {
            return RecoverInterruptedUpdateValidated(root,null
                );
        }
        static string RecoverInterruptedUpdateValidated(string root,Action<AppUpdateRecoveryRecord,FileStream> validate
            )
        {
            root=Full(root);
            if(!HasInterruptedUpdate(root))return "none";
            RequireClosed(root);
            string pending=UpdatePending(root);
            string history;
            string manifestSha,manifestIdentity;
            bool committed;
            using(var directory=new RecoveryDirectoryPin(pending))
            {
            using(var manifest=OpenUpdateRecoveryManifest(root))
            {
                var r=ReadPinnedUpdateRecovery(root,manifest,directory);
                if(validate!=null)validate(r,manifest);
                committed=AppUpdate.InstallFiles.All(n=>HashOrAbsent(OwnedPath(root,n))==r.newFiles[n])&&
                    (!r.metadata||HashOrAbsent(Path.Combine(root,ReceiptName))==r.newReceipt)&&NewRegistrationMatches(r);
                if(!committed)
                {
                    foreach(string name in AppUpdate.InstallFiles.Reverse())
                    {
                        string path=OwnedPath(root,name),old=OldHash(r,name);
                        var prior=r.liveProofs[name];
                        string current=prior==null?null:prior.hash;
                        AppUpdate.RequireCurrentFile(path,current,prior==null?null:prior.identity);
                        if(current==old)continue;
                        if(current!=r.newFiles[name])throw InvalidUpdateRecovery();
                        if(old==null)RecoveryDirectoryPin.DeleteExactProductFile(path,current,prior.identity);
                        else AppUpdate.ReplaceVerifiedFile(OwnedPath(pending,name),path,old,true,current,prior.identity,
                            sourceDirectoryPin:directory,expectedSourceIdentity:r.backupProofs[name].identity,
                            recordCandidate:r.schema==2?(Action<AppUpdate.ProductFileProof>)(proof=>
                                RecordUpdatePhysicalProof(r,name,"rollback",proof,directory)):null);
                        if(HashOrAbsent(path)!=old)throw InvalidUpdateRecovery();
                    }
                    if(r.metadata)
                    {
                        string receipt=Path.Combine(root,ReceiptName);
                        var prior=r.liveProofs[ReceiptName];
                        string current=prior==null?null:prior.hash;
                        AppUpdate.RequireCurrentFile(receipt,current,prior==null?null:prior.identity);
                        if(current!=r.oldReceipt)
                        {
                            if(current!=r.newReceipt)throw InvalidUpdateRecovery();
                            if(r.oldReceipt==null)RecoveryDirectoryPin.DeleteExactProductFile(receipt,current,prior.identity);
                            else AppUpdate.ReplaceVerifiedFile(Path.Combine(pending,ReceiptName),receipt,r.oldReceipt,true,current,prior.identity,
                                sourceDirectoryPin:directory,expectedSourceIdentity:r.backupProofs[ReceiptName].identity,
                                recordCandidate:r.schema==2?(Action<AppUpdate.ProductFileProof>)(proof=>
                                    RecordUpdatePhysicalProof(r,ReceiptName,"rollback",proof,directory)):null);
                        }
                        RestoreRegistration(r);
                    }
                }
                // Both terminal paths must be verified from the same locked
                // manifest, not from a newly opened pathname after restoration.
                var terminal=ReadPinnedUpdateRecovery(root,manifest,directory);
                RequireTerminalRecovery(root,terminal,committed);
                manifestSha=ManifestHash(manifest);
                manifestIdentity=RecoveryDirectoryPin.ManifestIdentity(manifest);
                history=Path.Combine(root,".chu-h-"+r.id);
                AppUpdate.RejectReparsePath(history);
                if(File.Exists(history)||Directory.Exists(history))throw InvalidUpdateRecovery();
            }
            // Release the child manifest first, but keep the original
            // directory and ancestor handles until the no-clobber rename.
            // Publish the durable guard BEFORE retiring the pending record.
            // A crash or failed restoration must not leave an apparently
            // clean installation simply because .chu-pending disappeared.
            using(var guard=directory.CreateRetirementGuard(history,manifestSha,manifestIdentity))
            {
            try
            {
                history=RetireDirectory(directory,pending,history);
                // Do not report success merely because the directory rename
                // succeeded. Reopen the history under the still-pinned
                // directory, compare the exact manifest bytes, then verify
                // the full previous-file backup and terminal installed state.
                using(var retired=OpenRecoveryManifestAt(history))
                {
                    if(ManifestHash(retired)!=manifestSha||
                        RecoveryDirectoryPin.ManifestIdentity(retired)!=manifestIdentity)throw InvalidUpdateRecovery();
                    var record=ReadPinnedUpdateRecoveryAt(root,history,retired,directory);
                    RequireTerminalRecovery(root,record,committed);
                    directory.ArchiveRetirementGuard(guard,history);
                }
            }
            catch(Exception failure)
            {
                // No clobber: keep the same directory pending for review
                // whenever possible. If it cannot be moved back, retain the
                // history and surface the failure, never overwrite another
                // pending record or silently return success.
                try{directory.RestorePending();}
                catch(Exception restore){throw new AggregateException("복구 이력 재검증에 실패했습니다. 기존 기록을 보존합니다.",failure,restore);}
                throw;
            }
            }
            }
            return committed?"committed":"rolled-back";
        }
        internal static void ReplaceWithRecovery(string staged,string root,string backup,string recoveryHelper
            ,IDictionary<string,string> authenticatedHashes=null,string authenticatedVersion=null,
            bool requireNewerInstalledVersion=false
            )
        {
            ReplaceWithRecoveryCore(staged,root,backup,recoveryHelper
                ,authenticatedHashes,authenticatedVersion,requireNewerInstalledVersion,null);
        }
        // The installer supports an explicitly selected same-version repair,
        // not an automatic downgrade. Reuse the durable update journal,
        // including the old receipt and physical file identity proofs.
        internal static void ReplaceWithInstallerRecovery(string staged,string root,string backup,
            IDictionary<string,string> authenticatedHashes,string authenticatedVersion,
            InstallerReceiptApproval approval
            )
        {
            if(approval==null||authenticatedHashes==null)throw InvalidUpdateRecovery();
            if(File.Exists(Path.Combine(root,"campaign-compile.rsp")))
                throw new IOException("개발 소스 폴더에는 설치하지 않습니다.");
            ReplaceWithRecoveryCore(staged,root,backup,Path.Combine(staged,"CampaignHangarUpdater.exe")
                ,authenticatedHashes,authenticatedVersion,false,approval);
        }
        internal static bool InstallerRecoveryPending(string root)
        {
            return RetirementGuardExists(root)||HasInterruptedUpdate(root);
        }
        static void ReplaceWithRecoveryCore(string staged,string root,string backup,string recoveryHelper
            ,IDictionary<string,string> authenticatedHashes,string authenticatedVersion,
            bool requireNewerInstalledVersion,InstallerReceiptApproval installerApproval)
        {
#if !DEVELOPMENT
            // Release recovery entry must never relax the upgrade boundary.
            if(installerApproval==null)requireNewerInstalledVersion=true;
#endif
            var authenticated=authenticatedHashes==null?null:new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            Version signedVersion;
            if(authenticated!=null&&(!Version.TryParse(authenticatedVersion,out signedVersion)||
                signedVersion.ToString()!=authenticatedVersion))
                throw new InvalidDataException("인증된 업데이트 버전이 올바르지 않습니다.");
            RequireClosed(root);
            if(HasInterruptedUpdate(root))throw new IOException("먼저 중단된 앱 업데이트를 복구해 주세요.");
            if(requireNewerInstalledVersion)
            {
                if(authenticated==null)throw new InvalidDataException("인증된 업데이트 파일 확인값이 없습니다.");
                AppUpdate.RequireNewerInstallVersion(Path.Combine(root,"CampaignHangar.exe"),authenticatedVersion);
            }
            AppUpdateRecoveryRecord pendingRecord=null;
            try
            {
                AppUpdate.Replace(staged,root,backup,
                    commit:saved=>{
                        CommitUpdateReceiptCore(root,saved
                            ,authenticatedHashes:authenticated,authenticatedVersion:authenticatedVersion,
                            requirePrior:prior=>{
                                string identity;
                                pendingRecord.oldIdentities.TryGetValue(ReceiptName,out identity);
                                if((prior==null?null:prior.hash)!=pendingRecord.oldReceipt||
                                    (prior==null?null:prior.identity)!=identity)throw InvalidUpdateRecovery();
                            },
                            beforePublish:proof=>RecordUpdatePhysicalProof(pendingRecord,ReceiptName,"apply",proof),
                            beforeRestore:proof=>RecordUpdatePhysicalProof(pendingRecord,ReceiptName,"rollback",proof),
                            installerApproval:installerApproval
                            );
                    },
                    prepareProof:(saved,oldHashes,newHashes,oldIds,backupIds)=>
                        pendingRecord=PrepareInterruptedUpdateCore(root,staged,saved,oldHashes,newHashes,recoveryHelper,
                            authenticatedVersion,requireNewerInstalledVersion,oldIds,backupIds,installerApproval),
                    authenticatedHashes:authenticated,
                    recordCandidate:(name,hash,identity)=>RecordUpdatePhysicalProof(pendingRecord,name,"apply",
                        new AppUpdate.ProductFileProof{hash=hash,identity=identity}));
            }
            catch(Exception failure)
            {
                try {if(HasInterruptedUpdate(root))RecoverInterruptedUpdate(root);}
                catch(Exception recovery){throw new AggregateException("업데이트 복구가 보류되었습니다. 복구 기록을 보존합니다.",failure,recovery);}
                throw;
            }
            try
            {
                if(RecoverInterruptedUpdate(root)!="committed")
                    throw new IOException("업데이트 확정 상태가 일치하지 않습니다.");
            }
            catch(ArchiveMoveFailure e)
            {
                // Reopen the surviving guard and verify its bound journal, backups,
                // installed files, receipt and registration after all pins close.
                if(((System.ComponentModel.Win32Exception)e.InnerException).NativeErrorCode!=32||
                    !RetirementGuardExists(root)||VerifyGuard(root,true,null)!="committed")throw;
                LogArchiveFailure(32,"deferred until startup");
            }
        }
        // Both normal entry points must stop before loading a possibly mixed
        // installation. The helper is copied out so it can restore its own
        // installed executable after the requesting process exits.
        internal static string InspectInterruptedUpdate(string root)
        {
            root=Full(root);CheckUpdateRoot(root);
            if(!RetirementGuardExists(root)&&!HasInterruptedUpdate(root))return null;
            if(AppPrivilegePolicy.IsPrivileged)
                return "중단된 업데이트 기록이 있습니다. 진단과 복구는 관리자 권한이 아닌 일반 권한에서 진행해 주세요. 기록을 삭제하지 마세요.";
            using(var gate=new System.Threading.Mutex(false,"Local\\CampaignHangarPreview"))
            {
                bool acquired=false;
                try
                {
                    try{acquired=gate.WaitOne(0);}
                    catch(System.Threading.AbandonedMutexException){acquired=true;}
                    if(!acquired)
                        return "중단된 업데이트 기록이 있습니다. 다른 격납고 작업이 실행 중이므로 복구 가능 여부 검사를 보류했습니다. 모든 격납고와 업데이트 창을 정상 종료한 뒤 다시 검사하세요. 보호 기록은 유지됩니다.";
                    RequireClosed(root);
                    if(RetirementGuardExists(root))
                    {
                        string state=CheckRetirementGuard(root,true);
                        return (state=="committed"?"업데이트 설치 완료 상태":"이전 버전 복구 완료 상태")+
                            "와 보호 기록이 일치합니다. 아직 기록을 이동하지 않았습니다. 일반 권한으로 실행하면 다시 검증하며, 이전에 복구를 시도했다면 승인을 요청합니다.";
                    }
                    if(!HasInterruptedUpdate(root))return null;
                    var record=ReadUpdateRecovery(root);
                    var selected=SelectRecoveryWorker(root,record);
                    if(selected.owned)
                        return "이전 복구 도구의 승인 방식이 오래되었습니다. 설치 기록과 일치하는 새 복구 도구가 확인되었습니다. 일반 권한으로 실행하고 '확인 후 복구'를 선택하면 다시 검증하여 복구합니다. 진단 중 파일을 변경하지 않았습니다.";
                    return "중단된 업데이트의 복구 기록과 이전 파일을 확인했습니다. 격납고를 일반 권한으로 실행하여 안전 복구를 진행하세요. 이번 진단에서는 파일을 변경하지 않았습니다.";
                }
                finally{if(acquired)gate.ReleaseMutex();}
            }
        }
        sealed class PreviousRepair : IOException
        {
            internal PreviousRepair():base("이 업데이트의 복구를 이미 시도했습니다. 자동 복구를 반복하지 않습니다."){}
        }
        sealed class RecoveryBusy : IOException
        {
            internal RecoveryBusy(string reason,Exception cause=null):base(reason,cause){}
        }
        sealed class LegacyRepair : IOException
        {
            internal readonly string context,workerHash;
            internal LegacyRepair(string context,string workerHash):base("이전 복구 도구는 현재 승인 절차를 지원하지 않습니다. 설치 기록과 일치하는 새 복구 도구를 사용할 수 있습니다.")
            {this.context=context;this.workerHash=workerHash;}
        }
        internal static bool ReserveRepair(string marker)
        {
            AppUpdate.RejectReparsePath(marker);
            try{DurableWrite(marker,new byte[]{1});return true;}
            catch(IOException error)
            {
                int code=error.HResult&65535;
                if(code!=80&&code!=183)throw;
                using(var input=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read))
                    if(input.Length!=1||input.ReadByte()!=1)
                        throw new InvalidDataException("이전 복구 시도 기록을 확인할 수 없어 중단했습니다.");
                return false;
            }
        }
        // The marker stays with the transaction, including after the directory rename.
        static void ReserveStartupRepair(string source,bool manual)
        {
            if(!ReserveRepair(Path.Combine(source,"startup-repair.attempt"))&&!manual)throw new PreviousRepair();
        }
        // Recovery also runs in the independently launched updater/setup.
        // Keep this native design self-contained: no WebView, theme files,
        // installed artwork, or reads of the user's application profile.
        internal static bool RecoveryChoice(string title,string detail,string action)
        {
            var background=Color.FromArgb(14,20,32);
            var panel=Color.FromArgb(24,35,51);
            var foreground=Color.FromArgb(237,243,251);
            var muted=Color.FromArgb(162,185,208);
            var accent=Color.FromArgb(83,211,223);
            var border=Color.FromArgb(60,83,105);
            bool highContrast=SystemInformation.HighContrast;
            if(highContrast){background=SystemColors.Window;panel=SystemColors.Window;foreground=SystemColors.WindowText;
                muted=SystemColors.WindowText;accent=SystemColors.Highlight;border=SystemColors.WindowText;}
            string message=(detail??String.Empty).Replace("\r\n","\n").Replace("\n","\r\n");
            using(var font=new Font(SystemFonts.MessageBoxFont.FontFamily,10.5f))
            using(var headingFont=new Font(font.FontFamily,15f,FontStyle.Bold))
            using(var captionFont=new Font(font.FontFamily,9f,FontStyle.Bold))
            using(var form=new Form{Text=title,StartPosition=FormStartPosition.CenterScreen,Font=font,
                BackColor=background,ForeColor=foreground,FormBorderStyle=FormBorderStyle.FixedDialog,
                MinimizeBox=false,MaximizeBox=false,AutoScaleMode=AutoScaleMode.Dpi})
            {
                const int width=620;
                var measured=TextRenderer.MeasureText(message,font,new Size(width-84,Int32.MaxValue),
                    TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix);
                int bodyHeight=Math.Max(66,Math.Min(326,measured.Height+28));
                form.ClientSize=new Size(width,bodyHeight+150);
                var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,
                    Padding=new Padding(22,15,22,14),BackColor=background};
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute,25));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute,39));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute,58));
                var caption=new Label{Text="CAMPAIGN HANGAR  /  RECOVERY",Dock=DockStyle.Fill,
                    Font=captionFont,ForeColor=muted,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,Margin=new Padding(0)};
                var heading=new Label{Text=title,Dock=DockStyle.Fill,Font=headingFont,ForeColor=foreground,
                    TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,Margin=new Padding(0,0,0,8)};
                var text=new TextBox{Multiline=true,ReadOnly=true,WordWrap=true,
                    ScrollBars=measured.Height+28>bodyHeight?ScrollBars.Vertical:ScrollBars.None,
                    Dock=DockStyle.Fill,Text=message,BackColor=panel,ForeColor=foreground,
                    BorderStyle=BorderStyle.FixedSingle,Margin=new Padding(0),AccessibleName="복구 안내 및 진단 내용",TabIndex=0};
                var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,
                    WrapContents=false,Padding=new Padding(0,12,0,0),Margin=new Padding(0),TabIndex=1};
                Func<string,bool,int,Button> makeButton=(label,primary,tab)=>{
                    var button=new Button{Text=label,UseMnemonic=false,AutoSize=true,MinimumSize=new Size(88,38),
                        Margin=new Padding(8,0,0,0),Padding=new Padding(12,0,12,0),TabIndex=tab,
                        FlatStyle=highContrast?FlatStyle.System:FlatStyle.Flat,UseVisualStyleBackColor=highContrast,
                        BackColor=primary?accent:panel,ForeColor=primary?(highContrast?SystemColors.HighlightText:background):foreground};
                    button.FlatAppearance.BorderColor=primary?accent:border;
                    button.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(135,233,241):Color.FromArgb(43,60,80);
                    return button;
                };
                var close=makeButton("닫기",false,2);close.DialogResult=DialogResult.Cancel;
                var copy=makeButton("진단 내용 복사",false,1);
                copy.Click+=delegate{
                    try{Clipboard.SetText(text.Text);copy.Text="복사했습니다";}
                    catch(Exception){text.Focus();text.SelectAll();copy.Text="Ctrl+C로 복사하세요";}
                };
                bar.Controls.Add(close);bar.Controls.Add(copy);
                if(action!=null){var approve=makeButton(action,true,0);approve.DialogResult=DialogResult.OK;bar.Controls.Add(approve);}
                layout.Controls.Add(caption,0,0);layout.Controls.Add(heading,0,1);layout.Controls.Add(text,0,2);layout.Controls.Add(bar,0,3);
                form.Controls.Add(layout);form.CancelButton=close;
                // The safe default remains Close, including for keyboard users.
                // Do not assign an implicit AcceptButton for repair approval.
                form.Shown+=delegate{close.Select();};
                form.ActiveControl=close;
                return form.ShowDialog()==DialogResult.OK;
            }
        }
        internal static string SafeModeReport(string root)
        {
            var report=new StringBuilder("안전 모드 · 읽기 전용\r\n앱을 다시 시작하거나 파일을 변경하지 않습니다.\r\n");
            try
            {
                root=Full(root);CheckUpdateRoot(root);
                report.AppendLine("채널: "+AppChannel.Id);
                foreach(string name in new[]{"CampaignHangar.exe","CampaignHangarSetup.exe","CampaignHangarUpdater.exe"})
                {
                    string path=Path.Combine(root,name);
                    AppUpdate.RejectReparsePath(path);
                    report.AppendLine(name+": "+(File.Exists(path)?FileVersionInfo.GetVersionInfo(path).FileVersion:"파일을 확인할 수 없음"));
                }
                report.AppendLine(InspectInterruptedUpdate(root)??"중단된 앱 업데이트 기록이 없습니다.");
            }
            catch(Exception error){report.AppendLine("확인 중단: "+error.Message);}
            return report.AppendLine("공유 전 개인 경로를 확인하세요. 보호 기록과 백업은 삭제하지 마세요.").ToString();
        }
        internal static void ShowSafeMode(string root)
        {RecoveryChoice("격납고 안전 모드",SafeModeReport(root),null);}
        internal static bool? StartWithRecoveryChoice(string root)
        {
            try
            {
                return StartOrWait(root,false);
            }
            catch(LegacyRepair legacy)
            {
                if(!RecoveryChoice("업데이트 복구 도구 확인",legacy.Message+
                    "\n\n기존 백업과 보호 기록은 그대로 보존하며, 확인된 새 복구 도구로 설치 상태를 다시 검사합니다. 닫으면 아무것도 변경하지 않습니다.","확인 후 복구"))return null;
                return StartOrWait(root,true,legacy);
            }
            catch(PreviousRepair error)
            {
                if(!RecoveryChoice("업데이트 복구가 중단됐습니다",error.Message+
                    "\n\n복구 기록과 백업을 다시 확인한 뒤 설치가 끝났으면 보호 기록을 보관합니다. 설치가 덜 끝났으면 이전 버전으로 복구합니다."+
                    "\n닫으면 현재 상태를 유지합니다.","확인 후 복구"))return null;
                return StartOrWait(root,true);
            }
        }
        static bool? StartOrWait(string root,bool manual,LegacyRepair legacy=null)
        {
            try{return TryStartupRecovery(root,manual,legacy);}
            catch(RecoveryBusy busy)
            {
                if(!RecoveryChoice("업데이트 복구 대기",busy.Message+
                    "\n작업이 끝난 뒤 다시 시도하세요. 보호 기록은 삭제하지 마세요.","다시 시도"))return null;
                return TryStartupRecovery(root,manual,legacy);
            }
        }
        internal static bool StartInterruptedUpdateRecovery(string root)
        {return TryStartupRecovery(root,false);}
        // A terminal update may have stopped between the two history renames.
        // Recheck the pinned manifest, backup, receipt and every installed file.
        // Never run an update helper or clear a nonterminal record in this path.
        internal static bool NeedsFinalVerification(string root)
        {return RetirementGuardExists(root);}
        internal static void FinishForMaintenance(string root)
        {
            if(!RetirementGuardExists(root))return;
            TryStartupRecovery(root,true,null,true);
            if(InstallerRecoveryPending(root))throw InvalidUpdateRecovery();
        }
        static bool TryStartupRecovery(string root,bool manual,LegacyRepair legacy=null,bool terminalOnly=false)
        {
            root=Full(root);
            if(legacy!=null&&(RetirementGuardExists(root)||!HasInterruptedUpdate(root)))throw InvalidUpdateRecovery();
            if(!RetirementGuardExists(root)&&!HasInterruptedUpdate(root))return false;
            using(var gate=new System.Threading.Mutex(false,"Local\\CampaignHangarPreview"))
            {
                bool acquired=false;
                try
                {
                    try{acquired=gate.WaitOne(0);}
                    catch(System.Threading.AbandonedMutexException){acquired=true;}
                    if(!acquired)throw new RecoveryBusy("다른 격납고가 실행 중입니다.");
                    CheckUpdateRoot(root);
                    // Recovery workers run outside the installation and may still be
                    // waiting for their parent even after a missed ready signal.
                    var workers=Process.GetProcessesByName("CampaignHangarUpdater");
                    try
                    {
                        using(var self=Process.GetCurrentProcess())
                            if(workers.Any(worker=>worker.Id!=self.Id))
                                throw new RecoveryBusy("업데이트 도구가 아직 실행 중입니다.");
                    }
                    finally{foreach(var worker in workers)worker.Dispose();}
                    if(!RetirementGuardExists(root))
                    {
                        if(terminalOnly)return false;
                        return StartPendingRecovery(root,manual,legacy);
                    }
                    if(terminalOnly){VerifyGuard(root,false,null);return false;}
                    if(legacy!=null)throw InvalidUpdateRecovery();
                    string result;
                    try{result=VerifyGuard(root,false,source=>ReserveStartupRepair(source,manual));}
                    catch(ArchiveMoveFailure failure)
                    {
                        // Only startup can defer archival. Reopen the surviving guard after the failed move.
                        var error=(System.ComponentModel.Win32Exception)failure.InnerException;
                        if(error.NativeErrorCode!=32)throw;
                        if(VerifyGuard(root,true,null)!="committed")
                            throw new RecoveryBusy("업데이트 보호 기록을 사용 중이라 보관하지 못했습니다. (Windows 32)",error);
                        Trace.WriteLine(failure.Message);
                        return false;
                    }
                    Trace.WriteLine("업데이트 보호 기록 검증 및 보관 완료: "+result);
                    if(HasInterruptedUpdate(root))throw InvalidUpdateRecovery();
                    return false;
                }
                finally{if(acquired)gate.ReleaseMutex();}
            }
        }
        static bool StartPendingRecovery(string root,bool manual,LegacyRepair legacy)
        {
            if(!HasInterruptedUpdate(root))
            {
                if(legacy!=null)throw InvalidUpdateRecovery();
                return false;
            }
            RequireClosed(root);
            string workspace=Path.Combine(Path.GetTempPath(),"hangar-update-recovery-"+Guid.NewGuid().ToString("N"));
            string helper=Path.Combine(workspace,"CampaignHangarUpdater.exe");
            string context;
            using(var pin=new RecoveryDirectoryPin(UpdatePending(root)))
            using(var manifest=OpenUpdateRecoveryManifest(root))
            {
                var record=ReadPinnedUpdateRecovery(root,manifest,pin);
                var selected=SelectRecoveryWorker(root,record);
                context=RecoveryContext(manifest);
                // The choice applies to the exact journal and worker observed
                // before consent. An old helper is never launched or replaced.
                if(legacy!=null&&(!selected.owned||legacy.context!=context||legacy.workerHash!=selected.hash))
                    throw InvalidUpdateRecovery();
                if(selected.owned&&legacy==null)throw new LegacyRepair(context,selected.hash);
                ReserveStartupRepair(UpdatePending(root),manual);
                Directory.CreateDirectory(workspace);
                DurableCopy(selected.path,helper,selected.hash);
            }
            ProcessStartInfo launch;
            using(var parent=Process.GetCurrentProcess())
                launch=new ProcessStartInfo(helper,RecoveryWorkerCommand+" \""+root+"\" "+
                    parent.Id+" "+parent.StartTime.ToUniversalTime().Ticks){UseShellExecute=false,WorkingDirectory=workspace};
            string approval=Guid.NewGuid().ToString("N");
            launch.EnvironmentVariables[RecoveryApprovalVariable]=approval;
            launch.EnvironmentVariables[RecoveryContextVariable]=context;
            using(var worker=Process.Start(launch))
            {
                if(worker==null)throw new IOException("업데이트 복구 도구를 시작하지 못했습니다.");
                for(int i=0;i<100;i++)
                {
                    if(worker.HasExited)break;
                    if(RecoverySignalMatches(Path.Combine(workspace,"ready"),approval))
                    {
                        DurableWrite(Path.Combine(workspace,"approved"),Encoding.ASCII.GetBytes(approval));
                        return true;
                    }
                    System.Threading.Thread.Sleep(100);
                }
            }
            throw new IOException("업데이트 복구 도구의 시작을 확인하지 못해 승인을 전달하지 않았습니다. 복구 기록을 삭제하지 마세요.");
        }
        internal const string RecoveryWorkerCommand="--recover-approved-v1";
        internal const string RecoveryWorkerProtocol="CampaignHangar/RecoveryParentAcknowledgement/v1";
        internal const string RecoveryOwnedWorkerProtocol="CampaignHangar/RecoveryParentAcknowledgement/v2";
        internal const string RecoveryApprovalVariable="CAMPAIGN_HANGAR_RECOVERY_ACK";
        internal const string RecoveryContextVariable="CAMPAIGN_HANGAR_RECOVERY_CONTEXT";
        sealed class RecoveryWorkerSelection
        {
            internal string path,hash;
            internal bool owned;
        }
        static string RecoveryContext(FileStream manifest)
        {return ManifestHash(manifest)+"|"+RecoveryDirectoryPin.ManifestIdentity(manifest);}
        static RecoveryWorkerSelection SelectRecoveryWorker(string root,AppUpdateRecoveryRecord record)
        {
            // ReadPinnedUpdateRecovery has already checked every live and
            // backup file. The legacy helper must remain intact.
            string helper=Path.Combine(UpdatePending(root),"recovery-helper.exe");
            if(record.helperSha256==null)throw InvalidUpdateRecovery();
            if(RecoveryWorkerVersion(helper,record.helperSha256)>0)
                return new RecoveryWorkerSelection{path=helper,hash=record.helperSha256};
            // A compatible, installed updater may be used only if it is an
            // exact owned old/new file of THIS journal. Never import a worker
            // from another installation, network, backup or user path.
            const string name="CampaignHangarUpdater.exe";
            string installed=OwnedPath(root,name),hash=HashOrAbsent(installed);
            if(hash!=null&&(hash==OldHash(record,name)||hash==record.newFiles[name])&&
                RecoveryWorkerVersion(installed,hash)==2)
                return new RecoveryWorkerSelection{path=installed,hash=hash,owned=true};
            throw IncompatibleRecoveryWorker();
        }
        static IOException IncompatibleRecoveryWorker()
        {return new IOException("이전 업데이트 복구 도구는 현재 승인 절차를 지원하지 않습니다. 설치 파일과 복구 기록을 보존했습니다. 안전 모드 또는 오류 창에서 진단 내용을 복사해 전달해 주세요.");}
        static void RequireRecoveryWorkerProtocol(string executable,string expectedHash)
        {
            if(RecoveryWorkerVersion(executable,expectedHash)==0)throw IncompatibleRecoveryWorker();
        }
        static int RecoveryWorkerVersion(string executable,string expectedHash)
        {
            AppUpdate.RejectReparsePath(executable);
            using(var input=new FileStream(executable,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new MemoryStream())
            {
                AppUpdate.CopyBounded(input,output,8*1024*1024);
                if(!RecoveryHash(expectedHash)||BytesHash(output.ToArray())!=expectedHash)throw InvalidUpdateRecovery();
                // Read Windows version metadata from the pinned file, not a
                // loaded assembly. Reflection-only loads can reuse the same
                // assembly identity for different versions of this executable.
                // This is a compatibility marker, not a publisher signature.
                var metadata=FileVersionInfo.GetVersionInfo(executable);
                if(metadata.ProductName!="CampaignHangar."+AppChannel.Id||
                    metadata.OriginalFilename!="CampaignHangarUpdater.exe")throw InvalidUpdateRecovery();
                if(metadata.Comments=="StarCraft II custom campaign manager; "+RecoveryOwnedWorkerProtocol)return 2;
                if(metadata.Comments=="StarCraft II custom campaign manager; "+RecoveryWorkerProtocol)return 1;
                return 0;
            }
        }
        static bool RecoverySignalMatches(string path,string expected)
        {
            Guid id;
            if(!Guid.TryParseExact(expected,"N",out id))return false;
            AppUpdate.RejectReparsePath(path);
            if(!File.Exists(path))return false;
            try
            {
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(input.Length!=expected.Length)return false;
                    foreach(char c in expected)if(input.ReadByte()!=c)return false;
                    return true;
                }
            }
            catch(IOException error)
            {
                int code=error.HResult&65535;
                if(code==2||code==3||code==32||code==33)return false;
                throw;
            }
        }
        internal static void WriteRecoveryReady()
        {
            string expected=Environment.GetEnvironmentVariable(RecoveryApprovalVariable);
            Guid id;
            if(!Guid.TryParseExact(expected,"N",out id))
                throw new IOException("복구를 시작한 앱의 승인 요청이 없습니다. 복구 기록을 보존합니다.");
            DurableWrite(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ready"),Encoding.ASCII.GetBytes(expected));
        }
        internal static bool RecoveryApproved()
        {
            string expected=Environment.GetEnvironmentVariable(RecoveryApprovalVariable);
            Environment.SetEnvironmentVariable(RecoveryApprovalVariable,null);
            return RecoverySignalMatches(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"approved"),expected);
        }
        internal static void ValidateRecoveryHelper(string root,string executable)
        {
            var r=ReadUpdateRecovery(root);
            if(r.helperSha256==null||AppUpdate.Hash(executable)!=r.helperSha256)
                throw InvalidUpdateRecovery();
        }
        internal static string RecoverApprovedUpdate(string root,string executable)
        {
            string context=Environment.GetEnvironmentVariable(RecoveryContextVariable);
            Environment.SetEnvironmentVariable(RecoveryContextVariable,null);
            if(context==null||!Regex.IsMatch(context,@"\A[a-f0-9]{64}\|[A-F0-9]{8}:[A-F0-9]{16}\z"))
                throw InvalidUpdateRecovery();
            string hash=AppUpdate.Hash(executable);
            RequireRecoveryWorkerProtocol(executable,hash);
            return RecoverInterruptedUpdateValidated(root,(record,manifest)=>{
                // Bind to the same open manifest used for actual restoration.
                // Re-evaluate the selected worker under the recovery mutex.
                var selected=SelectRecoveryWorker(root,record);
                if(RecoveryContext(manifest)!=context||selected.hash!=hash)throw InvalidUpdateRecovery();
            }
                );
        }
        // The updater invokes this inside AppUpdate.Replace's rollback
        // boundary. Keep the previous receipt byte-for-byte and update only
        // the version of an already registered, exact installation.
        internal static void CommitUpdateReceipt(string root,string backup
            ,IDictionary<string,string> authenticatedHashes=null,string authenticatedVersion=null,
            Action<AppUpdate.ProductFileProof> requirePrior=null,Action<AppUpdate.ProductFileProof> beforePublish=null,
            Action<AppUpdate.ProductFileProof> beforeRestore=null
            )
        {
            CommitUpdateReceiptCore(root,backup
                ,authenticatedHashes,authenticatedVersion,requirePrior,beforePublish,beforeRestore,null);
        }
        static void CommitUpdateReceiptCore(string root,string backup
            ,IDictionary<string,string> authenticatedHashes,string authenticatedVersion,
            Action<AppUpdate.ProductFileProof> requirePrior,Action<AppUpdate.ProductFileProof> beforePublish,
            Action<AppUpdate.ProductFileProof> beforeRestore,InstallerReceiptApproval installerApproval)
        {
            root=Full(root);NoLinks(root);NoLinks(backup);
            if(File.Exists(Path.Combine(root,"campaign-compile.rsp")))return;
            var authenticated=authenticatedHashes==null?null:new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            var next=BuildReceipt(root,authenticated,authenticatedVersion);
            string receipt=Path.Combine(root,ReceiptName),saved=Path.Combine(backup,ReceiptName);
            NoLinks(receipt);NoLinks(saved);
            var prior=AppUpdate.CaptureProductFile(receipt);
            if(requirePrior!=null)requirePrior(prior);
            if(installerApproval!=null&&(!Same(root,installerApproval.root)||
                !AppUpdate.SameProductFile(prior,installerApproval.prior)))throw InvalidUpdateRecovery();
            bool existed=prior!=null;
            string oldHash=existed?prior.hash:null;
            AppUpdate.ProductFileProof savedProof=null;
            if(existed)
            {
                if(installerApproval==null)
                {
                    AppUpdate.ProductFileProof read;
                    ReadReceiptSnapshot(root,out read);
                    if(!AppUpdate.SameProductFile(prior,read))throw new IOException("이전 설치 기록이 변경되었습니다.");
                }
                string identity=AppUpdate.ReplaceVerifiedFile(receipt,saved,oldHash,true,null,expectedSourceIdentity:prior.identity);
                savedProof=AppUpdate.CaptureProductFile(saved);
                if(savedProof==null||savedProof.hash!=oldHash||savedProof.identity!=identity)
                    throw new IOException("이전 설치 기록의 백업 확인값이 다릅니다.");
            }
            byte[] nextBytes=new UTF8Encoding(false).GetBytes(Json.Serialize(next));
            string newHash=BytesHash(nextBytes),newIdentity=null;
            object oldVersion=null;
            RegistryValueKind oldKind=RegistryValueKind.Unknown;
            bool registryChanged=false,receiptChanged=false;
            RegistryKey key=null;
            try
            {
                // Do not create an uninstall registration during update.
                // If one exists but cannot be opened for writing, fail before
                // publishing the new receipt.
                using(var existing=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
                    if(existing!=null)
                    {
                        key=Registry.CurrentUser.OpenSubKey(RegistryPath(root),true);
                        if(key==null||!Same(Convert.ToString(key.GetValue("InstallLocation")),root))
                            throw new IOException("다른 설치본의 앱 제거 등록은 변경하지 않습니다.");
                        oldVersion=key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if(oldVersion!=null)oldKind=key.GetValueKind("DisplayVersion");
                        if(!String.Equals(oldVersion as string,next.version,StringComparison.Ordinal))
                        {
                            registryChanged=true;
                            key.SetValue("DisplayVersion",next.version,RegistryValueKind.String);
                            key.Flush();
                            if(!String.Equals(key.GetValue("DisplayVersion") as string,next.version,StringComparison.Ordinal))
                                throw new IOException("앱 제거 등록의 버전 확인값이 다릅니다.");
                        }
                    }
                // Atomic receipt replacement is the final metadata write.
                newIdentity=AppUpdate.PublishProductBytes(receipt,nextBytes,prior,()=>{
                    if(Json.Serialize(BuildReceipt(root,authenticated,authenticatedVersion))!=Json.Serialize(next))
                        throw new IOException("업데이트 중 설치 파일이 변경되었습니다.");
                },beforePublish);
                receiptChanged=true;
                AppUpdate.RequireCurrentFile(receipt,newHash,newIdentity);
                if(ReadReceipt(root).version!=next.version)
                    throw new IOException("새 설치 기록의 확인값이 다릅니다.");
            }
            catch(Exception failure)
            {
                var errors=new List<Exception>();
                try
                {
                    if(receiptChanged)
                    {
                        NoLinks(receipt);NoLinks(saved);
                        AppUpdate.RequireCurrentFile(receipt,newHash,newIdentity);
                        if(existed)
                        {
                            AppUpdate.RequireCurrentFile(saved,oldHash,savedProof.identity);
                            AppUpdate.ReplaceVerifiedFile(saved,receipt,oldHash,true,newHash,newIdentity,
                                expectedSourceIdentity:savedProof.identity,recordCandidate:beforeRestore);
                        }
                        else RecoveryDirectoryPin.DeleteExactProductFile(receipt,newHash,newIdentity);
                    }
                }
                catch(Exception error){errors.Add(error);}
                try
                {
                    if(registryChanged)
                    {
                        if(key==null||!Same(Convert.ToString(key.GetValue("InstallLocation")),root))
                            throw new IOException("앱 제거 등록이 변경되어 자동 복구를 보류합니다.");
                        object current=key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if(!Object.Equals(current,oldVersion))
                        {
                            if(!String.Equals(current as string,next.version,StringComparison.Ordinal))
                                throw new IOException("다른 앱 제거 등록의 버전은 덮어쓰지 않습니다.");
                            if(oldVersion==null)key.DeleteValue("DisplayVersion",false);
                            else key.SetValue("DisplayVersion",oldVersion,oldKind);
                            key.Flush();
                            if(!Object.Equals(key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames),oldVersion))
                                throw new IOException("이전 앱 제거 등록 버전을 복구하지 못했습니다.");
                        }
                    }
                }
                catch(Exception error){errors.Add(error);}
                if(errors.Count>0)
                {
                    errors.Insert(0,failure);
                    throw new AggregateException("설치 기록 복구가 완료되지 않았습니다. 이전 파일과 기록을 보존합니다.",errors);
                }
                throw;
            }
            finally
            {
                if(key!=null)key.Dispose();
            }
        }
        static void RefreshReceipt(string root)
        {
            root=Full(root);
            // Build outputs are QA artifacts, not registered installations.
            if(File.Exists(Path.Combine(root,"campaign-compile.rsp")))return;
            string receiptPath=Path.Combine(root,ReceiptName);
            if(!File.Exists(receiptPath)||ReadReceipt(root).version!=
                FileVersionInfo.GetVersionInfo(Path.Combine(root,"CampaignHangar.exe")).FileVersion)
                WriteReceipt(root);
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath(root)))
                if(key==null)return;
            Register(root);
        }
        static void RequireClosed(string root)
        {
            int self=Process.GetCurrentProcess().Id;
            foreach(string name in new[]{"CampaignHangar","CampaignHangarUpdater","CampaignHangarSetup"})
                foreach(var process in Process.GetProcessesByName(name))
                    using(process)
                    {
                        if(process.Id==self)continue;
                        string path;
                        try {path=process.MainModule.FileName;}
                        catch(InvalidOperationException){continue;}
                        if(Full(path).StartsWith(Full(root)+"\\",StringComparison.OrdinalIgnoreCase))
                            throw new IOException("실행 중인 격납고와 설치·업데이트 창을 닫은 뒤 다시 제거해 주세요.");
                    }
        }
        static void RemoveRegistration(string root)
        {
            string keyPath=RegistryPath(root);bool own=false;
            using(var key=Registry.CurrentUser.OpenSubKey(keyPath))
                own=key!=null&&Same(Convert.ToString(key.GetValue("InstallLocation")),root);
            if(own)Registry.CurrentUser.DeleteSubKeyTree(keyPath,false);
            string link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"커캠 격납고.lnk");
            if(!File.Exists(link))return;
            // A shortcut belonging to another installed copy is left intact.
            try
            {
                var linkProof=AppUpdate.CaptureProductFile(link);
                if(linkProof==null)return;
                Type shellType=Type.GetTypeFromProgID("WScript.Shell");
                object shell=Activator.CreateInstance(shellType);
                object shortcut=shellType.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{link});
                string target=Convert.ToString(shortcut.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,shortcut,null));
                if(Same(target,Path.Combine(root,"CampaignHangarSetup.exe"))||
                    Same(target,Path.Combine(root,"CampaignHangar.exe")))
                    RecoveryDirectoryPin.DeleteExactProductFile(link,linkProof.hash,linkProof.identity);
            }
            catch(Exception error){Trace.WriteLine("Uninstall shortcut preservation: "+error.Message);}
        }
        static string RemovalRecord(string workspace,string kind,int index)
        {return Path.Combine(workspace,"uninstall-"+kind+"-"+index.ToString("D4")+".json");}
        static void WriteRemovalRecord(string path,object value)
        {AppUpdate.PublishProductBytes(path,new UTF8Encoding(false).GetBytes(Json.Serialize(value)),null);}
        static T ReadRemovalRecord<T>(string path,out AppUpdate.ProductFileProof proof) where T:class
        {
            byte[] bytes=AppUpdate.ReadProductFile(path,1024*1024,out proof);
            return bytes==null?null:Json.Deserialize<T>(new UTF8Encoding(false,true).GetString(bytes));
        }
        static bool RemovalIdentity(string identity)
        {return identity!=null&&Regex.IsMatch(identity,"^[A-F0-9]{8}(:[A-F0-9]{8}){4}$");}
        static bool MatchesRemovalFile(AppUpdate.ProductFileProof proof,AppRemovalFile file)
        {return proof!=null&&file!=null&&proof.hash==file.sha256&&proof.identity==file.identity;}
        static AppRemovalFile RemovalProof(string name,AppUpdate.ProductFileProof proof)
        {return new AppRemovalFile{name=name,sha256=proof.hash,identity=proof.identity};}
        // A retry never continues an interrupted deletion. It can only
        // restore missing files from exact recorded copies, after a full
        // preflight. No registry mutation or elevated recovery here.
        internal static void RestoreInterruptedRemoval(string root,string workspace,AppRemovalJob approved)
        {
            if(AppPrivilegePolicy.IsPrivileged)throw new IOException("중단된 제거 복구는 일반 권한에서 실행해 주세요.");
            root=Full(root);workspace=Full(workspace);CheckUpdateRoot(root);RequireClosed(root);
            if(approved==null||!Same(root,approved.target)||approved.approvedIdentities==null||
                workspace.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||Same(root,workspace))
                throw new IOException("제거 복구 범위가 올바르지 않습니다.");
            string planPath=Path.Combine(workspace,"uninstall-plan.json"),backup=Path.Combine(workspace,"removed-files");
            foreach(string name in new[]{"uninstall-result.json","uninstall-files-complete.json"})
                if(AppUpdate.CaptureProductFile(Path.Combine(workspace,name))!=null)
                    throw new IOException("파일 제거가 완료된 기록입니다. 보존한 복구 자료를 확인해 주세요.");
            AppUpdate.ProductFileProof planProof;
            var plan=ReadRemovalRecord<AppRemovalPlan>(planPath,out planProof);
            if(plan==null||plan.schema!=1||!Same(plan.root,root)||!Same(plan.backup,backup)||
                plan.files==null||plan.files.Count<1||plan.files.Count>AppUpdate.InstallFiles.Length+1||
                plan.files.Any(x=>x==null||!RecoveryHash(x.sha256)||!RemovalIdentity(x.identity)||
                    (x.name!=ReceiptName&&!AppUpdate.InstallFiles.Contains(x.name,StringComparer.Ordinal)))||
                plan.files.Select(x=>x.name).Distinct(StringComparer.Ordinal).Count()!=plan.files.Count||
                plan.files.Last().name!=ReceiptName)
                throw new IOException("제거 복구 계획이 올바르지 않습니다.");
            var receiptEntry=plan.files.Last();
            if(receiptEntry.sha256!=approved.receiptSha256||receiptEntry.identity!=approved.receiptIdentity)
                throw new IOException("승인한 설치 기록과 제거 복구 계획이 다릅니다.");
            // Validate the receipt against the original approval even if the
            // receipt was the last file removed before process interruption.
            string receiptPath=Path.Combine(root,ReceiptName);
            AppUpdate.ProductFileProof receiptProof;
            byte[] receiptBytes=AppUpdate.ReadProductFile(receiptPath,1024*1024,out receiptProof);
            if(receiptBytes==null)
                receiptBytes=AppUpdate.ReadProductFile(Path.Combine(backup,ReceiptName),1024*1024,out receiptProof);
            if(receiptBytes==null||receiptProof.hash!=receiptEntry.sha256)
                throw new IOException("원래 설치 기록의 복구 사본을 확인하지 못했습니다.");
            var receipt=ParseReceipt(root,receiptBytes);
            foreach(var file in plan.files.Where(x=>x.name!=ReceiptName))
            {
                string identity;
                if(!approved.approvedIdentities.TryGetValue(file.name,out identity)||identity!=file.identity||
                    receipt.files.Single(x=>x.name==file.name).sha256!=file.sha256)
                    throw new IOException("승인한 제거 파일과 복구 계획이 다릅니다.");
            }
            var restore=new List<int>();
            var copies=new Dictionary<int,AppRemovalFile>();
            var copyRecords=new Dictionary<int,AppUpdate.ProductFileProof>();
            for(int i=0;i<plan.files.Count;i++)
            {
                var file=plan.files[i];string live=Path.Combine(root,file.name);
                var current=AppUpdate.CaptureProductFile(live);
                AppUpdate.ProductFileProof recordProof;
                var restored=ReadRemovalRecord<AppRemovalFile>(RemovalRecord(workspace,"restored",i),out recordProof);
                if(current!=null)
                {
                    if(MatchesRemovalFile(current,file)||
                        (restored!=null&&restored.name==file.name&&restored.sha256==file.sha256&&MatchesRemovalFile(current,restored)))continue;
                    throw new IOException("외부에서 변경된 제거 복구 대상은 덮어쓰지 않습니다: "+file.name);
                }
                if(restored!=null)
                    throw new IOException("이전에 복구한 파일이 다시 변경되었습니다: "+file.name);
                var copied=ReadRemovalRecord<AppRemovalFile>(RemovalRecord(workspace,"copied",i),out recordProof);
                if(copied==null||copied.name!=file.name||copied.sha256!=file.sha256||!RemovalIdentity(copied.identity)||
                    !MatchesRemovalFile(AppUpdate.CaptureProductFile(Path.Combine(backup,file.name)),copied))
                    throw new IOException("정확한 제거 복구 사본이 없습니다: "+file.name);
                copies.Add(i,copied);copyRecords.Add(i,recordProof);restore.Add(i);
            }
            foreach(int i in restore)
            {
                AppUpdate.RequireCurrentFile(planPath,planProof.hash,planProof.identity);
                AppUpdate.RequireCurrentFile(RemovalRecord(workspace,"copied",i),copyRecords[i].hash,copyRecords[i].identity);
                var copy=copies[i];string live=Path.Combine(root,copy.name);
                string identity=AppUpdate.ReplaceVerifiedFile(Path.Combine(backup,copy.name),live,copy.sha256,true,null,
                    expectedSourceIdentity:copy.identity);
                WriteRemovalRecord(RemovalRecord(workspace,"restored",i),new AppRemovalFile{
                    name=copy.name,sha256=copy.sha256,identity=identity});
            }
            // Keep all source and backup evidence; subsequent retry verifies
            // every restored object rather than treating a matching SHA as ownership.
        }
        internal static void RemoveOwned(string root,string workspace,string receiptHash
            ,AppRemovalJob approved=null
            )
        {
            WithRemovalLock(()=>RemoveVerifiedFiles(root,workspace,receiptHash,approved,false
                ));
        }
        internal static void WithRemovalLock(Action operation)
        {
            using(var gate=new System.Threading.Mutex(false,"Local\\CampaignHangarPreview"))
            {
                bool acquired;
                try{acquired=gate.WaitOne(0);}
                catch(System.Threading.AbandonedMutexException){acquired=true;}
                if(!acquired)throw new IOException("격납고 작업이 진행 중입니다. 작업이 끝난 뒤 격납고를 종료하고 다시 시도하세요.");
                try
                {
                    var workers=Process.GetProcessesByName("CampaignHangarUpdater");
                    try{if(workers.Length!=0)throw new IOException("업데이트 도구가 실행 중입니다. 종료 후 다시 시도하세요.");}
                    finally{foreach(var worker in workers)worker.Dispose();}
                    operation();
                }
                finally{gate.ReleaseMutex();}
            }
        }
        static AppInstallReceipt RemovalReceipt(string root,bool external,out AppUpdate.ProductFileProof proof)
        {
            if(!external)return ReadReceiptSnapshot(root,out proof);
            var approval=ApproveInstallerReceipt(root);
            if(approval.legacyMain==null)return ReadReceiptSnapshot(root,out proof);
            var bytes=AppUpdate.ReadProductFile(Path.Combine(root,ReceiptName),1024*1024,out proof);
            if(bytes==null||!AppUpdate.SameProductFile(proof,approval.prior))throw new IOException("설치 기록이 변경되었습니다.");
            return Json.Deserialize<AppInstallReceipt>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        static void RemoveVerifiedFiles(string root,string workspace,string receiptHash,AppRemovalJob approved,bool external
            )
        {
            root=Full(root);workspace=Full(workspace);
            CheckUpdateRoot(root);
            if(workspace.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||Same(root,workspace))
                throw new InvalidDataException("제거 복구본은 앱 설치 폴더 밖에 있어야 합니다.");
            AppUpdate.ProductFileProof receiptProof;
            var receipt=RemovalReceipt(root,external,out receiptProof);
            string receiptPath=Path.Combine(root,ReceiptName);
            if(receiptProof.hash!=receiptHash||
                (approved!=null&&(approved.receiptIdentity!=receiptProof.identity||
                 approved.approvedIdentities==null||!Same(root,approved.target))))
                throw new InvalidDataException("설치 기록이 변경되었습니다.");
            RequireClosed(root);NoLinks(workspace);
            string backup=Path.Combine(workspace,"removed-files");
            if(Directory.Exists(backup)||File.Exists(backup))throw new IOException("새 제거 복구 폴더가 필요합니다.");
            var remove=new List<string>();var preserve=new List<string>();
            var proofs=new Dictionary<string,AppUpdate.ProductFileProof>(StringComparer.Ordinal);
            foreach(var file in receipt.files)
            {
                string path=OwnedPath(root,file.name);
                if(!File.Exists(path))continue;
                if(approved!=null&&!approved.approvedIdentities.ContainsKey(file.name))
                {preserve.Add(file.name);continue;}
                var proof=AppUpdate.CaptureProductFile(path);
                if(proof==null||proof.hash!=file.sha256||
                    (approved!=null&&(!approved.approvedIdentities.ContainsKey(file.name)||
                     approved.approvedIdentities[file.name]!=proof.identity))){preserve.Add(file.name);continue;}
                if(RecoveryDirectoryPin.RemovalAccessDenied(path,true))throw new UnauthorizedAccessException("파일 제거 권한이 없습니다: "+Path.GetFileName(path));
                proofs.Add(file.name,proof);remove.Add(file.name);
            }
            if(RecoveryDirectoryPin.RemovalAccessDenied(receiptPath,true))throw new UnauthorizedAccessException("파일 제거 권한이 없습니다: "+Path.GetFileName(receiptPath));
            proofs.Add(ReceiptName,receiptProof);
            string plan=Path.Combine(workspace,"uninstall-plan.json");
            // Publish complete source identity evidence before removing the
            // first file. Keep it and the recovery copies after a failure.
            Directory.CreateDirectory(workspace);
            var removalPlan=new AppRemovalPlan{schema=1,root=root,backup=backup,
                files=remove.Concat(new[]{ReceiptName}).Select(name=>RemovalProof(name,proofs[name])).ToList()};
            WriteRemovalRecord(plan,removalPlan);
            var planProof=AppUpdate.CaptureProductFile(plan);
            Directory.CreateDirectory(backup);
            var moved=new List<string>();
            var backed=new Dictionary<string,AppUpdate.ProductFileProof>(StringComparer.Ordinal);
            try
            {
                foreach(string name in remove.Concat(new[]{ReceiptName}))
                {
                    string from=Path.Combine(root,name),to=Path.Combine(backup,name);
                    var proof=proofs[name];
                    AppUpdate.RequireCurrentFile(plan,planProof.hash,planProof.identity);
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    // Copy first, verify both physical objects, and only
                    // then remove the exact source. Works across volumes.
                    string identity=AppUpdate.ReplaceVerifiedFile(from,to,proof.hash,true,null,
                        expectedSourceIdentity:proof.identity);
                    var copy=AppUpdate.CaptureProductFile(to);
                    if(copy==null||copy.identity!=identity||copy.hash!=proof.hash)
                        throw new IOException("제거 복구 사본의 확인값이 다릅니다.");
                    backed.Add(name,copy);
                    string evidence=RemovalRecord(workspace,"copied",moved.Count);
                    WriteRemovalRecord(evidence,RemovalProof(name,copy));
                    AppUpdate.RequireCurrentFile(plan,planProof.hash,planProof.identity);
                    AppUpdate.RequireCurrentFile(to,copy.hash,copy.identity);
                    RecoveryDirectoryPin.DeleteExactProductFile(from,proof.hash,proof.identity);
                    moved.Add(name);
                }
            }
            catch(Exception failure)
            {
                var errors=new List<Exception>{failure};
                foreach(string name in moved.AsEnumerable().Reverse())
                {
                    try
                    {
                        string from=Path.Combine(backup,name),to=Path.Combine(root,name);
                        var copy=backed[name];
                        AppUpdate.RequireCurrentFile(plan,planProof.hash,planProof.identity);
                        string identity=AppUpdate.ReplaceVerifiedFile(from,to,copy.hash,true,null,expectedSourceIdentity:copy.identity);
                        WriteRemovalRecord(RemovalRecord(workspace,"restored",removalPlan.files.FindIndex(x=>x.name==name)),
                            new AppRemovalFile{name=name,sha256=copy.hash,identity=identity});
                    }
                    catch(Exception error){errors.Add(error);}
                }
                if(errors.Count!=1)throw new AggregateException("제거 복구가 보류되었습니다. 원본과 복구 기록을 보존합니다.",errors);
                throw;
            }
            AppUpdate.RequireCurrentFile(plan,planProof.hash,planProof.identity);
            WriteRemovalRecord(Path.Combine(workspace,"uninstall-files-complete.json"),new {schema=1,root=root,planSha256=planProof.hash});
            RemoveRegistration(root);
            // A legacy install receipt proves files, not ownership of the
            // containing directories. Leave unproven empty directories.
            WriteRemovalRecord(Path.Combine(workspace,"uninstall-result.json"),new{
                status="PASS_APP_FILES_REMOVED_USER_DATA_PRESERVED",root=root,
                removed=remove,preservedModified=preserve,backup=backup
            });
        }
        static Dictionary<string,string> ApproveRemovalFiles(string root,AppInstallReceipt receipt)
        {
            var approvedIdentities=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var entry in receipt.files)
            {
                try
                {
                    var proof=AppUpdate.CaptureProductFile(OwnedPath(root,entry.name));
                    if(proof!=null&&proof.hash==entry.sha256)approvedIdentities.Add(entry.name,proof.identity);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return approvedIdentities;
        }
        internal static bool MissingMainWithTools(string root)
        {
            return !File.Exists(Path.Combine(root,"CampaignHangar.exe"))&&
                !Directory.Exists(Path.Combine(root,"CampaignHangar.exe"))&&
                File.Exists(Path.Combine(root,ReceiptName))&&
                File.Exists(Path.Combine(root,"CampaignHangarSetup.exe"))&&
                File.Exists(Path.Combine(root,"CampaignHangarUpdater.exe"));
        }
        static string ManualRemovalFolder(string root)
        {
            try
            {
                if(String.IsNullOrWhiteSpace(root)||root.Length<4||!Char.IsLetter(root[0])||root[1]!=':'||root[2]!='\\')return null;
                root=Full(root);
                if(root.Length<4||root[1]!=':'||root[2]!='\\'||!Directory.Exists(root))return null;
                CheckUpdateRoot(root);
                foreach(string name in new[]{"CampaignHangar.exe","CampaignHangarSetup.exe","CampaignHangarUpdater.exe"})
                {
                    string file=OwnedPath(root,name);
                    if(File.Exists(file)&&FileVersionInfo.GetVersionInfo(file).ProductName=="CampaignHangar."+AppChannel.Id)
                        return root;
                }
            }
            catch(Exception){return null;}
            return null;
        }
        internal static void ShowRemovalFailure(string root,Exception error)
        {
            string folder=ManualRemovalFolder(root);
            string location=folder??"설치 위치를 확인하지 못했습니다. 기본 경로 예시: %LOCALAPPDATA%\\Programs\\CampaignHangar";
            string guide="설치 위치: "+location+
                "\n\n1. 격납고를 트레이에서도 종료하세요. 파일이 사용 중이면 PC를 다시 시작한 뒤 제거를 다시 시도하세요."+
                "\n2. 계속 실패하면 설치 폴더에서 CampaignHangar.exe 또는 CampaignHangarSetup.exe를 확인하세요."+
                "\n3. 격납고 전용 폴더라면 이름 끝에 _old를 붙이세요. 다른 자료가 섞여 있으면 폴더 전체를 변경하지 마세요."+
                "\n4. 재설치한다면 먼저 실행과 자료를 확인하세요. 앱 파일만 있는 _old 폴더는 휴지통으로 옮겨도 됩니다."+
                "\n\n캠페인 보관소(CampaignStorage), StarCraft II, 세이브와 뱅크는 삭제하지 마세요."+
                "\n\n수동 삭제 후 Windows 앱 목록에는 이전 항목이 남을 수 있습니다. 문의 시 개인 경로는 가려 주세요."+
                "\n\n오류: "+error.Message;
            if(!RecoveryChoice("앱 제거 실패 · 수동 삭제 안내",guide,folder==null?null:"설치 폴더 열기"))return;
            try
            {
                if(folder==null||ManualRemovalFolder(folder)==null)throw new IOException("설치 위치를 다시 확인해 주세요.");
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                    "\""+folder+"\""){UseShellExecute=false});
            }
            catch(Exception failure){MessageBox.Show(failure.Message+"\n설치 위치: "+folder,"설치 폴더 열기 실패");}
        }
        internal static bool RemoveFromInstaller(string root,Func<string,bool> confirm)
        {
            if(AppPrivilegePolicy.IsPrivileged)throw new IOException(AppPrivilegePolicy.StandardUserNotice);
            root=Full(root);CheckUpdateRoot(root);RequireClosed(root);
            AppUpdate.ProductFileProof proof;
            var receipt=RemovalReceipt(root,true,out proof);
            var ids=ApproveRemovalFiles(root,receipt);
            string[] anchors=MissingMainWithTools(root)?
                new[]{"CampaignHangarSetup.exe","CampaignHangarUpdater.exe"}:new[]{"CampaignHangar.exe"};
            if(anchors.Any(name=>!ids.ContainsKey(name)||
                FileVersionInfo.GetVersionInfo(Path.Combine(root,name)).ProductName!="CampaignHangar."+AppChannel.Id))
                throw new InvalidDataException("설치 기록과 격납고 본체가 일치하지 않아 제거하지 않았습니다.");
            if(!confirm("제거할 위치: "+root+"\n버전: "+receipt.version+"\n\n설치 기록과 일치하는 앱 파일 "+ids.Count+
                "개와 설치 등록을 제거합니다. 변경된 파일, 캠페인 보관소, 세이브, 뱅크와 업데이트 백업은 남깁니다."))return false;
            var job=new AppRemovalJob{target=root,receiptSha256=proof.hash,receiptIdentity=proof.identity,approvedIdentities=ids};
            string workspace=Path.Combine(Path.GetTempPath(),"hangar-uninstall-"+Guid.NewGuid().ToString("N"));
            WithRemovalLock(()=>RemoveVerifiedFiles(root,workspace,proof.hash,job,true));
            return true;
        }
        internal static int Begin()
        {
            string root=Full(AppDomain.CurrentDomain.BaseDirectory);
            AppUpdate.ProductFileProof receiptProof;
            var receipt=ReadReceiptSnapshot(root,out receiptProof);RequireClosed(root);
            var approvedIdentities=ApproveRemovalFiles(root,receipt);
            if(MessageBox.Show("커캠 격납고 앱을 제거하시겠습니까?\n\n"+
                "설치한 앱 파일만 제거합니다. 캠페인 보관소, 게임, 뱅크, 세이브와 추가한 파일은 보존됩니다.",
                "커캠 격납고 제거",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return 0;
            string workspace=Path.Combine(Path.GetTempPath(),"hangar-uninstall-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            string exe=Path.Combine(workspace,"CampaignHangarSetup.exe");
            File.Copy(Assembly.GetExecutingAssembly().Location,exe,false);
            if(AppUpdate.Hash(exe)!=AppUpdate.Hash(Path.Combine(root,"CampaignHangarSetup.exe")))
                throw new InvalidDataException("제거 도구의 복사 확인값이 다릅니다.");
            var parent=Process.GetCurrentProcess();
            AppUpdate.RequireCurrentFile(Path.Combine(root,ReceiptName),receiptProof.hash,receiptProof.identity);
            var job=new AppRemovalJob{target=root,receiptSha256=receiptProof.hash,receiptIdentity=receiptProof.identity,
                approvedIdentities=approvedIdentities,
                parentPid=parent.Id,parentTicks=parent.StartTime.ToUniversalTime().Ticks};
            DurableWrite(Path.Combine(workspace,"job.json"),new UTF8Encoding(false).GetBytes(Json.Serialize(job)));
            bool elevate=false;string probe=Path.Combine(root,Guid.NewGuid().ToString("N")+".uninstall-probe");
            try {using(var file=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}}
            catch(UnauthorizedAccessException){elevate=true;}
            // Only the verified removal set and receipt participate. Modified
            // files and unrelated user data never trigger an elevation request.
            if(!elevate)
                elevate=RecoveryDirectoryPin.RemovalAccessDenied(Path.Combine(root,ReceiptName),false)||
                    approvedIdentities.Keys.Any(name=>RecoveryDirectoryPin.RemovalAccessDenied(OwnedPath(root,name),false));
            var start=new ProcessStartInfo(exe,"--uninstall-worker"){WorkingDirectory=workspace,
                UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden};
            if(elevate)start.Verb="runas";
            Process.Start(start);return 0;
        }
        internal static int Worker(out string removalRoot)
        {
            removalRoot=null;
            string workspace=Full(AppDomain.CurrentDomain.BaseDirectory);
            if(!Regex.IsMatch(Path.GetFileName(workspace),"^hangar-uninstall-[a-f0-9]{32}$"))
                throw new InvalidDataException("앱에서 제거를 시작해 주세요.");
            AppUpdate.ProductFileProof jobProof;
            byte[] jobBytes=AppUpdate.ReadProductFile(Path.Combine(workspace,"job.json"),1024*1024,out jobProof);
            if(jobBytes==null)throw new InvalidDataException("제거 요청 기록이 없습니다.");
            var job=Json.Deserialize<AppRemovalJob>(Encoding.UTF8.GetString(jobBytes));
            if(job==null||String.IsNullOrEmpty(job.receiptIdentity)||job.approvedIdentities==null)
                throw new InvalidDataException("제거 요청의 파일 소유권 증거가 없습니다.");
            bool interrupted=AppUpdate.CaptureProductFile(Path.Combine(workspace,"uninstall-plan.json"))!=null;
            AppUpdate.ProductFileProof liveReceipt;
            byte[] receiptBytes=AppUpdate.ReadProductFile(Path.Combine(job.target,ReceiptName),1024*1024,out liveReceipt);
            if(receiptBytes==null&&interrupted)
                receiptBytes=AppUpdate.ReadProductFile(Path.Combine(workspace,"removed-files",ReceiptName),1024*1024,out liveReceipt);
            if(receiptBytes==null||liveReceipt.hash!=job.receiptSha256)
                throw new InvalidDataException("승인한 설치 기록을 확인하지 못했습니다.");
            var receipt=ParseReceipt(Full(job.target),receiptBytes);
            var setup=receipt.files.Single(x=>x.name=="CampaignHangarSetup.exe");
            if(AppUpdate.Hash(Assembly.GetExecutingAssembly().Location)!=setup.sha256)
                throw new InvalidDataException("설치된 제거 도구와 일치하지 않습니다.");
            removalRoot=job.target;
            try
            {
                using(var parent=Process.GetProcessById(job.parentPid))
                {
                    if(parent.StartTime.ToUniversalTime().Ticks!=job.parentTicks||
                        !Same(parent.MainModule.FileName,Path.Combine(job.target,"CampaignHangarSetup.exe")))
                        throw new IOException("제거 요청 프로세스가 일치하지 않습니다.");
                    if(!parent.WaitForExit(15000))throw new IOException("제거 요청 창이 종료되지 않았습니다.");
                }
            }
            catch(ArgumentException){} // requesting setup has already exited
            AppUpdate.RequireCurrentFile(Path.Combine(workspace,"job.json"),jobProof.hash,jobProof.identity);
            if(interrupted)
            {
                if(AppPrivilegePolicy.IsPrivileged)
                    throw new IOException("중단된 제거 복구는 일반 권한에서 실행해 주세요. 복구 기록: "+workspace);
                if(MessageBox.Show("이전 제거 기록이 있습니다. 파일을 더 제거하지 않고 검증한 복구 사본으로 누락된 앱 파일만 복원하시겠습니까?",
                    "중단된 제거 복구",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return 1;
                WithRemovalLock(()=>RestoreInterruptedRemoval(job.target,workspace,job));
                MessageBox.Show("확인된 앱 파일을 복구했습니다. 다시 제거하려면 설치 폴더에서 시작해 주세요.\n복구 기록: "+workspace,
                    "중단된 제거 복구",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return 0;
            }
            RemoveOwned(job.target,workspace,job.receiptSha256,approved:job);
            MessageBox.Show("커캠 격납고 앱 제거가 끝났습니다.\n캠페인·게임·뱅크·세이브는 보존했습니다.\n\n"+
                "변경된 앱 파일과 추가한 파일은 원래 위치에 남습니다.\n복구 기록: "+workspace,
                "커캠 격납고 제거",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return 0;
        }
    }
}

