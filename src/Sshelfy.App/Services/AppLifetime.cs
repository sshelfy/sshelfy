using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace Sshelfy.App.Services;

/// <summary>Closes the app the way the user would (the main window's close guard still asks about open sessions).</summary>
public static class AppLifetime
{
    public static void RequestExit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
            window.Close();
    }
}
