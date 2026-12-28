namespace Sshelfy.Core.Hosts;

public enum AuthMethod
{
    /// <summary>Password stored in the vault, or asked for on every connect.</summary>
    Password,

    /// <summary>Private key stored in the vault (see <see cref="SshKeyProfile"/>).</summary>
    PrivateKey,

    /// <summary>Keys held by the user's SSH agent (OpenSSH agent, Pageant).</summary>
    Agent,
}

/// <summary>A proxy the connection to a host goes through (the first hop only, when there are jump hosts).</summary>
public enum ProxyKind
{
    None,
    Socks5,
    Socks4,
    Http,
}

/// <summary>
/// A saved connection. Contains no secrets: passwords and keys live in the vault,
/// keyed by <see cref="Id"/> (see <see cref="Security.SecretKeys"/>).
/// </summary>
public sealed record HostProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public string Address { get; init; } = string.Empty;

    public int Port { get; init; } = 22;

    public string Username { get; init; } = string.Empty;

    public Guid? GroupId { get; init; }

    public AuthMethod AuthMethod { get; init; } = AuthMethod.Password;

    /// <summary>
    /// With <see cref="AuthMethod.Password"/>: ask for nothing before connecting, because the server asks for what it needs
    /// (a one-time code, signing in with the browser). Not a login method of its own: older versions could not read it.
    /// </summary>
    public bool ServerAsks { get; init; }

    /// <summary>Key used when <see cref="AuthMethod"/> is <see cref="AuthMethod.PrivateKey"/>.</summary>
    public Guid? KeyId { get; init; }

    public string? Notes { get; init; }

    /// <summary>Color mark shown in the host list and on the host's tabs; null for none.</summary>
    public Settings.LabelColor? Color { get; init; }

    /// <summary>Free-form labels (e.g. "web", "eu-west"); the host search matches them like the name.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>A production server: marked in red, and typing into several sessions at once asks first.</summary>
    public bool IsProduction { get; init; }

    /// <summary>With <see cref="AuthMethod.Agent"/>: fingerprint of the agent key to use, or null for any.</summary>
    public string? AgentKeyFingerprint { get; init; }

    /// <summary>Saved host to connect through (ProxyJump); null for a direct connection.</summary>
    public Guid? JumpHostId { get; init; }

    /// <summary>Record every terminal session to this host (see session logging settings).</summary>
    public bool AlwaysRecordSession { get; init; }

    /// <summary>Tunnels opened with this host's sessions.</summary>
    public IReadOnlyList<Ssh.PortForwardRule> PortForwards { get; init; } = [];

    /// <summary>Forward the local SSH agent. SSH.NET cannot do this, so the session runs in the system OpenSSH client (ssh.exe).</summary>
    public bool ForwardAgent { get; init; }

    /// <summary>Show remote X11 programs on a local X server (ssh -Y); also runs in the system OpenSSH client.</summary>
    public bool ForwardX11 { get; init; }

    /// <summary>Typed into the shell after login, e.g. "cd /var/www &amp;&amp; tmux attach".</summary>
    public string? StartupCommand { get; init; }

    /// <summary>Variables exported in terminal sessions before the startup command.</summary>
    public IReadOnlyList<EnvironmentVariable> Environment { get; init; } = [];

    /// <summary>Folder the file browser opens first; the home folder when empty.</summary>
    public string? SftpStartPath { get; init; }

    /// <summary>Local command run before connecting (e.g. bring up a VPN); a non-zero exit code stops the connection.</summary>
    public string? PreConnectCommand { get; init; }

    /// <summary>Ports to knock, in order, before connecting.</summary>
    public IReadOnlyList<PortKnock> KnockSequence { get; init; } = [];

    /// <summary>Pause between knocks and before connecting.</summary>
    public int KnockDelayMilliseconds { get; init; } = 200;

    /// <summary>Seconds between keepalive messages that keep idle connections open; 0 turns them off.</summary>
    public int KeepAliveSeconds { get; init; } = 30;

    /// <summary>How long to wait for the server when connecting.</summary>
    public int ConnectTimeoutSeconds { get; init; } = 15;

    /// <summary>Proxy for the TCP connection to this host (its password is in the vault).</summary>
    public ProxyKind Proxy { get; init; }

    public string? ProxyAddress { get; init; }

    public int ProxyPort { get; init; } = 1080;

    public string? ProxyUsername { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastConnectedAt { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Address : Name;

    /// <summary>The user gives a password before connecting, or has saved one.</summary>
    public bool UsesPassword => AuthMethod == AuthMethod.Password && !ServerAsks;

    public string Endpoint => Port == 22 ? $"{Username}@{Address}" : $"{Username}@{Address}:{Port}";
}

/// <summary>A folder in the host tree. Groups can nest via <see cref="ParentId"/>.</summary>
public sealed record HostGroup
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public Guid? ParentId { get; init; }

    public bool IsExpanded { get; init; } = true;
}

/// <summary>
/// Metadata of an imported private key. The key material itself is encrypted in the vault,
/// so one key can be shared by many hosts.
/// </summary>
public sealed record SshKeyProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    /// <summary>Key algorithm, e.g. "ssh-ed25519".</summary>
    public string Algorithm { get; init; } = string.Empty;

    /// <summary>OpenSSH style fingerprint, e.g. "SHA256:abc…".</summary>
    public string Fingerprint { get; init; } = string.Empty;

    public bool HasPassphrase { get; init; }

    /// <summary>An OpenSSH certificate for this key ("-cert.pub" line), presented when logging in.</summary>
    public string? Certificate { get; init; }

    /// <summary>
    /// The file <see cref="Certificate"/> came from; it is read again for every connection, so a renewed certificate is
    /// used at once. Belongs to this computer: neither backups nor sync carry it.
    /// </summary>
    public string? CertificatePath { get; init; }

    /// <summary>A FIDO2 key (ed25519-sk, ecdsa-sk): sessions run in the system OpenSSH client, which talks to the authenticator.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSecurityKey => Security.OpenSshKeyFile.IsSecurityKey(Algorithm);

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Everything the host repository persists, as one document.</summary>
public sealed record HostCatalogData
{
    public int Version { get; init; } = 1;

    public List<HostGroup> Groups { get; init; } = [];

    public List<HostProfile> Hosts { get; init; } = [];

    public List<SshKeyProfile> Keys { get; init; } = [];
}

/// <summary>
/// Fully resolved connection parameters, including secrets. Short-lived: build it right before
/// connecting and do not keep it around.
/// </summary>
public sealed record ConnectionTarget
{
    public required string Address { get; init; }

    public int Port { get; init; } = 22;

    public required string Username { get; init; }

    public string? Password { get; init; }

    public string? PrivateKey { get; init; }

    public string? Passphrase { get; init; }

    /// <summary>OpenSSH certificate for <see cref="PrivateKey"/>, if the key has one.</summary>
    public string? Certificate { get; init; }

    /// <summary>What is wrong with the certificate, to explain a rejected login; null when nothing is.</summary>
    public string? CertificateProblem { get; init; }

    /// <summary>Authenticate with keys from the SSH agent.</summary>
    public bool UseAgent { get; init; }

    /// <summary>Restricts agent authentication to one key (null tries every agent key).</summary>
    public string? AgentKeyFingerprint { get; init; }

    /// <summary>Host this target was built from, if any (quick connect has none).</summary>
    public Guid? HostId { get; init; }

    /// <summary>See <see cref="HostProfile.KeepAliveSeconds"/>; 0 turns keepalives off.</summary>
    public int KeepAliveSeconds { get; init; } = 30;

    public int ConnectTimeoutSeconds { get; init; } = 15;

    /// <summary>False when nobody is waiting for the connection: a login that needs an answer then fails instead of asking.</summary>
    public bool MayAskUser { get; init; } = true;

    /// <summary>For this host and the jump hosts in front of it.</summary>
    public ConnectionTarget WithoutQuestions() => this with { MayAskUser = false, Via = Via?.WithoutQuestions() };

    /// <summary>The keepalive interval for the SSH client (infinite when turned off).</summary>
    public TimeSpan KeepAliveInterval => KeepAliveSeconds > 0 ? TimeSpan.FromSeconds(KeepAliveSeconds) : Timeout.InfiniteTimeSpan;

    public TimeSpan ConnectTimeout => TimeSpan.FromSeconds(Math.Clamp(ConnectTimeoutSeconds, 1, 300));

    /// <summary>Proxy for the direct connection (not used for the forwarded connection behind a jump host).</summary>
    public ProxyKind Proxy { get; init; }

    public string? ProxyAddress { get; init; }

    public int ProxyPort { get; init; } = 1080;

    public string? ProxyUsername { get; init; }

    public string? ProxyPassword { get; init; }

    /// <summary>Jump host to tunnel through; itself may have a <see cref="Via"/>.</summary>
    public ConnectionTarget? Via { get; init; }

    /// <summary>"web via bastion", for progress messages.</summary>
    public string Route => Via is null ? DisplayName : $"{DisplayName} via {Via.Route}";

    public string DisplayName { get; init; } = string.Empty;

    public string Endpoint => Port == 22 ? $"{Username}@{Address}" : $"{Username}@{Address}:{Port}";
}
