using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace CampaignHangar
{
    // Local, explicitly selected source + translation. This is NOT the
    // signed publisher/download path and never promotes a private patch
    // to a published release. No normalized or install ZIP is generated.
    internal static class LocalDeltaImport
    {
        static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
        const int MaxEntries=20000;
        const long MaxTotal=16L*1024*1024*1024;
        const long MaxMpq=2L*1024*1024*1024;
        sealed class Original
        {
            internal string Target,GamePath,Sha,SourceEntry,SourceName,ArchiveSha,RawName;
            internal long Bytes;
            internal bool UseSourceLeaf,Loose,Added;
            internal Edit LooseEdit;
        }
        sealed class Edit
        {
            internal string Target,Member,Before,After,Blob;
            internal long Bytes;
            internal string CopyFrom;
            internal bool CompatibilityRepair;
            internal Dictionary<string,object> Recipe;
            internal Dictionary<string,string> LiteralKeys;
            internal bool MapLinkRepair;
            internal HashSet<string> KnownMaps;
        }
        internal sealed class Plan
        {
            internal string Path,Hash,Name,Format;
            internal int OriginalCount,ChangeCount;
            internal long OriginalBytes;
            internal string[] Sources;
            internal string[] NativeSlots;
            // Parsed again from the pinned original delta during preparation.
        }
        sealed class Manifest
        {
            internal Plan Plan;
            internal List<Original> Originals=new List<Original>();
            internal List<Edit> Changes=new List<Edit>();
        }
        static void Need(bool value,string message)
        {if(!value)throw new InvalidDataException("한국어 델타: "+message);}
        static Dictionary<string,object> Obj(object value)
        {
            var result=value as Dictionary<string,object>;
            Need(result!=null,"매니페스트 객체 형식이 올바르지 않습니다.");return result;
        }
        static object Value(Dictionary<string,object> row,string key)
        {object v;return row.TryGetValue(key,out v)?v:null;}
        static string Str(Dictionary<string,object> row,string key)
        {return Value(row,key) as string;}
        static string First(Dictionary<string,object> row,params string[] keys)
        {return keys.Select(k=>Str(row,k)).FirstOrDefault(v=>!String.IsNullOrWhiteSpace(v));}
        static IEnumerable<Dictionary<string,object>> Rows(Dictionary<string,object> row,string key)
        {
            object v=Value(row,key);
            Need(v is IEnumerable && !(v is string) && !(v is IDictionary),key+" 배열이 없습니다.");
            return ((IEnumerable)v).Cast<object>().Select(Obj);
        }
        static long Num(Dictionary<string,object> row,string key)
        {
            object v=Value(row,key);
            Need(v is int || v is long || v is decimal,key+" 크기가 올바르지 않습니다.");
            long n=Convert.ToInt64(v);
            Need(Convert.ToDecimal(v)==n && n>=0,key+" 크기가 올바르지 않습니다.");
            return n;
        }
        static string Sha(string s)
        {
            Need(s!=null && Regex.IsMatch(s,@"\A[0-9a-fA-F]{64}\z"),"SHA-256 값이 없습니다.");
            return s.ToLowerInvariant();
        }
        static string Rel(string s)
        {
            Need(!String.IsNullOrWhiteSpace(s),"상대 경로가 없습니다.");
            s=s.Replace('\\','/');
            Need(!s.EndsWith("/",StringComparison.Ordinal),"파일 경로가 아닙니다.");
            return String.Join("/",StandaloneZip.Parts(s));
        }
        static string Leaf(string value)
        {return String.IsNullOrEmpty(value)?null:Path.GetFileName(value.Replace('\\','/'));}
        static bool Mpq(string name)
        {return name!=null&&(name.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase));}
        const string LooseFormat="case15-local-sc2-localized-member-plus-ui-delta-private-v1";
        // Only regular resource files inside an explicitly declared .SC2Mod
        // directory may be copied. Never install native executables/scripts,
        // or permit nested map/mod containers through the loose-file path.
        static string LooseMember(string target)
        {
            var parts=StandaloneZip.Parts(target);
            int mod=Array.FindIndex(parts,p=>p.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase));
            if(mod<0||mod==parts.Length-1||parts.Skip(mod+1).Any(Mpq))return null;
            int mods=Array.FindIndex(parts,p=>Names.Equals(p,"Mods"));
            if(mods<0||mods>=mod)return null;
            string member=String.Join("/",parts.Skip(mod+1));
            string ext=System.IO.Path.GetExtension(member);
            bool metadata=Names.Equals(member,"DocumentHeader")||Names.Equals(member,"DocumentInfo")||
                Names.Equals(member,"Changelog")||Names.Equals(member,"Triggers");
            bool resource=new[]{".txt",".xml",".dds",".tga",".png",".jpg",".sc2style",".sc2layout",
                ".sc2components",".version",".galaxy",".m3",".m3a",".ogg",".wav",".mp3"}.Contains(ext,Names);
            if(!metadata&&!resource)return null;
            return member;
        }
        static string LooseRoot(string target,string member)
        {return target.Substring(0,target.Length-member.Length-1);}
        static string ResourceSourceEntry(string target)
        {
            var parts=StandaloneZip.Parts(target);
            int start=Array.FindIndex(parts,p=>Names.Equals(p,"Maps")||Names.Equals(p,"Mods"));
            Need(start>=0&&start<parts.Length-1,"원본 맵/모드 경로 누락");
            return String.Join("/",parts.Skip(start+1));
        }
        static string NativeGamePath(string target,string format,out string slot)
        {
            slot=null;
            if(!target.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))return null;
            var parts=StandaloneZip.Parts(target);
            int maps=Array.FindIndex(parts,p=>Names.Equals(p,"Maps"));
            string[] tail=null;
            if(maps>=0&&maps+2<parts.Length&&Names.Equals(parts[maps+1],"Campaign"))
                tail=parts.Skip(maps+2).ToArray();
            // Older publisher member manifests sometimes omit Maps/Campaign
            // but keep the original stock slot folder and mission basenames.
            else if(format=="case15-publisher-localized-replacement-members-v1"&&parts.Length>=2&&
                (Names.Equals(parts[0],"void")||Names.Equals(parts[0],"voidprologue")||
                 Names.Equals(parts[0],"swarm")||Names.Equals(parts[0],"nova"))&&
                (Regex.IsMatch(parts.Last(),@"\A(?:[ptz][a-z]+\d{2}|sc2epilogue\d{2}|voidprologue\d{2})\.SC2Map\z",RegexOptions.IgnoreCase)||
                 parts.Length==3&&Names.Equals(parts[0],"swarm")&&Names.Equals(parts[1],"evolution")&&
                    Regex.IsMatch(parts[2],@"\Azevolution[a-z]+\.SC2Map\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)))
                tail=parts;
            if(tail==null||tail.Length==0)return null;
            if(tail.Length>1&&Names.Equals(tail[0],"void")&&Names.Equals(tail[1],"voidprologue"))
                tail=tail.Skip(1).ToArray();
            string first=tail[0].ToLowerInvariant();
            slot=first=="swarm"?"hots":first=="void"||first=="voidprologue"?"lotv":first=="nova"?"nco":"wol";
            return "Maps/Campaign/"+String.Join("/",tail);
        }
        static bool LocalMember(string member)
        {
            return Names.Equals(member,"DocumentHeader")||Names.Equals(member,"ComponentList.SC2Components")||
                Regex.IsMatch(member,@"\AkoKR\.SC2Data/LocalizedData/[^/]+\.txt\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)||
                FontMember(member)||LayoutMember(member);
        }
        static bool FontMember(string member)
        {return Names.Equals(member,"Base.SC2Data/UI/FontStyles.SC2Style");}
        static bool LayoutMember(string member)
        {return Regex.IsMatch(member,@"\ABase\.SC2Data/UI/Layout/[^/]+\.SC2Layout\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);}
        static XmlElement SafeXml(byte[] bytes)
        {
            Need(bytes!=null&&bytes.Length<=4*1024*1024,"UI XML 크기 한도");
            var doc=new XmlDocument{XmlResolver=null};
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=4*1024*1024,IgnoreWhitespace=true,IgnoreComments=true};
            using(var stream=new MemoryStream(bytes,false))
            using(var reader=XmlReader.Create(stream,settings))doc.Load(reader);
            Need(doc.DocumentElement!=null,"UI XML 루트 누락");return doc.DocumentElement;
        }
        static bool SafeFont(string value)
        {
            return value==null||Regex.IsMatch(value,@"\A#?Font(?:Standard|Header|Text|Chat)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)||
                Names.Equals(value.Replace('\\','/'),"UI/Fonts/bl.ttf");
        }
        static void CompareUi(XmlElement before,XmlElement after,bool font,int depth=0)
        {
            Need(depth<128,"UI XML 중첩 한도 초과");
            Need(before.Name==after.Name&&before.NamespaceURI==after.NamespaceURI,"UI 요소 구조 변경: "+after.Name);
            var attributes=before.Attributes.Cast<XmlAttribute>().Select(a=>a.Name)
                .Concat(after.Attributes.Cast<XmlAttribute>().Select(a=>a.Name)).Distinct(StringComparer.Ordinal);
            foreach(string key in attributes)
            {
                string old=before.HasAttribute(key)?before.GetAttribute(key):null;
                string next=after.HasAttribute(key)?after.GetAttribute(key):null;
                if(old==next)continue;
                if(font&&after.Name=="Style"&&key=="font")
                {
                    Need(SafeFont(next)&&(next!=null||after.HasAttribute("template")),"허용되지 않은 폰트 변경: "+next);
                    continue;
                }
                if(!font&&after.Name=="Text"&&key=="val"&&old!=null&&next!=null)
                {
                    // Keep references and embedded control markup unchanged.
                    Need(next.Length<=32768&&!Regex.IsMatch(old,@"^\s*[@#$]")&&
                        !Regex.IsMatch(next,@"^\s*[@#$]")&&
                        Regex.Matches(old,@"<[^>]*>").Cast<System.Text.RegularExpressions.Match>().Select(x=>x.Value)
                            .SequenceEqual(Regex.Matches(next,@"<[^>]*>").Cast<System.Text.RegularExpressions.Match>().Select(x=>x.Value)),
                        "UI 텍스트 참조 또는 제어 마크업 변경");
                    continue;
                }
                throw new InvalidDataException("한국어 델타: UI 구조/동작 속성 변경은 지원하지 않습니다: "+after.Name+"/"+key);
            }
            var oldNodes=before.ChildNodes.Cast<XmlNode>().ToArray();var newNodes=after.ChildNodes.Cast<XmlNode>().ToArray();
            Need(oldNodes.Length==newNodes.Length,"UI 자식 요소 수 변경");
            for(int i=0;i<oldNodes.Length;i++)
            {
                Need(oldNodes[i].NodeType==newNodes[i].NodeType,"UI 노드 형식 변경");
                if(oldNodes[i] is XmlElement)CompareUi((XmlElement)oldNodes[i],(XmlElement)newNodes[i],font,depth+1);
                else Need(oldNodes[i].OuterXml==newNodes[i].OuterXml,"UI 비표시 노드 변경");
            }
        }
        static void VerifyUiEdit(string member,byte[] before,byte[] after)
        {
            if(!FontMember(member)&&!LayoutMember(member))return;
            Need(before!=null,"기존 UI 파일 없이 새 UI 구조를 추가하지 않습니다.");
            bool font=FontMember(member);var old=SafeXml(before);var next=SafeXml(after);
            Need(old.Name==(font?"StyleFile":"Desc")&&next.Name==old.Name,"UI XML 루트 형식 불일치");
            CompareUi(old,next,font);
        }
        // Limited engine compatibility aliases, not a general XML or
        // gameplay-data replacement permission. Reconstruct the entire
        // expected byte sequence from the authenticated original.
        static bool CompatibilityMember(string member)
        {
            return Names.Equals(member,"Objects")||Names.Equals(member,"Preload.xml")||
                Names.Equals(member,"Base.SC2Data/GameData/ModelData.xml");
        }
        static void VerifyCompatibilityRepair(string member,byte[] before,byte[] after)
        {
            Need(before!=null&&before.Length<=4*1024*1024&&after!=null&&after.Length<=4*1024*1024,
                "호환성 수정 원본 또는 크기 오류");
            string oldToken,newToken;
            if(Names.Equals(member,"Objects"))
            {oldToken="unitType=\"FactoryNuclearReactor\"";newToken="unitType=\"FactoryReactor\"";}
            else if(Names.Equals(member,"Preload.xml"))
            {oldToken="<Unit id=\"FactoryNuclearReactor\"/>";newToken="<Unit id=\"FactoryReactor\"/>";}
            else if(Names.Equals(member,"Base.SC2Data/GameData/ModelData.xml"))
            {oldToken=@"Assets\Portraits\Terran\VikingAssaultPortrait\VikingAssaultPortrait.m3";newToken=@"Assets\Portraits\Terran\VikingPortrait\VikingPortrait.m3";}
            else throw new InvalidDataException("지원하지 않는 엔진 호환성 항목");
            var utf8=new UTF8Encoding(false,true);
            string old= utf8.GetString(before);
            Need(old.Contains(oldToken),"기존 엔진 호환성 토큰 누락");
            string expected=old.Replace(oldToken,newToken);
            Need(utf8.GetBytes(expected).SequenceEqual(after),"허용된 엔진 호환성 별칭 외 데이터 변경");
            // Also require that the result remains well-formed, without
            // DTD/external entity resolution.
            SafeXml(before);SafeXml(after);
        }
        const string ExactRecipeFormat="CASE15_SC2_SOURCE_FREE_LOCALIZATION_EXACT_ES_PLAYER_INDEX_DELTA_v3";
        static bool LiteralKey(string key)
        {return key!=null&&Regex.IsMatch(key,@"\AUI/[A-Za-z0-9_-]+/[A-Za-z0-9_-]+/LayoutLiteral/[0-9a-f]{16}\z",RegexOptions.CultureInvariant);}
        static IEnumerable<Dictionary<string,object>> LiteralInstructions(Dictionary<string,object> row)
        {
            string op=Str(row,"operation");
            return op=="replace_exact_text_attributes"?Rows(row,"instructions"):
                Rows(row,"legacy_instructions").Concat(Rows(row,"scoped_instructions"));
        }
        static Dictionary<string,string> DeclaredLiteralKeys(IEnumerable<Dictionary<string,object>> rows)
        {
            var keys=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var row in rows.Where(r=>Str(r,"operation")=="replace_exact_text_attributes"||
                Str(r,"operation")=="replace_exact_scoped_text_attributes"))
            foreach(var i in LiteralInstructions(row))
            {
                string key=Str(i,"new_key"),source=Str(i,"source");
                Need(LiteralKey(key)&&!String.IsNullOrEmpty(source)&&source.Length<=4096&&
                    source.IndexOfAny(new[]{'\r','\n','<','>','"','&','\0'})<0&&
                    !Regex.IsMatch(source,@"^\s*[@#$]"),"UI 표시 키 선언 오류");
                string old;
                Need(!keys.TryGetValue(key,out old)||old==source,"UI 표시 키 중복 충돌");
                keys[key]=source;
            }
            return keys;
        }
        static byte[] ExactLayoutRecipe(byte[] before,Dictionary<string,object> recipe)
        {
            var utf8=new UTF8Encoding(false,true);
            var root=SafeXml(before);Need(root.Name=="Desc","UI 레이아웃 루트 오류");
            string source=utf8.GetString(before);
            var nodes=root.SelectNodes(".//Text").Cast<XmlElement>().ToArray();
            var lineOffsets=new List<int>{0};
            for(int i=0;i<source.Length;i++)
                if(source[i]=='\n'||source[i]=='\r'&&(i+1==source.Length||source[i+1]!='\n'))lineOffsets.Add(i+1);
            var positions=new List<int>();
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024};
            // Strip a BOM only from the reader; preserve its position in
            // the actual byte-for-byte text that is reconstructed.
            int bom=source.StartsWith("\uFEFF",StringComparison.Ordinal)?1:0;
            using(var reader=XmlReader.Create(new StringReader(source.Substring(bom)),settings))
                while(reader.Read())
                    if(reader.NodeType==XmlNodeType.Element&&reader.Name=="Text")
                    {
                        var pos=(IXmlLineInfo)reader;
                        int line=pos.LineNumber-1;
                        Need(line>=0&&line<lineOffsets.Count,"UI 위치 확인 실패");
                        positions.Add(lineOffsets[line]+pos.LinePosition-1+(line==0?bom:0));
                    }
            Need(positions.Count==nodes.Length,"UI 표시 요소 개수 불일치");
            var edits=new Dictionary<int,KeyValuePair<string,string>>();
            foreach(var instruction in LiteralInstructions(recipe))
            {
                string old=Str(instruction,"source"),key=Str(instruction,"new_key");
                Need(LiteralKey(key)&&!String.IsNullOrEmpty(old)&&old.Length<=4096&&
                    old.IndexOfAny(new[]{'\r','\n','<','>','"','&','\0'})<0&&!Regex.IsMatch(old,@"^\s*[@#$]"),"UI 표시 키 오류");
                string[] chain=null;
                if(instruction.ContainsKey("frame_chain"))
                {
                    var raw=Value(instruction,"frame_chain") as IEnumerable;
                    Need(raw!=null&&!(raw is string),"UI 프레임 범위 오류");
                    chain=raw.Cast<object>().Select(x=>x as string).ToArray();
                    Need(chain.Length>0&&chain.Length<=128&&chain.All(x=>!String.IsNullOrEmpty(x)),"UI 프레임 범위 오류");
                }
                int count=0;
                for(int i=0;i<nodes.Length;i++)
                {
                    if(nodes[i].GetAttribute("val")!=old)continue;
                    if(chain!=null)
                    {
                        var actual=new List<string>();
                        for(XmlNode n=nodes[i].ParentNode;n!=null;n=n.ParentNode)
                            if(n is XmlElement&&n.Name=="Frame")actual.Add(((XmlElement)n).GetAttribute("name"));
                        if(!actual.Take(chain.Length).SequenceEqual(chain))continue;
                    }
                    string oldTag="<Text val=\""+old+"\"/>",newTag="<Text val=\"@"+key+"\"/>";
                    int at=positions[i];
                    if(at>0&&source[at-1]=='<')at--;
                    Need(at>=0&&at+oldTag.Length<=source.Length&&String.CompareOrdinal(source,at,oldTag,0,oldTag.Length)==0,
                        "정확한 표시 문구 태그와 원본 위치 불일치");
                    Need(!edits.ContainsKey(at),"중복 UI 표시 문구 지시");
                    edits.Add(at,new KeyValuePair<string,string>(oldTag,newTag));count++;
                }
                long expected=chain!=null?1:Num(instruction,"occurrences");
                Need(expected>0&&count==expected,"UI 표시 문구 발생 수 또는 프레임 범위 불일치");
            }
            Need(edits.Count>0,"UI 표시 키 수정 누락");
            var result=new StringBuilder(source);
            foreach(var change in edits.OrderByDescending(x=>x.Key))
                result.Remove(change.Key,change.Value.Key.Length).Insert(change.Key,change.Value.Value);
            byte[] bytes=utf8.GetBytes(result.ToString());SafeXml(bytes);return bytes;
        }
        static byte[] ExactAppendRecipe(byte[] before,byte[] suffix,Dictionary<string,string> keys)
        {
            Need(before!=null&&suffix!=null&&suffix.Length<=1024*1024&&keys!=null&&keys.Count>0,"문자열 추가 계약 오류");
            var utf8=new UTF8Encoding(false,true);
            string old=utf8.GetString(before),addition=utf8.GetString(suffix);
            Need(old.Length==0||old.EndsWith("\n",StringComparison.Ordinal)||addition.StartsWith("\r\n",StringComparison.Ordinal)||
                addition.StartsWith("\n",StringComparison.Ordinal),"기존 문자열 행과 추가 행이 연결됩니다.");
            var oldKeys=new HashSet<string>(old.TrimStart('\uFEFF').Split('\n').Where(x=>x.Contains("=")).Select(x=>x.Substring(0,x.IndexOf('='))),StringComparer.Ordinal);
            var added=new HashSet<string>(StringComparer.Ordinal);
            foreach(string raw in addition.Split('\n'))
            {
                string line=raw.TrimEnd('\r');if(line.Length==0)continue;
                int equals=line.IndexOf('=');Need(equals>0,"잘못된 추가 문자열 행");
                string key=line.Substring(0,equals),value=line.Substring(equals+1),expected;
                Need(LiteralKey(key)&&keys.TryGetValue(key,out expected)&&expected==value&&
                    !oldKeys.Contains(key)&&added.Add(key),"기존 문자열 덮어쓰기 또는 검증되지 않은 표시 키 추가");
            }
            Need(added.SetEquals(keys.Keys),"UI 표시 키 추가 목록 불일치");
            Need(before.LongLength+suffix.LongLength<=AuthorSourcePatch.MaximumPatchMemberBytes,"문자열 크기 초과");
            var result=new byte[before.Length+suffix.Length];
            Buffer.BlockCopy(before,0,result,0,before.Length);Buffer.BlockCopy(suffix,0,result,before.Length,suffix.Length);return result;
        }
        static byte[] ExactPlayerNameRecipe(byte[] before,Dictionary<string,object> recipe)
        {
            var utf8=new UTF8Encoding(false,true);string text=utf8.GetString(before);
            string old=Str(recipe,"old_line"),next=Str(recipe,"new_line");
            var a=Regex.Match(old??"",@"\AMapInfo/Player(0[0-9]|1[0-5])/Name=([^\r\n]+)\z");
            var b=Regex.Match(next??"",@"\AMapInfo/Player(0[0-9]|1[0-5])/Name=([^\r\n]+)\z");
            Need(a.Success&&b.Success&&a.Groups[1].Value!=b.Groups[1].Value&&a.Groups[2].Value==b.Groups[2].Value,
                "플레이어 표시 이름 인덱스 계약 오류");
            var pattern=new Regex(@"(?m)^"+Regex.Escape(old)+@"(?=\r?$)");
            Need(pattern.Matches(text).Count==1&&!Regex.IsMatch(text,@"(?m)^MapInfo/Player"+b.Groups[1].Value+"/Name="),
                "플레이어 표시 이름 원본 누락 또는 중복");
            return utf8.GetBytes(pattern.Replace(text,match=>next,1));
        }
        // Only repair an unresolved next-map destination to another map
        // physically present in the same authenticated package. Require
        // both the generated Galaxy and matching trigger source to agree.
        static string NextMapPath(string path)
        {
            Need(path!=null&&!path.Contains("\\")&&!path.Contains("&"),"지원하지 않는 다음 맵 경로");
            string relative=Rel(path);
            if(!relative.StartsWith("Maps/",StringComparison.OrdinalIgnoreCase))relative="Maps/"+relative;
            if(!relative.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))relative+=".SC2Map";
            return relative;
        }
        static Dictionary<string,KeyValuePair<string,int>> VerifyNextMapScript(byte[] before,byte[] after,HashSet<string> knownMaps)
        {
            Need(before!=null&&after!=null&&before.Length<=4*1024*1024&&after.Length<=4*1024*1024&&knownMaps!=null,
                "다음 맵 스크립트 계약 오류");
            var utf8=new UTF8Encoding(false,true);
            string old=utf8.GetString(before),next=utf8.GetString(after);
            var pattern=new Regex(@"(?m)^[ \t]*GameSetNextMap\(""(?<map>[^""\\\r\n]+)""\);[ \t]*(?=\r?$)",RegexOptions.CultureInvariant);
            var a=pattern.Matches(old).Cast<System.Text.RegularExpressions.Match>().ToArray();
            var b=pattern.Matches(next).Cast<System.Text.RegularExpressions.Match>().ToArray();
            Need(a.Length==b.Length&&a.Length>0,"다음 맵 호출 구조 변경");
            var mapping=new Dictionary<string,KeyValuePair<string,int>>(StringComparer.Ordinal);
            var result=new StringBuilder(old);
            for(int i=a.Length-1;i>=0;i--)
            {
                var from=a[i].Groups["map"];var to=b[i].Groups["map"];
                if(from.Value==to.Value)continue;
                Need(!knownMaps.Contains(NextMapPath(from.Value))&&knownMaps.Contains(NextMapPath(to.Value)),
                    "기존 유효 맵 변경 또는 패키지 밖 다음 맵");
                KeyValuePair<string,int> prior;
                mapping.TryGetValue(from.Value,out prior);
                Need(prior.Value==0||prior.Key==to.Value,"동일 다음 맵의 여러 목적지");
                mapping[from.Value]=new KeyValuePair<string,int>(to.Value,prior.Value+1);
                result.Remove(from.Index,from.Length).Insert(from.Index,to.Value);
            }
            Need(mapping.Count>0&&result.ToString()==next,"다음 맵 주소 외 Galaxy 코드 변경");
            return mapping;
        }
        static void VerifyNextMapTriggers(byte[] before,byte[] after,Dictionary<string,KeyValuePair<string,int>> mapping)
        {
            Need(before!=null&&after!=null&&before.Length<=4*1024*1024&&after.Length<=4*1024*1024&&mapping.Count>0,
                "다음 맵 트리거 계약 오류");
            SafeXml(before);SafeXml(after);
            var utf8=new UTF8Encoding(false,true);
            string old=utf8.GetString(before),next=utf8.GetString(after);
            var pattern=new Regex(@"(?m)^[ \t]*<ParameterDef Type=""ParamDef"" Library=""Ntve"" Id=""00000637""/>\r?\n[ \t]*<Value>(?<map>[^<\r\n]+)</Value>\r?\n[ \t]*<ValueType Type=""string""/>[ \t]*(?=\r?$)",RegexOptions.CultureInvariant);
            var counts=new Dictionary<string,int>(StringComparer.Ordinal);
            var result=new StringBuilder(old);
            foreach(var match in pattern.Matches(old).Cast<System.Text.RegularExpressions.Match>().Reverse())
            {
                var group=match.Groups["map"];KeyValuePair<string,int> replacement;
                if(!mapping.TryGetValue(group.Value,out replacement))continue;
                int count;counts.TryGetValue(group.Value,out count);counts[group.Value]=count+1;
                result.Remove(group.Index,group.Length).Insert(group.Index,replacement.Key);
            }
            Need(mapping.All(x=>counts.ContainsKey(x.Key)&&counts[x.Key]==x.Value.Value)&&result.ToString()==next,
                "다음 맵 주소 외 트리거 변경 또는 Galaxy/트리거 불일치");
        }
        static string Hash(Stream stream,long size,CancellationToken cancel)
        {
            using(var sha=SHA256.Create())
            {
                var buffer=new byte[1024*1024];long n=0;int k;
                while((k=stream.Read(buffer,0,buffer.Length))>0)
                {
                    cancel.ThrowIfCancellationRequested();Need(k<=size-n,"원본 크기 초과");
                    sha.TransformBlock(buffer,0,k,buffer,0);n+=k;
                }
                Need(n==size,"원본 크기 불일치");sha.TransformFinalBlock(new byte[0],0,0);
                return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        static string HashBytes(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static byte[] Bounded(ZipArchiveEntry e,long cap)
        {
            Need(e!=null && e.Length>=0 && e.Length<=cap && e.Length<=Int32.MaxValue,"ZIP 항목 누락 또는 크기 초과");
            var bytes=new byte[(int)e.Length];int n=0,k;
            using(var input=e.Open())
            {
                while(n<bytes.Length&&(k=input.Read(bytes,n,bytes.Length-n))>0)n+=k;
                Need(n==bytes.Length&&input.ReadByte()==-1,"ZIP 항목 길이 불일치");
            }
            return bytes;
        }
        static bool IsLink(ZipArchiveEntry e){return ((e.ExternalAttributes>>16)&0xf000)==0xa000;}
        static bool IsDirectory(ZipArchiveEntry e){return e.FullName.EndsWith("/")||e.FullName.EndsWith("\\");}
        static bool Known(string format)
        {
            return format=="case15-local-sc2-localized-member-delta-draft-v1"||
                format=="case15-local-sc2-localized-member-delta-draft-v2"||
                format=="case15-sc2-korean-localization-member-delta-v1"||
                format=="case15-sc2-localization-members-v1"||
                format=="case15-publisher-localized-replacement-members-v1"||
                format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBERS_ONLY_v1"||
                format=="PRIVATE_SOURCE_FREE_MPQ_DELTA_v1"||
                format=="PRIVATE_ORIGINAL_FREE_MPQ_KOREAN_LOCALE_MEMBER_DELTA_v1"||
                format=="PRIVATE_ORIGINAL_FREE_LOCALIZATION_MPQ_MEMBERS_v1"||
                format=="PRIVATE_ORIGINAL_FREE_MPQ_PATCH_v1"||
                format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBER_DELTA_v1"||
                format=="case15-private-two-individual-originals-member-delta-v1"||
                format=="case15-private-source-only-audio-alias-copy-recipe-v1"||
                format=="case15-single-map-legacy-v1"||
                format=="case15-multi-map-legacy-v1"||
                format=="case33-archive-member-localization-v1"||format==ExactRecipeFormat||format==LooseFormat;
        }
        static Dictionary<string,object> LegacyOriginal(string target,string sha,object bytes,string source,string entry,string archiveSha)
        {
            return new Dictionary<string,object>{{"target_path",target},{"original_sha256",sha},{"bytes",bytes},
                {"source_zip",source},{"source_zip_entry",entry},{"source_zip_sha256",archiveSha}};
        }
        static Dictionary<string,object> LegacyEdit(string target,Dictionary<string,object> e,string before,string after,string bytes,
            string payload="payload",string member="member")
        {
            Need(e.ContainsKey(before),"변경 전 SHA-256 계약 누락");
            return new Dictionary<string,object>{{"target_path",target},{"member",Str(e,member)},
                {"before_sha256",Value(e,before)},{"after_sha256",Str(e,after)},{"blob",Str(e,payload)},{"bytes",bytes==null?-1:Value(e,bytes)}};
        }
        static bool LegacyUnknownSize(string format)
        {
            return format=="case15-publisher-localized-replacement-members-v1"||
                format=="PRIVATE_SOURCE_FREE_MPQ_DELTA_v1"||format=="PRIVATE_ORIGINAL_FREE_MPQ_PATCH_v1"||
                format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBER_DELTA_v1"||
                format=="case15-single-map-legacy-v1"||format=="case15-multi-map-legacy-v1"||
                format=="case33-archive-member-localization-v1"||format==ExactRecipeFormat;
        }
        static bool AudioAlias(string target,string source)
        {
            const string tail=@"\.SC2Data/LocalizedData/Sound/(.+\.(?:mp3|wav|ogg))\z";
            var from=Regex.Match(source,@"\A(?:enUS|enGB)"+tail,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            var to=Regex.Match(target,@"\AkoKR"+tail,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            return from.Success&&to.Success&&Names.Equals(from.Groups[1].Value,to.Groups[1].Value);
        }
        // Decode existing schemas into the common in-memory manifest model.
        // No ZIP is rewritten, created, or converted.
        static void ReadLegacyShape(Dictionary<string,object> m,ref string format)
        {
            if(format==ExactRecipeFormat)
            {
                string archive=Str(m,"original_archive"),sha=Sha(Str(m,"original_archive_sha256"));
                var originals=Obj(Value(m,"original_files"));
                m["original_files"]=originals.Select(o=>LegacyOriginal(o.Key,o.Value as string,-1,archive,o.Key,sha)).ToArray();
                m["changes"]=Rows(m,"changes").Select(row=>{
                    string op=Str(row,"operation");
                    Need(op=="replace_member"||op=="append_bytes"||op=="replace_exact_text_attributes"||
                        op=="replace_exact_scoped_text_attributes"||op=="replace_exact_es_player_index","지원하지 않는 표시 문자열 작업: "+op);
                    var normalized=new Dictionary<string,object>{{"target_path",Str(row,"target_file")},{"member",Str(row,"member")},
                        {"before_sha256",Value(row,"source_sha256")},{"after_sha256",Str(row,"stage_sha256")},
                        {"blob",Str(row,"payload")},{"bytes",Value(row,"payload_bytes")??0}};
                    Need(row.ContainsKey("source_sha256"),"변경 전 SHA-256 누락");
                    if(op=="replace_member")
                        Need(Sha(Str(row,"payload_sha256"))==Sha(Str(row,"stage_sha256")),"전체 표시 멤버 SHA-256 불일치");
                    else normalized["recipe"]=row;
                    return normalized;
                }).ToArray();
            }
            else if(format==null&&m.ContainsKey("publisher_zip_sha256")&&m.ContainsKey("containers")&&m.ContainsKey("localized_replacement_members"))
            {
                format="case15-publisher-localized-replacement-members-v1";
                string archiveSha=Sha(Str(m,"publisher_zip_sha256"));
                m["original_files"]=Rows(m,"containers").Select(o=>new Dictionary<string,object>{
                    {"target_path",Str(o,"path")},{"original_sha256",Str(o,"original_sha256")},
                    {"source_zip_entry",Str(o,"path")},{"source_zip_sha256",archiveSha},{"bytes",-1}}).ToArray();
                m["changes"]=Rows(m,"localized_replacement_members").Select(e=>
                    LegacyEdit(Str(e,"container"),e,"original_member_sha256","new_member_sha256","size")).ToArray();
            }
            else if(format==null&&m.ContainsKey("publisher_original_zip_sha256")&&m.ContainsKey("source_containers")&&m.ContainsKey("localized_MPQ_members"))
            {
                format="case15-publisher-localized-replacement-members-v1";
                string archiveSha=Sha(Str(m,"publisher_original_zip_sha256"));
                m["original_files"]=Rows(m,"source_containers").Select(o=>
                    LegacyOriginal(Str(o,"path"),Str(o,"original_sha256"),-1,null,Str(o,"path"),archiveSha)).ToArray();
                m["changes"]=Rows(m,"localized_MPQ_members").Select(e=>
                    LegacyEdit(Str(e,"container"),e,"original_member_sha256","new_member_sha256","size")).ToArray();
            }
            else if(format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBER_DELTA_v1")
            {
                m["original_files"]=Rows(m,"sources").Select(o=>{
                    string target=Str(o,"container");
                    var result=LegacyOriginal(target,Str(o,"source_sha256"),-1,null,null,null);
                    result["original_source_file"]=Str(o,"source");return result;
                }).ToArray();
                m["changes"]=Rows(m,"changes").Select(e=>
                    LegacyEdit(Str(e,"container"),e,"source_sha256","stage_sha256",null)).ToArray();
            }
            else if(format==null&&m.ContainsKey("archives")&&m.ContainsKey("status"))
            {
                var archives=Rows(m,"archives").ToArray();
                if(archives.Length>0&&archives.All(a=>a.ContainsKey("source_sha256")&&a.ContainsKey("path")&&a.ContainsKey("changes")&&a.ContainsKey("removed")))
                {
                    format="case33-archive-member-localization-v1";
                    Need(archives.All(a=>!((IEnumerable)Value(a,"removed")).Cast<object>().Any()),"원본 MPQ 멤버 삭제는 지원하지 않습니다.");
                    m["original_files"]=archives.Select(o=>{
                        var result=LegacyOriginal(Str(o,"path"),Str(o,"source_sha256"),-1,Str(o,"source_archive"),
                            First(o,"source_archive_member","original_zip_member"),Str(o,"source_archive_sha256"));
                        result["original_source_file"]=Str(o,"source");return result;
                    }).ToArray();
                    m["changes"]=archives.SelectMany(a=>Rows(a,"changes").Select(e=>
                        LegacyEdit(Str(a,"path"),e,"original_sha256","translated_sha256",null))).ToArray();
                }
            }
            else if(format==null&&(m.ContainsKey("exact_creator_source_sha256")&&m.ContainsKey("locale_only_MPQ_members")||
                m.ContainsKey("official_creator_source_sha256")&&m.ContainsKey("localized_MPQ_members")||
                m.ContainsKey("creator_original_sha256")&&m.ContainsKey("changed_MPQ_members")))
            {
                format="case15-multi-map-legacy-v1";
                bool first=m.ContainsKey("exact_creator_source_sha256"),second=m.ContainsKey("official_creator_source_sha256");
                var originals=Obj(Value(m,first?"exact_creator_source_sha256":second?"official_creator_source_sha256":"creator_original_sha256"));
                m["original_files"]=originals.Select(o=>LegacyOriginal(o.Key,o.Value as string,-1,null,null,null)).ToArray();
                m["changes"]=Rows(m,first?"locale_only_MPQ_members":second?"localized_MPQ_members":"changed_MPQ_members").Select(e=>
                    LegacyEdit(Str(e,first||second?"map":"map_name"),e,first?"creator_member_sha256":second?"original_sha256":"original_member_sha256",
                        first?"localized_member_sha256":second?"new_sha256":"replacement_sha256",first?"size":"length","payload_file",first||second?"member":"internal_member")).ToArray();
            }
            else if(format==null)
            {
                // Some publisher receipts pin only a single map's digest.
                // The user's matching source supplies its actual filename.
                string original=null,changes=null,before=null,after=null,size=null,payload="payload";
                if(m.ContainsKey("original_source_SHA256")&&m.ContainsKey("changed_localized_MPQ_members"))
                {original="original_source_SHA256";changes="changed_localized_MPQ_members";before="source_SHA256";after="target_SHA256";size="size";}
                else if(m.ContainsKey("creator_original_map_SHA256")&&m.ContainsKey("localization_only_members"))
                {original="creator_original_map_SHA256";changes="localization_only_members";before="source_sha256";after="replacement_sha256";size="size";payload="payload_file";}
                else if(m.ContainsKey("author_original_SC2Map_sha256")&&m.ContainsKey("localized_MPQ_members"))
                {original="author_original_SC2Map_sha256";changes="localized_MPQ_members";before="original_member_sha256";after="new_member_sha256";size="size";payload="payload_file";}
                else if(m.ContainsKey("official_source_sha256")&&m.ContainsKey("changed_localization_members"))
                {original="official_source_sha256";changes="changed_localization_members";before="source_member_SHA256";after="korean_member_SHA256";size="size";}
                else if(m.ContainsKey("creator_source_SHA256")&&m.ContainsKey("members"))
                {original="creator_source_SHA256";changes="members";before="before_sha256";after="after_sha256";}
                else if(m.ContainsKey("original_source_sha256")&&m.ContainsKey("localization_only_members"))
                {original="original_source_sha256";changes="localization_only_members";before="original_sha256";after="localized_sha256";payload="payload_file";}
                else if(m.ContainsKey("original_map_sha256")&&m.ContainsKey("localized_mpq_members")&&m.ContainsKey("official_original_zip_sha256"))
                {original="original_map_sha256";changes="localized_mpq_members";before="original_member_sha256";after="new_member_sha256";}
                if(original!=null)
                {
                    format="case15-single-map-legacy-v1";
                    const string target="source-map.SC2Map";
                    m["original_files"]=new[]{LegacyOriginal(target,Sha(Str(m,original)),-1,null,null,Str(m,"official_original_zip_sha256"))};
                    m["changes"]=Rows(m,changes).Select(e=>LegacyEdit(target,e,before,after,size,payload)).ToArray();
                }
            }
            else if(format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBERS_ONLY_v1"&&m.ContainsKey("original_files"))
            {
                string archiveSha=Sha(Str(m,"creator_original_zip_sha256"));
                var original=Obj(Value(m,"original_files"));
                var changes=Rows(m,"changes").ToArray();
                // The full pinned creator ZIP authenticates optional documents,
                // but only actual map/mod resources may be installed.
                Need(changes.All(e=>original.ContainsKey(Str(e,"target_file")??"")&&Mpq(Str(e,"target_file"))),"원본 목록에 없는 변경");
                m["original_files"]=original.Where(o=>Mpq(o.Key)).Select(o=>{
                    var row=Obj(o.Value);
                    return new Dictionary<string,object>{{"target_path",o.Key},{"original_sha256",Str(row,"source_sha256")},
                        {"source_zip_entry",Str(row,"creator_member")},{"source_zip_sha256",archiveSha},
                        {"source_zip",Str(m,"creator_original_zip")},{"bytes",Value(row,"creator_entry_bytes")}};
                }).ToArray();
                m["changes"]=changes.Select(e=>LegacyEdit(Str(e,"target_file"),e,"source_sha256","stage_sha256","bytes")).ToArray();
            }
            else if(format=="SC2_ORIGINAL_FREE_LOCALIZATION_MEMBERS_ONLY_v1"&&m.ContainsKey("official_originals"))
            {
                var archiveHashes=Obj(Value(m,"original_archives"));
                var originals=Obj(Value(m,"official_originals"));
                var targets=new Dictionary<string,string>(Names);
                m["original_files"]=originals.Select(o=>{
                    var row=Obj(o.Value);string target=Str(row,"target_path");
                    targets.Add(o.Key,target);string source=Str(row,"source_zip");
                    return LegacyOriginal(target,Str(row,"sha256"),Value(row,"bytes"),source,
                        Str(row,"source_zip_entry"),Sha(Str(archiveHashes,source)));
                }).ToArray();
                m["changes"]=Rows(m,"changes").Select(e=>
                    LegacyEdit(targets[Str(e,"target_file")],e,"source_sha256","stage_sha256","bytes")).ToArray();
            }
            else if(format=="PRIVATE_SOURCE_FREE_MPQ_DELTA_v1")
            {
                string target=Rel(Leaf(Str(m,"original_creator_named_SC2Map")));
                m["original_files"]=new[]{LegacyOriginal(target,Str(m,"source_SHA256"),-1,null,null,null)};
                m["changes"]=Rows(m,"changed_mpq_members").Select(e=>
                    LegacyEdit(target,e,"source_member_sha256","localized_member_sha256","size")).ToArray();
            }
            else if(format=="PRIVATE_ORIGINAL_FREE_MPQ_KOREAN_LOCALE_MEMBER_DELTA_v1"||
                format=="PRIVATE_ORIGINAL_FREE_LOCALIZATION_MPQ_MEMBERS_v1")
            {
                bool first=format=="PRIVATE_ORIGINAL_FREE_MPQ_KOREAN_LOCALE_MEMBER_DELTA_v1";
                string archiveSha=Sha(Str(m,first?"publisher_2017_Russian_ZIP_SHA256":"source_2025_Exxxis_creator_zip_SHA256"));
                var originals=Obj(Value(m,first?"publisher_13_SC2Map_sha256":"creator_original_eight_map_sha256"));
                m["original_files"]=originals.Select(o=>{
                    var row=Obj(o.Value);
                    return LegacyOriginal(o.Key,Str(row,"source_sha256"),Value(row,first?"file_size":"file_bytes"),null,o.Key,archiveSha);
                }).ToArray();
                m["changes"]=Rows(m,first?"modified_localization_MPQ_members":"changed_localization_MPQ_members").Select(e=>
                    LegacyEdit(Str(e,"container"),e,first?"source_member_SHA256":"source_member_sha256",
                        first?"localized_member_SHA256":"localized_member_sha256",first?"member_bytes":"localized_member_size")).ToArray();
            }
            else if(format=="PRIVATE_ORIGINAL_FREE_MPQ_PATCH_v1")
            {
                var list=new List<Dictionary<string,object>>();
                foreach(var archive in Obj(Value(m,"original_archives")))
                {
                    var row=Obj(archive.Value);string archiveSha=Sha(Str(row,"sha256"));
                    foreach(var entry in Obj(Value(row,"entries")).Where(e=>Mpq(e.Key)))
                    {
                        var file=Obj(entry.Value);
                        list.Add(LegacyOriginal(entry.Key,Str(file,"sha256"),Value(file,"bytes"),archive.Key,entry.Key,archiveSha));
                    }
                }
                m["original_files"]=list.ToArray();
                m["changes"]=Rows(m,"changes").Select(e=>LegacyEdit(Str(e,"file"),e,"original_sha256","korean_sha256",null)).ToArray();
            }
        }
        static Manifest Read(ZipArchive zip,string path,string hash)
        {
            var manifests=zip.Entries.Where(e=>Names.Equals(e.FullName,"manifest.json")).ToArray();
            if(manifests.Length==0)return null;
            Need(manifests.Length==1&&!IsLink(manifests[0]),"매니페스트 중복 또는 링크");
            var manifestBytes=Bounded(manifests[0],8*1024*1024);
            var serializer=new JavaScriptSerializer{MaxJsonLength=8*1024*1024,RecursionLimit=64};
            var m=serializer.DeserializeObject(new UTF8Encoding(false,true).GetString(manifestBytes).TrimStart('\uFEFF')) as Dictionary<string,object>;
            if(m==null)return null;
            string format=First(m,"format","schema","type");
            ReadLegacyShape(m,ref format);
            if(!Known(format))
            {
                if((format!=null&&Regex.IsMatch(format,"delta|member.?patch",RegexOptions.IgnoreCase))||
                    (m.ContainsKey("original_files")&&m.ContainsKey("changes")))
                    throw new InvalidDataException("이 한국어 델타 형식은 아직 지원하지 않습니다: "+(format??"형식 미지정")+
                        "\n원본 ZIP을 변경하지 않았습니다.");
                return null;
            }
            Need(zip.Entries.Count<=MaxEntries,"ZIP 항목 수 한도 초과");
            var entries=new Dictionary<string,ZipArchiveEntry>(Names);
            foreach(var e in zip.Entries)
            {
                Need(!IsLink(e),"ZIP 심볼릭 링크는 지원하지 않습니다.");
                if(IsDirectory(e)){StandaloneZip.Parts(e.FullName);continue;}
                entries.Add(Rel(e.FullName),e);
            }
            var result=new Manifest();
            string folder=Path.GetFileNameWithoutExtension(path);
            StandaloneZip.Parts(folder+"/Launcher.SC2Map");
            string name=First(m,"campaign","slug");
            result.Plan=new Plan{Path=path,Hash=hash,Format=format,Name=String.IsNullOrWhiteSpace(name)?folder:name};
            var archiveHashes=Value(m,"creator_original_zip_sha256_by_name") as Dictionary<string,object>;
            if(format==LooseFormat)archiveHashes=Obj(Value(m,"creator_archives"));
            var targets=new Dictionary<string,Original>(Names);
            var slots=new HashSet<string>(Names);
            int nativeMapCount=0;
            long originalBytes=0;
            foreach(var row in Rows(m,"original_files"))
            {
                string target=Rel(Str(row,"target_path"));
                string looseMember=format==LooseFormat?LooseMember(target):null;
                bool loose=looseMember!=null;
                Need(Mpq(target)||loose,"맵/모드 MPQ가 아닌 설치 대상: "+target);
                string slot;
                string gamePath=NativeGamePath(target,format,out slot);
                if(slot!=null){slots.Add(slot);nativeMapCount++;}
                else gamePath=StandaloneZip.GamePath(StandaloneZip.Parts(target),folder);
                Need(gamePath!=null&&(Mpq(gamePath)||loose&&gamePath.StartsWith("Mods/",StringComparison.OrdinalIgnoreCase)),"잘못된 게임 설치 경로: "+target);
                long bytes=LegacyUnknownSize(format)&&
                    Value(row,"bytes") is int&&(int)Value(row,"bytes")==-1?-1:Num(row,"bytes");
                Need(bytes==-1||bytes>=(loose?0:4)&&bytes<MaxMpq&&bytes<=MaxTotal-originalBytes,"원본 MPQ 용량 한도");
                if(bytes>0)originalBytes+=bytes;
                string archiveName=First(row,"source_zip","source_archive_file","official_author_zip")??First(m,"original_zip","creator_original_zip","creator_original_single_zip");
                if(format==LooseFormat)archiveName=Str(row,"source_archive");
                string archiveSha=First(row,"source_zip_sha256","source_archive_sha256","official_archive_sha256","original_author_zip_sha256");
                if(archiveSha==null&&format=="case15-sc2-korean-localization-member-delta-v1")archiveSha=Str(m,"original_zip_sha256");
                if(archiveSha==null&&archiveHashes!=null&&archiveName!=null)archiveSha=Str(archiveHashes,Leaf(archiveName));
                string sourceEntry=First(row,"source_zip_entry","original_creator_zip_member");
                if(format==LooseFormat)
                {
                    Need(archiveName!=null&&archiveSha!=null,"폴더형 모드의 정확한 원본 ZIP SHA 누락");
                    sourceEntry=ResourceSourceEntry(target);
                }
                if(sourceEntry==null&&Value(row,"creator_source_matches") is IEnumerable)
                {
                    var hint=Rows(row,"creator_source_matches").FirstOrDefault(x=>First(x,"archive")!=null&&First(x,"member")!=null);
                    if(hint!=null)
                    {
                        sourceEntry=Str(hint,"member");archiveName=archiveName??Str(hint,"archive");
                        if(archiveSha==null&&Names.Equals(Leaf(Str(m,"preserved_input")),Leaf(archiveName)))
                            archiveSha=Str(m,"preserved_input_sha256");
                    }
                }
                var original=new Original{Target=target,GamePath=gamePath,Bytes=bytes,
                    Sha=Sha(First(row,"original_sha256","sha256")),SourceName=Leaf(archiveName),
                    RawName=Leaf(First(row,"original_source_file","official_source_file")),
                    SourceEntry=sourceEntry==null?null:Rel(sourceEntry),ArchiveSha=archiveSha==null?null:Sha(archiveSha),
                    UseSourceLeaf=format=="case15-single-map-legacy-v1",Loose=loose};
                targets.Add(target,original);result.Originals.Add(original);
                Need(result.Originals.Count<=MaxEntries,"원본 파일 수 한도 초과");
            }
            Need(result.Originals.Count>0&&result.Originals.Select(o=>o.GamePath).Distinct(Names).Count()==result.Originals.Count,
                "원본 설치 경로 누락 또는 중복");
            Need(format!="case15-single-map-legacy-v1"||result.Originals.Count==1,"단일 맵 원본 계약 불일치");
            Need(nativeMapCount==0||nativeMapCount==result.Originals.Count(o=>o.Target.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)),
                "기본 캠페인과 전용 맵 혼합 구조는 별도 처리 필요");
            result.Plan.NativeSlots=Catalogue.Keys.Where(slots.Contains).ToArray();
            var used=new HashSet<string>(Names){"manifest.json"};
            var changed=new HashSet<string>(Names);
            var repairs=Value(m,"map_data_repairs") as Dictionary<string,object>;
            bool exactRepair=format=="case15-local-sc2-localized-member-delta-draft-v2"&&repairs!=null&&
                Str(repairs,"status")=="EXACT_STATIC_COMPATIBILITY_REPAIRS";
            var changeRows=Rows(m,"changes").ToArray();
            var literalKeys=changeRows.Where(r=>Value(r,"recipe")!=null).GroupBy(r=>Str(r,"target_path"),Names)
                .ToDictionary(g=>g.Key,g=>DeclaredLiteralKeys(g.Select(r=>Obj(Value(r,"recipe")))),Names);
            var knownMaps=new HashSet<string>(result.Originals.Where(o=>o.Target.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))
                .Select(o=>o.GamePath),Names);
            long payloadBytes=0;
            foreach(var row in changeRows)
            {
                string target=Rel(Str(row,"target_path")),member=Rel(Str(row,"member"));
                var recipe=Value(row,"recipe") as Dictionary<string,object>;
                string op=recipe==null?null:Str(recipe,"operation");
                bool layoutRecipe=op=="replace_exact_text_attributes"||op=="replace_exact_scoped_text_attributes";
                bool appendRecipe=op=="append_bytes",playerRecipe=op=="replace_exact_es_player_index";
                if(recipe!=null)
                {
                    Need(format==ExactRecipeFormat&&(layoutRecipe&&LayoutMember(member)||
                        appendRecipe&&Regex.IsMatch(member,@"\A(?:enUS|enGB|esES|esMX|itIT|zhCN|zhTW|deDE|frFR|ptBR|plPL|ruRU)\.SC2Data/LocalizedData/GameStrings\.txt\z",RegexOptions.IgnoreCase)||
                        playerRecipe&&Names.Equals(member,"esES.SC2Data/LocalizedData/GameStrings.txt")),"지원하지 않는 표시 문자열 작업 경로");
                }
                Need(targets.ContainsKey(target)&&!targets[target].Loose,"원본 MPQ 목록에 없는 패치 대상: "+target);
                bool repair=exactRepair&&CompatibilityMember(member)&&
                    Names.Equals(Str(repairs,"target_path"),target)&&
                    Rows(repairs,"changes").Count(declared=>Names.Equals(Str(declared,"member"),member))==1;
                bool mapLink=format=="case33-archive-member-localization-v1"&&target.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)&&
                    (Names.Equals(member,"MapScript.galaxy")||Names.Equals(member,"Triggers"))&&
                    changeRows.Count(r=>Names.Equals(Rel(Str(r,"target_path")),target)&&
                        (Names.Equals(Rel(Str(r,"member")),"MapScript.galaxy")||Names.Equals(Rel(Str(r,"member")),"Triggers")))==2;
                Need(LocalMember(member)||repair||recipe!=null||mapLink,"비번역 변경은 별도 검증이 필요합니다: "+member);
                Need(changed.Add(target+"|"+member),"동일 MPQ 항목의 중복 변경");
                Need(row.ContainsKey("before_sha256"),"변경 전 SHA-256 계약 누락");
                string before=Str(row,"before_sha256");
                Need(!(FontMember(member)||LayoutMember(member)||repair||recipe!=null||mapLink)||before!=null,"UI/호환성 변경 전 SHA-256 누락");
                Need(Value(row,"before_sha256")==null||before!=null,"잘못된 변경 전 SHA-256");
                ZipArchiveEntry e=null;long bytes=0;
                if(recipe==null||appendRecipe)
                {
                    string blob=Rel(Str(row,"blob"));
                    Need(blob.StartsWith("payload/",StringComparison.OrdinalIgnoreCase)&&used.Add(blob),"잘못되거나 중복된 패치 항목");
                    Need(entries.TryGetValue(blob,out e),"패치 항목 누락");
                    bytes=LegacyUnknownSize(format)&&Value(row,"bytes") is int&&(int)Value(row,"bytes")==-1?
                        e.Length:Num(row,"bytes");
                    Need(e.Length==bytes&&bytes<=AuthorSourcePatch.MaximumPatchMemberBytes&&
                        bytes<=AuthorSourcePatch.MaximumPatchBytes-payloadBytes,"패치 항목 누락/크기 불일치");
                    payloadBytes+=bytes;
                }
                else Need(Str(row,"blob")==null,"비정상 표시 문자열 지시 payload");
                result.Changes.Add(new Edit{Target=target,Member=member,Blob=e==null?null:e.FullName,Bytes=bytes,
                    Before=before==null?null:Sha(before),After=Sha(Str(row,"after_sha256")),CompatibilityRepair=repair,
                    Recipe=recipe,LiteralKeys=appendRecipe?literalKeys[target]:null,
                    MapLinkRepair=mapLink,KnownMaps=mapLink?knownMaps:null});
                Need(result.Changes.Count<=MaxEntries,"변경 항목 수 한도 초과");
            }
            if(format=="case15-private-source-only-audio-alias-copy-recipe-v1")
            {
                foreach(var row in Rows(m,"source_copy_members"))
                {
                    string target=Rel(Str(row,"target_path")),member=Rel(Str(row,"member")),source=Rel(Str(row,"source_member"));
                    string sha=Sha(Str(row,"source_sha256")),after=Sha(Str(row,"after_sha256"));
                    long bytes=Num(row,"bytes");
                    Need(targets.ContainsKey(target)&&AudioAlias(member,source)&&sha==after&&
                        Value(row,"payload_in_delta") is bool&&!(bool)Value(row,"payload_in_delta"),"원본 음성 복사 계약 불일치");
                    Need(changed.Add(target+"|"+member)&&bytes>0&&bytes<=AuthorSourcePatch.MaximumPatchMemberBytes&&
                        bytes<=AuthorSourcePatch.MaximumPatchBytes-payloadBytes,"음성 복사 중복 또는 용량 초과");
                    payloadBytes+=bytes;
                    result.Changes.Add(new Edit{Target=target,Member=member,CopyFrom=source,After=after,Bytes=bytes});
                    Need(result.Changes.Count<=MaxEntries,"변경 항목 수 한도 초과");
                }
            }
            if(format==LooseFormat)
            {
                foreach(var row in Rows(m,"standalone_changes"))
                {
                    string target=Rel(Str(row,"target_path")),member=LooseMember(target);
                    Need(member!=null&&LocalMember(member),"폴더형 모드에서 허용되지 않은 변경: "+target);
                    Need(row.ContainsKey("before_sha256")&&changed.Add(target+"|loose"),"폴더형 모드 변경 계약 중복/누락");
                    string before=Str(row,"before_sha256");
                    Need(Value(row,"before_sha256")==null||before!=null,"폴더형 모드 변경 전 SHA 오류");
                    Original original;
                    if(targets.TryGetValue(target,out original))
                    {
                        Need(original.Loose&&before!=null&&Sha(before)==original.Sha&&original.LooseEdit==null,"폴더형 모드 원본 SHA 불일치");
                    }
                    else
                    {
                        Need(before==null&&Regex.IsMatch(member,@"\AkoKR\.SC2Data/LocalizedData/[^/]+\.txt\z",RegexOptions.IgnoreCase),"새 폴더형 모드 파일은 한국어 표만 허용합니다.");
                        string root=LooseRoot(target,member);
                        var siblings=result.Originals.Where(o=>o.Loose&&!o.Added&&Names.Equals(LooseRoot(o.Target,LooseMember(o.Target)),root)).ToArray();
                        Need(siblings.Length>0&&siblings.Select(o=>o.ArchiveSha).Distinct(Names).Count()==1,"새 문자열의 원본 폴더 계약 누락");
                        original=new Original{Target=target,GamePath=StandaloneZip.GamePath(StandaloneZip.Parts(target),folder),
                            Loose=true,Added=true,SourceName=siblings[0].SourceName,ArchiveSha=siblings[0].ArchiveSha,
                            SourceEntry=ResourceSourceEntry(target)};
                        targets.Add(target,original);result.Originals.Add(original);
                    }
                    string blob=Rel(Str(row,"blob"));ZipArchiveEntry e;
                    Need(blob.StartsWith("payload/",StringComparison.OrdinalIgnoreCase)&&used.Add(blob)&&entries.TryGetValue(blob,out e),"폴더형 모드 payload 누락/중복");
                    e=entries[blob];long bytes=Num(row,"bytes");
                    Need(e.Length==bytes&&bytes<=AuthorSourcePatch.MaximumPatchMemberBytes&&bytes<=AuthorSourcePatch.MaximumPatchBytes-payloadBytes,"폴더형 모드 payload 크기 오류");
                    payloadBytes+=bytes;
                    original.LooseEdit=new Edit{Target=target,Member=member,Blob=e.FullName,Bytes=bytes,
                        Before=before==null?null:Sha(before),After=Sha(Str(row,"after_sha256"))};
                    result.Changes.Add(original.LooseEdit);
                    Need(result.Changes.Count<=MaxEntries&&result.Originals.Count<=MaxEntries,"폴더형 모드 파일 수 한도 초과");
                }
                Need(result.Originals.Select(o=>o.GamePath).Distinct(Names).Count()==result.Originals.Count,"폴더형 모드 설치 경로 중복");
                var paths=result.Originals.Select(o=>o.GamePath).ToArray();
                var pathSet=new HashSet<string>(paths,Names);
                foreach(string output in paths)
                {
                    var parts=output.Split('/');
                    for(int i=1;i<parts.Length;i++)Need(!pathSet.Contains(String.Join("/",parts.Take(i))),"압축 모드와 폴더형 모드 경로 충돌");
                }
            }
            Need(result.Changes.Count>0&&used.SetEquals(entries.Keys),"패치 항목 누락 또는 미검증 추가 파일");
            result.Plan.OriginalCount=result.Originals.Count(o=>!o.Added);result.Plan.ChangeCount=result.Changes.Count;
            result.Plan.OriginalBytes=originalBytes;
            result.Plan.Sources=result.Originals.Select(o=>o.UseSourceLeaf?"정확한 원본 맵 (SHA-256: "+o.Sha+")":
                o.SourceName??o.RawName??Leaf(o.Target)).Distinct(Names).ToArray();
            return result;
        }
        internal static bool ExternalRootEntry(ZipArchiveEntry entry)
        {
            // Classify dot-prefixed and separator aliases as external too.
            // The strict external preview will reject malformed paths.
            string first=entry.FullName.Replace('\\','/').Split('/')
                .FirstOrDefault(p=>p.Length!=0&&p!=".");
            return Names.Equals(first,"AP_ROOT")||Names.Equals(first,"SC2_ROOT");
        }
        // Explicit external-root overlays are not regular campaign archives.
        // Manifestless overlays must not reach either ordinary installer.
        // A separate reviewed profile binds the original and delta archives.
        internal static string PreviewExternalRoots(string path)
        {
            path=Path.GetFullPath(path);CcmSaveArchive.NoLinks(path);
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var zip=Data.OpenCampaignZip(input))
            {
                if(!zip.Entries.Any(ExternalRootEntry))return null;
                Need(zip.Entries.Count<=256,"외부 연동 ZIP 항목 한도 초과");
                var files=new HashSet<string>(Names);
                long total=0;int ap=0,sc2=0;
                var list=new List<string>();
                foreach(var entry in zip.Entries)
                {
                    Need(!IsLink(entry),"외부 연동 ZIP에 링크가 있습니다.");
                    string raw=entry.FullName.Replace('\\','/');
                    string[] parts=StandaloneZip.Parts(raw.TrimEnd('/'));
                    Data.NormalizeCcmZipRelative(raw.TrimEnd('/'));
                    Need(parts.Length>0&&(Names.Equals(parts[0],"AP_ROOT")||Names.Equals(parts[0],"SC2_ROOT")),"외부 연동 ZIP에 선언되지 않은 루트가 있습니다.");
                    if(IsDirectory(entry))continue;
                    string target=String.Join("/",parts);
                    Need(files.Add(target),"외부 연동 ZIP 대상 경로 중복");
                    if(Names.Equals(parts[0],"AP_ROOT"))
                    {
                        Need(parts.Length==2&&Names.Equals(Path.GetExtension(parts[1]),".py"),"외부 연동 Python 파일 형식 미지원");ap++;
                    }
                    else
                    {
                        Need(parts.Length==6&&Names.Equals(parts[1],"Mods")&&parts[2].EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)&&
                            Regex.IsMatch(parts[3],@"\A[a-z]{2}[A-Z]{2}\.SC2Data\z")&&Names.Equals(parts[4],"LocalizedData")&&Names.Equals(Path.GetExtension(parts[5]),".txt"),"외부 연동 SC2 현지화 경로 미지원");sc2++;
                    }
                    Need(entry.Length>=0&&entry.Length<=16L*1024*1024&&total<=64L*1024*1024-entry.Length,"외부 연동 ZIP 크기 한도 초과");
                    total+=entry.Length;list.Add(target);
                }
                Need(ap>0&&sc2>0,"외부 연동 ZIP에 AP/SC2 양쪽 파일이 필요합니다.");
                return "AP_ROOT: "+ap+"개 / SC2_ROOT: "+sc2+"개\n\n"+String.Join("\n",list.Take(12))+"\n\n외부 연동형 번역 ZIP입니다. 검토된 제작자 원본과 실제 설치 위치를 확인한 뒤 별도로 적용합니다. Python과 제작자 실행 파일은 자동 실행하지 않습니다.";
            }
        }
        // Cleanup must not confuse a user's source-free patch with an
        // expendable downloaded full archive. Recognize legacy and even
        // unsupported delta envelopes without running the import parser.
        internal static bool IsProtectedInput(Stream input)
        {
            long position=input.Position;
            try
            {
                input.Position=0;
                using(var zip=Data.OpenCampaignZip(input))
                {
                    if(zip.Entries.Any(ExternalRootEntry))return true;
                    var manifests=zip.Entries.Where(e=>Names.Equals(e.FullName.Replace('\\','/'),"manifest.json")).ToArray();
                    if(manifests.Length==0)return false;
                    if(manifests.Length!=1||IsLink(manifests[0]))return true;
                    if(zip.Entries.Any(e=>!IsDirectory(e)&&e.FullName.Replace('\\','/').StartsWith("payload/",StringComparison.OrdinalIgnoreCase)))return true;
                    var serializer=new JavaScriptSerializer{MaxJsonLength=8*1024*1024,RecursionLimit=64};
                    var manifest=serializer.DeserializeObject(new UTF8Encoding(false,true).GetString(Bounded(manifests[0],8*1024*1024)).TrimStart('\uFEFF')) as Dictionary<string,object>;
                    if(manifest==null)return true;
                    string format=First(manifest,"format","schema","type");
                    return Known(format)||Regex.IsMatch(format??"","delta|member.?patch",RegexOptions.IgnoreCase)||
                        manifest.ContainsKey("original_files")&&manifest.ContainsKey("changes")||
                        manifest.ContainsKey("original_archive_member_sha256")||
                        manifest.ContainsKey("localized_replacement_members")||
                        manifest.ContainsKey("changed_localized_MPQ_members");
                }
            }
            catch(InvalidDataException){return true;}
            catch(ArgumentException){return true;}
            catch(InvalidOperationException){return true;}
            finally{input.Position=position;}
        }
        internal static void RequireDisposableArchive(Stream input)
        {
            if(IsProtectedInput(input))
                throw new IOException("한국어 델타 또는 확인할 수 없는 ZIP은 정리하지 않습니다. 사용자 원본을 보존합니다.");
        }
        internal static Plan Inspect(string path)
        {
            path=Path.GetFullPath(path);CcmSaveArchive.NoLinks(path);
            using(var input=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var archive=Data.OpenCampaignZip(input))
            {
                Need(!archive.Entries.Any(ExternalRootEntry),"외부 연동형 번역 ZIP은 일반 델타 설치를 지원하지 않습니다.");
                // Do not rehash large ordinary archives just to identify a delta.
                var manifest=Read(archive,path,null);
                if(manifest==null)return null;
                input.Position=0;manifest.Plan.Hash=Hash(input,input.Length,CancellationToken.None);
                return manifest.Plan;
            }
        }
        sealed class Source : IDisposable
        {
            internal readonly string Path;
            internal readonly FileStream Stream;
            internal readonly ZipArchive Archive;
            internal readonly List<ZipArchiveEntry> Entries=new List<ZipArchiveEntry>();
            internal readonly Dictionary<string,ZipArchiveEntry> LooseEntries=new Dictionary<string,ZipArchiveEntry>(Names);
            readonly Dictionary<string,string> memberHashes=new Dictionary<string,string>(Names);
            string hash;
            internal Source(string path,bool includeLoose=false)
            {
                Path=System.IO.Path.GetFullPath(path);CcmSaveArchive.NoLinks(Path);
                Stream=new FileStream(Data.IoPath(Path),FileMode.Open,FileAccess.Read,FileShare.Read);
                try
                {
                    if(Path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
                    {
                        Archive=Data.OpenCampaignZip(Stream);
                        Need(Archive.Entries.Count<=MaxEntries,"원본 ZIP 항목 수 한도 초과");
                        var names=new HashSet<string>(Names);
                        foreach(var e in Archive.Entries)
                        {
                            if(IsDirectory(e))continue;
                            if(includeLoose)
                            {
                                string name=Rel(e.FullName);
                                Need(!IsLink(e)&&!LooseEntries.ContainsKey(name),"원본 ZIP 링크 또는 중복 경로");
                                LooseEntries.Add(name,e);
                            }
                            if(!Mpq(e.FullName))continue;
                            string relative=Rel(e.FullName);
                            Need(!IsLink(e)&&names.Add(relative),"원본 MPQ 링크 또는 중복 경로");
                            Entries.Add(e);
                        }
                    }
                    else Need(Mpq(Path),"ZIP 또는 SC2Map/SC2Mod 원본을 선택해 주세요.");
                }
                catch{if(Archive!=null)Archive.Dispose();Stream.Dispose();throw;}
            }
            internal string FileHash(CancellationToken cancel)
            {
                if(hash==null){Stream.Position=0;hash=Hash(Stream,Stream.Length,cancel);Stream.Position=0;}
                return hash;
            }
            internal string EntryHash(ZipArchiveEntry e,CancellationToken cancel)
            {
                string h;if(memberHashes.TryGetValue(e.FullName,out h))return h;
                using(var s=e.Open())h=Hash(s,e.Length,cancel);
                memberHashes.Add(e.FullName,h);return h;
            }
            public void Dispose(){if(Archive!=null)Archive.Dispose();Stream.Dispose();}
        }
        sealed class Match
        {
            internal Source Source;internal ZipArchiveEntry Entry;
        }
        static Match Find(Original original,List<Source> sources,CancellationToken cancel)
        {
            // Prefer the exact declared archive contract, then exact raw
            // MPQ for manifests that were originally pinned as raw files.
            foreach(var source in sources.OrderByDescending(s=>Names.Equals(Leaf(s.Path),original.SourceName)))
            {
                cancel.ThrowIfCancellationRequested();
                if(original.Loose)
                {
                    if(source.Archive==null||source.FileHash(cancel)!=original.ArchiveSha)continue;
                    ZipArchiveEntry entry;
                    bool exists=source.LooseEntries.TryGetValue(original.SourceEntry,out entry);
                    if(original.Added)
                    {
                        Need(!exists,"추가 한국어 표가 원본에 이미 있습니다: "+original.Target);
                        return new Match{Source=source};
                    }
                    if(exists&&entry.Length==original.Bytes&&source.EntryHash(entry,cancel)==original.Sha)
                        return new Match{Source=source,Entry=entry};
                    continue;
                }
                if(source.Archive==null)
                {
                    // Explicit raw input is authenticated by the exact MPQ
                    // pin. Archive pin remains mandatory when a ZIP is used.
                    if((!original.UseSourceLeaf||source.Path.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase))&&
                        source.Stream.Length>=4&&source.Stream.Length<MaxMpq&&
                        (original.Bytes<0||source.Stream.Length==original.Bytes)&&source.FileHash(cancel)==original.Sha)
                        return new Match{Source=source};
                    continue;
                }
                if(original.ArchiveSha!=null&&source.FileHash(cancel)!=original.ArchiveSha)continue;
                var candidates=source.Entries.Where(e=>e.Length>=4&&e.Length<MaxMpq&&
                    (original.Bytes<0||e.Length==original.Bytes) &&
                    (original.UseSourceLeaf?e.FullName.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase):original.SourceEntry!=null?
                        Names.Equals(e.FullName.Replace('\\','/'),original.SourceEntry)||
                            original.ArchiveSha!=null&&Names.Equals(Leaf(e.FullName),Leaf(original.SourceEntry)):
                    Names.Equals(Leaf(e.FullName),Leaf(original.Target))||Names.Equals(Leaf(e.FullName),original.RawName))).ToArray();
                if(original.UseSourceLeaf)
                {
                    var matching=candidates.Where(e=>source.EntryHash(e,cancel)==original.Sha).ToArray();
                    Need(matching.Length<=1,"동일한 원본 맵이 여러 경로에 존재합니다. 개별 SC2Map을 선택해 주세요.");
                    if(matching.Length==1)return new Match{Source=source,Entry=matching[0]};
                }
                else foreach(var e in candidates)
                    if(source.EntryHash(e,cancel)==original.Sha)return new Match{Source=source,Entry=e};
            }
            throw new InvalidDataException("정확한 제작자 원본 파일을 찾지 못했습니다: "+original.Target+
                "\n필요 SHA-256: "+original.Sha+"\n선택한 원본의 버전과 구성 파일을 확인해 주세요.");
        }
        internal sealed class Prepared : IDisposable
        {
            internal readonly StandaloneZipPackage Package;
            internal readonly string[] NativeSlots;
            internal readonly bool AllowMapLayout;
            readonly Storage.InstallWorkScope scope;
            sealed class Record{internal string Path,Sha;internal long Bytes;}
            readonly Dictionary<string,Record> records=new Dictionary<string,Record>(Names);
            internal Prepared(Plan plan,Storage.InstallWorkScope scope)
            {
                this.scope=scope;
                NativeSlots=plan.NativeSlots??new string[0];
                AllowMapLayout=NativeSlots.Length==0&&plan.Format==LooseFormat;
                Package=new StandaloneZipPackage{Zip=plan.Path,PreviewSha256=plan.Hash,Name=plan.Name,
                    GameFiles=new List<StandaloneZipFile>(),Choices=new List<StandaloneZipChoice>(),
                    OtherMapChoices=new List<StandaloneZipChoice>(),DirectoryMaps=new List<StandaloneZipFile>(),
                    IgnoredOptionalEntries=new List<string>()};
                Package.Prepared=this;
            }
            internal void Add(string entry,string gamePath,string path,string sha,long bytes)
            {
                records.Add(entry,new Record{Path=path,Sha=sha,Bytes=bytes});
                Package.GameFiles.Add(new StandaloneZipFile{Entry=entry,GamePath=gamePath,Bytes=bytes,
                    IsMap=entry.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase),
                    IsModArchive=entry.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)});
                Package.TotalBytes=checked(Package.TotalBytes+bytes);
            }
            internal void Finish()
            {
                var maps=Package.GameFiles.Where(f=>f.IsMap).OrderBy(f=>f.Entry,Names).ToArray();
                var launchers=maps.Where(f=>StandaloneZip.IsLauncher(f.Entry)).ToArray();
                foreach(var f in launchers.Length==0?maps:launchers)
                    Package.Choices.Add(new StandaloneZipChoice{Kind="map",Entry=f.Entry,Title="시작 맵 · "+f.Entry});
                foreach(var f in maps.Where(f=>!Package.Choices.Any(c=>Names.Equals(c.Entry,f.Entry))))
                    Package.OtherMapChoices.Add(new StandaloneZipChoice{Kind="map",Entry=f.Entry,Title="다른 시작 맵 · "+f.Entry});
                scope.RequireRecordedTree(true);
            }
            internal string Hash(StandaloneZipFile file){return records[file.Entry].Sha;}
            internal Stream Open(StandaloneZipFile file)
            {
                Record r;Need(records.TryGetValue(file.Entry,out r)&&r.Bytes==file.Bytes,"준비된 파일 목록 불일치");
                CcmSaveArchive.NoLinks(r.Path);
                var input=new FileStream(Data.IoPath(r.Path),FileMode.Open,FileAccess.Read,FileShare.Read);
                try
                {
                    scope.RequireRecordedFile(r.Path,input);
                    Need(LocalDeltaImport.Hash(input,r.Bytes,CancellationToken.None)==r.Sha,"준비된 파일 SHA-256 불일치");
                    input.Position=0;return input;
                }
                catch{input.Dispose();throw;}
            }
            public void Dispose(){try{scope.Cleanup();}finally{scope.Dispose();}}
        }
        static byte[] EditBytes(Edit edit,StormMpq mpq,Dictionary<string,string> original,ZipArchive delta)
        {
            if(edit.Recipe!=null)
            {
                string existing;
                Need(original.TryGetValue(edit.Member,out existing),"표시 문자열 원본 멤버 누락");
                byte[] before=mpq.Read(existing);
                string op=Str(edit.Recipe,"operation");
                if(op=="append_bytes")
                {
                    byte[] suffix=Bounded(delta.GetEntry(edit.Blob),edit.Bytes);
                    Need(HashBytes(suffix)==Sha(Str(edit.Recipe,"payload_sha256")),"추가 문자열 SHA-256 불일치");
                    return ExactAppendRecipe(before,suffix,edit.LiteralKeys);
                }
                if(op=="replace_exact_es_player_index")return ExactPlayerNameRecipe(before,edit.Recipe);
                return ExactLayoutRecipe(before,edit.Recipe);
            }
            if(edit.CopyFrom==null)return Bounded(delta.GetEntry(edit.Blob),edit.Bytes);
            string physical;
            Need(original.TryGetValue(edit.CopyFrom,out physical),"원본 음성 멤버 누락: "+edit.CopyFrom);
            byte[] bytes=mpq.Read(physical);
            Need(bytes.LongLength==edit.Bytes&&HashBytes(bytes)==edit.After,"원본 음성 SHA-256 또는 크기 불일치");
            return bytes;
        }
        static void Patch(string path,string identity,Edit[] edits,ZipArchive delta,CancellationToken cancel)
        {
            if(edits.Length==0)return;
            using(var pin=new FileStream(Data.IoPath(path),FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            {
                Need(BulkCleanup.FileIdentity(pin)==identity,"준비 파일 식별 정보 변경");
                Dictionary<string,string> original;var untouched=new Dictionary<string,string>(Names);
                var changed=new HashSet<string>(edits.Select(e=>e.Member),Names);
                using(var mpq=new StormMpq(path))
                {
                    original=mpq.Files();
                    foreach(var f in original)
                        if(!changed.Contains(f.Key)&&!AuthorSourcePatch.IsStormMpqMetadata(f.Key))
                            untouched.Add(f.Key,mpq.HashFile(f.Value,null,cancel));
                    // Validate every before and payload hash before mutating.
                    foreach(var edit in edits)
                    {
                        cancel.ThrowIfCancellationRequested();string physical;
                        string before=original.TryGetValue(edit.Member,out physical)?mpq.HashFile(physical,null,cancel):null;
                        Need(before==edit.Before,"변경 전 MPQ 항목 SHA-256 불일치: "+edit.Member);
                        byte[] payload=EditBytes(edit,mpq,original,delta);
                        Need(HashBytes(payload)==edit.After,"패치 데이터 SHA-256 불일치: "+edit.Member);
                        if(edit.Recipe==null&&(FontMember(edit.Member)||LayoutMember(edit.Member)))
                            VerifyUiEdit(edit.Member,physical==null?null:mpq.Read(physical),payload);
                        if(edit.CompatibilityRepair)
                            VerifyCompatibilityRepair(edit.Member,physical==null?null:mpq.Read(physical),payload);
                    }
                    if(edits.Any(e=>e.MapLinkRepair))
                    {
                        var script=edits.Single(e=>e.MapLinkRepair&&Names.Equals(e.Member,"MapScript.galaxy"));
                        var triggers=edits.Single(e=>e.MapLinkRepair&&Names.Equals(e.Member,"Triggers"));
                        var mapping=VerifyNextMapScript(mpq.Read(original[script.Member]),EditBytes(script,mpq,original,delta),script.KnownMaps);
                        VerifyNextMapTriggers(mpq.Read(original[triggers.Member]),EditBytes(triggers,mpq,original,delta),mapping);
                    }
                    foreach(var edit in edits)
                    {
                        cancel.ThrowIfCancellationRequested();
                        mpq.Write(edit.Member,EditBytes(edit,mpq,original,delta));
                    }
                }
                using(var mpq=new StormMpq(path))
                {
                    var files=mpq.Files();
                    Need(original.Keys.Where(n=>!AuthorSourcePatch.IsStormMpqMetadata(n)).All(files.ContainsKey)&&
                        files.Keys.All(n=>original.ContainsKey(n)||changed.Contains(n)||AuthorSourcePatch.IsStormMpqMetadata(n)),
                        "MPQ 비번역 항목 구성 변경");
                    foreach(var f in untouched)
                        Need(mpq.HashFile(files[f.Key],null,cancel)==f.Value,"비번역 항목 변경: "+f.Key);
                    foreach(var edit in edits)
                        Need(files.ContainsKey(edit.Member)&&mpq.HashFile(files[edit.Member],null,cancel)==edit.After,
                            "변경 후 MPQ 항목 SHA-256 불일치: "+edit.Member);
                }
            }
        }
        internal static Prepared Prepare(Plan plan,IEnumerable<string> selected,string storage,Action<WorkProgress> progress,CancellationToken cancel)
        {
            Need(plan!=null&&!String.IsNullOrEmpty(plan.Hash),"패치 사전 검사 기록 없음");
            var sources=new List<Source>();Prepared prepared=null;
            CcmSaveArchive.NoLinks(plan.Path);CcmSaveArchive.NoLinks(storage);
            try
            {
                var paths=selected.Select(Path.GetFullPath).Distinct(Names).ToArray();
                Need(paths.Length>0&&paths.Length<=MaxEntries&&!paths.Contains(plan.Path,Names),"제작자 원본 선택 필요");
                using(var input=new FileStream(Data.IoPath(plan.Path),FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    Need(Hash(input,input.Length,cancel)==plan.Hash,"사전 검사 이후 번역 ZIP 변경");
                    input.Position=0;
                    using(var delta=Data.OpenCampaignZip(input))
                    {
                        var m=Read(delta,plan.Path,plan.Hash);
                        Need(m!=null&&m.Plan.Format==plan.Format,"패치 형식 변경");
                        foreach(string path in paths){cancel.ThrowIfCancellationRequested();sources.Add(new Source(path,m.Plan.Format==LooseFormat));}
                        var matches=new Dictionary<string,Match>(Names);
                        int found=0;long total=0;
                        foreach(var original in m.Originals)
                        {
                            if(progress!=null)progress(new WorkProgress("제작자 원본 SHA-256 확인",found,m.Originals.Count,true));
                            var match=Find(original,sources,cancel);
                            if(original.Bytes<0)original.Bytes=match.Entry==null?match.Source.Stream.Length:match.Entry.Length;
                            Need(original.Bytes>=(original.Loose?0:4)&&original.Bytes<MaxMpq&&original.Bytes<=MaxTotal-total,"원본 총 용량 한도");
                            total+=original.Bytes;
                            if(original.LooseEdit!=null){Need(original.LooseEdit.Bytes<=MaxTotal-total,"출력 총 용량 한도");total+=original.LooseEdit.Bytes;}
                            matches.Add(original.Target,match);found++;
                        }
                        if(m.Plan.Format==LooseFormat)
                        {
                            // A directory mod is an atomic resource tree: a
                            // manifest cannot silently omit original members.
                            foreach(var group in m.Originals.Where(o=>!o.Added).GroupBy(o=>o.ArchiveSha,Names))
                            {
                                var source=matches[group.First().Target].Source;
                                Need(source.Archive!=null&&group.All(o=>matches[o.Target].Source==source),"정확한 원본 ZIP 전체가 필요합니다.");
                                var declared=new HashSet<string>(group.Select(o=>o.SourceEntry),Names);
                                Need(declared.SetEquals(source.LooseEntries.Keys),"원본 ZIP 전체 파일 목록과 델타 선언 불일치");
                            }
                        }
                        string scratch=Data.Under(storage,"local-delta-work/"+Guid.NewGuid().ToString("N"));
                        var scope=new Storage.InstallWorkScope(scratch);
                        prepared=new Prepared(m.Plan,scope);
                        AuthorSourcePatch.VerifyNativeLibrary();
                        int done=0;var buffer=new byte[1024*1024];
                        foreach(var original in m.Originals)
                        {
                            cancel.ThrowIfCancellationRequested();
                            if(progress!=null)progress(new WorkProgress("한국어 적용 및 원본 멤버 보존 확인",done,m.Originals.Count,true));
                            string destination=Data.Under(scratch,(done+1).ToString("D5")+Path.GetExtension(original.Target));
                            scope.PrepareParent(destination);string identity=null;
                            bool recorded=false;
                            try
                            {
                                Match match=matches[original.Target];
                                using(var parents=new VerifiedRecycle.ParentPins(destination))
                                using(var output=new FileStream(Data.IoPath(destination),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read))
                                {
                                    identity=BulkCleanup.FileIdentity(output);
                                    string sha;
                                    Action<long> advance=n=>cancel.ThrowIfCancellationRequested();
                                    if(original.Loose&&original.LooseEdit!=null)
                                    {
                                        var edit=original.LooseEdit;
                                        byte[] before=original.Added?null:Bounded(match.Entry,AuthorSourcePatch.MaximumPatchMemberBytes);
                                        Need((before==null?null:HashBytes(before))==edit.Before,"폴더형 모드 변경 전 SHA 불일치");
                                        byte[] payload=Bounded(delta.GetEntry(edit.Blob),edit.Bytes);
                                        Need(HashBytes(payload)==edit.After,"폴더형 모드 변경 후 SHA 불일치");
                                        VerifyUiEdit(edit.Member,before,payload);
                                        output.Write(payload,0,payload.Length);sha=edit.After;
                                    }
                                    else if(match.Entry==null)
                                    {
                                        match.Source.Stream.Position=0;
                                        sha=StandaloneZip.CopyVerified(match.Source.Stream,original.Bytes,output,advance,buffer);
                                    }
                                    else using(var stream=match.Entry.Open())
                                        sha=StandaloneZip.CopyVerified(stream,original.Bytes,output,advance,buffer);
                                    Need(sha==(original.LooseEdit==null?original.Sha:original.LooseEdit.After),"복사한 원본 또는 패치 SHA-256 불일치");
                                    if(!original.Loose){output.Position=0;Need(DedicatedLibrary.Sc2MpqHeader(output),"원본 MPQ 헤더 불일치");}
                                    parents.Verify();
                                }
                                if(!original.Loose)Patch(destination,identity,m.Changes.Where(c=>Names.Equals(c.Target,original.Target)).ToArray(),delta,cancel);
                                using(var output=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,FileShare.Read))
                                {
                                    Need(BulkCleanup.FileIdentity(output)==identity,"준비된 MPQ 식별 정보 변경");
                                    Need(output.Length>=(original.Loose?0:4)&&output.Length<MaxMpq,"출력 MPQ 크기 한도");
                                    string sha=Hash(output,output.Length,cancel);
                                    if(original.Loose)Need(sha==(original.LooseEdit==null?original.Sha:original.LooseEdit.After),"폴더형 모드 출력 SHA 불일치");
                                    scope.RecordOpen(destination,output,sha);recorded=true;
                                    string entry=original.Target,gamePath=original.GamePath;
                                    if(original.UseSourceLeaf)
                                    {
                                        entry=Rel(Leaf(match.Entry==null?match.Source.Path:match.Entry.FullName));
                                        gamePath=StandaloneZip.GamePath(StandaloneZip.Parts(entry),Path.GetFileNameWithoutExtension(plan.Path));
                                        Need(gamePath!=null,"원본 맵 설치 경로 오류");
                                    }
                                    prepared.Add(entry,gamePath,destination,sha,output.Length);
                                }
                                done++;
                            }
                            finally
                            {
                                // Only this attempt's file object may be cleaned.
                                if(!recorded&&identity!=null&&File.Exists(destination))
                                {
                                    CcmSaveArchive.NoLinks(destination);
                                    using(var output=new FileStream(Data.IoPath(destination),FileMode.Open,FileAccess.Read,FileShare.Read))
                                        if(BulkCleanup.FileIdentity(output)==identity)
                                            scope.RecordOpen(destination,output,Hash(output,output.Length,CancellationToken.None));
                                }
                            }
                        }
                        prepared.Finish();
                        if(progress!=null)progress(new WorkProgress("한국어 패치 확인 완료",done,m.Originals.Count,true));
                        var result=prepared;prepared=null;return result;
                    }
                }
            }
            finally
            {
                foreach(var source in sources)source.Dispose();
                if(prepared!=null)prepared.Dispose();
            }
        }
    }
}
