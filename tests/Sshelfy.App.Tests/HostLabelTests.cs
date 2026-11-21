using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Sidebar;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.Tests;

public sealed class HostLabelTests
{
    [AvaloniaFact]
    public async Task The_host_editor_saves_the_color_tags_and_production_flag()
    {
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys());
        await catalog.InitializeAsync();
        var dialog = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), null, null, false);
        var window = UiHelpers.Show(new HostEditorDialogView { DataContext = dialog });

        window.Type(window.Find<TextBox>(b => b.PlaceholderText == "hostname or IP"), "db.example.com");
        window.Type(window.Find<TextBox>(b => b.PlaceholderText == "root"), "deploy");
        window.Type(window.Find<TextBox>(b => b.PlaceholderText == "e.g. web, eu-west"), "db, eu-west , DB");
        dialog.SelectedColor = dialog.ColorOptions.First(o => o.Color == LabelColor.Purple);
        dialog.IsProduction = true;
        window.Click(window.Find<Button>(b => b.Command == dialog.SaveCommand));
        await UiHelpers.SettleAsync();

        var host = Assert.Single(catalog.Hosts);
        Assert.Equal(LabelColor.Purple, host.Color);
        Assert.Equal(["db", "eu-west"], host.Tags);
        Assert.True(host.IsProduction);

        var reopened = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), host, null, false);
        Assert.Equal((LabelColor?)LabelColor.Purple, reopened.SelectedColor.Color);
        Assert.Equal("db, eu-west", reopened.TagsText);
        Assert.True(reopened.IsProduction);
    }

    [AvaloniaFact]
    public async Task The_host_editor_saves_a_proxy_with_its_password_in_the_vault_and_removes_it_again()
    {
        var vault = new FakeVault();
        var catalog = new HostCatalog(new MemoryHosts(), vault, new NoKeys());
        await catalog.InitializeAsync();
        var dialog = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), null, null, false)
        {
            Address = "web.example.com",
            Username = "deploy",
        };
        dialog.SelectedProxy = dialog.ProxyOptions.First(o => o.Kind == ProxyKind.Socks5);
        dialog.SaveCommand.Execute(null);
        await UiHelpers.SettleAsync();
        Assert.Equal("Enter the proxy's address, or choose No proxy.", dialog.Error);

        dialog.ProxyAddress = "proxy.corp";
        dialog.ProxyPort = 3128;
        dialog.ProxyUsername = "me";
        dialog.ProxyPassword = "s3cret";
        dialog.SaveCommand.Execute(null);
        await UiHelpers.SettleAsync();

        var host = Assert.Single(catalog.Hosts);
        Assert.Equal((ProxyKind.Socks5, "proxy.corp", 3128, "me"), (host.Proxy, host.ProxyAddress, host.ProxyPort, host.ProxyUsername));
        Assert.Equal("s3cret", await vault.GetAsync(Sshelfy.Core.Security.SecretKeys.HostProxyPassword(host.Id)));
        var target = await catalog.BuildTargetAsync(host);
        Assert.Equal(("proxy.corp", "s3cret"), (target.ProxyAddress, target.ProxyPassword));

        var edit = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), host, null, false);
        edit.SelectedProxy = edit.ProxyOptions[0];
        edit.SaveCommand.Execute(null);
        await UiHelpers.SettleAsync();

        Assert.Equal(ProxyKind.None, Assert.Single(catalog.Hosts).Proxy);
        Assert.Null(await vault.GetAsync(Sshelfy.Core.Security.SecretKeys.HostProxyPassword(host.Id)));
    }

    [AvaloniaFact]
    public async Task The_host_search_matches_tags()
    {
        var services = Bootstrapper.BuildServices();
        var catalog = services.GetRequiredService<IHostCatalog>();
        await catalog.InitializeAsync();
        await catalog.SaveHostAsync(new HostProfile { Name = "alpha", Address = "a.example", Username = "me", Tags = ["frankfurt"] }, null);
        await catalog.SaveHostAsync(new HostProfile { Name = "beta", Address = "b.example", Username = "me" }, null);
        var hosts = services.GetRequiredService<ShellViewModel>().Hosts;

        hosts.SearchText = "frank";

        var match = Assert.IsType<HostNodeViewModel>(Assert.Single(hosts.Nodes));
        Assert.Equal("alpha", match.Name);
        Assert.Contains("frankfurt", match.Caption);
    }

    [AvaloniaFact]
    public async Task Broadcast_over_a_production_terminal_asks_first()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var launcher = services.GetRequiredService<ISessionLauncher>();
        var prod = launcher.CreateTerminalTab(new HostProfile { Name = "db-prod", Address = "db.example", Username = "me", IsProduction = true });
        var dev = launcher.CreateTerminalTab(new HostProfile { Name = "db-dev", Address = "dev.example", Username = "me" });
        shell.Workspace.Open(dev);
        shell.Workspace.Split(dev, prod, sideBySide: true);
        var split = Assert.IsType<SplitTabViewModel>(shell.Workspace.ActiveTab);
        Assert.True(split.IsProduction);

        var cancelled = shell.ToggleBroadcastCommand.ExecuteAsync(null);
        await UiHelpers.SettleAsync();
        var confirm = Assert.IsType<ConfirmDialogViewModel>(shell.Dialogs.Current);
        Assert.Contains("db-prod", confirm.Message);
        confirm.Cancel();
        await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(split.IsBroadcast);

        var confirmed = shell.ToggleBroadcastCommand.ExecuteAsync(null);
        await UiHelpers.SettleAsync();
        Assert.IsType<ConfirmDialogViewModel>(shell.Dialogs.Current)!.ConfirmCommand.Execute(null);
        await confirmed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(split.IsBroadcast);

        await shell.ToggleBroadcastCommand.ExecuteAsync(null); // turning it off never asks
        Assert.False(split.IsBroadcast);
        await shell.Workspace.CloseAllAsync();
    }
}
