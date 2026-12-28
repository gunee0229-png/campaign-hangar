using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace CampaignHangar
{
    // A process identity is not an authentication receipt. No command line,
    // credentials, cookies or session artifacts are inspected here.
    // One launch runs at a time. Count only active work against timeouts;
    // waiting for the player to return must not consume the launch deadline.
    internal static class CcmForegroundPause
    {
        static readonly object sync=new object();
        static readonly Stopwatch paused=new Stopwatch();
        static int count;
        internal static Action CurrentRequest;
        internal static bool Waiting {get {lock(sync)return count>0;}}
        internal static long PausedMilliseconds {get {lock(sync)return paused.ElapsedMilliseconds;}}
        sealed class Lease:IDisposable
        {
            bool disposed;
            public void Dispose(){lock(sync){if(disposed)return;disposed=true;if(--count==0)paused.Stop();}}
        }
        internal static IDisposable Enter(){lock(sync){if(count++==0)paused.Start();return new Lease();}}
        // Keep one lease over successive observations, including time between
        // timer ticks. A blocked window is waiting for the player, not a game
        // response timeout; rendering an accessible unknown menu is not paused.
        internal sealed class WaitLease : IDisposable
        {
            IDisposable lease;
            internal void Update(bool blocked)
            {
                if(blocked){if(lease==null)lease=Enter();}
                else Dispose();
            }
            public void Dispose(){var old=lease;lease=null;if(old!=null)old.Dispose();}
        }

        internal static async Task<bool> WaitAsync(Func<bool> sameSession,Func<bool> ready,
            Action verify,System.Threading.CancellationToken token)
        {
            verify=verify??CurrentRequest;
            IDisposable lease=null;
            try
            {
                while(true)
                {
                    token.ThrowIfCancellationRequested();if(verify!=null)verify();
                    if(!sameSession())throw new IOException("SC2 실행 창이 바뀌어 자동 입력을 중단했습니다.");
                    if(ready())return lease!=null;
                    if(lease==null)lease=Enter();
                    await Task.Delay(200);
                }
            }
            finally {if(lease!=null)lease.Dispose();}
        }
    }
    internal sealed class CcmActiveClock
    {
        readonly Stopwatch timer=Stopwatch.StartNew();
        readonly long pausedAtStart=CcmForegroundPause.PausedMilliseconds;
        internal static CcmActiveClock StartNew(){return new CcmActiveClock();}
        internal long ElapsedMilliseconds {get {return Math.Max(0,timer.ElapsedMilliseconds-(CcmForegroundPause.PausedMilliseconds-pausedAtStart));}}
        internal TimeSpan Elapsed {get {return TimeSpan.FromMilliseconds(ElapsedMilliseconds);}}
    }
    internal sealed class CcmGameSession
    {
        internal int Id;
        internal long StartedUtcTicks;
        internal string Executable;
    }

    internal static class CcmDirectLaunch
    {
        const uint ProcessQueryLimitedInformation=0x1000;
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern IntPtr OpenProcess(uint access,bool inherit,int processId);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=CharSet.Unicode,
            SetLastError=true,EntryPoint="QueryFullProcessImageNameW")]
        static extern bool QueryFullProcessImageName(IntPtr process,uint flags,
            StringBuilder path,ref uint size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool CloseHandle(IntPtr handle);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
        static extern uint QueryDosDevice(string device,System.Text.StringBuilder target,int length);
        internal static string DeviceImageToDosPath(string nativePath,System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,string>> devices)
        {
            if(String.IsNullOrWhiteSpace(nativePath)||devices==null)return null;
            foreach(var device in devices.OrderByDescending(x=>x.Value.Length))
            {
                string prefix=device.Value.TrimEnd('\\');
                if(nativePath.StartsWith(prefix+"\\",StringComparison.OrdinalIgnoreCase))
                    return device.Key.TrimEnd('\\')+nativePath.Substring(prefix.Length);
            }
            return null;
        }
        internal static string ExecutablePath(Process process)
        {
            // MainModule enumerates the remote module list and can fail with
            // ERROR_PARTIAL_COPY while SC2 is still initializing. Query only
            // the image path with PROCESS_QUERY_LIMITED_INFORMATION instead;
            // this avoids reading process memory and remains safe at startup.
            IntPtr handle=OpenProcess(ProcessQueryLimitedInformation,false,process.Id);
            if(handle!=IntPtr.Zero)
            {
                try
                {
                    var buffer=new StringBuilder(32768);
                    uint size=(uint)buffer.Capacity;
                    if(QueryFullProcessImageName(handle,0,buffer,ref size)&&size>0)
                        return buffer.ToString();
                    // Some live SC2 clients report ERROR_GEN_FAILURE for DOS
                    // image lookup while their native device path is valid.
                    // Map that same process handle's image using OS drive
                    // mappings; never guess from a process name or cached PID.
                    buffer.Length=0;size=(uint)buffer.Capacity;
                    if(QueryFullProcessImageName(handle,1,buffer,ref size)&&size>0)
                    {
                        var devices=new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string,string>>();
                        foreach(string drive in Environment.GetLogicalDrives())
                        {
                            var target=new System.Text.StringBuilder(32768);
                            string name=drive.TrimEnd('\\');
                            if(QueryDosDevice(name,target,target.Capacity)>0)
                                devices.Add(new System.Collections.Generic.KeyValuePair<string,string>(name,target.ToString().Split('\0')[0]));
                        }
                        string mapped=DeviceImageToDosPath(buffer.ToString(),devices);
                        if(mapped!=null)return mapped;
                        throw new System.ComponentModel.Win32Exception(31,"게임 실행 파일의 장치 경로를 드라이브 경로로 확인하지 못했습니다.");
                    }
                }
                finally{CloseHandle(handle);}
            }
            // Compatibility fallback for older Windows/permission contexts.
            return process.MainModule.FileName;
        }
        internal static bool Same(CcmGameSession first,CcmGameSession second)
        {
            if(first==null||second==null)return first==null&&second==null;
            return first.Id==second.Id&&first.StartedUtcTicks==second.StartedUtcTicks&&
                String.Equals(first.Executable,second.Executable,StringComparison.OrdinalIgnoreCase);
        }

        internal static CcmGameSession Observe(string gameRoot)
        {
            string prefix=Path.GetFullPath(gameRoot).TrimEnd('\\','/')+Path.DirectorySeparatorChar;
            CcmGameSession found=null;
            foreach(string name in new[]{"SC2_x64","SC2"})
            foreach(var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if(process.HasExited)continue;
                    string executable=ExecutablePath(process);
                    if(!executable.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("다른 설치 경로의 스타2가 실행 중입니다. 해당 게임에는 파일을 전달하지 않습니다.");
                    if(found!=null)
                        throw new IOException("스타2가 여러 개 실행 중이어서 파일을 받을 게임을 확인할 수 없습니다.");
                    found=new CcmGameSession {Id=process.Id,Executable=executable,
                        StartedUtcTicks=process.StartTime.ToUniversalTime().Ticks};
                }
                catch(System.ComponentModel.Win32Exception error)
                {throw new IOException("실행 중인 스타2의 경로와 실행 시점을 확인할 수 없습니다.",error);}
                catch(InvalidOperationException error)
                {throw new IOException("스타2 실행 상태가 바뀌었습니다. 게임 상태를 확인한 뒤 다시 선택해 주세요.",error);}
                catch(UnauthorizedAccessException error)
                {throw new IOException("실행 중인 스타2를 확인할 권한이 없습니다.",error);}
                finally {process.Dispose();}
            }
            return found;
        }

        // Client startup, normal login, and authenticated-menu observation
        // finish before the caller may dispatch a map or load a saved game.
        internal static async Task<CcmGameSession> EnsureAuthenticatedClientAsync(
            Func<CcmGameSession> observe,Action startClient,
            Func<CcmGameSession,Task> login,Func<CcmGameSession,Task> requireAuthenticatedMenu,
            int startupTimeoutMs=45000)
        {
            var session=observe();
            if(session==null)
            {
                startClient();
                var clock=Stopwatch.StartNew();
                while((session=observe())==null)
                {
                    if(clock.ElapsedMilliseconds>=startupTimeoutMs)
                        throw new IOException("SC2 실행 창을 확인하지 못했습니다. 맵·저장 요청은 보내지 않았습니다.");
                    await Task.Delay(250);
                }
            }
            if(!Same(session,observe()))throw new IOException("로그인 전에 SC2 세션이 바뀌었습니다.");
            await login(session);
            if(!Same(session,observe()))throw new IOException("로그인 중 SC2 세션이 바뀌어 맵을 보내지 않았습니다.");
            await requireAuthenticatedMenu(session);
            if(!Same(session,observe()))throw new IOException("로그인 확인 중 SC2 세션이 바뀌어 맵을 보내지 않았습니다.");
            return session;
        }

        internal static async Task<CcmGameSession> DispatchAsync(
            Func<CcmGameSession> observe,Func<CcmGameSession,Task> requireMenu,
            Func<Task<ProcessStartInfo>> prepare,Action<ProcessStartInfo> start,
            bool allowExistingSession=false,
            Action<ProcessStartInfo,CcmGameSession> startExisting=null)
        {
            var session=observe();
            // File selection and backup can take time. Verify the chosen file
            // first, then observe the menu immediately before dispatch.
            var plan=await prepare();
            if(plan==null)throw new IOException("직접 실행할 파일을 확인하지 못했습니다.");
            if(!Same(session,observe()))
                throw new IOException("파일 확인 중 스타2가 시작되거나 종료됐습니다. 실행 요청을 보내지 않았습니다.");
            if(session!=null)await requireMenu(session);
            if(!Same(session,observe()))
                throw new IOException("메뉴 확인 중 스타2가 바뀌었습니다. 실행 요청을 보내지 않았습니다.");
            if(session!=null)
            {
                if(!allowExistingSession||startExisting==null)
                    throw new IOException("이미 실행 중인 스타2에 이 파일을 전달하는 경로는 허용되지 않았습니다. 실행 요청 없이 중단했습니다.");
                // The caller validates the pinned session and exact map or saved-file plan.
                startExisting(plan,session);
                if(!Same(session,observe()))
                    throw new IOException("직접 맵 요청 후 기존 SC2 PID·시작 시각·실행 경로가 바뀌었습니다.");
                return session;
            }
            // With no game present, request an independent Switcher launch
            // exactly once. This still does not prove authentication or load.
            start(plan);
            return session;
        }
    }
}
