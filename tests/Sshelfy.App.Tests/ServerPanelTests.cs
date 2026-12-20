using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Controls;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed class ServerPanelTests
{
    private static ServerSnapshot Snapshot(long busy, long total, long received, double uptime) => new(
        new CpuTimes(busy, total),
        [new CpuTimes(busy / 2, total / 2), new CpuTimes(busy / 2, total / 2)],
        MemoryTotalKb: 16 * 1024 * 1024,
        MemoryAvailableKb: 12 * 1024 * 1024,
        SwapTotalKb: 0,
        SwapFreeKb: 0,
        Disks: [new DiskUsage("/", "/dev/vda1", "ext4", 80 * 1024 * 1024, 76 * 1024 * 1024)],
        Interfaces: [new NetworkCounters("eth0", received, 1_000)],
        DefaultInterface: "eth0",
        Processes: [new TopProcess(1234, "postgres", 3.5, 512 * 1024)],
        Uptime: TimeSpan.FromSeconds(uptime),
        Load1: 1.5,
        Load5: 1,
        Load15: 0.5,
        OperatingSystem: "Debian GNU/Linux 13 (trixie)",
        Kernel: "6.12.0",
        CpuModel: null);

    [AvaloniaFact]
    public void A_reading_fills_the_panel_and_history_keeps_the_last_two_minutes()
    {
        var panel = new ServerPanelViewModel();
        Assert.True(panel.IsWaiting);

        panel.Update(Snapshot(1_000, 10_000, 0, 100), null, cpuPercent: 12);

        Assert.True(panel.HasData);
        Assert.Equal("12%", panel.CpuText); // from the status bar reading until two details readings exist
        Assert.Equal("25%", panel.MemoryText);
        Assert.Equal("4.0/16.0 GB", panel.MemoryCaption);
        Assert.Equal("1.50", panel.LoadText);
        Assert.Equal("0.75 per core", panel.LoadCaption);
        Assert.Equal("None", panel.Swap);
        Assert.Equal("–", panel.CpuModel);
        var disk = Assert.Single(panel.Disks);
        Assert.True(disk.IsNearlyFull);
        Assert.Equal(("95%", "ext4 · /dev/vda1"), (disk.PercentText, disk.Detail));
        Assert.Equal(new ServerProcessRow("postgres", 1234, "3.5%", "512 MB"), Assert.Single(panel.Processes));

        for (var i = 1; i <= 70; i++)
            panel.Update(Snapshot(1_000 + 500 * i, 10_000 + 1_000 * i, 2_048 * i, 100 + 2 * i), Snapshot(1_000 + 500 * (i - 1), 10_000 + 1_000 * (i - 1), 2_048 * (i - 1), 100 + 2 * (i - 1)));

        Assert.Equal("50%", panel.CpuText);
        Assert.Equal([50.0, 50.0], panel.CorePercents);
        Assert.Equal(ServerPanelViewModel.HistoryLength, panel.CpuHistory.Count);
        Assert.Equal("1.0 KB/s", panel.ReceivedText);
        Assert.Equal("↓ 1.0 KB/s", Assert.Single(panel.Interfaces).Received);

        panel.MarkUnavailable();
        Assert.True(panel.IsUnavailable);
        Assert.False(panel.IsWaiting);
    }

    [AvaloniaFact]
    public void The_view_draws_the_reading()
    {
        var panel = new ServerPanelViewModel();
        panel.Update(Snapshot(1_000, 10_000, 0, 100), null, cpuPercent: 12);
        var window = UiHelpers.Show(new ServerPanelView { DataContext = panel }, width: 320, height: 900);

        Assert.True(window.Find<TextBlock>(t => t.Text == "postgres").IsEffectivelyVisible);
        Assert.True(window.Find<TextBlock>(t => t.Text == "Debian GNU/Linux 13 (trixie)").IsEffectivelyVisible);
        Assert.Equal(25, window.FindAll<RingGauge>().ElementAt(1).Value);
    }

    [AvaloniaFact]
    public async Task The_shortcut_opens_the_panel_for_the_active_session_and_only_it_reads_details()
    {
        var services = Bootstrapper.BuildServices();
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        var launcher = services.GetRequiredService<ISessionLauncher>();
        var first = launcher.CreateTerminalTab(new HostProfile { Name = "web", Address = "127.0.0.1", Port = 1, Username = "me" });
        var second = launcher.CreateTerminalTab(new HostProfile { Name = "db", Address = "127.0.0.1", Port = 1, Username = "me" });
        shell.Workspace.Open(first);
        await UiHelpers.SettleAsync();

        Press(window, "ToggleServerPanel");
        await UiHelpers.SettleAsync();

        Assert.True(shell.IsServerPanelOpen);
        Assert.Same(first.ServerPanel, shell.ActiveServerPanel);
        Assert.Equal("web", shell.ServerPanelTitle);
        Assert.True(first.WantsServerDetails);

        shell.Workspace.Open(second);
        await UiHelpers.SettleAsync();

        Assert.False(first.WantsServerDetails);
        Assert.True(second.WantsServerDetails);

        Press(window, "ToggleServerPanel");
        await UiHelpers.SettleAsync();

        Assert.False(shell.IsServerPanelOpen);
        Assert.False(second.WantsServerDetails);
        Assert.False(shell.ActiveServerPanelIsProduction);

        var production = launcher.CreateTerminalTab(new HostProfile { Name = "prod", Address = "127.0.0.1", Port = 1, Username = "me", IsProduction = true });
        shell.Workspace.Open(production);
        await UiHelpers.SettleAsync();

        Assert.False(shell.ActiveServerPanelIsProduction); // the panel is closed
        shell.IsServerPanelOpen = true;
        Assert.True(shell.ActiveServerPanelIsProduction); // the panel carries the terminal's red bar
        shell.IsServerPanelOpen = false;
        await shell.Workspace.CloseAllAsync();
    }

    [AvaloniaFact]
    public void Local_shells_have_no_server_panel()
    {
        var services = Bootstrapper.BuildServices();
        var local = services.GetRequiredService<ISessionLauncher>().CreateLocalTab(new Sshelfy.Core.Terminal.LocalShellProfile("cmd", "Command Prompt", "cmd.exe"));

        Assert.Null(local.ServerPanel);
    }

    private static void Press(Window window, string shortcut)
    {
        var gesture = Shortcuts.Get(shortcut);
        window.Press(gesture.Key, (RawInputModifiers)gesture.KeyModifiers);
    }
}
