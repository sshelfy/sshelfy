using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sshelfy.Core.Ssh;

namespace Sshelfy.Core.Import;

/// <summary>A virtual machine or container of a Proxmox VE cluster, as /cluster/resources lists it.</summary>
public sealed record ProxmoxGuest(int VmId, string Name, string Node, bool IsContainer, bool IsRunning);

/// <summary>
/// Lists the virtual machines and containers of a Proxmox VE node (and the rest of its cluster) over an SSH
/// connection to the node, with pvesh. Addresses come from the running guests (container interfaces, the QEMU
/// guest agent) and, failing that, from a static address in the guest's configuration.
/// </summary>
public static partial class ProxmoxInventory
{
    /// <summary>Exit code of <see cref="ListCommand"/> when the server has no pvesh.</summary>
    public const int NotProxmox = 127;

    /// <summary>Detail requests that run at the same time on the node (each pvesh call starts a Perl process).</summary>
    private const int Parallel = 8;

    private const string Prelude = "if [ \"$(id -u)\" = 0 ]; then P=pvesh; else P='sudo -n pvesh'; fi; ";

    public const string ListCommand = Prelude
        + "command -v pvesh >/dev/null 2>&1 || exit 127; $P get /cluster/resources --type vm --output-format json";

    /// <param name="run">Runs a command on the node and returns its result.</param>
    /// <param name="cancellationToken">Stops waiting for the node.</param>
    /// <exception cref="CloudInventoryException">The server is not a Proxmox node or pvesh failed.</exception>
    public static async Task<SshConfigParseResult> FetchAsync(
        Func<string, CancellationToken, Task<SshCommandResult>> run, CancellationToken cancellationToken = default)
    {
        var list = await run(ListCommand, cancellationToken).ConfigureAwait(false);
        if (list.ExitCode == NotProxmox)
            throw new CloudInventoryException("This server is not a Proxmox VE node (pvesh was not found).");
        if (list.ExitCode != 0)
            throw new CloudInventoryException(Failure(list));

        var warnings = new List<string>();
        var guests = ParseResources(list.Output, warnings);
        var requests = DetailRequests(guests);
        var details = new Dictionary<(int VmId, DetailKind Kind), string>();
        if (requests.Count > 0)
        {
            var result = await run(DetailsCommand(requests), cancellationToken).ConfigureAwait(false);
            details = ParseDetails(result.Output, requests);
        }

        return new SshConfigParseResult(BuildHosts(guests, details, warnings), warnings);
    }

    private static string Failure(SshCommandResult result)
    {
        var error = result.Error.Trim();
        if (error.Contains("sudo", StringComparison.Ordinal) && error.Contains("password", StringComparison.OrdinalIgnoreCase))
            return "pvesh needs root. Log in to the node as root, or allow this user to run pvesh with sudo without a password.";
        return error.Length > 0 ? $"pvesh failed: {FirstLine(error)}" : $"pvesh failed with exit code {result.ExitCode}.";
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    // Node names are host names; anything else does not go into a shell command.
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$")]
    private static partial Regex NodeName();

    internal static List<ProxmoxGuest> ParseResources(string json, List<string> warnings)
    {
        using var doc = Parse(json);
        var guests = new List<ProxmoxGuest>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return guests;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var type = Str(item, "type");
            if (type is not ("qemu" or "lxc") || Int(item, "vmid") is not { } vmid)
                continue;
            if (Int(item, "template") == 1)
                continue;

            var name = Str(item, "name") is { Length: > 0 } n ? n : (type == "lxc" ? "ct-" : "vm-") + vmid.ToString(CultureInfo.InvariantCulture);
            var node = Str(item, "node") ?? string.Empty;
            if (!NodeName().IsMatch(node))
            {
                warnings.Add($"{name} ({vmid}): unexpected node name; skipped.");
                continue;
            }
            guests.Add(new ProxmoxGuest(vmid, name, node, type == "lxc", Str(item, "status") == "running"));
        }
        return guests.OrderBy(g => g.VmId).ToList();
    }

    internal enum DetailKind
    {
        Config,
        Network,
    }

    internal sealed record DetailRequest(ProxmoxGuest Guest, DetailKind Kind)
    {
        public string Path => (Guest.IsContainer, Kind) switch
        {
            (true, DetailKind.Config) => $"/nodes/{Guest.Node}/lxc/{Guest.VmId}/config",
            (true, _) => $"/nodes/{Guest.Node}/lxc/{Guest.VmId}/interfaces",
            (false, DetailKind.Config) => $"/nodes/{Guest.Node}/qemu/{Guest.VmId}/config",
            _ => $"/nodes/{Guest.Node}/qemu/{Guest.VmId}/agent/network-get-interfaces",
        };
    }

    /// <summary>The configuration of every guest, and the live addresses of the running ones.</summary>
    internal static List<DetailRequest> DetailRequests(IEnumerable<ProxmoxGuest> guests) => guests
        .SelectMany(g => g.IsRunning
            ? new[] { new DetailRequest(g, DetailKind.Network), new DetailRequest(g, DetailKind.Config) }
            : [new DetailRequest(g, DetailKind.Config)])
        .ToList();

    /// <summary>
    /// One script for all requests: a few pvesh calls at a time, each into its own file, then every answer after
    /// a "@@ index" line, so a guest without an agent does not hold up or spoil the others.
    /// </summary>
    internal static string DetailsCommand(IReadOnlyList<DetailRequest> requests)
    {
        var script = new StringBuilder(Prelude);
        script.Append("d=$(mktemp -d) || exit 1; ");
        for (var i = 0; i < requests.Count; i++)
        {
            script.Append(CultureInfo.InvariantCulture, $"( $P get {requests[i].Path} --output-format json >\"$d/{i}\" 2>/dev/null ) & ");
            if ((i + 1) % Parallel == 0)
                script.Append("wait; ");
        }
        script.Append(CultureInfo.InvariantCulture, $"wait; i=0; while [ $i -lt {requests.Count} ]; do echo; echo \"@@ $i\"; cat \"$d/$i\" 2>/dev/null; i=$((i+1)); done; rm -rf \"$d\"");
        return script.ToString();
    }

    internal static Dictionary<(int VmId, DetailKind Kind), string> ParseDetails(string output, IReadOnlyList<DetailRequest> requests)
    {
        var details = new Dictionary<(int, DetailKind), string>();
        var index = -1;
        var body = new StringBuilder();

        void Flush()
        {
            if (index >= 0 && index < requests.Count && body.ToString().Trim() is { Length: > 0 } text)
                details[(requests[index].Guest.VmId, requests[index].Kind)] = text;
            body.Clear();
        }

        foreach (var line in output.Split('\n'))
        {
            if (line.StartsWith("@@ ", StringComparison.Ordinal) && int.TryParse(line.AsSpan(3).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var next))
            {
                Flush();
                index = next;
            }
            else
            {
                body.Append(line).Append('\n');
            }
        }
        Flush();
        return details;
    }

    internal static List<SshConfigHost> BuildHosts(
        IReadOnlyList<ProxmoxGuest> guests, IReadOnlyDictionary<(int VmId, DetailKind Kind), string> details, List<string> warnings)
    {
        var hosts = new List<SshConfigHost>();
        var duplicateNames = guests.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var guest in guests)
        {
            var config = details.GetValueOrDefault((guest.VmId, DetailKind.Config));
            var network = details.GetValueOrDefault((guest.VmId, DetailKind.Network));
            var address = (guest.IsContainer ? ContainerAddress(network) : AgentAddress(network)) ?? StaticAddress(config);
            var label = $"{guest.Name} ({guest.VmId})";
            if (address is null)
            {
                warnings.Add(guest.IsRunning
                    ? guest.IsContainer
                        ? $"{label}: no IP address was found; skipped."
                        : $"{label}: no IP address was found (install and enable the QEMU guest agent); skipped."
                    : $"{label}: stopped and has no static IP address; skipped.");
                continue;
            }

            var alias = duplicateNames.Contains(guest.Name) ? $"{guest.Name}-{guest.VmId}" : guest.Name;
            var user = guest.IsContainer ? "root" : CloudInitUser(config);
            hosts.Add(new SshConfigHost(alias, address, 22, user, [], null));
        }
        return hosts;
    }

    /// <summary>pvesh lxc/…/interfaces: [{ "name": "eth0", "inet": "10.0.0.5/24", "inet6": "…" }].</summary>
    internal static string? ContainerAddress(string? json)
    {
        if (TryParse(json) is not { } doc)
            return null;
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;
            var candidates = doc.RootElement.EnumerateArray()
                .Where(i => UsefulInterface(Str(i, "name")))
                .SelectMany(i => new[] { Str(i, "inet"), Str(i, "inet6") })
                .SelectMany(v => (v ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
                .Select(v => v.Split('/')[0]);
            return Best(candidates);
        }
    }

    /// <summary>pvesh qemu/…/agent/network-get-interfaces: { "result": [{ "name": "ens18", "ip-addresses": [{ "ip-address": "…" }] }] }.</summary>
    internal static string? AgentAddress(string? json)
    {
        if (TryParse(json) is not { } doc)
            return null;
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result))
                root = result;
            if (root.ValueKind != JsonValueKind.Array)
                return null;
            var candidates = root.EnumerateArray()
                .Where(i => UsefulInterface(Str(i, "name")))
                .SelectMany(i => i.TryGetProperty("ip-addresses", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [])
                .Select(a => Str(a, "ip-address"));
            return Best(candidates);
        }
    }

    /// <summary>A fixed address in the configuration: "ip=10.0.0.5/24" in a container's net0, or a cloud-init ipconfig0.</summary>
    internal static string? StaticAddress(string? json)
    {
        if (TryParse(json) is not { } doc)
            return null;
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var candidates = doc.RootElement.EnumerateObject()
                .Where(p => (p.Name.StartsWith("net", StringComparison.Ordinal) || p.Name.StartsWith("ipconfig", StringComparison.Ordinal))
                            && p.Value.ValueKind == JsonValueKind.String)
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .SelectMany(p => p.Value.GetString()!.Split(','))
                .Select(part => part.Split('=', 2))
                .Where(kv => kv.Length == 2 && kv[0].Trim() is "ip" or "ip6")
                .Select(kv => kv[1].Split('/')[0].Trim());
            return Best(candidates);
        }
    }

    /// <summary>The cloud-init user of a virtual machine, which is the account its image lets in.</summary>
    internal static string? CloudInitUser(string? json)
    {
        if (TryParse(json) is not { } doc)
            return null;
        using (doc)
            return Str(doc.RootElement, "ciuser") is { Length: > 0 } user ? user : null;
    }

    /// <summary>
    /// Whether the guests should connect through the node: some guest is outside the node's own network (another
    /// /24, or /64 for IPv6), or the node is only known by a loopback address (a forwarded port). Without any
    /// address of the node there is nothing to compare, so the node is used, which reaches the guests either way.
    /// </summary>
    public static bool GuestsNeedNode(IReadOnlyList<IPAddress> nodeAddresses, IEnumerable<string> guestAddresses)
    {
        if (nodeAddresses.Count == 0 || nodeAddresses.Any(IPAddress.IsLoopback))
            return true;
        return guestAddresses.Any(g => !IPAddress.TryParse(g, out var guest) || !nodeAddresses.Any(n => SameNetwork(n, guest)));
    }

    private static bool SameNetwork(IPAddress a, IPAddress b)
    {
        if (a.IsIPv4MappedToIPv6)
            a = a.MapToIPv4();
        if (b.IsIPv4MappedToIPv6)
            b = b.MapToIPv4();
        if (a.AddressFamily != b.AddressFamily)
            return false;
        var prefix = a.AddressFamily == AddressFamily.InterNetwork ? 3 : 8; // /24 or /64
        return a.GetAddressBytes().AsSpan(0, prefix).SequenceEqual(b.GetAddressBytes().AsSpan(0, prefix));
    }

    private static readonly string[] IgnoredInterfaces = ["lo", "docker", "br-", "veth", "virbr", "cni", "flannel", "cali", "kube"];

    private static bool UsefulInterface(string? name) =>
        name is not null && !IgnoredInterfaces.Any(p => name.Equals(p, StringComparison.Ordinal) || (p != "lo" && name.StartsWith(p, StringComparison.Ordinal)));

    /// <summary>The first usable IPv4 address, else the first global IPv6 one.</summary>
    private static string? Best(IEnumerable<string?> candidates)
    {
        var usable = candidates
            .Select(c => IPAddress.TryParse(c?.Trim(), out var ip) ? ip : null)
            .OfType<IPAddress>()
            .Where(ip => !IPAddress.IsLoopback(ip) && !ip.IsIPv6LinkLocal && !IsIpv4LinkLocal(ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any))
            .ToList();
        return (usable.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? usable.FirstOrDefault())?.ToString();
    }

    private static bool IsIpv4LinkLocal(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [169, 254, _, _];

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new CloudInventoryException("pvesh answered with something that is not JSON.", ex);
        }
    }

    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string property)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(property, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
            return n;
        return v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
    }
}
