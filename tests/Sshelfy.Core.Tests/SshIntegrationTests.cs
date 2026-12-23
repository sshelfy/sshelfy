using System.Text;
using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Systemd;
using Sshelfy.Infrastructure.Ssh;

namespace Sshelfy.Core.Tests;

/// <summary>Runs only when SSHELFY_TEST_SSH is set, e.g. "tester:sshelfy-test@127.0.0.1:2222".</summary>
public sealed class SshFactAttribute : FactAttribute
{
    public SshFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSHELFY_TEST_SSH")))
            Skip = "Set SSHELFY_TEST_SSH=user:password@host:port to run SSH integration tests.";
    }
}

[Collection(SshServerCollection.Name)]
public sealed class SshIntegrationTests
{
    private static ConnectionTarget Target(bool useKey)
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
            Password = useKey ? null : credentials[1],
            PrivateKey = useKey ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "test_ed25519")) : null,
        };
    }

    private static SshNetConnectionFactory Factory(bool trust = true) =>
        new(new KnownHostsVerifier(new MemoryKnownHosts(), new FixedPrompt(trust)));

    [SshFact]
    public async Task A_command_can_read_standard_input()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: false));

        var result = await connection.RunCommandAsync("read -r secret; echo \"got $secret\"; cat; echo oops >&2; exit 3", "zażółć\n", onLine: null);

        Assert.Equal(new SshCommandResult(3, "got zażółć\n", "oops\n"), result);
    }

    [SshFact]
    public async Task A_unit_file_is_replaced_only_when_nobody_else_changed_it()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: false));
        var folder = "/tmp/sshelfy-unit-" + Guid.NewGuid().ToString("N");
        var path = folder + "/api.service.d/override.conf";
        async Task<UnitFileSaveResult> SaveAsync(string content, string? version, string before = "")
        {
            var command = UnitFileCommands.Write("api.service", path, Encoding.UTF8.GetByteCount(content), version, path, "marker-1");
            return UnitFileCommands.ParseWrite(await connection.RunCommandAsync(command, before + UnitFileCommands.WriteInput("marker-1", content), null), "api.service").Result;
        }

        async Task<string> ReadAsync() => (await connection.RunCommandAsync($"cat {path}; ls -A {folder}/api.service.d")).Output;

        try
        {
            // The password line that sudo left over does not get into the file.
            const string first = "[Service]\nEnvironment=A='zażółć' B=\"$HOME\" \\\n";
            Assert.Equal(UnitFileSaveResult.Saved, await SaveAsync(first, "none", before: "password\n"));
            Assert.Equal(first + "override.conf\n", await ReadAsync());

            Assert.Equal(UnitFileSaveResult.Changed, await SaveAsync("lost", "none"));
            Assert.Equal(UnitFileSaveResult.Changed, await SaveAsync("lost", UnitFileCommands.VersionOf("other"u8.ToArray())));
            Assert.Equal(first + "override.conf\n", await ReadAsync());

            await connection.RunCommandAsync($"chmod 600 {path}");
            Assert.Equal(UnitFileSaveResult.Saved, await SaveAsync("second\n", UnitFileCommands.VersionOf(Encoding.UTF8.GetBytes(first))));
            Assert.Equal(UnitFileSaveResult.Saved, await SaveAsync("third\n", version: null));
            Assert.Equal("third\noverride.conf\n", await ReadAsync());
            Assert.StartsWith("-rw-------", (await connection.RunCommandAsync($"ls -l {path}")).Output);

            // Cut off on the way: the old file stays.
            var tooShort = UnitFileCommands.Write("api.service", path, 100, null, path, "marker-1");
            Assert.Equal(UnitFileSaveResult.Failed, UnitFileCommands.ParseWrite(await connection.RunCommandAsync(tooShort, "marker-1\nhalf", null), "api.service").Result);
            Assert.Equal("third\noverride.conf\n", await ReadAsync());
        }
        finally
        {
            await connection.RunCommandAsync($"rm -r {folder}");
        }
    }

    [SshFact]
    public async Task Output_arrives_while_the_command_runs_and_stops_when_cancelled()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: false));
        using var stop = new CancellationTokenSource();
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var second = new TaskCompletionSource();

        var running = connection.RunCommandAsync("echo first; echo second; sleep 60; echo late", null, line =>
        {
            lines.Enqueue(line);
            if (line == "second")
                second.TrySetResult();
        }, stop.Token);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(running.IsCompleted);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(["first", "second"], lines);
        Assert.Equal("still here\n", (await connection.RunCommandAsync("echo still here")).Output);
    }

    [SshFact]
    public async Task A_streamed_command_ends_with_its_exit_code_after_the_last_line()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: false));
        var lines = new List<string>();

        var result = await connection.RunCommandAsync("seq 1 5000; exit 4", null, lines.Add);

        Assert.Equal(4, result.ExitCode);
        Assert.Equal(Enumerable.Range(1, 5000).Select(n => n.ToString()), lines);
    }

    [SshFact]
    public async Task Password_login_opens_shell_and_echoes_command()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: false));
        await using var shell = await connection.OpenShellAsync(80, 24);

        var output = new StringBuilder();
        var seen = new TaskCompletionSource();
        shell.DataReceived += data =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(data));
                if (output.ToString().Contains("sshelfy-ok-42"))
                    seen.TrySetResult();
            }
        };

        shell.Write(Encoding.UTF8.GetBytes("echo sshelfy-ok-$((40+2))\r"));
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [SshFact]
    public async Task Key_login_succeeds()
    {
        await using var connection = await Factory().ConnectAsync(Target(useKey: true));
        Assert.True(connection.IsConnected);
    }

    [SshFact]
    public async Task Wrong_password_is_reported_as_authentication_failure()
    {
        var target = Target(useKey: false) with { Password = "definitely-wrong" };
        await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => Factory().ConnectAsync(target));
    }

    [SshFact]
    public async Task Rejected_host_key_aborts_connection()
    {
        await Assert.ThrowsAsync<HostKeyRejectedException>(() => Factory(trust: false).ConnectAsync(Target(useKey: false)));
    }

    private sealed class FixedPrompt(bool answer) : IHostKeyPrompt
    {
        public Task<bool> ConfirmAsync(HostKeyChallenge challenge) => Task.FromResult(answer);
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
