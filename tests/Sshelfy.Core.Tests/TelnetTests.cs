using System.Net;
using System.Net.Sockets;
using System.Text;
using Sshelfy.Infrastructure.Terminal;

namespace Sshelfy.Core.Tests;

public sealed class TelnetTests
{
    private const byte Iac = 255, Do = 253, Will = 251, Sb = 250, Se = 240, Dont = 254;

    [Fact]
    public void Parser_separates_text_from_commands_across_reads()
    {
        var commands = new List<(byte, byte)>();
        var subs = new List<(byte, byte[])>();
        var parser = new TelnetParser((c, o) => commands.Add((c, o)), (o, d) => subs.Add((o, d)));

        var first = parser.Feed([(byte)'a', Iac, Do]);
        var second = parser.Feed([31, (byte)'b', Iac, Iac, Iac, Sb, 24, 1, Iac]);
        var third = parser.Feed([Se, (byte)'c']);

        Assert.Equal("a", Encoding.ASCII.GetString(first));
        Assert.Equal([(byte)'b', 255], second);
        Assert.Equal("c", Encoding.ASCII.GetString(third));
        Assert.Equal([(Do, (byte)31)], commands);
        var sub = Assert.Single(subs);
        Assert.Equal((byte)24, sub.Item1);
        Assert.Equal([1], sub.Item2);
    }

    [Fact]
    public void Input_is_escaped_for_the_wire()
    {
        Assert.Equal([(byte)'l', (byte)'s', 13, 0], TelnetChannel.Escape("ls\r"u8));
        Assert.Equal([13, 10], TelnetChannel.Escape("\r\n"u8));
        Assert.Equal([255, 255], TelnetChannel.Escape([255]));
        Assert.Equal([Iac, Sb, 31, 0, 80, 0, 24, Iac, Se], TelnetChannel.WindowSize(80, 24));
        Assert.Equal([Iac, Sb, 31, 0, 255, 255, 0, 24, Iac, Se], TelnetChannel.WindowSize(255, 24));
    }

    [Fact]
    public async Task Negotiates_window_size_terminal_type_and_echo_with_a_server()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = listener.AcceptTcpClientAsync();

        var channel = await TelnetChannel.ConnectAsync("127.0.0.1", port, 100, 30);
        var text = new StringBuilder();
        var gotLogin = new TaskCompletionSource();
        channel.DataReceived += data =>
        {
            lock (text)
            {
                text.Append(Encoding.ASCII.GetString(data));
                if (text.ToString().Contains("login:"))
                    gotLogin.TrySetResult();
            }
        };
        var closed = new TaskCompletionSource();
        channel.Closed += (_, _) => closed.TrySetResult();

        using var server = await accept;
        var stream = server.GetStream();
        await stream.WriteAsync(new byte[] { Iac, Do, 31, Iac, Do, 24, Iac, Will, 1, Iac, Do, 39, Iac, Sb, 24, 1, Iac, Se });
        await stream.WriteAsync("login: "u8.ToArray());

        var expected = new List<byte>();
        expected.AddRange([Iac, Will, 31, Iac, Sb, 31, 0, 100, 0, 30, Iac, Se]); // NAWS
        expected.AddRange([Iac, Will, 24]); // TTYPE
        expected.AddRange([Iac, Do, 1]); // let the server echo
        expected.AddRange([Iac, 252, 39]); // WONT NEW-ENVIRON
        expected.AddRange([Iac, Sb, 24, 0, .. "XTERM-256COLOR"u8.ToArray(), Iac, Se]);
        var received = await ReadAsync(stream, expected.Count);
        Assert.Equal(expected, received);

        await gotLogin.Task.WaitAsync(TimeSpan.FromSeconds(10));
        channel.Resize(120, 40);
        channel.Write("root\r"u8.ToArray());
        Assert.Equal([Iac, Sb, 31, 0, 120, 0, 40, Iac, Se, (byte)'r', (byte)'o', (byte)'o', (byte)'t', 13, 0], await ReadAsync(stream, 15));

        server.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await channel.DisposeAsync();
    }

    /// <summary>The terminal tab subscribes after the connection is made; a fast server has already spoken (and hung up) by then.</summary>
    [Fact]
    public async Task Output_and_the_end_are_kept_until_someone_listens()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = listener.AcceptTcpClientAsync();
        await using var channel = await TelnetChannel.ConnectAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, 80, 24);
        using (var server = await accept)
            await server.GetStream().WriteAsync("Too many users, try later"u8.ToArray());
        await Task.Delay(300);

        var text = new StringBuilder();
        var closed = new TaskCompletionSource();
        channel.DataReceived += data => text.Append(Encoding.ASCII.GetString(data));
        channel.Closed += (_, _) => closed.TrySetResult();

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Too many users, try later", text.ToString());
    }

    [Fact]
    public async Task An_unreachable_server_is_reported()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var ex = await Assert.ThrowsAsync<Sshelfy.Core.Terminal.LocalShellException>(() => TelnetChannel.ConnectAsync("127.0.0.1", port, 80, 24));
        Assert.Contains("127.0.0.1:" + port, ex.Message);
    }

    [Fact]
    public void Serial_settings_read_like_the_usual_notation()
    {
        Assert.Equal("COM3 · 9600 8N1", new SerialSettings("COM3").Summary);
        Assert.Equal("/dev/ttyUSB0 · 115200 7E2", new SerialSettings("/dev/ttyUSB0", 115200, 7, System.IO.Ports.Parity.Even, System.IO.Ports.StopBits.Two).Summary);
    }

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (read < count)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), timeout.Token);
            if (n == 0)
                break;
            read += n;
        }
        return buffer[..read];
    }
}
