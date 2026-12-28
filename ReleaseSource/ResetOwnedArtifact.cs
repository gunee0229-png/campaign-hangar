using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CampaignHangar
{
    // Explicit producer-only registration, never a generic filename sweep.
    // The DPAPI receipt binds the actual published object to its exact
    // producer, path, bytes and hash; it is not a same-user security boundary.
    internal static class ResetOwnedArtifact
    {
        internal sealed class Receipt
        {
            public int schema {get;set;}
            public string kind {get;set;}
            public string path {get;set;}
            public long bytes {get;set;}
            public string sha256 {get;set;}
            public string fileIdentity {get;set;}
        }
        const string OwnerFolder=".hangar-reset-artifact-owners";
        const long MaximumBytes=16L*1024*1024;
        static readonly byte[] Entropy=Encoding.UTF8.GetBytes("CampaignHangar.ResetOwnedArtifact.v1");
        static readonly Dictionary<string,string> Settings=new Dictionary<string,string>(StringComparer.Ordinal) {
            {"ui-theme.json","theme"},{"campaign-apply-modes.json","apply-mode"},{"notifications.json","notice"},
            {"ignored-app-update.json","update-dismissal"},
            {"apply.json","apply-options"},{"window.json","main-window"},{"work-progress-window.json","work-window"},
            {"ccm-difficulty.json","ccm-difficulty"},{"ccm-execution-method.json","ccm-method"}
        };
        static readonly Dictionary<string,string> Records=new Dictionary<string,string>(StringComparer.Ordinal) {
            {"play-records.json","play-record"},{"sc2-process-total.json","process-time"}
        };
        static bool Same(string a,string b)
        {
            return !String.IsNullOrWhiteSpace(a)&&!String.IsNullOrWhiteSpace(b)&&
                String.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        }
        static bool HashShape(string value)
        {return value!=null&&Regex.IsMatch(value,@"\A[a-f0-9]{64}\z");}
        static bool IdentityShape(string value)
        {return value!=null&&Regex.IsMatch(value,@"\A[A-F0-9]{8}(:[A-F0-9]{8}){4}\z");}
        static bool Expected(Exception error)
        {
            return error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||
                error is ArgumentException||error is InvalidOperationException||error is NotSupportedException||
                error is CryptographicException||error is System.Security.SecurityException;
        }
        static bool LogName(string name)
        {return Regex.IsMatch(name??"", @"\Astartup-[0-9]{8}-[0-9]{6}-[0-9]{3}-[a-f0-9]{32}\.txt\z");}
        static bool ErrorLogName(string name)
        {return Regex.IsMatch(name??"", @"\Aerrors-[0-9]{8}-[0-9]{6}-[0-9]{3}-[a-f0-9]{32}\.log\z");}
        static bool DialogName(string name)
        {return Regex.IsMatch(name??"", @"\A[a-f0-9]{64}\.json\z");}
        static bool ProfileKind(string kind)
        {return Settings.ContainsValue(kind)||kind=="startup-log"||kind=="error-log"||kind=="dialog-window";}
        static bool Resolve(string path,string kind,out string root)
        {
            root=null;
            if(!Path.IsPathRooted(path??""))return false;
            path=Path.GetFullPath(path);
            string name=Path.GetFileName(path),parent=Path.GetDirectoryName(path),expected;
            if((Settings.TryGetValue(name,out expected)||Records.TryGetValue(name,out expected))&&kind==expected)
            {root=parent;return true;}
            if(kind=="startup-log"&&LogName(name)&&Path.GetFileName(parent)=="startup-diagnostics")
            {root=Path.GetDirectoryName(parent);return !String.IsNullOrWhiteSpace(root);}
            if((kind=="error-log"&&ErrorLogName(name)&&Path.GetFileName(parent)=="logs")||
                (kind=="dialog-window"&&DialogName(name)&&Path.GetFileName(parent)=="windows"))
            {root=Path.GetDirectoryName(parent);return !String.IsNullOrWhiteSpace(root);}
            return false;
        }
        static string Marker(string root,string path)
        {return Data.Under(root,OwnerFolder+"/"+CcmReadinessProof.Digest(Path.GetFullPath(path).ToUpperInvariant()).ToLowerInvariant()+".bin");}
        static System.Web.Script.Serialization.JavaScriptSerializer Serializer()
        {return new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=8};}
        static Receipt ReadMarker(string marker)
        {
            MoveJournalWriter.JournalProof proof;
            return ReadMarker(marker,out proof);
        }
        static Receipt ReadMarker(string marker,out MoveJournalWriter.JournalProof proof)
        {
            byte[] cipher=Library.ReadProtectedStateBytes(marker,32768,out proof);
            if(cipher==null||cipher.Length<16)return null;
            byte[] plain=ProtectedData.Unprotect(cipher,Entropy,DataProtectionScope.CurrentUser);
            return Serializer().Deserialize<Receipt>(new UTF8Encoding(false,true).GetString(plain));
        }
        static bool Valid(Receipt receipt,string path,string kind)
        {
            return receipt!=null&&receipt.schema==1&&receipt.kind==kind&&Same(receipt.path,path)&&
                receipt.bytes>=1&&receipt.bytes<=MaximumBytes&&HashShape(receipt.sha256)&&IdentityShape(receipt.fileIdentity);
        }
        static Receipt Created(string path,string kind,FileStream f)
        {
            try
            {
                if(f.Length<1||f.Length>MaximumBytes)return null;
                f.Position=0;
                return new Receipt{schema=1,kind=kind,path=Path.GetFullPath(path),bytes=f.Length,
                    fileIdentity=BulkCleanup.FileIdentity(f),sha256=Data.HashOpen(f,CancellationToken.None)};
            }
            catch(Exception error){if(!Expected(error))throw;return null;}
        }
        static void Record(string root,Receipt receipt,bool publishedByRename=false)
        {
            if(receipt==null)return;
            try
            {
                CcmSaveArchive.NoLinks(receipt.path);
                using(var f=new FileStream(Data.IoPath(receipt.path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    // ReplaceFile and NTFS filename tunneling on a later
                    // same-name publication can preserve an old creation
                    // time even for a new file. Only a producer publication
                    // may bind the resulting full identity: require the
                    // same volume/file index and exact bytes. Cleanup itself
                    // must still match the entire approved identity.
                    if(publishedByRename)
                    {
                        string publishedIdentity=BulkCleanup.FileIdentity(f);
                        if(!IdentityShape(receipt.fileIdentity)||!IdentityShape(publishedIdentity)||
                            !String.Equals(receipt.fileIdentity.Substring(0,26),publishedIdentity.Substring(0,26),StringComparison.Ordinal))
                            return;
                        receipt.fileIdentity=publishedIdentity;
                    }
                    BulkCleanup.VerifyArtifact(f,receipt.bytes,receipt.sha256,receipt.fileIdentity);
                    string marker=Marker(root,receipt.path),folder=Path.GetDirectoryName(marker);
                    CcmSaveArchive.NoLinks(folder);Directory.CreateDirectory(Data.IoPath(folder));
                    CcmSaveArchive.NoLinks(marker);
                    MoveJournalWriter.JournalProof predecessor;
                    var prior=ReadMarker(marker,out predecessor);
                    // Do not adopt or replace an unknown file at our receipt
                    // path. Losing an ownership marker only reduces cleanup.
                    if(predecessor!=null&&!Valid(prior,receipt.path,receipt.kind))return;
                    byte[] cipher=ProtectedData.Protect(Encoding.UTF8.GetBytes(Serializer().Serialize(receipt)),Entropy,DataProtectionScope.CurrentUser);
                    Library.PublishProtectedStateBytes(marker,cipher,predecessor);
                }
            }
            catch(Exception error){if(!Expected(error))throw;System.Diagnostics.Trace.WriteLine("Reset artifact receipt unavailable: "+error.GetType().Name);}
        }
        internal static void WriteJson(string path,object value,string kind)
        {
            string root;
            if(!Resolve(path,kind,out root))
            {
                Library.WriteBoundJson(path,value,Library.OptionalStateProof(path));return;
            }
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(root));
            var predecessor=Library.OptionalStateProof(path);
            byte[] bytes=new UTF8Encoding(false).GetBytes(Data.Json.Serialize(value));
            var published=Library.PublishProtectedStateBytes(path,bytes,predecessor);
            // An unchanged legacy or external file is not producer-created.
            if(Object.ReferenceEquals(published,predecessor)||bytes.Length<1||bytes.Length>MaximumBytes)return;
            Record(root,new Receipt{schema=1,kind=kind,path=Path.GetFullPath(path),bytes=bytes.Length,
                fileIdentity=published.identity,sha256=published.sha});
        }
        internal static void WriteNewLog(string path,string report)
        {WriteImmutableLog(path,report,"startup-log",true);}
        internal static MoveJournalWriter.JournalProof WriteBoundJson(string path,object value,string kind,
            MoveJournalWriter.JournalProof predecessor)
        {
            string root;
            if(!Resolve(path,kind,out root))return Library.WriteBoundJson(path,value,predecessor);
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(root));
            byte[] bytes=new UTF8Encoding(false).GetBytes(Data.Json.Serialize(value));
            var published=Library.PublishProtectedStateBytes(path,bytes,predecessor);
            if(!Object.ReferenceEquals(published,predecessor)&&bytes.Length>=1&&bytes.Length<=MaximumBytes)
                Record(root,new Receipt{schema=1,kind=kind,path=Path.GetFullPath(path),bytes=bytes.Length,
                    fileIdentity=published.identity,sha256=published.sha});
            return published;
        }
        // Each new error report is a distinct producer-created file. Never
        // append to and thereby adopt an existing legacy error log.
        internal static string WriteErrorReport(string directory,string report)
        {
            CcmSaveArchive.NoLinks(directory);
            Directory.CreateDirectory(directory);
            string path=Path.Combine(directory,"errors-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+
                "-"+Guid.NewGuid().ToString("N")+".log");
            WriteImmutableLog(path,report,"error-log",false);
            return path;
        }
        static void WriteImmutableLog(string path,string report,string kind,bool bom)
        {
            string root;bool tracked=Resolve(path,kind,out root);
            CcmSaveArchive.NoLinks(path);
            Receipt receipt=null;
            using(var f=new FileStream(Data.IoPath(path),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.WriteThrough))
            {
                var encoding=new UTF8Encoding(bom);
                byte[] prefix=encoding.GetPreamble(),bytes=encoding.GetBytes(report);
                f.Write(prefix,0,prefix.Length);f.Write(bytes,0,bytes.Length);f.Flush(true);
                if(tracked)receipt=Created(path,kind,f);
            }
            if(tracked)Record(root,receipt);
        }
        static Receipt Capture(string path,string kind)
        {
            try
            {
                string root;
                if(!Resolve(path,kind,out root))return null;
                CcmSaveArchive.NoLinks(path);
                var receipt=ReadMarker(Marker(root,path));
                if(!Valid(receipt,path,kind))return null;
                using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    BulkCleanup.VerifyArtifact(f,receipt.bytes,receipt.sha256,receipt.fileIdentity);
                // The latest normal play history may contain data absent
                // from Banks; never remove it without the exact last-good copy.
                if(kind=="play-record")using(var backup=OpenPlayBackup(receipt)){}
                return receipt;
            }
            catch(Exception error){if(!Expected(error))throw;return null;}
        }
        static FileStream OpenPlayBackup(Receipt receipt)
        {
            string path=receipt.path+".last-good";CcmSaveArchive.NoLinks(path);
            var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                if(f.Length!=receipt.bytes||BulkCleanup.FileIdentity(f)==receipt.fileIdentity||
                    Data.HashOpen(f,CancellationToken.None)!=receipt.sha256)
                    throw new IOException("독립된 최신 정상 플레이 기록 사본을 확인하지 못했습니다.");
                return f;
            }
            catch{f.Dispose();throw;}
        }
        internal static List<Receipt> Scan(string root,bool profile)
        {
            var result=new List<Receipt>();
            foreach(var item in (profile?Settings:Records))
            {
                var receipt=Capture(Data.Under(root,item.Key),item.Value);
                if(receipt!=null)result.Add(receipt);
            }
            if(!profile)return result;
            ScanFolder(root,"startup-diagnostics","startup-log",LogName,result);
            ScanFolder(root,"logs","error-log",ErrorLogName,result);
            ScanFolder(root,"windows","dialog-window",DialogName,result);
            return result;
        }
        static void ScanFolder(string root,string name,string kind,Func<string,bool> match,List<Receipt> result)
        {
            string folder=Data.Under(root,name);
            try
            {
                CcmSaveArchive.NoLinks(folder);
                if(!Directory.Exists(folder))return;
                var entries=Data.Entries(folder).Take(1025).ToArray();
                if(entries.Length>1024)return;
                foreach(string entry in entries.Where(p=>match(Path.GetFileName(p))))
                {
                    var receipt=Capture(Data.Under(folder,Path.GetFileName(entry)),kind);
                    if(receipt!=null)result.Add(receipt);
                }
            }
            catch(Exception error){if(!Expected(error))throw;}
        }
        internal static void Remove(string root,bool profile,Receipt approved,BulkCleanupJournal journal)
        {
            string expectedRoot;
            if(approved==null||!Resolve(approved.path,approved.kind,out expectedRoot)||!Same(root,expectedRoot)||
                (profile?!ProfileKind(approved.kind):!Records.ContainsValue(approved.kind)))
                throw new IOException("초기화 생성물의 승인 범위가 일치하지 않습니다.");
            var current=Capture(approved.path,approved.kind);
            if(current==null||!Data.SameState(current,approved))
                throw new IOException("생성물의 승인 증거 또는 정상 사본이 변경되었습니다.");
            using(var backup=approved.kind=="play-record"?OpenPlayBackup(approved):null)
            {
                BulkCleanup.RecycleVerifiedArtifact(approved.path,approved.bytes,approved.sha256,approved.fileIdentity,journal,"generated-data");
                journal.Record("generated-data-removed",new {approved.kind,approved.path,approved.sha256,approved.bytes});
            }
        }
    }
}
