namespace Sshelfy.Core.Services;

/// <summary>A published release.</summary>
/// <param name="Version">"1.2.0" (without the "v" of the tag).</param>
/// <param name="Url">Release page with the downloads and notes.</param>
public sealed record ReleaseInfo(string Version, string Url, string? Notes)
{
    /// <summary>Files attached to the release.</summary>
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];
}

public sealed record ReleaseAsset(string Name, string Url, long Size);

/// <summary>Which release files replace this build, and how to check them.</summary>
public static class UpdatePackage
{
    public const string ChecksumsName = "SHA256SUMS.txt";

    /// <summary>The single-file Windows build of <paramref name="release"/>, e.g. "sshelfy-1.2.0-win-x64.exe".</summary>
    public static ReleaseAsset? WindowsExe(ReleaseInfo release, string runtime = "win-x64") =>
        release.Assets.FirstOrDefault(a => string.Equals(a.Name, $"sshelfy-{release.Version}-{runtime}.exe", StringComparison.OrdinalIgnoreCase));

    public static ReleaseAsset? Checksums(ReleaseInfo release) =>
        release.Assets.FirstOrDefault(a => string.Equals(a.Name, ChecksumsName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Parses "hash  name" lines (sha256sum output; a "*" before the name marks binary mode).</summary>
    public static IReadOnlyDictionary<string, string> ParseChecksums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var space = line.IndexOf(' ');
            if (space != 64)
                continue;
            var hash = line[..64];
            if (!hash.All(Uri.IsHexDigit))
                continue;
            map[line[space..].Trim().TrimStart('*')] = hash.ToLowerInvariant();
        }
        return map;
    }

    public static string Sha256(Stream stream) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
}

/// <summary>Asks where releases are published whether there is a newer one.</summary>
public interface IUpdateChecker
{
    /// <returns>The latest release, or null when it cannot be found (offline, no releases yet).</returns>
    Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken = default);
}

public static class ReleaseVersions
{
    /// <summary>"v1.2.0", "1.2", "1.2.0-beta.1" → comparable version; null for anything else.</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var core = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        if (!System.Version.TryParse(core, out var version))
            return null;
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    /// <summary>True when <paramref name="candidate"/> is a higher version than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? candidate, string? current) =>
        Parse(candidate) is { } c && Parse(current) is { } v && c > v;
}
