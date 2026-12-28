using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace CampaignHangar
{
    // Measured work only. One instance is one stable phase; filenames are
    // detail text, so changing a file does not reset the elapsed/rate sample.
    internal sealed class AuthorInstallProgress
    {
        readonly Action<WorkProgress> notify;
        readonly string key, stage;
        readonly long total;
        readonly bool bytes;
        readonly Stopwatch clock = Stopwatch.StartNew();
        long sentAt = -1000;
        string detail;
        internal long Completed { get; private set; }

        internal AuthorInstallProgress(Action<WorkProgress> notify, string key,
            string stage, long total, bool bytes = true)
        {
            this.notify = notify; this.key = key; this.stage = stage;
            this.total = Math.Max(0, total); this.bytes = bytes;
            Report(0, null, true);
        }
        internal void Report(long completed, string text = null, bool force = false)
        {
            if (completed < 0 || (total > 0 && completed > total))
                throw new InvalidDataException("처리한 파일 크기가 예정된 작업량과 다릅니다.");
            Completed = completed;
            if (text != null) detail = text;
            long now = clock.ElapsedMilliseconds;
            if (!force && completed != total && now - sentAt < 250) return;
            sentAt = now;
            if (notify != null) notify(new WorkProgress(stage, completed, total, bytes) {
                phaseKey = key, detail = detail
            });
        }
        internal void Add(long amount)
        {
            if (amount < 0) throw new InvalidDataException("처리량이 올바르지 않습니다.");
            Report(checked(Completed + amount));
        }
        internal string HashFile(string path, CancellationToken cancellation, string text)
        {
            long offset = Completed;
            string result = Data.Hash(path, cancellation,
                (done, size) => Report(checked(offset + done), text));
            Report(Completed, text, true);
            return result;
        }
        internal string HashOpen(Stream stream,CancellationToken cancellation,string text)
        {
            long offset=Completed;
            string result=Data.HashOpen(stream,cancellation,
                (done,size)=>Report(checked(offset+done),text));
            Report(Completed,text,true);
            return result;
        }
        internal static string Size(long bytes)
        {
            if (bytes >= 1000000000L) return (bytes / 1000000000.0).ToString("0.00") + " GB";
            if (bytes >= 1000000L) return (bytes / 1000000.0).ToString("0.0") + " MB";
            return (bytes / 1000.0).ToString("0.0") + " KB";
        }
        byte[] copyBuffer;
        internal void CopyFile(string source, string destination, CancellationToken cancellation)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (var input = new FileStream(Data.IoPath(source), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(Data.IoPath(destination), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = copyBuffer??(copyBuffer=new byte[1024*1024]); int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n); Add(n);
                }
            }
        }
        internal string CopyFileOwned(Storage.InstallWorkScope scope,string source,string destination,
            string expected,CancellationToken cancellation,bool countHash)
        {
            CcmSaveArchive.NoLinks(source);
            scope.PrepareParent(destination);
            using(var sourceParents=new VerifiedRecycle.ParentPins(source))
            using(var destinationParents=new VerifiedRecycle.ParentPins(destination))
            using(var input=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=BulkCleanup.CreateDownloadStaging(destination))
            {
                bool recorded=false;
                try
                {
                    string sourceIdentity=BulkCleanup.FileIdentity(input);
                    var buffer=copyBuffer??(copyBuffer=new byte[1024*1024]);int n;
                    while((n=input.Read(buffer,0,buffer.Length))>0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        output.Write(buffer,0,n);Add(n);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    output.Flush(true);output.Position=0;
                    string actual=countHash?HashOpen(output,cancellation,Path.GetFileName(destination)):
                        Data.HashOpen(output,cancellation);
                    if(actual!=expected)throw new IOException("설치 준비 파일의 검증값이 다릅니다: "+destination);
                    sourceParents.Verify();destinationParents.Verify();
                    scope.RecordOpen(destination,output,actual);recorded=true;
                    return sourceIdentity;
                }
                finally
                {
                    if(!recorded)try{BulkCleanup.DiscardDownloadStaging(output);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
    }
}
