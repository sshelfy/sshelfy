using Sshelfy.Core.Security;

namespace Sshelfy.Core.Ssh;

/// <summary>A key held by an SSH agent (OpenSSH agent, Pageant…), or a certificate for one. Only public data.</summary>
/// <param name="Fingerprint">Of the key; for a certificate of the key it is for, which stays the same when it is renewed.</param>
public sealed record AgentKey(string Algorithm, string Fingerprint, string Comment, byte[] PublicKeyBlob)
{
    public bool IsCertificate => SshCertificate.IsCertificate(Algorithm);

    /// <summary>The type of the key without "-cert-v01@openssh.com".</summary>
    public string KeyType { get; init; } = Algorithm;

    /// <summary>Whether a host saved with this fingerprint means this key. Up to 1.4.0 a certificate had a fingerprint of its own.</summary>
    public bool Matches(string fingerprint) =>
        Fingerprint == fingerprint || (IsCertificate && OpenSshKeyFile.Fingerprint(PublicKeyBlob) == fingerprint);

    public static AgentKey Create(string algorithm, byte[] blob, string comment)
    {
        if (SshCertificate.IsCertificate(algorithm))
        {
            try
            {
                var certificate = SshCertificate.Read(blob);
                return new AgentKey(algorithm, certificate.PublicKeyFingerprint, comment, blob) { KeyType = certificate.KeyType };
            }
            catch (SshCertificateException)
            {
                // Listed all the same; the server decides what it is worth.
            }
        }

        return new AgentKey(algorithm, OpenSshKeyFile.Fingerprint(blob), comment, blob);
    }
}

/// <param name="Source">Human readable agent name, e.g. "Pageant" or "OpenSSH agent".</param>
public sealed record SshAgentStatus(bool IsAvailable, string? Source, IReadOnlyList<AgentKey> Keys, string? Error)
{
    public static SshAgentStatus Unavailable(string message) => new(false, null, [], message);
}

/// <summary>Talks to the user's SSH agent; private keys never leave it.</summary>
public interface ISshAgentClient
{
    Task<SshAgentStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}
