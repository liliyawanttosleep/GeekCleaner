using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace GeekCleaner
{
    class DeleteResult
    {
        public List<string> Failed = new List<string>();
        /// <summary>没有清掉的项目 → 原因（键是 LeftoverItem.Display）。</summary>
        public Dictionary<string, string> Reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public int Done;
        public long Quarantined;      // 移入隔离区的字节数
        public int QuarantinedCount;
        public bool Canceled;
        public string Batch;          // 隔离批次的名称，恢复和抹除时用

        public void Fail(LeftoverItem it, string why)
        {
            Reasons[it.Display] = why;
            Failed.Add(L.F("{0}  （{1}）", it.Display, why));
        }
    }

    /// <summary>
    /// 清除：逐项备份 → 停止进程和服务 → 删除。备份不成功的项目不删除。
    /// 备份与被移走的文件放在同一个隔离批次里，可以一起恢复，也会一起到期或被抹除。
    /// </summary>
    static class Remover
    {
        const string SvcRoot = @"SYSTEM\CurrentControlSet\Services\";

        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        static string Hex(byte[] b)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < b.Length; i++) { if (i > 0) sb.Append(','); sb.Append(b[i].ToString("x2")); }
            return sb.ToString();
        }

        /// <summary>把一个注册表值写成 .reg 的一行；不认识的类型返回 null（调用方据此放弃删除）。</summary>
        public static string RegLine(string name, object v, RegistryValueKind kind)
        {
            string n = name == "" ? "@" : "\"" + Esc(name) + "\"";
            switch (kind)
            {
                case RegistryValueKind.String:
                    string s = (string)v;
                    if (s.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return n + "=hex(1):" + Hex(Encoding.Unicode.GetBytes(s + "\0"));
                    return n + "=\"" + Esc(s) + "\"";
                case RegistryValueKind.DWord: return n + "=dword:" + ((int)v).ToString("x8");
                case RegistryValueKind.QWord: return n + "=hex(b):" + Hex(BitConverter.GetBytes((long)v));
                case RegistryValueKind.ExpandString: return n + "=hex(2):" + Hex(Encoding.Unicode.GetBytes((string)v + "\0"));
                case RegistryValueKind.MultiString: return n + "=hex(7):" + Hex(Encoding.Unicode.GetBytes(string.Join("\0", (string[])v) + "\0\0"));
                case RegistryValueKind.Binary: return n + "=hex:" + Hex((byte[])v);
                case RegistryValueKind.None: return n + "=hex(0):" + Hex(v as byte[] ?? new byte[0]);
                default: return null;
            }
        }

        static string ExportKey(string full, string tmp)
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            if (Util.RunWait("reg.exe", "export \"" + full + "\" \"" + tmp + "\" /y", true) != 0 || !File.Exists(tmp)) return null;
            string text = File.ReadAllText(tmp, Encoding.Unicode);
            File.Delete(tmp);
            if (text.IndexOf("[" + full + "]", StringComparison.OrdinalIgnoreCase) < 0) return null;
            int nl = text.IndexOf('\n');
            return text.Substring(nl + 1).Trim('\r', '\n') + "\r\n\r\n";
        }

        static string ExportValue(LeftoverItem it, string name)
        {
            using (var bk = LeftoverScanner.OpenHive(it.Hive))
            using (var k = bk.OpenSubKey(it.KeyPath))
            {
                object v = k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (v == null) return "";    // 已经不在了，没有东西需要备份
                string line = RegLine(name, v, k.GetValueKind(name));
                return line == null ? null : "[" + it.HiveFull + "\\" + it.KeyPath + "]\r\n" + line + "\r\n\r\n";
            }
        }

        /// <summary>备份一项。返回 null 表示成功，否则是失败原因。文件和文件夹不在这里备份（它们直接移入隔离区）。</summary>
        static string Backup(LeftoverItem it, Quarantine.Session q, StringBuilder reg)
        {
            string meta = null, part = "", file;
            if (it.Kind != LeftKind.File && it.Kind != LeftKind.Dir) meta = q.Meta();
            switch (it.Kind)
            {
                case LeftKind.RegKey: part = ExportKey(it.HiveFull + "\\" + it.KeyPath, Path.Combine(meta, "part.reg")); break;
                case LeftKind.Service: part = ExportKey("HKEY_LOCAL_MACHINE\\" + SvcRoot + it.FsPath, Path.Combine(meta, "part.reg")); break;
                case LeftKind.RegValue: part = ExportValue(it, it.ValueName); break;
                case LeftKind.Proxy:
                    foreach (string n in ProxyValues) { string x = ExportValue(it, n); if (x == null) { part = null; break; } part += x; }
                    break;
                case LeftKind.Task:
                    file = q.NewMeta("xml");
                    File.Copy(Sys.TaskRoot + it.FsPath, file, true);
                    q.Act("task", it.FsPath, "", file);
                    break;
                case LeftKind.Hosts:
                case LeftKind.LinkArgs:
                    if (q.HasAct("mod", it.FsPath)) break;   // 同一个文件只存最初的那份
                    file = q.NewMeta("bak");
                    File.Copy(it.FsPath, file, true);
                    q.Act("mod", it.FsPath, "", file);
                    break;
                case LeftKind.Cert:
                    file = q.NewMeta("cer");
                    File.WriteAllBytes(file, it.Raw);
                    q.Act("cert", it.Hive, it.FsPath, file);
                    break;
                case LeftKind.Wmi:
                    file = q.NewMeta("mof");
                    File.WriteAllText(file, Sys.WmiExport(it.FsPath), Encoding.Unicode);
                    q.Act("wmi", it.FsPath, "", file);
                    break;
            }
            if (part == null) return L.T("备份失败，为安全起见没有删除");
            reg.Append(part);
            return null;
        }

        static readonly string[] ProxyValues = { "ProxyEnable", "ProxyServer", "ProxyOverride", "AutoConfigURL" };

        /// <summary>值被删除后，如果所在的项已经完全为空，则一并向上清理空项。</summary>
        static void CleanupEmpty(RegistryKey bk, string path)
        {
            for (int i = 0; i < 5; i++)
            {
                if (path.Split('\\').Length < 4) return;
                using (var k = bk.OpenSubKey(path))
                {
                    if (k == null || k.ValueCount != 0 || k.SubKeyCount != 0) return;
                }
                bk.DeleteSubKey(path, false);
                path = path.Substring(0, path.LastIndexOf('\\'));
            }
        }

        static void DeleteReg(LeftoverItem it)
        {
            using (var bk = LeftoverScanner.OpenHive(it.Hive))
            {
                if (it.Kind == LeftKind.RegValue)
                {
                    using (var k = bk.OpenSubKey(it.KeyPath, true)) if (k != null) k.DeleteValue(it.ValueName, false);
                    CleanupEmpty(bk, it.KeyPath);
                    return;
                }
                try { bk.DeleteSubKeyTree(it.KeyPath, false); }
                catch (UnauthorizedAccessException)
                {
                    // 受保护的项（拒绝型 ACL）：夺取所有权后重试
                    if (it.Hive == "HKU") throw;
                    Force.GrantKey(bk, it.Hive == "HKLM", it.KeyPath);
                    bk.DeleteSubKeyTree(it.KeyPath, false);
                }
                int cut = it.KeyPath.LastIndexOf('\\');
                if (cut > 0) CleanupEmpty(bk, it.KeyPath.Substring(0, cut));
            }
        }

        static readonly LeftKind[] Order = {
            LeftKind.Wmi, LeftKind.Task, LeftKind.Service, LeftKind.Proxy, LeftKind.Hosts, LeftKind.LinkArgs, LeftKind.Cert,
            LeftKind.RegValue, LeftKind.RegKey, LeftKind.File, LeftKind.Dir
        };

        public static DeleteResult Delete(List<LeftoverItem> sel, string appName, Action<string> progress, CancellationToken ct)
        {
            var r = new DeleteResult();
            var q = Quarantine.Begin(appName);
            var ready = new List<LeftoverItem>();
            var reg = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
            int head = reg.Length;

            // 1. 先把全部备份做完并落盘；做不成的那几项不删
            foreach (var it in sel)
            {
                if (ct.IsCancellationRequested) { r.Canceled = true; break; }
                if (progress != null) progress(L.F("正在备份: {0}", it.Display));
                string err;
                try { err = Backup(it, q, reg); }
                catch (Exception ex) { err = L.F("备份失败，没有删除：{0}", ex.Message.Trim()); }
                if (err == null) ready.Add(it); else r.Fail(it, err);
            }
            if (reg.Length > head && !r.Canceled)
            {
                try
                {
                    string f = q.NewMeta("reg");
                    File.WriteAllText(f, reg.ToString(), Encoding.Unicode);
                    if (File.ReadAllText(f, Encoding.Unicode).Length != reg.Length) throw new IOException(L.T("写入不完整"));
                    q.Act("reg", "", "", f);
                }
                catch (Exception ex)
                {
                    foreach (var it in ready.Where(i => i.Kind == LeftKind.RegKey || i.Kind == LeftKind.RegValue || i.Kind == LeftKind.Service || i.Kind == LeftKind.Proxy).ToList())
                    { ready.Remove(it); r.Fail(it, L.F("注册表备份失败，没有删除：{0}", ex.Message.Trim())); }
                }
            }
            if (r.Canceled) { q.Discard(); return r; }     // 还没有动任何东西

            // 2. 停止服务和进程（压制互相拉起的看门狗）
            foreach (var it in ready.Where(i => i.Kind == LeftKind.Service)) { Report(progress, L.F("正在停止: {0}", it.FsPath)); Force.StopService(it.FsPath); }
            foreach (var it in ready.Where(i => i.Kind == LeftKind.Dir || i.Kind == LeftKind.File)) Util.KillProcessesUnder(it.FsPath);

            // 3. 删除
            foreach (LeftKind kind in Order)
                foreach (var it in ready.Where(i => i.Kind == kind).OrderByDescending(i => (i.KeyPath ?? i.FsPath ?? "").Length))
                {
                    if (ct.IsCancellationRequested) { r.Canceled = true; break; }
                    Report(progress, L.F("正在清除: {0}", it.Display));
                    try
                    {
                        string err = DeleteOne(it, q);
                        if (err == null) r.Done++; else r.Fail(it, err);
                    }
                    catch (Exception ex) { r.Fail(it, ex.Message.Trim()); }
                }
            q.Finish(null);
            r.Batch = q.Name;
            r.Quarantined = q.Moved;
            r.QuarantinedCount = q.Count;
            return r;
        }

        static void Report(Action<string> p, string s) { if (p != null) p(s); }

        static string DeleteOne(LeftoverItem it, Quarantine.Session q)
        {
            switch (it.Kind)
            {
                case LeftKind.Service:
                    Util.RunWait("sc.exe", "delete \"" + it.FsPath + "\"", true);
                    return Force.ServiceExists(it.FsPath) ? L.T("服务已停用，重启后消失") : null;
                case LeftKind.Task:
                    return Util.RunWait("schtasks.exe", "/delete /tn \"" + it.FsPath + "\" /f", true) == 0 ? null : L.T("系统拒绝删除这个任务");
                case LeftKind.RegKey:
                case LeftKind.RegValue:
                    DeleteReg(it);
                    return null;
                case LeftKind.Proxy:
                    using (var bk = LeftoverScanner.OpenHive(it.Hive))
                    using (var k = bk.OpenSubKey(it.KeyPath, true))
                    {
                        k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                        foreach (string n in ProxyValues.Skip(1)) k.DeleteValue(n, false);
                    }
                    Sys.RefreshProxy();
                    return null;
                case LeftKind.Hosts:
                    byte[] raw = File.ReadAllBytes(it.FsPath);
                    // 按单字节读写，其他行原样保留，不受编码影响
                    Encoding latin = Encoding.GetEncoding(28591);
                    string line = latin.GetString(it.Raw), all = latin.GetString(raw);
                    var keep = Regex.Split(all, "(?<=\n)").Where(l => l.TrimEnd('\r', '\n') != line);
                    try { File.SetAttributes(it.FsPath, FileAttributes.Normal); } catch { }
                    File.WriteAllBytes(it.FsPath, latin.GetBytes(string.Concat(keep)));
                    return null;
                case LeftKind.LinkArgs:
                    Sys.ClearLinkArgs(it.FsPath);
                    return null;
                case LeftKind.Cert:
                    Sys.SetCert(it.Hive, it.Raw, false);
                    return null;
                case LeftKind.Wmi:
                    Sys.WmiDelete(it.FsPath);
                    return null;
            }

            // 文件和文件夹
            if (it.SysFile)
            {
                // Windows 目录里的单个文件：动手前再确认一次它没有签名
                if (!File.Exists(it.FsPath)) return null;
                if (Sys.IsSigned(it.FsPath)) return L.T("文件带有签名，没有删除");
            }
            else if (!Util.IsSafePath(it.FsPath)) return L.T("受保护的位置，没有删除");
            if (it.Kind == LeftKind.Dir)
            {
                // 删除前再检查一次：平台目录、装着别的程序的目录一律不动
                string why;
                if (Guard.CheckWholeDir(it.FsPath, it.App, out why) == 2) return L.F("{0}，没有删除", why);
            }
            long sz = it.Size >= 0 ? it.Size : (it.Kind == LeftKind.Dir ? Util.DirSize(it.FsPath, CancellationToken.None) : 0);
            if (q.Move(it.FsPath, sz)) return null;
            // 整体移不动（有文件被占用）：能移的先移，占用的安排在重启时移入隔离区，仍然可以恢复
            int pending = 0, stuck = 0;
            q.MovePieces(it.FsPath, ref pending, ref stuck);
            if (pending + stuck == 0) return null;
            return stuck > 0 ? L.F("{0} 个文件被占用，移不走", stuck) : L.F("{0} 个文件被占用，重启后自动移走", pending);
        }

        // ================= 重启后复查 =================

        static string RecheckFile { get { return Path.Combine(Util.BackupRoot, "recheck.txt"); } }

        /// <summary>记下需要重启才能完成的项目，下次开机后打开 GeekCleaner 时自动复查。</summary>
        public static void RememberPending(string appName, IEnumerable<LeftoverItem> items)
        {
            try
            {
                var l = items.Where(i => i.Kind == LeftKind.File || i.Kind == LeftKind.Dir || i.Kind == LeftKind.Service)
                             .Select(i => (i.Kind == LeftKind.Service ? "svc" : "path") + "\t" + i.FsPath + "\t" + appName).ToList();
                if (l.Count == 0) return;
                Directory.CreateDirectory(Util.BackupRoot);
                File.WriteAllText(RecheckFile, DateTime.Now.ToString("o") + "\r\n" + string.Join("\r\n", l), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>重启后复查。没有待查内容或还没重启过返回 null；否则返回仍然存在的项目（空列表 = 已清干净）。</summary>
        public static List<string> Recheck(out string appName)
        {
            appName = "";
            try
            {
                if (!File.Exists(RecheckFile)) return null;
                string[] lines = File.ReadAllLines(RecheckFile, Encoding.UTF8);
                DateTime t;
                if (lines.Length < 2 || !DateTime.TryParse(lines[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out t)) { File.Delete(RecheckFile); return null; }
                if (Sys.BootTime() <= t) return null;
                var left = new List<string>();
                foreach (string s in lines.Skip(1))
                {
                    string[] p = s.Split('\t');
                    if (p.Length < 3) continue;
                    appName = p[2];
                    if (p[0] == "svc" ? Force.ServiceExists(p[1]) : File.Exists(p[1]) || Directory.Exists(p[1])) left.Add(p[1]);
                }
                File.Delete(RecheckFile);
                return left;
            }
            catch { return null; }
        }
    }
}
