using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

internal partial class DesktopActions
{
    private static readonly HashSet<string> ProtectedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "explorer", "fontdrvhost",
        "taskmgr", "audiodg", "spoolsv", "sihost", "ctfmon", "memory compression"
    };

    public static bool IsProtectedProcessName(string processName)
    {
        if (String.IsNullOrWhiteSpace(processName)) return true;
        string clean = processName.Trim();
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(0, clean.Length - 4);
        return ProtectedProcesses.Contains(clean);
    }

    internal static bool TryReadMemoryStatus(out int loadPercent, out double usedGb, out double totalGb)
    {
        loadPercent = 0;
        usedGb = 0;
        totalGb = 0;
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0) return false;
        loadPercent = (int)mem.dwMemoryLoad;
        totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        return true;
    }

    protected virtual DesktopActionOutcome ExecuteSystemResources()
    {
        var sb = new StringBuilder();
        int memLoad;
        double usedGb, totalGb;
        if (TryReadMemoryStatus(out memLoad, out usedGb, out totalGb))
        {
            sb.Append("物理内存：已用 ")
              .Append(usedGb.ToString("0.1", CultureInfo.InvariantCulture)).Append(" / ")
              .Append(totalGb.ToString("0.1", CultureInfo.InvariantCulture)).Append(" GB（")
              .Append(memLoad).Append("%）")
              .AppendLine(memLoad >= 90 ? " [高占用警告]" : "");
        }

        ulong uptimeMs = GetTickCount64();
        TimeSpan uptime = TimeSpan.FromMilliseconds(uptimeMs);
        sb.Append("开机时长：")
          .Append((int)uptime.TotalHours).Append(" 小时 ")
          .Append(uptime.Minutes).AppendLine(" 分钟");

        try
        {
            var procs = Process.GetProcesses();
            sb.Append("运行进程数：").Append(procs.Length).AppendLine(" 个");
            foreach (var p in procs) p.Dispose();
        }
        catch (Exception) { }

        sb.AppendLine("磁盘空间：");
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed || drive.TotalSize <= 0) continue;
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double sizeGb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
                sb.Append("  - ").Append(drive.Name.TrimEnd('\\'))
                  .Append(" 可用 ").Append(freeGb.ToString("0.1", CultureInfo.InvariantCulture))
                  .Append(" / ").Append(sizeGb.ToString("0.1", CultureInfo.InvariantCulture))
                  .Append(" GB（剩余 ").Append(freePct.ToString("0.0", CultureInfo.InvariantCulture)).Append("%）")
                  .AppendLine(freePct < 10.0 ? " [空间偏低]" : "");
            }
            catch (Exception) { }
        }

        return new DesktopActionOutcome(true, sb.ToString().Trim());
    }

    protected virtual DesktopActionOutcome ExecuteListProcesses(string query, int limit)
    {
        int top = Math.Max(1, Math.Min(25, limit <= 0 ? 10 : limit));
        string filter = (query ?? "").Trim();
        var entries = new List<Tuple<string, int, long, string>>();

        Process[] all;
        try { all = Process.GetProcesses(); }
        catch (Exception error) { return new DesktopActionOutcome(false, "无法枚举进程：" + error.Message, reason: "transient"); }

        foreach (var p in all)
        {
            try
            {
                string name = p.ProcessName ?? "";
                if (filter.Length > 0 && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                long memBytes = 0;
                try { memBytes = p.WorkingSet64; } catch (Exception) { }
                string title = "";
                try { title = DesktopPerception.CleanText(p.MainWindowTitle, 50); } catch (Exception) { }
                entries.Add(Tuple.Create(name, p.Id, memBytes, title));
            }
            catch (Exception) { }
            finally { p.Dispose(); }
        }

        var ordered = entries.OrderByDescending(e => e.Item3).Take(top).ToArray();
        if (ordered.Length == 0)
            return new DesktopActionOutcome(true, filter.Length > 0 ? "未找到名称包含「" + filter + "」的运行中进程。" : "未读取到进程列表。");

        var sb = new StringBuilder();
        sb.Append(filter.Length > 0 ? "匹配「" + filter + "」的进程" : "内存占用前 " + ordered.Length + " 的进程")
          .AppendLine("（按内存降序）：");
        string[] facts = null;
        foreach (var item in ordered)
        {
            double mb = item.Item3 / (1024.0 * 1024.0);
            if (facts == null && filter.Length == 0)
                facts = new[] { item.Item1, mb.ToString("0.0", CultureInfo.InvariantCulture) };
            sb.Append("  - ").Append(item.Item1)
              .Append(" (PID ").Append(item.Item2).Append(") · ")
              .Append(mb.ToString("0.0", CultureInfo.InvariantCulture)).Append(" MB");
            if (!String.IsNullOrEmpty(item.Item4))
                sb.Append(" · ").Append(item.Item4);
            sb.AppendLine();
        }
        return new DesktopActionOutcome(true, sb.ToString().Trim(), facts: facts);
    }

    protected virtual DesktopActionOutcome ExecuteStopProcess(int pid, bool force)
    {
        if (pid <= 4)
            return new DesktopActionOutcome(false, "安全策略拒绝结束系统核心 PID：" + pid);

        int selfPid = Process.GetCurrentProcess().Id;
        if (pid == selfPid)
            return new DesktopActionOutcome(false, "不能通过此动作结束霜铃自身进程。");

        Process target;
        try { target = Process.GetProcessById(pid); }
        catch (ArgumentException) { return new DesktopActionOutcome(false, "未找到 PID 为 " + pid + " 的运行中进程。"); }
        catch (Exception error) { return new DesktopActionOutcome(false, "无法访问目标进程：" + error.Message); }

        using (target)
        {
            string name = "";
            try { name = target.ProcessName; } catch (Exception) { }
            if (IsProtectedProcessName(name))
                return new DesktopActionOutcome(false, "安全策略禁止结束受保护的系统关键进程：" + name);

            try
            {
                if (!force)
                {
                    if (target.CloseMainWindow())
                        return new DesktopActionOutcome(true, "已向进程 " + name + " (PID " + pid + ") 发送温和关闭请求。");
                    return new DesktopActionOutcome(false, "进程 " + name + " (PID " + pid + ") 没有主窗口或未响应温和关闭，如需强制结束请使用 force=true 并确认。");
                }
                target.Kill();
                return new DesktopActionOutcome(true, "已强制结束进程 " + name + " (PID " + pid + ")。");
            }
            catch (Exception error)
            {
                return new DesktopActionOutcome(false, "结束进程失败：" + error.Message);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();
}
