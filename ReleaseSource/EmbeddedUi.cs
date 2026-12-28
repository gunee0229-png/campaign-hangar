using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace CampaignHangar
{
    internal static class EmbeddedUi
    {
        static readonly Lazy<Dictionary<string,byte[]>> content=new Lazy<Dictionary<string,byte[]>>(Load);
        static Dictionary<string,byte[]> Load()
        {
            var result=new Dictionary<string,byte[]>(StringComparer.Ordinal);
            using(var stream=typeof(EmbeddedUi).Assembly.GetManifestResourceStream("CampaignHangar.EmbeddedUi"))
            using(var reader=new BinaryReader(stream,new UTF8Encoding(false,true)))
            {
                int count=reader.ReadInt32();
                if(count<0||count>2048)throw new InvalidDataException();
                for(int i=0;i<count;i++){
                    string name=reader.ReadString();
                    int size=reader.ReadInt32();
                    if(size<0||size>16777216||size>stream.Length-stream.Position)throw new InvalidDataException();
                    byte[] data=reader.ReadBytes(size);
                    if(data.Length!=size)throw new EndOfStreamException();
                    result.Add(name,data);
                }
                if(stream.Position!=stream.Length)throw new InvalidDataException();
            }
            return result;
        }
        internal static byte[] Read(string path)
        {
            byte[] data;
            return content.Value.TryGetValue(path,out data)?data:null;
        }
        static string TypeOf(string name)
        {
            switch(Path.GetExtension(name).ToLowerInvariant()){
                case ".js":return "text/javascript; charset=utf-8";
                case ".css":return "text/css; charset=utf-8";
                case ".html":return "text/html; charset=utf-8";
                case ".svg":return "image/svg+xml";
                case ".woff":return "font/woff";
                case ".woff2":return "font/woff2";
                case ".jpg":case ".jpeg":return "image/jpeg";
                case ".ico":return "image/x-icon";
                case ".webp":return "image/webp";
                case ".png":return "image/png";
                default:throw new InvalidDataException();
            }
        }
        internal static void Map(CoreWebView2 core,string root)
        {
            if(content.Value.Count==0){
                core.SetVirtualHostNameToFolderMapping("hangar-live.test",root,CoreWebView2HostResourceAccessKind.DenyCors);
                return;
            }
            // A mapped WebView2 host bypasses WebResourceRequested. Serve
            // only exact package names when supplemental content is present.
            var allowed=new HashSet<string>(AppUpdate.Files,StringComparer.Ordinal);
            core.AddWebResourceRequestedFilter("https://hangar-live.test/*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.Document);
            core.WebResourceRequested+=(sender,e)=>{
                Uri uri;
                if(e.Request.Method!="GET"||!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out uri)||
                    uri.Scheme!="https"||uri.Host!="hangar-live.test"||!uri.IsDefaultPort||uri.UserInfo.Length!=0)return;
                string key=Uri.UnescapeDataString(uri.AbsolutePath.Substring(1));
                byte[] data=Read(key);
                if(data==null&&allowed.Contains("assets/ui-hub/"+key)){
                    try{
                        string path=Path.Combine(root,key.Replace('/','\\'));
                        CcmSaveArchive.NoLinks(path);
                        data=File.ReadAllBytes(path);
                    }catch(IOException){}catch(UnauthorizedAccessException){}
                }
                if(data==null){
                    e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Cache-Control: no-store");
                    return;
                }
                e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(data,false),200,"OK",
                    "Content-Type: "+TypeOf(key)+"\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nCross-Origin-Resource-Policy: same-origin");
            };
        }
    }
}