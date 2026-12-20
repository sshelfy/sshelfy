namespace Sshelfy.Core.Import;

/// <summary>Where hosts are imported from.</summary>
public enum ImportSource
{
    /// <summary>~/.ssh/config (and known_hosts).</summary>
    OpenSsh,

    /// <summary>PuTTY saved sessions (Windows registry).</summary>
    PuTTY,

    /// <summary>WinSCP sites (Windows registry or WinSCP.ini).</summary>
    WinScp,

    /// <summary>MobaXterm SSH bookmarks (MobaXterm.ini).</summary>
    MobaXterm,

    /// <summary>An Ansible inventory file (INI or YAML).</summary>
    Ansible,

    /// <summary>Servers of a Hetzner Cloud project, through its API.</summary>
    Hetzner,

    /// <summary>Droplets of a DigitalOcean account, through its API.</summary>
    DigitalOcean,

    /// <summary>Virtual machines and containers of a Proxmox VE node, read over SSH with pvesh.</summary>
    Proxmox,
}

/// <summary>A saved session of another client: its name and its settings as text.</summary>
public sealed record ForeignSession(string Name, IReadOnlyDictionary<string, string> Values);

/// <summary>Reads other clients' saved sessions from this computer.</summary>
public interface IForeignSessionStore
{
    /// <summary>The sources this platform can read (the registry ones are Windows only).</summary>
    IReadOnlyList<ImportSource> Available { get; }

    IReadOnlyList<ForeignSession> PuttySessions();

    /// <summary>WinSCP sites from the registry, or from WinSCP.ini when WinSCP keeps them there.</summary>
    IReadOnlyList<ForeignSession> WinScpSessions();

    /// <summary>MobaXterm.ini in its usual places, or null.</summary>
    string? FindMobaXtermIni();

    /// <summary>Reads a small text file; null if it is missing or too large.</summary>
    string? ReadText(string path);

    /// <summary>Where the source's sessions come from, for the dialog (a registry key or a file).</summary>
    string Describe(ImportSource source);
}

/// <summary>Turns other clients' saved sessions into hosts the SSH config import understands.</summary>
public static class ForeignSessions
{
    public static SshConfigParseResult FromPutty(IEnumerable<ForeignSession> sessions)
    {
        var hosts = new List<SshConfigHost>();
        var warnings = new List<string>();
        foreach (var session in sessions)
        {
            var name = Unescape(session.Name);
            if (name == "Default Settings")
                continue;
            var values = session.Values;
            if (Get(values, "Protocol") is { } protocol && !protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase))
                continue;
            if (Endpoint(Get(values, "HostName"), Get(values, "UserName")) is not var (address, user))
                continue;

            var key = Get(values, "PublicKeyFile");
            hosts.Add(new SshConfigHost(name, address, Port(Get(values, "PortNumber")), user, key is null ? [] : [key], null));
            if (Get(values, "ProxyMethod") is { } proxy && proxy != "0")
                warnings.Add($"{name}: its PuTTY proxy is not imported; set it on the host's Session page.");
        }

        return new SshConfigParseResult(hosts, warnings);
    }

    public static SshConfigParseResult FromWinScp(IEnumerable<ForeignSession> sessions)
    {
        var hosts = new List<SshConfigHost>();
        foreach (var session in sessions)
        {
            var name = Unescape(session.Name);
            if (name == "Default Settings")
                continue;
            var values = session.Values;
            // 0 SCP, 1 SFTP with SCP fallback, 2 SFTP; FTP, WebDAV and S3 are not SSH.
            if (Get(values, "FSProtocol") is { } protocol && protocol is not ("0" or "1" or "2"))
                continue;
            if (Endpoint(Get(values, "HostName"), Get(values, "UserName")) is not var (address, user))
                continue;

            var key = Get(values, "PublicKeyFile") is { } path ? Unescape(path) : null;
            hosts.Add(new SshConfigHost(name, address, Port(Get(values, "PortNumber")), user, key is null ? [] : [key], null));
        }

        return new SshConfigParseResult(hosts, []);
    }

    /// <summary>Sites from WinSCP.ini: sections named <c>[Sessions\name]</c>.</summary>
    public static IReadOnlyList<ForeignSession> ParseWinScpIni(string text)
    {
        var sessions = new List<ForeignSession>();
        foreach (var (section, values) in IniSections(text))
        {
            if (section.StartsWith(@"Sessions\", StringComparison.OrdinalIgnoreCase))
                sessions.Add(new ForeignSession(section[@"Sessions\".Length..], values));
        }

        return sessions;
    }

    /// <summary>
    /// SSH bookmarks from MobaXterm.ini. Bookmarks live in <c>[Bookmarks]</c>, <c>[Bookmarks_1]</c>… sections as
    /// <c>name=#109#0%host%port%user%…</c>, where 109 marks an SSH session.
    /// </summary>
    public static SshConfigParseResult FromMobaXterm(string ini)
    {
        var hosts = new List<SshConfigHost>();
        foreach (var (section, values) in IniSections(ini))
        {
            if (!section.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var (name, value) in values)
            {
                if (!value.StartsWith("#109#", StringComparison.Ordinal))
                    continue;
                var fields = value["#109#".Length..].Split('#')[0].Split('%');
                if (fields.Length < 4 || Endpoint(fields[1], fields[3]) is not var (address, user))
                    continue;
                hosts.Add(new SshConfigHost(name, address, Port(fields[2]), user, [], null));
            }
        }

        return new SshConfigParseResult(hosts, hosts.Count > 0 ? ["MobaXterm keys and passwords are not imported; add them in the host editor."] : []);
    }

    private static string? Get(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>The address and user; a "user@host" address carries its own user.</summary>
    private static (string Address, string? User)? Endpoint(string? hostName, string? user)
    {
        if (string.IsNullOrWhiteSpace(hostName))
            return null;
        hostName = hostName.Trim();
        var at = hostName.LastIndexOf('@');
        if (at > 0)
            return (hostName[(at + 1)..], hostName[..at]);
        return (hostName, string.IsNullOrWhiteSpace(user) ? null : user.Trim());
    }

    private static int Port(string? text) => int.TryParse(text, out var port) && port is > 0 and < 65536 ? port : 22;

    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    private static IEnumerable<(string Section, Dictionary<string, string> Values)> IniSections(string text)
    {
        string? section = null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (section is not null)
                    yield return (section, values);
                section = line[1..^1];
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            var equals = line.IndexOf('=');
            if (section is not null && equals > 0)
                values[line[..equals]] = line[(equals + 1)..];
        }

        if (section is not null)
            yield return (section, values);
    }
}
