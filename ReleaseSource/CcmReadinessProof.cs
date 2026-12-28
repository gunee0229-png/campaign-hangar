using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CampaignHangar
{
    // A tiny current-user proof of a completed full content verification.
    // The caller recomputes the complete change fingerprint before every use.
    internal static class CcmReadinessProof
    {
        static readonly byte[] Entropy=Encoding.UTF8.GetBytes("CampaignHangar.ReadinessProof.v1");
        internal static string Digest(string value)
        {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
        internal static string CachePath(string storage,string gameRoot)
        {
            return CachePathIn(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CampaignHangar"),storage,gameRoot);
        }
        internal static string CachePathIn(string folder,string storage,string gameRoot)
        {
            string key=Path.GetFullPath(storage).TrimEnd('\\','/').ToUpperInvariant()+"|"+
                Path.GetFullPath(gameRoot).TrimEnd('\\','/').ToUpperInvariant();
            return Path.Combine(folder,"readiness-"+Digest(key)+".bin");
        }
        static string PathDigest(string path)
        {
            return Digest(Path.GetFullPath(path).ToUpperInvariant());
        }
        static bool HashShape(string value)
        {
            return value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[A-F0-9]{64}\z");
        }
        static bool ParseProof(string path,string[] fields,bool requireBound,out DateTime verified)
        {
            verified=DateTime.MinValue;
            long ticks;
            bool bound=fields.Length==4&&fields[0]=="2"&&fields[3]==PathDigest(path);
            if(!bound&&(requireBound||fields.Length!=3||fields[0]!="1"))return false;
            if(!Int64.TryParse(fields[1],out ticks)||ticks<DateTime.MinValue.Ticks||ticks>DateTime.MaxValue.Ticks||
                !HashShape(fields[2]))return false;
            verified=new DateTime(ticks,DateTimeKind.Utc);
            return true;
        }
        internal static bool TryRead(string path,string stamp,DateTime now)
        {
            if(String.IsNullOrEmpty(stamp))return false;
            byte[] cipher=null,plain=null;
            try
            {
                MoveJournalWriter.JournalProof proof;
                cipher=ReadCipher(path,out proof);
                if(cipher==null)return false;
                plain=ProtectedData.Unprotect(cipher,Entropy,DataProtectionScope.CurrentUser);
                var fields=Encoding.UTF8.GetString(plain).Split('\n');DateTime verified;
                if(!ParseProof(path,fields,false,out verified))return false;
                return verified<=now.AddMinutes(2)&&now-verified<TimeSpan.FromDays(30)&&
                    String.Equals(fields[2],Digest(stamp),StringComparison.Ordinal);
            }
            catch(Exception){return false;}
            finally
            {
                if(cipher!=null)Array.Clear(cipher,0,cipher.Length);
                if(plain!=null)Array.Clear(plain,0,plain.Length);
            }
        }
        static byte[] ReadCipher(string path,out MoveJournalWriter.JournalProof proof)
        {
            proof=null;CcmSaveArchive.NoLinks(path);
            var attrs=Data.CheckedAttributes(path);
            if(!attrs.HasValue)return null;
            if((attrs.Value&FileAttributes.Directory)!=0)
                throw new IOException("준비 검증 기록 위치에 폴더가 있습니다.");
            using(var parents=new VerifiedRecycle.ParentPins(path))
            using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string identity=BulkCleanup.FileIdentity(f);
                if(f.Length<16||f.Length>4096)throw new InvalidDataException("준비 검증 기록 크기가 올바르지 않습니다.");
                byte[] bytes=new byte[(int)f.Length];
                int offset=0;
                while(offset<bytes.Length)
                {
                    int count=f.Read(bytes,offset,bytes.Length-offset);
                    if(count==0)throw new EndOfStreamException("준비 검증 기록이 변경되었습니다.");
                    offset+=count;
                }
                using(var sha=SHA256.Create())
                    proof=new MoveJournalWriter.JournalProof{identity=identity,
                        sha=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()};
                parents.Verify();return bytes;
            }
        }
        internal static void Save(string path,string stamp,DateTime verified)
        {
            if(String.IsNullOrEmpty(stamp))return;
            string folder=Path.GetDirectoryName(Path.GetFullPath(path));
            CcmSaveArchive.NoLinks(path);
            Directory.CreateDirectory(Data.IoPath(folder));
            // Version 2 binds the authenticated, regenerable proof to the exact
            // cache path. Legacy v1 remains readable but never authorizes cleanup.
            byte[] plain=Encoding.UTF8.GetBytes("2\n"+verified.ToUniversalTime().Ticks+"\n"+Digest(stamp)+"\n"+PathDigest(path));
            byte[] cipher=null,previousCipher=null,previousPlain=null;
            try
            {
                MoveJournalWriter.JournalProof predecessor;
                previousCipher=ReadCipher(path,out predecessor);
                if(previousCipher!=null)
                {
                    previousPlain=ProtectedData.Unprotect(previousCipher,Entropy,DataProtectionScope.CurrentUser);
                    DateTime previousDate;
                    if(!ParseProof(path,Encoding.UTF8.GetString(previousPlain).Split('\n'),false,out previousDate))
                        throw new InvalidDataException("소유권을 확인할 수 없는 준비 검증 기록을 보존합니다.");
                }
                cipher=ProtectedData.Protect(plain,Entropy,DataProtectionScope.CurrentUser);
                Library.PublishProtectedStateBytes(path,cipher,predecessor);
            }
            finally
            {
                Array.Clear(plain,0,plain.Length);if(cipher!=null)Array.Clear(cipher,0,cipher.Length);
                if(previousCipher!=null)Array.Clear(previousCipher,0,previousCipher.Length);
                if(previousPlain!=null)Array.Clear(previousPlain,0,previousPlain.Length);
            }
        }
        internal sealed class CleanupProof
        {
            public string path {get;set;}
            public long bytes {get;set;}
            public string sha256 {get;set;}
            public string fileIdentity {get;set;}
        }
        // No directory sweep or name-only ownership. The DPAPI payload must
        // be the app's bound proof format at this specific storage/game path.
        internal static CleanupProof CaptureForCleanup(string path)
        {
            byte[] cipher=null,plain=null;
            try
            {
                MoveJournalWriter.JournalProof proof;
                cipher=ReadCipher(path,out proof);
                if(cipher==null)return null;
                plain=ProtectedData.Unprotect(cipher,Entropy,DataProtectionScope.CurrentUser);
                DateTime verified;
                if(!ParseProof(path,new UTF8Encoding(false,true).GetString(plain).Split('\n'),true,out verified))return null;
                return new CleanupProof {path=Path.GetFullPath(path),bytes=cipher.Length,fileIdentity=proof.identity,sha256=proof.sha};
            }
            catch(Exception error)
            {
                if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is CryptographicException||
                    error is ArgumentException||error is InvalidOperationException||error is NotSupportedException))throw;
                return null;
            }
            finally
            {
                if(cipher!=null)Array.Clear(cipher,0,cipher.Length);
                if(plain!=null)Array.Clear(plain,0,plain.Length);
            }
        }
        internal static void RemoveApproved(string expectedPath,CleanupProof approved,BulkCleanupJournal journal)
        {
            if(approved==null||!String.Equals(Path.GetFullPath(expectedPath),approved.path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("준비 검증 캐시 경로가 변경되었습니다.");
            var current=CaptureForCleanup(expectedPath);
            if(current==null||!Data.SameState(current,approved))
                throw new IOException("준비 검증 캐시의 승인 증거가 변경되었습니다.");
            BulkCleanup.RecycleVerifiedArtifact(expectedPath,approved.bytes,approved.sha256,
                approved.fileIdentity,journal,"readiness");
            journal.Record("readiness-removed",approved);
        }
    }
}
