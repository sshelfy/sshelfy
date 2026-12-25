using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sshelfy.Core.Backup;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Snippets;

namespace Sshelfy.Core.Sync;

/// <param name="Hash">Keyed hash of the item at the last sync; null when it was deleted.</param>
/// <param name="Version">See <see cref="SyncVersion"/>.</param>
public sealed record SyncedItem(string? Hash, long Version);

/// <summary>What this device knew at its last sync: a keyed hash and version of every item, and the sync file it saw.</summary>
public sealed record SyncState
{
    public Dictionary<string, SyncedItem> Items { get; init; } = [];

    /// <summary>Last write time and size of the sync file after the last sync; equal means nobody changed it since.</summary>
    public string? RemoteStamp { get; init; }

    /// <summary>The folder the state belongs to; another folder starts from scratch.</summary>
    public string? Folder { get; init; }
}

public interface ISyncStateStore
{
    Task<SyncState> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SyncState state, CancellationToken cancellationToken = default);
}

/// <param name="Pulled">Items added, changed or removed on this device.</param>
/// <param name="Pushed">Items this device changed since the last sync, now in the file.</param>
/// <param name="Conflicts">Items changed on both sides; this device's version was kept.</param>
public sealed record SyncResult(int Pulled, int Pushed, int Conflicts)
{
    public bool NothingChanged => Pulled == 0 && Pushed == 0 && Conflicts == 0;
}

/// <summary>
/// Keeps hosts, groups, keys (with passwords and key material) and snippets the same on several devices through one
/// encrypted file in a folder the user syncs by other means (OneDrive, Dropbox, Syncthing…).
/// A three-way merge against the state of the last sync carries additions, edits and deletions both ways;
/// an item changed on both sides keeps this device's version (an edit wins over a deletion).
/// Only a deletion recorded in the file deletes anything here: an item that is merely absent, or older than what this
/// device has already seen, means the file was lost or the cloud put an older copy back, and is written again.
/// </summary>
public sealed class SyncService
{
    public const string FileName = "sshelfy-sync.dat";

    /// <summary>How long a deletion stays in the file for devices that sync rarely.</summary>
    private static readonly TimeSpan KeepDeletions = TimeSpan.FromDays(365);

    private readonly IHostCatalog _catalog;
    private readonly ISnippetLibrary _snippets;
    private readonly ISecretVault _vault;
    private readonly IBackupFile _file;
    private readonly ISyncStateStore _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SyncService(IHostCatalog catalog, ISnippetLibrary snippets, ISecretVault vault, IBackupFile file, ISyncStateStore state)
    {
        _catalog = catalog;
        _snippets = snippets;
        _vault = vault;
        _file = file;
        _state = state;
    }

    /// <summary>True while changes from the sync file are being applied (so watchers do not start another sync).</summary>
    public bool IsApplying { get; private set; }

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    /// <exception cref="VaultLockedException">The vault is locked.</exception>
    /// <exception cref="BackupPasswordException">The sync password does not open the file.</exception>
    /// <exception cref="BackupFormatException">The file is not a sync file, or from a newer version.</exception>
    /// <exception cref="DirectoryNotFoundException">The folder is gone (an unplugged drive, a cloud client that is not running).</exception>
    public async Task<SyncResult> SyncAsync(string folder, string password, CancellationToken cancellationToken = default)
    {
        if (_vault.State != VaultState.Unlocked)
            throw new VaultLockedException();

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await SyncLockedAsync(folder, password, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SyncResult> SyncLockedAsync(string folder, string password, CancellationToken cancellationToken)
    {
        var path = PathIn(folder);
        var hmacKey = await _vault.DeriveKeyAsync("sync-state", cancellationToken);
        try
        {
            var state = await _state.LoadAsync(cancellationToken);
            var known = string.Equals(state.Folder, folder, StringComparison.OrdinalIgnoreCase) ? state.Items : [];
            if (known.Count > 0 && !Directory.Exists(folder))
                throw new DirectoryNotFoundException($"The sync folder {folder} is not available.");
            var local = await SnapshotAsync(hmacKey);

            // Nothing changed here and nobody touched the file: no need to decrypt it.
            var stamp = Stamp(path);
            if (stamp is not null && stamp == state.RemoteStamp && SameHashes(local, known))
                return new SyncResult(0, 0, 0);

            var content = stamp is null ? new BackupContent() : await _file.ReadAsync(path, password, cancellationToken);
            var remote = Items(content, hmacKey);
            var remoteVersions = content.SyncVersions ?? [];

            var merged = new Dictionary<string, Item>(StringComparer.Ordinal);
            var versions = new Dictionary<string, SyncVersion>(StringComparer.Ordinal);
            var toApply = new List<(string Key, Item? Item)>();
            var now = DateTimeOffset.UtcNow;
            int pushed = 0, conflicts = 0;
            foreach (var key in known.Keys.Concat(local.Keys).Concat(remote.Keys).Concat(remoteVersions.Keys).Distinct(StringComparer.Ordinal))
            {
                var b = known.GetValueOrDefault(key) ?? new SyncedItem(null, 0);
                var l = local.GetValueOrDefault(key);
                var r = remote.GetValueOrDefault(key);
                var rv = remoteVersions.GetValueOrDefault(key) ?? new SyncVersion(0, null);
                var newest = Math.Max(b.Version, rv.Version);

                var localChanged = l?.Hash != b.Hash;
                var remoteChanged = (r is not null || rv.DeletedAt is not null) // absent without a recorded deletion: the file does not know it
                                    && rv.Version >= b.Version                  // older than what this device has seen: a stale copy
                                    && r?.Hash != b.Hash;

                Item? result;
                long version;
                if (!remoteChanged)
                {
                    result = l;
                    version = localChanged ? newest + 1 : newest;
                    if (localChanged)
                        pushed++;
                }
                else if (!localChanged || l?.Hash == r?.Hash)
                {
                    result = r;
                    version = newest;
                    if (l?.Hash != r?.Hash)
                        toApply.Add((key, r));
                }
                else if (l is null)
                {
                    // Deleted here, edited there: the edit wins.
                    result = r;
                    version = newest;
                    toApply.Add((key, r));
                    conflicts++;
                }
                else
                {
                    result = l;
                    version = newest + 1;
                    conflicts++;
                }

                if (result is not null)
                {
                    merged[key] = result;
                    versions[key] = new SyncVersion(version, null);
                }
                else if ((rv.DeletedAt ?? now) > now - KeepDeletions)
                {
                    versions[key] = new SyncVersion(version, rv.DeletedAt ?? now);
                }
            }

            IsApplying = true;
            try
            {
                await ApplyAsync(toApply);
            }
            finally
            {
                IsApplying = false;
            }

            if (stamp is null || !SameVersions(versions, remoteVersions) || merged.Any(m => remote.GetValueOrDefault(m.Key)?.Hash != m.Value.Hash))
            {
                Directory.CreateDirectory(folder);
                var temp = path + ".tmp";
                await _file.WriteAsync(temp, Content(merged.Values) with { SyncVersions = versions }, password, cancellationToken);
                File.Move(temp, path, overwrite: true);
            }

            await _state.SaveAsync(new SyncState
            {
                Items = versions.ToDictionary(v => v.Key, v => new SyncedItem(merged.GetValueOrDefault(v.Key)?.Hash, v.Value.Version), StringComparer.Ordinal),
                RemoteStamp = Stamp(path),
                Folder = folder,
            }, cancellationToken);
            return new SyncResult(toApply.Count, pushed, conflicts);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hmacKey);
        }
    }

    // ------------------------------------------------------------------ items

    private sealed record Item(string Hash, object Payload);

    private async Task<Dictionary<string, Item>> SnapshotAsync(byte[] hmacKey)
    {
        var content = new BackupContent { IncludesSecrets = true, Groups = [.. _catalog.Groups], Snippets = [.. _snippets.Snippets] };
        foreach (var host in _catalog.Hosts)
        {
            content.Hosts.Add(new BackupHost(host, await _vault.GetAsync(SecretKeys.HostPassword(host.Id)))
            {
                ProxyPassword = await _vault.GetAsync(SecretKeys.HostProxyPassword(host.Id)),
            });
        }
        foreach (var key in _catalog.Keys)
        {
            if (await _vault.GetAsync(SecretKeys.KeyMaterial(key.Id)) is { } material)
                content.Keys.Add(new BackupKey(key, material, await _vault.GetAsync(SecretKeys.KeyPassphrase(key.Id))));
        }
        return Items(content, hmacKey);
    }

    /// <summary>Normalised items: device-only state (last connection, expanded groups, certificate files, last snippet values) is left out.</summary>
    private static Dictionary<string, Item> Items(BackupContent content, byte[] hmacKey)
    {
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        void Add(string key, object payload) => items[key] = new Item(Hash(payload, hmacKey), payload);

        foreach (var g in content.Groups)
            Add($"group:{g.Id:N}", g with { IsExpanded = true });
        foreach (var h in content.Hosts)
            Add($"host:{h.Host.Id:N}", h with { Host = h.Host with { LastConnectedAt = null } });
        foreach (var k in content.Keys)
            Add($"key:{k.Profile.Id:N}", k with { Profile = k.Profile with { CertificatePath = null } });
        foreach (var s in content.Snippets)
            Add($"snippet:{s.Id:N}", s with { LastUsedAt = null, LastValues = null });
        return items;
    }

    private static BackupContent Content(IEnumerable<Item> items)
    {
        var content = new BackupContent { IncludesSecrets = true, MachineName = Environment.MachineName };
        foreach (var item in items)
        {
            switch (item.Payload)
            {
                case HostGroup g: content.Groups.Add(g); break;
                case BackupHost h: content.Hosts.Add(h); break;
                case BackupKey k: content.Keys.Add(k); break;
                case Snippet s: content.Snippets.Add(s); break;
            }
        }
        return content;
    }

    private async Task ApplyAsync(List<(string Key, Item? Item)> changes)
    {
        if (changes.Count == 0)
            return;

        var upserts = changes.Where(c => c.Item is not null).Select(c => c.Item!.Payload).ToList();

        // Groups parents first (a parent may be new in the same sync).
        var groups = upserts.OfType<HostGroup>().ToList();
        while (groups.Count > 0)
        {
            var ready = groups.Where(g => g.ParentId is not { } p || groups.All(o => o.Id != p)).ToList();
            if (ready.Count == 0)
                ready = groups;
            foreach (var g in ready)
            {
                var existing = _catalog.Groups.FirstOrDefault(x => x.Id == g.Id);
                await _catalog.SaveGroupAsync(g with { IsExpanded = existing?.IsExpanded ?? true });
                groups.Remove(g);
            }
        }

        foreach (var k in upserts.OfType<BackupKey>())
            await _catalog.SaveKeyAsync(k.Profile, k.PrivateKey, k.Passphrase);

        foreach (var h in upserts.OfType<BackupHost>())
        {
            var existing = _catalog.FindHost(h.Host.Id);
            await _catalog.SaveHostAsync(h.Host with { LastConnectedAt = existing?.LastConnectedAt },
                new SecretUpdate(h.Password ?? string.Empty), new SecretUpdate(h.ProxyPassword ?? string.Empty));
        }

        foreach (var s in upserts.OfType<Snippet>())
        {
            var existing = _snippets.Snippets.FirstOrDefault(x => x.Id == s.Id);
            await _snippets.SaveAsync(s with { LastUsedAt = existing?.LastUsedAt, LastValues = existing?.LastValues });
        }

        foreach (var (key, _) in changes.Where(c => c.Item is null))
        {
            var (kind, id) = (key[..key.IndexOf(':')], Guid.ParseExact(key[(key.IndexOf(':') + 1)..], "N"));
            switch (kind)
            {
                case "host": await _catalog.DeleteHostAsync(id); break;
                case "snippet": await _snippets.DeleteAsync(id); break;
            }
        }
        foreach (var (key, _) in changes.Where(c => c.Item is null && c.Key.StartsWith("key:", StringComparison.Ordinal)))
            await _catalog.DeleteKeyAsync(Guid.ParseExact(key[4..], "N"));
        foreach (var (key, _) in changes.Where(c => c.Item is null && c.Key.StartsWith("group:", StringComparison.Ordinal)))
            await _catalog.DeleteGroupAsync(Guid.ParseExact(key[6..], "N"));
    }

    // ------------------------------------------------------------------ helpers

    private static string Hash(object payload, byte[] key)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType());
        return Convert.ToHexString(HMACSHA256.HashData(key, json));
    }

    private static bool SameHashes(Dictionary<string, Item> items, Dictionary<string, SyncedItem> known) =>
        items.Count == known.Values.Count(k => k.Hash is not null)
        && items.All(i => known.TryGetValue(i.Key, out var k) && k.Hash == i.Value.Hash);

    private static bool SameVersions(Dictionary<string, SyncVersion> a, Dictionary<string, SyncVersion> b) =>
        a.Count == b.Count && a.All(v => b.TryGetValue(v.Key, out var other) && other == v.Value);

    private static string? Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : null;
    }
}
