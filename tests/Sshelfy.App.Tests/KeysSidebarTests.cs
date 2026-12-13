using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Sidebar;
using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed class KeysSidebarTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sshelfy-keys-" + Guid.NewGuid().ToString("N"));

    public KeysSidebarTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly SshKeyProfile Key = new() { Name = "laptop", Algorithm = "ssh-ed25519", Fingerprint = "SHA256:abc" };

    private async Task<(KeysSidebarViewModel Sidebar, HostCatalog Catalog, ScriptedDialogs Dialogs, MemoryKnownHosts Known)> CreateAsync(string? savePath = null)
    {
        var hosts = new MemoryHosts();
        await hosts.SaveAsync(new HostCatalogData
        {
            Keys = [Key],
            Hosts = [new HostProfile { Name = "web", Address = "web.example", KeyId = Key.Id }],
        });
        var vault = new FakeVault();
        await vault.SetAsync(SecretKeys.KeyMaterial(Key.Id), "-----BEGIN OPENSSH PRIVATE KEY-----\nsecret\n-----END OPENSSH PRIVATE KEY-----");
        var catalog = new HostCatalog(hosts, vault, new NoKeys());
        await catalog.InitializeAsync();

        var dialogs = new ScriptedDialogs();
        var status = new StatusBarViewModel();
        var keys = new KeyService(null!, null!, catalog, vault, new OpenVaultGate(), dialogs, new NoClipboard(), new DirectResolver(), null!, status, new SaveTo(savePath));
        var known = new MemoryKnownHosts();
        return (new KeysSidebarViewModel(catalog, known, keys, dialogs, status), catalog, dialogs, known);
    }

    [Fact]
    public async Task Lists_keys_with_the_number_of_hosts_using_them()
    {
        var (sidebar, _, _, _) = await CreateAsync();

        var item = Assert.Single(sidebar.Keys);
        Assert.Equal("laptop", item.Name);
        Assert.Equal("ed25519  ·  1 host", item.Detail);
    }

    [Fact]
    public async Task Exporting_the_private_key_writes_it_after_a_warning()
    {
        var path = Path.Combine(_dir, "laptop");
        var (sidebar, _, dialogs, _) = await CreateAsync(path);

        dialogs.ConfirmResult = false;
        await sidebar.ExportPrivateKeyCommand.ExecuteAsync(sidebar.Keys[0]);
        Assert.False(File.Exists(path));

        dialogs.ConfirmResult = true;
        await sidebar.ExportPrivateKeyCommand.ExecuteAsync(sidebar.Keys[0]);
        Assert.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Deleting_a_key_detaches_it_from_hosts()
    {
        var (sidebar, catalog, _, _) = await CreateAsync();

        await sidebar.DeleteKeyCommand.ExecuteAsync(sidebar.Keys[0]);

        Assert.Empty(sidebar.Keys);
        Assert.Null(Assert.Single(catalog.Hosts).KeyId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_a_key_needs_the_vault_so_nothing_stays_behind(bool unlocks)
    {
        var vault = new FakeVault();
        await vault.SetAsync(SecretKeys.KeyMaterial(Key.Id), "material", TestContext.Current.CancellationToken);
        var hosts = new MemoryHosts();
        await hosts.SaveAsync(new HostCatalogData { Keys = [Key] }, TestContext.Current.CancellationToken);
        var catalog = new HostCatalog(hosts, vault, new NoKeys());
        await catalog.InitializeAsync(TestContext.Current.CancellationToken);
        vault.State = VaultState.Locked;
        var keys = new KeyService(null!, null!, catalog, vault, new AskingVaultGate(vault, unlocks), new ScriptedDialogs(), new NoClipboard(), new DirectResolver(), null!, new StatusBarViewModel(), new SaveTo(null));

        await keys.DeleteAsync(Key);

        Assert.Equal(unlocks, catalog.Keys.Count == 0);
        Assert.Equal(unlocks, await vault.GetAsync(SecretKeys.KeyMaterial(Key.Id), TestContext.Current.CancellationToken) is null);
    }

    [Fact]
    public async Task An_exported_private_key_is_readable_only_by_this_user()
    {
        var path = Path.Combine(_dir, "laptop");
        await File.WriteAllTextAsync(path, "an older file", TestContext.Current.CancellationToken);
        var (sidebar, _, _, _) = await CreateAsync(path);

        await sidebar.ExportPrivateKeyCommand.ExecuteAsync(sidebar.Keys[0]);

        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rule = Assert.Single(security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>());
            Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().User, rule.IdentityReference);
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        Assert.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Forgetting_a_known_host_removes_only_that_key()
    {
        var (sidebar, _, _, known) = await CreateAsync();
        await known.AddAsync(new KnownHost("web.example", 22, "ssh-ed25519", "SHA256:one", DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        await known.AddAsync(new KnownHost("db.example", 2222, "ssh-rsa", "SHA256:two", DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        await sidebar.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["db.example:2222", "web.example"], sidebar.KnownHosts.Select(h => h.Endpoint));

        await sidebar.ForgetKnownHostCommand.ExecuteAsync(sidebar.KnownHosts[1]);

        Assert.Equal("db.example:2222", Assert.Single(sidebar.KnownHosts).Endpoint);
    }

    [Fact]
    public async Task Search_filters_both_lists()
    {
        var (sidebar, _, _, known) = await CreateAsync();
        await known.AddAsync(new KnownHost("db.example", 22, "ssh-rsa", "SHA256:two", DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        await sidebar.RefreshCommand.ExecuteAsync(null);

        sidebar.SearchText = "db";

        Assert.Empty(sidebar.Keys);
        Assert.Single(sidebar.KnownHosts);
    }

    private sealed class SaveTo(string? path) : IFilePickerService
    {
        public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool allowMultiple = false, string? startDirectory = null) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickFolderAsync(string title, string? startDirectory = null) => Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedName, string? startDirectory = null) => Task.FromResult(path);
    }
}

internal sealed class MemoryKnownHosts : IKnownHostsStore
{
    private readonly List<KnownHost> _all = [];

    public Task<IReadOnlyList<KnownHost>> FindAsync(string host, int port, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KnownHost>>(_all.Where(k => k.Host == host && k.Port == port).ToList());

    public Task AddAsync(KnownHost knownHost, CancellationToken cancellationToken = default)
    {
        _all.Add(knownHost);
        return Task.CompletedTask;
    }

    public Task ReplaceAllAsync(KnownHost knownHost, CancellationToken cancellationToken = default)
    {
        _all.RemoveAll(k => k.Host == knownHost.Host && k.Port == knownHost.Port);
        _all.Add(knownHost);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<KnownHost>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KnownHost>>(_all.ToList());

    public Task RemoveAsync(KnownHost knownHost, CancellationToken cancellationToken = default)
    {
        _all.Remove(knownHost);
        return Task.CompletedTask;
    }
}
