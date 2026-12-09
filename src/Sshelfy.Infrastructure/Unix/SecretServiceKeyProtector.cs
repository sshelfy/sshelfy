using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Sshelfy.Infrastructure.Security;

namespace Sshelfy.Infrastructure.Unix;

/// <summary>
/// "Unlock automatically" on Linux: a random wrapping key lives in the desktop keyring (Secret Service: GNOME Keyring,
/// KWallet) through <c>secret-tool</c>, and the vault key is sealed with it (AES-GCM). Without a keyring or
/// <c>secret-tool</c> the option is not offered.
/// </summary>
internal sealed class SecretServiceKeyProtector : IDeviceKeyProtector
{
    private static readonly byte[] Magic = "SSK1"u8.ToArray();
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly ISecretTool _tool;
    private readonly Lazy<bool> _supported;

    public SecretServiceKeyProtector()
        : this(new SecretToolCli())
    {
    }

    internal SecretServiceKeyProtector(ISecretTool tool)
    {
        _tool = tool;
        _supported = new Lazy<bool>(() => tool.IsAvailable);
    }

    public bool IsSupported => _supported.Value;

    public byte[] Protect(byte[] data, byte[] entropy)
    {
        var id = KeyId(entropy);
        var key = LoadKey(id);
        if (key is null)
        {
            key = RandomNumberGenerator.GetBytes(32);
            if (!_tool.Store(id, Convert.ToBase64String(key)))
                throw new CryptographicException("The keyring did not accept the key.");
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, data, cipher, tag, entropy);

        return [.. Magic, .. nonce, .. tag, .. cipher];
    }

    public byte[] Unprotect(byte[] data, byte[] entropy)
    {
        if (data.Length < Magic.Length + NonceSize + TagSize || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new CryptographicException("Not a keyring-sealed key.");
        var key = LoadKey(KeyId(entropy)) ?? throw new CryptographicException("The keyring no longer holds the key.");

        var nonce = data.AsSpan(Magic.Length, NonceSize);
        var tag = data.AsSpan(Magic.Length + NonceSize, TagSize);
        var cipher = data.AsSpan(Magic.Length + NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, entropy); // throws AuthenticationTagMismatchException (a CryptographicException)
        return plain;
    }

    private byte[]? LoadKey(string id)
    {
        try
        {
            return _tool.Lookup(id) is { Length: > 0 } text ? Convert.FromBase64String(text.Trim()) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>One keyring entry per vault (the entropy is the vault's salt).</summary>
    private static string KeyId(byte[] entropy) => Convert.ToHexString(SHA256.HashData(entropy))[..16].ToLowerInvariant();
}

internal interface ISecretTool
{
    bool IsAvailable { get; }

    string? Lookup(string id);

    bool Store(string id, string secret);
}

/// <summary>libsecret's command line tool; the secret goes through stdin, never the command line.</summary>
internal sealed class SecretToolCli : ISecretTool
{
    private const string Application = "sshelfy";
    private const string Purpose = "vault-device-key";

    public bool IsAvailable =>
        OperatingSystem.IsLinux()
        && Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 }
        && Executable is not null
        && Run(["search", "application", Application], null, out _) is 0 or 1; // 1 = nothing stored yet; anything else: no keyring

    public string? Lookup(string id) =>
        Run(["lookup", "application", Application, "purpose", Purpose, "id", id], null, out var output) == 0 ? output : null;

    public bool Store(string id, string secret) =>
        Run(["store", "--label=sshelfy vault key", "application", Application, "purpose", Purpose, "id", id], secret, out _) == 0;

    private static string? Executable =>
        new[] { "/usr/bin/secret-tool", "/usr/local/bin/secret-tool", "/bin/secret-tool" }.FirstOrDefault(File.Exists);

    private static int Run(IReadOnlyList<string> arguments, string? input, out string output)
    {
        output = string.Empty;
        if (Executable is not { } tool)
            return -1;
        try
        {
            var start = new ProcessStartInfo(tool)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            if (process is null)
                return -1;
            if (input is not null)
                process.StandardInput.Write(input);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                process.Kill();
                return -1;
            }
            output = stdout.Result;
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return -1;
        }
    }
}
