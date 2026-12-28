using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Ssh;
using Sshelfy.Infrastructure.Ssh.Agent;

namespace Sshelfy.Core.Tests;

/// <summary>
/// Agent authentication against an in-process agent served on a named pipe (SSH_AUTH_SOCK).
/// Runs in the shared server collection: sequential, which also protects the SSH_AUTH_SOCK change.
/// </summary>
[Collection(SshServerCollection.Name)]
public sealed class SshAgentIntegrationTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public async Task Status_lists_keys_from_the_agent()
    {
        using var agent = new FakeAgent(Fixture("test_ed25519"));
        using var _ = agent.Activate();

        var status = await new SshAgentClient().GetStatusAsync();

        Assert.True(status.IsAvailable, status.Error);
        var key = Assert.Single(status.Keys);
        Assert.Equal("ssh-ed25519", key.Algorithm);
        Assert.Equal("SHA256:cSUiYh3kThi6xbKeuWnRG4/P8W80a+pOH3J5jeKWa7A", key.Fingerprint);
        Assert.Equal("fake-agent-key", key.Comment);
    }

    [SshFact]
    public async Task Login_with_agent_key_succeeds()
    {
        using var agent = new FakeAgent(Fixture("test_ed25519"));
        using var _ = agent.Activate();

        await using var connection = await new SshNetConnectionFactory(new TrustAll()).ConnectAsync(Target());

        Assert.True(connection.IsConnected);
        Assert.True(agent.SignCount > 0);
    }

    [SshFact]
    public async Task Agent_without_an_authorized_key_fails_authentication()
    {
        using var agent = new FakeAgent(Fixture("test_rsa_pem"));
        using var _ = agent.Activate();

        await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => new SshNetConnectionFactory(new TrustAll()).ConnectAsync(Target()));
    }

    [Fact]
    public async Task A_certificate_is_known_by_its_key_and_stays_selected_when_renewed()
    {
        var key = new SshKeyGenerator().Generate(SshKeyType.Ed25519, "me");
        var fingerprint = new SshKeyInspector().Inspect(key.PrivateKey, null, out _)!.Fingerprint;

        foreach (var keyId in new[] { "monday", "tuesday" })
        {
            var certificate = TestCertificates.For(key.PublicKey, keyId);
            using var agent = new FakeAgent((key.PrivateKey, null), (key.PrivateKey, certificate));
            using var _ = agent.Activate();

            var entries = (await new SshAgentClient().GetStatusAsync()).Keys;
            Assert.Equal([fingerprint, fingerprint], entries.Select(k => k.Fingerprint));
            Assert.Equal([false, true], entries.Select(k => k.IsCertificate));
            Assert.All(entries, k => Assert.Equal("ssh-ed25519", k.KeyType));

            // Certificate first, then the key alone.
            var offered = SshAgentClient.CreateKeySources(fingerprint).SelectMany(s => s.HostKeyAlgorithms).Select(a => a.Name);
            Assert.Equal(["ssh-ed25519-cert-v01@openssh.com", "ssh-ed25519"], offered);

            // What versions up to 1.4.0 saved for a certificate: only this very certificate.
            var old = OpenSshKeyFile.Fingerprint(Convert.FromBase64String(certificate.Split(' ')[1]));
            Assert.Equal("ssh-ed25519-cert-v01@openssh.com", Assert.Single(Assert.Single(SshAgentClient.CreateKeySources(old)).HostKeyAlgorithms).Name);
        }
    }

    [Fact]
    public void Rsa_certificates_are_signed_with_sha2()
    {
        var key = new SshKeyGenerator().Generate(SshKeyType.Rsa4096, "me");
        using var agent = new FakeAgent((key.PrivateKey, TestCertificates.For(key.PublicKey, "ops")));
        using var _ = agent.Activate();

        var algorithms = Assert.Single(SshAgentClient.CreateKeySources(null)).HostKeyAlgorithms.ToList();

        Assert.Equal(["rsa-sha2-512-cert-v01@openssh.com", "rsa-sha2-256-cert-v01@openssh.com", "ssh-rsa-cert-v01@openssh.com"], algorithms.Select(a => a.Name));
        Assert.Equal(["rsa-sha2-512", "rsa-sha2-256", "ssh-rsa"], algorithms.Select(a => Encoding.ASCII.GetString(new WireReader(a.Sign([1, 2, 3])).ReadString())));
    }

    /// <summary>Needs SSHELFY_TEST_CA, see <see cref="SshCertificateTests"/>. Only the certificates are trusted, not the keys.</summary>
    [SshTheory]
    [InlineData(SshKeyType.Ed25519)]
    [InlineData(SshKeyType.Rsa4096)]
    public async Task Certificates_from_the_agent_log_in_also_after_a_renewal(SshKeyType type)
    {
        var caKey = Environment.GetEnvironmentVariable("SSHELFY_TEST_CA");
        if (string.IsNullOrEmpty(caKey) || !File.Exists(SshCertificateTests.SshKeygen))
            return;

        var key = new SshKeyGenerator().Generate(type, "agent-cert");
        var target = Target() with { AgentKeyFingerprint = new SshKeyInspector().Inspect(key.PrivateKey, null, out _)!.Fingerprint };
        var factory = new SshNetConnectionFactory(new TrustAll());

        using (var agent = new FakeAgent((key.PrivateKey, null)))
        using (agent.Activate())
            await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => factory.ConnectAsync(target));

        foreach (var keyId in new[] { "monday", "tuesday" })
        {
            var certificate = await SshCertificateTests.SignAsync(key.PublicKey, keyId, target.Username, caKey);
            using var agent = new FakeAgent((key.PrivateKey, null), (key.PrivateKey, certificate));
            using var _ = agent.Activate();
            await using var connection = await factory.ConnectAsync(target);
            Assert.True(connection.IsConnected);
        }
    }

    /// <summary>Real Pageant with tests/Fixtures/test_ed25519 loaded (as .ppk); opt-in via SSHELFY_TEST_PAGEANT=1.</summary>
    [SshFact]
    public async Task Pageant_lists_keys_and_signs_logins()
    {
        if (Environment.GetEnvironmentVariable("SSHELFY_TEST_PAGEANT") != "1")
            return;

        using var _ = new EnvironmentScope("SSH_AUTH_SOCK", null);

        var status = await new SshAgentClient().GetStatusAsync();
        Assert.True(status.IsAvailable, status.Error);
        Assert.Equal("Pageant", status.Source);
        Assert.Contains(status.Keys, k => k.Fingerprint == "SHA256:cSUiYh3kThi6xbKeuWnRG4/P8W80a+pOH3J5jeKWa7A");

        await using var connection = await new SshNetConnectionFactory(new TrustAll()).ConnectAsync(Target());
        Assert.True(connection.IsConnected);
    }

    [Fact]
    public async Task Missing_agent_is_reported()
    {
        using var _ = new EnvironmentScope("SSH_AUTH_SOCK", @"\\.\pipe\sshelfy-no-agent-" + Guid.NewGuid().ToString("N")[..8]);

        var status = await new SshAgentClient().GetStatusAsync();

        Assert.False(status.IsAvailable);
        Assert.NotNull(status.Error);
    }

    private static ConnectionTarget Target()
    {
        var spec = Environment.GetEnvironmentVariable("SSHELFY_TEST_SSH")!;
        var at = spec.LastIndexOf('@');
        var endpoint = spec[(at + 1)..].Split(':');
        return new ConnectionTarget
        {
            Address = endpoint[0],
            Port = int.Parse(endpoint[1]),
            Username = spec[..at].Split(':')[0],
            UseAgent = true,
        };
    }

    private sealed class TrustAll : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(string host, int port, string algorithm, string fingerprint) => Task.FromResult(true);
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public EnvironmentScope(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }

    /// <summary>Minimal SSH agent: answers identity and sign requests with its keys and certificates.</summary>
    private sealed class FakeAgent : IDisposable
    {
        private readonly string _pipeName = "sshelfy-agent-" + Guid.NewGuid().ToString("N")[..8]; // Unix domain socket paths are limited to 104 characters on macOS
        private readonly CancellationTokenSource _cts = new();
        private readonly List<(byte[] Blob, PrivateKeyFile KeyFile)> _identities;
        private readonly Task _loop;
        private int _signCount;

        public FakeAgent(string keyPath)
            : this((File.ReadAllText(keyPath), null))
        {
        }

        public FakeAgent(params (string PrivateKey, string? Certificate)[] identities)
        {
            _identities = identities.Select(i =>
            {
                var keyFile = new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(i.PrivateKey)));
                return (i.Certificate is { } line ? Convert.FromBase64String(line.Split(' ')[1]) : keyFile.HostKeyAlgorithms.First().Data, keyFile);
            }).ToList();
            _loop = Task.Run(ServeAsync);
        }

        public int SignCount => Volatile.Read(ref _signCount);

        public IDisposable Activate() => new EnvironmentScope("SSH_AUTH_SOCK", @"\\.\pipe\" + _pipeName);

        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _loop.Wait(2000);
            }
            catch (AggregateException)
            {
            }

            foreach (var (_, keyFile) in _identities)
                keyFile.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try
                {
                    await server.WaitForConnectionAsync(_cts.Token);
                    var header = new byte[4];
                    await server.ReadExactlyAsync(header, _cts.Token);
                    var request = new byte[BinaryPrimitives.ReadUInt32BigEndian(header)];
                    await server.ReadExactlyAsync(request, _cts.Token);
                    await server.WriteAsync(AgentProtocol.Frame(Handle(request)), _cts.Token);
                    await server.FlushAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException)
                {
                }
            }
        }

        private byte[] Handle(byte[] request)
        {
            var w = new WireWriter();
            if (request[0] == AgentProtocol.RequestIdentities)
            {
                w.WriteByte(AgentProtocol.IdentitiesAnswer);
                w.WriteUInt32((uint)_identities.Count);
                foreach (var (blob, _) in _identities)
                {
                    w.WriteString(blob);
                    w.WriteString(Encoding.UTF8.GetBytes("fake-agent-key"));
                }

                return w.ToArray();
            }

            if (request[0] == AgentProtocol.SignRequest)
            {
                var r = new WireReader(request.AsSpan(1));
                var blob = r.ReadString();
                var data = r.ReadString();
                var flags = r.ReadUInt32();
                var algorithms = _identities.First(i => i.Blob.AsSpan().SequenceEqual(blob)).KeyFile.HostKeyAlgorithms;
                var algorithm = algorithms.FirstOrDefault(a => a.Name == flags switch
                {
                    AgentProtocol.RsaSha2_512 => "rsa-sha2-512",
                    AgentProtocol.RsaSha2_256 => "rsa-sha2-256",
                    _ => "ssh-rsa",
                }) ?? algorithms.First();
                Interlocked.Increment(ref _signCount);
                w.WriteByte(AgentProtocol.SignResponse);
                w.WriteString(algorithm.Sign(data));
                return w.ToArray();
            }

            return [AgentProtocol.Failure];
        }
    }
}
