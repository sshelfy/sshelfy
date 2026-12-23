using System.Globalization;
using System.Text.RegularExpressions;
using Sshelfy.Core.Hosts;

namespace Sshelfy.Core.Systemd;

public enum ServiceState
{
    Failed,

    /// <summary>It keeps crashing and systemd is about to start it again.</summary>
    Restarting,
    Running,

    /// <summary>A one-time job that ran and counts as active, such as loading firewall rules.</summary>
    Completed,
    Starting,
    Stopping,
    Stopped,
}

/// <summary>A systemd service as described by <c>systemctl show</c>.</summary>
/// <param name="Since">When it started, or stopped; null when it has not run since the server booted.</param>
/// <param name="ExitStatus">Exit code of the main process, or the signal number when <paramref name="KilledBySignal"/>.</param>
public sealed record ServiceInfo(
    string Name,
    string Description,
    ServiceState State,
    DateTimeOffset? Since,
    long? MemoryBytes,
    string Result,
    int ExitStatus,
    bool KilledBySignal,
    int Restarts,
    string StartupState,
    string? TriggeredBy)
{
    public bool IsFailed => State is ServiceState.Failed or ServiceState.Restarting;

    /// <summary>Something is there to stop.</summary>
    public bool IsActive => State is not (ServiceState.Failed or ServiceState.Stopped);

    public bool StartsAtBoot => StartupState is "enabled" or "enabled-runtime";

    /// <summary>Whether it can be told to start with the system or not. Other states are decided elsewhere, e.g. "static" by the units that need it.</summary>
    public bool CanChangeStartup => StartupState is "enabled" or "disabled";
}

public enum JournalAccess
{
    Unknown,

    /// <summary>The user only sees the entries of their own processes.</summary>
    OwnEntries,
    Full,
}

/// <summary>What <see cref="ServiceCommands.Overview"/> reads in one go.</summary>
/// <param name="ServerTime">The server's clock, which every other time here comes from.</param>
public sealed record ServicesOverview(
    IReadOnlyList<ServiceInfo> Services,
    DateTimeOffset ServerTime,
    string UserName,
    bool IsRoot,
    int SystemdVersion,
    string? OperatingSystem,
    JournalAccess JournalAccess);

public enum ServiceAction
{
    Start,
    Stop,
    Restart,
}

/// <summary>Shell commands for systemd services, and parsing of their output.</summary>
public static partial class ServiceCommands
{
    /// <summary>Exit code of <see cref="Overview"/> on a server that does not run systemd.</summary>
    public const int NoSystemd = 127;

    private const string Separator = "--sshelfy--";

    private const string Properties =
        "Id,Description,LoadState,ActiveState,SubState,UnitFileState,Result,ExecMainCode,ExecMainStatus,NRestarts,"
        + "MemoryCurrent,ActiveEnterTimestamp,InactiveEnterTimestamp,TriggeredBy";

    // systemctl prints times in the time zone of its environment and has no switch for a plain number before
    // version 247, hence TZ=UTC. '*.service' only matches units that are loaded: a disabled service that never ran is
    // not among them, so those are named one by one (without templates such as getty@.service, which are no services yet).
    private const string OverviewScript = $$"""
        if ! command -v systemctl >/dev/null 2>&1 || [ ! -d /run/systemd/system ]; then exit 127; fi
        LC_ALL=C; TZ=UTC; export LC_ALL TZ
        journal=unknown
        for d in /var/log/journal/* /run/log/journal/*; do
          [ -d "$d" ] || continue
          if [ -r "$d/system.journal" ]; then journal=full; break; fi
          journal=own
        done
        echo "time=$(date +%s)"
        echo "uid=$(id -u)"
        echo "user=$(id -un)"
        echo "systemd=$(systemctl --version | head -n 1)"
        echo "os=$(. /etc/os-release 2>/dev/null; echo "$PRETTY_NAME")"
        echo "journal=$journal"
        echo {{Separator}}
        systemctl show --no-pager --all --property={{Properties}} '*.service' $(
          systemctl list-unit-files --type=service --no-legend --no-pager --full 2>/dev/null | while read -r name state rest; do
            case "$name" in *@.service) continue;; esac
            case "$state" in alias|masked|masked-runtime) continue;; esac
            echo "$name"
          done)
        """;

    /// <summary>Lists every service with its state, plus what the user may read. Runs under sh, whatever the login shell is.</summary>
    public static string Overview { get; } = "sh -c " + StartupScript.Quote(OverviewScript.ReplaceLineEndings("\n"));

    /// <summary>One service in the format of <see cref="Overview"/>; much cheaper for the server than all of them.</summary>
    public static string Details(string service) =>
        "sh -c " + StartupScript.Quote(
            "LC_ALL=C; TZ=UTC; export LC_ALL TZ; echo \"time=$(date +%s)\"; echo " + Separator
            + "; systemctl show --no-pager --all --property=" + Properties + " \"$1\"") + " sh " + StartupScript.Quote(service);

    public static string Run(ServiceAction action, string service) =>
        $"systemctl {action.ToString().ToLowerInvariant()} {StartupScript.Quote(service)}";

    /// <summary>Has the service start with the system, or not. A running service keeps running.</summary>
    public static string SetStartup(bool startsAtBoot, string service) =>
        $"systemctl {(startsAtBoot ? "enable" : "disable")} {StartupScript.Quote(service)}";

    /// <summary>Null when the output is something else, as on a server without a POSIX shell.</summary>
    public static ServicesOverview? ParseOverview(string output)
    {
        var text = output.ReplaceLineEndings("\n");
        var split = text.IndexOf(Separator + "\n", StringComparison.Ordinal);
        if (split < 0)
            return null;

        var head = Fields(text[..split]);
        var services = new Dictionary<string, ServiceInfo>(StringComparer.Ordinal);
        foreach (var block in text[(split + Separator.Length + 1)..].Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            // A service listed twice (loaded and by file, or under an alias) has the same Id.
            if (ParseService(Fields(block)) is { } service)
                services.TryAdd(service.Name, service);
        }

        var version = Digits().Match(head.GetValueOrDefault("systemd", string.Empty));
        return new ServicesOverview(
            [.. services.Values.OrderBy(s => Rank(s.State)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)],
            long.TryParse(head.GetValueOrDefault("time"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : DateTimeOffset.UtcNow,
            head.GetValueOrDefault("user", string.Empty),
            head.GetValueOrDefault("uid") == "0",
            version.Success ? int.Parse(version.Value, CultureInfo.InvariantCulture) : 0,
            head.GetValueOrDefault("os") is { Length: > 0 } os ? os : null,
            head.GetValueOrDefault("journal") switch
            {
                "full" => JournalAccess.Full,
                "own" => JournalAccess.OwnEntries,
                _ => JournalAccess.Unknown,
            });
    }

    private static ServiceInfo? ParseService(Dictionary<string, string> f)
    {
        var name = f.GetValueOrDefault("Id", string.Empty);
        var active = f.GetValueOrDefault("ActiveState", string.Empty);
        var sub = f.GetValueOrDefault("SubState", string.Empty);
        var load = f.GetValueOrDefault("LoadState", string.Empty);
        // "not-found": another unit only mentions it. "masked": made impossible to start.
        if (!ServiceName().IsMatch(name) || (load is "not-found" or "masked" && active is "inactive" or ""))
            return null;

        var state = active switch
        {
            "failed" => ServiceState.Failed,
            "activating" when sub.StartsWith("auto-restart", StringComparison.Ordinal) => ServiceState.Restarting,
            "activating" => ServiceState.Starting,
            "deactivating" => ServiceState.Stopping,
            "active" or "reloading" or "refreshing" => sub == "exited" ? ServiceState.Completed : ServiceState.Running,
            _ => ServiceState.Stopped,
        };
        var since = Time(f.GetValueOrDefault(active is "active" or "reloading" or "refreshing" ? "ActiveEnterTimestamp" : "InactiveEnterTimestamp"));
        return new ServiceInfo(
            name,
            f.GetValueOrDefault("Description") is { Length: > 0 } description && description != name ? description : string.Empty,
            state,
            since,
            // "[not set]", or the largest 64-bit number in older versions, when memory is not counted.
            long.TryParse(f.GetValueOrDefault("MemoryCurrent"), NumberStyles.None, CultureInfo.InvariantCulture, out var memory) ? memory : null,
            f.GetValueOrDefault("Result", string.Empty),
            Number(f, "ExecMainStatus"),
            Number(f, "ExecMainCode") is 2 or 3, // CLD_KILLED, CLD_DUMPED
            Number(f, "NRestarts"),
            f.GetValueOrDefault("UnitFileState", string.Empty),
            f.GetValueOrDefault("TriggeredBy") is { Length: > 0 } trigger ? trigger : null);
    }

    private static int Rank(ServiceState state) => state switch
    {
        ServiceState.Failed or ServiceState.Restarting => 0,
        ServiceState.Running or ServiceState.Starting or ServiceState.Stopping => 1,
        ServiceState.Completed => 2,
        _ => 3,
    };

    private static Dictionary<string, string> Fields(string block)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in block.Split('\n'))
        {
            var equals = line.IndexOf('=');
            if (equals > 0)
                fields[line[..equals]] = line[(equals + 1)..].Trim();
        }

        return fields;
    }

    private static int Number(Dictionary<string, string> fields, string name) =>
        int.TryParse(fields.GetValueOrDefault(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : 0;

    // "Wed 2026-12-23 18:52:45 UTC"
    private static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParseExact(text, "ddd yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : null;

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    // The characters systemd allows; anything else is not a unit name, and must not look like an option either.
    [GeneratedRegex(@"^[A-Za-z0-9:_.\\@][A-Za-z0-9:_.\\@-]*\.service$")]
    private static partial Regex ServiceName();
}
