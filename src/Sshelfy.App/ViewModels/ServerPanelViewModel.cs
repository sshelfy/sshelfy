using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Sshelfy.App.Localization;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.ViewModels;

public sealed record ServerProcessRow(string Name, int Pid, string Cpu, string Memory);

public sealed record ServerDiskRow(string Mount, string Detail, double Percent, string PercentText, string Size)
{
    public bool IsNearlyFull => Percent >= 90;
}

public sealed record ServerInterfaceRow(string Name, string Received, string Sent, string Totals);

/// <summary>What the server panel shows for one SSH session: gauges, recent history and lists, updated by the session's probe.</summary>
public sealed partial class ServerPanelViewModel : ViewModelBase
{
    /// <summary>Points kept for the history lines (about two minutes at one reading every two seconds).</summary>
    public const int HistoryLength = 60;

    private readonly List<double> _cpu = [];
    private readonly List<double> _memory = [];
    private readonly List<double> _received = [];
    private readonly List<double> _sent = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    public partial bool HasData { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    public partial bool IsUnavailable { get; private set; }

    public bool IsWaiting => !HasData && !IsUnavailable;

    [ObservableProperty] public partial double CpuPercent { get; private set; }
    [ObservableProperty] public partial string CpuText { get; private set; } = "–";
    [ObservableProperty] public partial string CpuCaption { get; private set; } = string.Empty;

    [ObservableProperty] public partial double MemoryPercent { get; private set; }
    [ObservableProperty] public partial string MemoryText { get; private set; } = "–";
    [ObservableProperty] public partial string MemoryCaption { get; private set; } = string.Empty;

    [ObservableProperty] public partial double DiskPercent { get; private set; }
    [ObservableProperty] public partial string DiskText { get; private set; } = "–";
    [ObservableProperty] public partial string DiskCaption { get; private set; } = string.Empty;

    [ObservableProperty] public partial double LoadPercent { get; private set; }
    [ObservableProperty] public partial string LoadText { get; private set; } = "–";
    [ObservableProperty] public partial string LoadCaption { get; private set; } = string.Empty;

    [ObservableProperty] public partial IReadOnlyList<double> CpuHistory { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<double> MemoryHistory { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<double> ReceivedHistory { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<double> SentHistory { get; private set; } = [];

    /// <summary>Top of the network chart, shared by both lines so they compare.</summary>
    [ObservableProperty] public partial double NetworkScale { get; private set; }

    [ObservableProperty] public partial string ReceivedText { get; private set; } = "–";
    [ObservableProperty] public partial string SentText { get; private set; } = "–";
    [ObservableProperty] public partial string NetworkScaleText { get; private set; } = string.Empty;

    [ObservableProperty] public partial IReadOnlyList<double> CorePercents { get; private set; } = [];
    [ObservableProperty] public partial string CoresCaption { get; private set; } = string.Empty;

    [ObservableProperty] public partial IReadOnlyList<ServerProcessRow> Processes { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ServerDiskRow> Disks { get; private set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInterfaces))]
    public partial IReadOnlyList<ServerInterfaceRow> Interfaces { get; private set; } = [];

    public bool HasInterfaces => Interfaces.Count > 0;

    [ObservableProperty] public partial string OperatingSystem { get; private set; } = "–";
    [ObservableProperty] public partial string Kernel { get; private set; } = "–";
    [ObservableProperty] public partial string CpuModel { get; private set; } = "–";
    [ObservableProperty] public partial string Uptime { get; private set; } = "–";
    [ObservableProperty] public partial string LoadAverages { get; private set; } = "–";
    [ObservableProperty] public partial string Swap { get; private set; } = "–";

    /// <summary>
    /// Shows a reading; <paramref name="previous"/> (null after a pause) gives the rates, and
    /// <paramref name="cpuPercent"/> from the status bar's readings fills in CPU usage until it does.
    /// </summary>
    public void Update(ServerSnapshot snapshot, ServerSnapshot? previous, double? cpuPercent = null)
    {
        var rates = ServerRates.Between(previous, snapshot);
        var cores = Math.Max(1, snapshot.Cores.Count);
        var c = CultureInfo.InvariantCulture;

        if ((rates.CpuPercent ?? cpuPercent) is { } cpu)
        {
            CpuPercent = cpu;
            CpuText = Percent(cpu);
            Push(_cpu, cpu);
            CpuHistory = [.. _cpu];
        }

        CpuCaption = snapshot.Cores.Count == 1 ? Loc.T("1 core") : Loc.F("{0} cores", cores);

        var used = snapshot.MemoryTotalKb - snapshot.MemoryAvailableKb;
        MemoryPercent = snapshot.MemoryTotalKb > 0 ? 100.0 * used / snapshot.MemoryTotalKb : 0;
        MemoryText = Percent(MemoryPercent);
        MemoryCaption = Pair(used, snapshot.MemoryTotalKb);
        Push(_memory, MemoryPercent);
        MemoryHistory = [.. _memory];

        if (snapshot.RootDisk is { } root)
        {
            DiskPercent = root.Percent;
            DiskText = Percent(root.Percent);
            DiskCaption = Pair(root.UsedKb, root.TotalKb);
        }

        LoadPercent = Math.Clamp(100 * snapshot.Load1 / cores, 0, 100);
        LoadText = snapshot.Load1.ToString("0.00", c);
        LoadCaption = Loc.F("{0} per core", (snapshot.Load1 / cores).ToString("0.00", c));
        LoadAverages = string.Create(c, $"{snapshot.Load1:0.00} / {snapshot.Load5:0.00} / {snapshot.Load15:0.00}");

        if (rates.Total is { } total)
        {
            ReceivedText = Rate(total.ReceivedPerSecond);
            SentText = Rate(total.SentPerSecond);
            if (previous is not null)
            {
                Push(_received, total.ReceivedPerSecond);
                Push(_sent, total.SentPerSecond);
                ReceivedHistory = [.. _received];
                SentHistory = [.. _sent];
                NetworkScale = Math.Max(1024, _received.Concat(_sent).Max());
                NetworkScaleText = Rate(NetworkScale);
            }
        }

        CorePercents = rates.CorePercents;
        CoresCaption = cores.ToString(c);
        Processes = [.. snapshot.Processes.Select(p => new ServerProcessRow(p.Name, p.Pid, Percent(p.CpuPercent, decimals: true), Bytes(p.MemoryKb * 1024)))];
        Disks = [.. snapshot.Disks.Select(d => new ServerDiskRow(
            d.Mount,
            string.IsNullOrEmpty(d.Type) || d.Type == d.Device ? d.Device : $"{d.Type} · {d.Device}",
            d.Percent,
            Percent(d.Percent),
            $"{Gigabytes(d.UsedKb)} / {Gigabytes(d.TotalKb)}"))];
        Interfaces = [.. rates.Interfaces.Select(i => new ServerInterfaceRow(
            i.Name,
            "↓ " + Rate(i.ReceivedPerSecond),
            "↑ " + Rate(i.SentPerSecond),
            Loc.F("Since boot: ↓ {0}  ↑ {1}", Bytes(i.ReceivedBytes), Bytes(i.SentBytes))))];

        OperatingSystem = snapshot.OperatingSystem ?? "–";
        Kernel = snapshot.Kernel ?? "–";
        CpuModel = snapshot.CpuModel ?? "–";
        Uptime = ServerStats.FormatUptime(snapshot.Uptime);
        Swap = snapshot.SwapTotalKb > 0
            ? $"{Gigabytes(snapshot.SwapTotalKb - snapshot.SwapFreeKb)} / {Gigabytes(snapshot.SwapTotalKb)}"
            : Loc.T("None");

        IsUnavailable = false;
        HasData = true;
    }

    /// <summary>The server does not have /proc (not Linux) or the probe failed.</summary>
    public void MarkUnavailable()
    {
        HasData = false;
        IsUnavailable = true;
    }

    /// <summary>A new connection starts with empty history.</summary>
    public void Reset()
    {
        _cpu.Clear();
        _memory.Clear();
        _received.Clear();
        _sent.Clear();
        CpuHistory = MemoryHistory = ReceivedHistory = SentHistory = [];
        HasData = false;
        IsUnavailable = false;
    }

    private static void Push(List<double> history, double value)
    {
        history.Add(value);
        if (history.Count > HistoryLength)
            history.RemoveAt(0);
    }

    private static string Percent(double value, bool decimals = false) =>
        (decimals && value is > 0 and < 10 ? value.ToString("0.0", CultureInfo.InvariantCulture) : value.ToString("0", CultureInfo.InvariantCulture)) + "%";

    /// <summary>"2.5/5.8 GB": short enough for the caption under a gauge.</summary>
    private static string Pair(long usedKb, long totalKb) =>
        Gigabytes(usedKb).Replace(" GB", string.Empty, StringComparison.Ordinal) + "/" + Gigabytes(totalKb);

    private static string Gigabytes(long kb) =>
        (kb / 1024.0 / 1024.0).ToString(kb >= 100L * 1024 * 1024 ? "0" : "0.0", CultureInfo.InvariantCulture) + " GB";

    internal static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        var format = unit == 0 || bytes >= 100 ? "0" : "0.0";
        return bytes.ToString(format, CultureInfo.InvariantCulture) + " " + units[unit];
    }

    internal static string Rate(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";
}
