using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sshelfy.Core.Hosts;

namespace Sshelfy.Core.Systemd;

public enum JournalLevel
{
    Other,
    Warning,
    Error,
}

/// <param name="Cursor">The journal's own position of the entry; reading can go on after it.</param>
/// <param name="Source">Who wrote it, e.g. "systemd" or "nginx".</param>
public sealed record JournalEntry(string Cursor, DateTimeOffset Time, JournalLevel Level, string Message, int? ProcessId, string Source);

/// <summary>Shell commands for reading the systemd journal of one service, and parsing of their output.</summary>
public static partial class JournalCommands
{
    /// <summary>The newest entries, oldest first.</summary>
    /// <param name="since">Leave out older ones; null for no limit.</param>
    public static string Read(string service, DateTimeOffset? since, int count, int systemdVersion) =>
        Base(service, systemdVersion) + string.Create(CultureInfo.InvariantCulture, $" -n {Math.Clamp(count, 1, 100_000)}")
        + (since is { } s ? Since(s) : string.Empty);

    /// <summary>Everything after the entry at <paramref name="cursor"/> (or from <paramref name="since"/> on when there is none), then new entries as they come, without an end.</summary>
    public static string Follow(string service, string? cursor, DateTimeOffset since, int systemdVersion) =>
        Base(service, systemdVersion) + " -f --no-tail"
        + (cursor is null ? Since(since) : " --after-cursor=" + StartupScript.Quote(cursor));

    /// <summary>Reads one entry, to find out whether sudo lets the user read the journal.</summary>
    public const string AccessCheck = "journalctl --no-pager -q -n 1 -o cat";

    /// <summary>Typed into a terminal: the same log for reading there.</summary>
    public static string FollowInTerminal(string service, bool withSudo) =>
        (withSudo ? "sudo " : string.Empty) + "journalctl -f -n 100 -u " + StartupScript.Quote(service);

    // -a: without it, messages over 4 KB come back empty. Asking for single fields (since version 236) makes the
    // output about four times smaller.
    private static string Base(string service, int systemdVersion) =>
        "journalctl --no-pager -q -a -o json"
        + (systemdVersion >= 236 ? " --output-fields=MESSAGE,PRIORITY,_PID,SYSLOG_IDENTIFIER" : string.Empty)
        + " -u " + StartupScript.Quote(service);

    private static string Since(DateTimeOffset time) =>
        string.Create(CultureInfo.InvariantCulture, $" --since=@{time.ToUnixTimeSeconds()}");

    public static IReadOnlyList<JournalEntry> Parse(string output) =>
        [.. output.Split('\n').Select(ParseLine).OfType<JournalEntry>()];

    /// <summary>One line of <c>journalctl -o json</c>; null when it is not an entry.</summary>
    public static JournalEntry? ParseLine(string line)
    {
        line = line.Trim();
        if (!line.StartsWith('{'))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!long.TryParse(Text(root, "__REALTIME_TIMESTAMP"), NumberStyles.None, CultureInfo.InvariantCulture, out var microseconds))
                return null;
            var message = Clean(Text(root, "MESSAGE") ?? string.Empty);
            return new JournalEntry(
                Text(root, "__CURSOR") ?? string.Empty,
                DateTimeOffset.UnixEpoch.AddMicroseconds(microseconds),
                LevelOf(Text(root, "PRIORITY"), message),
                message,
                int.TryParse(Text(root, "_PID"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null,
                Text(root, "SYSLOG_IDENTIFIER") ?? string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException)
        {
            return null; // a line cut off by a dropped connection
        }
    }

    // A field is text, an array of bytes when it holds control characters (colours) or is no valid UTF-8, or an array
    // of those when the entry has the field more than once.
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) ? Text(value) : null;

    private static string? Text(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return value.GetString();
            case JsonValueKind.Array when value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.Number:
                return Encoding.UTF8.GetString([.. value.EnumerateArray().Select(b => b.TryGetByte(out var x) ? x : (byte)'?')]);
            case JsonValueKind.Array:
                return string.Join('\n', value.EnumerateArray().Select(Text).OfType<string>());
            default:
                return null;
        }
    }

    private static string Clean(string message) =>
        ControlCharacters().Replace(EscapeSequences().Replace(message, string.Empty), string.Empty).TrimEnd();

    // Whatever a service prints is filed as "info" (6), so its own "ERROR …" only shows in the text. The text can
    // raise a level, never lower it, and only by a marker near the start: "0 errors found" is not an error.
    private static JournalLevel LevelOf(string? priority, string message)
    {
        var level = priority switch
        {
            "0" or "1" or "2" or "3" => JournalLevel.Error,
            "4" => JournalLevel.Warning,
            _ => JournalLevel.Other,
        };
        if (level == JournalLevel.Error)
            return level;
        var start = message.Length > 120 ? message[..120] : message;
        return ErrorMarker().IsMatch(start) ? JournalLevel.Error
            : level == JournalLevel.Other && WarningMarker().IsMatch(start) ? JournalLevel.Warning
            : level;
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[@-_]")]
    private static partial Regex EscapeSequences();

    [GeneratedRegex(@"[\x00-\x08\x0B-\x1F\x7F]")]
    private static partial Regex ControlCharacters();

    // An upper-case word, "error:" at the start, [error], level=error, "level":"error".
    [GeneratedRegex(@"\b(?:ERROR|FATAL|CRITICAL|PANIC|SEVERE|EMERG|ALERT)\b|^(?i:error|fatal|panic|critical)\b\s*:|(?i:[\[<](?:error|err|crit|critical|fatal|panic|emerg|alert)[\]>])|(?i:\b(?:level|lvl|severity)""?\s*[=:]\s*""?(?:error|err|fatal|critical|crit|panic)\b)")]
    private static partial Regex ErrorMarker();

    [GeneratedRegex(@"\b(?:WARNING|WARN)\b|^(?i:warning|warn)\b\s*:|(?i:[\[<](?:warning|warn)[\]>])|(?i:\b(?:level|lvl|severity)""?\s*[=:]\s*""?(?:warning|warn)\b)")]
    private static partial Regex WarningMarker();
}

/// <summary>Number of entries in one slice of time.</summary>
public readonly record struct JournalBar(int Errors, int Warnings, int Other)
{
    public int Total => Errors + Warnings + Other;
}

public static class JournalHistogram
{
    /// <summary>Counts entries in <paramref name="count"/> equal slices from <paramref name="from"/> to <paramref name="to"/>; entries outside are left out.</summary>
    public static IReadOnlyList<JournalBar> Build(IEnumerable<JournalEntry> entries, DateTimeOffset from, DateTimeOffset to, int count)
    {
        var bars = new JournalBar[count];
        var length = (to - from).Ticks;
        if (length <= 0)
            return bars;
        foreach (var entry in entries)
        {
            var offset = (entry.Time - from).Ticks;
            if (offset < 0 || offset > length)
                continue;
            ref var bar = ref bars[(int)Math.Min(count - 1, offset * (double)count / length)];
            bar = entry.Level switch
            {
                JournalLevel.Error => bar with { Errors = bar.Errors + 1 },
                JournalLevel.Warning => bar with { Warnings = bar.Warnings + 1 },
                _ => bar with { Other = bar.Other + 1 },
            };
        }

        return bars;
    }
}
