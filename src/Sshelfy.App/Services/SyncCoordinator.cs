using Sshelfy.App.Localization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Sshelfy.App.ViewModels;
using Sshelfy.Core.Backup;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Services;
using Sshelfy.Core.Snippets;
using Sshelfy.Core.Sync;

namespace Sshelfy.App.Services;

/// <summary>
/// Runs <see cref="SyncService"/> when it makes sense: when the vault is unlocked, a few seconds after hosts or
/// snippets change, when another device rewrites the sync file, and every few minutes.
/// </summary>
public sealed partial class SyncCoordinator : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Period = TimeSpan.FromMinutes(5);

    private readonly SyncService _sync;
    private readonly ISettingsService _settings;
    private readonly ISecretVault _vault;
    private readonly StatusBarViewModel _status;
    private readonly ILogger<SyncCoordinator>? _logger;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _periodic;
    private FileSystemWatcher? _watcher;
    private string? _watched;

    public SyncCoordinator(SyncService sync, ISettingsService settings, ISecretVault vault, IHostCatalog catalog, ISnippetLibrary snippets,
        StatusBarViewModel status, ILogger<SyncCoordinator>? logger = null)
    {
        _sync = sync;
        _settings = settings;
        _vault = vault;
        _status = status;
        _logger = logger;
        _debounce = new DispatcherTimer { Interval = Debounce };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = SyncNowAsync(quiet: true);
        };
        _periodic = new DispatcherTimer { Interval = Period };
        _periodic.Tick += (_, _) => _ = SyncNowAsync(quiet: true);

        catalog.Changed += (_, _) => Schedule();
        snippets.Changed += (_, _) => Schedule();
        _vault.StateChanged += (_, _) =>
        {
            if (_vault.State == VaultState.Unlocked)
                Schedule();
        };
        _settings.Changed += (_, _) =>
        {
            Watch();
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(Folder));
            OnPropertyChanged(nameof(LastSyncedText));
        };
    }

    public bool IsEnabled => _settings.Current.SyncFolder is not null;

    public string? Folder => _settings.Current.SyncFolder;

    [ObservableProperty]
    public partial bool IsSyncing { get; private set; }

    /// <summary>The last problem, shown in Settings until a sync succeeds.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public string LastSyncedText => _settings.Current.LastSyncedAt is { } at
        ? Loc.F("Last synced {0:yyyy-MM-dd HH:mm}", at.ToLocalTime())
        : Loc.T("Not synced yet");

    public void Start()
    {
        _periodic.Start();
        Watch();
        Schedule();
    }

    /// <summary>Turns sync on with a folder and the password every device uses for the file, then syncs.</summary>
    public async Task<bool> EnableAsync(string folder, string password)
    {
        await _vault.SetAsync(SecretKeys.SyncPassword, password);
        _settings.Update(s => s with { SyncFolder = folder, LastSyncedAt = null });
        if (await SyncNowAsync(quiet: false))
            return true;
        if (Problem is not null)
            await DisableAsync(keepProblem: true);
        return false;
    }

    public async Task DisableAsync(bool keepProblem = false)
    {
        _settings.Update(s => s with { SyncFolder = null, LastSyncedAt = null });
        if (_vault.State == VaultState.Unlocked)
            await _vault.SetAsync(SecretKeys.SyncPassword, null);
        if (!keepProblem)
            Problem = null;
    }

    private void Schedule()
    {
        if (!IsEnabled || _sync.IsApplying)
            return;
        _debounce.Stop();
        _debounce.Start();
    }

    /// <returns>True when the sync ran and succeeded.</returns>
    public async Task<bool> SyncNowAsync(bool quiet = false)
    {
        if (_settings.Current.SyncFolder is not { } folder || IsSyncing)
            return false;
        if (_vault.State != VaultState.Unlocked)
        {
            if (!quiet)
                Problem = Loc.T("Unlock the vault to sync.");
            return false;
        }

        IsSyncing = true;
        try
        {
            var password = await _vault.GetAsync(SecretKeys.SyncPassword);
            if (password is null)
            {
                Problem = Loc.T("The sync password is missing. Turn sync off and on again.");
                return false;
            }

            var result = await _sync.SyncAsync(folder, password);
            Problem = null;
            _settings.Update(s => s with { LastSyncedAt = DateTimeOffset.UtcNow });
            if (result.Pulled > 0 || result.Conflicts > 0 || !quiet)
            {
                var text = result.NothingChanged ? Loc.T("Sync: up to date")
                    : Loc.F("Sync: {0} received, {1} sent", result.Pulled, result.Pushed)
                      + (result.Conflicts > 0 ? Loc.F(", {0} changed on both devices (kept this device’s version)", result.Conflicts) : string.Empty);
                _status.Set(text, StatusLevel.Ok);
            }
            return true;
        }
        catch (BackupPasswordException)
        {
            Problem = Loc.T("The sync password does not open the sync file in this folder.");
        }
        catch (BackupFormatException ex)
        {
            Problem = Loc.M(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = Loc.F("Could not use the sync folder: {0}", Loc.M(ex.Message));
        }
        catch (VaultLockedException)
        {
            Problem = Loc.T("Unlock the vault to sync.");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Sync failed");
            Problem = Loc.F("Sync failed: {0}", Loc.M(ex.Message));
        }
        finally
        {
            IsSyncing = false;
            OnPropertyChanged(nameof(LastSyncedText));
        }

        if (!quiet && Problem is not null)
            _status.Set(Problem, StatusLevel.Error);
        return false;
    }

    /// <summary>Another device (or the cloud client) rewrote the file: sync soon.</summary>
    private void Watch()
    {
        var folder = _settings.Current.SyncFolder;
        if (folder == _watched)
            return;
        _watcher?.Dispose();
        _watcher = null;
        _watched = folder;
        if (folder is null || !Directory.Exists(folder))
            return;

        try
        {
            _watcher = new FileSystemWatcher(folder, SyncService.FileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            void Changed(object? sender, FileSystemEventArgs e) => Dispatcher.UIThread.Post(() =>
            {
                if (!IsSyncing)
                    Schedule();
            });
            _watcher.Changed += Changed;
            _watcher.Created += Changed;
            _watcher.Renamed += (s, e) => Changed(s, e);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
            _logger?.LogWarning(ex, "Cannot watch the sync folder");
        }
    }
}
