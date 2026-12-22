using Sshelfy.App.Localization;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.Core.Terminal;
using Sshelfy.Infrastructure.Terminal;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <summary>A value shown with a friendlier label in a combo box.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A telnet or serial console connection, opened in a terminal tab without saving a host.</summary>
public sealed partial class OtherConnectionDialogViewModel : DialogViewModel<LocalShellProfile>
{
    private readonly Func<string[]> _ports;

    public OtherConnectionDialogViewModel(bool serial = false, Func<string[]>? ports = null)
    {
        _ports = ports ?? SerialChannel.PortNames;
        IsSerial = serial;
        RefreshPorts();
    }

    public override string Title => Loc.T("Telnet or serial console");

    public override double Width => 460;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTelnet))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial bool IsSerial { get; set; }

    public bool IsTelnet
    {
        get => !IsSerial;
        set => IsSerial = !value;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial string Host { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial decimal? TelnetPort { get; set; } = 23;

    public List<string> Ports { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoPorts))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial string? SerialPortName { get; set; }

    public bool HasNoPorts => Ports.Count == 0;

    public static IReadOnlyList<int> BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600];

    [ObservableProperty]
    public partial int BaudRate { get; set; } = 9600;

    public static IReadOnlyList<int> DataBitOptions { get; } = [8, 7];

    [ObservableProperty]
    public partial int DataBits { get; set; } = 8;

    public static IReadOnlyList<Choice<Parity>> Parities { get; } =
        [new(Parity.None, Loc.T("None")), new(Parity.Even, Loc.T("Even")), new(Parity.Odd, Loc.T("Odd")), new(Parity.Mark, "Mark"), new(Parity.Space, "Space")];

    [ObservableProperty]
    public partial Choice<Parity> ParityChoice { get; set; } = Parities[0];

    public static IReadOnlyList<Choice<StopBits>> StopBitOptions { get; } =
        [new(StopBits.One, "1"), new(StopBits.OnePointFive, "1.5"), new(StopBits.Two, "2")];

    [ObservableProperty]
    public partial Choice<StopBits> StopBitChoice { get; set; } = StopBitOptions[0];

    public static IReadOnlyList<Choice<SerialFlowControl>> FlowControls { get; } =
        [new(SerialFlowControl.None, Loc.T("None")), new(SerialFlowControl.RtsCts, Loc.T("Hardware (RTS/CTS)")), new(SerialFlowControl.XonXoff, Loc.T("Software (XON/XOFF)"))];

    [ObservableProperty]
    public partial Choice<SerialFlowControl> FlowControl { get; set; } = FlowControls[0];

    [RelayCommand]
    private void RefreshPorts()
    {
        var current = SerialPortName;
        Ports.Clear();
        Ports.AddRange(_ports());
        OnPropertyChanged(nameof(Ports));
        OnPropertyChanged(nameof(HasNoPorts));
        SerialPortName = current is not null && Ports.Contains(current) ? current : Ports.FirstOrDefault();
    }

    private bool CanOpen() => IsSerial
        ? !string.IsNullOrEmpty(SerialPortName)
        : Host.Trim().Length > 0 && !Host.Trim().Contains(' ') && TelnetPort is >= 1 and <= 65535;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (IsSerial)
        {
            var settings = new SerialSettings(SerialPortName!, BaudRate, DataBits, ParityChoice.Value, StopBitChoice.Value, FlowControl.Value);
            Close(new LocalShellProfile("serial:" + settings.Port, settings.Summary, settings.Port,
                Open: (_, _, _) => Task.FromResult(SerialChannel.Open(settings))));
        }
        else
        {
            var host = Host.Trim();
            var port = (int)TelnetPort!.Value;
            var name = port == 23 ? $"{host} (telnet)" : $"{host}:{port} (telnet)";
            Close(new LocalShellProfile($"telnet:{host}:{port}", name, "telnet",
                Open: (columns, rows, token) => TelnetChannel.ConnectAsync(host, port, columns, rows, token)));
        }
    }
}
