using Sshelfy.App.Localization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.Views;
using Sshelfy.Core.History;
using Sshelfy.Core.Services;

namespace Sshelfy.App;

public partial class App : Application
{
    private readonly IServiceProvider _services;
    private readonly string[] _args;
    private readonly SingleInstance? _instance;

    /// <param name="args">Command line: a host to connect to (see <see cref="Sshelfy.Core.Hosts.LaunchArguments"/>).</param>
    /// <param name="instance">Receives the arguments of later launches.</param>
    internal App(IServiceProvider services, string[]? args = null, SingleInstance? instance = null)
    {
        _services = services;
        _args = args ?? [];
        _instance = instance;
    }

    // Required by the XAML previewer.
    public App() : this(Bootstrapper.BuildServices())
    {
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var logger = _services.GetRequiredService<ILoggerFactory>().CreateLogger("sshelfy");
        logger.LogInformation("sshelfy {Version} starting on {OS} (.NET {Runtime})",
            typeof(App).Assembly.GetName().Version, Environment.OSVersion, Environment.Version);
        HookUnhandledExceptions(logger);

        var settings = _services.GetRequiredService<ISettingsService>();
        // SSHELFY_LANGUAGE=en|pl overrides the setting (screenshots, tests on a Polish system).
        Localization.Loc.Use(Environment.GetEnvironmentVariable("SSHELFY_LANGUAGE") is { Length: > 0 } forced ? forced : settings.Current.Language);
        var removed = _services.GetRequiredService<Sshelfy.Core.Terminal.ISessionLogStore>().DeleteOlderThan(settings.Current.SessionLogRetentionDays);
        if (removed > 0)
            logger.LogInformation("Deleted {Count} session recording(s) past the retention period", removed);
        _services.GetRequiredService<IThemeService>().Apply(settings.Current.Theme);
        _services.GetRequiredService<TerminalThemeService>().Start();
        SessionLauncher.DeleteSecurityKeyFiles();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var shell = _services.GetRequiredService<ShellViewModel>();
            var window = new ShellWindow { DataContext = shell };
            desktop.MainWindow = window;

            // Listening starts at once: restoring tabs can wait for dialogs (unlock, password, host key), and a launch in
            // the meantime must not start a second sshelfy on the same data. What it asked for opens after the restore.
            var restored = new TaskCompletionSource();
            _instance?.Listen(args => Dispatcher.UIThread.Post(async () =>
            {
                // A later launch: bring this window forward and open what it asked for.
                if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
                    window.WindowState = Avalonia.Controls.WindowState.Normal;
                window.Activate();
                await restored.Task;
                await shell.OpenLaunchTargetAsync(args);
            }));
            window.Opened += async (_, _) =>
            {
                try
                {
                    await shell.RestoreTabsAsync();
                    await shell.OpenLaunchTargetAsync(_args);
                }
                finally
                {
                    restored.TrySetResult();
                }
                await shell.Updates.CheckInBackgroundAsync();
            };
            _services.GetRequiredService<VaultAutoLocker>().Attach(desktop.MainWindow);
            _services.GetRequiredService<SyncCoordinator>().Start();
            var history = _services.GetRequiredService<ICommandHistory>();
            desktop.Exit += (_, _) =>
            {
                settings.FlushAsync().GetAwaiter().GetResult();
                history.FlushAsync().GetAwaiter().GetResult();
                _services.GetRequiredService<Sshelfy.Core.Activity.IActivityLog>().FlushAsync().GetAwaiter().GetResult();
                SessionLauncher.DeleteSecurityKeyFiles();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Unexpected errors go to the diagnostic log; UI-thread ones do not close the app.</summary>
    private void HookUnhandledExceptions(ILogger logger)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            logger.LogError(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            logger.LogError(e.Exception, "Unhandled UI exception");
            e.Handled = true;
            _services.GetRequiredService<StatusBarViewModel>().Set(Loc.T("Something went wrong. Details are in the diagnostic log."), StatusLevel.Error);
        };
    }
}
