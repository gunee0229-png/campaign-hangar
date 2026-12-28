using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace CampaignHangar
{
    // The standalone installer cannot depend on the installed application's
    // theme libraries. Keep its Terran palette matched to LiveTheme.Terran.
    internal static class InstallerTerranSkin
    {
        internal static readonly Color Background = Color.FromArgb(8, 11, 18);
        internal static readonly Color Field = Color.FromArgb(16, 24, 35);
        internal static readonly Color Surface = Color.FromArgb(24, 35, 47);
        internal static readonly Color Accent = Color.FromArgb(255, 169, 80);
        internal static readonly Color Secondary = Color.FromArgb(255, 101, 114);
        internal static readonly Color Text = Color.FromArgb(247, 244, 239);
        internal static readonly Color Muted = Color.FromArgb(158, 170, 183);
        internal static readonly Color Edge = Color.FromArgb(91, 86, 83);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static void DarkTitlebar(Form form)
        {
            try
            {
                int dark = 1;
                int caption = ColorTranslator.ToWin32(Color.FromArgb(18, 23, 30));
                int text = ColorTranslator.ToWin32(Text);
                DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, 4);
                DwmSetWindowAttribute(form.Handle, 36, ref text, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    internal sealed class InstallerTerranSurface : Panel
    {
        readonly Image hangar;

        internal InstallerTerranSurface(Image background)
        {
            hangar = background;
            Dock = DockStyle.Fill;
            BackColor = InstallerTerranSkin.Background;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            using (var background = new LinearGradientBrush(r,
                InstallerTerranSkin.Field, InstallerTerranSkin.Background, LinearGradientMode.Vertical))
                g.FillRectangle(background, r);
            int header = Math.Min(154, Height);
            if (hangar != null && header > 0)
            {
                var oldClip = g.Clip;
                try
                {
                    g.SetClip(new Rectangle(0, 0, Width, header));
                    double aspect = (double)Width / header;
                    int sourceWidth = hangar.Width;
                    int sourceHeight = Math.Min(hangar.Height, (int)Math.Round(sourceWidth / aspect));
                    int y = Math.Max(0, (hangar.Height - sourceHeight) / 2);
                    g.DrawImage(hangar, new Rectangle(0, 0, Width, header),
                        new Rectangle(0, y, sourceWidth, sourceHeight), GraphicsUnit.Pixel);
                    using (var veil = new LinearGradientBrush(new Rectangle(0, 0, Width, header),
                        Color.FromArgb(244, 8, 11, 18), Color.FromArgb(125, 8, 11, 18),
                        LinearGradientMode.Horizontal))
                        g.FillRectangle(veil, 0, 0, Width, header);
                }
                finally { g.Clip = oldClip; oldClip.Dispose(); }
            }
            using (var line = new Pen(InstallerTerranSkin.Edge))
            {
                g.DrawLine(line, 0, header - 1, Width, header - 1);
                g.DrawRectangle(line, 24, 164, Width - 49, 148);
            }
            using (var highlight = new Pen(InstallerTerranSkin.Accent, 2))
            {
                g.DrawLine(highlight, 24, header - 1, 152, header - 1);
                g.DrawLine(highlight, 25, 165, 80, 165);
            }
            using (var panel = new LinearGradientBrush(new Rectangle(25, 165, Width - 50, 146),
                Color.FromArgb(28, 38, 50), Color.FromArgb(13, 21, 31),
                LinearGradientMode.Vertical))
                g.FillRectangle(panel, 25, 165, Width - 50, 146);
            using (var bar = new SolidBrush(InstallerTerranSkin.Secondary))
                g.FillRectangle(bar, 24, 164, 4, 18);
            using (var thin = new Pen(Color.FromArgb(44, 59, 72)))
            {
                for (int i = 0; i < 6; i++)
                    g.DrawLine(thin, Width - 220 + i * 28, 16, Width - 195 + i * 28, 1);
                g.DrawLine(thin, 24, 389, Width - 24, 389);
            }
        }
    }

    internal sealed class InstallerTerranButton : Button
    {
        readonly bool primary;
        readonly bool quiet;
        bool hovered;

        internal InstallerTerranButton(bool isPrimary, bool isQuiet)
        {
            primary = isPrimary;
            quiet = isQuiet;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = InstallerTerranSkin.Surface;
            UseVisualStyleBackColor = false;
            BackColor = InstallerTerranSkin.Field;
            ForeColor = InstallerTerranSkin.Text;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(InstallerTerranSkin.Background);
            int cut = Math.Min(11, Height / 4);
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(new[] { new Point(1, 1), new Point(Width - cut - 2, 1),
                    new Point(Width - 2, cut + 1), new Point(Width - 2, Height - 2),
                    new Point(cut + 1, Height - 2), new Point(1, Height - cut - 2) });
                Color top = primary ? Color.FromArgb(116, 78, 37) :
                    quiet ? Color.FromArgb(24, 33, 44) : Color.FromArgb(33, 45, 57);
                Color bottom = primary ? Color.FromArgb(51, 34, 24) :
                    quiet ? Color.FromArgb(12, 19, 29) : Color.FromArgb(16, 27, 37);
                if (hovered) top = ControlPaint.Light(top, .2f);
                if (MouseButtons == MouseButtons.Left && ClientRectangle.Contains(PointToClient(Cursor.Position)))
                    bottom = ControlPaint.Light(bottom, .12f);
                using (var brush = new LinearGradientBrush(ClientRectangle, top, bottom, LinearGradientMode.Vertical))
                    g.FillPath(brush, path);
                using (var line = new Pen(primary ? InstallerTerranSkin.Accent :
                    hovered ? InstallerTerranSkin.Accent : InstallerTerranSkin.Edge))
                    g.DrawPath(line, path);
                using (var accent = new Pen(primary ? InstallerTerranSkin.Accent :
                    InstallerTerranSkin.Secondary, 2))
                    g.DrawLine(accent, 10, Height - 5, primary ? Width - 27 : 34, Height - 5);
            }
            Color text = primary ? Color.FromArgb(255, 241, 222) :
                quiet ? InstallerTerranSkin.Muted : InstallerTerranSkin.Text;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(9, 2, Width - 18, Height - 5),
                Enabled ? text : InstallerTerranSkin.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(5, 5, Width - 11, Height - 11),
                    InstallerTerranSkin.Text, InstallerTerranSkin.Field);
        }
    }

    static class Installer
    {
        static string DefaultTarget
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CampaignHangar"); }
        }

        static string StartMenuShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "커캠 격납고.lnk"); }
        }

        static bool HasEntries(string directory)
        {
            using (var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator())
                return entries.MoveNext();
        }

        static bool IsOurInstallation(string directory)
        {
            string executable = Path.Combine(directory, "CampaignHangar.exe");
            if (!File.Exists(executable)) return false;
            try
            {
                return String.Equals(FileVersionInfo.GetVersionInfo(executable).ProductName,
                    "CampaignHangar." + AppChannel.Id, StringComparison.Ordinal);
            }
            catch (Exception) { return false; }
        }

        // A selected location is a *parent* directory. Always put the actual
        // installation inside CampaignHangar, even when the user selects E:\.
        // Reuse an existing CampaignHangar folder (or a verified old install)
        // instead of creating CampaignHangar\CampaignHangar.
        static string ResolveTarget(string input)
        {
            string requested = Environment.ExpandEnvironmentVariables((input ?? "").Trim().Trim('"'));
            if (requested.Length < 3 || !Char.IsLetter(requested[0]) || requested[1] != ':' ||
                (requested[2] != '\\' && requested[2] != '/'))
                throw new InvalidDataException("설치 위치는 C:\\ 또는 D:\\처럼 시작하는 로컬 드라이브의 전체 경로로 지정해 주세요.");
            string selected = Path.GetFullPath(requested);
            string normalized = selected.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool driveRoot = String.Equals(selected, Path.GetPathRoot(selected), StringComparison.OrdinalIgnoreCase);
            if (!driveRoot &&
                (String.Equals(Path.GetFileName(normalized), "CampaignHangar", StringComparison.OrdinalIgnoreCase) ||
                 IsOurInstallation(normalized)))
                return normalized;
            return Path.Combine(selected, "CampaignHangar");
        }

        static bool EmptyAssetTree(string root,string directory)
        {
            foreach(string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                AppUpdate.RejectReparsePath(entry);
                string prefix=entry.Substring(root.Length+1).Replace('\\','/')+"/";
                if(!Directory.Exists(entry)||!AppUpdate.Files.Any(n=>n.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))||
                    !EmptyAssetTree(root,entry))return false;
            }
            return true;
        }
        static List<string> ReinstallRecords(string target)
        {
            var records=new List<string>();
            bool assets=false;
            foreach(string path in Directory.EnumerateFileSystemEntries(target))
            {
                AppUpdate.RejectReparsePath(path);
                string name=Path.GetFileName(path);
                bool directory=Directory.Exists(path);
                if(directory&&name.Equals("assets",StringComparison.OrdinalIgnoreCase)&&EmptyAssetTree(target,path))
                {assets=true;continue;}
                if(!directory&&(name.EndsWith(".SC2Save",StringComparison.OrdinalIgnoreCase)||
                    name.EndsWith(".SC2Bank",StringComparison.OrdinalIgnoreCase)))continue;
                if(directory&&System.Text.RegularExpressions.Regex.IsMatch(name,@"^\.chu-h-[0-9a-f]{32}\z"))continue;
                if(System.Text.RegularExpressions.Regex.IsMatch(name,@"^\.chu-kept-[0-9a-f]{32}\z"))continue;
                if((directory&&System.Text.RegularExpressions.Regex.IsMatch(name,@"^\.chu-pending(?:\.[1-9][0-9]*)?\z"))||
                    (!directory&&name==".chu-retirement-pending"))
                {records.Add(path);continue;}
                return null;
            }
            return assets?records:null;
        }
        static string ValidateTarget(string input)
        {
            string target = ResolveTarget(input);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (String.Equals(target, windows, StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Windows 시스템 폴더에는 설치할 수 없습니다.");
            if (File.Exists(target))
                throw new InvalidDataException("선택한 설치 위치에 같은 이름의 파일이 있습니다.");
            for (string directory = target; !String.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
                if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("연결 폴더(바로가기, 정션, 심볼릭 링크)에는 설치하지 않습니다.");
            if (Directory.Exists(target) && HasEntries(target) && !IsOurInstallation(target) && ReinstallRecords(target)==null)
                throw new InvalidDataException("CampaignHangar 폴더에 다른 파일이 있습니다. 다른 위치를 선택해 주세요.");
            return target;
        }

        // The current user's AppData is normally writable without elevation.
        // Probe the selected destination without ever creating or deleting
        // an owned-by-name directory. For a missing destination check the
        // existing ancestor's add-subdirectory permission without creating it.
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,
            uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);

        static bool CanWriteTarget(string target)
        {
            AppUpdate.RejectReparsePath(target);
            if (File.Exists(target)) throw new IOException("설치 경로에 파일이 있습니다.");
            string parent = target;
            while (!Directory.Exists(parent))
            {
                parent = Path.GetDirectoryName(parent);
                if (String.IsNullOrEmpty(parent))
                    throw new DirectoryNotFoundException("설치 위치의 드라이브를 찾지 못했습니다.");
            }

            try
            {
                AppUpdate.RejectReparsePath(parent);
                const uint addFile=2u, addSubdirectory=4u;
                uint access=String.Equals(Path.GetFullPath(parent),Path.GetFullPath(target),
                    StringComparison.OrdinalIgnoreCase)?addFile:addSubdirectory;
                using(var pins=new AppUninstall.ProductParentPins(Path.Combine(parent,".hangar-write-check")))
                using(var handle=CreateFileW(parent,access,3u,IntPtr.Zero,3u,0x02200000u,IntPtr.Zero))
                {
                    if(handle.IsInvalid)
                    {
                        int error=Marshal.GetLastWin32Error();
                        if(error==5)return false;
                        throw new IOException("설치 상위 폴더 쓰기 권한을 확인하지 못했습니다.",new Win32Exception(error));
                    }
                    AppUninstall.RecoveryDirectoryPin.Verify(parent,handle);
                    pins.Verify();AppUpdate.RejectReparsePath(target);
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        static bool InstallWithAdministratorApproval(string executable, string target)
        {
            try
            {
                using (var elevated = Process.Start(new ProcessStartInfo(executable)
                {
                    Arguments = "--elevated-install \"" + target + "\"",
                    Verb = "runas",
                    UseShellExecute = true
                }))
                {
                    if (elevated == null)
                        throw new IOException("관리자 권한 설치 프로그램을 실행하지 못했습니다.");
                    elevated.WaitForExit();
                    if (elevated.ExitCode != 0)
                        throw new IOException("관리자 권한으로 설치하지 못했습니다. 설치 위치와 디스크 권한을 확인해 주세요.");
                }
                return true;
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode == 1223) return false; // UAC cancelled
                throw;
            }
        }

        static string ShortcutTarget()
        {
            if (!File.Exists(StartMenuShortcut)) return null;
            object shell = null, shortcut = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { StartMenuShortcut });
                string executable = Convert.ToString(shortcut.GetType().InvokeMember("TargetPath",
                    BindingFlags.GetProperty, null, shortcut, null));
                if (new[]{"CampaignHangarSetup.exe","CampaignHangar.exe"}.Contains(Path.GetFileName(executable),StringComparer.OrdinalIgnoreCase))
                {
                    string directory = Path.GetDirectoryName(executable);
                    if (!String.IsNullOrEmpty(directory) && KnownInstall(directory))
                        return directory;
                }
            }
            catch (Exception) { /* A missing/stale shortcut must not prevent installation. */ }
            finally
            {
                if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
            return null;
        }

        static string RemovalTarget(string input)
        {
            string path=Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
            if(path.Length<3||!Char.IsLetter(path[0])||path[1]!=':'||(path[2]!='\\'&&path[2]!='/'))return null;
            path=Path.GetFullPath(path).TrimEnd('\\');
            if(path.Length>3&&AppUninstall.MissingMainWithTools(path))return path;
            string target=ResolveTarget(input);
            return KnownInstall(target)||AppUninstall.MissingMainWithTools(target)?target:null;
        }
        static bool KnownInstall(string path)
        {
            try {
                if(String.IsNullOrWhiteSpace(path)||path.Length<3||path[1]!=':'||path[2]!='\\'||
                   !Directory.Exists(path))return false;
                AppUpdate.RejectReparsePath(path);
                return IsOurInstallation(path)&&String.Equals(ValidateTarget(path),path.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
            }catch(Exception){return false;}
        }
        static string[] FindInstalls(string shortcut,string fallback,Microsoft.Win32.RegistryKey uninstall)
        {
            var found=new List<string>();
            Action<string> add=path=>{
                if(KnownInstall(path)){
                    string full=Path.GetFullPath(path).TrimEnd('\\');
                    if(!found.Contains(full,StringComparer.OrdinalIgnoreCase))found.Add(full);
                }
            };
            add(shortcut);
            if(uninstall!=null){
                string prefix="CampaignHangar."+AppChannel.Id+".";
                foreach(string name in uninstall.GetSubKeyNames().Where(x=>x.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)){
                    try {
                        using(var key=uninstall.OpenSubKey(name)){
                            if(key==null)continue;
                            string path=key.GetValue("InstallLocation",null,Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if(!String.IsNullOrWhiteSpace(path)&&String.Equals(Path.GetFileName(AppUninstall.RegistryPath(path)),name,StringComparison.OrdinalIgnoreCase))add(path);
                        }
                    }catch(Exception){continue;}
                }
            }
            add(fallback);
            return found.ToArray();
        }
        static string[] DetectInstalls()
        {
            string shortcut=ShortcutTarget();
            try {
                using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    return FindInstalls(shortcut,DefaultTarget,key);
            }catch(Exception){return FindInstalls(shortcut,DefaultTarget,null);}
        }
        static Label SkinLabel(string text, int left, int top, int width, int height,
            float size, Color color, bool strong)
        {
            return new Label { Text = text, Left = left, Top = top, Width = width, Height = height,
                BackColor = Color.Transparent, ForeColor = color, UseMnemonic = false,
                Font = new Font("Malgun Gothic", size, strong ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft };
        }

#if QUICK_UPDATE
        static void RequireUpdateTarget(string path)
        {
            if(!KnownInstall(path))throw new IOException("기존 격납고 설치를 확인할 수 없습니다. 새로 설치할 때는 설치 파일을 사용하세요.");
        }
#endif
        static string ChooseTarget(string version, string backgroundPath)
        {
#if QUICK_UPDATE
            var known=DetectInstalls();
            string path=known.Length==1?known[0]:null;
            if(path==null)
            {
                using(var picker=new FolderBrowserDialog{Description="기존 커캠 격납고 설치 폴더를 선택하세요. 신규 설치는 설치 파일을 사용하세요.",ShowNewFolderButton=false})
                {
                    if(picker.ShowDialog()!=DialogResult.OK)return null;
                    path=picker.SelectedPath;
                }
            }
            path=ValidateTarget(path);
            RequireUpdateTarget(path);
            return AppUninstall.RecoveryChoice("커캠 격납고 간편 업데이트",
                "격납고를 트레이에서도 완전히 종료한 뒤 업데이트하세요.\n\n기존 위치: "+path+"\n업데이트 버전: "+version+
                "\n\n캠페인 보관소와 저장 파일은 유지합니다. 위치가 다르면 닫아 주세요.","업데이트")?path:null;
#else
            return ChooseTargetCore(version,backgroundPath,DetectInstalls());
#endif
        }
        static string ChooseTargetCore(string version,string backgroundPath,string[] installs)
        {
            Image artwork = null;
            if (File.Exists(backgroundPath)) artwork = Image.FromFile(backgroundPath);
            using (artwork)
            using (var form = new Form { Text = "커캠 격납고 설치", StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(760, 470), MinimumSize = new Size(764, 510),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                ShowIcon = false, AutoScaleMode = AutoScaleMode.Dpi, Font = new Font("Malgun Gothic", 9.5f),
                BackColor = InstallerTerranSkin.Background, ForeColor = InstallerTerranSkin.Text })
            {
                var surface = new InstallerTerranSurface(artwork);
                form.Controls.Add(surface);
                surface.Controls.Add(SkinLabel("TERRAN / TACTICAL COMMAND", 30, 15, 480, 25,
                    9f, InstallerTerranSkin.Accent, true));
                surface.Controls.Add(SkinLabel("커캠 격납고 설치", 30, 44, 530, 49,
                    20f, InstallerTerranSkin.Text, true));
                surface.Controls.Add(SkinLabel("v" + AppUpdate.DisplayVersion(version) + "  ·  설치 위치 선택", 33, 98, 510, 30,
                    10f, InstallerTerranSkin.Muted, false));
                surface.Controls.Add(SkinLabel("SETUP  /  01", 604, 22, 137, 22,
                    9f, InstallerTerranSkin.Accent, true));
                surface.Controls.Add(SkinLabel("01   설치 폴더 / INSTALL DESTINATION", 37, 173, 555, 28,
                    9f, InstallerTerranSkin.Accent, true));

                var inputFrame = new Panel { Left = 36, Top = 208, Width = 535, Height = 43,
                    BackColor = InstallerTerranSkin.Edge };
                var inputBody = new Panel { Left = 1, Top = 1, Width = 533, Height = 41,
                    BackColor = InstallerTerranSkin.Field };
                var pathBox = new TextBox { Left = 10, Top = 9, Width = 510, Height = 26,
                    BorderStyle = BorderStyle.None, Text = installs.FirstOrDefault()??DefaultTarget,
                    BackColor = InstallerTerranSkin.Field, ForeColor = InstallerTerranSkin.Text,
                    Font = new Font("Malgun Gothic", 10.5f), TabIndex = 0 };
                inputBody.Controls.Add(pathBox);
                inputFrame.Controls.Add(inputBody);
                surface.Controls.Add(inputFrame);

                var browse = new InstallerTerranButton(false, false) { Left = 585, Top = 208,
                    Width = 139, Height = 43, Text = "찾아보기", TabIndex = 1 };
                var reset = new InstallerTerranButton(false, true) { Left = 36, Top = 263,
                    Width = 131, Height = 35, Text = "기본 경로", TabIndex = 2 };
                surface.Controls.Add(browse);
                surface.Controls.Add(reset);
                var resolvedPath = SkinLabel("", 181, 265, 505, 31,
                    8.8f, InstallerTerranSkin.Muted, false);
                resolvedPath.AutoEllipsis = true;
                surface.Controls.Add(resolvedPath);

                string reminder = "설치 전 격납고를 닫아 주세요. 기존 앱과 캠페인·설정은 보존됩니다.\n" +
                    "권한이 필요한 설치 위치에는 Windows 관리자 승인을 요청합니다.";
                var note = SkinLabel(reminder, 30, 327, 694, 58, 9.3f,
                    InstallerTerranSkin.Muted, false);
                surface.Controls.Add(note);
                var install = new InstallerTerranButton(true, false) { Left = 454, Top = 405,
                    Width = 131, Height = 43, Text = "설치", TabIndex = 3 };
                var cancel = new InstallerTerranButton(false, true) { Left = 598, Top = 405,
                    Width = 127, Height = 43, Text = "취소", TabIndex = 4,
                    DialogResult = DialogResult.Cancel };
                surface.Controls.Add(cancel);
                surface.Controls.Add(install);

                var reuse = new InstallerTerranButton(true,false){Left=36,Top=405,Width=236,Height=43,
                    Text="기존 위치에 업데이트",TabIndex=3,Visible=false};
                surface.Controls.Add(reuse);
                var remove=new InstallerTerranButton(false,true){Left=284,Top=405,Width=158,Height=43,
                    Text="기존 앱 제거",TabIndex=5,Visible=false};
                surface.Controls.Add(remove);
                remove.Click+=delegate{
                    string selected=null;
                    try{
                        selected=RemovalTarget(pathBox.Text);
                        if(selected==null)throw new IOException("제거할 격납고 설치 폴더를 선택해 주세요.");
                        if(!AppUninstall.RemoveFromInstaller(selected,detail=>MessageBox.Show(form,detail,"기존 격납고를 제거하시겠습니까?",
                            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes))return;
                        MessageBox.Show(form,"앱 제거가 끝났습니다. 캠페인과 저장 파일은 보존했습니다.","커캠 격납고 제거");
                        form.Tag=null;form.DialogResult=DialogResult.Cancel;form.Close();
                    }catch(Exception error){
                        AppUninstall.ShowRemovalFailure(selected,error);
                    }
                };
                var priorPath=SkinLabel("",36,351,687,32,9.3f,InstallerTerranSkin.Text,false);
                priorPath.AutoEllipsis=true;
                surface.Controls.Add(priorPath);
                string existing=installs.FirstOrDefault();
                string confirmed=null;
                Func<string,bool> different=target=>existing!=null&&!installs.Contains(target,StringComparer.OrdinalIgnoreCase);
                Action refresh=delegate {
                    confirmed=null;
                    bool other=false,known=false;
                    try {
                        string target=ResolveTarget(pathBox.Text);
                        remove.Visible=RemovalTarget(pathBox.Text)!=null;
                        resolvedPath.Text="설치 위치: "+target;
                        other=different(target);
                        known=installs.Contains(target,StringComparer.OrdinalIgnoreCase);
                    }catch(Exception){remove.Visible=false;resolvedPath.Text="설치 위치를 확인해 주세요.";other=existing!=null;}
                    reuse.Visible=other||known;
                    reuse.Text=other?"기존 위치에 업데이트":"새 폴더에 별도 설치";
                    priorPath.Visible=other;
                    priorPath.Text="기존 위치  "+existing;
                    note.SetBounds(priorPath.Left,priorPath.Top-priorPath.Height,
                        priorPath.Width,other?priorPath.Height:priorPath.Height*2);
                    note.ForeColor=other?InstallerTerranSkin.Secondary:InstallerTerranSkin.Muted;
                    note.Text=other?"다른 위치에 설치하면 격납고가 두 곳에 남아 이전 버전이 실행될 수 있습니다.":
                        known?"기존 격납고를 찾았습니다. 격납고를 닫고 업데이트해 주세요.\n캠페인과 설정은 유지됩니다.":reminder;
                    install.Text=other?"별도 설치":known?"업데이트":"설치";
                    form.AcceptButton=other?reuse:install;
                };
                reuse.Click+=delegate{
                    try{
                        string selected=ResolveTarget(pathBox.Text);
                        if(!different(selected)){
                            if(!KnownInstall(selected))throw new IOException("기존 설치 위치를 다시 확인해 주세요.");
                            pathBox.Text=SeparateTarget(Path.GetDirectoryName(DefaultTarget));
                            install.PerformClick();
                            return;
                        }
                    }catch(Exception error){note.Text=error.Message;return;}
                    if(!KnownInstall(existing)){
                        note.Text="기존 설치를 찾을 수 없습니다. 위치를 다시 확인해 주세요.";return;
                    }
                    pathBox.Text=existing;
                    install.PerformClick();
                };
                pathBox.TextChanged+=delegate{refresh();};
                refresh();
                reset.Click += delegate { pathBox.Text = DefaultTarget; pathBox.SelectionStart = pathBox.Text.Length; pathBox.Focus(); };
                browse.Click += delegate
                {
                    using (var dialog = new FolderBrowserDialog { Description = "폴더를 선택하면 그 안에 CampaignHangar 폴더를 자동으로 만듭니다.",
                        ShowNewFolderButton = true })
                    {
                        string candidate = pathBox.Text;
                        try
                        {
                            while (!String.IsNullOrEmpty(candidate) && !Directory.Exists(candidate))
                                candidate = Path.GetDirectoryName(candidate);
                            if (!String.IsNullOrEmpty(candidate)) dialog.SelectedPath = candidate;
                        }
                        catch (ArgumentException) { /* An invalid typed path can still be replaced. */ }
                        if (dialog.ShowDialog(form) != DialogResult.OK) return;
                        try { pathBox.Text = AppUninstall.MissingMainWithTools(dialog.SelectedPath)?dialog.SelectedPath:ResolveTarget(dialog.SelectedPath); }
                        catch (Exception) { pathBox.Text = dialog.SelectedPath; }
                    }
                };
                install.Click += delegate
                {
                    try
                    {
                        string selected=ValidateTarget(pathBox.Text);
                        if(different(selected)&&!String.Equals(confirmed,selected,StringComparison.OrdinalIgnoreCase)){
                            confirmed=selected;
                            note.Text="기존 격납고가 남습니다. 별도로 설치하려면 ‘설치 확정’을 눌러 주세요.";
                            install.Text="설치 확정";
                            reuse.Focus();
                            return;
                        }
                        if(installs.Contains(selected,StringComparer.OrdinalIgnoreCase)&&!KnownInstall(selected))
                            throw new IOException("기존 격납고 위치를 다시 확인해 주세요.");
                        form.Tag = selected;
                        form.DialogResult = DialogResult.OK;
                        form.Close();
                    }
                    catch (Exception error)
                    {
                        // Native white message boxes break the Terran installer
                        // identity. Keep errors visible in the themed HUD.
                        note.ForeColor = InstallerTerranSkin.Secondary;
                        note.Text = "설치 경로 확인: " + error.Message;
                        pathBox.Focus();
                    }
                };
                refresh();
                form.CancelButton = cancel;
                form.Shown += delegate {
                    InstallerTerranSkin.DarkTitlebar(form);
                    browse.Focus();
                    pathBox.SelectionStart = 0; pathBox.SelectionLength = 0;
                };
                if (form.ShowDialog() != DialogResult.OK) return null;
                return (string)form.Tag;
            }
        }

        static string SeparateTarget(string parent)
        {
            string path=Path.Combine(parent,"Hangar-"+Guid.NewGuid().ToString("N").Substring(0,8),"CampaignHangar");
            AppUpdate.RejectReparsePath(path);
            if(File.Exists(path)||Directory.Exists(path))throw new IOException("새 설치 위치가 이미 사용 중입니다. 다른 폴더를 선택해 주세요.");
            return ValidateTarget(path);
        }

        static string PrepareTarget(string target,string parent,Func<string,string,bool> confirm)
        {
            if(Directory.Exists(target)&&!IsOurInstallation(target)&&ReinstallRecords(target)!=null)return target;
            try
            {
                AppUninstall.FinishForMaintenance(target);
                if(!AppUninstall.InstallerRecoveryPending(target))return target;
                if(AppUninstall.RecoveryChoice("이전 설치 복구",
                    "이전에 중단된 설치가 있습니다. 보호 기록과 기존 파일을 검증하고 복구합니다. 복구가 끝난 뒤 설치 프로그램을 다시 실행해 주세요.","확인 후 복구"))
                    AppUninstall.StartWithRecoveryChoice(target);
                return null;
            }
            catch(InvalidDataException)
            {
                if(!KnownInstall(target))throw;
                string fresh=SeparateTarget(parent);
                if(fresh.StartsWith(target.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw;
                if(!confirm("기존 설치 기록을 확인할 수 없습니다",
                    "기존 격납고와 백업을 삭제하지 않고 새 폴더에 앱만 설치합니다.\n\n새 위치: "+fresh+
                    "\n\n설치 후 시작 메뉴의 ‘커캠 격납고’로 실행하세요. 기존 바탕 화면 바로가기는 이전 버전을 열 수 있습니다.\n기존 폴더와 캠페인 보관소는 삭제하지 마세요."))return null;
                if(Directory.Exists(fresh)||File.Exists(fresh))throw new IOException("선택한 새 위치가 이미 사용 중입니다.");
                return fresh;
            }
        }

        static AppRelease Unpack(string workspace,out Dictionary<string,string> authenticatedHashes)
        {
            var assembly=Assembly.GetExecutingAssembly();
            AppRelease release;
            using(var input=new StreamReader(assembly.GetManifestResourceStream("release.json")))
                release=AppUpdate.ParseAuthenticated(input.ReadToEnd().TrimStart('\uFEFF'));
            string zip=Path.Combine(workspace,"release.zip");
            // New compact online bootstrapper: do not embed the entire archive
            // into an executable. The same pinned release manifest and SHA
            // checks apply to both offline SFX and HTTPS bootstrap modes.
            // A Defender-blocked ZIP must remain blocked (never whitelist,
            // restore quarantine, or suppress security exceptions).
            using(var input=assembly.GetManifestResourceStream("release.zip"))
            {
                if(input!=null)
                    using(var output=new FileStream(zip,FileMode.CreateNew))
                        AppUpdate.CopyBounded(input,output,release.size);
                else
                    AppUpdate.Download(release,zip);
            }
            authenticatedHashes=AppUpdate.Extract(release,zip,Path.Combine(workspace,"app"));
            return release;
        }
        internal static void Install(string source,string target,string backup,Dictionary<string,string> authenticatedHashes,string authenticatedVersion
            )
        {
            target = ValidateTarget(target);
            if(authenticatedHashes==null||authenticatedHashes.Count!=AppUpdate.Files.Length||
                AppUpdate.Files.Any(n=>!authenticatedHashes.ContainsKey(n)||AppUpdate.Hash(Path.Combine(source,n))!=authenticatedHashes[n]))
                throw new InvalidDataException("인증된 설치 파일이 준비 이후 변경되었습니다.");
            authenticatedHashes=new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            if(Directory.Exists(target)&&HasEntries(target)&&!IsOurInstallation(target))
            {
                AppUninstall.WithRemovalLock(()=>{
                    var records=ReinstallRecords(target);
                    if(records==null)throw new IOException("설치 폴더의 내용이 변경되었습니다.");
                    foreach(string record in records)
                    {
                        string kept=Path.Combine(target,".chu-kept-"+Guid.NewGuid().ToString("N"));
                        if(Directory.Exists(record))Directory.Move(record,kept);
                        else File.Move(record,kept);
                    }
                    InstallVerified(source,target,backup,authenticatedHashes,authenticatedVersion,true
                    );
                });
                return;
            }
            InstallVerified(source,target,backup,authenticatedHashes,authenticatedVersion,false
            );
        }
        static void InstallVerified(string source,string target,string backup,Dictionary<string,string> authenticatedHashes,string authenticatedVersion,bool reinstall
            )
        {
            if(reinstall&&(!Directory.Exists(target)||ReinstallRecords(target)==null))
                throw new IOException("설치 폴더의 내용이 변경되었습니다.");
            if(AppUninstall.HasInterruptedUpdate(target))
                throw new IOException("중단된 업데이트를 먼저 일반 권한에서 복구해 주세요.");
            if(!reinstall&&IsOurInstallation(target))
            {
                using(var gate=new Mutex(false,"Local\\CampaignHangarPreview"))
                {
                    bool acquired=false;
                    try
                    {
                        try{acquired=gate.WaitOne(0);}
                        catch(AbandonedMutexException){acquired=true;}
                        if(!acquired)throw new IOException("실행 중인 격납고를 종료한 뒤 설치해 주세요.");
                // Approve the existing receipt before any payload change.
                // Legacy public installs have a different exact inventory.
                var approval=AppUninstall.ApproveInstallerReceipt(target);
                AppUninstall.ReplaceWithInstallerRecovery(source,target,backup,authenticatedHashes,
                    authenticatedVersion,approval
                    );
                    }
                    finally{if(acquired)gate.ReleaseMutex();}
                }
            }
            else {
                if(!reinstall&&Directory.Exists(target) && HasEntries(target))
                    throw new InvalidDataException("설치 폴더가 비어 있지 않습니다.");
                bool exists = Directory.Exists(target);
                if (!exists)
                {
                    string stage = Path.Combine(Path.GetDirectoryName(target),".chu-"+Guid.NewGuid().ToString("N"));
                    AppUpdate.RejectReparsePath(stage);
                    if(Directory.Exists(stage)||File.Exists(stage))throw new IOException("새 설치 준비 폴더가 이미 존재합니다.");
                    Directory.CreateDirectory(stage);
                    int copied=0;
                    foreach (string name in AppUpdate.Files)
                    {
                        string output = Path.Combine(stage, name);
                        AppUpdate.ReplaceVerifiedFile(Path.Combine(source,name),output,authenticatedHashes[name],true,null);
                        copied++;
                    }
                    string receiptHash=AppUninstall.PrepareNewInstallReceipt(stage,target,authenticatedHashes,authenticatedVersion);
                    for (int attempt = 0; ; attempt++)
                    {
                        AppUninstall.ValidateNewInstallReceipt(stage,receiptHash,authenticatedHashes,authenticatedVersion);
                        AppUninstall.RequireExactNewInstallTree(stage);
                        AppUpdate.RejectReparsePath(target);
                        if (Directory.Exists(target) || File.Exists(target))
                            throw new IOException("설치 진행 중 대상 경로에 다른 파일이 생겼습니다. 원본을 덮어쓰지 않았습니다.");
                        try { Directory.Move(stage, target); break; }
                        catch (Exception error)
                        {
                            if (!(error is UnauthorizedAccessException || error is IOException) ||
                                attempt == 6 || (error.HResult & 0xffff) != 5 &&
                                (error.HResult & 0xffff) != 32 && (error.HResult & 0xffff) != 33)
                                throw;
                            Thread.Sleep(150 * (attempt + 1));
                        }
                    }
                    // The receipt moved with the verified files. Never remove
                    // a published directory if its independent state changes.
                    AppUninstall.ValidateNewInstallReceipt(target,receiptHash,authenticatedHashes,authenticatedVersion);
                    AppUninstall.RequireExactNewInstallTree(target);
                    AppUninstall.ReadReceipt(target);
                }
                else
                {
                    // Keep the selected directory itself; never remove
                    // unrelated files, even on a late installation failure.
                    var created = new List<string>();
                    var createdIdentities=new Dictionary<string,string>(StringComparer.Ordinal);
                    try
                    {
                        foreach (string name in AppUpdate.Files)
                        {
                            string destination = Path.Combine(target, name);
                            createdIdentities.Add(name,AppUpdate.ReplaceVerifiedFile(Path.Combine(source,name),destination,authenticatedHashes[name],true,null));
                            created.Add(name);
                        }
                        foreach(var name in created)
                            AppUpdate.RequireCurrentFile(Path.Combine(target,name),authenticatedHashes[name],createdIdentities[name]);
                        AppUninstall.WriteReceipt(target,authenticatedHashes,authenticatedVersion,requireAbsent:true);
                    }
                    catch(Exception failure)
                    {
                        var errors=new List<Exception>();
                        // If a record has appeared, retain the entire state
                        // for inspection instead of contradicting the record.
                        string receipt=Path.Combine(target,AppUninstall.ReceiptName);
                        AppUpdate.RejectReparsePath(receipt);
                        if(File.Exists(receipt)||Directory.Exists(receipt))throw;
                        foreach(var name in created.AsEnumerable().Reverse())
                        {
                            try
                            {
                                string file=Path.Combine(target,name);
                                AppUpdate.RejectReparsePath(file);
                                if(!File.Exists(file)&&!Directory.Exists(file))continue;
                                AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(file,authenticatedHashes[name],createdIdentities[name]);
                            }
                            catch(Exception error){errors.Add(error);}
                        }
                        if(errors.Count!=0){errors.Insert(0,failure);throw new AggregateException("일부 신규 설치 파일의 상태가 바뀌어 원본을 보존합니다.",errors);}
                        throw;
                    }
                }
            }
        }
        [STAThread]
        static int Main(string[] args)
        {
            if(AppPrivilegePolicy.HandOffInteractive(ref args))return 0;
            int blocked=AppPrivilegePolicy.InstallerBlock(args,AppPrivilegePolicy.IsPrivileged,
                AppPrivilegePolicy.ElevatedInstallerToken);
            if(blocked!=0)
            {
                string notice=blocked==AppPrivilegePolicy.AccessDenied?
                    AppPrivilegePolicy.StandardUserNotice:
                    "지원하지 않는 설치 옵션입니다.";
                if(args.Length==0)MessageBox.Show(notice,"커캠 격납고 설치 권한",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                else Console.Error.WriteLine(notice);
                return blocked;
            }
            if (args.Length == 1 && args[0] == "--inspect-package-source")
            {
                try
                {
                    var assembly = Assembly.GetExecutingAssembly();
                    using (var manifest = assembly.GetManifestResourceStream("release.json"))
                    {
                        if (manifest == null) throw new InvalidDataException("Release manifest is missing.");
                        using (var reader = new StreamReader(manifest))
                        {
                            var release = AppUpdate.ParseAuthenticated(reader.ReadToEnd().TrimStart('\uFEFF'));
                            using (var embedded = assembly.GetManifestResourceStream("release.zip"))
                                Console.WriteLine("INSTALLER_PACKAGE_SOURCE_PASS=" +
                                    (embedded == null ? "PINNED_HTTPS_BOOTSTRAP" : "OFFLINE_EMBEDDED_ZIP") +
                                    "|VERSION=" + release.version);
                        }
                    }
                    return 0;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine("INSPECT_PACKAGE_SOURCE_FAIL=" + error.Message);
                    return 1;
                }
            }
            if (args.Length == 2 && args[0] == "--validate-target")
            {
                try { Console.WriteLine("INSTALL TARGET PASS: " + ValidateTarget(args[1])); return 0; }
                catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
            }
            string workspace=Path.Combine(Path.GetTempPath(),"hangar-installer-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            try {
                Dictionary<string,string> authenticatedHashes;
                var release=Unpack(workspace,out authenticatedHashes);
                if(args.Length==1&&args[0]=="--verify-package"){
                    Console.WriteLine("INSTALLER PACKAGE PASS: "+release.version+" / "+AppUpdate.Files.Length+" files");
                    return 0;
                }
                if(args.Length==2&&args[0]=="--elevated-install"){
                    string privilegedTarget=ValidateTarget(args[1]);
#if QUICK_UPDATE
                    RequireUpdateTarget(privilegedTarget);
#endif
                    Install(Path.Combine(workspace,"app"),privilegedTarget,Path.Combine(workspace,"previous-version"),authenticatedHashes,new Version(release.version).ToString());
                    Console.WriteLine("INSTALLER PRIVILEGED STEP PASS: "+privilegedTarget);
                    return 0;
                }
                if(args.Length==2&&args[0]=="--install-fixture"){
                    string fixture=ValidateTarget(args[1]);
                    if(File.Exists(fixture) || IsOurInstallation(fixture) ||
                        (Directory.Exists(fixture) && HasEntries(fixture)))
                        throw new IOException("Fixture must be a new or empty app directory.");
                    Install(Path.Combine(workspace,"app"),fixture,Path.Combine(workspace,"backup"),authenticatedHashes,new Version(release.version).ToString());
                    Console.WriteLine("INSTALLER FIXTURE PASS: "+fixture);return 0;
                }
                if(args.Length!=0)throw new ArgumentException("지원하지 않는 설치 옵션입니다.");
                Application.EnableVisualStyles();
                string target=ChooseTarget(release.version,Path.Combine(workspace,"app","assets","hangar.jpg"));
                if(target==null)return 0;
                string selectedTarget=target;
                target=PrepareTarget(selectedTarget,Path.GetDirectoryName(DefaultTarget),
                    (title,detail)=>AppUninstall.RecoveryChoice(title,detail,"별도 설치"));
                if(target==null)return 0;
#if QUICK_UPDATE
                if(target==selectedTarget)RequireUpdateTarget(target);
#endif
                if(CanWriteTarget(target))
                    Install(Path.Combine(workspace,"app"),target,Path.Combine(workspace,"previous-version"),authenticatedHashes,new Version(release.version).ToString());
                else if(!InstallWithAdministratorApproval(Assembly.GetExecutingAssembly().Location,target))
                    return 0;
                AppUninstall.RequireAuthenticatedInstalledRelease(target,authenticatedHashes,new Version(release.version).ToString());
                AppUninstall.Register(target);
                Type shellType=Type.GetTypeFromProgID("WScript.Shell");
                object shell=Activator.CreateInstance(shellType);
                string menu=StartMenuShortcut;
                object shortcut=shellType.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{menu});
                Type shortcutType=shortcut.GetType();
                shortcutType.InvokeMember("TargetPath",BindingFlags.SetProperty,null,shortcut,new object[]{Path.Combine(target,"CampaignHangarSetup.exe")});
                shortcutType.InvokeMember("WorkingDirectory",BindingFlags.SetProperty,null,shortcut,new object[]{target});
                shortcutType.InvokeMember("Save",BindingFlags.InvokeMethod,null,shortcut,null);
                AppUninstall.RequireAuthenticatedInstalledRelease(target,authenticatedHashes,new Version(release.version).ToString());
                Process.Start(Path.Combine(target,"CampaignHangarSetup.exe"));
                return 0;
            }catch(Exception error){
                Console.Error.WriteLine(error);
                string securityNotice = AppUpdate.SecurityBlockMessage(error);
                if(args.Length==0)MessageBox.Show("설치하지 못했습니다.\n"+(securityNotice ?? error.Message)+
                    "\n\n1. 실행 중인 격납고를 종료하고 일반 권한으로 다시 실행해 주세요. 필요한 설치 작업에 한해서만 권한 승인을 요청합니다."+
                    "\n2. Windows 보안이나 사용 중인 백신의 보호 기록에서 탐지 파일명을 확인하세요."+
                    "\n3. 탐지 원인이 확인되기 전에는 백신 실시간 감시를 끄거나 검사 예외를 만들지 마세요."+
                    "\n공식 배포본과 파일 서명을 확인하고 차단 기록을 개발자에게 전달하세요."+
                    "\n기존 설치 폴더나 사용자 데이터를 임의로 삭제하지 마세요."+
                    "\n\n복구 자료: "+workspace,"커캠 격납고 설치 · 관리자 권한 확인",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
