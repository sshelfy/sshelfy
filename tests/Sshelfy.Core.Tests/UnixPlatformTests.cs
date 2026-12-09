using System.Security.Cryptography;
using System.Text;
using Sshelfy.Core.Terminal;
using Sshelfy.Infrastructure.Unix;

namespace Sshelfy.Core.Tests;

/// <summary>Runs only on Linux and macOS (the pseudo terminal needs a real kernel).</summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            Skip = "Needs Linux or macOS.";
    }
}

public sealed class UnixPtyTests
{
    private static async Task<string> RunAsync(string arguments, int columns = 80, int rows = 24, string? input = null, string? workingDirectory = null)
    {
        var launcher = new UnixPtyShellLauncher();
        var output = new StringBuilder();
        var closed = new TaskCompletionSource();
        var channel = await launcher.StartAsync(new LocalShellProfile("sh", "sh", "/bin/sh", arguments), columns, rows, workingDirectory);
        channel.DataReceived += data =>
        {
            lock (output)
                output.Append(Encoding.UTF8.GetString(data));
        };
        channel.Closed += (_, _) => closed.TrySetResult();
        if (input is not null)
            channel.Write(Encoding.UTF8.GetBytes(input));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await channel.DisposeAsync();
        lock (output)
            return output.ToString();
    }

    [UnixFact]
    public async Task The_shell_gets_a_terminal_of_the_requested_size()
    {
        var output = await RunAsync("-c 'test -t 0 && echo TTY; stty size; echo TERM=$TERM'", columns: 132, rows: 43);

        Assert.Contains("TTY", output);
        Assert.Contains("43 132", output);
        Assert.Contains("TERM=xterm-256color", output);
    }

    [UnixFact]
    public async Task Input_reaches_the_shell_and_the_channel_closes_when_it_exits()
    {
        var output = await RunAsync("", input: "echo hello-$((40+2))\nexit\n");

        Assert.Contains("hello-42", output);
    }

    [UnixFact]
    public async Task The_shell_has_its_own_session_and_starts_in_the_given_folder()
    {
        var folder = Directory.CreateTempSubdirectory("sshelfy-pty").FullName;
        try
        {
            var output = await RunAsync("-c 'pwd; echo PID=$$; echo SID=$(cut -d\" \" -f6 /proc/$$/stat 2>/dev/null)'", workingDirectory: folder);

            Assert.Contains(Path.GetFileName(folder), output);
            string Value(string name) => output.Split('\n').First(l => l.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..].Trim();
            if (OperatingSystem.IsLinux())
                Assert.Equal(Value("PID"), Value("SID")); // the shell leads its own session (setsid)
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [UnixFact]
    public async Task Programs_in_the_shell_see_the_default_sigpipe()
    {
        // With SIGPIPE ignored, `yes` would loop on EPIPE errors instead of being killed when head exits.
        var output = await RunAsync("-c 'yes | head -n 2; echo done'");

        Assert.Contains("done", output);
        Assert.DoesNotContain("Broken pipe", output);
    }

    [UnixFact]
    public async Task Finds_installed_shells()
    {
        var shells = await new UnixPtyShellLauncher().DetectAsync();

        Assert.Contains(shells, s => s.Executable is "/bin/sh" or "/bin/bash" or "/usr/bin/bash");
    }

    [Fact]
    public void Arguments_are_split_like_a_shell_does()
    {
        Assert.Equal(["-l", "-c", "echo hi there", "x"], UnixPtyShellLauncher.SplitArguments("-l  -c 'echo hi there' \"x\""));
        Assert.Empty(UnixPtyShellLauncher.SplitArguments(null));
    }
}

public sealed class SecretServiceKeyProtectorTests
{
    private sealed class FakeKeyring : ISecretTool
    {
        public Dictionary<string, string> Entries { get; } = [];

        public bool IsAvailable => true;

        public string? Lookup(string id) => Entries.GetValueOrDefault(id);

        public bool Store(string id, string secret)
        {
            Entries[id] = secret;
            return true;
        }
    }

    [Fact]
    public void Seals_the_vault_key_with_a_key_kept_in_the_keyring()
    {
        var keyring = new FakeKeyring();
        var protector = new SecretServiceKeyProtector(keyring);
        var vaultKey = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(16);

        var sealedKey = protector.Protect(vaultKey, salt);

        Assert.Single(keyring.Entries);
        Assert.DoesNotContain(Convert.ToBase64String(vaultKey), keyring.Entries.Values);
        Assert.Equal(vaultKey, protector.Unprotect(sealedKey, salt));
        Assert.Equal(vaultKey, new SecretServiceKeyProtector(keyring).Unprotect(protector.Protect(vaultKey, salt), salt));
        Assert.Single(keyring.Entries); // the same vault reuses its entry
    }

    [Fact]
    public void Fails_like_dpapi_when_the_keyring_lost_the_key_or_the_vault_changed()
    {
        var keyring = new FakeKeyring();
        var protector = new SecretServiceKeyProtector(keyring);
        var salt = RandomNumberGenerator.GetBytes(16);
        var sealedKey = protector.Protect(RandomNumberGenerator.GetBytes(32), salt);

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(sealedKey, RandomNumberGenerator.GetBytes(16)));
        keyring.Entries.Clear();
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(sealedKey, salt));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect([1, 2, 3], salt));
    }
}
