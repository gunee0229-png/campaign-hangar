using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CampaignHangar
{
    // The embedded payload is the exact upstream x64 DLL used by the verified
    // source+delta engine. Keeping it inside the main EXE preserves the file
    // allowlist understood by previously installed release updaters.
    internal static class NativeMpqRuntime
    {
        internal const string Sha256 = "93321f6f030be5d7d79eb4cbf433d6ef7e83ce20d47d8963717f207d54afbe16";
        internal const long Bytes = 569856;
        static readonly object Sync = new object();
        static IntPtr loaded;
        internal static string LoadedPath { get; private set; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        static bool Verified(string path)
        {
            return File.Exists(path) && new FileInfo(path).Length == Bytes &&
                String.Equals(Data.Hash(path), Sha256, StringComparison.OrdinalIgnoreCase);
        }
        static void NoLinks(string path)
        {
            for (string current = path; !String.IsNullOrEmpty(current);
                current = Path.GetDirectoryName(current))
                if ((Directory.Exists(current) || File.Exists(current)) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("연결 폴더에는 설치 구성요소를 준비하지 않습니다.");
        }
        internal static string Ensure(string cacheRoot = null)
        {
            string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StormLib.dll");
            if (File.Exists(beside))
            {
                NoLinks(beside);
                if (!Verified(beside)) throw new InvalidDataException("설치 구성요소 StormLib.dll의 검증값이 다릅니다.");
                return beside;
            }
            string cache = cacheRoot ?? Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "CampaignHangar", "runtime");
            string directory = Path.Combine(Path.GetFullPath(cache), Sha256);
            string output = Path.Combine(directory, "StormLib.dll");
            NoLinks(output);
            if (File.Exists(output))
            {
                if (!Verified(output)) throw new InvalidDataException("보관된 설치 구성요소의 검증값이 다릅니다.");
                return output;
            }
            Directory.CreateDirectory(directory);
            NoLinks(output);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var input = typeof(NativeMpqRuntime).Assembly
                    .GetManifestResourceStream("CampaignHangar.StormLib.x64"))
                {
                    if (input == null || input.Length != Bytes)
                        throw new InvalidDataException("격납고에 필요한 MPQ 설치 구성요소가 없습니다. 설치 EXE로 복구해 주세요.");
                    using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                        input.CopyTo(target);
                }
                if (!Verified(temporary)) throw new InvalidDataException("내장 설치 구성요소의 검증값이 다릅니다.");
                try { File.Move(temporary, output); }
                catch (IOException) { if (!Verified(output)) throw; }
                return output;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        internal static void Load()
        {
            lock (Sync)
            {
                if (loaded != IntPtr.Zero) return;
                string path = Ensure();
                // Keep the verified file and its parents pinned until Windows maps it.
                using (var parents = new AppUninstall.ProductParentPins(path))
                using (var file = File.OpenRead(path))
                {
                    AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(path, file.SafeFileHandle);
                    AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(file);
                    if (file.Length != Bytes || AppUpdate.HashStream(file) != Sha256)
                        throw new InvalidDataException("설치 구성요소 StormLib.dll의 검증값이 다릅니다.");
                    parents.Verify();
                    loaded = LoadLibraryEx(path, IntPtr.Zero, 0x00000100 | 0x00000800);
                    if (loaded == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "검증된 MPQ 설치 구성요소를 불러오지 못했습니다.");
                    LoadedPath = path;
                }
            }
        }
    }
}

