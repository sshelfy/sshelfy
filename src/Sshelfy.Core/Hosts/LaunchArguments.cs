namespace Sshelfy.Core.Hosts;

/// <summary>
/// What to connect to when sshelfy is started with an argument: <c>sshelfy prod-db</c> (a saved host's name),
/// <c>sshelfy deploy@web.example.com:2222</c>, or an <c>ssh://</c> link handed over by the system.
/// </summary>
public static class LaunchArguments
{
    /// <summary>The connection target among the arguments ("user@host[:port]", a host or a name), or null.</summary>
    public static string? Target(IReadOnlyList<string> args)
    {
        var first = args.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith('-'))?.Trim();
        if (first is null)
            return null;
        return first.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ? FromUrl(first) : first;
    }

    /// <summary>The saved host the target means: by name first, then by address, port and (when given) user.</summary>
    public static HostProfile? FindHost(IEnumerable<HostProfile> hosts, string target)
    {
        var list = hosts as IReadOnlyCollection<HostProfile> ?? hosts.ToList();
        if (list.FirstOrDefault(h => string.Equals(h.Name, target, StringComparison.CurrentCultureIgnoreCase)) is { } named)
            return named;

        string? user = null;
        string address;
        int port;
        if (QuickConnectParser.TryParse(target, out var parsedUser, out var parsedAddress, out var parsedPort))
        {
            (user, address, port) = (parsedUser, parsedAddress, parsedPort);
        }
        else
        {
            var colon = target.LastIndexOf(':');
            var hasPort = colon > 0 && target.IndexOf(':') == colon && int.TryParse(target[(colon + 1)..], out _);
            address = hasPort ? target[..colon] : target;
            port = hasPort ? int.Parse(target[(colon + 1)..]) : 22;
        }

        return list.FirstOrDefault(h =>
            string.Equals(h.Address, address, StringComparison.OrdinalIgnoreCase)
            && h.Port == port
            && (user is null || h.Username == user));
    }

    /// <summary>ssh://user@host:port as "user@host:port"; a password in the link is ignored.</summary>
    private static string? FromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            return null;
        var user = Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host.Trim('[', ']')}]" : uri.Host;
        var port = uri.Port is > 0 and not 22 ? ":" + uri.Port : string.Empty;
        return user.Length > 0 ? $"{user}@{host}{port}" : host + port;
    }
}
