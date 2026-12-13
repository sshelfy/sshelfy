using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Hosts;

namespace Sshelfy.App.Tests;

public sealed class TerminalFolderTests
{
    /// <summary>Dropped files go to this folder on the tab's own server, so it must not come from another one.</summary>
    [AvaloniaFact]
    public async Task Folders_of_a_server_reached_from_this_one_are_ignored()
    {
        var host = new HostProfile { Name = "web", Address = "web.example", Username = "deploy" };
        var tab = new TerminalTabViewModel(host, null, null!, new DirectResolver(), new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys()), new MemorySettings(), new StatusBarViewModel(), null!, new ScriptedDialogs(), new OpenVaultGate(), new NoActivity());

        async Task ReportAsync(string uri)
        {
            tab.Terminal.Feed(System.Text.Encoding.UTF8.GetBytes($"\u001b]7;{uri}\u0007"));
            await UiHelpers.SettleAsync();
        }

        await ReportAsync("file://web-01/home/deploy");
        Assert.Equal("/home/deploy", tab.WorkingDirectory);

        await ReportAsync("file://db-01/var/lib/postgres"); // after "ssh db-01"
        Assert.Equal("/home/deploy", tab.WorkingDirectory);

        await ReportAsync("file://web-01/srv/www");
        Assert.Equal("/srv/www", tab.WorkingDirectory);
        await ReportAsync("file:///tmp"); // no computer name: taken as this one
        Assert.Equal("/tmp", tab.WorkingDirectory);
    }
}
