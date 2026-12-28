using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

namespace CampaignHangar
{
    // Small approved JSON documents: hash, deserialize, validate and publish
    // exactly the same bounded bytes. No caller-owned path is erased on retry.
    internal static class PinnedInstallMetadata
    {
        const int MaximumBytes=1024*1024;
        static byte[] ReadBytes(Stream input,long declared,CancellationToken cancellation)
        {
            if(declared < -1 || declared > MaximumBytes)
                throw new InvalidDataException("설치 메타데이터 크기 제한을 초과했습니다.");
            using(var memory=new MemoryStream())
            {
                var buffer=new byte[8192];int n;
                while(true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    n=input.Read(buffer,0,buffer.Length);
                    if(n==0)break;
                    if(memory.Length+n>MaximumBytes)
                        throw new InvalidDataException("설치 메타데이터가 1MiB를 초과했습니다.");
                    memory.Write(buffer,0,n);
                }
                cancellation.ThrowIfCancellationRequested();
                if(declared>=0&&memory.Length!=declared)
                    throw new IOException("설치 메타데이터 응답 길이가 다릅니다.");
                return memory.ToArray();
            }
        }
        static T Verify<T>(byte[] bytes,string sha,Action<T> validate)
        {
            string actual;
            using(var digest=SHA256.Create())
                actual=BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
            if(!String.Equals(actual,sha,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("설치 메타데이터의 SHA256이 승인값과 다릅니다.");
            var value=Data.Json.Deserialize<T>(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'));
            if(Object.ReferenceEquals(value,null))throw new InvalidDataException("설치 메타데이터가 비어 있습니다.");
            if(validate!=null)validate(value);
            return value;
        }
        internal static T Receive<T>(Func<Stream> open,long declared,string output,string sha,
            Action<T> validate,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            CcmSaveArchive.NoLinks(output);
            if(Data.CheckedAttributes(output).HasValue)
                throw new IOException("설치 메타데이터를 기존 파일 위에 쓸 수 없습니다.");
            using(var parents=new VerifiedRecycle.ParentPins(output))
            {
                byte[] bytes;
                using(var input=open())bytes=ReadBytes(input,declared,cancellation);
                var value=Verify(bytes,sha,validate);
                cancellation.ThrowIfCancellationRequested();
                string part=Data.Under(Path.GetDirectoryName(output),".install-metadata-"+Guid.NewGuid().ToString("N")+".partial");
                using(var staged=BulkCleanup.CreateDownloadStaging(part))
                {
                    bool published=false;
                    try
                    {
                        staged.Write(bytes,0,bytes.Length);staged.Flush(true);
                        staged.Position=0;
                        if(!String.Equals(Data.HashOpen(staged,cancellation),sha,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("설치 메타데이터 저장 검증 실패.");
                        cancellation.ThrowIfCancellationRequested();parents.Verify();
                        BulkCleanup.RenameVerifiedHandle(staged,output);published=true;
                    }
                    finally
                    {
                        if(!published)try{BulkCleanup.DiscardDownloadStaging(staged);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
                return value;
            }
        }
        // Keep the named approved file and its ancestors pinned for callers
        // that still pass paths to the native author preparation workflow.
        internal sealed class Lease<T>:IDisposable
        {
            readonly VerifiedRecycle.ParentPins parents;
            FileStream stream;
            internal readonly T Value;
            internal Lease(string path,string sha,Action<T> validate,CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();CcmSaveArchive.NoLinks(path);
                parents=new VerifiedRecycle.ParentPins(path);
                try
                {
                    stream=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read);
                    BulkCleanup.FileIdentity(stream);
                    Value=Verify(ReadBytes(stream,stream.Length,cancellation),sha,validate);
                    parents.Verify();
                }
                catch{Dispose();throw;}
            }
            public void Dispose(){if(stream!=null){stream.Dispose();stream=null;}parents.Dispose();}
        }
        internal static Lease<T> Open<T>(string path,string sha,Action<T> validate,CancellationToken cancellation)
        {return new Lease<T>(path,sha,validate,cancellation);}
    }
}
