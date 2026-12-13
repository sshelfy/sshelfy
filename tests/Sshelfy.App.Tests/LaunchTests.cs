using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Hosts;

namespace Sshelfy.App.Tests;

public sealed class LaunchTests
{
    [Fact]
    public async Task A_second_launch_hands_its_arguments_to_the_running_instance()
    {
        var pipe = SingleInstance.PipeNameFor(Path.Combine(Path.GetTempPath(), "sshelfy-launch-" + Guid.NewGuid().ToString("N")));
        Assert.False(SingleInstance.TryHandOff(pipe, ["nobody listens"]));

        using var instance = new SingleInstance(pipe);
        var received = new TaskCompletionSource<string[]>();
        instance.Listen(args => received.TrySetResult(args));

        var handedOff = false;
        for (var attempt = 0; attempt < 20 && !handedOff; attempt++)
        {
            handedOff = SingleInstance.TryHandOff(pipe, ["ssh://deploy@web.example.com"]);
            if (!handedOff)
                await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(handedOff);
        Assert.Equal(["ssh://deploy@web.example.com"], await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Pipe_names_differ_per_data_folder()
    {
        var root = Path.GetTempPath();
        var a = SingleInstance.PipeNameFor(Path.Combine(root, "a"));
        Assert.Equal(a, SingleInstance.PipeNameFor(Path.Combine(root, "a") + Path.DirectorySeparatorChar));
        Assert.NotEqual(a, SingleInstance.PipeNameFor(Path.Combine(root, "b")));
    }

    [AvaloniaFact]
    public async Task A_saved_host_connects_and_an_unknown_one_opens_quick_connect()
    {
        var services = Bootstrapper.BuildServices();
        var catalog = services.GetRequiredService<IHostCatalog>();
        await catalog.InitializeAsync();
        await catalog.SaveHostAsync(new HostProfile { Name = "launch-web", Address = "127.0.0.1", Port = 1, Username = "me" });
        var shell = services.GetRequiredService<ShellViewModel>();

        var connecting = shell.OpenLaunchTargetAsync(["launch-web"]);
        await UiHelpers.SettleAsync();
        var terminal = Assert.IsType<TerminalTabViewModel>(shell.Workspace.ActiveTab);
        Assert.Equal("launch-web", terminal.Host.Name);
        shell.Dialogs.Current?.Cancel();   // the password prompt of the saved host
        await connecting.WaitAsync(TimeSpan.FromSeconds(10));

        var quick = shell.OpenLaunchTargetAsync(["ssh://someone@unknown.example.com:2200"]);
        await UiHelpers.SettleAsync();
        var dialog = Assert.IsType<QuickConnectDialogViewModel>(shell.Dialogs.Current);
        Assert.Equal("someone@unknown.example.com:2200", dialog.Input);
        dialog.Cancel();
        await quick.WaitAsync(TimeSpan.FromSeconds(5));
        await shell.Workspace.CloseAllAsync();
    }
}
