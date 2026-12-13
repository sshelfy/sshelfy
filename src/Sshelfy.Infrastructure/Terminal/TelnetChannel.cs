using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Terminal;

namespace Sshelfy.Infrastructure.Terminal;

/// <summary>
/// A plain telnet session (RFC 854) for switches, routers and old systems: negotiates suppress-go-ahead, server
/// echo, the terminal type and the window size (NAWS); everything else is refused. Nothing is encrypted.
/// </summary>
public sealed class TelnetChannel : IShellChannel
{
    internal const byte Iac = 255, Dont = 254, Do = 253, Wont = 252, Will = 251, Sb = 250, Se = 240;
    internal const byte OptEcho = 1, OptSuppressGoAhead = 3, OptTerminalType = 24, OptWindowSize = 31;
    private const string TerminalType = "XTERM-256COLOR";

    private readonly Stream _stream;
    private readonly IDisposable? _owner;
    private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly TelnetParser _parser;
    private bool _windowSizeAgreed;
    private int _columns;
    private int _rows;
    private readonly ChannelEvents _events;

    internal TelnetChannel(Stream stream, IDisposable? owner, int columns, int rows)
    {
        _stream = stream;
        _owner = owner;
        _columns = columns;
        _rows = rows;
        _parser = new TelnetParser(OnCommand, OnSubnegotiation);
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

    /// <exception cref="LocalShellException">The server could not be reached.</exception>
    public static async Task<IShellChannel> ConnectAsync(string host, int port, int columns, int rows, CancellationToken cancellationToken = default)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await client.ConnectAsync(host, port, timeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new LocalShellException(ex is OperationCanceledException ? $"{host}:{port} did not answer." : $"Could not connect to {host}:{port}: {ex.Message}");
        }
        catch
        {
            client.Dispose();
            throw;
        }

        var channel = new TelnetChannel(client.GetStream(), client, columns, rows);
        channel.Start();
        return channel;
    }

    internal void Start()
    {
        _ = Task.Run(ReadLoop);
        _ = Task.Run(WriteLoop);
    }

    public void Write(byte[] data) => Send(Escape(data));

    public void Resize(int columns, int rows)
    {
        _columns = columns;
        _rows = rows;
        if (_windowSizeAgreed)
            Send(WindowSize(columns, rows));
    }

    public async ValueTask DisposeAsync()
    {
        _output.Writer.TryComplete();
        await _stop.CancelAsync();
        try
        {
            _stream.Dispose();
        }
        catch (IOException)
        {
        }
        _owner?.Dispose();
    }

    /// <summary>IAC bytes doubled; a lone CR becomes CR NUL (an Enter key, as the protocol wants it).</summary>
    internal static byte[] Escape(ReadOnlySpan<byte> data)
    {
        var result = new List<byte>(data.Length + 4);
        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            result.Add(b);
            if (b == Iac)
                result.Add(Iac);
            else if (b == '\r' && (i + 1 >= data.Length || data[i + 1] != '\n'))
                result.Add(0);
        }
        return [.. result];
    }

    internal static byte[] WindowSize(int columns, int rows)
    {
        var w = (ushort)Math.Clamp(columns, 1, ushort.MaxValue);
        var h = (ushort)Math.Clamp(rows, 1, ushort.MaxValue);
        var body = new List<byte> { Iac, Sb, OptWindowSize };
        foreach (var b in new[] { (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h })
        {
            body.Add(b);
            if (b == Iac)
                body.Add(Iac);
        }
        body.AddRange([Iac, Se]);
        return [.. body];
    }

    private void OnCommand(byte command, byte option)
    {
        switch (command)
        {
            case Do when option == OptWindowSize:
                if (!_windowSizeAgreed)
                {
                    _windowSizeAgreed = true;
                    Send([Iac, Will, option]);
                }
                Send(WindowSize(_columns, _rows));
                break;
            case Do when option is OptTerminalType or OptSuppressGoAhead:
                Send([Iac, Will, option]);
                break;
            case Do:
                Send([Iac, Wont, option]);
                break;
            case Will when option is OptEcho or OptSuppressGoAhead:
                Send([Iac, Do, option]);
                break;
            case Will:
                Send([Iac, Dont, option]);
                break;
            case Dont when option == OptWindowSize:
                _windowSizeAgreed = false;
                break;
        }
    }

    private void OnSubnegotiation(byte option, byte[] data)
    {
        // TERMINAL-TYPE SEND → TERMINAL-TYPE IS "XTERM-256COLOR"
        if (option == OptTerminalType && data is [1, ..])
            Send([Iac, Sb, OptTerminalType, 0, .. Encoding.ASCII.GetBytes(TerminalType), Iac, Se]);
    }

    private void Send(byte[] data) => _output.Writer.TryWrite(data);

    private async Task ReadLoop()
    {
        var buffer = new byte[16384];
        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                    break;
                var text = _parser.Feed(buffer.AsSpan(0, read));
                if (text.Length > 0)
                    _events.RaiseData(text);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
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
                await _stream.WriteAsync(data, _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
        {
        }
    }

    private void Close()
    {
        _output.Writer.TryComplete();
        _events.RaiseClosed();
    }
}

/// <summary>Splits a telnet byte stream into terminal data and commands; keeps its state across reads.</summary>
internal sealed class TelnetParser(Action<byte, byte> command, Action<byte, byte[]> subnegotiation)
{
    private enum State { Data, Iac, Command, Sub, SubIac }

    private State _state;
    private byte _command;
    private readonly List<byte> _sub = [];

    public byte[] Feed(ReadOnlySpan<byte> input)
    {
        var data = new List<byte>(input.Length);
        foreach (var b in input)
        {
            switch (_state)
            {
                case State.Data:
                    if (b == TelnetChannel.Iac)
                        _state = State.Iac;
                    else
                        data.Add(b);
                    break;
                case State.Iac:
                    if (b == TelnetChannel.Iac)
                    {
                        data.Add(b);
                        _state = State.Data;
                    }
                    else if (b is TelnetChannel.Do or TelnetChannel.Dont or TelnetChannel.Will or TelnetChannel.Wont)
                    {
                        _command = b;
                        _state = State.Command;
                    }
                    else if (b == TelnetChannel.Sb)
                    {
                        _sub.Clear();
                        _state = State.Sub;
                    }
                    else
                    {
                        _state = State.Data; // NOP, GA, AYT… carry nothing for the terminal
                    }
                    break;
                case State.Command:
                    command(_command, b);
                    _state = State.Data;
                    break;
                case State.Sub:
                    if (b == TelnetChannel.Iac)
                        _state = State.SubIac;
                    else
                        _sub.Add(b);
                    break;
                case State.SubIac:
                    if (b == TelnetChannel.Se)
                    {
                        if (_sub.Count > 0)
                            subnegotiation(_sub[0], [.. _sub.Skip(1)]);
                        _state = State.Data;
                    }
                    else
                    {
                        _sub.Add(b); // IAC IAC inside a subnegotiation
                        _state = State.Sub;
                    }
                    break;
            }
        }
        return [.. data];
    }
}
