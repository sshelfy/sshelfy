using System.ComponentModel;
using System.Diagnostics;
using Sshelfy.App.Localization;
using Microsoft.Win32;

namespace Sshelfy.App.Services;

/// <summary>Makes sshelfy the program that opens ssh:// links, for the current user only.</summary>
public interface ISshLinkHandler
{
    /// <summary>The platform lets sshelfy register itself (Windows; Linux uses the .desktop file instead).</summary>
    bool IsSupported { get; }

    bool IsRegistered { get; }

    void Register();

    /// <summary>Removes the registration, only when it points at this sshelfy.</summary>
    void Unregister();

    /// <summary>Windows already lists sshelfy for ssh:// links, and the user picks the app in Windows Settings.</summary>
    bool IsChosenInWindows => false;

    /// <summary>Opens the default apps page of Windows Settings.</summary>
    void OpenWindowsSettings()
    {
    }
}

/// <summary>
/// The Microsoft Store version: the package manifest declares ssh://. A registration of its own would point into the
/// package folder, whose name changes with every update.
/// </summary>
internal sealed class StoreSshLinkHandler : ISshLinkHandler
{
    public bool IsSupported => false;

    public bool IsRegistered => false;

    public bool IsChosenInWindows => true;

    public void Register()
    {
    }

    public void Unregister()
    {
    }

    public void OpenWindowsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            // Windows Settings is not available; nothing to do.
        }
    }
}

/// <summary>Windows: HKEY_CURRENT_USER\Software\Classes\ssh, which needs no administrator rights.</summary>
internal sealed class SshLinkHandler : ISshLinkHandler
{
    private const string Key = @"Software\Classes\ssh";

    private static string? Executable => Environment.ProcessPath;

    public bool IsSupported => OperatingSystem.IsWindows() && Executable is not null;

    public bool IsRegistered =>
        OperatingSystem.IsWindows()
        && Executable is { } exe
        && Registry.CurrentUser.OpenSubKey(Key + @"\shell\open\command")?.GetValue(null) is string command
        && command.Contains(exe, StringComparison.OrdinalIgnoreCase);

    public void Register()
    {
        if (!OperatingSystem.IsWindows() || Executable is not { } exe)
            return;
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        key.SetValue(null, "URL:SSH link");
        key.SetValue("URL Protocol", string.Empty);
        using (var icon = key.CreateSubKey("DefaultIcon"))
            icon.SetValue(null, $"\"{exe}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue(null, $"\"{exe}\" \"%1\"");
    }

    public void Unregister()
    {
        if (OperatingSystem.IsWindows() && IsRegistered)
            Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);
    }
}
