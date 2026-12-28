using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace CampaignHangar
{
    // Evidence-based, read-only preflight. A running SC2 process alone is NOT
    // evidence of gameplay. Only a map/mod from the active CCM, actually held
    // by SC2_x64.exe from this game installation, confirms the active session.
    // An inconclusive probe does not become a blanket block; the existing
    // per-file CheckLocks and transaction recovery still protect the files.
    internal static class CampaignMissionGuard
    {
        internal sealed class ActiveMissionException : InvalidOperationException
        {
            internal ActiveMissionException(string reason) : base(reason) { }
        }
        // Loose SC2 maps can stop holding map files while real gameplay remains.
        // Mod-only evidence is ambiguous: it may also persist at the main menu.
        internal sealed class AmbiguousMissionException : InvalidOperationException
        {
            internal AmbiguousMissionException(string reason) : base(reason) { }
        }
        internal sealed class Evidence
        {
            internal string relativePath;
            internal int processId;
        }

        internal static void RefuseIfConfirmed(State state, bool menuConfirmed=false)
        {
            Evidence evidence=null;
            Evidence uncertain=null;
            try
            {
                // A CCM mod may stay loaded in the main menu or Arcade.
                // Only a map held by the *active* CCM is mission evidence.
                evidence=DetectCcmMap(state);
                if(evidence==null && !menuConfirmed) uncertain=Detect(state);
            }
            catch(IOException e) { Console.Error.WriteLine("CCM mission probe inconclusive (IO): "+e.Message); }
            catch(UnauthorizedAccessException e) { Console.Error.WriteLine("CCM mission probe inconclusive (access): "+e.Message); }
            catch(System.ComponentModel.Win32Exception e) { Console.Error.WriteLine("CCM mission probe inconclusive (process): "+e.Message); }
            catch(InvalidOperationException e) { Console.Error.WriteLine("CCM mission probe inconclusive (state): "+e.Message); }
            catch(ArgumentException e) { Console.Error.WriteLine("CCM mission probe inconclusive (path): "+e.Message); }
            ThrowIfConfirmed(evidence);
            string warning=AmbiguousMissionRefusal(uncertain);
            if(warning!=null)throw new AmbiguousMissionException(warning);
        }
        internal static string AmbiguousMissionRefusal(Evidence evidence)
        {
            if(evidence==null || IsCampaignMapPath(evidence.relativePath) ||
                String.IsNullOrWhiteSpace(evidence.relativePath) ||
                evidence.relativePath.IndexOf(".SC2Mod",StringComparison.OrdinalIgnoreCase)<0)
                return null;
            return
                "스타크래프트 II에서 현재 캠페인의 모드 파일을 사용 중입니다.\n" +
                "실제 임무 진행 중에는 캠페인을 전환할 수 없습니다.\n\n" +
                "일부 캠페인은 임무 중에도 맵 파일 잠금이 표시되지 않아 " +
                "메인 메뉴와 임무 화면을 자동으로 구별할 수 없습니다.\n" +
                "임무 진행 중이면 전환을 취소하세요. " +
                "캠페인 선택 화면으로 나왔음을 직접 확인한 경우에만 계속 적용할 수 있습니다.\n\n" +
                "확인 전에는 기존 캠페인·Bank·세이브를 변경하지 않습니다.";
        }
        internal static void ThrowIfConfirmed(Evidence evidence)
        {
            string reason=ConfirmedMissionRefusal(evidence);
            if(reason!=null)throw new ActiveMissionException(reason);
        }
        internal static string ConfirmedMissionRefusal(Evidence evidence)
        {
            // A retained SC2Mod file handle does not prove that the map is
            // being played. Unknown evidence is not a reason to block.
            if(evidence==null || !IsCampaignMapPath(evidence.relativePath))
                return null;
            return
                "스타크래프트 II에서 현재 캠페인의 임무 파일을 실제로 사용 중입니다.\n" +
                "캠페인 전환을 취소했습니다. 임무를 종료하고 스타2 메인 메뉴로 돌아온 뒤 다시 시도해 주세요.\n" +
                "사용 중인 맵: " + evidence.relativePath;
        }

        internal static Evidence Detect(State state)
        {
            return DetectContent(state, false);
        }
        // Ownership linking has a stricter gate than playtime or deployment
        // locks. Loaded CCM mods may remain open while an unrelated Arcade,
        // co-op or standalone map is running. Only a CCM map handle counts.
        internal static Evidence DetectCcmMap(State state)
        {
            return DetectContent(state, true);
        }
        internal static bool IsCampaignMapPath(string path)
        {
            return !String.IsNullOrWhiteSpace(path) &&
                path.StartsWith(@"Maps\Campaign\", StringComparison.OrdinalIgnoreCase) &&
                (path.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) ||
                 path.IndexOf(".SC2Map\\", StringComparison.OrdinalIgnoreCase) >= 0);
        }
        static Evidence DetectContent(State state, bool mapOnly)
        {
            if (state == null || String.IsNullOrWhiteSpace(state.active) ||
                String.IsNullOrWhiteSpace(state.gameRoot) || state.files == null)
                return null;
            var sc2Ids = RunningGamePids(state.gameRoot);
            if (sc2Ids.Count == 0) return null;

            foreach (var candidate in ActiveContentFiles(state, mapOnly))
            {
                if (mapOnly && !IsCampaignMapPath(candidate.Key)) continue;
                // Opening for read with *exclusive sharing* does not change the
                // file. Check who owns the lock before calling it gameplay.
                if (!IsInUse(candidate.Value)) continue;
                foreach (int ownerPid in OwnersOf(candidate.Value))
                    if (sc2Ids.Contains(ownerPid))
                        return new Evidence {
                            relativePath = candidate.Key,
                            processId = ownerPid
                        };
            }
            return null;
        }

        // Activity observation is not a transition safety preflight. Positive
        // evidence is revalidated each tick; an inconclusive scan is throttled.
        // Never cache a positive owner result, or count time during a cooldown.
        internal sealed class ActivityProbe
        {
            string selection;
            Evidence previous;
            double nextScan;
            internal Evidence Observe(State state, double now)
            {
                string key=state==null ? null : state.gameRoot+"|"+state.active+"|"+state.versionKey+
                    "|"+String.Join("\n",(state.files==null ? new string[0] : state.files.Where(x=>x!=null).Select(x=>x.path)));
                if(!String.Equals(key,selection,StringComparison.Ordinal)) {
                    selection=key;previous=null;nextScan=0;
                }
                Evidence fresh=Revalidate(state,previous);
                if(fresh!=null && IsCampaignMapPath(fresh.relativePath))return previous=fresh;
                if(now<nextScan)return previous=fresh;
                nextScan=now+30.0;
                // A single map-first pass replaces the two overlapping full
                // map/mod scans previously made by every ten-second heartbeat.
                previous=DetectCcmMap(state) ?? fresh ?? DetectMods(state);
                return previous;
            }
        }
        static Evidence DetectMods(State state)
        {
            if(state==null || String.IsNullOrWhiteSpace(state.active) || state.files==null ||
                String.IsNullOrWhiteSpace(state.gameRoot))return null;
            var pids=RunningGamePids(state.gameRoot);
            if(pids.Count==0)return null;
            foreach(var candidate in ActiveContentFiles(state,false,true)) {
                if(IsCampaignMapPath(candidate.Key))continue;
                var proof=ProbeCandidate(candidate.Key,candidate.Value,pids);
                if(proof!=null)return proof;
            }
            return null;
        }
        internal static Evidence Revalidate(State state,Evidence previous)
        {
            if(previous==null || state==null || state.files==null ||
                String.IsNullOrWhiteSpace(state.active) || String.IsNullOrWhiteSpace(state.gameRoot))return null;
            string relative=previous.relativePath;
            if(!state.files.Any(x=>x!=null && IsContent(x.path) &&
                (String.Equals(x.path,relative,StringComparison.OrdinalIgnoreCase) ||
                 (IsContainer(x.path) && relative!=null && relative.StartsWith(x.path+"\\",StringComparison.OrdinalIgnoreCase)))))return null;
            return ProbeCandidate(relative,Library.Target(state.gameRoot,relative),RunningGamePids(state.gameRoot));
        }
        static Evidence ProbeCandidate(string relative,string path,HashSet<int> pids)
        {
            if(pids.Count==0 || !IsInUse(path))return null;
            foreach(int pid in OwnersOf(path))if(pids.Contains(pid))
                return new Evidence { relativePath=relative,processId=pid };
            return null;
        }

        // For externally connected map launches, only an explicitly configured
        // map actually opened by this SC2 process is evidence. Do not attribute
        // an unrelated currently installed CCM's mod locks to the external ID.
        internal static Evidence DetectExternalMaps(string gameRoot,
            IEnumerable<string> configuredMaps)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || configuredMaps == null)
                return null;
            var sc2Ids = RunningGamePids(gameRoot);
            if (sc2Ids.Count == 0) return null;
            string root = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string map in configuredMaps)
            {
                if (String.IsNullOrWhiteSpace(map)) continue;
                string full;
                try { full = Path.GetFullPath(map); }
                catch (ArgumentException) { continue; }
                catch (NotSupportedException) { continue; }
                if (!full.StartsWith(root + "Maps\\", StringComparison.OrdinalIgnoreCase) ||
                    !full.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase))
                    continue;
                IEnumerable<string> files = File.Exists(Data.IoPath(full))
                    ? new[] { full } :
                    Directory.Exists(Data.IoPath(full))
                        ? Data.FilesRecursively(full, "*") : Enumerable.Empty<string>();
                foreach (string file in files)
                {
                    if (!seen.Add(file) || !IsInUse(file)) continue;
                    foreach (int ownerPid in OwnersOf(file))
                        if (sc2Ids.Contains(ownerPid))
                            return new Evidence {
                                relativePath = file.Substring(root.Length),
                                processId = ownerPid
                            };
                }
            }
            return null;
        }

        static HashSet<int> RunningGamePids(string gameRoot)
        {
            var found = new HashSet<int>();
            string prefix = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
            foreach (var process in Process.GetProcessesByName("SC2_x64"))
            {
                using (process)
                {
                    try
                    {
                        // Do not misidentify an unrelated same-named process.
                        string executable = Path.GetFullPath(process.MainModule.FileName);
                        if (executable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            found.Add(process.Id);
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            return found;
        }

        static IEnumerable<KeyValuePair<string, string>> ActiveContentFiles(State state, bool mapOnly=false, bool modsOnly=false)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Packed maps/mods first; loose SC2 container members after them.
            var entries = state.files.Where(f => f != null && IsContent(f.path) && (!mapOnly || IsCampaignMapPath(f.path)) && (!modsOnly || !IsCampaignMapPath(f.path)))
                .OrderBy(f => IsContainer(f.path) ? 0 : 1);
            foreach (var entry in entries)
            {
                string target = Library.Target(state.gameRoot, entry.path);
                if (File.Exists(Data.IoPath(target)))
                {
                    if (seen.Add(target))
                        yield return new KeyValuePair<string, string>(entry.path, target);
                }
                else if (IsContainer(entry.path) && Directory.Exists(Data.IoPath(target)))
                {
                    // Some SC2 campaigns ship loose .SC2Map/.SC2Mod directories.
                    foreach (string file in Data.FilesRecursively(target, "*"))
                        if (seen.Add(file))
                            yield return new KeyValuePair<string, string>(
                                entry.path + "\\" + file.Substring(target.TrimEnd('\\').Length + 1),
                                file);
                }
            }
        }

        static bool IsContainer(string path)
        {
            return path != null && (path.EndsWith(".SC2Map", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".SC2Mod", StringComparison.OrdinalIgnoreCase));
        }

        static bool IsContent(string path)
        {
            return IsContainer(path) || (path != null &&
                (path.IndexOf(".SC2Map\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 path.IndexOf(".SC2Mod\\", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        static bool IsInUse(string path)
        {
            try
            {
                using (File.Open(Data.IoPath(path), FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        // Restart Manager is query-only here. Never call RmShutdown/RmRestart.
        // Failure to identify the owner means "unknown", NOT "mission active".
        static IEnumerable<int> OwnersOf(string path)
        {
            uint session;
            var pids = new List<int>();
            var key = new StringBuilder(33);
            try
            {
                if (RmStartSession(out session, 0, key) != 0) return pids;
            }
            catch (DllNotFoundException) { return pids; }
            catch (EntryPointNotFoundException) { return pids; }

            try
            {
                string[] files = { Data.DisplayPath(Data.IoPath(path)) };
                if (RmRegisterResources(session, 1, files, 0, IntPtr.Zero, 0, null) != 0)
                    return pids;
                uint needed = 0, count = 0, reasons = 0;
                RM_PROCESS_INFO[] infos = null;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    int result = RmGetList(session, out needed, ref count, infos, ref reasons);
                    if (result == 0)
                    {
                        if (infos != null)
                            for (int i = 0; i < count; i++) pids.Add(infos[i].Process.dwProcessId);
                        return pids;
                    }
                    if (result != 234 || needed == 0 || needed > 256) return pids;
                    infos = new RM_PROCESS_INFO[needed];
                    count = needed;
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally { RmEndSession(session); }
            return pids;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS
        {
            internal int dwProcessId;
            internal System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            internal RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            internal string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            internal string strServiceShortName;
            internal uint ApplicationType;
            internal uint AppStatus;
            internal uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)]
            internal bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint session, int flags, StringBuilder key);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint session, uint fileCount,
            [In] string[] filenames, uint processCount, IntPtr processes,
            uint serviceCount, [In] string[] services);

        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint session, out uint needed, ref uint count,
            [In, Out] RM_PROCESS_INFO[] infos, ref uint rebootReasons);

        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint session);
    }
}
