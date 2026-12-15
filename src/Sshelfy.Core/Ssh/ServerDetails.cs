using System.Globalization;

namespace Sshelfy.Core.Ssh;

/// <summary>Busy and total CPU time of the whole machine or one core, in clock ticks since boot.</summary>
public sealed record CpuTimes(long Busy, long Total);

/// <summary>A mounted filesystem with real storage behind it.</summary>
public sealed record DiskUsage(string Mount, string Device, string Type, long TotalKb, long UsedKb)
{
    public double Percent => TotalKb > 0 ? 100.0 * UsedKb / TotalKb : 0;
}

/// <summary>Byte counters of a network interface since boot.</summary>
public sealed record NetworkCounters(string Name, long ReceivedBytes, long SentBytes);

/// <summary>A process measured over the probe's own one-second window.</summary>
public sealed record TopProcess(int Pid, string Name, double CpuPercent, long MemoryKb);

/// <summary>One reading for the server panel, taken by <see cref="ServerDetailsProbe.Command"/>.</summary>
public sealed record ServerSnapshot(
    CpuTimes Cpu,
    IReadOnlyList<CpuTimes> Cores,
    long MemoryTotalKb,
    long MemoryAvailableKb,
    long SwapTotalKb,
    long SwapFreeKb,
    IReadOnlyList<DiskUsage> Disks,
    IReadOnlyList<NetworkCounters> Interfaces,
    string? DefaultInterface,
    IReadOnlyList<TopProcess> Processes,
    TimeSpan Uptime,
    double Load1,
    double Load5,
    double Load15,
    string? OperatingSystem,
    string? Kernel,
    string? CpuModel)
{
    /// <summary>The filesystem mounted at /, which the status bar shows.</summary>
    public DiskUsage? RootDisk => Disks.FirstOrDefault(d => d.Mount == "/");

    /// <summary>The same reading in the shape the status bar uses.</summary>
    public ServerSample ToSample() =>
        new(Cpu.Busy, Cpu.Total, MemoryTotalKb, MemoryAvailableKb, RootDisk?.TotalKb ?? 0, RootDisk?.UsedKb ?? 0, Uptime, Load1);
}

/// <summary>Usage of one interface between two snapshots.</summary>
public sealed record NetworkRate(string Name, double ReceivedPerSecond, double SentPerSecond, long ReceivedBytes, long SentBytes);

/// <summary>What changed between two snapshots: CPU usage and network speed need two readings.</summary>
public sealed record ServerRates(double? CpuPercent, IReadOnlyList<double> CorePercents, IReadOnlyList<NetworkRate> Interfaces, NetworkRate? Total)
{
    public static ServerRates Between(ServerSnapshot? previous, ServerSnapshot current)
    {
        var cores = current.Cores.Select((core, i) =>
            previous is not null && i < previous.Cores.Count ? Percent(previous.Cores[i], core) ?? 0 : 0).ToList();

        var seconds = previous is null ? 0 : (current.Uptime - previous.Uptime).TotalSeconds;
        var rates = current.Interfaces.Select(now =>
        {
            var before = previous?.Interfaces.FirstOrDefault(i => i.Name == now.Name);
            return before is null || seconds <= 0
                ? new NetworkRate(now.Name, 0, 0, now.ReceivedBytes, now.SentBytes)
                : new NetworkRate(now.Name,
                    Math.Max(0, now.ReceivedBytes - before.ReceivedBytes) / seconds,
                    Math.Max(0, now.SentBytes - before.SentBytes) / seconds,
                    now.ReceivedBytes, now.SentBytes);
        }).ToList();

        // Bridges carry the traffic of their ports, so adding interfaces up would count it twice:
        // the interface of the default route stands for the server's traffic.
        var total = rates.FirstOrDefault(r => r.Name == current.DefaultInterface) ?? (rates.Count == 1 ? rates[0] : null);
        return new ServerRates(previous is null ? null : Percent(previous.Cpu, current.Cpu), cores, rates, total);
    }

    private static double? Percent(CpuTimes before, CpuTimes now)
    {
        var total = now.Total - before.Total;
        return total > 0 ? Math.Clamp(100.0 * (now.Busy - before.Busy) / total, 0, 100) : null;
    }
}

/// <summary>
/// Reads everything the server panel shows in one exec channel: CPU per core, memory and swap, filesystems,
/// network counters, the busiest processes and what the system is. POSIX shell and BusyBox tools only.
/// </summary>
public static class ServerDetailsProbe
{
    private const string Separator = "--sshelfy--";
    private const int MaxDisks = 8;

    // Processes are measured on the server over one second, so only the top five travel back.
    // The process name sits in parentheses and may hold spaces, so fields are counted from the last ")".
    private const string ProcessScript =
        """{ head -n1 /proc/stat; cat /proc/[0-9]*/stat; echo ==; sleep 1; head -n1 /proc/stat; cat /proc/[0-9]*/stat; } 2>/dev/null | awk -v ps="$(getconf PAGESIZE 2>/dev/null || echo 4096)" '""" +
        """/^cpu /{t=0;for(i=2;i<=9&&i<=NF;i++)t+=$i;if(p)t1=t;else t0=t;next} """ +
        """/^==$/{p=1;next} """ +
        """{c=0;for(i=length($0);i>0;i--)if(substr($0,i,1)==")"){c=i;break};if(!c)next;o=index($0,"(");n=split(substr($0,c+2),f," ");if(n<22)next;k=$1;v=f[12]+f[13];""" +
        """if(!p)a[k]=v;else if(k in a){d[k]=v-a[k];m[k]=f[22];nm[k]=substr($0,o+1,c-o-1)}} """ +
        """END{dt=t1-t0;if(dt<=0)exit;for(j=0;j<5;j++){b="";bv=-1;bm=-1;for(k in d)if(d[k]>bv||(d[k]==bv&&m[k]>bm)){b=k;bv=d[k];bm=m[k]};if(b=="")break;printf "%s %.1f %d %s\n",b,100*bv/dt,m[b]*ps/1024,nm[b];delete d[b]}}'""" +
        // The kernel cuts names at 15 characters: those take the program name (never its arguments) from the command line.
        """ | while read -r pid cpu mem name; do if [ ${#name} -eq 15 ]; then a=$(tr '\0' '\n' < /proc/$pid/cmdline 2>/dev/null | head -n1); a=${a%%: *}; a=${a##*/}; case "$a" in "$name"*) name=$(printf %s "$a" | cut -c1-40);; esac; fi; echo "$pid $cpu $mem $name"; done""";

    /// <summary>POSIX command printing the sections <see cref="Parse"/> reads. Takes about a second (the process sample).</summary>
    public const string Command =
        "LC_ALL=C; export LC_ALL; grep '^cpu' /proc/stat; echo " + Separator +
        "; cat /proc/meminfo; echo " + Separator +
        "; df -kP 2>/dev/null; echo " + Separator +
        "; cat /proc/mounts 2>/dev/null; echo " + Separator +
        "; cat /proc/uptime /proc/loadavg; echo " + Separator +
        "; cat /proc/net/dev 2>/dev/null; echo " + Separator +
        "; " + ProcessScript + "; echo " + Separator +
        "; echo \"kernel=$(uname -r 2>/dev/null)\"" +
        "; echo \"os=$(. /etc/os-release 2>/dev/null; echo \"$PRETTY_NAME\")\"" +
        "; echo \"cpu=$(grep -m1 -E '^(model name|Hardware|cpu model|Model)' /proc/cpuinfo 2>/dev/null | cut -d: -f2-)\"" +
        "; echo \"route=$(awk '$2==\"00000000\"{print $1;exit}' /proc/net/route 2>/dev/null)\"" +
        "; true";

    /// <summary>Null when the output is not what a Linux server prints.</summary>
    public static ServerSnapshot? Parse(string output)
    {
        var sections = output.Replace("\r", string.Empty).Split(Separator + "\n");
        if (sections.Length != 8)
            return null;

        CpuTimes? cpu = null;
        var cores = new List<CpuTimes>();
        foreach (var line in sections[0].Split('\n'))
        {
            var fields = ServerStatsProbe.Fields(line);
            if (fields.Length < 5 || !fields[0].StartsWith("cpu", StringComparison.Ordinal) || Times(fields) is not { } times)
                continue;
            if (fields[0] == "cpu")
                cpu = times;
            else
                cores.Add(times);
        }

        if (cpu is null)
            return null;

        var memory = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in sections[1].Split('\n'))
        {
            var fields = ServerStatsProbe.Fields(line);
            if (fields.Length >= 2 && ServerStatsProbe.Long(fields[1]) is { } value)
                memory[fields[0].TrimEnd(':')] = value;
        }

        if (!memory.TryGetValue("MemTotal", out var memTotal))
            return null;
        var memAvailable = memory.TryGetValue("MemAvailable", out var available)
            ? available
            : memory.GetValueOrDefault("MemFree") + memory.GetValueOrDefault("Buffers") + memory.GetValueOrDefault("Cached");

        var tail = ServerStatsProbe.Fields(sections[4]);
        if (tail.Length < 5
            || !TryDouble(tail[0], out var uptime)
            || !TryDouble(tail[2], out var load1)
            || !TryDouble(tail[3], out var load5)
            || !TryDouble(tail[4], out var load15))
            return null;

        var info = sections[7].Split('\n')
            .Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2 && p[1].Trim().Length > 0)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.Ordinal);

        return new ServerSnapshot(
            cpu, cores, memTotal, memAvailable,
            memory.GetValueOrDefault("SwapTotal"), memory.GetValueOrDefault("SwapFree"),
            Disks(sections[2], sections[3]), Interfaces(sections[5]), info.GetValueOrDefault("route"),
            Processes(sections[6]),
            TimeSpan.FromSeconds(uptime), load1, load5, load15,
            info.GetValueOrDefault("os"), info.GetValueOrDefault("kernel"), info.GetValueOrDefault("cpu"));
    }

    // cpu  user nice system idle iowait irq softirq steal (guest time is already inside user)
    private static CpuTimes? Times(string[] fields)
    {
        var ticks = fields.Skip(1).Take(8).Select(ServerStatsProbe.Long).ToArray();
        if (ticks.Any(t => t is null))
            return null;
        var total = ticks.Sum(t => t!.Value);
        var idle = ticks[3]!.Value + (ticks.Length > 4 ? ticks[4]!.Value : 0);
        return new CpuTimes(total - idle, total);
    }

    private static readonly HashSet<string> PseudoFilesystems = new(StringComparer.Ordinal)
    {
        "tmpfs", "devtmpfs", "ramfs", "squashfs", "overlay", "proc", "sysfs", "cgroup", "cgroup2", "devpts",
        "mqueue", "debugfs", "tracefs", "securityfs", "pstore", "bpf", "autofs", "hugetlbfs", "fusectl",
        "configfs", "efivarfs", "binfmt_misc", "nsfs", "rpc_pipefs", "fuse.lxcfs", "fuse.snapfuse", "nfsd",
    };

    private static readonly string[] HiddenMounts = ["/boot", "/snap/", "/run", "/dev", "/sys", "/proc", "/etc/", "/var/lib/docker/", "/var/lib/kubelet/"];

    // Filesystem 1024-blocks Used Available Capacity Mounted-on, plus the types from /proc/mounts.
    internal static IReadOnlyList<DiskUsage> Disks(string df, string mounts)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in mounts.Split('\n'))
        {
            var fields = ServerStatsProbe.Fields(line);
            if (fields.Length >= 3)
                types[fields[1].Replace("\\040", " ", StringComparison.Ordinal)] = fields[2];
        }

        var disks = new List<DiskUsage>();
        foreach (var line in df.Split('\n').Skip(1))
        {
            var fields = ServerStatsProbe.Fields(line);
            if (fields.Length < 6 || ServerStatsProbe.Long(fields[1]) is not { } total || ServerStatsProbe.Long(fields[2]) is not { } used || total == 0)
                continue;

            var mount = string.Join(' ', fields.Skip(5));
            var type = types.GetValueOrDefault(mount, string.Empty);
            var isRoot = mount == "/";
            if (!isRoot && (PseudoFilesystems.Contains(type) || HiddenMounts.Any(h => mount == h.TrimEnd('/') || mount.StartsWith(h, StringComparison.Ordinal))))
                continue;
            if (!isRoot && disks.Any(d => d.Device == fields[0]))
                continue; // the same device mounted again (bind mounts, btrfs subvolumes)

            disks.Add(new DiskUsage(mount, fields[0], type, total, used));
        }

        return [.. disks.OrderBy(d => d.Mount != "/").ThenBy(d => d.Mount, StringComparer.Ordinal).Take(MaxDisks)];
    }

    private static readonly string[] VirtualInterfaces =
        ["lo", "veth", "docker", "br-", "virbr", "cni", "flannel", "cali", "kube", "vnet", "tap", "fwbr", "fwpr", "fwln", "lxc", "vxlan"];

    // Inter-|   Receive ...
    //  face |bytes packets errs drop fifo frame compressed multicast|bytes packets …
    //   eth0: 1234 5 0 0 0 0 0 0 5678 6 0 0 0 0 0 0
    internal static IReadOnlyList<NetworkCounters> Interfaces(string netDev)
    {
        var list = new List<NetworkCounters>();
        foreach (var line in netDev.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            var name = line[..colon].Trim();
            if (name.Length == 0 || VirtualInterfaces.Any(v => name == v || (v != "lo" && name.StartsWith(v, StringComparison.Ordinal))))
                continue;
            var fields = ServerStatsProbe.Fields(line[(colon + 1)..]);
            if (fields.Length < 9 || ServerStatsProbe.Long(fields[0]) is not { } received || ServerStatsProbe.Long(fields[8]) is not { } sent)
                continue;
            list.Add(new NetworkCounters(name, received, sent));
        }

        return list;
    }

    // pid cpu% rss-kb name (the name may hold spaces)
    internal static IReadOnlyList<TopProcess> Processes(string text)
    {
        var list = new List<TopProcess>();
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split(' ', 4);
            if (fields.Length == 4
                && int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                && TryDouble(fields[1], out var cpu)
                && ServerStatsProbe.Long(fields[2]) is { } memory)
                list.Add(new TopProcess(pid, fields[3], cpu, memory));
        }

        return list;
    }

    private static bool TryDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
