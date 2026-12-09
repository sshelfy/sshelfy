using Sshelfy.Core.Sync;

namespace Sshelfy.Infrastructure.Storage;

internal sealed class JsonSyncStateStore : ISyncStateStore
{
    private readonly JsonFileStore<SyncState> _store;

    public JsonSyncStateStore(StoragePaths paths)
    {
        _store = new JsonFileStore<SyncState>(paths.File("sync-state.json"), () => new SyncState());
    }

    public Task<SyncState> LoadAsync(CancellationToken cancellationToken = default) => _store.ReadAsync(cancellationToken);

    public Task SaveAsync(SyncState state, CancellationToken cancellationToken = default) => _store.WriteAsync(state, cancellationToken);
}
