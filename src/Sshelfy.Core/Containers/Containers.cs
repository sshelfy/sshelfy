using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sshelfy.Core.Containers;

/// <summary>A container as listed by <c>docker ps -a</c> (or podman).</summary>
public sealed record ContainerInfo(string Id, string Name, string Image, string State, string Status, string Ports)
{
    public bool IsRunning => string.Equals(State, "running", StringComparison.OrdinalIgnoreCase);

    public bool IsPaused => string.Equals(State, "paused", StringComparison.OrdinalIgnoreCase);
}

public enum ContainerAction
{
    Start,
    Stop,
    Restart,
}

/// <summary>Shell commands for working with containers on a server, and parsing of their output.</summary>
public static partial class ContainerCommands
{
    /// <summary>Prints the container engine to use ("docker" or "podman"); exit code 127 when there is none.</summary>
    public const string DetectEngine =
        "if command -v docker >/dev/null 2>&1; then echo docker; elif command -v podman >/dev/null 2>&1; then echo podman; else exit 127; fi";

    /// <summary>Exit code of <see cref="DetectEngine"/> when neither docker nor podman is installed.</summary>
    public const int NotInstalled = 127;

    public static string List(string engine) => $"{Engine(engine)} ps -a --no-trunc --format '{{{{json .}}}}'";

    public static string Logs(string engine, string container, int lines) =>
        $"{Engine(engine)} logs --tail {Math.Clamp(lines, 1, 100_000)} --timestamps {Quote(container)} 2>&1";

    public static string ShortenTimes(string log, DateTimeOffset now) =>
        LineTime().Replace(log, match =>
        {
            if (!DateTimeOffset.TryParse(match.Groups["time"].Value + match.Groups["zone"].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return match.Value;
            var local = time.ToOffset(now.Offset);
            return $"\e[36m{local.ToString(local.Date == now.Date ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\e[39m ";
        });

    [GeneratedRegex(@"^(?<time>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.\d+)?(?<zone>Z|[+-]\d\d:\d\d) ", RegexOptions.Multiline)]
    private static partial Regex LineTime();

    public static string Run(string engine, ContainerAction action, string container) =>
        $"{Engine(engine)} {action.ToString().ToLowerInvariant()} {Quote(container)}";

    /// <summary>Typed into a terminal: a shell inside the container, bash when it has one.</summary>
    public static string Shell(string engine, string container) =>
        $"{Engine(engine)} exec -it {Quote(container)} sh -c 'command -v bash >/dev/null 2>&1 && exec bash || exec sh'";

    /// <summary>True when the error means the user may not talk to the docker daemon.</summary>
    public static bool IsPermissionProblem(string error) =>
        error.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
        && error.Contains(".sock", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses one JSON object per line, as printed by <c>--format '{{json .}}'</c>; docker and podman spell fields differently.</summary>
    public static IReadOnlyList<ContainerInfo> ParseList(string output)
    {
        var list = new List<ContainerInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{'))
                continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var id = Text(root, "ID") ?? Text(root, "Id") ?? string.Empty;
                var name = Text(root, "Names") ?? string.Empty;
                list.Add(new ContainerInfo(
                    id,
                    name.Split(',')[0].TrimStart('/'),
                    Text(root, "Image") ?? string.Empty,
                    (Text(root, "State") ?? string.Empty).ToLowerInvariant(),
                    Text(root, "Status") ?? string.Empty,
                    Text(root, "Ports") ?? string.Empty));
            }
            catch (JsonException)
            {
            }
        }
        return list.OrderByDescending(c => c.IsRunning).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A field as text; arrays (podman's Names) are joined with commas, objects (podman's Ports) summarised.</summary>
    private static string? Text(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Array => string.Join(",", value.EnumerateArray().Select(PortOrText).Where(s => s.Length > 0)),
            JsonValueKind.Null => null,
            _ => value.ToString(),
        };
    }

    private static string PortOrText(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
            return item.GetString() ?? string.Empty;
        if (item.ValueKind == JsonValueKind.Object
            && item.TryGetProperty("host_port", out var host) && item.TryGetProperty("container_port", out var container))
            return $"{host}->{container}";
        return string.Empty;
    }

    private static string Engine(string engine) => engine == "podman" ? "podman" : "docker";

    /// <summary>Single-quotes a value for a POSIX shell.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
