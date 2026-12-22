using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Abstractions;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.ViewModels.Sidebar;

public sealed class KeyItemViewModel(SshKeyProfile key, int hostCount, KeysSidebarViewModel owner) : ViewModelBase
{
    public SshKeyProfile Key { get; } = key;

    public KeysSidebarViewModel Owner { get; } = owner;

    public string Name => Key.Name;

    public string Detail
    {
        get
        {
            var algorithm = Key.Algorithm.Replace("ssh-", string.Empty, StringComparison.Ordinal);
            var used = hostCount switch { 0 => Loc.T("not used"), 1 => Loc.T("1 host"), _ => Loc.F("{0} hosts", hostCount) };
            return $"{algorithm}  ·  {used}";
        }
    }

    public string Fingerprint => Key.Fingerprint;

    public bool HasPassphrase => Key.HasPassphrase;

    public bool HasCertificate => Key.Certificate is not null;
}

public sealed class KnownHostItemViewModel(KnownHost knownHost, KeysSidebarViewModel owner) : ViewModelBase
{
    public KnownHost KnownHost { get; } = knownHost;

    public KeysSidebarViewModel Owner { get; } = owner;

    public string Endpoint => KnownHost.Port == 22 ? KnownHost.Host : $"{KnownHost.Host}:{KnownHost.Port}";

    public string Detail => $"{KnownHost.Algorithm.Replace("ssh-", string.Empty, StringComparison.Ordinal)}  ·  {KnownHost.Fingerprint}";
}

/// <summary>Keys stored in the vault and the server keys sshelfy trusts.</summary>
public sealed partial class KeysSidebarViewModel : SidebarSectionViewModel
{
    private readonly IHostCatalog _catalog;
    private readonly IKnownHostsStore _knownHosts;
    private readonly IKeyService _keys;
    private readonly IDialogService _dialogs;
    private readonly StatusBarViewModel _status;
    private List<KnownHost> _allKnownHosts = [];

    public KeysSidebarViewModel(IHostCatalog catalog, IKnownHostsStore knownHosts, IKeyService keys, IDialogService dialogs, StatusBarViewModel status)
    {
        _catalog = catalog;
        _knownHosts = knownHosts;
        _keys = keys;
        _dialogs = dialogs;
        _status = status;

        _catalog.Changed += (_, _) => RebuildKeys();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsSelected) && IsSelected)
                _ = Refresh();
        };
        RebuildKeys();
    }

    public override string Title => Loc.T("Keys");

    public override AppIcon Icon => AppIcon.KeyRound;

    public ObservableCollection<KeyItemViewModel> Keys { get; } = [];

    public ObservableCollection<KnownHostItemViewModel> KnownHosts { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial KeyItemViewModel? SelectedKey { get; set; }

    [ObservableProperty]
    public partial KnownHostItemViewModel? SelectedKnownHost { get; set; }

    public bool HasNoKeys => Keys.Count == 0;

    public bool HasNoKnownHosts => KnownHosts.Count == 0;

    public string KnownHostsHeader => _allKnownHosts.Count == 0 ? Loc.T("Known hosts") : Loc.F("Known hosts ({0})", _allKnownHosts.Count);

    partial void OnSearchTextChanged(string value)
    {
        RebuildKeys();
        RebuildKnownHosts();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private async Task Refresh()
    {
        _allKnownHosts = (await _knownHosts.ListAsync()).OrderBy(k => k.Host, StringComparer.OrdinalIgnoreCase).ThenBy(k => k.Port).ToList();
        RebuildKnownHosts();
    }

    [RelayCommand]
    private Task Generate() => _keys.GenerateAsync();

    [RelayCommand]
    private Task Import() => _keys.ImportAsync();

    [RelayCommand]
    private Task CopyPublicKey(KeyItemViewModel? item) =>
        (item ?? SelectedKey) is { } k ? _keys.CopyPublicKeyAsync(k.Key) : Task.CompletedTask;

    [RelayCommand]
    private Task ExportPublicKey(KeyItemViewModel? item) =>
        (item ?? SelectedKey) is { } k ? _keys.ExportPublicKeyAsync(k.Key) : Task.CompletedTask;

    [RelayCommand]
    private Task ExportPrivateKey(KeyItemViewModel? item) =>
        (item ?? SelectedKey) is { } k ? _keys.ExportPrivateKeyAsync(k.Key) : Task.CompletedTask;

    [RelayCommand]
    private Task DeleteKey(KeyItemViewModel? item) =>
        (item ?? SelectedKey) is { } k ? _keys.DeleteAsync(k.Key) : Task.CompletedTask;

    [RelayCommand]
    private async Task ForgetKnownHost(KnownHostItemViewModel? item)
    {
        if ((item ?? SelectedKnownHost) is not { } h)
            return;
        if (!await _dialogs.ConfirmAsync(Loc.T("Forget host key"),
                Loc.F("Forget the {0} key of {1}? The next connection will ask you to check the server's key again.", h.KnownHost.Algorithm, h.Endpoint),
                Loc.T("Forget"), isDestructive: true))
            return;

        await _knownHosts.RemoveAsync(h.KnownHost);
        _status.Set(Loc.F("Forgot the host key of {0}", h.Endpoint));
        await Refresh();
    }

    private bool MatchesSearch(params string[] fields) =>
        SearchText.Trim() is not { Length: > 0 } q || fields.Any(f => f.Contains(q, StringComparison.OrdinalIgnoreCase));

    private void RebuildKeys()
    {
        var selected = SelectedKey?.Key.Id;
        Keys.Clear();
        foreach (var key in _catalog.Keys.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (MatchesSearch(key.Name, key.Algorithm, key.Fingerprint))
                Keys.Add(new KeyItemViewModel(key, _catalog.Hosts.Count(h => h.KeyId == key.Id), this));
        }
        SelectedKey = Keys.FirstOrDefault(k => k.Key.Id == selected);
        OnPropertyChanged(nameof(HasNoKeys));
    }

    private void RebuildKnownHosts()
    {
        KnownHosts.Clear();
        foreach (var known in _allKnownHosts)
        {
            if (MatchesSearch(known.Host, known.Algorithm, known.Fingerprint))
                KnownHosts.Add(new KnownHostItemViewModel(known, this));
        }
        OnPropertyChanged(nameof(HasNoKnownHosts));
        OnPropertyChanged(nameof(KnownHostsHeader));
    }
}
