using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace GeekCleaner
{
    /// <summary>
    /// 开发用自检：GeekCleaner.exe --selftest &lt;报告文件&gt;
    /// 全部是只读检查（唯一的写操作是在报告文件旁边建测试文件夹，做一次隔离区移入 / 恢复 / 删除的往返）。
    /// 重点复现 2026-12-05 事故：Steam 游戏的安装目录不能被推断成 Steam 根目录，残留扫描不能把平台目录列为删除对象。
    /// </summary>
    static class SelfTest
    {
        static StringBuilder log;
        static int fails;

        static void Check(bool ok, string what)
        {
            log.AppendLine((ok ? "[PASS] " : "[FAIL] ") + what);
            if (!ok) fails++;
        }

        static void Info(string s) { log.AppendLine("       " + s); }

        public static int Run(string reportPath)
        {
            log = new StringBuilder();
            fails = 0;
            log.AppendLine("GeekCleaner self-test  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            try { Body(reportPath); }
            catch (Exception ex) { fails++; log.AppendLine("[FAIL] 异常: " + ex); }
            log.AppendLine(fails == 0 ? "RESULT: ALL PASS" : "RESULT: " + fails + " FAIL");
            File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8);
            return fails == 0 ? 0 : 1;
        }

        static void Body(string reportPath)
        {
            // ---- 1. 纯逻辑 ----
            Check(Util.ContainsPath(@"""C:\App\a.exe""", @"C:\App") && !Util.ContainsPath(@"C:\App2\a.exe", @"C:\App"), "ContainsPath 要求路径边界");
            Check(!Util.IsSafePath(@"C:\") && !Util.IsSafePath(@"C:\Windows") && !Util.IsSafePath(@"C:\Program Files") &&
                  !Util.IsSafePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "IsSafePath 拒绝盘符根、Windows、Program Files、用户目录");
            Check(Guard.IsHostedUninstall(@"E:\steam\steam.exe", "steam://uninstall/1732740"), "steam://uninstall 识别为平台转交的卸载");
            Check(Guard.IsHostedUninstall(@"C:\Windows\System32\MsiExec.exe", "/X{GUID}"), "msiexec 识别为宿主");
            Check(!Guard.IsHostedUninstall(@"D:\Tools\Foo\unins000.exe", ""), "普通卸载程序不是宿主");
            var fake = new AppEntry { Name = "樱姬", KeyName = "Steam App 1732740" };
            Check(!Guard.NameLike(@"E:\steam", fake), "“樱姬”和文件夹 steam 不相像");
            Check(Guard.NameLike(@"E:\steam\steamapps\common\wallpaper_engine", new AppEntry { Name = "Wallpaper Engine：壁纸引擎" }), "Wallpaper Engine 与 wallpaper_engine 相像");
            Check(LeftoverScanner.CleanName("Foo Bar 1.2.3 (x64)") == "Foo Bar", "CleanName 去掉版本和位数");

            // ---- 2. 平台目录保护 ----
            var libs = Guard.SteamLibraries();
            Info("Steam 游戏库: " + (libs.Count == 0 ? "（本机未发现）" : string.Join(" | ", libs)));
            foreach (string lib in libs)
            {
                Check(!Util.IsSafePath(lib), "游戏库根目录不可整体删除: " + lib);
                Check(!Util.IsSafePath(Path.Combine(lib, "steamapps")), "steamapps 不可整体删除: " + lib);
                Check(!Util.IsSafePath(Path.Combine(lib, "steamapps", "common")), "steamapps\\common 不可整体删除: " + lib);
                string why;
                Check(Guard.CheckWholeDir(lib, null, out why) == 2, "CheckWholeDir 拒绝 " + lib + "（" + why + "）");
            }
            Check(!Util.IsSafePath(@"E:\steam"), @"E:\steam（事故目录）不可整体删除");

            // ---- 3. 真实程序列表 ----
            var apps = AppScanner.ScanAll();
            Info("检索到程序 " + apps.Count + " 个");
            var roots = Guard.LauncherRoots();
            var badLoc = apps.Where(a => a.InstallLocation != null && roots.Any(r => Util.IsUnder(r, a.InstallLocation)) &&
                                         a.Name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) < 0 || (a.Launcher == "Steam" && a.InstallLocation != null &&
                                         a.InstallLocation.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) < 0)).ToList();
            foreach (var a in badLoc) Info("  安装目录指向平台目录: " + a.Name + " → " + a.InstallLocation);
            Check(badLoc.Count == 0, "除 Steam 客户端自己外，没有程序的安装目录是平台目录或其上级；Steam 游戏只认 steamapps\\common 下的目录");
            var steamApps = apps.Where(a => a.Launcher == "Steam").ToList();
            Info("Steam 卸载条目 " + steamApps.Count + " 个，其中找到游戏文件夹的 " + steamApps.Count(a => a.InstallLocation != null) + " 个");
            foreach (var a in steamApps.Where(a => a.InstallLocation != null).Take(8)) Info("  " + a.Name + " → " + a.InstallLocation + "（" + a.LocationNote + "）");
            var guessed = apps.Where(a => a.LocationGuessed).ToList();
            Info("推断安装目录的程序 " + guessed.Count + " 个");
            foreach (var a in guessed.Take(15)) Info("  " + a.Name + " → " + a.InstallLocation + "（" + a.LocationNote + "）");
            Check(guessed.All(a => Guard.NameLike(a.InstallLocation, a)), "所有推断出的安装目录都和程序名相像");
            var pf = AppScanner.ReadPrefetch();
            Info("Prefetch 记录 " + pf.Count + " 条（需要管理员权限，非管理员读不到）");
            var swE = System.Diagnostics.Stopwatch.StartNew();
            foreach (var a in apps) { AppScanner.Enrich(a, pf); AppScanner.Advise(a); Knowledge.Classify(a); }
            Info("补充详细信息用时 " + swE.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
            foreach (var a in apps.Where(x => x.Category == "其他").Take(60))
                Info("  未识别: " + a.Name + " | " + a.Publisher + " | " + (a.MainExe != null ? Path.GetFileName(a.MainExe) : "") + " | " + a.Function);
            var byCat = apps.GroupBy(a => a.Category).OrderByDescending(g => g.Count());
            Info("功能分类: " + string.Join("，", byCat.Select(g => g.Key + " " + g.Count())));
            Info("重要级别: " + string.Join("，", Enumerable.Range(0, 4).Select(i => Knowledge.LevelNames[i] + " " + apps.Count(a => a.Importance == i))));
            Check(apps.All(a => a.Function.Length > 0), "每个程序都有功能说明");

            // ---- 4. 复现事故：伪造“樱姬”的卸载条目（注册表里的安装目录已不存在，卸载命令是 steam://） ----
            string steamExe = libs.Select(l => Path.Combine(l, "steam.exe")).FirstOrDefault(File.Exists) ?? @"E:\steam\steam.exe";
            var sakura = new AppEntry
            {
                Name = "樱姬", KeyName = "Steam App 1732740", RegHive = null, RegPath = null, Kind = AppKind.Machine64,
                UninstallString = "\"" + steamExe + "\" steam://uninstall/1732740",
                DisplayIcon = Path.Combine(Path.GetDirectoryName(steamExe), @"steam\games\0000000000000000000000000000000000000000.ico")
            };
            var m = typeof(AppScanner).GetMethod("ResolveSteam", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            m.Invoke(null, new object[] { sakura, "1732740", Path.Combine(Path.GetDirectoryName(steamExe), @"steamapps\common\Sakura Hime") });
            Check(sakura.InstallLocation == null, "樱姬（游戏文件已不在）不再推断安装目录，得到: " + (sakura.InstallLocation ?? "null"));
            // 同样的条目如果走普通推断路径，也必须拒绝
            var g2 = new AppEntry { Name = sakura.Name, KeyName = sakura.KeyName, UninstallString = sakura.UninstallString, DisplayIcon = steamExe };
            var gm = typeof(AppScanner).GetMethod("GuessLocation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            gm.Invoke(null, new object[] { g2, null });
            Check(g2.InstallLocation == null, "普通推断也不会把 Steam 目录当成樱姬的安装目录，得到: " + (g2.InstallLocation ?? "null"));
            // 即使有人把安装目录直接设成 Steam 根目录，残留扫描也不能列出它
            var forced = new AppEntry { Name = "樱姬", KeyName = "Steam App 1732740", InstallLocation = Path.GetDirectoryName(steamExe), LocationGuessed = true, Kind = AppKind.Machine64 };
            var sc = new LeftoverScanner(forced);
            var items = sc.Scan(null, CancellationToken.None);
            var dirs = items.Where(i => i.Kind == LeftKind.Dir).ToList();
            foreach (var d in dirs) Info("  残留文件夹: " + d.FsPath + " " + Util.FormatSize(d.Size) + (d.Warn.Length > 0 ? " [请确认] " + d.Warn : ""));
            Check(!dirs.Any(d => roots.Any(r => Util.IsUnder(r, d.FsPath))), "强行指定 Steam 根目录时，残留清单里也没有任何平台目录");
            Check(items.Count(i => i.Kind == LeftKind.RegValue) == 0, "安装目录不可信时，不按路径匹配注册表值（事故时删掉了 Steam、WallpaperEngine 等键里的值）");
            Info("被排除的位置: " + string.Join(" | ", sc.Blocked));

            // ---- 5. 真实 Steam 游戏的残留扫描（只读） ----
            var real = steamApps.FirstOrDefault(a => a.InstallLocation != null);
            if (real != null)
            {
                var sc2 = new LeftoverScanner(real);
                var it2 = sc2.Scan(null, CancellationToken.None);
                var d2 = it2.Where(i => i.Kind == LeftKind.Dir).ToList();
                Info("真实游戏「" + real.Name + "」残留: " + it2.Count + " 项，其中文件夹 " + d2.Count + " 个");
                foreach (var d in d2) Info("  " + d.FsPath + " " + Util.FormatSize(d.Size));
                Check(d2.All(d => !roots.Any(r => Util.IsUnder(r, d.FsPath))), "真实 Steam 游戏的残留里没有平台目录");
            }

            // ---- 6. 垃圾甄别（D 盘，只读） ----
            string dDrive = Util.FixedDrives().FirstOrDefault(x => x.StartsWith("D", StringComparison.OrdinalIgnoreCase));
            if (dDrive != null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var cats = new JunkScanner().Scan(new List<string> { dDrive }, null, CancellationToken.None);
                Info("D 盘垃圾扫描 " + sw.Elapsed.TotalSeconds.ToString("0.0") + " 秒: " + string.Join("，", cats.Select(c => c.Name + " " + c.Items.Count + " 项/" + Util.FormatSize(c.Total))));
                var all = cats.SelectMany(c => c.Items).ToList();
                Check(!all.Any(i => i.Risk >= 3 && i.Checked), "「自行判断」的项目默认都不勾选");
                Check(!all.Any(i => i.FsPath.IndexOf("\\.git\\", StringComparison.OrdinalIgnoreCase) >= 0), "不列出 .git 里的文件");
                var big = all.Where(i => i.CatName.StartsWith("大文件")).ToList();
                Check(!big.Any(i => Guard.SteamLibraries().Any(l => Util.IsUnder(i.FsPath, l))), "游戏库里的大文件不列为垃圾");
                Check(all.All(i => i.Why.Length > 0), "每个垃圾项都有甄别依据");

                // ---- 7. 空间分析 + 建议 ----
                var st = DiskAnalyzer.Analyze(dDrive, null, CancellationToken.None);
                var sugg = Advisor.Build(DiskStats.Combine(new List<DiskStats> { st }), cats, apps);
                Info("D 盘清理建议 " + sugg.Count + " 条：");
                foreach (var s in sugg.Take(12)) Info("  [" + Advisor.LevelNames[s.Level] + "] " + s.Title + "  " + (s.Size > 0 ? Util.FormatSize(s.Size) : ""));
                Check(!sugg.Any(s => s.Kind == 2 && s.Ref is string && Guard.SteamLibraries().Any(l => Util.IsUnder((string)s.Ref, l))), "建议里没有游戏库里的文件");
            }

            // ---- 8. 隔离区往返（只动测试文件） ----
            string baseDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "qtest_" + DateTime.Now.ToString("HHmmss"));
            Directory.CreateDirectory(Path.Combine(baseDir, "victim", "sub"));
            File.WriteAllText(Path.Combine(baseDir, "victim", "sub", "a.txt"), "hello");
            File.WriteAllText(Path.Combine(baseDir, "single.txt"), "x");
            var q = Quarantine.Begin("selftest");
            bool m1 = q.Move(Path.Combine(baseDir, "victim"), 5), m2 = q.Move(Path.Combine(baseDir, "single.txt"), 1);
            q.Finish(null);
            Check(m1 && m2 && !Directory.Exists(Path.Combine(baseDir, "victim")) && !File.Exists(Path.Combine(baseDir, "single.txt")), "文件夹和文件移入隔离区");
            var batch = Quarantine.List().FirstOrDefault(b => b.Label == "selftest" && b.Entries.Any(e => e[2].StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)));
            Check(batch != null && batch.Entries.Count == 2, "隔离区能列出这一批（2 项）");
            if (batch != null)
            {
                var failed = Quarantine.Restore(batch, false);
                Check(failed.Count == 0 && File.Exists(Path.Combine(baseDir, "victim", "sub", "a.txt")) && File.Exists(Path.Combine(baseDir, "single.txt")), "恢复到原位置");
                Check(!Quarantine.List().Any(b => b.Name == batch.Name), "恢复后批次被清掉");
            }
            var q2 = Quarantine.Begin("selftest-purge");
            q2.Move(Path.Combine(baseDir, "single.txt"), 1);
            q2.Finish(null);
            var b2 = Quarantine.List().FirstOrDefault(b => b.Label == "selftest-purge");
            if (b2 != null) Quarantine.Purge(b2, null);
            Check(!Quarantine.List().Any(b => b.Label == "selftest-purge") && !File.Exists(Path.Combine(baseDir, "single.txt")), "永久删除一批");
            try { Directory.Delete(baseDir, true); } catch { }
        }
    }
}
