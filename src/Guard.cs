using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GeekCleaner
{
    /// <summary>Steam 游戏的清单信息（steamapps\appmanifest_&lt;id&gt;.acf）。</summary>
    class SteamManifest
    {
        public string AppId, Name, InstallDir, Library;
        public long SizeOnDisk;
        public DateTime LastPlayed = DateTime.MinValue, LastUpdated = DateTime.MinValue;
        public string FullPath { get { return Path.Combine(Library, "steamapps", "common", InstallDir); } }
    }

    /// <summary>
    /// 删除前的最后一道安全检查。
    /// 2026-12-05 事故：卸载一个 Steam 游戏时，安装目录被错误推断成 Steam 根目录 E:\steam 并被整体删除（约 470 GB）。
    /// 本类负责：识别游戏平台/启动器的根目录和游戏库（永不整体删除、永不当作某个程序的安装目录），
    /// 以及判断一个文件夹能不能作为“整个删除”的目标（不能包含其他程序的安装目录）。
    /// </summary>
    static class Guard
    {
        static List<string> roots;
        static List<string> steamLibs;
        static readonly object sync = new object();

        /// <summary>扫描到的全部程序（用于判断一个文件夹里是否还装着别的程序）。由 AppScanner.ScanAll 设置。</summary>
        public static List<AppEntry> KnownApps = new List<AppEntry>();

        // 这些程序是“宿主”：它们的卸载命令只是把卸载请求转交给平台，所在目录绝不是被卸载程序的安装目录
        static readonly HashSet<string> HostExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "steam.exe", "steamservice.exe", "epicgameslauncher.exe", "upc.exe", "ubisoftconnect.exe", "uplay.exe",
            "eadesktop.exe", "origin.exe", "battle.net.exe", "battle.net launcher.exe", "agent.exe", "galaxyclient.exe",
            "wegame.exe", "tgp_daemon.exe", "wegamelauncher.exe", "rockstarservice.exe", "launcher.exe",
            "msiexec.exe", "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "explorer.exe", "wscript.exe",
            "cscript.exe", "mshta.exe", "regsvr32.exe", "dism.exe", "dotnet.exe", "javaw.exe", "java.exe", "python.exe",
            "pythonw.exe", "node.exe", "winget.exe", "choco.exe", "scoop.exe", "mumuinstaller.exe"
        };

        // 平台/游戏库的典型文件夹名（在盘符根目录或 Program Files 下）
        static readonly string[] LibNames = {
            "Steam", "SteamLibrary", "Epic Games", "WeGameApps", "WeGame", "XboxGames", "GOG Games", "GOG Galaxy",
            "EA Games", "Origin Games", "Ubisoft", "Ubisoft Game Launcher", "Battle.net", "Riot Games", "Games", "Game", L.T("游戏")
        };

        public static void Reset() { lock (sync) { roots = null; steamLibs = null; } }

        static string RegStr(RegistryHive hive, RegistryView view, string path, string name)
        {
            try
            {
                using (var bk = RegistryKey.OpenBaseKey(hive, view))
                using (var k = bk.OpenSubKey(path))
                    return k == null ? null : k.GetValue(name) as string;
            }
            catch { return null; }
        }

        static void AddDir(List<string> l, string p)
        {
            p = Util.Norm(p == null ? null : p.Replace('/', '\\'));
            if (p == null || p.Length <= 3) return;
            if (!l.Contains(p, StringComparer.OrdinalIgnoreCase)) l.Add(p);
        }

        /// <summary>所有 Steam 游戏库（含 Steam 自身目录）。</summary>
        public static List<string> SteamLibraries()
        {
            lock (sync)
            {
                if (steamLibs != null) return steamLibs;
                var l = new List<string>();
                var steamRoots = new List<string>();
                AddDir(steamRoots, RegStr(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Valve\Steam", "SteamPath"));
                AddDir(steamRoots, RegStr(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"));
                AddDir(steamRoots, RegStr(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath"));
                foreach (string d in Util.FixedDrives())
                    foreach (string n in new[] { "Steam", "SteamLibrary", @"Program Files (x86)\Steam", @"Program Files\Steam", @"Games\Steam", @"Games\SteamLibrary" })
                        if (Directory.Exists(Path.Combine(d, n, "steamapps"))) AddDir(steamRoots, Path.Combine(d, n));
                foreach (string r in steamRoots)
                {
                    AddDir(l, r);
                    try
                    {
                        string vdf = Path.Combine(r, "steamapps", "libraryfolders.vdf");
                        if (!File.Exists(vdf)) continue;
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            AddDir(l, m.Groups[1].Value.Replace("\\\\", "\\"));
                    }
                    catch { }
                }
                steamLibs = l.Where(Directory.Exists).ToList();
                return steamLibs;
            }
        }

        /// <summary>按 AppID 查找 Steam 游戏清单，找不到返回 null。</summary>
        public static SteamManifest FindSteamManifest(string appId)
        {
            foreach (string lib in SteamLibraries())
            {
                string f = Path.Combine(lib, "steamapps", "appmanifest_" + appId + ".acf");
                if (!File.Exists(f)) continue;
                try
                {
                    string t = File.ReadAllText(f);
                    var m = new SteamManifest { AppId = appId, Library = lib };
                    m.Name = Vdf(t, "name");
                    m.InstallDir = Vdf(t, "installdir");
                    long v;
                    if (long.TryParse(Vdf(t, "SizeOnDisk"), out v)) m.SizeOnDisk = v;
                    if (long.TryParse(Vdf(t, "LastPlayed"), out v) && v > 0) m.LastPlayed = Unix(v);
                    if (long.TryParse(Vdf(t, "LastUpdated"), out v) && v > 0) m.LastUpdated = Unix(v);
                    if (string.IsNullOrEmpty(m.InstallDir) || m.InstallDir.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || m.InstallDir.Contains("..")) continue;
                    return m;
                }
                catch { }
            }
            return null;
        }

        static DateTime Unix(long s) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(s).ToLocalTime(); }

        static string Vdf(string text, string key)
        {
            Match m = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// 平台、启动器和游戏库的根目录：这些目录以及它们的 steamapps、common 等容器目录永远不能整体删除，
        /// 也不能被当作某个程序的安装目录。
        /// </summary>
        public static List<string> LauncherRoots()
        {
            lock (sync) if (roots != null) return roots;
            var l = new List<string>();
            foreach (string lib in SteamLibraries())
            {
                AddDir(l, lib);
                AddDir(l, Path.Combine(lib, "steamapps"));
                AddDir(l, Path.Combine(lib, "steamapps", "common"));
                AddDir(l, Path.Combine(lib, "steamapps", "workshop"));
                AddDir(l, Path.Combine(lib, "steamapps", "workshop", "content"));
                AddDir(l, Path.Combine(lib, "steam"));
                AddDir(l, Path.Combine(lib, "steam", "games"));
                AddDir(l, Path.Combine(lib, "userdata"));
                AddDir(l, Path.Combine(lib, "config"));
            }
            AddDir(l, RegStr(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Epic Games\EpicGamesLauncher", "AppDataPath"));
            AddDir(l, RegStr(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Tencent\WeGame", "InstallPath"));
            AddDir(l, RegStr(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Ubisoft\Launcher", "InstallDir"));
            AddDir(l, RegStr(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client"));
            foreach (string d in Util.FixedDrives())
                foreach (string n in LibNames)
                {
                    string p = Path.Combine(d, n);
                    if (Directory.Exists(p)) AddDir(l, p);
                    string pf = Path.Combine(d, "Program Files (x86)", n);
                    if (Directory.Exists(pf)) AddDir(l, pf);
                    string pf64 = Path.Combine(d, "Program Files", n);
                    if (Directory.Exists(pf64)) AddDir(l, pf64);
                }
            lock (sync) roots = l;
            return l;
        }

        public static bool IsLauncherRoot(string p)
        {
            p = Util.Norm(p);
            if (p == null) return false;
            foreach (string r in LauncherRoots())
                if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>卸载命令是不是“转交给平台”的形式（steam://、uplay:// 等），或者卸载程序本身是平台/系统宿主。</summary>
        public static bool IsHostedUninstall(string exe, string args)
        {
            if (args != null && Regex.IsMatch(args, @"\b[a-z][a-z0-9+\-.]{1,30}://", RegexOptions.IgnoreCase)) return true;
            if (exe == null) return false;
            string n = Path.GetFileName(exe.Trim().Trim('"'));
            if (HostExes.Contains(n)) return true;
            string dir = Util.Norm(Path.GetDirectoryName(exe.Trim().Trim('"')));
            if (dir != null && (IsLauncherRoot(dir) || dir.IndexOf("\\Package Cache", StringComparison.OrdinalIgnoreCase) >= 0 ||
                dir.IndexOf("\\Installer", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            return false;
        }

        static string Fold(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static readonly HashSet<string> WeakTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "the", "and", "for", "app", "pro", "free", "edition", "version", "client", "setup", "tool", "tools", "game",
            "games", "demo", "launcher", "update", "studio", "player", "software", "program", "windows", "win", "x64", "x86"
        };

        // 平台名本身不能作为“相像”的依据（否则任何 Steam 游戏都会和 steam 文件夹相像）
        static readonly HashSet<string> LauncherWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "steam", "steamapps", "steamlibrary", "common", "epic", "epicgames", "wegame", "wegameapps", "origin", "uplay", "ubisoft",
            "battlenet", "blizzard", "gog", "galaxy", "xbox", "xboxgames", "microsoft", "program", "programs", "files", "data"
        };

        /// <summary>文件夹名和程序名/发布者是否相像（推断出的安装目录必须相像才可信）。</summary>
        public static bool NameLike(string dir, AppEntry a)
        {
            string dn = Fold(Path.GetFileName(dir));
            if (dn.Length < 2) return false;
            var tokens = new List<string>();
            // 卸载项键名只有在不是平台编号（Steam App 123、{GUID}）时才参与比较
            string key = a.KeyName ?? "";
            if (Regex.IsMatch(key, @"^(Steam App \d+|\{[0-9A-Fa-f\-]+\}.*|[0-9A-Fa-f\-]{20,})$", RegexOptions.IgnoreCase)) key = "";
            foreach (string src in new[] { LeftoverScanner.CleanName(a.Name), key })
                foreach (string t in Regex.Split(src, @"[\s\-_\.\(\)\[\]（）：:，,·&+/\\]+"))
                {
                    string f = Fold(t);
                    bool cjk = f.Any(c => c >= 0x2E80);
                    if (f.Length >= (cjk ? 2 : 3) && !WeakTokens.Contains(f) && !f.All(char.IsDigit) && !LauncherWords.Contains(f)) tokens.Add(f);
                }
            string whole = Fold(LeftoverScanner.CleanName(a.Name));
            if (whole.Length >= 3) tokens.Add(whole);
            foreach (string t in tokens)
            {
                if (dn.Contains(t)) return true;
                if (dn.Length >= 4 && t.Contains(dn)) return true;
            }
            return false;
        }

        /// <summary>不依赖程序列表的快速检查：不是平台目录、也不含平台结构。</summary>
        public static bool CheckWholeDirQuiet(string dir)
        {
            string p = Util.Norm(dir);
            if (p == null || !Util.IsSafePath(p)) return false;
            foreach (string r in LauncherRoots()) if (Util.IsUnder(r, p)) return false;
            try { if (Directory.Exists(Path.Combine(p, "steamapps")) || File.Exists(Path.Combine(p, "steam.exe"))) return false; } catch { }
            return true;
        }

        /// <summary>
        /// 判断一个文件夹能不能整个删除。返回 0 = 可以；1 = 需要用户特别确认（默认不勾选）；2 = 拒绝。
        /// self 是正在卸载的程序（可为 null）。
        /// </summary>
        public static int CheckWholeDir(string dir, AppEntry self, out string why)
        {
            why = "";
            string p = Util.Norm(dir);
            if (p == null || !Util.IsSafePath(p)) { why = L.T("系统或受保护的目录"); return 2; }
            foreach (string r in LauncherRoots())
            {
                if (Util.IsUnder(r, p)) { why = L.F("是游戏平台/游戏库目录（{0}）或其上级", r); return 2; }
            }
            // 含有 steamapps 之类的平台结构
            try
            {
                if (Directory.Exists(Path.Combine(p, "steamapps")) || File.Exists(Path.Combine(p, "steam.exe")) ||
                    File.Exists(Path.Combine(p, "libraryfolder.vdf")))
                { why = L.T("里面是 Steam 平台或游戏库"); return 2; }
            }
            catch { }
            // 里面还装着别的程序
            List<AppEntry> apps;
            lock (sync) apps = KnownApps;
            foreach (var o in apps)
            {
                if (o == self || o.InstallLocation == null || o.LocationGuessed) continue;
                if (self != null && string.Equals(o.InstallLocation, self.InstallLocation, StringComparison.OrdinalIgnoreCase)) continue;
                if (Util.IsUnder(o.InstallLocation, p))
                {
                    why = L.F("里面还装着其他程序「{0}」", o.Name);
                    return 2;
                }
            }
            return 0;
        }
    }
}
