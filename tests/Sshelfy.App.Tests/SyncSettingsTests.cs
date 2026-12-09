using System.Text.Json;
using Avalonia.Headless.XUnit;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Backup;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Snippets;
using Sshelfy.Core.Sync;

namespace Sshelfy.App.Tests;

public sealed class SyncSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sshelfy-syncui-" + Guid.NewGuid().ToString("N"));

    public SyncSettingsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task<(SyncCoordinator Sync, MemorySettings Settings, HostCatalog Catalog, FakeVault Vault)> CreateAsync()
    {
        var vault = new FakeVault();
        var catalog = new HostCatalog(new MemoryHosts(), vault, new NoKeys());
        await catalog.InitializeAsync();
        var snippets = new SnippetLibrary(new NoSnippets());
        await snippets.InitializeAsync();
        var settings = new MemorySettings();
        var service = new SyncService(catalog, snippets, vault, new PlainFile(), new MemoryState());
        return (new SyncCoordinator(service, settings, vault, catalog, snippets, new StatusBarViewModel()), settings, catalog, vault);
    }

    [AvaloniaFact]
    public async Task Turning_sync_on_writes_the_file_and_remembers_the_password()
    {
        var (sync, settings, catalog, vault) = await CreateAsync();
        await catalog.SaveHostAsync(new HostProfile { Name = "web", Address = "web.example", Username = "deploy" });

        Assert.True(await sync.EnableAsync(_folder, "long-password"));

        Assert.True(File.Exists(SyncService.PathIn(_folder)));
        Assert.Equal(_folder, settings.Current.SyncFolder);
        Assert.NotNull(settings.Current.LastSyncedAt);
        Assert.Equal("long-password", await vault.GetAsync(SecretKeys.SyncPassword, TestContext.Current.CancellationToken));
        Assert.Null(sync.Problem);
    }

    [AvaloniaFact]
    public async Task A_wrong_password_for_an_existing_file_leaves_sync_off()
    {
        var (first, _, _, _) = await CreateAsync();
        await first.EnableAsync(_folder, "long-password");

        var (second, settings, _, _) = await CreateAsync();
        Assert.False(await second.EnableAsync(_folder, "other-password"));

        Assert.Null(settings.Current.SyncFolder);
        Assert.Equal("The sync password does not open the sync file in this folder.", second.Problem);
    }

    [AvaloniaFact]
    public void Setup_dialog_asks_for_the_existing_password_when_joining()
    {
        var dialog = new SyncSetupDialogViewModel(new NoFiles()) { Folder = _folder };
        Assert.True(dialog.NeedsConfirmation);

        File.WriteAllText(SyncService.PathIn(_folder), "x");
        dialog.Folder = _folder + Path.DirectorySeparatorChar;
        dialog.Folder = _folder;

        Assert.True(dialog.JoinsExisting);
        dialog.Password = "whatever";
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void Setup_dialog_rejects_short_or_mismatched_passwords()
    {
        var dialog = new SyncSetupDialogViewModel(new NoFiles()) { Folder = _folder, Password = "short", Confirmation = "short" };
        dialog.SaveCommand.Execute(null);
        Assert.Equal("Use at least 8 characters.", dialog.Error);

        dialog.Password = "long-enough";
        dialog.Confirmation = "long-enougj";
        dialog.SaveCommand.Execute(null);
        Assert.Equal("The passwords do not match.", dialog.Error);
    }

    private sealed class PlainFile : IBackupFile
    {
        public async Task WriteAsync(string path, BackupContent content, string password, CancellationToken cancellationToken = default) =>
            await File.WriteAllTextAsync(path, password + "\n" + JsonSerializer.Serialize(content), cancellationToken);

        public async Task<BackupContent> ReadAsync(string path, string password, CancellationToken cancellationToken = default)
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken);
            var newline = text.IndexOf('\n');
            if (text[..newline] != password)
                throw new BackupPasswordException();
            return JsonSerializer.Deserialize<BackupContent>(text[(newline + 1)..])!;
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

    private sealed class NoSnippets : ISnippetRepository
    {
        private List<Snippet> _items = [];

        public Task<List<Snippet>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_items.ToList());

        public Task SaveAsync(IReadOnlyList<Snippet> snippets, CancellationToken cancellationToken = default)
        {
            _items = snippets.ToList();
            return Task.CompletedTask;
        }
    }
}
