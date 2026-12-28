using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace CampaignHangar
{
    public sealed class ThumbnailStore : IDisposable
    {
        readonly string root;
        readonly SemaphoreSlim slots = new SemaphoreSlim(3);
        sealed class CachedBitmap
        {
            internal readonly Bitmap Image;
            internal readonly long Bytes;
            internal CachedBitmap(Bitmap image)
            { Image=image; Bytes=(long)image.Width*image.Height*4; }
        }
        sealed class Entry
        {
            internal Task<CachedBitmap> Load;
            internal int Users;
            internal long LastUse;
        }
        sealed class LoadGate
        {
            internal readonly SemaphoreSlim Semaphore=new SemaphoreSlim(1,1);
            internal int Users;
        }
        readonly Dictionary<Tuple<string,Size>, Entry> pending = new Dictionary<Tuple<string,Size>, Entry>();
        // Different display sizes share the same original file/download.
        readonly Dictionary<string,LoadGate> originalGates=new Dictionary<string,LoadGate>();
        readonly Func<string,MemoryStream> fetch;
        readonly long maxDecodedBytes;
        readonly int maxDecodedEntries;
        long clock;
        bool disposed;
        public ThumbnailStore(string directory) : this(directory, Fetch) { }
        internal ThumbnailStore(string directory, Func<string,MemoryStream> fetchImage,
            long decodedBytes=48L*1024*1024,int decodedEntries=32)
        {
            if(decodedBytes<0||decodedEntries<0)throw new ArgumentOutOfRangeException("decodedBytes");
            root = directory; fetch = fetchImage;
            maxDecodedBytes=decodedBytes; maxDecodedEntries=decodedEntries;
            Directory.CreateDirectory(root);
        }
        // A returned image belongs to its caller, not to the cache.
        public Task<Image> Get(Campaign item) { return Get(item,Size.Empty); }
        public Task<Image> Get(Campaign item,Size maximum)
        {
            string url = Catalogue.ThumbnailUrl(item);
            if (url == null) throw new InvalidDataException("사이트 썸네일 주소가 없습니다.");
            if(maximum.Width<=0||maximum.Height<=0)maximum=Size.Empty;
            lock (pending)
            {
                if (disposed) throw new ObjectDisposedException("ThumbnailStore");
                Entry entry;
                var fullKey=Tuple.Create(url,Size.Empty);
                var key=Tuple.Create(url,maximum);
                // A full-size template can serve a smaller request. A small
                // template must never stand in for full-resolution artwork.
                if (!pending.TryGetValue(key,out entry)&&!pending.TryGetValue(fullKey,out entry))
                {
                    entry=new Entry{Load=Load(url,maximum)};
                    pending[key]=entry;
                }
                entry.Users++;
                entry.LastUse=++clock;
                return CopyOwned(entry,maximum);
            }
        }
        async Task<Image> CopyOwned(Entry entry,Size maximum)
        {
            try
            {
                var cached=await entry.Load.ConfigureAwait(false);
                return await Task.Run(()=>{
                    lock(pending) { if(disposed)throw new ObjectDisposedException("ThumbnailStore"); }
                    // Do not draw from the same GDI+ object concurrently.
                    // Users pins the template until every copy operation finishes.
                    lock(cached)
                    {
                        if(maximum.IsEmpty||(cached.Image.Width<=maximum.Width&&cached.Image.Height<=maximum.Height))
                            return (Bitmap)cached.Image.Clone();
                        return CopyForDisplay(cached.Image,maximum);
                    }
                }).ConfigureAwait(false);
            }
            finally
            {
                lock(pending)
                {
                    entry.Users--;
                    entry.LastUse=++clock;
                    TrimLocked();
                }
            }
        }
        long DecodedBytesLocked()
        {
            long bytes=0;
            foreach(var entry in pending.Values)
                if(entry.Load.Status==TaskStatus.RanToCompletion)bytes+=entry.Load.Result.Bytes;
            return bytes;
        }
        internal long DecodedBytes {get{lock(pending)return DecodedBytesLocked();}}
        internal int CachedEntries {get{lock(pending)return pending.Count;}}
        void TrimLocked()
        {
            var idle=new List<KeyValuePair<Tuple<string,Size>,Entry>>();
            foreach(var pair in pending)if(pair.Value.Users==0&&pair.Value.Load.IsCompleted)idle.Add(pair);
            idle.Sort((a,b)=>a.Value.LastUse.CompareTo(b.Value.LastUse));
            long bytes=DecodedBytesLocked();
            // Always drop failed tasks first so a later request can retry.
            foreach(var pair in idle)
                if(pair.Value.Load.Status!=TaskStatus.RanToCompletion)pending.Remove(pair.Key);
            foreach(var pair in idle)
            {
                if(pair.Value.Load.Status!=TaskStatus.RanToCompletion)continue;
                if(!disposed&&bytes<=maxDecodedBytes&&pending.Count<=maxDecodedEntries)break;
                var bitmap=pair.Value.Load.Result;
                pending.Remove(pair.Key);
                bytes-=bitmap.Bytes;
                bitmap.Image.Dispose();
            }
        }
        internal static Bitmap CopyForDisplay(Image image,Size maximum)
        {
            if(image==null)return null;
            double scale=maximum.Width>0&&maximum.Height>0?
                Math.Min(1.0,Math.Min((double)maximum.Width/image.Width,(double)maximum.Height/image.Height)):1.0;
            if(scale>=1.0)return new Bitmap(image);
            int width=Math.Max(1,(int)Math.Round(image.Width*scale));
            int height=Math.Max(1,(int)Math.Round(image.Height*scale));
            var result=new Bitmap(width,height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                using(var graphics=Graphics.FromImage(result))
                {
                    graphics.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(image,new Rectangle(0,0,width,height),
                        new Rectangle(0,0,image.Width,image.Height),GraphicsUnit.Pixel);
                }
                return result;
            }
            catch{result.Dispose();throw;}
        }
        async Task<CachedBitmap> Load(string url,Size maximum)
        {
            LoadGate gate;
            lock(pending)
            {
                if(!originalGates.TryGetValue(url,out gate))
                {
                    gate=new LoadGate();
                    originalGates.Add(url,gate);
                }
                gate.Users++;
            }
            await gate.Semaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                await slots.WaitAsync().ConfigureAwait(false);
                try
                {
                return await Task.Run(() =>
                {
                    lock(pending) { if(disposed) throw new ObjectDisposedException("ThumbnailStore"); }
                    string key;
                    using (var sha = SHA256.Create()) key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "");
                    string file = Path.Combine(root, key + "-original.png");
                    bool replaceCorrupt = false;
                    MoveJournalWriter.JournalProof corruptProof=null;
                    Bitmap result = null;
                    CcmSaveArchive.NoLinks(file);
                    if (Data.CheckedAttributes(file).HasValue)
                    {
                        try { result=ReadOriginal(file,maximum,out corruptProof); }
                        catch(Exception error)
                        {
                            if(corruptProof==null||!(error is ArgumentException||error is InvalidDataException||
                                error is System.IO.FileFormatException||error is NotSupportedException))throw;
                            replaceCorrupt=true;
                        }
                    }
                    if(result==null)
                    {
                        using(var raw=fetch(url))
                            PublishBoundOriginal(raw,file,replaceCorrupt?corruptProof:null,true);
                        MoveJournalWriter.JournalProof ignored;
                        result=ReadOriginal(file,maximum,out ignored);
                    }
                    lock (pending)
                    {
                        if (disposed) { result.Dispose(); throw new ObjectDisposedException("ThumbnailStore"); }
                    }
                    return new CachedBitmap(result);
                }).ConfigureAwait(false);
                }
                finally { slots.Release(); }
            }
            finally
            {
                gate.Semaphore.Release();
                lock(pending)
                {
                    if(--gate.Users==0)
                    {
                        originalGates.Remove(url);
                        gate.Semaphore.Dispose();
                    }
                }
            }
        }
        static MemoryStream Fetch(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = 15000; request.ReadWriteTimeout = 15000; request.AllowAutoRedirect = false;
            var raw = new MemoryStream();
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    if (response.StatusCode!=HttpStatusCode.OK || response.ContentLength > 4 * 1024 * 1024)
                        throw new InvalidDataException("썸네일 응답 또는 크기가 올바르지 않습니다.");
                    byte[] buffer = new byte[16384]; int count;
                    while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (raw.Length + count > 4 * 1024 * 1024) throw new InvalidDataException("썸네일이 너무 큽니다.");
                        raw.Write(buffer, 0, count);
                    }
                    if(response.ContentLength>=0&&raw.Length!=response.ContentLength)
                        throw new InvalidDataException("썸네일 응답 길이가 다릅니다.");
                }
                raw.Position = 0;
                return raw;
            }
            catch { raw.Dispose(); throw; }
        }
        static void ValidateDimensions(int width,int height)
        {
            if(width<=0||height<=0||width>8192||height>8192||(long)width*height>30000000)
                throw new InvalidDataException("썸네일 해상도가 너무 큽니다.");
        }
        static Bitmap ReadOriginal(string file,Size maximum,out MoveJournalWriter.JournalProof corruptProof)
        {
            corruptProof=null;CcmSaveArchive.NoLinks(file);
            // Read header dimensions before creating a full GDI bitmap.
            using(var parents=new VerifiedRecycle.ParentPins(file))
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string identity=BulkCleanup.FileIdentity(input);
                Bitmap result=null;
                try
                {
                    var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    var frame=decoder.Frames[0];
                    ValidateDimensions(frame.PixelWidth,frame.PixelHeight);
                    input.Position=0;
                    using(var bitmap=Image.FromStream(input))result=CopyForDisplay(bitmap,maximum);
                    parents.Verify();return result;
                }
                catch(Exception error)
                {
                    if(result!=null)result.Dispose();
                    if(error is ArgumentException||error is InvalidDataException||error is System.IO.FileFormatException||error is NotSupportedException)
                    {
                        input.Position=0;
                        corruptProof=new MoveJournalWriter.JournalProof{identity=identity,sha=Data.HashOpen(input,CancellationToken.None)};
                        parents.Verify();
                    }
                    throw;
                }
            }
        }
        static void PublishBoundOriginal(MemoryStream raw,string file,MoveJournalWriter.JournalProof prior,bool trackOwned)
        {
            CcmSaveArchive.NoLinks(file);Library.RequireOptionalStateProof(file,prior);
            string temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            MoveJournalWriter.JournalProof candidate=null;
            ThumbnailOwnership.Receipt receipt=null;
            try
            {
                using(var parents=new VerifiedRecycle.ParentPins(file))
                using(var output=BulkCleanup.CreateDownloadStaging(temporary))
                {
                    bool ready=false;
                    try
                    {
                        EncodeOriginal(raw,output);output.Flush(true);output.Position=0;
                        candidate=new MoveJournalWriter.JournalProof{identity=BulkCleanup.FileIdentity(output),
                            sha=Data.HashOpen(output,CancellationToken.None)};
                        if(trackOwned&&prior==null)
                            receipt=ThumbnailOwnership.TryCapture(Path.GetFileName(file),output);
                        parents.Verify();ready=true;
                    }
                    finally
                    {
                        if(!ready)try{BulkCleanup.DiscardDownloadStaging(output);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
                // Preserve a damaged cache as evidence; publish only a fully
                // encoded replacement. Never delete an existing good cache.
                var published=StartupRecords.PublishPreparedWithProof(file,prior==null?null:prior.sha,
                    temporary,candidate.sha,prior==null?null:file+".damaged-"+Guid.NewGuid().ToString("N"),prior,candidate);
                if(receipt!=null)
                {
                    receipt.fileIdentity=published.published.identity;
                    ThumbnailOwnership.TryRecord(Path.GetDirectoryName(file),receipt);
                }
            }
            finally
            {
                try
                {
                    if(candidate!=null&&Data.CheckedAttributes(temporary).HasValue)
                        Storage.DeleteExactInstallFile(temporary,candidate.sha,candidate.identity);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        internal static void SaveOriginal(MemoryStream source, string file)
        {
            PublishBoundOriginal(source,file,null,false);
        }
        static void EncodeOriginal(MemoryStream source,Stream output)
        {
            if(source.Length>4*1024*1024)throw new InvalidDataException("썸네일이 너무 큽니다.");
            var decoder = BitmapDecoder.Create(source, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            ValidateDimensions(frame.PixelWidth,frame.PixelHeight);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(frame);
            encoder.Save(output);
        }
        public void Dispose()
        {
            // Active copies finish (or reject) before their template is freed.
            // Caller-owned images remain valid even after the store closes.
            lock (pending) { disposed = true; TrimLocked(); }
        }
    }

    // Only files generated by our fetch/publish path acquire cleanup
    // receipts. Existing files (even correctly named PNGs) are not adopted.
    // Receipts contain no external paths or credentials.
    internal static class ThumbnailOwnership
    {
        internal sealed class Receipt
        {
            public int schema {get;set;}
            public string id {get;set;}
            public string name {get;set;}
            public long bytes {get;set;}
            public string sha256 {get;set;}
            public string fileIdentity {get;set;}
        }
        static readonly Regex NamePattern=new Regex(@"\A[A-F0-9]{64}-original\.png\z",RegexOptions.CultureInvariant);
        static readonly Regex IdPattern=new Regex(@"\A[a-f0-9]{32}\z",RegexOptions.CultureInvariant);
        static readonly Regex HashPattern=new Regex(@"\A[a-f0-9]{64}\z",RegexOptions.CultureInvariant);
        static readonly Regex IdentityPattern=new Regex(@"\A[A-F0-9]{8}(:[A-F0-9]{8}){4}\z",RegexOptions.CultureInvariant);
        const int MaxReceipts=8192,MaxReceiptBytes=4096;
        static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=MaxReceiptBytes,RecursionLimit=8};}
        static bool Valid(Receipt r)
        {
            return r!=null&&r.schema==1&&IdPattern.IsMatch(r.id??"")&&NamePattern.IsMatch(r.name??"")&&
                r.bytes>0&&r.bytes<=256L*1024*1024&&HashPattern.IsMatch(r.sha256??"")&&IdentityPattern.IsMatch(r.fileIdentity??"");
        }
        static string Ledger(string root){return Data.Under(root,".hangar-owned");}
        static string ReceiptPath(string root,string id)
        {
            if(!IdPattern.IsMatch(id??""))throw new InvalidDataException("Invalid thumbnail receipt identifier.");
            return Data.Under(Ledger(root),id+".json");
        }
        internal static Receipt TryCapture(string name,FileStream output)
        {
            try
            {
                output.Position=0;
                var r=new Receipt {schema=1,id=Guid.NewGuid().ToString("N"),name=name,bytes=output.Length,
                    fileIdentity=BulkCleanup.FileIdentity(output),sha256=Data.HashOpen(output,CancellationToken.None)};
                return Valid(r)?r:null;
            }
            catch(Exception error)
            {
                if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is NotSupportedException||error is InvalidOperationException))throw;
                return null; // Receipt failure must not break image loading.
            }
        }
        static void VerifyFile(string root,Receipt receipt,Action<FileStream> action)
        {
            if(!Valid(receipt))throw new InvalidDataException("Invalid thumbnail generation receipt.");
            string file=Data.Under(root,receipt.name);
            CcmSaveArchive.NoLinks(file);
            using(var f=new FileStream(Data.IoPath(file),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                BulkCleanup.VerifyArtifact(f,receipt.bytes,receipt.sha256,receipt.fileIdentity);
                if(action!=null)action(f);
            }
        }
        internal static void TryRecord(string root,Receipt receipt)
        {
            try
            {
                VerifyFile(root,receipt,f=>{
                    string folder=Ledger(root);CcmSaveArchive.NoLinks(folder);
                    Directory.CreateDirectory(Data.IoPath(folder));
                    string path=ReceiptPath(root,receipt.id);CcmSaveArchive.NoLinks(path);
                    byte[] raw=new UTF8Encoding(false,true).GetBytes(Serializer().Serialize(receipt));
                    using(var record=new FileStream(Data.IoPath(path),FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
                    {record.Write(raw,0,raw.Length);record.Flush(true);}
                });
            }
            catch(Exception error)
            {
                if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is NotSupportedException||error is InvalidOperationException))throw;
                // Keep the cache, but leave it unowned for cleanup.
            }
        }
        static Receipt Read(string root,string id)
        {
            string path=ReceiptPath(root,id);CcmSaveArchive.NoLinks(path);
            using(var f=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length<1||f.Length>MaxReceiptBytes)throw new InvalidDataException("Invalid thumbnail receipt length.");
                using(var reader=new StreamReader(f,new UTF8Encoding(false,true),false))
                {
                    var r=Serializer().Deserialize<Receipt>(reader.ReadToEnd());
                    if(!Valid(r)||r.id!=id)throw new InvalidDataException("Invalid thumbnail generation receipt.");
                    return r;
                }
            }
        }
        internal static List<Receipt> Scan(string root)
        {
            var result=new List<Receipt>();
            string folder=Ledger(root);
            CcmSaveArchive.NoLinks(folder);
            if(!Directory.Exists(Data.IoPath(folder)))return result;
            var ids=Directory.EnumerateFiles(Data.IoPath(folder),"*.json",SearchOption.TopDirectoryOnly)
                .Select(x=>Path.GetFileNameWithoutExtension(x)).Take(MaxReceipts+1).ToList();
            if(ids.Count>MaxReceipts)return result; // Bound malformed or huge ledgers.
            foreach(var id in ids.OrderBy(x=>x,StringComparer.Ordinal))
            {
                if(!IdPattern.IsMatch(id))continue;
                try
                {
                    var r=Read(root,id);
                    VerifyFile(root,r,null);
                    result.Add(r);
                }
                catch(Exception error)
                {
                    if(!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is InvalidOperationException||error is NotSupportedException))throw;
                }
            }
            return result.GroupBy(r=>r.name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single()).ToList();
        }
        internal static void Remove(string root,Receipt approved,BulkCleanupJournal journal)
        {
            if(!Valid(approved))throw new InvalidDataException("Invalid approved thumbnail.");
            var current=Read(root,approved.id);
            if(!Data.SameState(current,approved))throw new IOException("썸네일 생성 기록이 변경되었습니다.");
            string file=Data.Under(root,approved.name);
            BulkCleanup.RecycleVerifiedArtifact(file,approved.bytes,approved.sha256,approved.fileIdentity,journal,"thumbnail");
            journal.Record("thumbnail-removed",new {approved.name,approved.id,approved.bytes,approved.sha256});
            // Keep the historical receipt. It cannot authorize a new file
            // with the same name because the file identity must also match.
        }
    }
}
