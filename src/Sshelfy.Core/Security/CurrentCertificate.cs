using Sshelfy.Core.Hosts;

namespace Sshelfy.Core.Security;

/// <summary>The certificate a key logs in with right now.</summary>
/// <param name="Line">The "-cert.pub" line; null when there is none that can be used.</param>
/// <param name="Problem">What is wrong with it, as a sentence; the login may still work with the key alone.</param>
/// <param name="IsReadable">False when the file, or the copy without one, could not be used at all.</param>
public sealed record CurrentCertificate(string? Line, SshCertificate? Details, string? Problem, bool IsReadable)
{
    /// <summary>A certificate has a few hundred bytes, with an RSA key a few thousand.</summary>
    private const int LargestFile = 64 * 1024;

    /// <summary>For a file on a network drive that is not there; the login goes on without it.</summary>
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Short-lived certificates are renewed by another program, so the file is read again each time. The copy in the
    /// catalog is what is left when the file is gone, and what other devices get.
    /// </summary>
    public static async Task<CurrentCertificate> ReadAsync(SshKeyProfile key, DateTimeOffset now)
    {
        var line = key.Certificate;
        SshCertificate? details = null;
        string? problem = null;

        if (key.CertificatePath is { } path)
        {
            try
            {
                (line, details) = await ReadFileAsync(path, key.Fingerprint).ConfigureAwait(false);
            }
            catch (SshCertificateException ex)
            {
                problem = $"The certificate file {path} cannot be used: {ex.Message}";
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                problem = $"The certificate file {path} is missing.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or ArgumentException or NotSupportedException)
            {
                problem = $"The certificate file {path} could not be read: {ex.Message}";
            }
        }

        if (details is null && line is not null)
        {
            try
            {
                details = Check(line, key.Fingerprint);
            }
            catch (SshCertificateException ex)
            {
                line = null;
                problem ??= ex.Message;
            }
        }

        return new CurrentCertificate(line, details, problem ?? OutOfDate(details, now), IsReadable: problem is null);
    }

    /// <exception cref="SshCertificateException">Not a certificate this key can log in with.</exception>
    public static SshCertificate Check(string line, string keyFingerprint)
    {
        var certificate = SshCertificate.Parse(line);
        if (certificate.PublicKeyFingerprint != keyFingerprint)
            throw new SshCertificateException("This certificate was issued for a different key.");
        if (certificate.Kind != SshCertificateKind.User)
            throw new SshCertificateException("This is a host certificate; logging in needs a user certificate.");
        return certificate;
    }

    private static string? OutOfDate(SshCertificate? certificate, DateTimeOffset now) =>
        certificate is null ? null
        : certificate.IsExpired(now) ? $"The certificate expired on {certificate.ValidBefore!.Value.ToLocalTime():yyyy-MM-dd HH:mm}."
        : certificate.ValidAfter is { } after && now < after ? $"The certificate is not valid before {after.ToLocalTime():yyyy-MM-dd HH:mm}."
        : null;

    private static async Task<(string Line, SshCertificate Details)> ReadFileAsync(string path, string keyFingerprint)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // Opening a file on an unreachable drive blocks, hence the thread of its own.
                var line = await Task.Run(() => Read(path)).WaitAsync(ReadTimeout).ConfigureAwait(false);
                return (line, Check(line, keyFingerprint));
            }
            catch (Exception ex) when (attempt < 4 && ex is SshCertificateException or (IOException and not (FileNotFoundException or DirectoryNotFoundException)))
            {
                // Perhaps it is being replaced at this very moment.
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private static string Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > LargestFile)
            throw new SshCertificateException("This is not an OpenSSH certificate. Pick the \"-cert.pub\" file that ssh-keygen -s created.");
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().Trim();
    }
}
