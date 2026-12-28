using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Security.Cryptography;

namespace CampaignHangar
{
    public sealed class BankAutoLinkPreferences
    {
        public bool enabled { get; set; }
    }
    public sealed class BankAutoLinkEvidence
    {
        public string relative { get; set; }
        public string campaignId { get; set; }
        public string changedAs { get; set; }
        public string sha256 { get; set; }
        public string observedUtc { get; set; }
        public string confirmedMap { get; set; }
        public string declarationSource { get; set; }
        public string ownershipProof { get; set; }
        public string logicalSha256 { get; set; }
    }
    public static class BankAutoLinkOptions
    {
        static string FileName(string storage) { return Data.Under(storage, "bank-auto-link-options.json"); }
        public static bool Enabled(string storage)
        {
            string file = FileName(storage);
            // A new installation starts with auto-connection ON; automatic
            // back-ups remain OFF in BankSafety's separate preference.
            MoveJournalWriter.JournalProof proof;
            var preference=BankSafety.ReadBankPreference<BankAutoLinkPreferences>(file,out proof);
            return preference==null||preference.enabled;
        }
        public static void Configure(string storage, bool value)
        {
            BankSafety.WriteBankPreference(FileName(storage),new BankAutoLinkPreferences {enabled=value});
        }
    }
    public sealed class BankOneShotBackupPreference
    {
        public bool onCampaignChange { get; set; }
    }
    public static class BankOneShotBackup
    {
        static string FileName(string storage)
        { return Data.Under(storage, "bank-transition-backup-options.json"); }
        public static bool Enabled(string storage)
        {
            string file = FileName(storage);
            MoveJournalWriter.JournalProof proof;
            var preference=BankSafety.ReadBankPreference<BankOneShotBackupPreference>(file,out proof);
            return preference!=null&&preference.onCampaignChange;
        }
        public static void Configure(string storage, bool value)
        {
            BankSafety.WriteBankPreference(FileName(storage),new BankOneShotBackupPreference {onCampaignChange=value});
        }
    }
    // Persistent, per-campaign backup choice. A global opt-in is the default;
    // the explicit full/normal choice wins. Full CCM is never opted in.
    internal static class BankTransitionBackup
    {
        internal const string Normal="normal",Full="full";
        static string FileName(string storage)
        {return Data.Under(storage,"bank-campaign-backup-modes.json");}
        static Dictionary<string,string> Read(string storage,out MoveJournalWriter.JournalProof proof)
        {
            string file=FileName(storage);
            var saved=BankSafety.ReadBankPreference<Dictionary<string,string>>(file,out proof);
            if(saved==null)return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            if(saved.Any(x=>String.IsNullOrWhiteSpace(x.Key)||
                x.Value!=Normal&&x.Value!=Full))
                throw new InvalidDataException("캠페인 뱅크 백업 방식 기록이 올바르지 않습니다.");
            return new Dictionary<string,string>(saved,StringComparer.OrdinalIgnoreCase);
        }
        internal static string Selected(string storage,string id)
        {
            string mode;
            MoveJournalWriter.JournalProof proof;
            return !String.IsNullOrWhiteSpace(id)&&Read(storage,out proof).TryGetValue(id,out mode)?mode:null;
        }
        internal static void Select(string storage,string id,string mode)
        {
            if(String.IsNullOrWhiteSpace(id)||mode!=null&&mode!=Normal&&mode!=Full)
                throw new InvalidDataException("지원하지 않는 뱅크 백업 방식입니다.");
            using(var gate=CcmTransitionGate.Enter(storage))
            {
                MoveJournalWriter.JournalProof proof;
                var saved=Read(storage,out proof);
                if(mode==null)saved.Remove(id);else saved[id]=mode;
                BankSafety.WriteBankPreference(FileName(storage),saved,proof);
                gate.MarkVerifiedCommit();
            }
        }
        internal static string Resolve(string storage,string id,string applyMode)
        {
            if(String.IsNullOrWhiteSpace(id)||applyMode==CampaignApplyMode.CcmFull)return null;
            return Selected(storage,id)??(BankSafety.Enabled(storage)||
                BankOneShotBackup.Enabled(storage)?Normal:null);
        }
        internal static bool Supports(string storage,string id,string applyMode)
        {
            return !String.IsNullOrWhiteSpace(id)&&applyMode!=CampaignApplyMode.CcmFull&&
                (applyMode==CampaignApplyMode.ConflictBank||Resolve(storage,id,applyMode)!=null);
        }
        internal static bool TakeConfigured(string storage,string documents,string gameRoot,
            string from,string to,string fromMode,string toMode,Action<WorkProgress> progress)
        {
            if(toMode==CampaignApplyMode.CcmFull)return false;
            string mode=Resolve(storage,from,fromMode);
            if(mode==null)return false;
            string snapshot;
            return TakeSelected(storage,documents,gameRoot,from,to,mode,progress,out snapshot);
        }
        internal static bool TakeSelected(string storage,string documents,string gameRoot,
            string from,string to,string mode,Action<WorkProgress> progress,out string snapshot)
        {
            snapshot=null;
            if(String.IsNullOrWhiteSpace(from)||mode==null)return false;
            if(mode!=Normal&&mode!=Full)throw new InvalidDataException("지원하지 않는 뱅크 백업 방식입니다.");
            if(BankPlaySafety.HasUnresolvedMove(storage))
                throw new IOException("뱅크 복구 기록이 남아 있어 자동 백업을 보류했습니다.");
            if(mode==Full)
            {
                if(progress!=null)progress(new WorkProgress("모드 전환 전 투투식 전체 뱅크 백업 중"));
                return BankPlacement.BackupAll(storage,documents,gameRoot).Count>0;
            }
            else
                snapshot=BankSafety.Take(storage,documents,gameRoot,from,to,progress,
                    new[]{from});
            return snapshot!=null;
        }
    }
    public static class CampaignBankNames
    {
        static readonly StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
        // The only files kept beside the active II&II save are real original
        // single-player campaign progress files. Arcade, co-op and unrelated
        // CCM files are temporarily stashed even when no CCM ownership link
        // exists. Source examples come from core SC2 campaign-bank declarations
        // and the original-progression exclusions requested by the user.
        static readonly HashSet<string> NativeCampaignNames=new HashSet<string>(
            new[] {
                "WCampaign","WArchive","WArmy","WStory",
                "ZCampaign","ZCampaignStats","ZArchive","ZStory","ZArmy",
                "ZStoryTransition","ZSSTempConvoBank",
                "PArchive","PPrologue","PCampaign","PArmy","PStory",
                "PStoryTransition","PSTempConvoBank",
                "NArchive","NCampaign","NArmy","NStory","NStoryTransition",
                "TCampaign","TStory01","SC2Epilogue"
            },StringComparer.OrdinalIgnoreCase);
        public const string OtherStashedForTwoAndTwo="other-nonvanilla";
        public const string CoopStashedForTwoAndTwo="blizzard-coop";
        static readonly HashSet<string> ProtectedNames=new HashSet<string>(
            new[] {
                "WCampaign","WArchive","WArmy","WStory",
                "ZCampaign","ZCampaignStats","ZArchive","ZStory","ZArmy",
                "ZStoryTransition","ZSSTempConvoBank","ZStorySimulation","ZDebugProgress","DebugBank",
                "StorySimulation","NDebugProgress","ZDebugStory",
                "PArchive","PCampaign","PArmy","PStory","PPrologue",
                "NArchive","NCampaign","NArmy","NStory",
                "TCampaign","Coop","COArmy","DebugCinematic",
                "SC2Epilogue","UnitData","UpgradeData","RSOptions"
            },StringComparer.OrdinalIgnoreCase);
        static bool Starts(string name, string prefix) { return name.StartsWith(prefix, Ignore); }
        public static string KnownOwner(string relative)
        {
            string name = Path.GetFileNameWithoutExtension(relative ?? "");
            // Verified in both KerriganRogue variants: SwarmCampaignLib.galaxy
            // calls BankLoad("CCMKerriganGoneRogue", 1). Exact basename only.
            if (String.Equals(name,"CCMKerriganGoneRogue",Ignore)) return "hots-legend";
            if (Starts(name, "TNTTrialII")) return "two-and-two";
            if (Starts(name, "IIandII")) return "two-and-two-legacy";
            if (Starts(name, "RLO8D26") || Starts(name, "RevolutionOverdrive") ||
                Starts(name,"RLORC") || Starts(name,"RLOAutoCastPrefs")) return "revolite";
            if (Starts(name, "BORL") || Starts(name, "RGRogueBlackOut") ||
                Starts(name,"CCMRGRogueBlackOut")) return "borl";
            return null;
        }
        public static bool PossibleBlizzardOriginal(string relative)
        {
            string name = Path.GetFileNameWithoutExtension(relative ?? "");
            // This is an exclusion/protection list, NOT proof of provenance.
            // Built-in campaign bank families are derived from SC2 campaign
            // data; uncertain generic game/debug banks are protected as well.
            // Never treat a name not in the list as proven non-Blizzard.
            if (ProtectedNames.Contains(name) || NativeCampaignNames.Contains(name))return true;
            if(Starts(name,"TRaynor") || Starts(name,"THanson") ||
                Starts(name,"TTosh") || Starts(name,"THorner") ||
                Starts(name,"TTychus") || Starts(name,"TZeratul") ||
                Starts(name,"TValerian") || Starts(name,"TStory"))
                return true;
            return Starts(name, "WCampaign") || Starts(name, "ZCampaignStats") ||
                Starts(name, "PArchive");
        }
        public static bool IsOriginalCampaignForTwoAndTwo(string relative)
        {
            // Stock SC2 campaign banks are at the root of an account's Banks.
            // An arcade author's nested Bank cannot become "original" by
            // reusing the WCampaign/NCampaign filename.
            if(!IsRootBank(relative)) return false;
            string name=Path.GetFileNameWithoutExtension(relative ?? "");
            return NativeCampaignNames.Contains(name) ||
                Starts(name,"TRaynor") || Starts(name,"THanson") ||
                Starts(name,"TTosh") || Starts(name,"THorner") ||
                Starts(name,"TTychus") || Starts(name,"TZeratul") ||
                Starts(name,"TValerian") || Starts(name,"TStory");
        }
        public static bool IsCoopBank(string relative)
        {
            string name=Path.GetFileNameWithoutExtension(relative??"");
            return String.Equals(name,"Coop",Ignore) ||
                String.Equals(name,"COArmy",Ignore);
        }
        public static bool IsRootBank(string relative)
        {
            string[] parts = (relative ?? "").Split('\\');
            return parts.Length == 4 && String.Equals(parts[2], "Banks", Ignore);
        }
        public static string Category(UnlinkedBankEntry bank)
        {
            if (PossibleBlizzardOriginal(bank.relative)) return "기본 스타2 보호 대상";
            string owner = KnownOwner(bank.relative);
            if (owner == "two-and-two-legacy") return "II&II 구버전 보관 후보";
            if (owner != null) return "이름 확인: " + owner;
            if (!String.IsNullOrWhiteSpace(bank.campaignId)) return "명시 연결: " + bank.campaignId;
            if (!IsRootBank(bank.relative)) return "아케이드 가능성 · 미확인";
            return "출처 미확인 · 자동 이동 금지";
        }
    }
    internal static class CampaignBankDeclarations
    {
        // Tokenize first so comments and string contents cannot forge calls.
        static readonly Regex Tokens=new Regex(@"/\*[\s\S]*?\*/|//[^\r\n]*|""(?:\\.|[^""\\])*""|[A-Za-z_]\w*|[^\s]",RegexOptions.CultureInvariant);
        internal static HashSet<string> Parse(string script)
        {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var recent=new Queue<string>();
            for(Match token=Tokens.Match(script??"");token.Success;token=token.NextMatch()) {
                string value=token.Value;
                if(value.StartsWith("//")||value.StartsWith("/*"))continue;
                recent.Enqueue(value);if(recent.Count>4)recent.Dequeue();
                if(recent.Count!=4 || recent.Peek()!="BankLoad")continue;
                var call=recent.ToArray();
                if(call[0]!="BankLoad" || call[1]!="(" || call[3]!=",")continue;
                string raw=call[2];
                if(raw.Length<3 || raw[0]!='"' || raw[raw.Length-1]!='"')continue;
                string name=raw.Substring(1,raw.Length-2);
                if(name.Length>128 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                    name.Contains("\\") || name.Contains("/") || name=="." || name=="..")continue;
                if(!CampaignBankNames.PossibleBlizzardOriginal(name+".SC2Bank"))names.Add(name);
            }
            return names;
        }
    }
    // Read-only scanning while a verified campaign map is actually open.
    // Ownership is registered only for two consecutive identical bank reads
    // AND an unambiguous campaign-specific bank filename. A coincidentally
    // modified Blizzard Bank or another campaign is never auto-claimed.
    public sealed class BankAutoConnect
    {
        sealed class Stamp
        {
            public string relative, path, linked, sha;
            public long bytes;
            public DateTime writeUtc;
        }
        readonly string storage, documents;
        string proofAccount,ownershipProof;
        internal static int ConnectAfterObservedSave(string storage,string documents,State state,
            Campaign item,HashSet<string> previousObserved,Func<bool> stillCurrent)
        {
            if(state==null || item==null || previousObserved==null || stillCurrent==null ||
                state.active!=item.id || state.versionKey!=item.versionKey || !stillCurrent() ||
                ExternalCampaigns.GameProcess(state.gameRoot)!=null)return 0;
            int connected=0;
            foreach(var row in CcmSaveArchive.Latest(storage,item,documents).Where(x=>
                x.observedDuringApplication)) {
                if(!stillCurrent() || ExternalCampaigns.GameProcess(state.gameRoot)!=null)break;
                // A newly captured Save, observed since this exact deployment,
                // proves its campaign/version/account/map independently of a
                // loose map retaining an OS file handle after compilation.
                CcmSaveArchive.ValidatedFile(storage,item,row,documents);
                string map="Maps\\"+row.map.Replace('/','\\')+".SC2Map";
                var engine=new BankAutoConnect(storage,documents);
                engine.ConfigureCampaignForMap(state,map);
                engine.proofAccount=row.account.Replace('/','\\')+"\\Banks\\";
                engine.ownershipProof="new-observed-save:"+row.sha256;
                Func<bool> verify=()=>stillCurrent() && ExternalCampaigns.GameProcess(state.gameRoot)==null;
                // With SC2 closed these independent stable reads do not need a
                // gameplay timer. Poll still verifies XML, hashes and ownership
                // immediately before registering; Bank contents are unchanged.
                if(!previousObserved.Contains(row.sha256))
                for(int scan=0;scan<4 && verify();scan++)
                    connected+=engine.Poll("post-save:"+row.sha256,item.id,true,
                        new[]{item.id},map,verify);
                var declarationProof=new Dictionary<string,string>(engine.declared,StringComparer.OrdinalIgnoreCase);
                connected+=BankPlacement.RefreshObservedCopies(storage,documents,state,item,row,
                    relative=> {
                        engine.ConfigureCampaignForMap(state,map);
                        string name=Path.GetFileNameWithoutExtension(relative),before,after;
                        return engine.IsDeclared(relative) && engine.Owner(relative)==item.id &&
                            declarationProof.TryGetValue(name,out before) &&
                            engine.declared.TryGetValue(name,out after) && before==after;
                    },verify);
            }
            return connected;
        }

        string declaredCampaign, declarationStamp;
        readonly Dictionary<string,string> declarationSources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        static string SourceStamp(string path) {var file=new FileInfo(path);return file.Exists?file.Length+"|"+file.LastWriteTimeUtc.Ticks:"missing";}
        readonly Dictionary<string,string> declared=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        static string ContainerPath(string path,string extension)
        {
            if(String.IsNullOrWhiteSpace(path))return null;
            path=path.Replace('/','\\');
            int member=path.IndexOf(extension+"\\",StringComparison.OrdinalIgnoreCase);
            if(member>=0)return path.Substring(0,member+extension.Length);
            return path.EndsWith(extension,StringComparison.OrdinalIgnoreCase)?path:null;
        }
        static bool DeclaredSourceForMap(string path,string confirmedMap)
        {
            string map=ContainerPath(path,".SC2Map");
            bool currentMap=map!=null && String.Equals(map,ContainerPath(confirmedMap,".SC2Map"),StringComparison.OrdinalIgnoreCase);
            bool mod=ContainerPath(path,".SC2Mod")!=null;
            // Loose containers are sometimes tracked member by member. In that
            // representation read only explicitly owned Galaxy members, never
            // unrelated files injected into the same directory.
            return (mod||currentMap) &&
                (path.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".galaxy",StringComparison.OrdinalIgnoreCase));
        }
        internal void ConfigureCampaign(State state)
        { ConfigureCampaignForMap(state,null); }
        internal void ConfigureCampaignForMap(State state,string confirmedMap)
        {
            if(state==null || String.IsNullOrWhiteSpace(state.active) ||
                String.IsNullOrWhiteSpace(state.versionKey) || String.IsNullOrWhiteSpace(state.gameRoot)) {
                declared.Clear();declarationSources.Clear();declaredCampaign=null;declarationStamp=null;return;
            }
            var selected=(state.files??new List<OwnedFile>()).Where(x=>x!=null &&
                !String.IsNullOrWhiteSpace(x.path) && DeclaredSourceForMap(x.path,confirmedMap))
                .OrderBy(x=>x.path,StringComparer.OrdinalIgnoreCase).ToArray();
            var stamp=new StringBuilder(state.active+"|"+state.versionKey+"|"+state.gameRoot);
            foreach(var item in selected) {
                string path=Data.Under(state.gameRoot,item.path);
                var info=new FileInfo(path);
                stamp.Append("|").Append(item.path).Append("|").Append(item.hash).Append("|")
                    .Append(info.Exists?info.Length:0).Append("|")
                    .Append(File.GetLastWriteTimeUtc(path).Ticks);
            }
            string identity=stamp.ToString();
            if(identity==declarationStamp && declarationSources.All(x=>SourceStamp(x.Key)==x.Value))return;
            declared.Clear();declarationSources.Clear();declaredCampaign=state.active;declarationStamp=identity;
            foreach(var item in selected) {
                string path=Data.Under(state.gameRoot,item.path);
                try {
                    for(string p=path;p!=null && p.Length>=state.gameRoot.Length;p=Path.GetDirectoryName(p))
                        if((Data.CheckedAttributes(p)&FileAttributes.ReparsePoint)!=0)
                            throw new IOException("연결된 모드 경로는 자동 뱅크 소유 근거에서 제외합니다.");
                    foreach(var script in StormMpq.ReadOnlyGalaxyScripts(path)) {
                        string source=Directory.Exists(path)?path+script.Key:path;
                        declarationSources[source]=SourceStamp(source);
                        string proof;
                        using(var sha=SHA256.Create())proof=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(script.Value))).Replace("-","").ToLowerInvariant();
                        foreach(string name in CampaignBankDeclarations.Parse(script.Value)) {
                            string known=CampaignBankNames.KnownOwner(name+".SC2Bank");
                            if(known!=null && known!=state.active)continue;
                            declared[name]=item.path+"|"+script.Key+"|"+proof;
                        }
                    }
                } catch(IOException) { } catch(UnauthorizedAccessException) { }
            }
        }
        bool IsDeclared(string relative)
        {
            return declaredCampaign!=null && CampaignBankNames.IsRootBank(relative) &&
                !CampaignBankNames.PossibleBlizzardOriginal(relative) &&
                declared.ContainsKey(Path.GetFileNameWithoutExtension(relative));
        }
        string Owner(string relative)
        {
            return CampaignBankNames.KnownOwner(relative) ?? (IsDeclared(relative)?declaredCampaign:null);
        }

        readonly Dictionary<string, Stamp> baseline =
            new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Stamp> candidate =
            new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Stamp> scanCache =
            new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Stamp> reviewBaseline =
            new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Stamp> reviewCandidate =
            new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        int scanNumber;
        string sessionIdentity, sessionCampaign, sessionMap;
        bool seeded;
        public int LastLinked { get; private set; }
        public int NeedsReview { get; private set; }
        public BankAutoConnect(string storage, string documents)
        {
            this.storage = storage; this.documents = documents;
        }
        // Must not retain pre-quarantine candidates when a Bank repair later
        // succeeds: those hashes are not evidence of CCM mission ownership.
        public void Suspend()
        {
            LastLinked=0;NeedsReview=0;
            seeded=false;baseline.Clear();candidate.Clear();
            scanCache.Clear();scanNumber=0;
            reviewBaseline.Clear();reviewCandidate.Clear();
            sessionIdentity=null;sessionCampaign=null;sessionMap=null;
        }
        static bool Same(Stamp a, Stamp b)
        {
            return a != null && b != null && a.bytes == b.bytes &&
                String.Equals(a.sha,b.sha,StringComparison.OrdinalIgnoreCase);
        }
        static bool SameReview(Stamp a,Stamp b)
        {
            return a!=null && b!=null && a.bytes==b.bytes &&
                a.writeUtc==b.writeUtc;
        }
        Dictionary<string, Stamp> CaptureUnknownForReview()
        {
            var output=new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
            foreach(var file in UnlinkedBanks.RootUnknownCandidates(storage,documents))
            {
                var info=new FileInfo(file.path);
                output.Add(file.relative,new Stamp {
                    relative=file.relative,path=file.path,
                    bytes=info.Length,writeUtc=info.LastWriteTimeUtc
                });
            }
            return output;
        }
        void ReseedReview(Dictionary<string,Stamp> current)
        {
            reviewBaseline.Clear();
            foreach(var pair in current)reviewBaseline.Add(pair.Key,pair.Value);
            reviewCandidate.Clear();
        }
        Dictionary<string, Stamp> Capture(string campaignId)
        {
            scanNumber++;
            var output = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in UnlinkedBanks.AutoLinkCandidates(
                storage, documents, campaignId, x=>IsDeclared(x) && declaredCampaign==campaignId))
            {
                if(proofAccount!=null && (!IsDeclared(entry.relative) ||
                    !entry.relative.StartsWith(proofAccount,StringComparison.OrdinalIgnoreCase)))continue;
                // Unknown, Blizzard and nested Arcade Banks are never auto-
                // claimed. Do not hash their private contents on every timer.
                string known=Owner(entry.relative);
                if(known!=campaignId ||
                    !CampaignBankNames.IsRootBank(entry.relative) ||
                    CampaignBankNames.PossibleBlizzardOriginal(entry.relative))
                    continue;
                try
                {
                    var info=new FileInfo(entry.path);
                    long size=info.Length;
                    DateTime written=info.LastWriteTimeUtc;
                    string hash;
                    Stamp cached;
                    if(scanNumber%20!=0 && scanCache.TryGetValue(entry.relative,out cached) &&
                        cached.bytes==size && cached.writeUtc==written &&
                        !String.IsNullOrWhiteSpace(cached.sha))
                        hash=cached.sha;
                    else
                    {
                        hash=Data.Hash(entry.path);
                        info.Refresh();
                        if(!info.Exists || info.Length!=size || info.LastWriteTimeUtc!=written ||
                            !String.Equals(Data.Hash(entry.path),hash,StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    output.Add(entry.relative,new Stamp { relative=entry.relative,
                        path=entry.path, linked=entry.campaignId, bytes=size,sha=hash,
                        writeUtc=written });
                }
                catch(IOException) { /* SC2 may still be writing; retry next poll. */ }
                catch(UnauthorizedAccessException) { /* Unknown file stays unclaimed. */ }
            }
            scanCache.Clear();
            foreach(var pair in output)scanCache.Add(pair.Key,pair.Value);
            return output;
        }
        // Return the number of new owner links; changes to existing live bank
        // bytes are never copied, moved or rolled back.
        public int Poll(string processIdentity, string campaignId, bool confirmedMission,
            IEnumerable<string> allowedCampaigns, string confirmedMapPath=null,
            Func<bool> verifyMapStillActive=null)
        {
            LastLinked = 0; NeedsReview = 0;
            bool installed=allowedCampaigns!=null &&
                allowedCampaigns.Contains(campaignId,StringComparer.Ordinal) &&
                !String.IsNullOrWhiteSpace(campaignId);
            bool active = confirmedMission && !String.IsNullOrWhiteSpace(processIdentity) &&
                installed &&
                (verifyMapStillActive==null || !String.IsNullOrWhiteSpace(confirmedMapPath));
            // Idle/menu/unknown-map heartbeats are memory-only. Do not even
            // inspect preferences, pending markers or the Documents\Banks tree.
            if (!active)
            {
                Suspend();
                return 0;
            }
            if(BankPlacement.HasPending(storage))
            {
                Suspend();
                return 0;
            }
            if (!BankAutoLinkOptions.Enabled(storage))
            {
                Suspend();
                return 0;
            }
            Dictionary<string,Stamp> now = Capture(campaignId);
            var unknown=CaptureUnknownForReview();
            // A deliberate "previous II&II progress" choice allows existing
            // TNTTrialII* Banks to be linked only AFTER the real II&II mission
            // is repeatedly confirmed. Unchanged old Banks are not linked by
            // the generic new/modified-only behavior.
            bool previousTwoAndTwo = active && campaignId=="two-and-two" &&
                TwoAndTwoApplyOptions.Load(storage).appliedMode==TwoAndTwoApplyMode.Resume;
            if (!seeded || !String.Equals(sessionIdentity,processIdentity,StringComparison.Ordinal) ||
                !String.Equals(sessionCampaign,campaignId,StringComparison.Ordinal) ||
                !String.Equals(sessionMap,confirmedMapPath,StringComparison.OrdinalIgnoreCase))
            {
                ReseedReview(unknown);
                // When the UI opens during gameplay there is no reliable
                // pre-mission baseline: do NOT claim pre-existing Banks.
                if (!seeded) { baseline.Clear(); foreach(var p in now) baseline.Add(p.Key,p.Value); }
                seeded = true; candidate.Clear();
                sessionIdentity = processIdentity; sessionCampaign = campaignId;
                sessionMap = confirmedMapPath;
                return 0;
            }
            foreach(var pair in unknown)
            {
                Stamp original;
                if(reviewBaseline.TryGetValue(pair.Key,out original) &&
                    SameReview(original,pair.Value))continue;
                Stamp previous;
                if(!reviewCandidate.TryGetValue(pair.Key,out previous) ||
                    !SameReview(previous,pair.Value))
                {
                    reviewCandidate[pair.Key]=pair.Value;
                    continue;
                }
                // Two stable scans in the SAME verified map. Candidate only;
                // do not write an owner link for unknown filenames.
                NeedsReview++;
                reviewBaseline[pair.Key]=pair.Value;
                reviewCandidate.Remove(pair.Key);
            }
            foreach(var key in reviewCandidate.Keys.ToArray())
                if(!unknown.ContainsKey(key))reviewCandidate.Remove(key);
            bool finalMissionChecked=false;
            foreach(var pair in now)
            {
                var current = pair.Value;
                Stamp original;
                bool sameAsBaseline=baseline.TryGetValue(pair.Key,out original) &&
                    Same(original,current);
                // New II&II only links Banks created/changed during that map.
                // Resume mode may also link verified, unchanged pre-existing
                // TNTTrialII* Banks after two stable mission observations.
                if (sameAsBaseline && !previousTwoAndTwo && !(IsDeclared(current.relative) && declaredCampaign==campaignId)) continue;
                if (current.linked != null) continue;
                if (CampaignBankNames.PossibleBlizzardOriginal(current.relative)) continue;
                string known = Owner(current.relative);
                if (known != campaignId || !CampaignBankNames.IsRootBank(current.relative))
                {
                    NeedsReview++;
                    continue;
                }
                // A filename prefix alone is never enough to claim a historic
                // II&II save. After confirmed game entry, require parseable
                // SC2Bank XML and pin the logical progression digest alongside
                // the original byte-exact SHA in the ownership evidence.
                string verifiedLogical=null;
                if(campaignId=="two-and-two" || IsDeclared(current.relative))
                {
                    verifiedLogical=BankLogicalDigest.TryCompute(current.path);
                    if(String.IsNullOrWhiteSpace(verifiedLogical))
                    {
                        NeedsReview++;
                        continue;
                    }
                }
                Stamp prior;
                if (!candidate.TryGetValue(pair.Key,out prior) || !Same(prior,current))
                {
                    candidate[pair.Key]=current;
                    continue;
                }
                // A standalone mission can begin between the initial SC2-map
                // probe and this write. Revalidate the exact map and process
                // just before the first candidate is published. A failed or
                // inconclusive recheck NEVER claims the Bank.
                if(!finalMissionChecked && verifyMapStillActive!=null)
                {
                    if(!verifyMapStillActive())
                    {
                        baseline.Clear();
                        foreach(var fresh in now)baseline.Add(fresh.Key,fresh.Value);
                        candidate.Clear(); sessionIdentity=null; sessionCampaign=null; sessionMap=null;
                        return 0;
                    }
                    finalMissionChecked=true;
                }
                // An additional stable scan, immediately before linking.
                try
                {
                    if (!File.Exists(current.path) || new FileInfo(current.path).Length != current.bytes ||
                        !String.Equals(Data.Hash(current.path),current.sha,StringComparison.OrdinalIgnoreCase))
                        continue;
                    string record=Data.Under(storage,"bank-auto-link-evidence.json");
                    MoveJournalWriter.JournalProof evidenceProof;
                    var evidence=Library.ReadBoundJson<List<BankAutoLinkEvidence>>(record,64L*1024*1024,out evidenceProof)
                        ??new List<BankAutoLinkEvidence>();
                    evidence.Add(new BankAutoLinkEvidence { relative=current.relative,
                        campaignId=campaignId, sha256=current.sha,
                        changedAs=original==null?"created":
                            sameAsBaseline && previousTwoAndTwo?"confirmed-previous-iiandii":
                            sameAsBaseline && IsDeclared(current.relative)?
                                (ownershipProof==null?"confirmed-code-declared":"confirmed-code-and-observed-save"):
                            "modified",
                        observedUtc=DateTime.UtcNow.ToString("o"),
                        confirmedMap=confirmedMapPath,
                        ownershipProof=ownershipProof,
                        declarationSource=IsDeclared(current.relative)?declared[Path.GetFileNameWithoutExtension(current.relative)]:null,
                        logicalSha256=verifiedLogical });
                    Library.RequireOptionalStateProof(record,evidenceProof);
                    UnlinkedBanks.Connect(storage,documents,new[] {current.relative},
                        campaignId,allowedCampaigns);
                    LastLinked++;
                    baseline[pair.Key]=current;
                    candidate.Remove(pair.Key);
                    // Ownership is already committed. Never undo an approved
                    // owner merely because the auxiliary evidence changed.
                    try{Library.WriteBoundJson(record,evidence,evidenceProof);}
                    catch(Exception error)
                    {
                        if(!(error is IOException)&&!(error is UnauthorizedAccessException)&&
                            !(error is InvalidDataException)&&!(error is InvalidOperationException))throw;
                        System.Diagnostics.Trace.WriteLine("Bank auto-link committed; evidence preserved: "+error.GetType().Name);
                    }
                }
                catch(IOException) { /* No link if unstable. */ }
                catch(UnauthorizedAccessException) { /* No link if inaccessible. */ }
                catch(InvalidOperationException) { /* Another owner/parallel link won. */ }
            }
            foreach(string key in candidate.Keys.ToArray())
                if (!now.ContainsKey(key)) candidate.Remove(key);
            return LastLinked;
        }
    }
}
