using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KeylessHarness;

/// <summary>
/// ID-4: the read-only system_stats tool — CPU load, memory, disks, uptime, battery and OS.
/// It only reads what the system already knows, needs no administrator rights and answers in under a second.
/// </summary>
public partial class App
{
    async Task<ToolResult> ToolSystemStats(JsonObject a, ToolCtx ctx)
    {
        var ct = ctx?.Signal ?? CancellationToken.None;
        var cpu = await CpuLoad(ct);
        var mem = MemoryInfo();
        var disks = new JsonArray();
        DriveInfo[] allDrives;
        try { allDrives = DriveInfo.GetDrives(); }
        catch { allDrives = Array.Empty<DriveInfo>(); }
        foreach (var d in allDrives)
        {
            try
            {
                // Check DriveType BEFORE IsReady: IsReady probes disconnected Network/CDRom/Removable drives and can stall 10-30s.
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                var total = d.TotalSize;
                var free = Math.Clamp(d.AvailableFreeSpace, 0, total);
                disks.Add(new JsonObject
                {
                    ["name"] = FormatDriveName(d.Name),
                    ["total_bytes"] = total,
                    ["free_bytes"] = free,
                    ["used_percent"] = Percent(total - free, total),
                });
            }
            catch { } // a disk that just went away is not worth an error
        }
        var up = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64));
        var battery = BatteryInfo();
        var o = new JsonObject
        {
            ["os"] = RuntimeInformation.OSDescription.Trim(),
            ["os_version"] = Environment.OSVersion.VersionString,
            ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
            ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["cpu"] = new JsonObject { ["load_percent"] = cpu, ["cores"] = Environment.ProcessorCount },
            ["memory"] = new JsonObject
            {
                ["total_bytes"] = mem.total, ["free_bytes"] = mem.free,
                ["used_percent"] = mem.total > 0 ? Percent(mem.total - mem.free, mem.total) : 0,
            },
            ["disks"] = disks,
            ["uptime_seconds"] = (long)up.TotalSeconds,
            ["uptime"] = FmtUptime(up),
            ["battery"] = battery,
        };
        return new ToolResult(o.ToJsonString());
    }

    internal static double Percent(long part, long whole) => whole <= 0 ? 0 : Math.Round(Math.Clamp(part * 100.0 / whole, 0, 100), 1);

    internal static string FormatDriveName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var trimmed = name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length > 0 ? trimmed : name; // keep "/" on Unix instead of returning ""
    }

    internal static string FmtUptime(TimeSpan t)
    {
        var parts = new List<string>();
        if (t.Days > 0) parts.Add($"{t.Days}d");
        if (t.Hours > 0 || parts.Count > 0) parts.Add($"{t.Hours}h");
        parts.Add($"{t.Minutes}m");
        return string.Join(" ", parts);
    }

    // ───────────── CPU ─────────────

    async Task<double> CpuLoad(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return await WindowsCpuLoad(ct);
            if (OperatingSystem.IsLinux()) return await LinuxCpuLoad(ct);
            if (OperatingSystem.IsMacOS()) return MacCpuLoad();
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return 0; // unknown is better than a wrong number
    }

    static async Task<double> WindowsCpuLoad(CancellationToken ct)
    {
        if (!GetSystemTimes(out var i1, out var k1, out var u1)) return 0;
        await Task.Delay(250, ct); // a short sample, no blocking of the UI
        if (!GetSystemTimes(out var i2, out var k2, out var u2)) return 0;
        var idle = FileTime(i2) - FileTime(i1);
        var total = FileTime(k2) - FileTime(k1) + (FileTime(u2) - FileTime(u1)); // kernel time includes idle
        return total <= 0 ? 0 : Math.Round(Math.Clamp((total - idle) * 100.0 / total, 0, 100), 1);
    }

    static long FileTime(FILETIME t) => ((long)t.dwHighDateTime << 32) | t.dwLowDateTime;

    static async Task<double> LinuxCpuLoad(CancellationToken ct)
    {
        static long[] Line()
        {
            var p = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return p.Skip(1).Take(8).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
        }
        var a = Line();
        await Task.Delay(250, ct);
        var b = Line();
        if (a.Length < 5 || b.Length < 5) return 0;
        long idle = Math.Max(0, (b[3] + b[4]) - (a[3] + a[4]));
        long total = Math.Max(0, b.Sum() - a.Sum());
        return total <= 0 ? 0 : Math.Round(Math.Clamp((total - idle) * 100.0 / total, 0, 100), 1);
    }

    static double MacCpuLoad()
    {
        // ps gives each process's share of one core; the sum over cores is the machine's load
        var text = RunToolText("ps", new[] { "-A", "-o", "%cpu" });
        var sum = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Sum(l => double.TryParse(l.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);
        return Math.Round(Math.Clamp(sum / Math.Max(1, Environment.ProcessorCount), 0, 100), 1);
    }

    // ───────────── Memory ─────────────

    static (long total, long free) MemoryInfo()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref m)) return ((long)m.ullTotalPhys, (long)m.ullAvailPhys);
            }
            if (OperatingSystem.IsLinux())
            {
                long total = 0, avail = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    var p = line.Split(':', 2, StringSplitOptions.TrimEntries);
                    if (p.Length != 2) continue;
                    var kb = long.TryParse(p[1].Split(' ')[0], out var v) ? v * 1024 : 0;
                    if (p[0] == "MemTotal") total = kb;
                    else if (p[0] == "MemAvailable") avail = kb;
                }
                return (total, avail);
            }
            if (OperatingSystem.IsMacOS())
            {
                var total = long.TryParse(RunToolText("sysctl", new[] { "-n", "hw.memsize" }).Trim(), out var t) ? t : 0;
                var free = ParseMacFreeBytes(RunToolText("vm_stat", Array.Empty<string>()), Environment.SystemPageSize);
                return (total, free);
            }
        }
        catch { }
        return (0, 0);
    }

    internal static long ParseMacFreeBytes(string vmStatOutput, int fallbackPageSize)
    {
        if (string.IsNullOrEmpty(vmStatOutput)) return 0;
        long pageSize = fallbackPageSize > 0 ? fallbackPageSize : 4096;
        var pm = Regex.Match(vmStatOutput, @"page size of (\d+) bytes", RegexOptions.IgnoreCase);
        if (pm.Success && long.TryParse(pm.Groups[1].Value, out var parsed) && parsed > 0) pageSize = parsed;
        long freePages = 0;
        foreach (var line in vmStatOutput.Split('\n'))
        {
            var p = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (p.Length == 2 && p[0].StartsWith("Pages free"))
                freePages = long.TryParse(p[1].Trim().TrimEnd('.'), out var v) ? v : 0;
        }
        return freePages * pageSize;
    }

    // ───────────── Battery ─────────────

    static JsonObject BatteryInfo()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!GetSystemPowerStatus(out var s) || (s.BatteryFlag & 128) != 0 || s.BatteryLifePercent == 255) return null; // no battery
                return new JsonObject { ["percent"] = Math.Min((int)s.BatteryLifePercent, 100), ["charging"] = s.ACLineStatus == 1 };
            }
            if (OperatingSystem.IsLinux())
            {
                var dir = Directory.Exists("/sys/class/power_supply")
                    ? Directory.GetDirectories("/sys/class/power_supply").FirstOrDefault(d => Path.GetFileName(d).StartsWith("BAT"))
                    : null;
                if (dir == null) return null;
                var cap = File.ReadAllText(Path.Combine(dir, "capacity")).Trim();
                var state = File.Exists(Path.Combine(dir, "status")) ? File.ReadAllText(Path.Combine(dir, "status")).Trim() : "";
                if (!int.TryParse(cap, out var pct)) return null;
                return new JsonObject { ["percent"] = Math.Clamp(pct, 0, 100), ["charging"] = state.Equals("Charging", StringComparison.OrdinalIgnoreCase) };
            }
            if (OperatingSystem.IsMacOS())
                return ParseMacBattery(RunToolText("pmset", new[] { "-g", "batt" }));
        }
        catch { }
        return null;
    }

    internal static JsonObject ParseMacBattery(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Contains("no batteries", StringComparison.OrdinalIgnoreCase) || !text.Contains('%')) return null;
        var pct = Regex.Match(text, @"(\d+)%");
        if (!pct.Success) return null;
        var discharging = Regex.IsMatch(text, @"\bdischarging\b", RegexOptions.IgnoreCase);
        var charging = !discharging && (text.Contains("AC Power", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(text, @"\bcharging\b", RegexOptions.IgnoreCase));
        return new JsonObject
        {
            ["percent"] = Math.Clamp(int.Parse(pct.Groups[1].Value), 0, 100),
            ["charging"] = charging,
        };
    }

    // ───────────── helpers ─────────────

    internal static string RunToolText(string bin, string[] argv, int timeoutMs = 1500)
    {
        try
        {
            var psi = new ProcessStartInfo(bin)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var x in argv) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi);
            if (p == null) return "";
            // Drain both stdout and stderr concurrently so a chatty stderr pipe can never deadlock WaitForExit.
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(500); } catch { }
                return "";
            }
            try { Task.WaitAll(new Task[] { outTask, errTask }, 500); } catch { }
            return outTask.IsCompletedSuccessfully ? outTask.Result : "";
        }
        catch { return ""; }
    }

    // ───────────── Windows ─────────────

    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
