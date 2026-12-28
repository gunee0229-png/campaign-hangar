using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml;

namespace CampaignHangar
{
    // Non-CCM archives are never sent through the CCM parser.  This reader only
    // inspects ZIP directory entries; no installer, executable or script runs.
    public sealed class StandaloneZipFile
    {
        public string Entry { get; set; }
        public string GamePath { get; set; }
        public long Bytes { get; set; }
        public bool IsMap { get; set; }
        public bool IsModArchive { get; set; }
    }
    public sealed class StandaloneZipChoice
    {
        public string Kind { get; set; } // map, episodes, author-launcher
        public string Entry { get; set; }
        public string[] Episodes { get; set; }
        public string Title { get; set; }
        public override string ToString() { return Title; }
    }
    public sealed class StandaloneZipPackage
    {
        public string Zip { get; set; }
        public string Name { get; set; }
        public List<StandaloneZipFile> GameFiles { get; set; }
        public List<StandaloneZipChoice> Choices { get; set; }
        public long TotalBytes { get; set; }
        public List<StandaloneZipChoice> OtherMapChoices { get; set; }
        public List<StandaloneZipFile> DirectoryMaps { get; set; }
        public List<string> IgnoredOptionalEntries { get; set; }
        internal string PreviewSha256 { get; set; }
        internal LocalDeltaImport.Prepared Prepared { get; set; }
        internal string MapLayoutDescription { get; set; }
    }
    public sealed class StandaloneZipResult
    {
        public Campaign Campaign { get; set; }
        public bool AlreadyLinked { get; set; }
        public int CreatedFiles { get; set; }
        public string PreviousBackup { get; set; }
        public List<string> CleanupWarnings { get; set; }
        public StandaloneZipResult() { CleanupWarnings=new List<string>(); }
    }
    public sealed class StandaloneExistingMaps
    {
        public string Launcher { get; set; }
        public string Folder { get; set; }
        public int MapCount { get; set; }
        public int DifferentFileCount { get; set; }
    }
    // The ZIP index is read before hashing begins. During extraction, each
    // raw byte advances the SHA once; skipped headers/entries are filled in
    // order. Seeking backwards remains valid without hashing a byte twice.
    // Only one bounded buffer is retained, never archive contents in RAM.
    internal sealed class StandaloneArchiveHashStream : Stream
    {
        readonly FileStream input;
        readonly SHA256 hash;
        readonly byte[] buffer=new byte[1024*1024];
        long position,hashed,cacheStart;
        int cacheCount;
        bool enabled,finished;
        string digest;
        internal StandaloneArchiveHashStream(string path)
        {
            input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.SequentialScan);
            try{hash=SHA256.Create();}catch{input.Dispose();throw;}
        }
        internal void BeginPayload(){enabled=true;}
        void HashNextBlock()
        {
            input.Position=hashed;cacheStart=hashed;
            cacheCount=input.Read(buffer,0,(int)Math.Min(buffer.Length,input.Length-hashed));
            if(cacheCount==0&&hashed<input.Length)throw new EndOfStreamException("ZIP 원본이 해시 확인 중 변경됐습니다.");
            if(cacheCount>0){hash.TransformBlock(buffer,0,cacheCount,buffer,0);hashed+=cacheCount;}
        }
        internal string FinishHash()
        {
            if(finished)return digest;
            while(hashed<input.Length)HashNextBlock();
            hash.TransformFinalBlock(new byte[0],0,0);
            digest=BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
            finished=true;return digest;
        }
        public override int Read(byte[] data,int offset,int count)
        {
            if(data==null)throw new ArgumentNullException("data");
            if(offset<0||count<0||offset>data.Length-count)throw new ArgumentOutOfRangeException();
            if(count==0||position>=input.Length)return 0;
            if(!enabled){input.Position=position;int read=input.Read(data,offset,count);position+=read;return read;}
            int copied=0;
            while(copied<count&&position<input.Length)
            {
                if(position>=cacheStart&&position<cacheStart+cacheCount)
                {
                    int part=(int)Math.Min(count-copied,cacheStart+cacheCount-position);
                    Buffer.BlockCopy(buffer,(int)(position-cacheStart),data,offset+copied,part);
                    position+=part;copied+=part;continue;
                }
                if(position>=hashed&&!finished){HashNextBlock();continue;}
                // A backwards seek outside the retained block is already
                // covered by SHA. Read it without changing that digest.
                input.Position=position;
                int wanted=(int)Math.Min(count-copied,hashed-position);
                int read=input.Read(data,offset+copied,wanted);
                if(read==0)break;position+=read;copied+=read;
            }
            return copied;
        }
        public override bool CanRead{get{return input.CanRead;}}
        public override bool CanSeek{get{return input.CanSeek;}}
        public override bool CanWrite{get{return false;}}
        public override long Length{get{return input.Length;}}
        public override long Position{get{return position;}set{if(value<0)throw new ArgumentOutOfRangeException();position=value;}}
        public override long Seek(long offset,SeekOrigin origin)
        {
            long target=origin==SeekOrigin.Begin?offset:origin==SeekOrigin.Current?checked(position+offset):origin==SeekOrigin.End?checked(input.Length+offset):-1;
            if(target<0)throw new IOException("음수 ZIP 위치는 사용할 수 없습니다.");
            position=target;return position;
        }
        public override void Flush(){input.Flush();}
        public override void Write(byte[] data,int offset,int count){throw new NotSupportedException();}
        public override void SetLength(long value){throw new NotSupportedException();}
        protected override void Dispose(bool disposing)
        {if(disposing){input.Dispose();hash.Dispose();Array.Clear(buffer,0,buffer.Length);}base.Dispose(disposing);}
    }
    public static class StandaloneZip
    {
        // Never make users resolve a launcher we can identify with certainty.
        // Ambiguous archives still require an explicit choice; order in a ZIP
        // is not proof that the first map is the correct entry point.
        public static StandaloneZipChoice PreferredChoice(StandaloneZipPackage package)
        {
            if (package == null || package.Choices == null || package.Choices.Count == 0) return null;
            if (package.Choices.Count == 1) return package.Choices[0];
            var episodes=package.Choices.Where(c=>c.Kind=="episodes").ToList();
            if (episodes.Count==1 && package.Choices.All(c=>c.Kind=="episodes" || c.Kind=="map")) return episodes[0];
            var strong=package.Choices.Where(c=>c.Kind=="map" &&
                Regex.IsMatch(Path.GetFileName(c.Entry),
                    @"^(?:launcher|campaign[ _.-]?launcher|mission[ _.-]?launcher|start)[.]sc2map$",
                    RegexOptions.IgnoreCase)).ToList();
            return strong.Count==1 ? strong[0] : null;
        }
        internal static bool CleanupRetained(Action action,List<string> warnings,string location)
        {
            try { action(); return true; }
            catch(IOException) { if(warnings!=null)warnings.Add(location); return false; }
            catch(UnauthorizedAccessException) { if(warnings!=null)warnings.Add(location); return false; }
        }
        public static IEnumerable<StandaloneZipFile> MapResources(StandaloneZipPackage package)
        {
            return package.GameFiles.Where(f=>f.IsMap).Concat(package.DirectoryMaps??new List<StandaloneZipFile>());
        }
        public static IEnumerable<StandaloneZipChoice> SelectableChoices(StandaloneZipPackage package)
        {
            return package.Choices.Concat(package.OtherMapChoices??new List<StandaloneZipChoice>());
        }
        internal static string[] MissingMapDependencies(byte[] documentInfo,string gameRoot)
        {
            if(documentInfo==null||documentInfo.Length==0)return new string[0];
            var settings=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,
                XmlResolver=null,MaxCharactersInDocument=2*1024*1024};
            var document=new XmlDocument {XmlResolver=null};
            using(var stream=new MemoryStream(documentInfo))
            using(var reader=XmlReader.Create(stream,settings))document.Load(reader);
            var builtins=new HashSet<string>(new[]{"core","liberty","libertymulti","libertystory",
                "swarm","swarmmulti","swarmstory","void","voidmulti","voidstory","novastory",
                "novacampaign","novacovertops","novastoryassets","alliedcommanders","war3"},StringComparer.OrdinalIgnoreCase);
            var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(XmlNode node in document.SelectNodes("//Dependencies/Value"))
                foreach(Match match in Regex.Matches(node.InnerText,@"file:([^,;]+)",RegexOptions.IgnoreCase))
                {
                    string relative=match.Groups[1].Value.Trim().Replace('\\','/');
                    Parts(relative);
                    string path=Data.Under(gameRoot,relative);
                    if(relative.StartsWith("Campaigns/",StringComparison.OrdinalIgnoreCase)&&
                        relative.EndsWith(".SC2Campaign",StringComparison.OrdinalIgnoreCase)&&
                        builtins.Contains(Path.GetFileNameWithoutExtension(path)))continue;
                    if(!relative.StartsWith("Mods/",StringComparison.OrdinalIgnoreCase)||
                        !relative.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("지원하지 않는 맵 의존성 경로입니다: "+relative);
                    // Exact client-managed Co-op module paths resolve from CASC.
                    // Do not require loose copies or exempt similarly named custom mods.
                    if(relative.Equals("Mods/StarCoop/StarCoop.SC2Mod",StringComparison.OrdinalIgnoreCase)||
                        relative.Equals("Mods/StarCoop/Commanders/EgonStetmann.SC2Mod",StringComparison.OrdinalIgnoreCase))continue;
                    if(builtins.Contains(Path.GetFileNameWithoutExtension(path))&&
                        relative.Equals("Mods/"+Path.GetFileName(path),StringComparison.OrdinalIgnoreCase))continue;
                    if(!File.Exists(Data.IoPath(path))&&!Directory.Exists(path))missing.Add(relative);
                }
            return missing.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal static void RequireMapDependencies(string map,string gameRoot)
        {
            var missing=MissingMapDependencies(StormMpq.ReadOnlyDocumentInfo(map),gameRoot);
            if(missing.Length>0)throw new InvalidOperationException("필요한 모드가 설치되지 않았습니다.\n\n"+
                String.Join("\n",missing)+"\n\n제작자 원본의 공용 모드 묶음을 설치한 뒤 다시 실행해 주세요.");
        }
        const long MaxEntry = 5L * 1024 * 1024 * 1024;
        const long MaxTotal = 16L * 1024 * 1024 * 1024;
        const int MaxEntries = 20000;
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

        internal static string[] Parts(string entry)
        {
            entry=(entry??"").Replace('\\','/');
            if (String.IsNullOrWhiteSpace(entry) || entry.Length > 32700 ||
                entry.StartsWith("/", StringComparison.Ordinal) || entry.Contains(":"))
                throw new InvalidDataException("전용 ZIP에 안전하지 않은 파일 경로가 있습니다: " + entry);
            string[] parts = entry.TrimEnd('/').Split('/');
            if (parts.Length > 512 || parts.Any(part => part.Length > 255 || String.IsNullOrWhiteSpace(part) || part == "." || part == ".." ||
                part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part.Split('.')[0], "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase)))
                throw new InvalidDataException("전용 ZIP에 경로 탈출 또는 지원되지 않는 이름이 있습니다: " + entry);
            return parts;
        }
        internal static string GamePath(string[] parts, string packageFolder)
        {
            // Odyssey's two act bundles ship the same launcher twice.  The
            // original launcher loads missions from Maps/Odyssey, not from
            // the archive's Odyssey/Odyssey/Act ... wrapper directories.
            if (parts.Length == 4 &&
                String.Equals(parts[0], "Odyssey", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(parts[1], "Odyssey", StringComparison.OrdinalIgnoreCase) &&
                (String.Equals(parts[2], "Odyssey Campaign Act I + Launcher", StringComparison.OrdinalIgnoreCase) ||
                 String.Equals(parts[2], "Odyssey Campaign Act II 01-13 + Launcher", StringComparison.OrdinalIgnoreCase)) &&
                parts[3].EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase))
                return "Maps/Odyssey/" + parts[3];
            // A directory-backed .SC2Mod contains all its original relative
            // members; a packed .SC2Mod is one file. Never flatten its contents.
            int mod = Array.FindIndex(parts, p => p.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase));
            if (mod >= 0)
            {
                // This author's bundle puts VBPMOD beside the maps, while its
                // DocumentInfo requires Mods/VBP/VBPMOD.SC2Mod. Preserve that
                // declared layout; other bundles keep their original routing.
                if(String.Equals(parts[mod],"VBPMOD.SC2Mod",StringComparison.OrdinalIgnoreCase)&&
                    parts.Take(mod).Any(p=>String.Equals(p,"War Without Rules",StringComparison.OrdinalIgnoreCase)))
                    return "Mods/VBP/"+String.Join("/",parts.Skip(mod));
                int explicitMods = Array.FindIndex(parts, p => String.Equals(p, "Mods", StringComparison.OrdinalIgnoreCase));
                return "Mods/" + String.Join("/", parts.Skip(explicitMods >= 0 && explicitMods < mod ? explicitMods + 1 : mod));
            }
            int map=Array.FindIndex(parts,p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase));
            if(map<0)return null;
            var members=parts.Skip(map+1).ToArray();
            parts=parts.Take(map+1).ToArray();
            int maps = Array.FindIndex(parts, p => String.Equals(p, "Maps", StringComparison.OrdinalIgnoreCase));
            string suffix;
            if (maps >= 0) suffix = String.Join("/", parts.Skip(maps + 1));
            else if (parts.Length == 1) suffix = packageFolder + "/" + parts[0];
            else if (String.Equals(parts[0], "Campaign", StringComparison.OrdinalIgnoreCase))
                suffix = packageFolder + "/" + String.Join("/", parts);
            else suffix = String.Join("/", parts);
            // CCM owns Maps/Campaign. A non-CCM ZIP cannot write into it.
            if (suffix.StartsWith("Campaign/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("전용 ZIP이 CCM 공용 Maps/Campaign 폴더를 덮을 수 없습니다.");
            return "Maps/" + suffix+(members.Length==0?"":"/"+String.Join("/",members));
        }
        internal static bool IsLauncher(string entry)
        {
            string name=Path.GetFileNameWithoutExtension(entry);
            return name.IndexOf("launcher", StringComparison.OrdinalIgnoreCase) >= 0 ||
                Regex.IsMatch(name,@"^(?:main[ _.-]?menu|campaign[ _.-]?menu|mission[ _.-]?(?:select|selection)|campaign[ _.-]?(?:select|selection)|start)$",RegexOptions.IgnoreCase);
        }
        // Some author/review archives wrap map trees in arbitrary packaging
        // folders. Keep the automatic mapping by default; allow an explicit
        // user-selected relative map layout without changing the input ZIP.
        static string[] MapRelativeParts(string entry)
        {
            var parts=Parts(entry);
            int maps=Array.FindIndex(parts,p=>IgnoreCase.Equals(p,"Maps"));
            return maps<0?parts:parts.Skip(maps+1).ToArray();
        }
        internal static bool CanReviewMapLayout(StandaloneZipPackage package)
        {
            if(package.Prepared!=null&&!package.Prepared.AllowMapLayout)return false;
            var maps=MapResources(package).ToArray();
            return maps.Length>0&&maps.Any(m=>!m.Entry.Replace('\\','/').StartsWith("Maps/",StringComparison.OrdinalIgnoreCase));
        }
        internal static int MapLayoutMaxStrip(StandaloneZipPackage package)
        {
            return MapResources(package).Select(m=>MapRelativeParts(m.Entry).Length-1).DefaultIfEmpty(0).Min();
        }
        internal static Dictionary<StandaloneZipFile,string> PreviewMapLayout(StandaloneZipPackage package,int strip,string folder)
        {
            if(!CanReviewMapLayout(package)||strip<0||strip>MapLayoutMaxStrip(package))
                throw new InvalidDataException("이 ZIP은 사용자 지정 맵 경로를 지원하지 않습니다.");
            folder=folder??"";
            string[] prefix=folder.Length==0?new string[0]:Parts(folder);
            if(prefix.Any(p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Maps 아래의 일반 폴더 경로만 입력해 주세요.");
            var changed=new Dictionary<StandaloneZipFile,string>();
            var roots=new HashSet<string>(IgnoreCase);
            foreach(var map in MapResources(package))
            {
                var parts=prefix.Concat(MapRelativeParts(map.Entry).Skip(strip)).ToArray();
                if(parts.Length==0||IgnoreCase.Equals(parts[0],"Campaign")||
                    parts.Take(parts.Length-1).Any(p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase))||
                    !parts.Last().EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("기본 캠페인 또는 잘못된 맵 경로는 지정할 수 없습니다.");
                string target="Maps/"+String.Join("/",parts);
                Parts(target);
                if(!roots.Add(target))throw new InvalidDataException("동일한 설치 경로에 맵이 중복됩니다: "+target);
                changed.Add(map,target);
                string entry=map.Entry.Replace('\\','/');
                foreach(var child in package.GameFiles.Where(f=>f.Entry.Replace('\\','/').StartsWith(entry+"/",StringComparison.OrdinalIgnoreCase)))
                {
                    string suffix=child.Entry.Replace('\\','/').Substring(entry.Length+1);
                    string destination=target+"/"+String.Join("/",Parts(suffix));
                    Parts(destination);
                    if(changed.ContainsKey(child))throw new InvalidDataException("맵 폴더 소유 범위가 중복됩니다.");
                    changed.Add(child,destination);
                }
            }
            var files=package.GameFiles.Select(f=>changed.ContainsKey(f)?changed[f]:f.GamePath).ToArray();
            var unique=new HashSet<string>(files,IgnoreCase);
            if(unique.Count!=files.Length)throw new InvalidDataException("파일 설치 경로가 중복됩니다.");
            foreach(string path in files)
            {
                var parts=Parts(path);
                for(int i=1;i<parts.Length;i++)
                    if(unique.Contains(String.Join("/",parts.Take(i))))throw new InvalidDataException("파일·폴더 설치 경로가 충돌합니다.");
            }
            return changed;
        }
        internal static void ApplyMapLayout(StandaloneZipPackage package,int strip,string folder)
        {
            var paths=PreviewMapLayout(package,strip,folder);
            foreach(var pair in paths)pair.Key.GamePath=pair.Value;
            package.MapLayoutDescription="제작자 설치 경로 · Maps/"+(String.IsNullOrEmpty(folder)?"":folder.Replace('\\','/')+"/")+
                " · ZIP 상위 폴더 "+strip+"단계 제외";
        }
        public static StandaloneZipPackage Inspect(string path)
        {
            var package = new StandaloneZipPackage { Zip = Data.DisplayPath(Data.IoPath(path)),
                Name = Path.GetFileNameWithoutExtension(path), GameFiles = new List<StandaloneZipFile>(),
                Choices = new List<StandaloneZipChoice>(), OtherMapChoices = new List<StandaloneZipChoice>(), DirectoryMaps = new List<StandaloneZipFile>(), IgnoredOptionalEntries = new List<string>() };
            // Root-level maps belong in an isolated named campaign folder.
            // Dropping The Dark Story.zip must never scatter tMission_*.SC2Map
            // into the shared Maps root or overwrite an existing translation.
            Parts(package.Name + "/Launcher.SC2Map");
            using (var source = new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,
                FileShare.Read,1024*1024,FileOptions.SequentialScan))
            using (var zip = Data.OpenCampaignZip(source,MaxEntries))
            {
                if(zip.Entries.Any(LocalDeltaImport.ExternalRootEntry))throw new InvalidDataException("외부 연동형 번역 ZIP은 일반 전용 설치를 지원하지 않습니다.");
                if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("전용 ZIP 파일 수가 안전 한도를 초과했습니다.");
                var names = new HashSet<string>(IgnoreCase);
                foreach (var entry in zip.Entries)
                {
                    string[] parts;
                    try { parts=Parts(entry.FullName); }
                    catch(InvalidDataException)
                    {
                        var namesInEntry=entry.FullName.Replace('\\','/').Split('/');
                        bool resource=namesInEntry.Any(p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||
                            p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase));
                        bool executable=namesInEntry.Last().EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
                        if(resource||executable)throw;
                        // Invalid optional readme names are never written by
                        // map/mod installation. Preserve the source ZIP, skip
                        // only the uninstalled document, not the campaign.
                        package.IgnoredOptionalEntries.Add(entry.FullName);
                        continue;
                    }
                    bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal)||entry.FullName.EndsWith("\\",StringComparison.Ordinal);
                    int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixMode == 0xA000) throw new InvalidDataException("ZIP 내부의 심볼릭 링크를 설치할 수 없습니다.");
                    if (directory) continue;
                    if (!names.Add(String.Join("/",parts)))
                        throw new InvalidDataException("ZIP에 Windows에서 충돌하는 파일명이 중복돼 있습니다.");
                    if (entry.Length < 0 || entry.Length > MaxEntry || package.TotalBytes > MaxTotal - entry.Length)
                        throw new InvalidDataException("전용 ZIP의 압축 해제 크기가 안전 한도를 초과했습니다.");
                    package.TotalBytes += entry.Length;
                    if (entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = GamePath(parts, package.Name);
                    if (target != null)
                    {
                        var previous = package.GameFiles.FirstOrDefault(f =>
                            String.Equals(f.GamePath, target, StringComparison.OrdinalIgnoreCase));
                        if (previous != null)
                        {
                            // Wrapped companion bundles can repeat identical shared
                            // files. Accept byte-identical targets for every campaign.
                            if(previous.Bytes!=entry.Length)
                                throw new InvalidDataException("동일한 설치 경로에 서로 다른 파일이 있습니다: "+target);
                            var first = zip.GetEntry(previous.Entry);
                            if (first == null) throw new InvalidDataException("중복 런처의 원본 항목이 없습니다.");
                            using (var hash = SHA256.Create())
                            using (var stream = first.Open())
                            using (var secondHash = SHA256.Create())
                            using (var secondStream = entry.Open())
                                if (!hash.ComputeHash(stream).SequenceEqual(secondHash.ComputeHash(secondStream)))
                                    throw new InvalidDataException("동일한 설치 경로의 파일 내용이 서로 다릅니다: "+target);
                            continue;
                        }
                        package.GameFiles.Add(new StandaloneZipFile { Entry = entry.FullName, GamePath = target,
                            Bytes = entry.Length, IsMap = parts.Last().EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase),
                            IsModArchive = parts.Last().EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase) });
                    }
                    bool map = parts.Last().EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase);
                    bool exe = parts.Last().EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    if ((map || exe) && IsLauncher(entry.FullName))
                        package.Choices.Add(new StandaloneZipChoice { Entry = entry.FullName,
                            Kind = map ? "map" : "author-launcher",
                            Title = (map ? "시작 맵" : "제작자 EXE") + " · " + entry.FullName });
                }
                // Pin the exact bytes that were structurally inspected.
                source.Position=0;
                package.PreviewSha256=Data.HashOpen(source,System.Threading.CancellationToken.None);
            }
            if (package.GameFiles.GroupBy(f => f.GamePath, IgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidDataException("서로 다른 ZIP 파일이 동일한 게임 설치 경로를 사용합니다.");
            foreach(var file in package.GameFiles)
            {
                string logical=file.Entry.Replace('\\','/');
                var parts=logical.Split('/');
                int component=Array.FindIndex(parts,p=>p.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase));
                if(component<0||component==parts.Length-1)continue;
                int cut=logical.IndexOf(".SC2Map/",StringComparison.OrdinalIgnoreCase)+7;
                string entry=file.Entry.Substring(0,cut);
                if(package.DirectoryMaps.Any(m=>String.Equals(m.Entry,entry,StringComparison.OrdinalIgnoreCase)))continue;
                string target=file.GamePath.Substring(0,file.GamePath.IndexOf(".SC2Map/",StringComparison.OrdinalIgnoreCase)+7);
                package.DirectoryMaps.Add(new StandaloneZipFile {Entry=entry,GamePath=target,IsMap=true});
                if(IsLauncher(logical.Substring(0,cut)))package.Choices.Add(new StandaloneZipChoice {
                    Kind="map",Entry=entry,Title="시작 맵 · "+entry});
            }
            var maps = MapResources(package).ToList();
            if (package.Choices.Count == 0)
            {
                // A campaign can legitimately have no launcher. Keep every
                // playable map available for an explicit choice; ZIP order
                // and a low mission number do not prove the intended start.
                foreach (var map in maps.OrderBy(m=>m.Entry,IgnoreCase))
                    package.Choices.Add(new StandaloneZipChoice { Kind = "map",
                        Entry = map.Entry, Title = (maps.Count==1 ? "단일 시작 맵 · " : "임무 선택 · ") + map.Entry });
            }
            // When the creator supplies exactly three episode launchers, the
            // episode selection menu can link all three without manual browsing.
            var mapLaunchers = package.Choices.Where(c => c.Kind == "map").ToList();
            if (mapLaunchers.Count == 3)
            {
                var episodePaths = new string[3];
                foreach (var choice in mapLaunchers)
                {
                    var match = Regex.Match(Path.GetFileName(choice.Entry),
                        "(?:episode|ep)[ _.-]?([123])", RegexOptions.IgnoreCase);
                    if (match.Success) episodePaths[Int32.Parse(match.Groups[1].Value) - 1] = choice.Entry;
                }
                if (episodePaths.All(p => p != null))
                {
                    package.Choices.RemoveAll(c => c.Kind == "map");
                    package.Choices.Insert(0, new StandaloneZipChoice { Kind = "episodes", Episodes = episodePaths,
                        Entry = episodePaths[0], Title = "에피소드 1·2·3 시작 맵 자동 연결" });
                }
            }
            foreach(var map in maps.OrderBy(m=>m.Entry,IgnoreCase))
                if(!package.Choices.Any(c=>c.Kind=="map"&&c.Entry==map.Entry))
                    package.OtherMapChoices.Add(new StandaloneZipChoice {Kind="map",Entry=map.Entry,
                        Title="다른 시작 맵 · "+map.Entry});
            return package;
        }
        internal static FileStream OpenApprovedZip(StandaloneZipPackage package)
        {
            if(package==null||String.IsNullOrEmpty(package.PreviewSha256))
                throw new InvalidDataException("ZIP 사전 검사 기록이 없습니다. 다시 검사해 주세요.");
            var source=new FileStream(Data.IoPath(package.Zip),FileMode.Open,FileAccess.Read,
                FileShare.Read,1024*1024,FileOptions.SequentialScan);
            try
            {
                if(!String.Equals(Data.HashOpen(source,System.Threading.CancellationToken.None),
                    package.PreviewSha256,StringComparison.Ordinal))
                    throw new InvalidDataException("사전 검사 이후 ZIP이 변경되었습니다. 다시 검사해 주세요.");
                source.Position=0;
                return source;
            }
            catch {source.Dispose();throw;}
        }
        public static StandaloneExistingMaps ExistingMapVariant(StandaloneZipPackage package,
            StandaloneZipChoice choice, string gameRoot)
        {
            if (choice == null || choice.Kind != "map" || !File.Exists(Path.Combine(gameRoot ?? "", "StarCraft II.exe")))
                return null;
            var maps = package.GameFiles.Where(f => f.IsMap).ToList();
            // Only offer reuse of a complete multi-map folder; a single
            // filename collision does not establish campaign identity.
            if (maps.Count < 3) return null;
            var launcher = maps.SingleOrDefault(f => f.Entry == choice.Entry);
            if (launcher == null) return null;
            string launcherPath = Data.Under(gameRoot, launcher.GamePath);
            if (!File.Exists(Data.IoPath(launcherPath))) return null;
            string dir = Path.GetDirectoryName(launcherPath);
            if (maps.Any(f => !String.Equals(Path.GetDirectoryName(Data.Under(gameRoot, f.GamePath)),
                dir, StringComparison.OrdinalIgnoreCase))) return null;
            if (maps.Any(f => !File.Exists(Data.Under(gameRoot, f.GamePath)))) return null;
            // Verify every existing file has the expected game-container
            // signature. A random directory with matching names is insufficient.
            foreach (var map in maps) ExternalCampaigns.ValidateMap(Data.Under(gameRoot, map.GamePath), gameRoot);
            int different = 0;
            using (var archive = Data.OpenCampaignZip(package.Zip,MaxEntries))
            using (var sha = SHA256.Create())
                foreach (var map in maps)
                {
                    string target = Data.Under(gameRoot, map.GamePath);
                    var entry = archive.GetEntry(map.Entry);
                    if (entry == null) throw new InvalidDataException("ZIP 맵 목록을 다시 읽지 못했습니다.");
                    if (new FileInfo(Data.IoPath(target)).Length != map.Bytes) { different++; continue; }
                    using (var stream = entry.Open())
                    {
                        string zipped = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                        if (!String.Equals(zipped, Data.Hash(target), StringComparison.OrdinalIgnoreCase)) different++;
                    }
                }
            return new StandaloneExistingMaps {
                Launcher = launcherPath, Folder = dir, MapCount = maps.Count,
                DifferentFileCount = different
            };
        }
        static void CopyBackup(string source, string destination)
        {
            Directory.CreateDirectory(Data.IoPath(destination));
            var root = Path.GetFullPath(source).TrimEnd('\\') + "\\";
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("기존 폴더에 링크가 있어 안전한 백업을 만들 수 없습니다.");
                Directory.CreateDirectory(Data.Under(destination, dir.Substring(root.Length)));
            }
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("기존 파일에 링크가 있어 안전한 백업을 만들 수 없습니다.");
                string copied = Data.Under(destination, file.Substring(root.Length));
                Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(copied)));
                File.Copy(file, copied, false);
                if (new FileInfo(copied).Length != new FileInfo(Data.IoPath(file)).Length ||
                    !String.Equals(Data.Hash(file), Data.Hash(copied), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("기존 캠페인 백업의 무결성 검증에 실패했습니다: " + file);
            }
        }
        static void RequireUnmanagedFolder(string storageRoot, string gameRoot, string folder)
        {
            string prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            string game = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
            if (!prefix.StartsWith(game, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "Maps", StringComparison.OrdinalIgnoreCase) == false ||
                String.Equals(Path.GetFileName(folder), "Campaign", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("공용 게임 맵이나 CCM 관리 폴더는 이 기능으로 교체하지 않습니다.");
            var state = new Library(storageRoot).Current();
            if ((state.managed ?? new List<OwnedFile>()).Any(f =>
                Data.Under(gameRoot, f.path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
                (state.files ?? new List<OwnedFile>()).Any(f =>
                    Data.Under(gameRoot, f.path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("현재 적용된 CCM 캠페인이 관리하는 파일이므로 교체하지 않았습니다.");
            var dedicated = new DedicatedLibrary(storageRoot).Current();
            if (dedicated.installed.Any(c => c.release != null && c.release.files != null &&
                c.release.files.Any(f => Data.Under(gameRoot, f.path)
                    .StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
                throw new IOException("격납고가 관리하는 정식 전용 캠페인 폴더이므로 임의 교체하지 않았습니다.");
        }
        // Called only after the user explicitly selects "제거 후 설치".
        // The previous complete directory is preserved as a recoverable
        // backup. ZIP bytes are verified in a sibling staging directory
        // before the existing folder is moved out of the way.
        public static StandaloneZipResult ReplaceExistingMaps(StandaloneZipPackage package,
            StandaloneZipChoice choice, StandaloneExistingMaps existing, string storageRoot,
            string gameRoot, ExternalCampaigns external, Action<WorkProgress> progress = null
            )
        {
            using(var approved=OpenApprovedZip(package))
            {
            if (choice == null || !package.Choices.Contains(choice) || choice.Kind != "map")
                throw new InvalidOperationException("교체할 시작 맵을 찾을 수 없습니다.");
            var current = ExistingMapVariant(package, choice, gameRoot);
            if (current == null || existing == null ||
                !String.Equals(current.Folder, existing.Folder, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(current.Launcher, existing.Launcher, StringComparison.OrdinalIgnoreCase))
                throw new IOException("설치된 캠페인이 변경됐습니다. ZIP을 다시 검사해 주세요.");
            var files = package.GameFiles;
            // Whole-directory replacement is safe only for a self-contained
            // map-only ZIP. Never silently discard external mod dependencies.
            if (files.Count != current.MapCount || files.Any(f => !f.IsMap ||
                !String.Equals(Path.GetDirectoryName(Data.Under(gameRoot, f.GamePath)),
                    current.Folder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("추가 모드·여러 폴더가 섞인 ZIP은 자동 교체하지 않습니다.");
            ExternalCampaigns.RequireGameClosed(gameRoot);
            RequireUnmanagedFolder(storageRoot, gameRoot, current.Folder);
            var prior = external.All().FirstOrDefault(c => c.kind == "external" &&
                ExternalCampaigns.LaunchMode(c) == "map" &&
                String.Equals(c.launcherMap, current.Launcher, StringComparison.OrdinalIgnoreCase));
            string suffix = Guid.NewGuid().ToString("N");
            string parent = Path.GetDirectoryName(current.Folder);
            string stage = Path.Combine(parent, ".hangar-stage-" + suffix);
            string holding = Path.Combine(parent, ".hangar-previous-" + suffix);
            string backup = Data.Under(storageRoot, "standalone-backups/" +
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + suffix);
            bool movedOld = false, installedNew = false;
            bool sameVolume = Storage.SameVolume(backup,current.Folder);
            int created = 0;
            var cleanupWarnings=new List<string>();
            Storage.InstallWorkScope scope=null;
            var oldProof=CaptureStandaloneShape(current.Folder);
            Storage.InstallShapeProof stageProof=null,installedProof=null,oldMovedProof=null,backupProof=null;
            var buffer=new byte[128*1024];
            try
            {
                scope=new Storage.InstallWorkScope(stage);
                using (var archive = Data.OpenCampaignZip(approved,MaxEntries))
                {
                    long bytes = 0, total = files.Sum(f => f.Bytes);
                    foreach (var file in files)
                    {
                        string target = Data.Under(stage, Path.GetFileName(file.GamePath));
                        var entry = archive.GetEntry(file.Entry);
                        if (entry == null || entry.Length != file.Bytes)
                            throw new InvalidDataException("ZIP 파일 목록이 설치 준비 중 변경됐습니다.");
                        CopyScopedEntry(entry, target, count => {
                            bytes += count;
                            if (progress != null && (bytes == total || bytes % (4L * 1024 * 1024) < count))
                                progress(new WorkProgress("새 캠페인 검증·설치 준비", bytes, total, true));
                        },buffer,scope,true);
                        created++;
                    }
                }
                scope.RequireRecordedTree(true);
                stageProof=CaptureStandaloneShape(stage);
                scope.RequireRecordedTree(true);
                RequireStandaloneShape(stage,stageProof);
                ExternalCampaigns.RequireGameClosed(gameRoot);
                RequireUnmanagedFolder(storageRoot, gameRoot, current.Folder);
                RequireStandaloneShape(current.Folder,oldProof);
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                if (sameVolume)
                {
                    oldMovedProof=MoveStandaloneShape(current.Folder,backup,oldProof);
                    movedOld=true;
                }
                else
                {
                    // Cross-volume Directory.Move is not atomic. First make
                    // and verify a full copy; then move the live directory to
                    // its sibling so rollback remains possible on game volume.
                    backupProof=CopyStandaloneBackup(current.Folder,backup,oldProof);
                    oldMovedProof=MoveStandaloneShape(current.Folder,holding,oldProof);
                    movedOld = true;
                }
                scope.RequireRecordedTree(true);
                scope.Dispose();scope=null;
                installedProof=MoveStandaloneShape(stage,current.Folder,stageProof);
                installedNew = true;
                RequireStandaloneShape(current.Folder,installedProof);
                RequireStandaloneShape(sameVolume?backup:holding,oldMovedProof);
                if(!sameVolume)RequireStandaloneShape(backup,backupProof);
                string hash = package.PreviewSha256;
                Campaign result = prior != null ? external.Save(prior.id, prior.name,
                    current.Launcher, null, gameRoot, prior.installationMode ?? "manual",
                    "map", null, null, hash) : external.Save(null,
                    package.Name.Length > 120 ? package.Name.Substring(0, 120) : package.Name,
                    current.Launcher, null, gameRoot, "manual", "map", null, null, hash);
                // No source EXE or StarCraft II process is ever launched here.
                if (Directory.Exists(holding))
                {
                    // Do not turn a successful installation into a rollback
                    // solely because post-commit scratch cleanup was denied.
                    CleanupRetained(()=>{RequireStandaloneShape(backup,backupProof);RetireStandaloneShape(holding,oldMovedProof);},cleanupWarnings,holding);
                }
                return new StandaloneZipResult { Campaign = result, AlreadyLinked = prior != null,
                    CreatedFiles = created, PreviousBackup = backup, CleanupWarnings=cleanupWarnings };
            }
            catch(Exception failure)
            {
                // Restore the previous version rather than leave a half-installed
                // game. A successful backup is never deleted by this handler.
                try
                {
                    if(movedOld)
                    {
                        string restore=sameVolume?backup:holding;
                        RequireStandaloneShape(restore,oldMovedProof);
                        if(installedNew)stageProof=MoveStandaloneShape(current.Folder,stage,installedProof);
                        if(Data.CheckedAttributes(current.Folder).HasValue)throw new IOException("복원 경로에 다른 자료가 있습니다.");
                        MoveStandaloneShape(restore,current.Folder,oldMovedProof);
                    }
                }
                catch(Exception recovery){throw new IOException("교체 복구가 중단되었습니다. 기존 백업과 변경된 자료를 보존합니다: "+backup+" / "+holding+" / "+current.Folder,new AggregateException(failure,recovery));}
                throw;
            }
            finally
            {
                if(scope!=null)
                {
                    try{CleanupRetained(()=>scope.Cleanup(),cleanupWarnings,stage);}
                    finally{scope.Dispose();}
                }
                else if(stageProof!=null&&Data.CheckedAttributes(stage).HasValue)
                    CleanupRetained(()=>RetireStandaloneShape(stage,stageProof),cleanupWarnings,stage);
                // An incomplete or verified recovery backup is retained.
            }
            }
        }
        public static string Summary(StandaloneZipPackage package, StandaloneZipChoice choice)
        {
            if (choice.Kind == "author-launcher")
                return package.Name + "\n\n찾은 제작자 런처:\n" + choice.Entry +
                    "\n\nZIP 구성 파일을 격납고 보관소의 별도 폴더로 압축 해제하고 실행 경로를 자동 연결합니다." +
                    "\n제작자 EXE·설치 스크립트는 자동 실행하지 않습니다. 원본 ZIP과 게임 파일도 변경하지 않습니다.";
            int maps = MapResources(package).Count(), mods = package.GameFiles.Count(f => f.IsModArchive ||
                f.GamePath.IndexOf(".SC2Mod/", StringComparison.OrdinalIgnoreCase) >= 0);
            return package.Name + "\n\n찾은 시작 맵:\n" + (choice.Kind == "episodes" ?
                String.Join("\n", choice.Episodes) : choice.Entry) +
                "\n설치 위치: "+(choice.Kind=="episodes"?String.Join("\n",choice.Episodes.Select(e=>MapResources(package).Single(m=>m.Entry==e).GamePath)):
                    MapResources(package).Single(m=>m.Entry==choice.Entry).GamePath)+
                (String.IsNullOrEmpty(package.MapLayoutDescription)?"":"\n"+package.MapLayoutDescription)+
                "\n\n맵 " + maps + "개, 모드 관련 파일 " + mods + "개를 게임 Maps/Mods에 설치하고 연결합니다." +
                (package.IgnoredOptionalEntries!=null&&package.IgnoredOptionalEntries.Count>0?
                    "\n파일명 때문에 설치에서 제외한 추가 자료 "+package.IgnoredOptionalEntries.Count+"개 · 원본 ZIP에 보존":"")+
                "\n기존 파일은 덮어쓰지 않으며 동일한 파일만 재사용합니다. 오류 시 이번에 만든 파일을 되돌립니다." +
                "\n원본 ZIP·Bank·세이브는 변경하지 않습니다. 스타2가 종료된 상태에서만 설치합니다.";
        }
        static void CopyEntry(ZipArchiveEntry entry, string output, Action<long> report)
        {
            using (var source = entry.Open())
            using (var target = new FileStream(Data.IoPath(output), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[128 * 1024];
                long size = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    size += read;
                    if (size > entry.Length) throw new InvalidDataException("ZIP 파일 크기 정보가 일치하지 않습니다.");
                    target.Write(buffer, 0, read);
                    if (report != null) report(read);
                }
                if (size != entry.Length) throw new InvalidDataException("ZIP 데이터가 끝나기 전에 읽기가 종료됐습니다.");
            }
        }
        // Digest the bytes from the approved ZIP on the same exclusive
        // handle that writes/publishes the file. Cancellation never deletes
        // a pathname that another process may have replaced.
        internal static string CopyEntryVerified(ZipArchiveEntry entry,FileStream target,Action<long> report,byte[] buffer)
        {
            using(var source=entry.Open())return CopyVerified(source,entry.Length,target,report,buffer);
        }
        internal static string CopyVerified(Stream source,long expected,FileStream target,Action<long> report,byte[] buffer)
        {
            using(var sha=SHA256.Create())
            {
                long size=0;int read;
                while((read=source.Read(buffer,0,buffer.Length))>0)
                {
                    if(read>expected-size)throw new InvalidDataException("설치 파일 크기 정보가 일치하지 않습니다.");
                    target.Write(buffer,0,read);sha.TransformBlock(buffer,0,read,buffer,0);
                    size+=read;if(report!=null)report(read);
                }
                if(size!=expected)throw new InvalidDataException("설치 데이터가 끝나기 전에 읽기가 종료됐습니다.");
                sha.TransformFinalBlock(new byte[0],0,0);target.Flush();
                return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        internal static Storage.InstallShapeProof CaptureStandaloneShape(string path)
        {
            CcmSaveArchive.NoLinks(path);
            return Storage.CaptureInstallShapeProof(path,Library.ShapeHash(path));
        }
        internal static void RequireStandaloneShape(string path,Storage.InstallShapeProof proof)
        {
            if(proof==null)throw new IOException("설치 자료 검증 기록이 없습니다: "+path);
            Storage.RequireSameShapeProof(proof,Storage.CaptureInstallShapeProof(path,proof.hash));
        }
        internal static Storage.InstallShapeProof MoveStandaloneShape(string source,string destination,Storage.InstallShapeProof proof)
        {
            if(proof==null)throw new IOException("설치 이동 검증 기록이 없습니다: "+source);
            return Storage.MoveRecordedInstallShape(source,destination,proof.hash,proof);
        }
        internal static Storage.InstallShapeProof CopyStandaloneBackup(string source,string destination,Storage.InstallShapeProof proof)
        {
            RequireStandaloneShape(source,proof);
            bool dir=proof.hash.StartsWith("dir:",StringComparison.Ordinal);
            Library.CopyVerifiedRecoveryNode(source,destination,new OwnedFile{path=Path.GetFileName(source),directory=dir,hash=dir?proof.hash.Substring(4):proof.hash});
            RequireStandaloneShape(source,proof);
            return Storage.CaptureInstallShapeProof(destination,proof.hash);
        }
        internal static void RetireStandaloneShape(string path,Storage.InstallShapeProof proof)
        {
            Storage.RetireRecordedInstallShape(path,proof);
            if(Data.CheckedAttributes(path).HasValue)throw new IOException("정리할 자료가 변경되었거나 잠겨 있습니다: "+path);
        }
        internal static void CopyScopedEntry(ZipArchiveEntry entry,string output,Action<long> report,byte[] buffer,
            Storage.InstallWorkScope scope,bool mpq)
        {
            using(var input=entry.Open())CopyScopedResource(input,entry.Length,null,entry.FullName,output,report,buffer,scope,mpq);
        }
        internal static Stream OpenResource(StandaloneZipPackage package,ZipArchive archive,StandaloneZipFile file)
        {
            if(package.Prepared!=null)return package.Prepared.Open(file);
            var entry=archive.GetEntry(file.Entry);
            if(entry==null||entry.Length!=file.Bytes)throw new InvalidDataException("설치 중 ZIP 파일 구성이 변경됐습니다.");
            return entry.Open();
        }
        internal static void CopyScopedResource(StandaloneZipPackage package,ZipArchive archive,StandaloneZipFile file,
            string output,Action<long> report,byte[] buffer,Storage.InstallWorkScope scope)
        {
            using(var input=OpenResource(package,archive,file))
                CopyScopedResource(input,file.Bytes,package.Prepared==null?null:package.Prepared.Hash(file),file.Entry,
                    output,report,buffer,scope,file.IsMap||file.IsModArchive);
        }
        static void CopyScopedResource(Stream input,long size,string expectedSha,string name,string output,
            Action<long> report,byte[] buffer,Storage.InstallWorkScope scope,bool mpq)
        {
            scope.PrepareParent(output);
            using(var parents=new VerifiedRecycle.ParentPins(output))
            using(var target=BulkCleanup.CreateDownloadStaging(output,4096))
            {
                bool recorded=false;
                try
                {
                    string sha=CopyVerified(input,size,target,report,buffer);
                    if(expectedSha!=null&&sha!=expectedSha)throw new InvalidDataException("검증된 패치 출력 SHA-256 불일치: "+name);
                    if(mpq){target.Position=0;if(!DedicatedLibrary.Sc2MpqHeader(target))throw new InvalidDataException("게임 MPQ 파일 형식이 아닙니다: "+name);}
                    parents.Verify();scope.RecordOpen(output,target,sha);recorded=true;
                }
                finally
                {
                    if(!recorded)try{BulkCleanup.DiscardDownloadStaging(target);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        sealed class InstalledZipFile
        {
            internal string Path,Sha,Identity;
            internal bool Created;
        }
        static InstalledZipFile InstallGameEntry(Stream input,long size,string expectedSha,string name,string destination,string scratch,
            Action<long> report,byte[] buffer,bool mpq)
        {
            CcmSaveArchive.NoLinks(destination);CcmSaveArchive.NoLinks(scratch);
            Directory.CreateDirectory(Data.IoPath(Path.GetDirectoryName(destination)));
            using(var parents=new VerifiedRecycle.ParentPins(destination))
            using(var target=BulkCleanup.CreateDownloadStaging(scratch,4096))
            {
                bool published=false;
                try
                {
                    string sha=CopyVerified(input,size,target,report,buffer);
                    if(expectedSha!=null&&sha!=expectedSha)throw new InvalidDataException("검증된 패치 출력 SHA-256 불일치: "+name);
                    if(mpq){target.Position=0;if(!DedicatedLibrary.Sc2MpqHeader(target))throw new InvalidDataException("게임 MPQ 파일 형식이 아닙니다: "+name);}
                    parents.Verify();
                    if(Data.CheckedAttributes(destination).HasValue)
                    {
                        CcmSaveArchive.NoLinks(destination);
                        using(var existing=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            string identity=BulkCleanup.FileIdentity(existing);
                            if(existing.Length!=size||Data.HashOpen(existing,System.Threading.CancellationToken.None)!=sha)
                                throw new IOException("다른 내용의 게임 파일이 이미 있습니다. 덮어쓰지 않았습니다: "+destination);
                            parents.Verify();
                            return new InstalledZipFile{Path=destination,Sha=sha,Identity=identity,Created=false};
                        }
                    }
                    BulkCleanup.FileIdentity(target);
                    BulkCleanup.RenameVerifiedHandle(target,destination);published=true;
                    return new InstalledZipFile{Path=destination,Sha=sha,Identity=BulkCleanup.FileIdentity(target),Created=true};
                }
                finally
                {
                    if(!published)try{BulkCleanup.DiscardDownloadStaging(target);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        static void RequireInstalledZipFile(InstalledZipFile file)
        {
            CcmSaveArchive.NoLinks(file.Path);
            using(var parents=new VerifiedRecycle.ParentPins(file.Path))
            using(var input=new FileStream(Data.IoPath(file.Path),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(BulkCleanup.FileIdentity(input)!=file.Identity||Data.HashOpen(input,System.Threading.CancellationToken.None)!=file.Sha)
                    throw new IOException("설치 후 파일이 변경되었습니다. 자료를 보존합니다: "+file.Path);
                parents.Verify();
            }
        }
        static Storage.InstallShapeProof VerifyUnlinkedAuthorPayload(ZipArchive archive,string root)
        {
            // A directory named after the ZIP hash is not itself proof that
            // its contents came from that archive. Only orphan/unlinked
            // payloads must exactly match; registered creators may maintain
            // their own runtime data and configuration.
            var proof=CaptureStandaloneShape(root);
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
            using(var sha=SHA256.Create())
            {
                foreach(var entry in archive.Entries)
                {
                    if(entry.FullName.EndsWith("/")||entry.FullName.EndsWith("\\")||
                        entry.FullName.StartsWith("__MACOSX/",StringComparison.OrdinalIgnoreCase))continue;
                    Parts(entry.FullName);
                    string relative=Data.Under(root,entry.FullName).Substring(Path.GetFullPath(root).TrimEnd('\\').Length+1);
                    Storage.RelocationFile member;
                    if(!files.Add(relative)||!proof.files.TryGetValue(relative,out member)||member.bytes!=entry.Length)
                        throw new IOException("미등록 제작자 런처의 파일 목록이 ZIP과 다릅니다: "+relative);
                    using(var input=entry.Open())
                        if(member.sha!=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant())
                            throw new IOException("미등록 제작자 런처가 변경되었습니다. 기존 자료를 보존합니다: "+relative);
                    for(string parent=Path.GetDirectoryName(relative);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                        dirs.Add(parent);
                }
            }
            if(!files.SetEquals(proof.files.Keys)||!dirs.SetEquals(proof.directories.Keys))
                throw new IOException("미등록 제작자 런처에 ZIP 외 자료가 있습니다. 기존 자료를 보존합니다.");
            RequireStandaloneShape(root,proof);
            return proof;
        }
        static void RequireMpq(string file)
        {
            using (var stream = File.OpenRead(Data.IoPath(file)))
                if (!DedicatedLibrary.Sc2MpqHeader(stream))
                    throw new InvalidDataException("ZIP에 유효한 MPQ 캠페인 맵/모드가 아닙니다: " + Path.GetFileName(file));
        }
        static bool SameConnection(Campaign item, StandaloneZipChoice choice, string start, string[] episodes)
        {
            if (item.kind != "external" || ExternalCampaigns.LaunchMode(item) != choice.Kind) return false;
            if (choice.Kind == "episodes") return item.episodeMaps != null && item.episodeMaps.Length == 3 &&
                item.episodeMaps.SequenceEqual(episodes, IgnoreCase);
            return String.Equals(choice.Kind == "map" ? item.launcherMap : item.launcherExecutable,
                start, StringComparison.OrdinalIgnoreCase);
        }
        static bool OldOdysseyConnection(Campaign item, StandaloneZipPackage package, StandaloneZipChoice choice, string gameRoot)
        {
            // The original generic ZIP importer placed Odyssey under two
            // extra wrapper directories. Preserve its existing campaign ID
            // and play records when reconnecting the SAME ZIP after the
            // corrected Maps/Odyssey mapping is installed.
            if (item.kind != "external" || choice.Kind != "map" ||
                ExternalCampaigns.LaunchMode(item) != "map" ||
                !String.Equals(Path.GetFileName(choice.Entry), "Odyssey Campaign Launcher.SC2Map", StringComparison.OrdinalIgnoreCase) ||
                !choice.Entry.StartsWith("Odyssey/Odyssey/Odyssey Campaign Act ", StringComparison.OrdinalIgnoreCase) ||
                String.IsNullOrWhiteSpace(item.launcherMap)) return false;
            string prefix = Path.Combine(Path.GetFullPath(gameRoot), "Maps", "Odyssey", "Odyssey") + "\\";
            string old = Path.GetFullPath(item.launcherMap);
            return old.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (old.IndexOf("\\Odyssey Campaign Act I + Launcher\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 old.IndexOf("\\Odyssey Campaign Act II 01-13 + Launcher\\", StringComparison.OrdinalIgnoreCase) >= 0) &&
                String.Equals(Path.GetFileName(old), "Odyssey Campaign Launcher.SC2Map", StringComparison.OrdinalIgnoreCase);
        }
        static bool GameFilesIntact(StandaloneZipPackage package, string gameRoot)
        {
            using (var archive = Data.OpenCampaignZip(package.Zip,MaxEntries))
            using (var sha = SHA256.Create())
                foreach (var file in package.GameFiles)
                {
                    string destination = Data.Under(gameRoot, file.GamePath);
                    if (Directory.Exists(Data.IoPath(destination)))
                        throw new IOException("설치된 맵·모드 이름과 같은 폴더가 있습니다: " + destination);
                    if (!File.Exists(Data.IoPath(destination))) return false;
                    if (new FileInfo(Data.IoPath(destination)).Length != file.Bytes)
                        throw new IOException("설치된 파일의 내용이 ZIP과 다릅니다. 기존 파일을 덮지 않았습니다: " + destination);
                    using (var stream = OpenResource(package,archive,file))
                        if (!String.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""),
                                Data.Hash(destination), StringComparison.OrdinalIgnoreCase))
                            throw new IOException("설치된 파일이 수정되었거나 손상되었습니다. 기존 파일을 덮지 않았습니다: " + destination);
                }
            return true;
        }
        public static StandaloneZipResult Install(StandaloneZipPackage package, StandaloneZipChoice choice,
            string storageRoot, string gameRoot, ExternalCampaigns external, Action<WorkProgress> progress = null)
        {
            if(package.Prepared!=null&&package.Prepared.NativeSlots.Length>0)
                throw new InvalidOperationException("기본 캠페인 델타는 관리형 캠페인으로 등록해야 합니다.");
            if (choice == null || !SelectableChoices(package).Contains(choice)) throw new InvalidOperationException("ZIP에서 찾은 시작점을 선택해 주세요.");
            using(var gate=CcmTransitionGate.Enter(storageRoot,choice.Kind=="author-launcher"?null:gameRoot))
            using(var approved=OpenApprovedZip(package))
            {
            bool author = choice.Kind == "author-launcher";
            if(!author)ExternalRootOverlay.RequireNoOverlap(storageRoot,gameRoot,package.GameFiles.Select(f=>f.GamePath));
            if (!author && !File.Exists(Path.Combine(gameRoot ?? "", "StarCraft II.exe")))
                throw new InvalidOperationException("설정에서 스타2 게임 폴더를 먼저 선택해 주세요.");
            string baseFolder = null, executable = null;
            string archiveHash = package.PreviewSha256;
            string start = null, installMode = author ? "author-launcher" : "manual";
            string[] episodes = null;
            if (author)
            {
                // A content-addressed managed copy is independent of the
                // creator's original ZIP. It is never executed by the importer.
                baseFolder = Data.Under(storageRoot, "standalone-zips/" + archiveHash);
                executable = Data.Under(baseFolder, choice.Entry);
                start = executable;
            }
            else
            {
                var selected = MapResources(package).Single(f => f.Entry == choice.Entry);
                start = Data.Under(gameRoot, selected.GamePath);
                if (choice.Kind == "episodes")
                    episodes = choice.Episodes.Select(entry => Data.Under(gameRoot,
                        MapResources(package).Single(f => f.Entry == entry).GamePath)).ToArray();
            }
            var linked = external.All();
            var prior = linked.FirstOrDefault(c => SameConnection(c, choice, start, episodes));
            bool sameConnection = prior != null;
            if (prior == null && !author)
            {
                // Legacy Odyssey reconnection needs its original pre-copy
                // identity check. Other fresh layouts have no legacy mapping.
                var old = !choice.Entry.StartsWith("Odyssey/Odyssey/Odyssey Campaign Act ",StringComparison.OrdinalIgnoreCase)
                    ?new List<Campaign>():linked.Where(c => c.standaloneZipHash == archiveHash &&
                    OldOdysseyConnection(c, package, choice, gameRoot)).ToList();
                if (old.Count > 1) throw new IOException("오디세이 이전 연결이 여러 개 있어 자동 변경하지 않았습니다. 연결 목록을 확인해 주세요.");
                if (old.Count == 1) prior = old[0];
            }
            if (prior != null)
            {
                if (prior.standaloneZipHash != archiveHash)
                    throw new IOException("이 시작점은 다른 ZIP 또는 기존 수동 연결에서 사용 중입니다. 기존 연결을 확인해 주세요.");
                if (author)
                {
                    if (!File.Exists(Data.IoPath(executable)))
                        throw new IOException("연결된 제작자 런처가 누락됐습니다. 기존 실행 기록을 유지하며 재설치 전 확인이 필요합니다.");
                    ExternalCampaigns.ValidateLauncher(executable);
                    return new StandaloneZipResult { Campaign = prior, AlreadyLinked = true };
                }
                // A partial AV quarantine or a previous failed ZIP copy used
                // to return AlreadyLinked while mission maps were absent.
                // Reverify all map/mod bytes before treating the ZIP as ready.
                if (sameConnection && GameFilesIntact(package, gameRoot))
                    return new StandaloneZipResult { Campaign = prior, AlreadyLinked = true };
            }
            if (!author) ExternalCampaigns.RequireGameClosed(gameRoot);
            if(package.Prepared!=null)
            {
                if(author)throw new InvalidDataException("한국어 델타에서 외부 실행 파일을 설치하지 않습니다.");
                StandaloneConflicts.ValidatePreparedOwnership(package,storageRoot,gameRoot,external,choice);
            }

            string stage = null,authorPublished=null;
            Storage.InstallWorkScope stageScope=null;
            Storage.InstallShapeProof authorProof=null;
            var verified = new List<InstalledZipFile>();
            var buffer=new byte[128*1024];
            long completed = 0, total = author ? package.TotalBytes : package.GameFiles.Sum(f => f.Bytes);
            Action<long> advance = count => {
                completed += count;
                if (progress != null && (completed == total || completed % (4L * 1024 * 1024) < count))
                    progress(new WorkProgress("전용 캠페인 파일 확인·설치", completed, total, true));
            };
            try
            {
                using (var archive = Data.OpenCampaignZip(approved,MaxEntries))
                {
                    if (author)
                    {
                        if (!Directory.Exists(Data.IoPath(baseFolder)))
                        {
                            stage = Data.Under(storageRoot, "standalone-zips/stage-" + Guid.NewGuid().ToString("N"));
                            stageScope=new Storage.InstallWorkScope(stage);
                            foreach (var entry in archive.Entries.Where(e => !e.FullName.EndsWith("/", StringComparison.Ordinal)&&
                                !e.FullName.EndsWith("\\",StringComparison.Ordinal)))
                            {
                                Parts(entry.FullName); // Validate again before creating each file.
                                if (entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
                                string destination = Data.Under(stage, entry.FullName);
                                CopyScopedEntry(entry,destination,advance,buffer,stageScope,false);
                            }
                            ExternalCampaigns.ValidateLauncher(Data.Under(stage, choice.Entry));
                            var stageProof=stageScope.CaptureRecordedTree();
                            stageScope.Dispose();stageScope=null;
                            authorProof=MoveStandaloneShape(stage,baseFolder,stageProof);
                            stage = null;authorPublished=baseFolder;
                        }
                        else authorProof=VerifyUnlinkedAuthorPayload(archive,baseFolder);
                        ExternalCampaigns.ValidateLauncher(executable);
                    }
                    else
                    {
                        foreach (var file in package.GameFiles)
                        {
                            string destination = Data.Under(gameRoot, file.GamePath);
                            string scratch = Data.Under(gameRoot, file.GamePath + ".hangar-" + Guid.NewGuid().ToString("N") + ".tmp");
                            using(var input=OpenResource(package,archive,file))
                                verified.Add(InstallGameEntry(input,file.Bytes,package.Prepared==null?null:package.Prepared.Hash(file),
                                    file.Entry,destination,scratch,advance,buffer,file.IsMap||file.IsModArchive));
                        }
                    }
                }
                foreach(var file in verified)RequireInstalledZipFile(file);
                if(author)RequireStandaloneShape(baseFolder,authorProof);
                var name = package.Name.Length > 120 ? package.Name.Substring(0, 120) : package.Name;
                Campaign saved = external.Save(prior == null ? null : prior.id, prior == null ? name : prior.name,
                    choice.Kind == "map" ? start : null, null, gameRoot,
                    prior == null ? installMode : prior.installationMode ?? "manual",
                    choice.Kind, author ? executable : null, episodes, archiveHash);
                int count=verified.Count(f=>f.Created)+(authorPublished==null?0:1);
                return new StandaloneZipResult { Campaign = saved, CreatedFiles = count,
                    AlreadyLinked = sameConnection && count == 0 };
            }
            catch(Exception failure)
            {
                // Roll back only paths created during THIS attempt.  Never
                // delete a pre-existing game file, a ZIP, a Bank or a save.
                var retained=new List<string>();
                foreach (var file in Enumerable.Reverse(verified).Where(f=>f.Created))
                {
                    if(!Data.CheckedAttributes(file.Path).HasValue)continue;
                    try{Storage.DeleteExactInstallFile(file.Path,file.Sha,file.Identity);}
                    catch(IOException){retained.Add(file.Path);}
                    catch(UnauthorizedAccessException){retained.Add(file.Path);}
                }
                // A fully published author payload can be reused on retry.
                // Never recursively erase it after a registration failure.
                if(authorPublished!=null)retained.Add(authorPublished);
                if(retained.Count!=0)throw new IOException("설치 실패 후 변경되었거나 복구 가능한 자료를 보존했습니다: "+String.Join("; ",retained),failure);
                throw;
            }
            finally
            {
                if(stageScope!=null)
                {
                    try{stageScope.Cleanup();}
                    catch(IOException){Console.Error.WriteLine("Unverified standalone preparation retained: "+stage);}
                    catch(UnauthorizedAccessException){Console.Error.WriteLine("Unverified standalone preparation retained: "+stage);}
                    finally{stageScope.Dispose();}
                }
            }
            }
        }
    }

    // Some SC2 builds can open a custom campaign selector but fail the
    // engine's GameSetNextMap transition. Directly opening a verified mission
    // with SC2Switcher is an opt-in fallback: it never alters the map package,
    // SC2 installation, Bank or creator launcher logic.
    public sealed class OdysseyMissionDialog : ThemeForm
    {
        sealed class Choice
        {
            public string Label, Map;
            public override string ToString() { return Label; }
        }
        readonly ListBox options;
        public string SelectedMap { get { var choice = options.SelectedItem as Choice; return choice == null ? null : choice.Map; } }
        public static bool Supports(Campaign item, string gameRoot)
        {
            if (item == null || item.kind != "external" ||
                ExternalCampaigns.LaunchMode(item) != "map" ||
                String.IsNullOrWhiteSpace(gameRoot) || String.IsNullOrWhiteSpace(item.launcherMap)) return false;
            string expected = Path.Combine(Path.GetFullPath(gameRoot), "Maps", "Odyssey") + "\\";
            string launcher = Path.GetFullPath(item.launcherMap);
            return launcher.StartsWith(expected, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(Path.GetFileName(launcher), "Odyssey Campaign Launcher.SC2Map",
                    StringComparison.OrdinalIgnoreCase);
        }
        public static string[] InstalledMissions(string gameRoot)
        {
            string directory = Path.Combine(Path.GetFullPath(gameRoot), "Maps", "Odyssey");
            if (!Directory.Exists(directory)) return new string[0];
            var maps = Directory.GetFiles(directory, "*.SC2Map", SearchOption.TopDirectoryOnly)
                .Where(path => Regex.IsMatch(Path.GetFileName(path), "^Act (I|II) Mission [0-9]{2} - .+[.]SC2Map$", RegexOptions.IgnoreCase))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var map in maps) ExternalCampaigns.ValidateMap(map, gameRoot);
            return maps;
        }
        public OdysseyMissionDialog(string gameRoot)
        {
            Text = "오디세이 · 실행 방법 선택"; ClientSize = new Size(790, 590);
            MinimumSize = new Size(650, 465); ShowInTaskbar = false;
            Font = new Font("맑은 고딕", 11f);
            BackColor = GlassTheme.Background; ForeColor = GlassTheme.Text;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(18), BackColor = GlassTheme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            Controls.Add(layout);
            var text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = GlassTheme.Text, BackColor = Color.Transparent,
                Text = "기본: 제작자 임무선택 런처 실행\n" +
                    "런처에서 임무로 넘어가지 않는 PC라면 설치된 맵을 직접 실행할 수 있습니다.\n" +
                    "직접 실행은 제작자 런처의 선택 절차를 건너뜁니다. 캠페인 진행 상태는 다를 수 있습니다." };
            layout.Controls.Add(text, 0, 0);
            options = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
                BackColor = GlassTheme.Field, ForeColor = GlassTheme.Text,
                Font = new Font("맑은 고딕", 10.5f), HorizontalScrollbar = true };
            GlassTheme.SkinListBox(options);
            options.Items.Add(new Choice { Label = "기본 · 오디세이 임무선택 런처", Map = null });
            foreach (var map in InstalledMissions(gameRoot))
                options.Items.Add(new Choice { Label = "임무 직접 실행 · " + Path.GetFileNameWithoutExtension(map), Map = map });
            options.SelectedIndex = 0;
            options.DoubleClick += delegate { if (options.SelectedItem != null) { DialogResult = DialogResult.OK; Close(); } };
            layout.Controls.Add(options, 0, 1);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Padding = new Padding(0, 10, 0, 0) };
            var cancel = new MetalButton { Text = "취소", DialogResult = DialogResult.Cancel, Size = new Size(120, 46) };
            var accept = new MetalButton { Text = "선택한 맵 실행", DialogResult = DialogResult.OK,
                Primary = true, Size = new Size(168, 46) };
            buttons.Controls.Add(cancel); buttons.Controls.Add(accept);
            layout.Controls.Add(buttons, 0, 2);
            AcceptButton = accept; CancelButton = cancel;
        }
    }

    // A metadata-free native archive may include more than one base campaign.
    // Keep all maps in one managed package; choose only the starting slot.
    internal sealed class NativeCampaignSlotDialog : ThemeForm
    {
        readonly ListBox options;
        readonly string[] slots;
        public string SelectedSlot { get { return options.SelectedIndex<0?null:slots[options.SelectedIndex]; } }
        public NativeCampaignSlotDialog(string[] candidates)
        {
            slots=candidates.Where(s=>Catalogue.Keys.Take(4).Contains(s)).Distinct().ToArray();
            if(slots.Length<2)throw new ArgumentException("통합 캠페인 시작 대상이 둘 이상 필요합니다.");
            Text="통합 캠페인 시작 대상"; ClientSize=new Size(620,400);
            MinimumSize=new Size(520,340); ShowInTaskbar=false;
            Font=new Font("맑은 고딕",10.5f,FontStyle.Bold);
            Padding=new Padding(22); BackColor=GlassTheme.Background;
            var layout=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,94));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,72));
            layout.Controls.Add(new Label { Dock=DockStyle.Fill,ForeColor=GlassTheme.Text,
                Text="ZIP에 여러 기본 캠페인이 포함되어 있습니다.\n모든 맵과 모드는 함께 보관하고, 처음 실행할 캠페인만 선택합니다.",
                TextAlign=ContentAlignment.MiddleLeft },0,0);
            options=new ListBox { Dock=DockStyle.Fill,IntegralHeight=false,
                BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text,BorderStyle=BorderStyle.FixedSingle,
                AccessibleName="시작할 기본 캠페인" };
            GlassTheme.SkinListBox(options);
            foreach(var slot in slots)options.Items.Add(Catalogue.Titles[Array.IndexOf(Catalogue.Keys,slot)]);
            layout.Controls.Add(options,0,1);
            var buttons=new FlowLayoutPanel { Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,
                WrapContents=false,Padding=new Padding(0,12,0,0) };
            var accept=new MetalButton {Text="선택한 캠페인 사용",DialogResult=DialogResult.OK,Primary=true,
                MinimumSize=new Size(174,48),AutoSize=true,Enabled=false};
            var cancel=new MetalButton {Text="취소",DialogResult=DialogResult.Cancel,
                MinimumSize=new Size(120,48),AutoSize=true};
            options.SelectedIndexChanged+=delegate {accept.Enabled=SelectedSlot!=null;};
            buttons.Controls.Add(cancel);buttons.Controls.Add(accept);layout.Controls.Add(buttons,0,2);
            Controls.Add(layout);AcceptButton=accept;CancelButton=cancel;
        }
    }
    public sealed class StandaloneChoiceDialog : ThemeForm
    {
        readonly ListBox options;
        public StandaloneZipChoice Selected { get { return options.SelectedItem as StandaloneZipChoice; } }
        public StandaloneChoiceDialog(StandaloneZipPackage package)
        {
            Text = "ZIP 시작점 자동 인식"; ClientSize = new Size(780, 440);
            MinimumSize = new Size(620, 360); ShowInTaskbar = false;
            Font = new Font("맑은 고딕", 10.5f, FontStyle.Bold);
            Padding = new Padding(22); BackColor = GlassTheme.Background;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            var message = new Label { Dock = DockStyle.Fill, ForeColor = GlassTheme.Text,
                Text = "ZIP 안에서 실행할 맵을 찾았습니다.\n시작할 임무를 선택하세요. 제작자 런처가 없는 묶음도 여기서 연결할 수 있습니다.",
                TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(message, 0, 0);
            options = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
                BackColor = GlassTheme.Field, ForeColor = GlassTheme.Text,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("맑은 고딕", 10.5f),
                HorizontalScrollbar = true };
            GlassTheme.SkinListBox(options);
            foreach (var candidate in package.Choices) options.Items.Add(candidate);
            if (package.OtherMapChoices!=null&&package.OtherMapChoices.Count>0)
            {
                var allMaps=new CheckBox {Text="모든 맵에서 직접 선택",AutoSize=true,
                    Dock=DockStyle.Bottom,ForeColor=GlassTheme.Text};
                allMaps.CheckedChanged+=(sender,args)=>{
                    var selected=Selected;options.Items.Clear();
                    foreach(var candidate in allMaps.Checked?StandaloneZip.SelectableChoices(package):package.Choices)
                        options.Items.Add(candidate);
                    if(selected!=null&&options.Items.Contains(selected))options.SelectedItem=selected;
                    else if(options.Items.Count>0)options.SelectedIndex=0;
                };
                message.Controls.Add(allMaps);
            }
            if (options.Items.Count > 0) options.SelectedIndex = 0;
            layout.Controls.Add(options, 0, 1);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Padding = new Padding(0, 12, 0, 0) };
            var accept = new MetalButton { Text = "이 시작점 사용", DialogResult = DialogResult.OK, Primary = true,
                MinimumSize = new Size(174, 48), AutoSize = true };
            var cancel = new MetalButton { Text = "취소", DialogResult = DialogResult.Cancel,
                MinimumSize = new Size(120, 48), AutoSize = true };
            buttons.Controls.Add(cancel); buttons.Controls.Add(accept); layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout); AcceptButton = accept; CancelButton = cancel;
        }
    }
    internal sealed class StandaloneMapLayoutDialog : ThemeForm
    {
        readonly StandaloneZipPackage package;
        readonly CheckBox custom;
        readonly NumericUpDown strip;
        readonly TextBox folder;
        readonly ListBox preview;
        readonly Label error;
        readonly MetalButton accept;
        internal StandaloneMapLayoutDialog(StandaloneZipPackage package)
        {
            this.package=package;
            Text="전용 맵 설치 경로 확인";ClientSize=new Size(820,530);MinimumSize=new Size(680,470);
            Padding=new Padding(20);BackColor=GlassTheme.Background;ShowInTaskbar=false;
            Font=new Font("맑은 고딕",10.5f);
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5};
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,72));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,64));
            custom=new CheckBox{Text="제작자 안내에 맞춰 Maps 하위 설치 경로를 직접 지정",Dock=DockStyle.Bottom,AutoSize=true,ForeColor=GlassTheme.Text};
            var head=new Panel{Dock=DockStyle.Fill};
            head.Controls.Add(custom);
            head.Controls.Add(new Label{Text="ZIP에 포장용 상위 폴더가 있거나 설치 위치가 다를 수 있습니다.\n기존 자동 경로를 유지하거나 제작자 안내에 맞게 조정하세요. 원본 ZIP은 변경하지 않습니다.",Dock=DockStyle.Top,Height=48,ForeColor=GlassTheme.Text});
            layout.Controls.Add(head,0,0);
            var inputs=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
            strip=new NumericUpDown{Minimum=0,Maximum=StandaloneZip.MapLayoutMaxStrip(package),Width=58,Enabled=false};
            folder=new TextBox{Width=320,Enabled=false,BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text};
            inputs.Controls.Add(new Label{Text="상위 폴더 제외",AutoSize=true,ForeColor=GlassTheme.Text,Margin=new Padding(0,8,5,0)});
            inputs.Controls.Add(strip);inputs.Controls.Add(new Label{Text="Maps /",AutoSize=true,ForeColor=GlassTheme.Text,Margin=new Padding(14,8,2,0)});
            inputs.Controls.Add(folder);layout.Controls.Add(inputs,0,1);
            preview=new ListBox{Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false,BackColor=GlassTheme.Field,ForeColor=GlassTheme.Text};
            GlassTheme.SkinListBox(preview);layout.Controls.Add(preview,0,2);
            error=new Label{Dock=DockStyle.Fill,ForeColor=GlassTheme.Text};layout.Controls.Add(error,0,3);
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Padding=new Padding(0,8,0,0)};
            accept=new MetalButton{Text="이 경로 사용",Primary=true,Size=new Size(170,48)};
            var cancel=new MetalButton{Text="취소",DialogResult=DialogResult.Cancel,Size=new Size(120,48)};
            accept.Click+=delegate {
                try{if(custom.Checked)StandaloneZip.ApplyMapLayout(package,(int)strip.Value,folder.Text);
                    DialogResult=DialogResult.OK;Close();}
                catch(InvalidDataException e){error.Text=e.Message;RefreshPreview();}
            };
            buttons.Controls.Add(cancel);buttons.Controls.Add(accept);layout.Controls.Add(buttons,0,4);
            custom.CheckedChanged+=delegate{strip.Enabled=folder.Enabled=custom.Checked;RefreshPreview();};
            strip.ValueChanged+=delegate{RefreshPreview();};folder.TextChanged+=delegate{RefreshPreview();};
            Controls.Add(layout);AcceptButton=accept;CancelButton=cancel;RefreshPreview();
        }
        void RefreshPreview()
        {
            preview.BeginUpdate();
            try
            {
                preview.Items.Clear();error.Text="";
                var paths=custom.Checked?StandaloneZip.PreviewMapLayout(package,(int)strip.Value,folder.Text):null;
                foreach(var map in StandaloneZip.MapResources(package))
                    preview.Items.Add(map.Entry+"  →  "+(paths==null?map.GamePath:paths[map]));
                accept.Enabled=true;
                error.Text=custom.Checked?"입력한 경로를 사용합니다. 제작자 설치 안내와 비교해 주세요.":"기존 자동 경로를 유지합니다.";
            }
            catch(InvalidDataException e){error.Text=e.Message;accept.Enabled=false;}
            finally{preview.EndUpdate();}
        }
    }
}
