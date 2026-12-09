using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Terminal;

namespace Sshelfy.App.Tests;

public sealed class OtherConnectionTests
{
    [AvaloniaFact]
    public async Task Telnet_needs_a_host_and_opens_a_named_terminal()
    {
        var dialog = new OtherConnectionDialogViewModel(ports: () => []);
        var result = dialog.Completion;
        Assert.False(dialog.OpenCommand.CanExecute(null));

        dialog.Host = " switch.example.com ";
        dialog.TelnetPort = 2323;
        dialog.OpenCommand.Execute(null);

        var profile = Assert.IsType<LocalShellProfile>(await result);
        Assert.Equal("switch.example.com:2323 (telnet)", profile.Name);
        Assert.NotNull(profile.Open);
    }

    [AvaloniaFact]
    public async Task Serial_picks_the_first_port_and_needs_one()
    {
        var empty = new OtherConnectionDialogViewModel(serial: true, ports: () => []);
        Assert.True(empty.HasNoPorts);
        Assert.False(empty.OpenCommand.CanExecute(null));

        var dialog = new OtherConnectionDialogViewModel(serial: true, ports: () => ["COM3", "COM7"]) { BaudRate = 115200 };
        var result = dialog.Completion;
        Assert.Equal("COM3", dialog.SerialPortName);
        dialog.OpenCommand.Execute(null);

        var profile = Assert.IsType<LocalShellProfile>(await result);
        Assert.Equal("COM3 · 115200 8N1", profile.Name);
    }
}
