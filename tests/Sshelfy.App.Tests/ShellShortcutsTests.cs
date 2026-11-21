using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Controls;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views;
using Sshelfy.Core.Hosts;

namespace Sshelfy.App.Tests;

public sealed class ShellShortcutsTests
{
    [AvaloniaFact]
    public async Task Window_shortcuts_open_sftp_next_to_a_terminal_and_close_the_focused_pane()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        var host = new HostProfile { Name = "local", Address = "127.0.0.1", Port = 1, Username = "me" };
        var terminal = services.GetRequiredService<ISessionLauncher>().CreateTerminalTab(host);
        shell.Workspace.Open(terminal);
        await UiHelpers.SettleAsync();

        Press(window, "SplitSftpRight");
        await UiHelpers.SettleAsync();

        var split = Assert.IsType<SplitTabViewModel>(shell.Workspace.ActiveTab);
        Assert.IsType<SftpTabViewModel>(split.ActivePane);

        Press(window, "CloseTab");
        await UiHelpers.SettleAsync();

        Assert.Same(terminal, Assert.Single(shell.Workspace.Tabs, t => t is not WelcomeTabViewModel));
        await shell.Workspace.CloseAllAsync();
    }

    [AvaloniaFact]
    public async Task Quick_delete_on_a_host_then_enter_in_the_confirmation_deletes_it()
    {
        var services = Bootstrapper.BuildServices();
        var catalog = services.GetRequiredService<IHostCatalog>();
        await catalog.InitializeAsync();
        var host = new HostProfile { Name = "doomed", Address = "doomed.example", Username = "me" };
        await catalog.SaveHostAsync(host, null);
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        await UiHelpers.SettleAsync();

        window.Click(window.Find<Avalonia.Controls.TextBlock>(t => t.Text == "doomed"));
        Press(window, "DeleteQuick");
        await UiHelpers.SettleAsync();

        Assert.IsType<ConfirmDialogViewModel>(shell.Dialogs.Current);
        window.Press(Key.Enter, physical: PhysicalKey.Enter);
        await UiHelpers.SettleAsync();

        Assert.Null(shell.Dialogs.Current);
        Assert.Null(catalog.FindHost(host.Id));
    }

    [AvaloniaFact]
    public void Files_can_be_dropped_on_ssh_terminals_but_not_on_local_shells()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var launcher = services.GetRequiredService<ISessionLauncher>();
        var ssh = launcher.CreateTerminalTab(new HostProfile { Name = "web", Address = "web.example", Username = "me" });
        var local = launcher.CreateLocalTab(new Sshelfy.Core.Terminal.LocalShellProfile("cmd", "Command Prompt", "cmd.exe"));

        Assert.True(shell.DropOnTerminalCommand.CanExecute(new FileDropRequest([@"C:\x.txt"], ssh)));
        Assert.False(shell.DropOnTerminalCommand.CanExecute(new FileDropRequest([@"C:\x.txt"], local)));
        Assert.False(shell.DropOnTerminalCommand.CanExecute(new FileDropRequest([], ssh)));
    }

    [AvaloniaFact]
    public async Task Connect_with_files_opens_no_sftp_pane_when_the_terminal_cannot_connect()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var host = new HostProfile { Name = "down", Address = "127.0.0.1", Port = 1, Username = "me" };

        var connecting = services.GetRequiredService<ISessionLauncher>().ConnectWithFilesAsync(host);
        await UiHelpers.SettleAsync();
        // No saved password: the terminal asks for one; cancelling stops the connection.
        Assert.NotNull(shell.Dialogs.Current);
        shell.Dialogs.Current!.Cancel();
        await connecting.WaitAsync(TimeSpan.FromSeconds(10));

        var terminal = Assert.IsType<TerminalTabViewModel>(shell.Workspace.ActiveTab);
        Assert.False(terminal.IsConnected);
        Assert.Empty(shell.Workspace.Tabs.OfType<SplitTabViewModel>());
        await shell.Workspace.CloseAllAsync();
    }

    [AvaloniaFact]
    public async Task The_settings_shortcut_opens_one_settings_tab_and_returns_to_it()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        await UiHelpers.SettleAsync();

        Press(window, "Settings");
        await UiHelpers.SettleAsync();
        var settings = Assert.IsType<SettingsTabViewModel>(shell.Workspace.ActiveTab);
        Assert.Null(shell.Dialogs.Current);

        shell.Workspace.Activate(shell.Workspace.Tabs.OfType<WelcomeTabViewModel>().First());
        Press(window, "Settings");
        await UiHelpers.SettleAsync();

        Assert.Same(settings, shell.Workspace.ActiveTab);
        Assert.Single(shell.Workspace.Tabs.OfType<SettingsTabViewModel>());
        await shell.Workspace.CloseAllAsync();
    }

    private static void Press(Avalonia.Controls.Window window, string shortcut)
    {
        var gesture = Shortcuts.Get(shortcut);
        window.Press(gesture.Key, (RawInputModifiers)gesture.KeyModifiers);
    }
}
