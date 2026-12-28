using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CampaignHangar
{
    internal sealed class CcmMissionTelemetrySnapshot
    {
        internal string DocumentsRoot;
        internal long CapturedUtcTicks;
        internal Dictionary<string,string> Files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class CcmMissionTelemetryEvidence
    {
        internal string MissionId,MapPath,StatsPath,StoryDebugPath,StatsSha256,StoryDebugSha256;
        internal int DifficultyValue,MissionTimeSeconds,Victory;
        internal CcmDifficulty Difficulty;
        internal bool IdentityVerified,DifficultyVerified;
        internal string FailureReason = null;
    }

    // Read-only, post-request game telemetry. A HUD, requested map, launch
    // argument or Save filename is never copied into an observed result.
    // StoryModeDebug RLO enter may identify the current mission; CampaignStats
    // adds runtime and a raw difficulty integer whose label mapping is unverified.
    internal static class CcmMissionTelemetry
    {
        const int MaxDirectories=768;
        const int MaxFileBytes=1024*1024;

        static string UserLogsPath(string documentsRoot)
        {
            string direct=Path.Combine(documentsRoot,"UserLogs");
            if(Directory.Exists(direct))return direct;
            return Path.Combine(documentsRoot,"StarCraft II","UserLogs");
        }

        sealed class FileSample
        {
            internal string Text,Sha256,Fingerprint;
            internal long Length,LastWriteUtcTicks;
        }

        internal static CcmDifficulty UnverifiedDifficultyFromEngineValue(int value)
        {
            // CampaignStats exposes an integer, but the mapping to the four
            // campaign labels has not been validated against a controlled
            // live mission. Preserve the raw value; never infer a label.
            return CcmDifficulty.Unspecified;
        }

        static bool TryReadStable(string path,out FileSample sample)
        {
            sample=null;
            try
            {
                CcmSaveArchive.NoLinks(path);
                var before=new FileInfo(path);
                if(!before.Exists||before.Length<=0||before.Length>MaxFileBytes)return false;
                byte[] bytes;
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,
                    FileShare.ReadWrite|FileShare.Delete))
                {
                    if(input.Length<=0||input.Length>MaxFileBytes)return false;
                    bytes=new byte[(int)input.Length];
                    int offset=0;
                    while(offset<bytes.Length)
                    {
                        int read=input.Read(bytes,offset,bytes.Length-offset);
                        if(read<=0)return false;
                        offset+=read;
                    }
                }
                var after=new FileInfo(path);
                if(!after.Exists||after.Length!=before.Length||
                    after.LastWriteTimeUtc.Ticks!=before.LastWriteTimeUtc.Ticks)return false;
                string hash;
                using(var sha=SHA256.Create())
                    hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
                long ticks=after.LastWriteTimeUtc.Ticks;
                sample=new FileSample {
                    Text=Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'),
                    Sha256=hash,Length=bytes.LongLength,LastWriteUtcTicks=ticks,
                    Fingerprint=bytes.LongLength+"|"+ticks+"|"+hash
                };
                return true;
            }
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
            catch(ArgumentException){return false;}
        }

        internal static CcmMissionTelemetrySnapshot CaptureBaseline(string documentsRoot)
        {
            if(String.IsNullOrWhiteSpace(documentsRoot))return null;
            string root=Path.GetFullPath(documentsRoot).TrimEnd('\\','/');
            string logs=UserLogsPath(root);
            var snapshot=new CcmMissionTelemetrySnapshot {
                DocumentsRoot=root,CapturedUtcTicks=DateTime.UtcNow.Ticks
            };
            if(!Directory.Exists(logs))return snapshot;
            CcmSaveArchive.NoLinks(logs);
            string[] directories=Directory.GetDirectories(logs);
            if(directories.Length>MaxDirectories)
                throw new IOException("스타2 임무 로그 폴더가 예상보다 많아 안전한 기준 스냅샷을 만들지 않았습니다.");
            foreach(string directory in directories)
            {
                CcmSaveArchive.NoLinks(directory);
                foreach(string name in new[]{"CampaignStats.txt","StoryModeDebug.txt"})
                {
                    string file=Path.Combine(directory,name);
                    if(!File.Exists(file))continue;
                    FileSample sample;
                    if(TryReadStable(file,out sample))
                        snapshot.Files[Path.GetFullPath(file)]=sample.Fingerprint;
                }
            }
            return snapshot;
        }

        static bool TryField(string[] lines,string key,out string value)
        {
            value=null;
            var found=lines.Where(line=>{
                int comma=line.IndexOf(',');
                return comma>0&&String.Equals(line.Substring(0,comma).Trim(),key,
                    StringComparison.OrdinalIgnoreCase);
            }).ToArray();
            if(found.Length!=1)return false;
            int split=found[0].IndexOf(',');
            value=found[0].Substring(split+1).Trim();
            return value.Length>0;
        }

        static string MapId(string path)
        {
            if(String.IsNullOrWhiteSpace(path))return null;
            string normalized=path.Replace('/','\\');
            string name=Path.GetFileNameWithoutExtension(normalized);
            return Regex.IsMatch(name??"",@"\A[A-Za-z0-9_]+\z")?name:null;
        }

        static string ManifestMap(string missionId,string[] campaignMapPaths)
        {
            if(String.IsNullOrWhiteSpace(missionId)||campaignMapPaths==null)return null;
            var matches=campaignMapPaths.Where(path=>
                String.Equals(MapId(path),missionId,StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length==1?matches[0]:null;
        }

        static string[] StoryMissionIds(string text)
        {
            if(String.IsNullOrEmpty(text))return new string[0];
            // RLO next mission describes a future destination, not the
            // mission currently being played. Only RLO enter is a current
            // mission witness; when the append-only log contains several,
            // the last entry is the latest transition after the request.
            var matches=Regex.Matches(text,
                @"(?im)^\s*RLO\s+enter=([A-Za-z0-9_]+)\s+fresh=[01]\s*$");
            return matches.Count==0?new string[0]:
                new[]{matches[matches.Count-1].Groups[1].Value};
        }

        internal static CcmMissionTelemetryEvidence Observe(
            CcmMissionTelemetrySnapshot baseline,long requestUtcTicks,
            string expectedFamily,CcmDifficulty requestedDifficulty,
            string expectedMap,string[] campaignMapPaths,out string reason)
        {
            reason="게임에서 요청 이후 갱신된 CampaignStats 임무 증거를 아직 확인하지 못했습니다.";
            if(baseline==null||String.IsNullOrWhiteSpace(baseline.DocumentsRoot)||
                requestUtcTicks<=0||requestUtcTicks<baseline.CapturedUtcTicks- TimeSpan.FromMinutes(2).Ticks||
                String.IsNullOrWhiteSpace(expectedFamily)||campaignMapPaths==null||campaignMapPaths.Length==0)
            {
                reason="임무 텔레메트리 기준 시점·캠페인 매니페스트가 없습니다.";
                return null;
            }
            string logs=UserLogsPath(baseline.DocumentsRoot);
            if(!Directory.Exists(logs))
            {reason="현재 StarCraft II Documents에 UserLogs 폴더가 없습니다.";return null;}
            CcmSaveArchive.NoLinks(logs);
            string[] directories=Directory.GetDirectories(logs);
            if(directories.Length>MaxDirectories)
            {reason="임무 로그 폴더 수가 제한을 초과했습니다.";return null;}
            string expectedId=MapId(expectedMap);
            var candidates=new List<CcmMissionTelemetryEvidence>();
            var storyCandidates=new List<CcmMissionTelemetryEvidence>();
            foreach(string directory in directories)
            {
                CcmSaveArchive.NoLinks(directory);
                string storyPath=Path.Combine(directory,"StoryModeDebug.txt");
                FileSample story;
                string storyHash=null;
                string[] storyIds=new string[0];
                if(TryReadStable(storyPath,out story))
                {
                    storyHash=story.Sha256;
                    if(story.LastWriteUtcTicks>requestUtcTicks)
                    {
                        string storyCanonical=Path.GetFullPath(storyPath),storyPrevious;
                        bool storyChanged=!baseline.Files.TryGetValue(storyCanonical,out storyPrevious)||
                            !String.Equals(storyPrevious,story.Fingerprint,StringComparison.OrdinalIgnoreCase);
                        if(storyChanged)
                        {
                            storyIds=StoryMissionIds(story.Text);
                            if(storyIds.Length==1)
                            {
                                string map=ManifestMap(storyIds[0],campaignMapPaths);
                                if(map!=null&&(expectedId==null||String.Equals(expectedId,storyIds[0],
                                    StringComparison.OrdinalIgnoreCase)))
                                    storyCandidates.Add(new CcmMissionTelemetryEvidence {
                                        MissionId=storyIds[0],MapPath=map,StoryDebugPath=storyPath,
                                        StoryDebugSha256=story.Sha256,IdentityVerified=true,
                                        DifficultyVerified=false,Difficulty=CcmDifficulty.Unspecified,
                                        DifficultyValue=-1
                                    });
                            }
                        }
                    }
                }
                string statsPath=Path.Combine(directory,"CampaignStats.txt");
                FileSample stats;
                if(!TryReadStable(statsPath,out stats)||stats.LastWriteUtcTicks<=requestUtcTicks)
                    continue;
                string canonical=Path.GetFullPath(statsPath),previous;
                if(baseline.Files.TryGetValue(canonical,out previous)&&
                    String.Equals(previous,stats.Fingerprint,StringComparison.OrdinalIgnoreCase))
                    continue;
                string[] lines=stats.Text.Replace("\r","").Split('\n');
                string idText,timeText,difficultyText,victoryText;
                int missionTime,difficultyValue,victory;
                if(!TryField(lines,"ID",out idText)||
                    !TryField(lines,"MissionTime",out timeText)||
                    !TryField(lines,"Difficulty",out difficultyText)||
                    !Int32.TryParse(timeText,out missionTime)||missionTime<=0||missionTime>86400||
                    !Int32.TryParse(difficultyText,out difficultyValue)||
                    difficultyValue<0||difficultyValue>255)
                    continue;
                if(!TryField(lines,"Victory",out victoryText)||
                    !Int32.TryParse(victoryText,out victory)||(victory!=0&&victory!=1))
                    continue;
                if(!Regex.IsMatch(idText,@"\A[A-Za-z0-9_]+\z"))continue;
                string manifestMap=ManifestMap(idText,campaignMapPaths);
                if(manifestMap==null)continue;
                if(expectedId!=null&&!String.Equals(expectedId,idText,
                    StringComparison.OrdinalIgnoreCase))continue;

                // If the changed story log emits a mission transition, a
                // contradictory or ambiguous ID is a hard refusal.
                if(story!=null&&story.LastWriteUtcTicks>requestUtcTicks&&
                    (storyIds.Length>1||storyIds.Length==1&&
                        !String.Equals(storyIds[0],idText,StringComparison.OrdinalIgnoreCase)))
                    continue;
                candidates.Add(new CcmMissionTelemetryEvidence {
                    MissionId=idText,MapPath=manifestMap,StatsPath=statsPath,
                    StoryDebugPath=storyHash!=null?storyPath:null,
                    StatsSha256=stats.Sha256,StoryDebugSha256=storyHash,
                    DifficultyValue=difficultyValue,Difficulty=CcmDifficulty.Unspecified,
                    MissionTimeSeconds=missionTime,Victory=victory,
                    IdentityVerified=true,
                    DifficultyVerified=false
                });
            }
            if(storyCandidates.Count>1)
            {
                reason="요청 이후 여러 StoryModeDebug 임무 ID가 변경되어 어느 임무인지 구분할 수 없습니다.";
                return null;
            }
            if(candidates.Count==1&&storyCandidates.Count==1&&
                !String.Equals(candidates[0].MissionId,storyCandidates[0].MissionId,
                    StringComparison.OrdinalIgnoreCase))
            {
                reason="CampaignStats와 StoryModeDebug의 실제 임무 ID가 서로 달라 검증을 거부했습니다.";
                return null;
            }
            if(candidates.Count==0&&storyCandidates.Count==1)
            {
                reason="실제 StoryModeDebug의 임무 ID와 캠페인 맵 매니페스트를 확인했습니다. CampaignStats 난이도 기록은 아직 갱신되지 않았습니다.";
                return storyCandidates[0];
            }
            if(candidates.Count!=1)
            {
                reason=candidates.Count==0?
                    "요청 이후 변경된 임무 통계가 없거나 캠페인 매니페스트와 일치하지 않습니다.":
                    "요청 이후 여러 임무 통계가 변경되어 어느 게임 결과인지 구분할 수 없습니다.";
                return null;
            }
            var evidence=candidates[0];
            if(storyCandidates.Count==1)
            {
                evidence.StoryDebugPath=storyCandidates[0].StoryDebugPath;
                evidence.StoryDebugSha256=storyCandidates[0].StoryDebugSha256;
            }
            reason="실제 CampaignStats 임무 ID·임무 시간·난이도 원시 값 확인. 난이도 숫자와 표시 난이도의 대응은 미검증입니다.";
            return evidence;
        }

    }
}
