using System;
using System.Collections.Generic;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CampaignHangar
{
    internal sealed class CcmCampaignStartOption
    {
        internal string Key,Title,Map;
        public override string ToString(){return Title;}
    }
    // A raw -run target is a test document. A separate, short-lived map uses
    // SC2's native offline transition to enter the untouched campaign normally.
    internal static class CcmCampaignTransition
    {
        static readonly object Sync=new object();
        static readonly Dictionary<string,Tuple<string,string>> Cache=new Dictionary<string,Tuple<string,string>>();
        static readonly string[] Terrain={"MapInfo","DocumentHeader","CellAttribute_Cda","CellAttribute_Pnp",
            "t3CellFlags","t3FluffDoodad","t3HardTile","t3HeightMap","t3SyncCliffLevel",
            "t3SyncHeightMap","t3SyncTextureInfo","t3Terrain.xml","t3TextureMasks","t3VertCol","t3Water"};
        static string Hash(byte[] bytes)
        {using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        internal static int CampaignIndex(string slot,string map)
        {
            if(slot=="wol")return 0;
            if(slot=="hots")return 1;
            if(slot=="nco")return 5;
            if(slot=="lotv")
            {
                string path=map.Replace('\\','/').ToLowerInvariant();
                if(path.Contains("/voidprologue/"))return 2;
                if(path.EndsWith("/sc2epilogue01.sc2map"))return 4;
                return 3;
            }
            throw new InvalidDataException("캠페인 실행 구분을 확인하지 못했습니다.");
        }
        internal static string TransitionScript(string map,int index,CcmDifficulty difficulty)
        {
            if(String.IsNullOrWhiteSpace(map)||map.StartsWith("/",StringComparison.Ordinal)||
                map.Split('/').Any(x=>x==".."||x=="."||x.Length==0)||
                map.Any(x=>x<' '||x=='"'||x=='\\'||x==':')||!map.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("캠페인 전환 맵 경로가 올바르지 않습니다.");
            int level=(int)difficulty;
            if(level<0||level>4)throw new InvalidDataException("지원하지 않는 캠페인 난이도입니다.");
            return "include \"TriggerLibs/NativeLib\"\n"+
                "bool C20Transition(bool testConds, bool runActions) {\n"+
                "    if (!runActions) { return true; }\n"+
                "    GameSetNextCampaignIndex(PlayerGroupAll(), "+index+");\n"+
                (level==0?"":"    SetNextMissionDifficulty(PlayerGroupAll(), "+level+");\n")+
                "    GameSetNextMap(\""+map+"\");\n"+
                "    GameOver(1, c_gameOverTie, false, false);\n    return true;\n}\n"+
                "void InitMap() {\n    trigger t = TriggerCreate(\"C20Transition\");\n"+
                "    TriggerAddEventTimeElapsed(t, 0.25, c_timeReal);\n}\n";
        }
        static void CString(BinaryReader reader)
        {for(int n=0;n<65536;n++){if(reader.ReadByte()==0)return;}throw new InvalidDataException("맵 정보 문자열이 너무 깁니다.");}
        static void ShortString(BinaryReader reader)
        {int n=reader.ReadUInt16();if(reader.ReadBytes(n).Length!=n)throw new EndOfStreamException();}
        static int Bits(uint value){int n=0;while(value!=0){n+=(int)(value&1);value>>=1;}return n;}
        internal static byte[] LoaderMapInfo(byte[] source)
        {
            if(source==null||source.Length>1024*1024)throw new InvalidDataException("맵 정보가 없습니다.");
            var result=(byte[])source.Clone();
            using(var stream=new MemoryStream(result,true))
            using(var r=new BinaryReader(stream,System.Text.Encoding.UTF8))
            using(var w=new BinaryWriter(stream,System.Text.Encoding.UTF8))
            {
                if(r.ReadUInt32()!=0x4d617049)throw new InvalidDataException("맵 정보 형식이 올바르지 않습니다.");
                uint version=r.ReadUInt32();
                if(version<18||version>39)throw new InvalidDataException("이 맵 정보 판본은 자동 클릭 방식으로 실행해 주세요.");
                ulong integrity=version>=24?r.ReadUInt64():0;r.ReadUInt32();r.ReadUInt32();
                if(r.ReadUInt32()==2)CString(r);
                if(version>=22&&r.ReadUInt32()==2)CString(r);
                if(version>=28)CString(r);if(version>=37)CString(r);
                if(version>=29)r.ReadUInt32();r.ReadUInt32();CString(r);CString(r);
                for(int n=0;n<4;n++)r.ReadUInt32();
                if(version>=19)r.ReadUInt32();
                r.ReadUInt32();CString(r);if(version>=23)ShortString(r);
                if(version>=20)for(int n=0;n<6;n++)r.ReadUInt32();
                if(version>=35){CString(r);ShortString(r);}if(version>=39)ShortString(r);
                long offset=stream.Position;uint flags=r.ReadUInt32(),next=flags&~2u;
                // Only the synthetic loader's wait-for-key is disabled. Never
                // mask script errors or alter the target's MapInfo.
                stream.Position=offset;w.Write(next);
                if(version>=24){stream.Position=8;w.Write(checked(integrity+(ulong)(Bits(flags)-Bits(next))));}
            }
            return result;
        }
        static Dictionary<string,byte[]> ReadTerrain(string full)
        {
            if(!Directory.Exists(full))return StormMpq.ReadOnlyTransitionMembers(full,Terrain);
            var members=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach(string name in Terrain)
            {
                string file=Path.Combine(full,name);CcmSaveArchive.NoLinks(file);
                if(!File.Exists(file))continue;
                if(new FileInfo(file).Length>32L*1024*1024)throw new InvalidDataException("전환 지형 정보가 너무 큽니다.");
                members.Add(name,File.ReadAllBytes(file));
            }
            return members;
        }
        static bool CompleteTerrain(Dictionary<string,byte[]> members)
        {return members.ContainsKey("MapInfo")&&members.ContainsKey("DocumentHeader")&&members.ContainsKey("t3Terrain.xml");}
        internal static string NativeStoryDependency(string slot)
        {
            string story=slot=="wol"?"LibertyStory":slot=="hots"?"SwarmStory":
                slot=="lotv"||slot=="nco"?"VoidStory":null;
            if(story==null)throw new InvalidDataException("캠페인 전환 의존성을 확인하지 못했습니다.");
            return "bnet:"+(story=="LibertyStory"?"Liberty Story":story=="SwarmStory"?"Swarm Story":"Void Story")+
                " (Campaign)/0.0/999,file:Campaigns/"+story+".SC2Campaign";
        }
        // The engine reads the binary dependency list as well as DocumentInfo.
        // Retaining the destination's mod chain in the bootstrap header can load
        // that chain twice and break native campaign initialization (Revolite).
        // Only the generated loader's v8 dependency table is replaced; all
        // other header bytes, source archives and destination scripts are kept.
        internal static byte[] LoaderDocumentHeader(byte[] source,string slot)
        {
            if(source==null||source.Length<52||source.Length>32*1024*1024||
                BitConverter.ToUInt32(source,0)!=0x53433248||BitConverter.ToUInt32(source,4)!=8)
                throw new InvalidDataException("전환 맵의 DocumentHeader 판본을 확인하지 못했습니다. 자동 클릭 방식으로 실행해 주세요.");
            uint count=BitConverter.ToUInt32(source,44);
            if(count>256)throw new InvalidDataException("전환 맵 의존성 개수가 올바르지 않습니다.");
            int offset=48;
            var utf8=new System.Text.UTF8Encoding(false,true);
            try
            {
                for(uint i=0;i<count;i++)
                {
                    int end=Array.IndexOf(source,(byte)0,offset);
                    if(end<=offset||end-offset>4096||end>source.Length-5)
                        throw new InvalidDataException("전환 맵 의존성 항목이 손상되었습니다.");
                    string value=utf8.GetString(source,offset,end-offset);
                    if((!value.StartsWith("file:",StringComparison.OrdinalIgnoreCase)&&
                        !value.StartsWith("bnet:",StringComparison.OrdinalIgnoreCase))||value.Any(Char.IsControl))
                        throw new InvalidDataException("전환 맵 의존성 항목 형식이 올바르지 않습니다.");
                    offset=end+1;
                }
                // Confirm the remaining locale table is fully bounded before
                // splicing it, so a damaged dependency count cannot eat metadata.
                using(var tail=new MemoryStream(source,offset,source.Length-offset,false))
                using(var reader=new BinaryReader(tail,utf8))
                {
                    uint locales=reader.ReadUInt32();
                    if(locales>65536)throw new InvalidDataException("전환 맵 지역화 항목이 너무 많습니다.");
                    for(uint i=0;i<locales;i++) {ShortString(reader);reader.ReadUInt32();ShortString(reader);}
                    if(tail.Position!=tail.Length)throw new InvalidDataException("전환 맵 지역화 정보 길이가 올바르지 않습니다.");
                }
            }
            catch(EndOfStreamException error){throw new InvalidDataException("전환 맵 헤더가 잘렸습니다.",error);}
            catch(System.Text.DecoderFallbackException error){throw new InvalidDataException("전환 맵 의존성 문자 형식이 올바르지 않습니다.",error);}
            byte[] dependency=utf8.GetBytes(NativeStoryDependency(slot)+"\0");
            using(var result=new MemoryStream())
            using(var writer=new BinaryWriter(result,utf8))
            {
                writer.Write(source,0,44);writer.Write(1u);writer.Write(dependency);
                writer.Write(source,offset,source.Length-offset);writer.Flush();return result.ToArray();
            }
        }
        // A story override can intentionally inherit its geometry from the
        // native campaign archive. Bootstrap the transition using another
        // fully-owned map's terrain ONLY; the destination remains the story
        // entry, and no template script, objects or Bank preload is copied.
        internal static string OwnedTerrainTemplate(string gameRoot,Campaign owner)
        {
            if(owner==null||owner.files==null)return null;
            var candidates=owner.files.Where(x=>x!=null&&!String.IsNullOrWhiteSpace(x.path))
                .Select(x=>x.path.Replace('/','\\'))
                .Where(x=>x.EndsWith("\\t3Terrain.xml",StringComparison.OrdinalIgnoreCase))
                .Select(x=>x.Substring(0,x.LastIndexOf('\\')))
                .Where(x=>x.StartsWith("Maps\\Campaign\\",StringComparison.OrdinalIgnoreCase)&&
                    x.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase);
            foreach(string candidate in candidates)
            {
                var selected=Data.Json.Deserialize<Campaign>(Data.Json.Serialize(owner));selected.launcherMap=candidate;
                string path=CcmCampaignLaunch.EntryMap(gameRoot,selected);
                if(CompleteTerrain(ReadTerrain(path)))return path;
            }
            return null;
        }
        internal static string Prepare(string gameRoot,string sourceMap,string slot,CcmDifficulty difficulty,string cacheRoot=null,Campaign owner=null)
        {
            string maps=Path.Combine(Path.GetFullPath(gameRoot),"Maps").TrimEnd('\\')+"\\";
            string full=Path.GetFullPath(sourceMap);
            if(!full.StartsWith(maps,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("게임 Maps 밖의 전환 대상은 허용하지 않습니다.");
            CcmSaveArchive.NoLinks(full);
            string target=full.Substring(maps.Length).Replace('\\','/');
            int index=CampaignIndex(slot,"/"+target);
            var members=ReadTerrain(full);
            if(!CompleteTerrain(members) && owner!=null)
            {
                // Independently revalidate the requested destination too.
                var destination=Data.Json.Deserialize<Campaign>(Data.Json.Serialize(owner));destination.launcherMap=full;
                CcmCampaignLaunch.EntryMap(gameRoot,destination);
                string template=OwnedTerrainTemplate(gameRoot,owner);
                if(template!=null)members=ReadTerrain(template);
            }
            if(!CompleteTerrain(members))
                throw new InvalidDataException("시작 맵의 지형 정보를 확인하지 못했습니다. 자동 클릭 방식으로 실행해 주세요.");
            if(members.Sum(x=>(long)x.Value.Length)>128L*1024*1024)throw new InvalidDataException("전환 맵 준비 범위를 초과했습니다.");
            members["DocumentHeader"]=LoaderDocumentHeader(members["DocumentHeader"],slot);
            members["MapInfo"]=LoaderMapInfo(members["MapInfo"]);
            members["DocumentInfo"]=System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><DocInfo><ModType><Value>Interface</Value></ModType><Dependencies><Value>"+
                NativeStoryDependency(slot)+"</Value></Dependencies></DocInfo>");
            members["MapScript.galaxy"]=System.Text.Encoding.UTF8.GetBytes(TransitionScript(target,index,difficulty));
            string identity=String.Join("\n",members.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+":"+Hash(x.Value)));
            string key=Hash(System.Text.Encoding.UTF8.GetBytes("CASE20-transition-r493\n"+identity));
            lock(Sync)
            {
                Tuple<string,string> cached;
                if(Cache.TryGetValue(key,out cached))
                {
                    CcmSaveArchive.NoLinks(cached.Item1);
                    if(!File.Exists(cached.Item1)||Data.Hash(cached.Item1)!=cached.Item2)
                        throw new IOException("준비한 캠페인 전환 맵이 변경되어 실행하지 않았습니다.");
                    return cached.Item1;
                }
                string root=cacheRoot??Path.Combine(Path.GetTempPath(),"CampaignHangar","transition-maps");
                CcmSaveArchive.NoLinks(root);Directory.CreateDirectory(root);
                string path=Path.Combine(root,key+"-"+Guid.NewGuid().ToString("N")+".SC2Map");
                StormMpq.CreateTransitionMap(path,members);
                Cache.Add(key,Tuple.Create(path,Data.Hash(path)));return path;
            }
        }
    }

    internal static partial class CcmCampaignLaunch
    {
        internal static List<CcmCampaignStartOption> StartOptions(Campaign item)
        {
            var result=new List<CcmCampaignStartOption>();
            if(item==null||item.slot!="lotv")return result;
            var maps=new HashSet<string>(MissionMapManifest(item).Select(x=>x.Replace('\\','/')),StringComparer.OrdinalIgnoreCase);
            foreach(var option in new[]{
                new CcmCampaignStartOption {Key="prologue",Title="프롤로그 첫 임무",Map="Maps/Campaign/voidprologue/voidprologue01.SC2Map"},
                new CcmCampaignStartOption {Key="main",Title="본편 처음부터",Map="Maps/Campaign/void/paiur01.SC2Map"},
                new CcmCampaignStartOption {Key="epilogue",Title="에필로그 첫 임무",Map="Maps/Campaign/void/sc2epilogue01.SC2Map"}})
                if(maps.Contains(option.Map))result.Add(option);
            return result;
        }
        internal static bool UseNativeNewCampaign(Campaign item,string part)
        {return item!=null&&String.IsNullOrWhiteSpace(item.launcherMap)&&part=="main";}
        internal static string EntryMap(string gameRoot,Campaign item)
        {
            if(item==null||!CampaignApplyMode.ForCcm(item)||item.files==null)
                throw new InvalidDataException("적용 캠페인의 시작 맵 기록이 없습니다.");
            string relative=item.slot=="wol"?@"Maps\Campaign\traynor01.SC2Map":
                item.slot=="hots"?@"Maps\Campaign\swarm\zlab01.SC2Map":
                item.slot=="lotv"?@"Maps\Campaign\void\paiur01.SC2Map":
                item.slot=="nco"?@"Maps\Campaign\nova\nova01.SC2Map":null;
            if(!String.IsNullOrWhiteSpace(item.launcherMap))
            {
                string configured=item.launcherMap.Replace('/','\\');
                if(Path.IsPathRooted(configured))
                {
                    string prefix=Path.GetFullPath(gameRoot).TrimEnd('\\')+"\\";
                    if(!Path.GetFullPath(configured).StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("시작 맵은 적용 게임 폴더 안에 있어야 합니다.");
                    configured=Path.GetFullPath(configured).Substring(prefix.Length);
                }
                relative=configured;
            }
            if(relative==null||!relative.StartsWith("Maps\\",StringComparison.OrdinalIgnoreCase)||
                !relative.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("지원되는 시작 맵 경로가 없습니다.");
            // Some WoL replacements implement their own hub in the native
            // story-entry map and do not ship traynor01 at all. Prefer the
            // ordinary first mission when owned, otherwise accept ONLY the
            // package's canonical story entry. Do not guess arbitrary hub or
            // mission names, and never replace an explicit launcher choice.
            if(item.slot=="wol" && String.IsNullOrWhiteSpace(item.launcherMap) &&
                item.files.All(x=>x!=null&&!String.IsNullOrWhiteSpace(x.path)))
            {
                Func<string,bool> ownsMap=map=>item.files.Any(x=>
                    String.Equals(x.path.Replace('/','\\'),map,StringComparison.OrdinalIgnoreCase)||
                    x.path.Replace('/','\\').StartsWith(map+"\\",StringComparison.OrdinalIgnoreCase));
                string story=@"Maps\Campaign\tstory01.SC2Map";
                if(!ownsMap(relative) && ownsMap(story))relative=story;
            }
            string path=Data.Under(gameRoot,relative);
            if(item.files.Any(x=>x==null||String.IsNullOrWhiteSpace(x.path)))
                throw new InvalidDataException("시작 맵의 파일 소유 기록이 올바르지 않습니다.");
            var owned=item.files.Where(x=>String.Equals(x.path.Replace('/','\\'),relative,StringComparison.OrdinalIgnoreCase)||
                x.path.Replace('/','\\').StartsWith(relative+"\\",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(owned.Length==0)throw new FileNotFoundException(
                "이 캠페인 패키지에 시작 맵이 없습니다. 배틀넷으로 새캠페인을 사용해 주세요.",path);
            CcmSaveArchive.NoLinks(path);
            string verify=File.Exists(path)?path:Path.Combine(path,"DocumentInfo");
            if(!File.Exists(verify)||new FileInfo(verify).Length==0)
                throw new FileNotFoundException("적용된 시작 맵 파일을 찾지 못했습니다.",verify);
            bool packed=File.Exists(path);
            var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var digest in owned)
            {
                string file=Data.Under(gameRoot,digest.path.Replace('/','\\'));
                if((packed&&!String.Equals(file,path,StringComparison.OrdinalIgnoreCase))||
                    (!packed&&!file.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))||
                    digest.directory||!expected.Add(file)||
                    !Regex.IsMatch(digest.hash??"",@"\A[0-9a-fA-F]{64}\z"))
                    throw new InvalidDataException("시작 맵의 파일 소유·해시 기록을 확인할 수 없습니다.");
                CcmSaveArchive.NoLinks(file);
                if(!File.Exists(file)||!String.Equals(digest.hash,Data.Hash(file),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("시작 맵 내부 파일이 적용 기록과 달라 실행을 중단했습니다: "+Path.GetFileName(file));
            }
            if(!expected.Contains(verify))
                throw new InvalidDataException("시작 맵의 DocumentInfo 소유 기록이 없습니다.");
            if(!packed)
            {
                // Folder maps execute their scripts and data, not only
                // DocumentInfo. Reject added files and linked subdirectories.
                var pending=new Stack<string>();pending.Push(path);
                while(pending.Count>0)
                    foreach(string entry in Directory.GetFileSystemEntries(pending.Pop()))
                    {
                        CcmSaveArchive.NoLinks(entry);
                        if(Directory.Exists(entry))pending.Push(entry);
                        else if(!expected.Contains(Path.GetFullPath(entry)))
                            throw new InvalidDataException("시작 맵에 적용 기록에 없는 파일이 있습니다: "+Path.GetFileName(entry));
                    }
            }
            return path;
        }
        internal static ProcessStartInfo NewCampaignMap(string gameRoot,Campaign item,
            CcmDifficulty difficulty=CcmDifficulty.Unspecified)
        {
            // SC2's test-map launch syntax accepts difficulty 1..4.
            // This is a request parameter, not proof that a campaign's
            // scripts honored it or that the mission finished loading.
            string option="";
            switch(difficulty)
            {
                case CcmDifficulty.Unspecified:break;
                case CcmDifficulty.Easy:option=" -difficulty 1";break;
                case CcmDifficulty.Normal:option=" -difficulty 2";break;
                case CcmDifficulty.Hard:option=" -difficulty 3";break;
                case CcmDifficulty.Brutal:option=" -difficulty 4";break;
                default:throw new InvalidDataException("지원되지 않는 즉시 실행 난이도입니다.");
            }
            return new ProcessStartInfo(GameSwitcher(gameRoot),"-run \""+EntryMap(gameRoot,item)+"\""+option) {
                UseShellExecute=false,WorkingDirectory=Path.GetFullPath(gameRoot)
            };
        }
        internal static string[] MissionMapManifest(Campaign item)
        {
            if(item==null||item.files==null)return new string[0];
            var maps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var file in item.files)
            {
                if(file==null||String.IsNullOrWhiteSpace(file.path))continue;
                string path=file.path.Replace('/','\\');
                int end=path.IndexOf(".SC2Map",StringComparison.OrdinalIgnoreCase);
                if(end<0)continue;
                end+=7;
                if(end<path.Length&&path[end]!='\\')continue;
                string root=path.Substring(0,end);
                if(root.StartsWith("Maps\\Campaign\\",StringComparison.OrdinalIgnoreCase))
                    maps.Add(root);
            }
            return maps.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
    public sealed partial class Hangar
    {
        async Task<bool> NavigateCcmRequested(Campaign item,CcmLaunchChoice choice,
            CcmDifficulty difficulty=CcmDifficulty.Unspecified,
            Action verifySelection=null,CcmGameSession expectedGame=null,
            Func<CcmGameSession> observeGame=null,CcmSaveRecord selectedSave=null,
            Action verifyBeforeStart=null,Action verifyAfterDispatch=null)
        {
            TraceCase20Launch("NavigateCcmRequested enter campaign="+(item==null?"":item.id)+
                " family="+(item==null?"":item.slot)+" choice="+choice+
                " saveSelected="+(selectedSave!=null)+
                " map="+(selectedSave==null?"":selectedSave.map)+
                " shaPrefix="+(selectedSave==null||String.IsNullOrWhiteSpace(selectedSave.sha256)?"":selectedSave.sha256.Substring(0,Math.Min(12,selectedSave.sha256.Length))));
            // The launcher may have observed an authenticated SC2 before a
            // menu navigator begins. Pin that exact PID, creation time and
            // executable across the handoff; observing a fresh valid process
            // in the navigator must not silently replace this identity.
            Action verifyPinnedGame=()=>{
                if(verifySelection!=null)verifySelection();
                else RequireCcmLaunchStillSafe(item);
                if(expectedGame!=null&&!CcmDirectLaunch.Same(expectedGame,
                    (observeGame??(()=>CcmDirectLaunch.Observe(game.Text)))()))
                    throw new IOException("실행 중인 스타2의 PID·시작 시각·실행 경로가 바뀌어 메뉴 입력을 중단했습니다.");
            };
            verifyPinnedGame();
            bool fresh=choice==CcmLaunchChoice.QuickLaunch;
            bool manualLoad=choice==CcmLaunchChoice.InGameLoadMenu;
            status.Text="실행된 스타2에서 "+CcmCampaignLaunch.Family(item.slot)+
                (fresh?" 새 캠페인 버튼을 확인하고 있습니다.":
                 manualLoad?" 공식 캠페인 화면과 저장 목록 열기 버튼을 확인하고 있습니다.":
                    " 계속 버튼을 확인하고 있습니다.");
            try
            {
                // Choosing an explicit new-campaign difficulty authorizes
                // menu navigation, not silently overwriting existing
                // account progress. Actual final input requires this
                // operation-specific consent. Isolated QA never asks or
                // sends a real final start.
                bool real=!isolated;
                CcmGameSession pinned=real?CcmDirectLaunch.Observe(game.Text):null;
                if(real&&(pinned==null||expectedGame!=null&&
                    !CcmDirectLaunch.Same(expectedGame,pinned)))
                    throw new IOException("자동 실행의 실제 게임 세션을 확인하지 못했습니다.");
                CcmHubSaveRun nativeHubRun=null;
                if(real&&item.slot=="nco")try {
                    string hubSource=selectedSave==null?(fresh?CcmCampaignLaunch.EntryMap(game.Text,item):null):selectedSave.map;
                    if(selectedSave!=null&&!CcmSaveArchive.OwnedMaps(item).Contains(CcmSaveArchive.NormalizeHubSourceMap(hubSource)))
                        hubSource=CcmSaveArchive.CertifiedHubSource(root,library.CcmSaveDocuments,item,selectedSave);
                    nativeHubRun=CcmSaveArchive.PrepareHubRun(root,library.CcmSaveDocuments,item,hubSource,pinned);
                }catch(Exception error){TraceCase20Launch("native hub Save run not witnessed;reason="+error.Message);}
                CcmMissionTelemetrySnapshot missionTelemetryBaseline=null;
                string expectedMissionMap=null;
                string[] campaignMapPaths=CcmCampaignLaunch.MissionMapManifest(item);
                if(real)
                {
                    if(fresh)
                    {
                        try{expectedMissionMap=CcmCampaignLaunch.EntryMap(game.Text,item);}
                        catch(Exception error){AddJob("임무 ID 비교용 시작 맵 경로를 독립 확인하지 못했습니다: "+error.Message);}
                    }
                    try{missionTelemetryBaseline=CcmMissionTelemetry.CaptureBaseline(library.CcmSaveDocuments);}
                    catch(Exception error){AddJob("임무 텔레메트리 기준 스냅샷 실패(실게임 성공 판정은 보류): "+error.Message);}
                }
                // The user explicitly chose New Campaign and its difficulty.
                // Any separate in-game progress warning remains unapproved.
                bool startAuthorized=real&&fresh&&difficulty!=CcmDifficulty.Unspecified;
                CcmContinueNavigationResult result=null;
                bool resumedExistingSaveChooser=false;
                if(real&&manualLoad)
                {
                    string resumeDiagnostic;
                    result=CcmContinueNavigator.TryResumeExistingSaveChooser(
                        game.Text,pinned,item.slot,selectedSave,campaignMapPaths,
                        verifyPinnedGame,out resumeDiagnostic);
                    resumedExistingSaveChooser=result!=null;
                    TraceCase20Launch("Existing Save chooser resume probe family="+item.slot+
                        " matched="+resumedExistingSaveChooser+";"+resumeDiagnostic);
                }
                if(fresh)
                {
                    result=await CcmContinueNavigator.NewCampaignAsync(game.Text,item.slot,
                        requested:difficulty,verifyBeforeAction:verifyPinnedGame,
                        userAuthorizedActivation:true);
                }
                else if(!resumedExistingSaveChooser)
                {
                    TraceCase20Launch("NavigateAsync dispatch family="+item.slot+
                        " manualLoad="+manualLoad+" pressContinue="+(!manualLoad)+
                        " pinnedPid="+(pinned==null?0:pinned.Id));
                    result=await CcmContinueNavigator.NavigateAsync(game.Text,item.slot,!manualLoad,
                        verifyBeforeAction:verifyPinnedGame,userAuthorizedActivation:true,
                        selectedSave:manualLoad?selectedSave:null);
                    if(result==null)
                        throw new IOException("요청한 캠페인 화면의 관측 결과가 없습니다.");
                    TraceCase20Launch("NavigateAsync result family="+item.slot+
                        " reachedContinue="+result.ReachedContinue+
                        " continueClicked="+result.ContinueClicked+
                        " state="+result.LastObservedState+
                        " hwnd="+result.RequestWindowHandle+" pid="+result.RequestProcessId);
                }
                else TraceCase20Launch("NavigateAsync skipped; verified existing Save chooser will be resumed without More/Save input");
                if(result==null)
                    throw new IOException("요청한 캠페인 화면의 관측 결과가 없습니다.");
                if(real)
                {
                    result.MissionTelemetryBaseline=missionTelemetryBaseline;
                    result.MissionExpectedFamily=item.slot;
                    result.MissionExpectedMap=expectedMissionMap;
                    result.MissionCampaignMapPaths=campaignMapPaths;
                    if(missionTelemetryBaseline==null)
                        result.MissionTelemetryFailure="실제 게임 UserLogs 기준 스냅샷을 확보하지 못했습니다.";
                }
                verifyPinnedGame();
                if(result==null||(fresh?(!result.ReachedDifficulty||
                    (difficulty!=CcmDifficulty.Unspecified&&(!result.DifficultyClicked||
                        (!isolated&&!result.DifficultySelectionVerified)))):
                    (!result.ReachedContinue||result.ContinueClicked!=(!manualLoad))))
                    throw new IOException("요청한 캠페인 화면을 확인하지 못했습니다.");
                if(real&&manualLoad)
                {
                    TraceCase20Launch("OpenSavedGameMenuAsync dispatch family="+item.slot+
                        " map="+(selectedSave==null?"":selectedSave.map));
                    result=await CcmContinueNavigator.OpenSavedGameMenuAsync(
                        game.Text,pinned,result,verifyPinnedGame,selectedSave,campaignMapPaths);
                    TraceCase20Launch("OpenSavedGameMenuAsync result state="+result.LastObservedState+
                        " more="+result.MoreMenuInputDispatched+
                        " saveMenu="+result.SaveMenuInputDispatched+
                        " chooser="+result.SaveChooserDialogObserved+
                        " row="+result.SaveRowSelectedObserved+
                        " load="+result.SaveLoadInputDispatched+
                        " hud="+result.MissionHudObserved+
                        " playable="+result.MissionPlayableVerified+
                        " failure="+(result.FailureReason??""));
                    if(result.LaunchHandoffVerified)try {CcmSaveArchive.ConfirmHubRun(root,library.CcmSaveDocuments,item,nativeHubRun);}
                    catch(Exception error){TraceCase20Launch("native hub Save witness not published;reason="+error.Message);}
                    if(result.SaveLoadInputDispatched)
                    {
                        status.Text=item.name+" · "+result.LastObservedState+" · "+
                            (result.MissionEntered?"임무 HUD 확인":"임무 진입 미확인")+" · "+
                            (result.FailureReason??"");
                        AddJob(status.Text);AddJob(result.EvidenceSummary());
                        return result.RequestDeliveredOnly||result.LaunchHandoffVerified||result.MissionEntryVerified||result.MissionSetupScreenObserved;
                    }
                    status.Text=item.name+" · "+result.LastObservedState+" · "+result.FailureReason;
                    AddJob(status.Text);
                    return false; // Not a verified save load.
                }
                if(real&&(startAuthorized||!fresh&&!manualLoad))
                {
                    if(!CcmDirectLaunch.Same(pinned,CcmDirectLaunch.Observe(game.Text)))
                        throw new IOException("실행 관측 전에 게임 세션이 바뀌었습니다.");
                    status.Text=item.name+" · 실제 시작/로딩/임무 화면을 확인하고 있습니다.";
                    result=startAuthorized?
                        await CcmContinueNavigator.ConfirmSelectedCampaignAsync(
                            game.Text,result,pinned,()=>{
                                if(verifyBeforeStart!=null)verifyBeforeStart();
                                verifyPinnedGame();
                            },true,verifyAfterDispatch):
                        await CcmContinueNavigator.ObserveMissionAfterRequestAsync(
                            game.Text,pinned,result,verifyPinnedGame);
                    if(result.LaunchHandoffVerified)try {CcmSaveArchive.ConfirmHubRun(root,library.CcmSaveDocuments,item,nativeHubRun);}
                    catch(Exception error){TraceCase20Launch("native hub Save witness not published;reason="+error.Message);}
                    // A confirmed HUD is reported separately from a
                    // playable/difficulty-proven mission. Never tell the
                    // user to relaunch automatically after uncertain input.
                    status.Text=item.name+" · "+(result.RequestDeliveredOnly?"실행 요청 전달 · 게임 화면에서 진입을 확인해 주세요":result.LaunchHandoffVerified?
                        "게임 진입 확인 · 자동화 종료":result.LastObservedState+
                        " · "+(result.MissionEntered?"임무 HUD 확인":"임무 진입 미확인")+
                        (result.MissionClockAdvancing?" · 진행 시계 확인":"")+
                        " · "+(result.FailureReason??""));
                    AddJob(status.Text);
                    AddJob(result.EvidenceSummary());
                    return result.RequestDeliveredOnly||result.LaunchHandoffVerified||result.MissionEntryVerified||result.MissionSetupScreenObserved;
                }
                status.Text=item.name+" · "+(manualLoad?
                    "공식 게임 캠페인 메뉴 확인 · 저장 불러오기 메뉴/저장 선택/불러오기는 사용자가 게임에서 직접 실행해 주세요. 자동 Save 입력·로딩 없음.":
                    fresh?
                    (difficulty==CcmDifficulty.Unspecified?
                        "새 캠페인 난이도 선택 화면 확인 · 실행 요청 완료(메뉴만) · 난이도와 시작을 직접 선택해 주세요.":
                        CcmMenuOcr.DifficultyText(difficulty)+(result.DifficultySelectionVerified?
                            " 실제 선택 표시 확인":" 선택 입력 모의 확인")+
                            " · 실행 요청 완료(메뉴만) · 시작/확인은 직접 선택해 주세요."):
                    "계속 버튼에 실행 요청 완료 · 임무 로딩은 게임에서 확인해 주세요.");
                AddJob(status.Text);
                // In production, reaching a menu with an unspecified
                // difficulty is an intermediate observation only.
                return !real;
            }
            catch(Exception error)
            {
                status.Text="스타2 창은 열렸지만 캠페인 자동 이동은 미완료입니다. "+error.Message;
                AddJob(status.Text);
                if(!isolated)AppDialog.Info(this,status.Text,"캠페인 화면 확인 필요");
                return false;
            }
        }
    }
}
