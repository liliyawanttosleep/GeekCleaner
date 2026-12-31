using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
        static string outFile;
        static System.Diagnostics.Stopwatch clock;

        // 边跑边写：中途卡住也能看到停在哪一步
        static void Line(string s)
        {
            log.AppendLine(s + (clock == null ? "" : "   @" + clock.Elapsed.TotalSeconds.ToString("0") + "s"));
            if (outFile != null) File.WriteAllText(outFile, log.ToString(), Encoding.UTF8);
        }

        static void Check(bool ok, string what)
        {
            Line((ok ? "[PASS] " : "[FAIL] ") + what);
            if (!ok) fails++;
        }

        static void Info(string s) { Line("       " + s); }

        /// <summary>"a"：卸载与追踪；"b"：垃圾、空间、启动项、整理、隔离区；"junk"：只列出默认勾选的垃圾；null：全部。两半可以同时跑。</summary>
        public static string Part;

        public static int Run(string reportPath)
        {
            log = new StringBuilder();
            fails = 0;
            outFile = reportPath;
            clock = System.Diagnostics.Stopwatch.StartNew();
            log.AppendLine("GeekCleaner self-test  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            try { Body(reportPath); }
            catch (Exception ex) { fails++; log.AppendLine("[FAIL] 异常: " + ex); }
            log.AppendLine(fails == 0 ? "RESULT: ALL PASS" : "RESULT: " + fails + " FAIL");
            File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8);
            return fails == 0 ? 0 : 1;
        }

        static void Body(string reportPath)
        {
            if (Part == "junk")     // 只读：列出全部磁盘上会默认勾选的文件，供人工审查
            {
                foreach (var c in DiskScan.Run(Util.FixedDrives(), null, CancellationToken.None).Junk.Where(x => x.Level == 0))
                    foreach (var i in c.Items) log.AppendLine(c.Name + "\t" + i.Size + "\t" + i.FsPath);
                return;
            }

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

            if (Part != "b")
            {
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
                Info("扫描用时: " + sc2.Timing);
                Info("真实游戏「" + real.Name + "」残留: " + it2.Count + " 项，其中文件夹 " + d2.Count + " 个");
                foreach (var d in d2) Info("  " + d.FsPath + " " + Util.FormatSize(d.Size));
                Check(d2.All(d => !roots.Any(r => Util.IsUnder(r, d.FsPath))), "真实 Steam 游戏的残留里没有平台目录");
            }

            // ---- 5b. 顺藤摸瓜（只读）：对本机全部程序跑一遍，不能把别的程序或 Windows 自己的文件算进来 ----
            int hidden = 0, bad = 0;
            var swT = System.Diagnostics.Stopwatch.StartNew();
            var traced = apps.Where(x => x.InstallLocation != null && x.Kind != AppKind.Store).Select(x => new { a = x, ts = new LeftoverScanner(x) }).ToList();
            System.Threading.Tasks.Parallel.ForEach(traced, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, x => x.ts.Prepare(null, CancellationToken.None));
            Info("追查 " + traced.Count + " 个程序用时 " + swT.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
            foreach (var pair in traced)
            {
                var a = pair.a;
                var ts = pair.ts;
                foreach (string o in ts.Trace.Owned.Skip(1))
                {
                    hidden++;
                    Info("  「" + a.Name + "」→ " + o + "  [" + ts.Trace.Why[o] + "]");
                    if (apps.Any(x => x != a && x.InstallLocation != null && (Util.IsUnder(o, x.InstallLocation) || Util.IsUnder(x.InstallLocation, o)))) bad++;
                    else if (Util.IsUnder(o, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) && Sys.IsSigned(o)) bad++;
                }
                foreach (var w in ts.Trace.Weak) Info("  「" + a.Name + "」? " + w.Key + "  [" + w.Value + "]");
            }
            Info("本机全部程序共追查到 " + hidden + " 个外部组件");
            Check(bad == 0, "追查结果里没有其他程序或 Windows 签名文件");

            }
            if (Part == "a") return;

            // ---- 6a. 数据库文件夹里的 .log 是数据，不是日志（只动测试文件） ----
            {
                string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "dbtest");
                Directory.CreateDirectory(root);
                foreach (string d in new[] { "leveldb", "ese", "bare", "logs" }) Directory.CreateDirectory(Path.Combine(root, d));
                byte[] bin = new byte[5000], text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("2026-01-01 启动完成\r\n", 200)));
                bin[0] = 7; bin[9] = 1;
                Action<string, byte[]> put = delegate(string rel, byte[] data) { string p = Path.Combine(root, rel); File.WriteAllBytes(p, data); File.SetLastWriteTime(p, DateTime.Now.AddDays(-90)); };
                put(@"leveldb\CURRENT", text); put(@"leveldb\MANIFEST-000001", bin); put(@"leveldb\000020.log", text);
                put(@"ese\V01.chk", bin); put(@"ese\V01.log", bin); put(@"ese\V01tmp.tmp", bin);
                put(@"bare\000003.log", bin); put(@"logs\app.log", text);
                var found = DiskScan.Run(new List<string> { root }, null, CancellationToken.None).Junk.SelectMany(c => c.Items).Select(i => i.FsPath).Where(p => Util.IsUnder(p, root)).ToList();
                Check(found.Any(p => p.EndsWith("app.log")), "普通旧日志能找到");
                Check(found.Count == 1, "数据库文件夹里的 .log 和二进制 .log 不列为垃圾" + (found.Count > 1 ? "：" + string.Join("，", found) : ""));
                Directory.Delete(root, true);
                Check(!JunkScanner.ProgramData(@"E:\我的项目\dev\build.log", 0, false) && !JunkScanner.ProgramData(@"E:\我的项目\a.tmp", 0, true) && !JunkScanner.ProgramData(@"C:\Users\a\Documents\x.log", 2, false) &&
                      JunkScanner.ProgramData(@"C:\Users\a\AppData\Roaming\App\x.log", 0, false) && !JunkScanner.ProgramData(@"C:\Users\a\AppData\Roaming\IDM\DwnlData\a\x.log", 0, false) && JunkScanner.ProgramData(@"D:\Temp\x.tmp", 0, true) && JunkScanner.ProgramData(@"D:\App\x.log", 1, false), "只有程序目录里的日志和临时文件算放心清理");
            }

            // ---- 6. 垃圾甄别（D 盘，只读） ----
            string dDrive = Util.FixedDrives().FirstOrDefault(x => x.StartsWith("D", StringComparison.OrdinalIgnoreCase));
            if (dDrive != null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var scan = DiskScan.Run(new List<string> { dDrive }, null, CancellationToken.None);
                var cats = scan.Junk;
                Info("D 盘扫描 " + sw.Elapsed.TotalSeconds.ToString("0.0") + " 秒: " + string.Join("，", cats.Select(c => c.Name + " " + c.Items.Count + " 项/" + Util.FormatSize(c.Total))));
                var all = cats.SelectMany(c => c.Items).ToList();
                Check(!all.Any(i => i.Level > 0 && i.Checked), "只有「放心清理」默认勾选");
                Check(all.GroupBy(i => i.FsPath, StringComparer.OrdinalIgnoreCase).All(g => g.Count() == 1), "同一个文件不会列在两个类别里");
                Check(all.All(i => cats.First(c => c.Name == i.CatName).Level == i.Level), "同一类里的安全级别一致");
                
                Check(!all.Any(i => i.FsPath.IndexOf("\\.git\\", StringComparison.OrdinalIgnoreCase) >= 0), "不列出 .git 里的文件");
                var big = all.Where(i => i.CatName.StartsWith("大文件")).ToList();
                Check(!big.Any(i => Guard.SteamLibraries().Any(l => Util.IsUnder(i.FsPath, l))), "游戏库里的大文件不列为垃圾");
                Check(all.All(i => i.Why.Length > 0), "每个垃圾项都有甄别依据");

                // ---- 7. 空间分析 + 建议 ----
                var st = scan.Drives[0];
                Info("D 盘 " + st.FileCount.ToString("N0") + " 个文件，读到 " + Util.FormatSize(st.Bytes) + "，磁盘已用 " + Util.FormatSize(st.Used));
                Check(st.Tree.Size == st.Bytes && st.Area.Sum() - st.CatSize[FileCats.Unread] == st.Bytes && st.CatSize.Sum() - st.CatSize[FileCats.Unread] == st.Bytes, "文件夹、类型、归属三种统计的总和一致");
                var sugg = Advisor.Build(DiskStats.Combine(new List<DiskStats> { st }), cats, apps);
                Info("D 盘清理建议 " + sugg.Count + " 条：");
                foreach (var s in sugg.Take(12)) Info("  [" + Advisor.LevelNames[s.Level] + "] " + s.Title + "  " + (s.Size > 0 ? Util.FormatSize(s.Size) : ""));
                Check(!sugg.Any(s => s.Kind == 2 && s.Ref is string && Guard.SteamLibraries().Any(l => Util.IsUnder((string)s.Ref, l))), "建议里没有游戏库里的文件");
            }

            // ---- 9. 开机启动项（只读） ----
            var sitems = StartupManager.Scan(apps);
            var sreal = sitems.Where(i => !i.Candidate && !i.IsService).ToList();
            Info("开机启动项 " + sreal.Count + " 个（启用 " + sreal.Count(i => i.Enabled && !i.Missing) + "，禁用 " + sreal.Count(i => !i.Enabled) +
                 "，失效 " + sreal.Count(i => i.Missing) + "），可加入的其他程序 " + sitems.Count(i => i.Candidate) + " 个，后台服务 " + sitems.Count(i => i.IsService) + " 个（系统目录里没有签名的 " + sitems.Count(i => i.IsService && i.Hidden) + " 个）");
            foreach (var i in sreal.Take(60))
                Info("  " + (i.Missing ? "失效" : i.Enabled ? "启用" : "禁用") + " | " + i.SourceText + " | " + i.Name + " | " + (i.Function.Length > 0 ? i.Function : "-") + " | " + i.Advice);
            Check(sreal.Count > 0, "读到了开机启动项");
            Check(sreal.All(i => i.Source != StartSource.None && i.Name.Length > 0), "每个启动项都有来源和名称");
            Check(!sitems.Any(i => i.Candidate && i.Exe != null && sreal.Any(r => r.Exe != null && r.Exe.Equals(i.Exe, StringComparison.OrdinalIgnoreCase))),
                  "已经开机启动的程序不会重复出现在「其他程序」里");
            string ex1 = StartupManager.ExeOf(@"cmd /c ""C:\Tools\a.exe"" -x");
            Check(ex1 != null && ex1.EndsWith(@"\a.exe", StringComparison.OrdinalIgnoreCase), "cmd /c 命令行取到真正的程序（得到 " + (ex1 ?? "null") + "）");
            string ex2 = StartupManager.ExeOf(@"""C:\Program Files\Foo\foo.exe"" --tray");
            Check(ex2 != null && ex2.EndsWith(@"Foo\foo.exe", StringComparison.OrdinalIgnoreCase), "带引号和参数的命令行取到程序");

            // ---- 10. 默认应用（只读） ----
            var tlist = Assoc.Catalog();
            foreach (var t in tlist) Assoc.Refresh(t);
            Info("UCPD 保护驱动: " + (Assoc.UcpdActive ? "运行中（http、https、.pdf 交给 Windows 设置）" : "未运行"));
            foreach (var t in tlist)
            {
                var c = Assoc.Candidates(t, apps);
                Info("  " + t.Ext.PadRight(7) + " 现在: " + (t.CurName ?? "未设置") + "  | 可选 " + c.Count + ": " +
                     string.Join(", ", c.Take(8).Select(h => h.Name + (h.NeedCreate ? "*" : "")) ) + (Assoc.NeedsSettings(t) ? "  [设置页]" : ""));
            }
            Check(tlist.Count(t => t.CurName != null) >= tlist.Count / 2, "大部分常用格式读得到当前默认程序");
            Check(tlist.Where(t => t.Group == "压缩包" || t.Group == "视频").All(t => Assoc.Candidates(t, apps).Count > 0), "压缩包和视频格式都列得出可选程序");
            Check(Assoc.NeedsSettings(tlist.First(t => t.Ext == "https")), "https 交给 Windows 设置");
            Check(!Assoc.NeedsSettings(tlist.First(t => t.Ext == ".7z")), ".7z 可以直接设置");

            // ---- 7a. 设置和英文词典 ----
            string keep = Prefs.Get("keep", "7");
            Prefs.Set("keep", "1"); Check(Quarantine.RetainDays == 7, "设置文件写错时，保留天数不会变短");
            Prefs.Set("keep", "30"); Check(Quarantine.RetainDays == 30, "保留天数可以改长");
            Prefs.Set("keep", keep);
            var wrong = new List<string>();
            int words = 0;
            using (var rs = new StreamReader(typeof(L).Assembly.GetManifestResourceStream("GeekCleaner.en.txt"), Encoding.UTF8))
                for (string l; (l = rs.ReadLine()) != null; )
                {
                    int eq = l.IndexOf(" = ", StringComparison.Ordinal);
                    if (eq <= 0 || l[0] == '#') continue;
                    words++;
                    Func<string, string> marks = t => string.Join(" ", Regex.Matches(t, @"\{\d+").Cast<Match>().Select(m => m.Value).Distinct().OrderBy(m => m).ToArray());
                    if (marks(l.Substring(0, eq)) != marks(l.Substring(eq + 3))) wrong.Add(l);
                }
            Check(words > 1000 && wrong.Count == 0, "英文词典 " + words + " 条，占位符都对得上" + string.Join("；", wrong.Take(3).ToArray()));

            // ---- 7b. 整理、搬移、撤销、重复文件（只动测试文件） ----
            string od = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "orgtest"), cd = Path.Combine(Path.GetTempPath(), "geekcleaner-orgtest");
            foreach (string x in new[] { od, cd }) { if (Directory.Exists(x)) Directory.Delete(x, true); Directory.CreateDirectory(x); }
            try
            {
                File.WriteAllText(Path.Combine(od, "2026年3月发票.txt"), "a");
                File.WriteAllText(Path.Combine(od, "abc.txt"), "合同编号 1。本合同由甲方和乙方签订。");
                File.WriteAllText(Path.Combine(od, "photo.jpg"), "p");
                File.WriteAllText(Path.Combine(od, "tool.exe"), "x");
                File.WriteAllText(Path.Combine(od, "tool.lnk"), "x");
                Directory.CreateDirectory(Path.Combine(od, "图片"));
                File.WriteAllText(Path.Combine(od, "图片", "photo.jpg"), "另一张");
                var p1 = Sorter.Plan(od, 1, CancellationToken.None);
                Check(p1.Count == 3 && p1.Any(i => i.Group == "发票和账单") && p1.Any(i => i.From.EndsWith("abc.txt") && i.Group == "合同和协议"), "按内容归类：文件名和正文都能识别；程序、快捷方式、子文件夹不动");
                var mr = Mover.Run(p1, "自测", null, CancellationToken.None);
                Check(mr.Done == 3 && File.ReadAllText(Path.Combine(od, "图片", "photo.jpg")) == "另一张" && File.ReadAllText(Path.Combine(od, "图片", "photo (2).jpg")) == "p", "移动时不覆盖同名文件");
                var lg = Mover.Logs().First(x => x.Label == "自测");
                File.WriteAllText(Path.Combine(od, "abc.txt"), "新的");
                Check(Mover.Undo(lg, null).Count == 1 && File.ReadAllText(Path.Combine(od, "abc.txt")) == "新的" && File.Exists(Path.Combine(od, "photo.jpg")), "撤销：放回原处；原位置有新文件时不覆盖");
                File.Delete(Path.Combine(od, "abc.txt"));
                Check(Mover.Undo(Mover.Logs().First(x => x.Label == "自测"), null).Count == 0 && !Mover.Logs().Any(x => x.Label == "自测") && !Directory.Exists(Path.Combine(od, "合同和协议")) && Directory.Exists(Path.Combine(od, "图片")), "剩下的可以再次撤销；新建的文件夹搬空后去掉");

                // PDF：压缩过的正文也能读
                var body = Encoding.ASCII.GetBytes("BT /F1 12 Tf [(Home)20(work 3)-400(Problem Set)] TJ (Assignment due) Tj (Lecture 5) Tj ET");
                using (var ms = new MemoryStream())
                {
                    Action<string> put = t => { var b = Encoding.ASCII.GetBytes(t); ms.Write(b, 0, b.Length); };
                    put("%PDF-1.4@N4 0 obj << /Length 1 /Filter /FlateDecode >>@Nstream@N".Replace("@N", ((char)10).ToString()));
                    ms.WriteByte(0x78); ms.WriteByte(0x9C);
                    using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionMode.Compress, true)) z.Write(body, 0, body.Length);
                    put(((char)10) + "endstream endobj");
                    File.WriteAllBytes(Path.Combine(od, "scan01.pdf"), ms.ToArray());
                }
                File.WriteAllBytes(Path.Combine(od, "broken.pdf"), Encoding.ASCII.GetBytes("%PDF-1.4 stream BT (Homework"));
                var pp = Sorter.Plan(od, 1, CancellationToken.None);
                Check(pp.Any(i => i.From.EndsWith("scan01.pdf") && i.Group == "课程和作业") && pp.Any(i => i.From.EndsWith("broken.pdf")), "PDF 按正文归类；损坏的 PDF 不影响其他文件");
                File.Delete(Path.Combine(od, "scan01.pdf")); File.Delete(Path.Combine(od, "broken.pdf"));

                var rnd = new byte[3 << 20];
                new Random(5).NextBytes(rnd);
                string f1 = Path.Combine(od, "a.bin"), f2 = Path.Combine(od, "a - 副本.bin"), f3 = Path.Combine(od, "b.bin");
                File.WriteAllBytes(f1, rnd); File.WriteAllBytes(f2, rnd);
                rnd[1 << 20] ^= 1;
                File.WriteAllBytes(f3, rnd);
                var fs = new[] { f1, f2, f3 }.Select(x => new FileStat { Path = x, Size = rnd.Length, Modified = File.GetLastWriteTime(x) }).ToList();
                var dg = DupFinder.Find(fs, null, CancellationToken.None);
                Check(dg.Count == 1 && !dg[0].Files.First(x => x.F.Path == f1).Checked && dg[0].Files.First(x => x.F.Path == f2).Checked, "重复文件：保留原件，勾选副本");
                Check(Mover.Same(f1, f2) && !Mover.Same(f1, f3), "只差一个字节的文件，逐字节核对能发现");
                string far = Path.Combine(cd, "sub", "a.bin");
                var mv = Mover.Run(new List<MoveItem> { new MoveItem { From = f1, To = far, Size = rnd.Length } }, "自测", null, CancellationToken.None);
                Check(mv.Done == 1 && !File.Exists(f1) && Mover.Same(far, f2) && Directory.GetFiles(Path.GetDirectoryName(far)).Length == 1, "跨磁盘搬移：内容一致，原文件删除，没有临时文件");
                using (File.Open(f3, FileMode.Open, FileAccess.Read, FileShare.Read))
                    mv = Mover.Run(new List<MoveItem> { new MoveItem { From = f3, To = Path.Combine(cd, "b.bin"), Size = rnd.Length } }, "自测占用", null, CancellationToken.None);
                Check(mv.Done == 0 && File.Exists(f3) && !File.Exists(Path.Combine(cd, "b.bin")), "正在使用的文件不搬，也不留下副本");
                Check(Mover.Undo(Mover.Logs().First(x => x.Label == "自测"), null).Count == 0 && File.Exists(f1), "跨磁盘搬移可以撤销");
                Check(Sorter.Blocked(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) != null && (Sorter.Blocked(od) ?? "").Contains("代码项目"), "系统、程序文件夹和代码项目不能整理");
            }
            finally { foreach (string x in new[] { od, cd }) if (Directory.Exists(x)) Directory.Delete(x, true); }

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
                var failed = Quarantine.Restore(batch, false, null);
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

        /// <summary>
        /// GeekCleaner.exe --assoctest &lt;报告&gt;：在当前用户注册表里用测试用的扩展名 .gcassoctest 和测试启动项
        /// 实际走一遍“设为默认 / 恢复 / 加入开机启动 / 禁用 / 恢复 / 移除”，最后全部清掉。不碰任何真实格式和启动项。
        /// </summary>
        public static int AssocTest(string reportPath, bool dialog)
        {
            log = new StringBuilder();
            fails = 0;
            log.AppendLine("GeekCleaner assoc/startup write test  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            const string ext = ".gcassoctest", pidA = "GeekCleanerTest.A";
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string exeA = Path.Combine(sys, "notepad.exe"), exeB = Path.Combine(sys, "charmap.exe");
            string fe = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext;
            string ownPid = null;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + pidA + @"\shell\open\command")) k.SetValue("", "\"" + exeA + "\" \"%1\"");
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext)) k.SetValue("", pidA);
                var t = new FileType { Ext = ext, Desc = "test", Group = "test" };
                Assoc.Refresh(t);
                Check(t.CurExe != null && t.CurExe.EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase), "初始：测试格式由 notepad 打开（得到 " + (t.CurExe ?? "null") + "）");

                // 1. 这种格式没有“用户选择”、也没有别的可选程序：登记后 Windows 直接采用
                var hb = Assoc.FromExe(exeB);
                string err = Assoc.Set(t, hb);
                ownPid = hb.ProgId;
                Check(err == null, "没有别的选择时，设为 charmap 直接生效" + (err == null ? "" : "（" + (err == Assoc.NeedConfirm ? "需要确认" : err) + "）"));
                Check(t.CurExe != null && t.CurExe.EndsWith("charmap.exe", StringComparison.OrdinalIgnoreCase), "Windows 现在用 charmap 打开（得到 " + (t.CurExe ?? "null") + "）");
                Check(Assoc.Previous(ext) == pidA, "日志里记下了原来的 ProgId");
                using (var r = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
                    Check(r != null && r.GetValue(ownPid) != null && Assoc.SettingsUri(hb).Contains(Uri.EscapeDataString(ownPid)), "GeekCleaner 新建的程序登记进“已注册应用”，Windows 设置页能找到它");
                Info("设为 charmap 后: " + Assoc.Diag(ext));

                // 2. 已有“用户选择”时：不删除、不伪造，交给 Windows 自己的确认窗口
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(fe + @"\UserChoiceLatest")) k.SetValue("Hash", "AAAAAAAAAAA=");
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(fe + @"\UserChoiceLatest\ProgId")) k.SetValue("ProgId", ownPid);
                var back = Assoc.HandlerFor(pidA);
                err = back == null ? "找不到原来的程序" : Assoc.Set(t, back);
                Check(err == null || err == Assoc.NeedConfirm, "恢复上一次：登记成功" + (err == null || err == Assoc.NeedConfirm ? (err == null ? "（直接生效）" : "（需要在 Windows 窗口确认）") : "（" + err + "）"));
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(fe + @"\UserChoiceLatest\ProgId"))
                    Info(k != null && (k.GetValue("ProgId") as string) == ownPid ? "测试用的 UserChoiceLatest 原样保留" :
                         "测试用的 UserChoiceLatest 不见了：它的校验值是假的，Windows 查询关联时会自己清掉（Set 里没有任何删除用户选择的代码）");
                Info("恢复后: " + Assoc.Diag(ext));

                // 3. 三个程序都登记、没有用户选择：Windows 要求确认，Set 如实返回“需要确认”
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(fe + @"\UserChoiceLatest", false);
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids")) k.SetValue("GeekCleanerTest.C", "");
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\GeekCleanerTest.C\shell\open\command")) k.SetValue("", "\"" + Path.Combine(sys, "mspaint.exe") + "\" \"%1\"");
                err = Assoc.Set(t, Assoc.FromExe(exeB));
                bool eff = Assoc.Effective(t, hb, ownPid);
                Check((err == null) == eff && (err == null || err == Assoc.NeedConfirm), "三个候选时：返回值和 Windows 实际状态一致（" + (eff ? "已生效" : "需要确认，现在是 " + (t.CurName ?? "询问")) + "）");
                Info("三个候选后: " + Assoc.Diag(ext));

                // 4. 可选（人工）：打开 Windows 设置里 charmap 的默认应用页，等人在那里确认，最多 3 分钟
                if (dialog && !eff)
                {
                    string uri = Assoc.SettingsUri(hb);
                    Info("打开 " + uri);
                    System.Diagnostics.Process.Start(uri);
                    for (int i = 0; i < 90 && !eff; i++) { System.Threading.Thread.Sleep(2000); eff = Assoc.Effective(t, hb, ownPid); }
                    Check(eff, "在 Windows 设置页确认后生效（现在 " + (t.CurName ?? "null") + "）");
                    Info("确认后: " + Assoc.Diag(ext));
                }
            }
            catch (Exception ex) { fails++; log.AppendLine("[FAIL] 关联测试异常: " + ex); }
            finally
            {
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ext, false); } catch { }
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + pidA, false); } catch { }
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\GeekCleanerTest.C", false); } catch { }
                if (ownPid != null && ownPid.StartsWith(Assoc.OwnPrefix)) try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ownPid, false); } catch { }
                if (ownPid != null && ownPid.StartsWith(Assoc.OwnPrefix))
                {
                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\GeekCleaner\Capabilities\" + ownPid, false); } catch { }
                    try { using (var r = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) if (r != null) r.DeleteValue(ownPid, false); } catch { }
                }
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(fe, false); } catch { }
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts", true))
                        if (k != null) foreach (string n in k.GetValueNames()) if (n.EndsWith("_" + ext, StringComparison.OrdinalIgnoreCase)) k.DeleteValue(n, false);
                }
                catch { }
            }

            // ---- 开机启动：只动自己建的测试值 ----
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run", testVal = "GeekCleanerSelfTest";
            const string apKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey)) k.SetValue(testVal, "\"" + exeB + "\" /test");
                var it = StartupManager.Scan(null).FirstOrDefault(i => i.Source == StartSource.RunUser && i.ValueName == testVal);
                Check(it != null && it.Enabled, "扫描到测试启动项且为启用");
                if (it != null)
                {
                    string e = StartupManager.SetEnabled(it, false);
                    var again = StartupManager.Scan(null).FirstOrDefault(i => i.Source == StartSource.RunUser && i.ValueName == testVal);
                    Check(e == null && again != null && !again.Enabled, "禁用后重新扫描显示已禁用" + (e == null ? "" : "（" + e + "）"));
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                        Check(k != null && k.GetValue(testVal) != null, "禁用不删除原来的启动值");
                    e = StartupManager.SetEnabled(again, true);
                    again = StartupManager.Scan(null).FirstOrDefault(i => i.Source == StartSource.RunUser && i.ValueName == testVal);
                    Check(e == null && again != null && again.Enabled, "恢复后显示已启用");
                }
                var cand = new StartupItem { Candidate = true, Name = "GeekCleaner 测试加入", Exe = exeB };
                string e2 = StartupManager.Add(cand);
                string added = cand.ValueName;
                var found = StartupManager.Scan(null).FirstOrDefault(i => i.Source == StartSource.RunUser && i.ValueName == added);
                Check(e2 == null && found != null && found.Enabled && found.AddedByUs, "加入开机启动：Run 里出现并标记为 GeekCleaner 加入");
                if (found != null)
                {
                    e2 = StartupManager.SetEnabled(found, false);
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                        Check(e2 == null && (k == null || k.GetValue(added) == null), "取消勾选 GeekCleaner 加入的项：直接移除");
                }
            }
            catch (Exception ex) { fails++; log.AppendLine("[FAIL] 启动项测试异常: " + ex); }
            finally
            {
                try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey, true)) if (k != null) { k.DeleteValue(testVal, false); k.DeleteValue("GeekCleaner 测试加入", false); } } catch { }
                try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(apKey, true)) if (k != null) { k.DeleteValue(testVal, false); k.DeleteValue("GeekCleaner 测试加入", false); } } catch { }
                try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\GeekCleaner\AddedStartup", true)) if (k != null) k.DeleteValue("GeekCleaner 测试加入", false); } catch { }
            }
            log.AppendLine(fails == 0 ? "RESULT: ALL PASS" : "RESULT: " + fails + " FAIL");
            File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8);
            return fails == 0 ? 0 : 1;
        }
    }
}
