using System.IO.Ports;
using System.Threading.Channels;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Terminal;

namespace Sshelfy.Infrastructure.Terminal;

public enum SerialFlowControl
{
    None,
    RtsCts,
    XonXoff,
}

/// <summary>How to open a serial console (the usual 9600 8N1 by default).</summary>
public sealed record SerialSettings(string Port, int BaudRate = 9600, int DataBits = 8, Parity Parity = Parity.None, StopBits StopBits = StopBits.One, SerialFlowControl FlowControl = SerialFlowControl.None)
{
    /// <summary>"COM3 · 9600 8N1".</summary>
    public string Summary => $"{Port} · {BaudRate} {DataBits}{Parity.ToString()[0]}{(StopBits switch { StopBits.Two => "2", StopBits.OnePointFive => "1.5", _ => "1" })}";
}

/// <summary>A serial console (routers, switches, embedded boards) as a terminal channel.</summary>
public sealed class SerialChannel : IShellChannel
{
    private readonly SerialPort _port;
    private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly ChannelEvents _events;

    private SerialChannel(SerialPort port)
    {
        _port = port;
        _events = new ChannelEvents(this);
    }

    public event Action<byte[]>? DataReceived
    {
        add => _events.AddData(value);
        remove => _events.RemoveData(value);
    }

    public event EventHandler? Closed
    {
        add => _events.AddClosed(value);
        remove => _events.RemoveClosed(value);
    }

    public static string[] PortNames()
    {
        try
        {
            return [.. SerialPort.GetPortNames().Distinct().Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <exception cref="LocalShellException">The port is missing, busy or not allowed.</exception>
    public static IShellChannel Open(SerialSettings settings)
    {
        var port = new SerialPort(settings.Port, settings.BaudRate, settings.Parity, settings.DataBits, settings.StopBits)
        {
            Handshake = settings.FlowControl switch
            {
                SerialFlowControl.RtsCts => Handshake.RequestToSend,
                SerialFlowControl.XonXoff => Handshake.XOnXOff,
                _ => Handshake.None,
            },
            DtrEnable = true,
            RtsEnable = settings.FlowControl != SerialFlowControl.RtsCts,
        };
        try
        {
            port.Open();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            port.Dispose();
            throw new LocalShellException(ex is UnauthorizedAccessException
                ? $"{settings.Port} is in use by another program, or you are not allowed to open it."
                : $"Could not open {settings.Port}: {ex.Message}");
        }

        var channel = new SerialChannel(port);
        _ = Task.Run(channel.ReadLoop);
        _ = Task.Run(channel.WriteLoop);
        return channel;
    }

    public void Write(byte[] data) => _output.Writer.TryWrite(data);

    /// <summary>A serial line has no window size.</summary>
    public void Resize(int columns, int rows)
    {
    }

    public async ValueTask DisposeAsync()
    {
        _output.Writer.TryComplete();
        await _stop.CancelAsync();
        try
        {
            _port.Close();
        }
        catch (IOException)
        {
        }
        _port.Dispose();
        Close();
    }

    private async Task ReadLoop()
    {
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var read = await _port.BaseStream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                    break;
                _events.RaiseData(buffer.AsSpan(0, read).ToArray());
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Unplugged adapter or closed tab.
        }
        finally
        {
            Close();
        }
    }

    private async Task WriteLoop()
    {
        try
        {
            await foreach (var data in _output.Reader.ReadAllAsync(_stop.Token))
                await _port.BaseStream.WriteAsync(data, _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or TimeoutException)
        {
        }
    }

    private void Close()
    {
        _output.Writer.TryComplete();
        _events.RaiseClosed();
    }
}
