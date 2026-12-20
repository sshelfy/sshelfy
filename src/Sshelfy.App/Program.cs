using Avalonia;

namespace Sshelfy.App;

internal static class Program
{
    // Don't use Avalonia, third-party APIs or any SynchronizationContext-reliant code before
    // AppMain is called: things aren't initialized yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // After an in-app update: wait for the old process, then remove its exe.
        args = Services.UpdateInstaller.OnStartup(args);
        Services.InstalledCopy.UpdateVersion();

        // A running sshelfy on the same data takes over the arguments (and comes to the front) instead.
        var pipeName = Services.SingleInstance.PipeNameFor(Services.DataLocation.Directory);
        if (Services.SingleInstance.TryHandOff(pipeName, args))
            return;

        using var instance = new Services.SingleInstance(pipeName);
        var services = Bootstrapper.BuildServices();
        BuildAvaloniaApp(() => new App(services, args, instance)).StartWithClassicDesktopLifetime(args);
    }

    // Used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(() => new App());

    private static AppBuilder BuildAvaloniaApp(Func<App> factory)
        => AppBuilder.Configure(factory)
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .LogToTrace();
}
