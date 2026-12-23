using Sshelfy.App.Localization;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Services;

/// <summary>Creating SSH keys and putting their public half on servers.</summary>
public interface IKeyService
{
    /// <summary>Shows the generator; the new key is saved in the vault. Null when cancelled.</summary>
    Task<SshKeyProfile?> GenerateAsync();

    /// <summary>The authorized_keys line of a saved key (the vault must be unlocked).</summary>
    Task<string?> PublicKeyAsync(SshKeyProfile key);

    Task CopyPublicKeyAsync(SshKeyProfile key);

    /// <summary>Shows the import dialog; the key is saved in the vault. Null when cancelled.</summary>
    Task<SshKeyProfile?> ImportAsync();

    /// <summary>Saves the authorized_keys line to a .pub file the user picks.</summary>
    Task ExportPublicKeyAsync(SshKeyProfile key);

    /// <summary>After a warning, writes the private key as stored (still encrypted if it has a passphrase) to a file the user picks.</summary>
    Task ExportPrivateKeyAsync(SshKeyProfile key);

    /// <summary>Asks first, then removes the key from the vault and from the hosts that use it.</summary>
    Task DeleteAsync(SshKeyProfile key);

    /// <summary>Lets the user pick (or generate) a key and adds it to the host's authorized_keys.</summary>
    Task InstallOnHostAsync(HostProfile host);

    /// <summary>Logs in to <paramref name="host"/> the usual way and appends the key to ~/.ssh/authorized_keys.</summary>
    /// <returns>Null on success, otherwise a message for the user.</returns>
    Task<string?> InstallAsync(HostProfile host, SshKeyProfile key);
}

internal sealed class KeyService : IKeyService
{
    private readonly ISshKeyGenerator _generator;
    private readonly ISshKeyInspector _inspector;
    private readonly IHostCatalog _catalog;
    private readonly ISecretVault _vault;
    private readonly IVaultGate _vaultGate;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IConnectionResolver _resolver;
    private readonly ISshConnectionFactory _connections;
    private readonly ViewModels.StatusBarViewModel _status;
    private readonly IFilePickerService _files;

    public KeyService(
        ISshKeyGenerator generator,
        ISshKeyInspector inspector,
        IHostCatalog catalog,
        ISecretVault vault,
        IVaultGate vaultGate,
        IDialogService dialogs,
        IClipboardService clipboard,
        IConnectionResolver resolver,
        ISshConnectionFactory connections,
        ViewModels.StatusBarViewModel status,
        IFilePickerService files)
    {
        _files = files;
        _generator = generator;
        _inspector = inspector;
        _catalog = catalog;
        _vault = vault;
        _vaultGate = vaultGate;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _resolver = resolver;
        _connections = connections;
        _status = status;
    }

    public async Task<SshKeyProfile?> GenerateAsync()
    {
        if (!await _vaultGate.EnsureUnlockedAsync(Loc.T("New keys are stored in the encrypted vault.")))
            return null;
        return await _dialogs.ShowAsync(new GenerateKeyDialogViewModel(_generator, _catalog, _clipboard));
    }

    public async Task<string?> PublicKeyAsync(SshKeyProfile key)
    {
        if (!await _vaultGate.EnsureUnlockedAsync(Loc.T("The key is stored in the encrypted vault.")))
            return null;
        var material = await _vault.GetAsync(SecretKeys.KeyMaterial(key.Id));
        return material is null ? null : _inspector.PublicKey(material, await _vault.GetAsync(SecretKeys.KeyPassphrase(key.Id)), key.Name);
    }

    public async Task CopyPublicKeyAsync(SshKeyProfile key)
    {
        if (await PublicKeyAsync(key) is { } line)
        {
            await _clipboard.SetTextAsync(line);
            _status.Set(Loc.F("Copied the public key of {0}", key.Name), ViewModels.StatusLevel.Ok);
        }
    }

    public async Task<SshKeyProfile?> ImportAsync()
    {
        if (!await _vaultGate.EnsureUnlockedAsync(Loc.T("Keys are stored in the encrypted vault.")))
            return null;
        var key = await _dialogs.ShowAsync(new KeyImportDialogViewModel(_catalog, _files));
        if (key is not null)
            _status.Set(Loc.F("Imported {0}", key.Name), ViewModels.StatusLevel.Ok);
        return key;
    }

    public async Task ExportPublicKeyAsync(SshKeyProfile key)
    {
        if (await PublicKeyAsync(key) is not { } line
            || await _files.SaveFileAsync(Loc.T("Export public key"), FileNameFor(key) + ".pub") is not { } path)
            return;

        await WriteAsync(path, line, isPrivate: false);
        _status.Set(Loc.F("Saved the public key of {0} to {1}", key.Name, path), ViewModels.StatusLevel.Ok);
    }

    public async Task ExportPrivateKeyAsync(SshKeyProfile key)
    {
        if (!await _vaultGate.EnsureUnlockedAsync(Loc.T("The key is stored in the encrypted vault.")))
            return;

        var protection = key.HasPassphrase
            ? Loc.T("The file stays protected by the key's passphrase.")
            : Loc.T("This key has no passphrase, so the file is not encrypted.");
        if (!await _dialogs.ConfirmAsync(Loc.T("Export private key"),
                Loc.F("Anyone who has this file can log in wherever {0} is installed. {1} Keep it somewhere only you can read.", key.Name, protection),
                Loc.T("Choose file…")))
            return;

        if (await _vault.GetAsync(SecretKeys.KeyMaterial(key.Id)) is not { } material
            || await _files.SaveFileAsync(Loc.T("Export private key"), FileNameFor(key)) is not { } path)
            return;

        await WriteAsync(path, material, isPrivate: true);
        _status.Set(Loc.F("Saved the private key of {0} to {1}", key.Name, path), ViewModels.StatusLevel.Ok);
    }

    public async Task DeleteAsync(SshKeyProfile key)
    {
        var users = _catalog.Hosts.Count(h => h.KeyId == key.Id);
        var detail = users switch
        {
            0 => Loc.T("No saved host uses it."),
            1 => Loc.T("1 host uses it and will need another way to log in."),
            _ => Loc.F("{0} hosts use it and will need another way to log in.", users),
        };
        if (!await _dialogs.ConfirmAsync(Loc.T("Delete key"), Loc.F("Delete {0} from the vault? {1} This cannot be undone.", key.Name, detail), Loc.T("Delete"), isDestructive: true))
            return;

        // With a locked vault only the list entry would go and the private key would stay behind.
        if (!await _vaultGate.EnsureUnlockedAsync(Loc.T("The key is stored in the encrypted vault.")))
            return;

        await _catalog.DeleteKeyAsync(key.Id);
        _status.Set(Loc.F("Deleted {0}", key.Name));
    }

    /// <summary>The key's name as a file name ("id_" style when it has none).</summary>
    private static string FileNameFor(SshKeyProfile key)
    {
        var name = string.Concat(key.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsWhiteSpace(c) ? '_' : c)).Trim('_', '.');
        return name.Length > 0 ? name : "id_" + key.Algorithm.Replace("ssh-", string.Empty, StringComparison.Ordinal);
    }

    private static async Task WriteAsync(string path, string text, bool isPrivate)
    {
        if (!text.EndsWith('\n'))
            text += "\n";

        if (isPrivate && !OperatingSystem.IsWindows())
        {
            // ssh refuses private keys that others can read.
            await using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        if (isPrivate && OperatingSystem.IsWindows())
        {
            // Nor does ssh.exe: only the current user, nothing inherited from the folder.
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var security = new System.Security.AccessControl.FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                identity.User!, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));

            File.Delete(path); // an existing file would keep its own permissions
            await using var stream = new FileInfo(path).Create(FileMode.CreateNew, System.Security.AccessControl.FileSystemRights.FullControl,
                FileShare.None, 4096, FileOptions.None, security);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
            return;
        }

        await File.WriteAllTextAsync(path, text);
    }

    public async Task InstallOnHostAsync(HostProfile host)
    {
        if (await _dialogs.ShowAsync(new InstallKeyDialogViewModel(host, _catalog, this)) is { } installed)
            _status.Set(Loc.F("Installed {0} on {1}", installed.Name, host.DisplayName), ViewModels.StatusLevel.Ok);
    }

    public async Task<string?> InstallAsync(HostProfile host, SshKeyProfile key)
    {
        string line;
        try
        {
            line = await PublicKeyAsync(key) ?? throw new InvalidOperationException(Loc.T("The private key could not be read from the vault."));
        }
        catch (InvalidOperationException ex)
        {
            return Loc.M(ex.Message);
        }

        try
        {
            var target = await _resolver.ResolveAsync(host);
            if (target is null)
                return Loc.T("Cancelled.");

            await using var connection = await _connections.ConnectAsync(target);
            var result = await connection.RunCommandAsync(AuthorizedKeys.InstallCommand(line));
            return result.ExitCode == 0
                ? null
                : Loc.F("The server refused: {0}", result.Error.Trim() is { Length: > 0 } error ? error : Loc.F("exit code {0}", result.ExitCode));
        }
        catch (SshConnectionFailedException ex)
        {
            return Loc.M(ex.Message);
        }
    }
}
