using System.Net;
using System.Net.Sockets;
using System.Text;
using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Ssh;

namespace Sshelfy.Core.Tests;

/// <summary>Connects to the test server through small in-process SOCKS5 and HTTP CONNECT proxies.</summary>
[Collection(SshServerCollection.Name)]
public sealed class ProxyIntegrationTests
{
    [SshFact]
    public Task Connects_through_a_socks5_proxy() => ConnectThroughAsync(ProxyKind.Socks5, null, null);

    [SshFact]
    public Task Connects_through_a_socks5_proxy_with_a_password() => ConnectThroughAsync(ProxyKind.Socks5, "proxyuser", "proxypass");

    [SshFact]
    public Task Connects_through_an_http_connect_proxy() => ConnectThroughAsync(ProxyKind.Http, null, null);

    private static async Task ConnectThroughAsync(ProxyKind kind, string? user, string? password)
    {
        await using var proxy = new TestProxy(kind, user, password);
        var target = Target() with
        {
            Proxy = kind,
            ProxyAddress = "127.0.0.1",
            ProxyPort = proxy.Port,
            ProxyUsername = user,
            ProxyPassword = password,
        };
        var factory = new SshNetConnectionFactory(new KnownHostsVerifier(new MemoryKnownHosts(), new TrustAll()));

        await using var connection = await factory.ConnectAsync(target);
        var result = await connection.RunCommandAsync("echo through-proxy");

        Assert.Contains("through-proxy", result.Output);
        Assert.Equal(1, proxy.Connections);
        Assert.Equal(target.Port, proxy.LastPort);
    }

    private static ConnectionTarget Target()
    {
        var spec = Environment.GetEnvironmentVariable("SSHELFY_TEST_SSH")!;
        var at = spec.LastIndexOf('@');
        var credentials = spec[..at].Split(':', 2);
        var endpoint = spec[(at + 1)..].Split(':');
        return new ConnectionTarget
        {
            Address = endpoint[0],
            Port = int.Parse(endpoint[1]),
            Username = credentials[0],
            Password = credentials[1],
        };
    }

    /// <summary>A one-purpose proxy: accepts SOCKS5 (optionally with a user and password) or HTTP CONNECT and relays the bytes.</summary>
    private sealed class TestProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ProxyKind _kind;
        private readonly string? _user;
        private readonly string? _password;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _connections;

        public TestProxy(ProxyKind kind, string? user, string? password)
        {
            _kind = kind;
            _user = user;
            _password = password;
            _listener.Start();
            _loop = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Connections => _connections;

        public int LastPort { get; private set; }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _connections);
                    _ = ServeAsync(client);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var (host, port) = _kind == ProxyKind.Http ? await HttpHandshakeAsync(stream) : await Socks5HandshakeAsync(stream);
                LastPort = port;
                using var upstream = new TcpClient();
                await upstream.ConnectAsync(host, port);
                await (_kind == ProxyKind.Http
                    ? stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray())
                    : stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }));
                var remote = upstream.GetStream();
                await Task.WhenAny(stream.CopyToAsync(remote), remote.CopyToAsync(stream));
            }
        }

        private async Task<(string Host, int Port)> Socks5HandshakeAsync(NetworkStream stream)
        {
            var greeting = await ReadAsync(stream, 2);
            var methods = await ReadAsync(stream, greeting[1]);
            if (_user is not null)
            {
                Assert.Contains((byte)2, methods);
                await stream.WriteAsync(new byte[] { 5, 2 });
                await ReadAsync(stream, 1);
                var user = Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1))[0]));
                var password = Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1))[0]));
                var ok = user == _user && password == _password;
                await stream.WriteAsync(new byte[] { 1, (byte)(ok ? 0 : 1) });
                Assert.True(ok, "proxy credentials");
            }
            else
            {
                await stream.WriteAsync(new byte[] { 5, 0 });
            }

            var request = await ReadAsync(stream, 4);
            var host = request[3] switch
            {
                1 => new IPAddress(await ReadAsync(stream, 4)).ToString(),
                4 => new IPAddress(await ReadAsync(stream, 16)).ToString(),
                _ => Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1))[0])),
            };
            var port = await ReadAsync(stream, 2);
            return (host, port[0] << 8 | port[1]);
        }

        private static async Task<(string Host, int Port)> HttpHandshakeAsync(NetworkStream stream)
        {
            var header = new StringBuilder();
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                header.Append((char)(await ReadAsync(stream, 1))[0]);
            var target = header.ToString().Split(' ')[1];
            var colon = target.LastIndexOf(':');
            return (target[..colon], int.Parse(target[(colon + 1)..]));
        }

        private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            await stream.ReadExactlyAsync(buffer);
            return buffer;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            await _loop;
        }
    }

    private sealed class TrustAll : IHostKeyPrompt
    {
        public Task<bool> ConfirmAsync(HostKeyChallenge challenge) => Task.FromResult(true);
    }

    private sealed class MemoryKnownHosts : IKnownHostsStore
    {
        public Task<IReadOnlyList<KnownHost>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<KnownHost>>([]);

        public Task RemoveAsync(KnownHost knownHost, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private readonly List<KnownHost> _hosts = [];

        public Task<IReadOnlyList<KnownHost>> FindAsync(string host, int port, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnownHost>>(_hosts.Where(h => h.Host == host && h.Port == port).ToList());

        public Task AddAsync(KnownHost knownHost, CancellationToken cancellationToken = default)
        {
            _hosts.Add(knownHost);
            return Task.CompletedTask;
        }

        public Task ReplaceAllAsync(KnownHost knownHost, CancellationToken cancellationToken = default)
        {
            _hosts.RemoveAll(h => h.Host == knownHost.Host && h.Port == knownHost.Port);
            _hosts.Add(knownHost);
            return Task.CompletedTask;
        }
    }
}
