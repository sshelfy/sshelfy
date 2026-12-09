using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sshelfy.Core.Import;

public enum CloudProvider
{
    Hetzner,
    DigitalOcean,
}

public sealed class CloudInventoryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Lists the servers of a cloud account with a read-only API token. The token is only used for the request;
/// sshelfy does not store it.
/// </summary>
public static class CloudInventory
{
    private const int MaxPages = 50;

    public static string TokenHelp(CloudProvider provider) => provider switch
    {
        CloudProvider.Hetzner => "Create a read-only token in the Hetzner Cloud Console: your project → Security → API tokens.",
        _ => "Create a token with read scope for droplets in the DigitalOcean control panel: API → Tokens.",
    };

    public static async Task<SshConfigParseResult> FetchAsync(CloudProvider provider, string token, HttpClient http, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new CloudInventoryException("Enter an API token.");

        var hosts = new List<SshConfigHost>();
        var warnings = new List<string>();
        string? url = provider == CloudProvider.Hetzner
            ? "https://api.hetzner.cloud/v1/servers?per_page=50&page=1"
            : "https://api.digitalocean.com/v2/droplets?per_page=200&page=1";

        for (var page = 0; url is not null && page < MaxPages; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new CloudInventoryException($"Could not reach the {Name(provider)} API: {ex.Message}", ex);
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new CloudInventoryException($"{Name(provider)} rejected the token.");
                if (!response.IsSuccessStatusCode)
                    throw new CloudInventoryException($"{Name(provider)} answered {(int)response.StatusCode} {response.ReasonPhrase}.");

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                url = provider == CloudProvider.Hetzner
                    ? ParseHetzner(json, hosts, warnings)
                    : ParseDigitalOcean(json, hosts, warnings);
            }
        }
        return new SshConfigParseResult(hosts, warnings);
    }

    public static string Name(CloudProvider provider) => provider == CloudProvider.Hetzner ? "Hetzner Cloud" : "DigitalOcean";

    /// <returns>The next page's URL, or null.</returns>
    internal static string? ParseHetzner(string json, List<SshConfigHost> hosts, List<string> warnings)
    {
        using var doc = Parse(json);
        foreach (var server in Array(doc.RootElement, "servers"))
        {
            var name = Str(server, "name") ?? "server";
            string? address = null;
            if (server.TryGetProperty("public_net", out var pub))
            {
                address = pub.TryGetProperty("ipv4", out var v4) && v4.ValueKind == JsonValueKind.Object ? Str(v4, "ip") : null;
                if (address is null && pub.TryGetProperty("ipv6", out var v6) && v6.ValueKind == JsonValueKind.Object && Str(v6, "ip") is { } net)
                    address = net.Split('/')[0] + "1"; // the /64 network; Hetzner gives the server ::1
            }
            address ??= Array(server, "private_net").Select(p => Str(p, "ip")).FirstOrDefault(ip => ip is not null);
            if (address is null)
            {
                warnings.Add($"{name}: has no IP address; skipped.");
                continue;
            }
            hosts.Add(new SshConfigHost(name, address, 22, "root", [], null));
        }

        if (doc.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("pagination", out var pagination)
            && pagination.TryGetProperty("next_page", out var next) && next.ValueKind == JsonValueKind.Number)
            return $"https://api.hetzner.cloud/v1/servers?per_page=50&page={next.GetInt32()}";
        return null;
    }

    internal static string? ParseDigitalOcean(string json, List<SshConfigHost> hosts, List<string> warnings)
    {
        using var doc = Parse(json);
        foreach (var droplet in Array(doc.RootElement, "droplets"))
        {
            var name = Str(droplet, "name") ?? "droplet";
            var v4 = droplet.TryGetProperty("networks", out var networks) ? Array(networks, "v4").ToList() : [];
            var address = v4.Where(n => Str(n, "type") == "public").Select(n => Str(n, "ip_address")).FirstOrDefault(ip => ip is not null)
                          ?? v4.Select(n => Str(n, "ip_address")).FirstOrDefault(ip => ip is not null);
            if (address is null)
            {
                warnings.Add($"{name}: has no IPv4 address; skipped.");
                continue;
            }
            hosts.Add(new SshConfigHost(name, address, 22, "root", [], null));
        }

        if (doc.RootElement.TryGetProperty("links", out var links) && links.TryGetProperty("pages", out var pages)
            && Str(pages, "next") is { } next && next.StartsWith("https://api.digitalocean.com/", StringComparison.Ordinal))
            return next;
        return null;
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new CloudInventoryException("The API answered with something that is not JSON.", ex);
        }
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static string? Str(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
