using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GeekCleaner
{
    /// <summary>一个文件格式或网址协议（Ext 以 . 开头的是扩展名，否则是协议，如 http）。</summary>
    class FileType
    {
        public string Ext, Desc, Group;
        public string CurProgId, CurName, CurExe;
        public bool IsProtocol { get { return !Ext.StartsWith("."); } }
    }

    /// <summary>可以打开某种格式的一个程序。</summary>
    class Handler
    {
        public string ProgId;      // 为 null 时设置前会为它新建一个
        public string Name = "", Exe, Aumid, Publisher = "";
        public RegApp Reg;         // 在“默认应用”里登记过的程序
        public bool NeedCreate, Known, Browsed;
        public HashSet<string> Exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public object IconImg;
        public string Key { get { return Exe != null && !Assoc.HostExe(Exe) ? Exe.ToLowerInvariant() : (Aumid ?? ProgId ?? "").ToLowerInvariant(); } }
    }

    /// <summary>RegisteredApplications 里登记的程序（Windows“设置 → 默认应用”列表里的那些）。</summary>
    class RegApp
    {
        public string Name, Display, CapPath;
        public bool Machine;
        public Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 扩展名/协议 → ProgId
    }

    /// <summary>
    /// 默认应用（文件关联）。修改方式：删除当前账户对这种格式的“用户选择”（UserChoice / UserChoiceLatest），
    /// 再把 HKCU\Software\Classes\.ext 的默认值指向所选程序的 ProgId，然后让资源管理器刷新。这样资源管理器、桌面、
    /// 浏览器下载等所有地方双击都会用它打开；Windows 自己的“打开方式 → 始终”以后仍然可以覆盖。
    /// 网址协议（http、https、mailto）和受 UCPD 保护的格式（http、https、.pdf）不在这里改，而是打开 Windows
    /// 设置里该程序的页面，由用户点一下确认——这是 Windows 有意保护的设置，不去绕过。
    /// </summary>
    static class Assoc
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(int flags, int str, string assoc, string extra, StringBuilder sb, ref int cch);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string src, StringBuilder sb, int cch, IntPtr reserved);
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int ev, int flags, IntPtr a, IntPtr b);

        const int F_NOTRUNCATE = 0x20, F_IGNOREUNKNOWN = 0x400, F_PROTOCOL = 0x1000;
        const int S_EXECUTABLE = 2, S_FRIENDLYAPPNAME = 4;
        const string FileExts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\";
        const string UrlAssoc = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\";
        public const string OwnPrefix = "GeekCleaner.Open.";

        public static readonly string[][] Groups = {
            new[] { L.T("网页浏览器"), L.T("http|网页链接 (http)"), L.T("https|网页链接 (https)"), L.T(".html|网页文件"), L.T(".htm|网页文件") },
            new[] { L.T("电子邮件"), L.T("mailto|邮件地址链接") },
            new[] { L.T("PDF 文档"), L.T(".pdf|PDF 文档") },
            new[] { L.T("表格"), L.T(".xlsx|Excel 工作簿"), L.T(".xls|Excel 97-2003 工作簿"), L.T(".csv|逗号分隔的表格") },
            new[] { L.T("文字文档"), L.T(".docx|Word 文档"), L.T(".doc|Word 97-2003 文档"), L.T(".rtf|RTF 富文本") },
            new[] { L.T("演示文稿"), L.T(".pptx|PowerPoint 演示文稿"), L.T(".ppt|PowerPoint 97-2003 演示文稿") },
            new[] { L.T("纯文本与代码"), L.T(".txt|文本文件"), L.T(".md|Markdown 文档"), L.T(".log|日志文件"), L.T(".json|JSON 数据"), L.T(".xml|XML 数据"), L.T(".ini|配置文件") },
            new[] { L.T("图片"), L.T(".jpg|JPEG 图片"), L.T(".jpeg|JPEG 图片"), L.T(".png|PNG 图片"), L.T(".gif|GIF 动图"), L.T(".webp|WebP 图片"), L.T(".bmp|BMP 图片"), L.T(".heic|HEIC 照片") },
            new[] { L.T("视频"), L.T(".mp4|MP4 视频"), L.T(".mkv|MKV 视频"), L.T(".avi|AVI 视频"), L.T(".mov|MOV 视频"), L.T(".wmv|WMV 视频"), L.T(".flv|FLV 视频"), L.T(".webm|WebM 视频") },
            new[] { L.T("音频"), L.T(".mp3|MP3 音频"), L.T(".flac|FLAC 无损音频"), L.T(".wav|WAV 音频"), L.T(".m4a|M4A 音频"), L.T(".aac|AAC 音频"), L.T(".ogg|OGG 音频"), L.T(".wma|WMA 音频") },
            new[] { L.T("压缩包"), L.T(".zip|ZIP 压缩包"), L.T(".rar|RAR 压缩包"), L.T(".7z|7z 压缩包"), L.T(".tar|TAR 归档"), L.T(".gz|GZ 压缩包"), L.T(".tgz|TGZ 压缩包"), L.T(".xz|XZ 压缩包"), L.T(".bz2|BZ2 压缩包") },
            new[] { L.T("电子书"), L.T(".epub|EPUB 电子书"), L.T(".mobi|MOBI 电子书") },
        };

        /// <summary>常见程序的主程序名：即使它们没有在系统里登记这种格式，也列出来供选择。</summary>
        static readonly Dictionary<string, string[]> KnownExe = new Dictionary<string, string[]> {
            { L.T("网页浏览器"), new[] { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "360se.exe", "360chrome.exe", "QQBrowser.exe", "SogouExplorer.exe", "opera.exe", "vivaldi.exe" } },
            { L.T("PDF 文档"), new[] { "SumatraPDF.exe", "Acrobat.exe", "AcroRd32.exe", "FoxitPDFReader.exe", "FoxitPhantomPDF.exe", "PDFXEdit.exe", "chrome.exe", "msedge.exe", "firefox.exe", "wps.exe" } },
            { L.T("表格"), new[] { "EXCEL.EXE", "et.exe", "wps.exe", "scalc.exe", "soffice.exe" } },
            { L.T("文字文档"), new[] { "WINWORD.EXE", "wps.exe", "swriter.exe", "soffice.exe" } },
            { L.T("演示文稿"), new[] { "POWERPNT.EXE", "wpp.exe", "wps.exe", "simpress.exe", "soffice.exe" } },
            { L.T("纯文本与代码"), new[] { "notepad++.exe", "Code.exe", "sublime_text.exe", "notepad.exe", "Typora.exe", "Obsidian.exe" } },
            { L.T("图片"), new[] { "Honeyview.exe", "i_view64.exe", "xnviewmp.exe", "ImageGlass.exe", "FastStone Image Viewer.exe", "Photoshop.exe", "mspaint.exe" } },
            { L.T("视频"), new[] { "PotPlayerMini64.exe", "PotPlayerMini.exe", "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe", "KMPlayer64X.exe", "QQPlayer.exe" } },
            { L.T("音频"), new[] { "foobar2000.exe", "PotPlayerMini64.exe", "vlc.exe", "cloudmusic.exe", "QQMusic.exe", "AIMP.exe", "MusicBee.exe", "mpv.exe" } },
            { L.T("压缩包"), new[] { "7zFM.exe", "WinRAR.exe", "Bandizip.exe", "360zip.exe", "HaoZip.exe", "PeaZip.exe" } },
            { L.T("电子书"), new[] { "SumatraPDF.exe", "calibre.exe", "ebook-viewer.exe" } },
        };

        static readonly string[] HostNames = { "rundll32.exe", "dllhost.exe", "explorer.exe", "openwith.exe", "launchwinapp.exe", "cmd.exe", "wscript.exe" };
        public static bool HostExe(string exe) { return exe != null && HostNames.Contains(Path.GetFileName(exe).ToLowerInvariant()); }

        public static List<FileType> Catalog()
        {
            var l = new List<FileType>();
            foreach (var g in Groups)
                for (int i = 1; i < g.Length; i++)
                {
                    string[] p = g[i].Split('|');
                    l.Add(new FileType { Ext = p[0], Desc = p[1], Group = g[0] });
                }
            return l;
        }

        // ------------------------------------------------------------------
        //  查询
        // ------------------------------------------------------------------

        static string Q(int flags, int what, string assoc)
        {
            try
            {
                int cch = 2048;
                var sb = new StringBuilder(cch);
                int hr = AssocQueryString(flags | F_NOTRUNCATE, what, assoc, null, sb, ref cch);
                return hr == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            catch { return null; }
        }

        public static string Indirect(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] != '@') return s;
            try
            {
                var sb = new StringBuilder(1024);
                return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
            }
            catch { return null; }
        }

        /// <summary>这种格式现在由哪个程序打开（Windows 实际会用的那个）。</summary>
        public static void Refresh(FileType t)
        {
            int f = t.IsProtocol ? F_PROTOCOL : 0;
            t.CurExe = Q(f | F_IGNOREUNKNOWN, S_EXECUTABLE, t.Ext);
            t.CurName = Q(f | F_IGNOREUNKNOWN, S_FRIENDLYAPPNAME, t.Ext);
            t.CurProgId = UserProgId(t.Ext) ?? ClassDefault(t.Ext);
            if (t.CurExe != null && Path.GetFileName(t.CurExe).Equals("OpenWith.exe", StringComparison.OrdinalIgnoreCase)) { t.CurName = null; t.CurExe = null; }
            if (string.IsNullOrEmpty(t.CurName) && t.CurExe != null) t.CurName = Path.GetFileNameWithoutExtension(t.CurExe);
        }

        /// <summary>当前账户的“用户选择”里记的 ProgId（新版 Windows 先看 UserChoiceLatest）。</summary>
        public static string UserProgId(string ext)
        {
            string b = ext.StartsWith(".") ? FileExts + ext : UrlAssoc + ext;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(b + @"\UserChoiceLatest\ProgId"))
                    if (k != null) { string v = k.GetValue("ProgId") as string; if (!string.IsNullOrEmpty(v)) return v; }
                using (var k = Registry.CurrentUser.OpenSubKey(b + @"\UserChoice"))
                    if (k != null) { string v = k.GetValue("ProgId") as string; if (!string.IsNullOrEmpty(v)) return v; }
            }
            catch { }
            return null;
        }

        static string ClassDefault(string ext)
        {
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext)) return k == null ? null : k.GetValue("") as string; }
            catch { return null; }
        }

        static bool ProgIdExists(string progId)
        {
            try { using (var k = Registry.ClassesRoot.OpenSubKey(progId)) return k != null; } catch { return false; }
        }

        /// <summary>由 ProgId 得到程序名和主程序；无效（没有打开命令、主程序不存在）返回 null。</summary>
        static Handler FromProgId(string progId)
        {
            if (string.IsNullOrEmpty(progId) || !ProgIdExists(progId)) return null;
            var h = new Handler { ProgId = progId };
            try
            {
                using (var app = Registry.ClassesRoot.OpenSubKey(progId + @"\Application"))
                    if (app != null)
                    {
                        h.Aumid = app.GetValue("AppUserModelID") as string;
                        string n = Indirect(app.GetValue("ApplicationName") as string);
                        if (!string.IsNullOrEmpty(n)) h.Name = n;
                        string c = Indirect(app.GetValue("ApplicationCompany") as string);
                        if (!string.IsNullOrEmpty(c)) h.Publisher = c;
                    }
            }
            catch { }
            string exe = Q(0, S_EXECUTABLE, progId);
            if (exe != null && Path.GetFileName(exe).Equals("OpenWith.exe", StringComparison.OrdinalIgnoreCase)) exe = null;
            if (exe != null) { exe = Util.Norm(exe) ?? exe; if (!HostExe(exe) && !File.Exists(exe)) return null; }
            if (exe == null && h.Aumid == null) return null;
            h.Exe = exe;
            if (h.Name.Length == 0) h.Name = Q(0, S_FRIENDLYAPPNAME, progId) ?? "";
            FillFromExe(h);
            return h;
        }

        static void FillFromExe(Handler h)
        {
            if (h.Exe == null || !File.Exists(h.Exe)) return;
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(h.Exe);
                if (h.Name.Length == 0) h.Name = (vi.FileDescription ?? "").Trim();
                if (h.Publisher.Length == 0) h.Publisher = (vi.CompanyName ?? "").Trim();
            }
            catch { }
            if (h.Name.Length == 0) h.Name = Path.GetFileNameWithoutExtension(h.Exe);
        }

        static List<RegApp> regApps;

        public static List<RegApp> RegisteredApps()
        {
            if (regApps != null) return regApps;
            var l = new List<RegApp>();
            ReadReg(l, Registry.CurrentUser, @"Software\RegisteredApplications", false);
            ReadReg(l, Registry.LocalMachine, @"SOFTWARE\RegisteredApplications", true);
            ReadReg(l, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\RegisteredApplications", true);
            regApps = l;
            return l;
        }

        public static void ResetCache() { regApps = null; appsSupported = null; }

        static void ReadReg(List<RegApp> l, RegistryKey hive, string path, bool machine)
        {
            try
            {
                using (var k = hive.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        string cap = k.GetValue(n) as string;
                        if (string.IsNullOrEmpty(cap) || l.Any(r => r.Name == n)) continue;
                        var ra = new RegApp { Name = n, CapPath = cap, Machine = machine, Display = n };
                        try
                        {
                            using (var ck = hive.OpenSubKey(cap))
                            {
                                if (ck == null) continue;
                                string an = Indirect(ck.GetValue("ApplicationName") as string);
                                if (!string.IsNullOrEmpty(an)) ra.Display = an;
                                foreach (string sub in new[] { "FileAssociations", "URLAssociations" })
                                    using (var fk = ck.OpenSubKey(sub))
                                        if (fk != null)
                                            foreach (string e in fk.GetValueNames())
                                            {
                                                string pid = fk.GetValue(e) as string;
                                                if (!string.IsNullOrEmpty(pid) && !ra.Map.ContainsKey(e)) ra.Map[e] = pid;
                                            }
                            }
                        }
                        catch { }
                        l.Add(ra);
                    }
                }
            }
            catch { }
        }

        static Dictionary<string, List<string>> appsSupported; // 扩展名 → Applications\xxx.exe

        static List<string> ApplicationsFor(string ext)
        {
            if (appsSupported == null)
            {
                var d = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using (var ak = Registry.ClassesRoot.OpenSubKey("Applications"))
                        if (ak != null)
                            foreach (string exe in ak.GetSubKeyNames())
                                try
                                {
                                    using (var st = ak.OpenSubKey(exe + @"\SupportedTypes"))
                                        if (st != null)
                                            foreach (string e in st.GetValueNames())
                                            {
                                                List<string> lst;
                                                if (!d.TryGetValue(e, out lst)) d[e] = lst = new List<string>();
                                                lst.Add(@"Applications\" + exe);
                                            }
                                }
                                catch { }
                }
                catch { }
                appsSupported = d;
            }
            List<string> r;
            return appsSupported.TryGetValue(ext, out r) ? r : new List<string>();
        }

        /// <summary>能打开这种格式的程序：系统里登记过的、打开方式列表里的、以及本机装了的常见程序。</summary>
        public static List<Handler> Candidates(FileType t, List<AppEntry> apps)
        {
            var map = new Dictionary<string, Handler>();
            string ext = t.Ext;
            Action<Handler, RegApp> add = (h, ra) =>
            {
                if (h == null) return;
                if (h.Exe != null && h.Exe.IndexOf("GeekCleaner", StringComparison.OrdinalIgnoreCase) >= 0) return;
                Handler old;
                if (map.TryGetValue(h.Key, out old))
                {
                    if (old.Reg == null && ra != null) { old.Reg = ra; old.ProgId = h.ProgId; old.NeedCreate = false; }
                    else if (old.NeedCreate && h.ProgId != null) { old.ProgId = h.ProgId; old.NeedCreate = false; }
                    old.Exts.Add(ext);
                    return;
                }
                h.Reg = ra;
                if (ra != null && (h.Name.Length == 0 || h.Name == Path.GetFileNameWithoutExtension(h.Exe ?? ""))) h.Name = ra.Display;
                h.Exts.Add(ext);
                map[h.Key] = h;
            };

            foreach (var ra in RegisteredApps())
            {
                string pid;
                if (ra.Map.TryGetValue(ext, out pid)) add(FromProgId(pid), ra);
            }
            if (t.IsProtocol) return Sorted(map, t);

            var progIds = new List<string>();
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext + @"\OpenWithProgids")) if (k != null) progIds.AddRange(k.GetValueNames()); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext + @"\OpenWithProgids")) if (k != null) progIds.AddRange(k.GetValueNames()); } catch { }
            string cd = ClassDefault(ext);
            if (cd != null) progIds.Add(cd);
            string up = UserProgId(ext);
            if (up != null) progIds.Add(up);
            foreach (string pid in progIds.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)) add(FromProgId(pid), null);

            var appKeys = new List<string>(ApplicationsFor(ext));
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext + @"\OpenWithList")) if (k != null) foreach (string n in k.GetSubKeyNames()) appKeys.Add(@"Applications\" + n); } catch { }
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext + @"\OpenWithList"))
                    if (k != null)
                        foreach (string n in k.GetValueNames())
                        {
                            if (n.Equals("MRUList", StringComparison.OrdinalIgnoreCase)) continue;
                            string exe = k.GetValue(n) as string;
                            if (!string.IsNullOrEmpty(exe) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) appKeys.Add(@"Applications\" + exe);
                        }
            }
            catch { }
            foreach (string ak in appKeys.Distinct(StringComparer.OrdinalIgnoreCase)) add(FromProgId(ak), null);

            // 本机装了、但没有登记这种格式的常见程序
            string[] known;
            if (KnownExe.TryGetValue(t.Group, out known))
                foreach (string exeName in known)
                {
                    string path = FindExe(exeName, apps);
                    if (path == null) continue;
                    var h = new Handler { Exe = path, NeedCreate = true, Known = true };
                    var app = apps == null ? null : apps.FirstOrDefault(a => a.MainExe != null && a.MainExe.Equals(path, StringComparison.OrdinalIgnoreCase));
                    if (app != null) { h.Name = app.Name; h.Publisher = app.Publisher; }
                    FillFromExe(h);
                    add(h, null);
                }
            return Sorted(map, t);
        }

        static List<Handler> Sorted(Dictionary<string, Handler> map, FileType t)
        {
            string cur = t.CurExe == null ? null : t.CurExe.ToLowerInvariant();
            return map.Values.OrderBy(h => h.Exe != null && h.Exe.ToLowerInvariant() == cur ? 0 : 1)
                             .ThenBy(h => h.Reg != null ? 0 : h.NeedCreate ? 2 : 1)
                             .ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static Dictionary<string, string> exeCache;

        public static string FindExe(string exeName, List<AppEntry> apps)
        {
            if (exeCache == null) exeCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string r;
            if (exeCache.TryGetValue(exeName, out r)) return r;
            r = null;
            if (apps != null)
            {
                var a = apps.FirstOrDefault(x => x.MainExe != null && Path.GetFileName(x.MainExe).Equals(exeName, StringComparison.OrdinalIgnoreCase) && File.Exists(x.MainExe));
                if (a != null) r = a.MainExe;
                if (r == null)
                    foreach (var x in apps)
                    {
                        if (x.Kind == AppKind.Store || x.InstallLocation == null) continue;
                        foreach (string sub in new[] { "", "Application", "bin", "program" })
                        {
                            string p = Path.Combine(x.InstallLocation, sub, exeName);
                            if (File.Exists(p)) { r = p; break; }
                        }
                        if (r != null) break;
                    }
            }
            if (r == null)
                foreach (string pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.System) })
                {
                    if (string.IsNullOrEmpty(pf)) continue;
                    string p = Path.Combine(pf, exeName);
                    if (File.Exists(p)) { r = p; break; }
                }
            if (r == null)
            {
                // App Paths 登记
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName))
                        if (k != null) { string p = Util.Norm(k.GetValue("") as string); if (p != null && File.Exists(p)) r = p; }
                }
                catch { }
            }
            exeCache[exeName] = r;
            return r;
        }

        public static void ResetExeCache() { exeCache = null; }

        public static Handler FromExe(string exe)
        {
            var h = new Handler { Exe = exe, NeedCreate = true, Browsed = true };
            FillFromExe(h);
            return h;
        }

        // ------------------------------------------------------------------
        //  修改
        // ------------------------------------------------------------------

        static bool? ucpd;
        /// <summary>UCPD（用户选择保护驱动）在运行时，http、https、.pdf 的默认程序只能在 Windows 设置里改。</summary>
        public static bool UcpdActive
        {
            get
            {
                if (ucpd == null)
                {
                    bool on = false;
                    try
                    {
                        using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\UCPD"))
                            if (k != null) { object s = k.GetValue("Start"); on = !(s is int) || (int)s != 4; }
                    }
                    catch { }
                    ucpd = on;
                }
                return ucpd.Value;
            }
        }

        static readonly string[] UcpdTypes = { "http", "https", ".pdf" };

        /// <summary>这种格式只能在 Windows 设置里改（网址协议，或受 UCPD 保护）。</summary>
        public static bool NeedsSettings(FileType t)
        {
            return t.IsProtocol || (UcpdActive && UcpdTypes.Contains(t.Ext.ToLowerInvariant()));
        }

        /// <summary>Windows 设置里该程序的“默认应用”页面。</summary>
        public static string SettingsUri(Handler h)
        {
            if (h != null && h.Reg != null)
                return "ms-settings:defaultapps?registeredApp" + (h.Reg.Machine ? "Machine" : "User") + "=" + Uri.EscapeDataString(h.Reg.Name);
            return "ms-settings:defaultapps";
        }

        /// <summary>为没有 ProgId 的程序新建一个（HKCU\Software\Classes\GeekCleaner.Open.xxx）。</summary>
        public static string EnsureProgId(Handler h)
        {
            if (!h.NeedCreate && h.ProgId != null) return h.ProgId;
            string id = OwnName(h.Exe);
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + id))
            {
                k.SetValue("", h.Name);
                using (var di = k.CreateSubKey("DefaultIcon")) di.SetValue("", "\"" + h.Exe + "\",0");
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + h.Exe + "\" \"%1\"");
                using (var a = k.CreateSubKey("Application"))
                {
                    a.SetValue("ApplicationName", h.Name);
                    if (h.Publisher.Length > 0) a.SetValue("ApplicationCompany", h.Publisher);
                }
            }
            h.ProgId = id;
            h.NeedCreate = false;
            return id;
        }

        const string Toasts = @"Software\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts";

        /// <summary>
        /// 没有“用户选择”时，这种格式下还有 Windows 没提示过的程序，双击就会弹出“你要如何打开这个文件”。
        /// 用户刚在 GeekCleaner 里选过程序，所以把这种格式下登记的程序都记为“已提示过”（ApplicationAssociationToasts 里的 ProgId_扩展名 = 0）。
        /// </summary>
        static void MarkNotified(string ext, string pid)
        {
            var ids = new List<string> { pid };
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext + @"\OpenWithProgids")) if (k != null) ids.AddRange(k.GetValueNames()); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext + @"\OpenWithProgids")) if (k != null) ids.AddRange(k.GetValueNames()); } catch { }
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext + @"\OpenWithList")) if (k != null) foreach (string n in k.GetSubKeyNames()) ids.Add(@"Applications\" + n); } catch { }
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext + @"\OpenWithList"))
                    if (k != null)
                        foreach (string n in k.GetValueNames())
                        {
                            string exe = k.GetValue(n) as string;
                            if (!n.Equals("MRUList", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(exe)) ids.Add(@"Applications\" + exe);
                        }
            }
            catch { }
            foreach (string a in ApplicationsFor(ext)) ids.Add(a);
            try
            {
                using (var t = Registry.CurrentUser.CreateSubKey(Toasts))
                    foreach (string id in ids.Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                        if (t.GetValue(id + "_" + ext) == null) t.SetValue(id + "_" + ext, 0, RegistryValueKind.DWord);
            }
            catch { }
        }

        static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Util.BackupRoot);
                File.AppendAllText(Path.Combine(Util.BackupRoot, "default-apps.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + line + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// Windows 10/11 不接受第三方程序直接写入的“用户选择”（UserChoice / UserChoiceLatest 带校验值，防止流氓软件劫持），
        /// 所以这里只做 Windows 允许的事：把程序登记为这种格式的可选程序（ProgId、OpenWithProgids、RegisteredApplications），
        /// 不删除、不伪造用户原来的选择。登记后如果 Windows 已经用它打开（这种格式没有别的选择时）就完成了；
        /// 否则返回 NeedConfirm，由界面打开 Windows 自己的“打开方式”窗口，用户点一下“始终使用”即可。
        /// </summary>
        public const string NeedConfirm = "\u0001confirm";

        public static string Set(FileType t, Handler h)
        {
            if (h.Exe == null && h.Aumid == null) return L.T("这个程序信息不完整。");
            string ext = t.Ext;
            string old = UserProgId(ext) ?? ClassDefault(ext) ?? "";
            string pid;
            try { pid = EnsureProgId(h); }
            catch (Exception ex) { return L.F("无法登记程序：{0}", ex.Message); }

            if (!t.IsProtocol)
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext))
                    {
                        k.SetValue("", pid);
                        using (var ow = k.CreateSubKey("OpenWithProgids")) ow.SetValue(pid, "");
                    }
                    using (var ow = Registry.CurrentUser.CreateSubKey(FileExts + ext + @"\OpenWithProgids")) ow.SetValue(pid, "");
                }
                catch (Exception ex) { return L.F("写入失败：{0}", ex.Message); }
                MarkNotified(ext, pid);
            }
            try { RegisterCapability(h, ext, pid); } catch { }
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }  // SHCNE_ASSOCCHANGED
            Log(ext + "\t" + old + "\t→\t" + pid + "\t" + (h.Exe ?? h.Aumid));
            return Effective(t, h, pid) ? null : NeedConfirm;
        }

        /// <summary>Windows 现在是否已经用 h 打开这种格式。</summary>
        public static bool Effective(FileType t, Handler h, string pid)
        {
            Refresh(t);
            string want = h.Exe;
            if (want != null && !HostExe(want))
                return t.CurExe != null && string.Equals(Util.Norm(t.CurExe) ?? t.CurExe, Util.Norm(want) ?? want, StringComparison.OrdinalIgnoreCase);
            return pid != null && t.CurProgId != null && t.CurProgId.Equals(pid, StringComparison.OrdinalIgnoreCase);
        }

        const string OwnCaps = @"Software\GeekCleaner\Capabilities\";

        /// <summary>
        /// Windows 设置里每个“已注册应用”有自己的默认应用页，列出它登记过的格式，可以一键「设为默认值」。
        /// 程序自己登记过这种格式时用它自己的页；没有的（例如 7-Zip 不登记）由 GeekCleaner 以
        /// GeekCleaner.Open.&lt;程序名&gt; 的名字替它登记一份，只列用户在 GeekCleaner 里为它选过的格式。
        /// </summary>
        static void RegisterCapability(Handler h, string ext, string pid)
        {
            if (h.Reg != null && h.Reg.Map.ContainsKey(ext)) return;
            if (h.Exe == null || pid == null) return;
            string name = OwnName(h.Exe);
            string path = OwnCaps + name;
            using (var c = Registry.CurrentUser.CreateSubKey(path))
            {
                c.SetValue("ApplicationName", h.Name);
                c.SetValue("ApplicationDescription", L.F("{0}（由 GeekCleaner 登记）", h.Name));
                using (var fa = c.CreateSubKey(ext.StartsWith(".") ? "FileAssociations" : "URLAssociations")) fa.SetValue(ext, pid);
            }
            using (var r = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications")) r.SetValue(name, path);
            regApps = null;
            h.Reg = RegisteredApps().FirstOrDefault(x => x.Name == name) ?? new RegApp { Name = name, Display = h.Name, CapPath = path };
        }

        static string OwnName(string exe) { return OwnPrefix + Regex.Replace(Path.GetFileNameWithoutExtension(exe), @"[^\w\-\.]", "_"); }

        /// <summary>设置前的 ProgId（来自 Backups\default-apps.log 最后一次修改这个格式的记录）。</summary>
        public static string Previous(string ext)
        {
            try
            {
                string f = Path.Combine(Util.BackupRoot, "default-apps.log");
                if (!File.Exists(f)) return null;
                foreach (string line in File.ReadAllLines(f, Encoding.UTF8).Reverse())
                {
                    string[] p = line.Split('\t');
                    if (p.Length >= 5 && p[1].Equals(ext, StringComparison.OrdinalIgnoreCase)) return p[2].Length > 0 ? p[2] : null;
                }
            }
            catch { }
            return null;
        }

        public static Handler HandlerFor(string progId) { return FromProgId(progId); }

        /// <summary>诊断用：列出一种格式在注册表里的关联状态。</summary>
        public static string Diag(string ext)
        {
            var sb = new StringBuilder();
            sb.Append("EXE=" + (Q(0, S_EXECUTABLE, ext) ?? "null") + " | EXE(ignoreunknown)=" + (Q(F_IGNOREUNKNOWN, S_EXECUTABLE, ext) ?? "null") + " | CMD=" + (Q(0, 1, ext) ?? "null"));
            sb.Append(" | HKCR default=" + (ClassDefault(ext) ?? "null"));
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext)) sb.Append(" | HKCU default=" + (k == null ? "null" : k.GetValue("") as string)); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext)) sb.Append(" | FileExts subkeys=" + (k == null ? "-" : string.Join(",", k.GetSubKeyNames()))); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(FileExts + ext + @"\OpenWithProgids")) sb.Append(" | FE OWP=" + (k == null ? "-" : string.Join(",", k.GetValueNames()))); } catch { }
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext + @"\OpenWithProgids")) sb.Append(" | HKCR OWP=" + (k == null ? "-" : string.Join(",", k.GetValueNames()))); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(Toasts)) if (k != null) sb.Append(" | toasts=" + string.Join(",", k.GetValueNames().Where(n => n.EndsWith("_" + ext)))); } catch { }
            return sb.ToString();
        }
    }
}
