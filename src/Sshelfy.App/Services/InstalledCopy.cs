using Microsoft.Win32;

namespace Sshelfy.App.Services;

/// <summary>
/// The Windows installer (packaging/windows/sshelfy.iss) lists sshelfy under Installed apps. An in-app update replaces
/// the exe without the installer, so at start-up the installed copy writes its own version into that entry; otherwise
/// Windows (and winget) would keep showing the version that was first installed.
/// </summary>
internal static class InstalledCopy
{
    /// <summary>The installer's AppId with Inno Setup's "_is1" suffix.</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{F02DA107-B724-4FC7-A399-FF2504476D4D}_is1";

    public static void UpdateVersion()
    {
        if (!OperatingSystem.IsWindows() || UpdateInstaller.CurrentExe is not { } exe)
            return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            if (key is null || !IsThisCopy(key.GetValue("InstallLocation") as string, exe))
                return;
            if (!string.Equals(key.GetValue("DisplayVersion") as string, AppInfo.Version, StringComparison.Ordinal))
                key.SetValue("DisplayVersion", AppInfo.Version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Not ours to change; the entry keeps the installed version.
        }
    }

    /// <summary>Whether <paramref name="exe"/> is the copy the installer put in <paramref name="installLocation"/>.</summary>
    public static bool IsThisCopy(string? installLocation, string exe)
    {
        if (string.IsNullOrWhiteSpace(installLocation) || Path.GetDirectoryName(exe) is not { } folder)
            return false;
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(installLocation)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
