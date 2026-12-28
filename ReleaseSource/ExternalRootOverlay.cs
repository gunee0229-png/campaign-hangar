using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CampaignHangar
{
    // A reviewed external overlay is distinct from a full campaign install.
    // Profiles bind existing publisher and translation archives by their exact
    // SHA-256 and declare only the source-backed files and version witnesses.
    // No archive is rewritten, no external program is started.
    internal static class ExternalRootOverlay
    {
        sealed class Mapping
        {
            internal string Entry,Source;
            internal bool TextVariant;
            internal Mapping(string entry,string source,bool text=false)
            {Entry=entry;Source=source;TextVariant=text;}
        }
        sealed class Profile
        {
            internal string Key,Version,SourceSha,DeltaSha,VersionMember,VersionField;
            internal Mapping[] Files,Anchors;
        }
        // Data-only registration, not a path/verification exception. Every
        // profile follows the same restricted roots, source and journal checks.
        static readonly Profile[] Profiles = {
            new Profile {
                Key="slay-1.3.0",Version="1.3.0",
                SourceSha="56bde6e2831acac57b4f76090defb217b8baf134e838e8f4198e761bfde5fdb5",
                DeltaSha="73a6fc4015ae307a805c61b9b15a268afb5c9b9c6278770d6eb5e10c54fa93ce",
                VersionMember="launcher_manifest.json",VersionField="slay_version",
                Files=new[]{
                    new Mapping("AP_ROOT/slay_command_ui.py","Payload/slay_command_ui.py",true),
                    new Mapping("AP_ROOT/slay_ui_support.py","Payload/slay_ui_support.py",true),
                    new Mapping("SC2_ROOT/Mods/ArchipelagoTriggers.SC2Mod/koKR.SC2Data/LocalizedData/GameStrings.txt",null)
                },
                Anchors=new[]{
                    new Mapping("SC2_ROOT/Mods/ArchipelagoTriggers.SC2Mod/Base.SC2Data/APRogue.galaxy","Payload/APRogue.galaxy",true)
                }
            }
        };
        const long MemberLimit=16L*1024*1024;
        const string JournalName="external-root-overlay.json";
        static readonly StringComparer IgnoreCase=StringComparer.OrdinalIgnoreCase;
        static readonly UTF8Encoding StrictUtf8=new UTF8Encoding(false,true);
        public sealed class FileRecord
        {
            public string entry {get;set;}
            public string beforeSha {get;set;}
            public string beforeIdentity {get;set;}
            public string afterSha {get;set;}
            public string afterIdentity {get;set;}
            public string restoreIdentity {get;set;}
        }
        public sealed class DirectoryRecord
        {
            public string entry {get;set;}
            public string identity {get;set;}
        }
        public sealed class Record
        {
            public int schema {get;set;}
            public string identity {get;set;}
            public string phase {get;set;}
            public string profile {get;set;}
            public string source {get;set;}
            public string delta {get;set;}
            public string ap {get;set;}
            public string game {get;set;}
            public string apId {get;set;}
            public string gameId {get;set;}
            public List<FileRecord> files {get;set;}
            public List<DirectoryRecord> directories {get;set;}
        }
        internal sealed class Review
        {
            internal Record Plan;
            internal string Summary;
        }
        internal sealed class RemovalReview
        {
            internal Record Plan;
            internal MoveJournalWriter.JournalProof Proof;
            internal string Summary;
        }
        sealed class Material
        {
            internal Profile Profile;
            internal readonly Dictionary<string,byte[]> After=new Dictionary<string,byte[]>(IgnoreCase);
            internal readonly Dictionary<string,byte[][]> Before=new Dictionary<string,byte[][]>(IgnoreCase);
            internal readonly Dictionary<string,byte[][]> Anchors=new Dictionary<string,byte[][]>(IgnoreCase);
        }
        static void Need(bool condition,string message)
        {if(!condition)throw new InvalidDataException("외부 연동 번역: "+message);}
        static string Sha(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string ZipPath(string path)
        {
            path=Path.GetFullPath(path);CcmSaveArchive.NoLinks(path);
            Need(File.Exists(Data.IoPath(path))&&IgnoreCase.Equals(Path.GetExtension(path),".zip"),"원본 ZIP 또는 번역 ZIP을 확인해 주세요.");
            return path;
        }
        static string Root(string path)
        {
            path=Path.GetFullPath(path).TrimEnd('\\');CcmSaveArchive.NoLinks(path);
            Need(Path.IsPathRooted(path)&&path.Length>3&&Directory.Exists(Data.IoPath(path)),"설치 폴더를 확인해 주세요.");
            Need(Storage.InstallDirectoryIdentity(path)!=null,"설치 폴더의 물리 식별값이 없습니다.");
            return path;
        }
        static bool Within(string path,string root)
        {return IgnoreCase.Equals(path,root)||path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);}
        static void Roots(Record r,string storage)
        {
            string ap=Root(r.ap),game=Root(r.game),lib=Root(storage);
            Need(IgnoreCase.Equals(ap,r.ap)&&IgnoreCase.Equals(game,r.game)&&
                !Within(ap,game)&&!Within(game,ap)&&!Within(lib,ap)&&!Within(ap,lib)&&!Within(lib,game)&&!Within(game,lib),
                "AP, SC2, 격납고 보관소는 서로 겹치지 않는 실제 폴더여야 합니다.");
            Storage.RequireInstallDirectoryIdentity(ap,r.apId);
            Storage.RequireInstallDirectoryIdentity(game,r.gameId);
            foreach(string marker in new[]{"worlds/sc2/client.py","worlds/sc2/client_gui.py"})
                Need(File.Exists(Data.IoPath(Data.Under(ap,marker))),"Archipelago SC2 런타임이 준비되지 않았습니다.");
            Need(File.Exists(Data.IoPath(Data.Under(game,"StarCraft II.exe"))),"StarCraft II 설치 위치가 아닙니다.");
        }
        static string Target(Record r,string entry)
        {
            var parts=StandaloneZip.Parts(entry);
            Need(parts.Length>=2,"외부 대상 경로 오류");
            Need(IgnoreCase.Equals(parts[0],"AP_ROOT")||IgnoreCase.Equals(parts[0],"SC2_ROOT"),"외부 대상 루트 오류");
            return Data.Under(IgnoreCase.Equals(parts[0],"AP_ROOT")?r.ap:r.game,String.Join("/",parts.Skip(1)));
        }
        static bool IsAp(string entry){return entry.StartsWith("AP_ROOT/",StringComparison.OrdinalIgnoreCase);}
        static void ValidateMapping(Mapping m,bool anchor)
        {
            var p=StandaloneZip.Parts(m.Entry);
            Data.NormalizeCcmZipRelative(m.Entry);
            if(IsAp(m.Entry))
                Need(!anchor&&p.Length==2&&IgnoreCase.Equals(Path.GetExtension(p[1]),".py")&&m.Source!=null,
                    "AP 루트의 원본 확인 가능한 Python 파일만 지원합니다.");
            else if(anchor)
                Need(p.Length==5&&IgnoreCase.Equals(p[0],"SC2_ROOT")&&IgnoreCase.Equals(p[1],"Mods")&&
                    p[2].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)&&IgnoreCase.Equals(p[3],"Base.SC2Data")&&
                    IgnoreCase.Equals(Path.GetExtension(p[4]),".galaxy")&&m.Source!=null,"SC2 버전 확인 대상 오류");
            else
                Need(p.Length==6&&IgnoreCase.Equals(p[0],"SC2_ROOT")&&IgnoreCase.Equals(p[1],"Mods")&&
                    p[2].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)&&
                    System.Text.RegularExpressions.Regex.IsMatch(p[3],@"\A[a-z]{2}[A-Z]{2}\.SC2Data\z")&&
                    IgnoreCase.Equals(p[4],"LocalizedData")&&IgnoreCase.Equals(Path.GetExtension(p[5]),".txt"),
                    "SC2 현지화 파일 경로 오류");
            if(m.Source!=null){StandaloneZip.Parts(m.Source);Data.NormalizeCcmZipRelative(m.Source);}
        }
        static byte[] Entry(ZipArchive archive,string name)
        {
            var matches=archive.Entries.Where(e=>IgnoreCase.Equals(e.FullName.Replace('\\','/'),name)).ToArray();
            Need(matches.Length==1&&matches[0].Length>=0&&matches[0].Length<=MemberLimit&&
                ((matches[0].ExternalAttributes>>16)&0xf000)!=0xa000,"ZIP 원본 항목 중복·누락·크기 오류: "+name);
            using(var input=matches[0].Open())
            using(var output=new MemoryStream())
            {
                var buffer=new byte[64*1024];int read;
                while((read=input.Read(buffer,0,buffer.Length))>0)
                {
                    Need(output.Length+read<=matches[0].Length,"ZIP 항목 실제 크기 오류");
                    output.Write(buffer,0,read);
                }
                Need(output.Length==matches[0].Length,"ZIP 항목 실제 크기 불일치");
                return output.ToArray();
            }
        }
        // The publisher's installer either copies these text payloads exactly
        // or reads text and writes it on Windows. No whitespace or semantic
        // normalization is accepted; only the documented newline conversion.
        static byte[][] Variants(byte[] bytes,bool text)
        {
            if(!text)return new[]{bytes};
            string decoded=StrictUtf8.GetString(bytes);
            byte[] windows=StrictUtf8.GetBytes(decoded.Replace("\r\n","\n").Replace("\r","\n").Replace("\n","\r\n"));
            return Sha(windows)==Sha(bytes)?new[]{bytes}:new[]{bytes,windows};
        }
        static Material Load(string source,string delta)
        {
            source=ZipPath(source);delta=ZipPath(delta);
            Need(!IgnoreCase.Equals(source,delta),"제작자 원본과 번역 ZIP을 따로 선택해 주세요.");
            LocalDeltaImport.PreviewExternalRoots(delta);
            using(var srcParents=new VerifiedRecycle.ParentPins(source))
            using(var deltaParents=new VerifiedRecycle.ParentPins(delta))
            using(var src=new FileStream(Data.IoPath(source),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            using(var patch=new FileStream(Data.IoPath(delta),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
            {
                string srcHash=Data.HashOpen(src,CancellationToken.None),deltaHash=Data.HashOpen(patch,CancellationToken.None);
                var profile=Profiles.SingleOrDefault(p=>p.SourceSha==srcHash&&p.DeltaSha==deltaHash);
                Need(profile!=null,"검토된 원본 버전과 번역 ZIP의 SHA-256 조합이 아닙니다. 적용하지 않았습니다.");
                src.Position=0;patch.Position=0;
                using(var original=new ZipArchive(src,ZipArchiveMode.Read,true))
                using(var localized=new ZipArchive(patch,ZipArchiveMode.Read,true))
                {
                    var version=Data.Json.Deserialize<Dictionary<string,object>>(StrictUtf8.GetString(Entry(original,profile.VersionMember)));
                    object actual;
                    Need(version!=null&&version.TryGetValue(profile.VersionField,out actual)&&String.Equals(actual as string,profile.Version,StringComparison.Ordinal),
                        "제작자 버전 정보가 검토된 버전과 다릅니다.");
                    Need(profile.Files.Length>0&&profile.Files.Length<=64&&profile.Anchors.Length>0&&profile.Anchors.Length<=64,"검토된 파일 목록 오류");
                    var targets=new HashSet<string>(IgnoreCase);
                    var material=new Material{Profile=profile};long total=0;
                    foreach(var m in profile.Files)
                    {
                        ValidateMapping(m,false);
                        Need(targets.Add(m.Entry),"검토된 대상 중복");
                        byte[] bytes=Entry(localized,m.Entry);
                        total+=bytes.Length;Need(total<=64L*1024*1024,"외부 연동 패치 크기 한도 초과");
                        material.After.Add(m.Entry,bytes);
                        material.Before.Add(m.Entry,m.Source==null?new byte[0][]:Variants(Entry(original,m.Source),m.TextVariant));
                    }
                    Need(localized.Entries.Where(e=>!String.IsNullOrEmpty(e.Name)).Count()==targets.Count&&
                        localized.Entries.Where(e=>!String.IsNullOrEmpty(e.Name)).All(e=>targets.Contains(e.FullName.Replace('\\','/'))),
                        "검토된 목록 밖의 번역 파일이 있습니다.");
                    foreach(var anchor in profile.Anchors)
                    {
                        ValidateMapping(anchor,true);
                        Need(!targets.Contains(anchor.Entry),"버전 증거와 변경 파일이 겹칩니다.");
                        material.Anchors.Add(anchor.Entry,Variants(Entry(original,anchor.Source),anchor.TextVariant));
                    }
                    foreach(var target in targets.Where(x=>!IsAp(x)))
                    {
                        string mod=String.Join("/",target.Split('/').Take(3))+"/";
                        Need(material.Anchors.Keys.Any(a=>a.StartsWith(mod,StringComparison.OrdinalIgnoreCase)),
                            "변경할 SC2 모드의 원본 버전 증거가 없습니다.");
                    }
                    srcParents.Verify();deltaParents.Verify();return material;
                }
            }
        }
        static string PathForJournal(string storage){return Data.Under(storage,JournalName);}
        internal static bool HasRecord(string storage){return Data.CheckedAttributes(PathForJournal(storage)).HasValue;}
        internal static bool HasUnsettledRecord(string storage)
        {
            if(!HasRecord(storage))return false;
            MoveJournalWriter.JournalProof proof;return Read(storage,out proof).phase!="applied";
        }
        internal static void RequireSourcePreserved(string storage,string zip)
        {
            if(!HasRecord(storage))return;
            MoveJournalWriter.JournalProof proof;var r=Read(storage,out proof);
            string path=Path.GetFullPath(zip);
            if(IgnoreCase.Equals(path,r.source)||IgnoreCase.Equals(path,r.delta))
                throw new IOException("외부 연동 번역의 복구에 필요한 원본 또는 번역 ZIP은 정리하지 않습니다.");
        }
        internal static void RequireRemoved(string storage)
        {
            if(HasRecord(storage))
                throw new IOException("외부 연동 번역의 원본 복구가 필요합니다. 설정의 '외부 연동 번역 복구·제거'에서 먼저 처리해 주세요.");
        }
        // Protect just the files/containers actually owned by a reviewed
        // overlay. Unrelated campaign maps and mods remain installable.
        static void CheckOverlap(Record r,string game,IEnumerable<string> paths)
        {
            if(String.IsNullOrWhiteSpace(game))return;
            string full=Path.GetFullPath(game).TrimEnd('\\');
            if(!IgnoreCase.Equals(full,r.game)&&Storage.InstallDirectoryIdentity(full)!=r.gameId)return;
            var profile=Profiles.SingleOrDefault(p=>p.Key==r.profile);
            Need(profile!=null,"외부 연동 복구 프로필 오류");
            var protectedPaths=profile.Files.Concat(profile.Anchors)
                .Where(m=>!IsAp(m.Entry)).Select(m=>Target(r,m.Entry)).ToArray();
            foreach(string path in paths)
            {
                string target=Data.Under(full,path);
                if(protectedPaths.Any(p=>Within(target,p)||Within(p,target)))
                    throw new IOException("외부 연동 번역이 관리하는 모드와 설치 범위가 겹칩니다. 해당 번역을 먼저 복구해 주세요: "+path);
            }
        }
        internal static void RequireNoOverlap(string storage,string game,IEnumerable<string> paths)
        {
            if(!HasRecord(storage))return;
            MoveJournalWriter.JournalProof proof;var r=Read(storage,out proof);
            Need(r.phase=="applied","미완료 외부 연동 번역을 먼저 복구해 주세요.");
            CheckOverlap(r,game,paths);
        }
        static void RequireOrdinaryOwnershipClear(string storage,Record r)
        {
            MoveJournalWriter.JournalProof proof;
            var current=Library.ReadBoundJson<State>(Data.Under(storage,"active.json"),16*1024*1024,out proof);
            if(current!=null)
                CheckOverlap(r,current.gameRoot,(current.files??new List<OwnedFile>())
                    .Concat(current.managed??new List<OwnedFile>())
                    .Concat(current.originals??new List<OwnedFile>()).Select(f=>f.path));
            var vanilla=Library.ReadBoundJson<VanillaCcmState>(Data.Under(storage,"vanilla-ccm-active.json"),16*1024*1024,out proof);
            if(vanilla!=null)
                CheckOverlap(r,vanilla.gameRoot,(vanilla.branches??new List<VanillaCcmBranch>())
                    .SelectMany(b=>b.copied??new List<string>())
                    .Concat((vanilla.dependencies??new List<VanillaCcmDependency>()).Select(d=>d.node.path))
                    .Concat((vanilla.maps??new List<VanillaCcmDependency>()).Select(d=>d.node.path))
                    .Concat((vanilla.preservedMods??new List<OwnedFile>()).Select(d=>d.path)));
            var dedicated=Library.ReadBoundJson<DedicatedState>(Data.Under(storage,"dedicated/installed.json"),16*1024*1024,out proof);
            if(dedicated!=null)
                CheckOverlap(r,dedicated.gameRoot,(dedicated.installed??new List<DedicatedInstalled>())
                    .Where(i=>i.release!=null&&i.release.files!=null).SelectMany(i=>i.release.files.Select(f=>f.path))
                    .Concat((dedicated.originals??new List<DedicatedOriginal>()).Select(f=>f.path)));
        }
        static bool SameIndex(string a,string b)
        {
            if(String.IsNullOrWhiteSpace(a)||String.IsNullOrWhiteSpace(b))return false;
            var aa=a.Split(':');var bb=b.Split(':');
            return aa.Length==5&&bb.Length==5&&aa.Take(3).SequenceEqual(bb.Take(3));
        }
        static Record Read(string storage,out MoveJournalWriter.JournalProof proof)
        {
            var r=Library.ReadBoundJson<Record>(PathForJournal(storage),2*1024*1024,out proof);
            Need(r!=null&&proof!=null&&r.schema==1&&SameIndex(r.identity,proof.identity)&&
                new[]{"prepared","applied","removing"}.Contains(r.phase)&&r.files!=null&&r.directories!=null,"복구 기록이 없거나 변경되었습니다.");
            return r;
        }
        static MoveJournalWriter.JournalProof Save(string storage,Record r,MoveJournalWriter.JournalProof old)
        {
            return Library.PublishProtectedStateWithIntent(PathForJournal(storage),identity=>{
                r.identity=identity;return Library.IdentityBytes(r);
            },old,null);
        }
        static void VerifyAnchors(Record r,Material m)
        {
            foreach(var a in m.Anchors)
            {
                string path=Target(r,a.Key);
                var p=Library.OptionalStateProof(path);
                Need(p!=null&&a.Value.Any(b=>Sha(b)==p.sha),"설치된 SC2 모드가 제작자 원본 버전과 다릅니다: "+a.Key);
            }
        }
        static IEnumerable<string> AllowedDirs(Record r,Material m)
        {
            foreach(string entry in m.After.Keys.Where(x=>!IsAp(x)))
            {
                var p=entry.Split('/');
                yield return String.Join("/",p.Take(4));
                yield return String.Join("/",p.Take(5));
            }
        }
        static void ValidateRecord(Record r,string storage,Material m)
        {
            Roots(r,storage);VerifyAnchors(r,m);
            Need(r.profile==m.Profile.Key&&r.files.Count==m.Profile.Files.Length&&r.directories.Count<=128,"복구 기록의 프로필 또는 파일 수 불일치");
            var allowed=new HashSet<string>(AllowedDirs(r,m),IgnoreCase);
            var seen=new HashSet<string>(IgnoreCase);
            foreach(var d in r.directories)
                Need(d!=null&&allowed.Contains(d.entry)&&seen.Add(d.entry)&&!String.IsNullOrEmpty(d.identity),"복구 기록의 소유 폴더가 올바르지 않습니다.");
            for(int i=0;i<r.files.Count;i++)
            {
                var row=r.files[i];var map=m.Profile.Files[i];
                Need(row!=null&&row.entry==map.Entry&&row.afterSha==Sha(m.After[map.Entry]),"복구 기록의 대상 또는 번역 SHA 불일치");
                var variants=m.Before[map.Entry];
                Need(variants.Length==0?row.beforeSha==null&&row.beforeIdentity==null:
                    row.beforeSha!=null&&!String.IsNullOrEmpty(row.beforeIdentity)&&variants.Any(b=>Sha(b)==row.beforeSha),
                    "복구 기록의 원본 SHA 불일치");
                Need(row.beforeSha!=row.afterSha,"동일 내용의 파일을 교체 대상으로 사용할 수 없습니다.");
            }
        }
        internal static Review Inspect(string source,string delta,string storage,string ap,string game)
        {
            Need(!HasRecord(storage),"이전 외부 연동 번역을 먼저 복구 또는 제거해 주세요.");
            var material=Load(source,delta);
            var r=new Record{schema=1,phase="prepared",profile=material.Profile.Key,
                source=ZipPath(source),delta=ZipPath(delta),ap=Root(ap),game=Root(game),
                files=new List<FileRecord>(),directories=new List<DirectoryRecord>()};
            r.apId=Storage.InstallDirectoryIdentity(r.ap);r.gameId=Storage.InstallDirectoryIdentity(r.game);
            Roots(r,storage);VerifyAnchors(r,material);
            RequireOrdinaryOwnershipClear(storage,r);
            foreach(var map in material.Profile.Files)
            {
                string path=Target(r,map.Entry);
                var current=Library.OptionalStateProof(path);
                var before=material.Before[map.Entry];
                Need(before.Length==0?current==null:current!=null&&before.Any(b=>Sha(b)==current.sha),
                    "기존 설치본이 원본과 다르거나 이미 다른 번역 파일이 있습니다: "+map.Entry);
                r.files.Add(new FileRecord{entry=map.Entry,beforeSha=current==null?null:current.sha,
                    beforeIdentity=current==null?null:current.identity,afterSha=Sha(material.After[map.Entry])});
            }
            ValidateRecord(r,storage,material);
            return new Review{Plan=r,Summary="검토된 제작자 버전 "+material.Profile.Version+"\nAP 위치: "+r.ap+
                "\nSC2 위치: "+r.game+"\n\n"+String.Join("\n",r.files.Select(x=>(x.beforeSha==null?"추가: ":"교체: ")+x.entry))+
                "\n\n원본 ZIP·번역 ZIP을 보존하며 Python 또는 제작자 프로그램을 실행하지 않습니다. 외부 런처와 게임을 모두 닫은 상태에서만 진행해 주세요."};
        }
        static bool IsBefore(FileRecord row,MoveJournalWriter.JournalProof p)
        {return row.beforeSha==null?p==null:p!=null&&p.sha==row.beforeSha&&
            (p.identity==row.beforeIdentity||SameIndex(p.identity,row.restoreIdentity));}
        static bool IsAfter(FileRecord row,MoveJournalWriter.JournalProof p)
        {return p!=null&&p.sha==row.afterSha&&SameIndex(p.identity,row.afterIdentity);}
        static void RequireKnown(Record r)
        {
            foreach(var row in r.files)
            {
                string path=Target(r,row.entry);
                var current=Library.OptionalStateProof(path);
                Need(IsBefore(row,current)||IsAfter(row,current),"외부에서 변경된 파일을 덮어쓰거나 삭제하지 않습니다: "+row.entry);
                if(current!=null)Library.CheckLocks(path);
            }
        }
        static void MakeParents(string storage,Record r,Material m,ref MoveJournalWriter.JournalProof proof)
        {
            foreach(string entry in AllowedDirs(r,m).Distinct(IgnoreCase))
            {
                string dir=Target(r,entry);
                if(Directory.Exists(Data.IoPath(dir)))continue;
                Need(!Data.CheckedAttributes(dir).HasValue,"설치 폴더와 충돌하는 파일이 있습니다.");
                string identity=Storage.TryCreateOwnedInstallDirectory(dir);
                Need(identity!=null,"설치 폴더가 동시에 생성되었습니다. 재검토가 필요합니다.");
                r.directories.Add(new DirectoryRecord{entry=entry,identity=identity});
                proof=Save(storage,r,proof);
            }
        }
        static void Undo(string storage,Record r,Material m,ref MoveJournalWriter.JournalProof proof)
        {
            ValidateRecord(r,storage,m);RequireKnown(r);
            r.phase="removing";proof=Save(storage,r,proof);
            for(int i=r.files.Count-1;i>=0;i--)
            {
                var row=r.files[i];string path=Target(r,row.entry);
                var current=Library.OptionalStateProof(path);
                if(IsBefore(row,current))continue;
                Need(IsAfter(row,current),"외부 변경된 파일을 보존합니다: "+row.entry);
                if(row.beforeSha==null)Storage.DeleteExactInstallFile(path,current.sha,current.identity);
                else
                {
                    byte[] bytes=m.Before[row.entry].Single(b=>Sha(b)==row.beforeSha);
                    var previous=proof;
                    var restored=Library.PublishProtectedStateWithIntent(path,identity=>bytes,current,
                        next=>{row.restoreIdentity=next.identity;previous=Save(storage,r,previous);},false,true);
                    proof=previous;row.restoreIdentity=restored.identity;proof=Save(storage,r,proof);
                }
                Need(IsBefore(row,Library.OptionalStateProof(path)),"원본 복구 확인 실패: "+row.entry);
            }
            foreach(var d in r.directories.OrderByDescending(x=>x.entry.Length))
            {
                string dir=Target(r,d.entry);
                if(Directory.Exists(Data.IoPath(dir)))
                {
                    Storage.RequireInstallDirectoryIdentity(dir,d.identity);
                    Storage.RemoveEmptyInstallFolder(dir,d.identity);
                    if(Directory.Exists(Data.IoPath(dir))&&!Data.Entries(dir).Any())
                        throw new IOException("비어 있는 설치 전용 폴더를 정리하지 못했습니다: "+d.entry);
                }
            }
            Need(r.files.All(f=>IsBefore(f,Library.OptionalStateProof(Target(r,f.entry)))),"최종 복구 파일 확인 실패");
            Library.RequireOptionalStateProof(PathForJournal(storage),proof);
            Storage.DeleteExactInstallFile(PathForJournal(storage),proof.sha,proof.identity);
            Need(!HasRecord(storage),"복구 기록 정리 실패");
        }
        internal static void Apply(Review review,string storage,CancellationToken cancellation)
        {
            Need(review!=null&&review.Plan!=null,"미리보기 확인이 필요합니다.");
            var r=review.Plan;
            using(var gate=CcmTransitionGate.EnterExternalRoot(storage,r.game,r.apId,false))
            {
                cancellation.ThrowIfCancellationRequested();
                ExternalCampaigns.RequireGameClosed(r.game);
                Need(!HasRecord(storage),"외부 연동 번역 기록이 이미 있습니다.");
                var m=Load(r.source,r.delta);
                ValidateRecord(r,storage,m);
                RequireOrdinaryOwnershipClear(storage,r);
                Need(r.files.All(f=>IsBefore(f,Library.OptionalStateProof(Target(r,f.entry)))),"미리보기 이후 원본 또는 설치 경로가 변경되었습니다.");
                RequireKnown(r);
                var proof=Save(storage,r,null);
                try
                {
                    MakeParents(storage,r,m,ref proof);
                    int done=0;
                    foreach(var row in r.files)
                    {
                        cancellation.ThrowIfCancellationRequested();Roots(r,storage);
                        string path=Target(r,row.entry);
                        var current=Library.OptionalStateProof(path);
                        Need(IsBefore(row,current),"설치 전에 원본 파일이 변경되었습니다.");
                        byte[] bytes=m.After[row.entry];
                        var installed=Library.PublishProtectedStateWithIntent(path,identity=>bytes,current,
                            next=>{row.afterIdentity=next.identity;proof=Save(storage,r,proof);},false,true);
                        row.afterIdentity=installed.identity;proof=Save(storage,r,proof);
                        Need(IsAfter(row,Library.OptionalStateProof(path)),"적용 파일 확인 실패");
                        done++;
                    }
                    cancellation.ThrowIfCancellationRequested();
                    Need(r.files.All(f=>IsAfter(f,Library.OptionalStateProof(Target(r,f.entry)))),"최종 설치 파일 확인 실패");
                    r.phase="applied";proof=Save(storage,r,proof);
                }
                catch(Exception error)
                {
                    try{Library.RequireOptionalStateProof(PathForJournal(storage),proof);Undo(storage,r,m,ref proof);}
                    catch(Exception recovery){throw new IOException("외부 연동 번역 적용 실패 후 복구가 완료되지 않았습니다. 원본과 복구 기록을 보존했습니다.",new AggregateException(error,recovery));}
                    throw;
                }
            }
        }
        internal static string DescribeRecord(string storage)
        {
            return InspectRemoval(storage).Summary;
        }
        internal static RemovalReview InspectRemoval(string storage)
        {
            MoveJournalWriter.JournalProof prior;var initial=Read(storage,out prior);
            return new RemovalReview {Plan=initial,Proof=prior,Summary=
                (initial.phase=="applied"?"설치된 외부 연동 번역":"미완료 외부 연동 번역")+"\nAP 위치: "+initial.ap+
                "\nSC2 위치: "+initial.game+"\n파일 "+initial.files.Count+"개\n\n원본 버전과 설치 파일을 다시 검증한 뒤 원래 상태로 복구합니다."};
        }
        internal static void Remove(string storage)
        {RemoveReviewed(storage,InspectRemoval(storage));}
        internal static void RemoveReviewed(string storage,RemovalReview approved)
        {
            Need(approved!=null&&approved.Plan!=null&&approved.Proof!=null,"복구 승인 기록이 없습니다.");
            var initial=approved.Plan;
            using(var gate=CcmTransitionGate.EnterExternalRoot(storage,initial.game,initial.apId,true))
            {
                ExternalCampaigns.RequireGameClosed(initial.game);
                MoveJournalWriter.JournalProof proof;var r=Read(storage,out proof);
                MoveJournalWriter.RequireProof(proof,approved.Proof);
                var m=Load(r.source,r.delta);
                RequireOrdinaryOwnershipClear(storage,r);
                Undo(storage,r,m,ref proof);
            }
        }
    }
}
