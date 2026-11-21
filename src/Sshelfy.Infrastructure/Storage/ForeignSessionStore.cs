using Microsoft.Win32;
using Sshelfy.Core.Import;

namespace Sshelfy.Infrastructure.Storage;

/// <summary>
/// Reads PuTTY and WinSCP sessions from the current user's registry (or WinSCP.ini) and finds MobaXterm.ini.
/// Read only; on other systems only a MobaXterm.ini chosen by the user can be read.
/// </summary>
internal sealed class ForeignSessionStore : IForeignSessionStore
{
    private const string PuttyKey = @"Software\SimonTatham\PuTTY\Sessions";
    private const string WinScpKey = @"Software\Martin Prikryl\WinSCP 2\Sessions";
    private const long MaxFileSize = 4 * 1024 * 1024;

    public IReadOnlyList<ImportSource> Available =>
        OperatingSystem.IsWindows()
            ? [ImportSource.OpenSsh, ImportSource.PuTTY, ImportSource.WinScp, ImportSource.MobaXterm]
            : [ImportSource.OpenSsh, ImportSource.MobaXterm];

    public IReadOnlyList<ForeignSession> PuttySessions() => OperatingSystem.IsWindows() ? ReadRegistry(PuttyKey) : [];

    public IReadOnlyList<ForeignSession> WinScpSessions()
    {
        if (WinScpIni() is { } ini && ReadText(ini) is { } text)
            return ForeignSessions.ParseWinScpIni(text);
        return OperatingSystem.IsWindows() ? ReadRegistry(WinScpKey) : [];
    }

    public string? FindMobaXtermIni()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MobaXterm", "MobaXterm.ini"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MobaXterm", "MobaXterm.ini"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public string? ReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxFileSize ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public string Describe(ImportSource source) => source switch
    {
        ImportSource.PuTTY => @"HKEY_CURRENT_USER\" + PuttyKey,
        ImportSource.WinScp => WinScpIni() ?? @"HKEY_CURRENT_USER\" + WinScpKey,
        ImportSource.MobaXterm => FindMobaXtermIni() ?? "MobaXterm.ini",
        _ => string.Empty,
    };

    /// <summary>WinSCP keeps its configuration in WinSCP.ini instead of the registry when that file exists.</summary>
    private static string? WinScpIni()
    {
        var ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinSCP.ini");
        return File.Exists(ini) ? ini : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static List<ForeignSession> ReadRegistry(string path)
    {
        var sessions = new List<ForeignSession>();
        using var root = Registry.CurrentUser.OpenSubKey(path);
        if (root is null)
            return sessions;

        foreach (var name in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(name);
            if (key is null)
                continue;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var valueName in key.GetValueNames())
            {
                if (key.GetValue(valueName) is { } value and (string or int or long))
                    values[valueName] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;
            }

            sessions.Add(new ForeignSession(name, values));
        }

        return sessions;
    }
}
