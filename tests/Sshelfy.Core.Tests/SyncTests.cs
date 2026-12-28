using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Backup;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Snippets;
using Sshelfy.Core.Sync;
using Sshelfy.Infrastructure.Ssh;
using Sshelfy.Infrastructure.Storage;

namespace Sshelfy.Core.Tests;

public sealed class SyncTests : IDisposable
{
    private const string Password = "sync-pass";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sshelfy-sync-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static string PrivateKey => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "test_ed25519"));

    private sealed class Device
    {
        public InMemoryVault Vault { get; } = new();

        public HostCatalog Catalog { get; }

        public SnippetLibrary Snippets { get; } = new(new MemorySnippets());

        public SyncService Sync { get; }

        public Device()
        {
            Catalog = new HostCatalog(new InMemoryRepository(), Vault, new SshKeyInspector());
            Sync = new SyncService(Catalog, Snippets, Vault, new EncryptedBackupFile(), new MemoryState());
        }
    }

    private sealed class MemorySnippets : ISnippetRepository
    {
        private List<Snippet> _items = [];

        public Task<List<Snippet>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_items.ToList());

        public Task SaveAsync(IReadOnlyList<Snippet> snippets, CancellationToken cancellationToken = default)
        {
            _items = snippets.ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryState : ISyncStateStore
    {
        private SyncState _state = new();

        public Task<SyncState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_state);

        public Task SaveAsync(SyncState state, CancellationToken cancellationToken = default)
        {
            _state = state;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_second_device_receives_hosts_keys_passwords_and_snippets()
    {
        var a = new Device();
        var group = new HostGroup { Name = "prod" };
        await a.Catalog.SaveGroupAsync(group);
        var key = await a.Catalog.ImportKeyAsync("deploy", PrivateKey, null);
        var web = new HostProfile { Name = "web", Address = "10.0.0.2", Username = "deploy", GroupId = group.Id, AuthMethod = AuthMethod.PrivateKey, KeyId = key.Id };
        var db = new HostProfile { Name = "db", Address = "10.0.0.3", Username = "pg" };
        await a.Catalog.SaveHostAsync(web);
        await a.Catalog.SaveHostAsync(db, new SecretUpdate("db-pw"));
        await a.Snippets.SaveAsync(new Snippet { Name = "disk", Command = "df -h" });

        var first = await a.Sync.SyncAsync(_folder, Password);
        Assert.Equal(new SyncResult(0, 5, 0), first);
        Assert.True(File.Exists(SyncService.PathIn(_folder)));

        var b = new Device();
        var received = await b.Sync.SyncAsync(_folder, Password);

        Assert.Equal(5, received.Pulled);
        Assert.Equal(group.Id, Assert.Single(b.Catalog.Groups).Id);
        Assert.Equal(key.Id, b.Catalog.FindHost(web.Id)!.KeyId);
        Assert.Equal(PrivateKey, await b.Vault.GetAsync(SecretKeys.KeyMaterial(key.Id)));
        Assert.Equal("db-pw", await b.Vault.GetAsync(SecretKeys.HostPassword(db.Id)));
        Assert.Equal("df -h", Assert.Single(b.Snippets.Snippets).Command);

        Assert.True((await a.Sync.SyncAsync(_folder, Password)).NothingChanged);
        Assert.True((await b.Sync.SyncAsync(_folder, Password)).NothingChanged);
    }

    [Fact]
    public async Task Each_device_has_its_own_certificate_file()
    {
        var pair = new SshKeyGenerator().Generate(SshKeyType.Ed25519, "deploy");
        var certificate = TestCertificates.For(pair.PublicKey, "ops");
        var a = new Device();
        var key = await a.Catalog.ImportKeyAsync("deploy", pair.PrivateKey, null);
        await a.Catalog.AttachCertificateAsync(key.Id, certificate, "/a/id-cert.pub");
        await a.Sync.SyncAsync(_folder, Password);

        var b = new Device();
        await b.Sync.SyncAsync(_folder, Password);
        Assert.Equal((certificate, null), (b.Catalog.FindKey(key.Id)!.Certificate, b.Catalog.FindKey(key.Id)!.CertificatePath));

        // Pointing to a file of its own is not a change for the others, and what they send keeps it.
        await b.Catalog.AttachCertificateAsync(key.Id, certificate, "/b/id-cert.pub");
        Assert.True((await b.Sync.SyncAsync(_folder, Password)).NothingChanged);
        var renewed = TestCertificates.For(pair.PublicKey, "renewed");
        await a.Catalog.AttachCertificateAsync(key.Id, renewed, "/a/id-cert.pub");
        await a.Sync.SyncAsync(_folder, Password);
        await b.Sync.SyncAsync(_folder, Password);
        Assert.Equal((renewed, "/b/id-cert.pub"), (b.Catalog.FindKey(key.Id)!.Certificate, b.Catalog.FindKey(key.Id)!.CertificatePath));
    }

    [Fact]
    public async Task Edits_and_deletions_travel_both_ways()
    {
        var (a, b) = await TwoSyncedDevicesAsync();
        var web = a.Catalog.Hosts.Single(h => h.Name == "web");
        var db = a.Catalog.Hosts.Single(h => h.Name == "db");

        await a.Catalog.SaveHostAsync(web with { Port = 2222 });
        await a.Sync.SyncAsync(_folder, Password);
        await b.Catalog.DeleteHostAsync(db.Id);
        await b.Sync.SyncAsync(_folder, Password);
        await a.Sync.SyncAsync(_folder, Password);

        Assert.Equal(2222, b.Catalog.FindHost(web.Id)!.Port);
        Assert.Null(a.Catalog.FindHost(db.Id));
        Assert.Single(a.Catalog.Hosts);
    }

    [Fact]
    public async Task Conflicts_keep_this_devices_version_and_edits_beat_deletions()
    {
        var (a, b) = await TwoSyncedDevicesAsync();
        var web = a.Catalog.Hosts.Single(h => h.Name == "web");
        var db = a.Catalog.Hosts.Single(h => h.Name == "db");

        await a.Catalog.SaveHostAsync(web with { Name = "web-a" });
        await a.Catalog.DeleteHostAsync(db.Id);
        await a.Sync.SyncAsync(_folder, Password);

        await b.Catalog.SaveHostAsync(web with { Name = "web-b" });
        await b.Catalog.SaveHostAsync(db with { Port = 5432 });
        var result = await b.Sync.SyncAsync(_folder, Password);
        await a.Sync.SyncAsync(_folder, Password);

        Assert.Equal(2, result.Conflicts);
        Assert.Equal("web-b", b.Catalog.FindHost(web.Id)!.Name);
        Assert.Equal("web-b", a.Catalog.FindHost(web.Id)!.Name);
        Assert.Equal(5432, a.Catalog.FindHost(db.Id)!.Port);
    }

    [Fact]
    public async Task Last_connection_time_does_not_count_as_a_change()
    {
        var (a, _) = await TwoSyncedDevicesAsync();

        await a.Catalog.MarkConnectedAsync(a.Catalog.Hosts[0].Id);

        Assert.True((await a.Sync.SyncAsync(_folder, Password)).NothingChanged);
    }

    [Fact]
    public async Task A_wrong_password_is_reported()
    {
        await TwoSyncedDevicesAsync();
        var c = new Device();

        await Assert.ThrowsAsync<BackupPasswordException>(() => c.Sync.SyncAsync(_folder, "wrong"));
    }

    [Fact]
    public async Task A_missing_sync_file_deletes_nothing_and_is_written_again()
    {
        var (a, b) = await TwoSyncedDevicesAsync();
        File.Delete(SyncService.PathIn(_folder));

        await a.Sync.SyncAsync(_folder, Password);
        await b.Sync.SyncAsync(_folder, Password);

        Assert.Equal(2, a.Catalog.Hosts.Count);
        Assert.Equal(2, b.Catalog.Hosts.Count);
        Assert.True(File.Exists(SyncService.PathIn(_folder)));
    }

    [Fact]
    public async Task A_missing_folder_is_reported_instead_of_started_over()
    {
        var (a, _) = await TwoSyncedDevicesAsync();
        Directory.Delete(_folder, recursive: true);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => a.Sync.SyncAsync(_folder, Password));

        Assert.Equal(2, a.Catalog.Hosts.Count);
        Assert.False(Directory.Exists(_folder));
    }

    /// <summary>Two devices wrote while offline and the cloud kept the file that lacks the other one's changes.</summary>
    [Fact]
    public async Task An_older_file_put_back_by_the_cloud_neither_deletes_nor_reverts()
    {
        var (a, b) = await TwoSyncedDevicesAsync();
        var path = SyncService.PathIn(_folder);
        var web = a.Catalog.Hosts.Single(h => h.Name == "web");
        var db = a.Catalog.Hosts.Single(h => h.Name == "db");
        var older = await File.ReadAllBytesAsync(path);

        await a.Catalog.SaveHostAsync(new HostProfile { Name = "new", Address = "10.0.0.4", Username = "root" });
        await a.Catalog.SaveHostAsync(web with { Port = 2222 });
        await a.Catalog.DeleteHostAsync(db.Id);
        await a.Sync.SyncAsync(_folder, Password);

        await File.WriteAllBytesAsync(path, older);
        await b.Catalog.SaveHostAsync(new HostProfile { Name = "from-b", Address = "10.0.0.5", Username = "root" });
        await b.Sync.SyncAsync(_folder, Password);
        await a.Sync.SyncAsync(_folder, Password);
        await b.Sync.SyncAsync(_folder, Password);

        foreach (var device in new[] { a, b })
        {
            Assert.Equal(["from-b", "new", "web"], device.Catalog.Hosts.Select(h => h.Name).Order());
            Assert.Equal(2222, device.Catalog.FindHost(web.Id)!.Port);
        }
        Assert.True((await a.Sync.SyncAsync(_folder, Password)).NothingChanged);
    }

    private async Task<(Device A, Device B)> TwoSyncedDevicesAsync()
    {
        var a = new Device();
        await a.Catalog.SaveHostAsync(new HostProfile { Name = "web", Address = "10.0.0.2", Username = "deploy" });
        await a.Catalog.SaveHostAsync(new HostProfile { Name = "db", Address = "10.0.0.3", Username = "pg" });
        await a.Sync.SyncAsync(_folder, Password);
        var b = new Device();
        await b.Sync.SyncAsync(_folder, Password);
        return (a, b);
    }
}
