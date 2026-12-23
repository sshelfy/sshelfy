using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Import;
using Sshelfy.Core.Security;

namespace Sshelfy.App.ViewModels.Dialogs;

public sealed partial class ImportItemViewModel : ViewModelBase
{
    public ImportItemViewModel(ImportCandidate candidate)
    {
        Candidate = candidate;
        IsSelected = !candidate.AlreadyExists;
    }

    public ImportCandidate Candidate { get; }

    public string Alias => Candidate.Source.Alias;

    public string Endpoint
    {
        get
        {
            var s = Candidate.Source;
            var user = s.User is null ? string.Empty : s.User + "@";
            var port = s.Port == 22 ? string.Empty : ":" + s.Port;
            var endpoint = $"{user}{s.HostName}{port}";
            return s.ProxyJump is null ? endpoint : Loc.F("{0} via {1}", endpoint, s.ProxyJump);
        }
    }

    public string? KeyName => Candidate.KeyPath is { } path ? Path.GetFileName(path) : null;

    public bool CanImport => !Candidate.AlreadyExists;

    public bool AlreadyExists => Candidate.AlreadyExists;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record ImportGroupOption(Guid? Id, string Name, bool IsNew);

public sealed record ImportSourceOption(ImportSource Source, string Name);

/// <summary>Imports hosts (and keys) from ~/.ssh/config, PuTTY, WinSCP or MobaXterm.</summary>
public sealed partial class SshImportDialogViewModel : DialogViewModel<SshImportResult>
{
    private readonly SshConfigImporter _importer;
    private readonly IHostCatalog _catalog;
    private readonly IDialogService _dialogs;
    private readonly IVaultGate _vaultGate;
    private readonly string _configPath;
    private readonly IForeignSessionStore? _sessions;
    private readonly IFilePickerService? _files;
    private string? _mobaXtermIni;
    private string? _ansibleInventory;
    private readonly Dictionary<ImportSource, SshConfigParseResult> _cloud = [];
    private readonly Func<CloudProvider, string, CancellationToken, Task<SshConfigParseResult>> _fetchCloud;
    private readonly Func<HostProfile, CancellationToken, Task<SshConfigParseResult>>? _fetchProxmox;
    private HostProfile? _proxmoxLoadedFrom;

    private const long MaxInventorySize = 4 * 1024 * 1024;

    private static readonly Lazy<HttpClient> CloudHttp = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("sshelfy");
        return http;
    });

    public SshImportDialogViewModel(
        SshConfigImporter importer,
        IHostCatalog catalog,
        IDialogService dialogs,
        IVaultGate vaultGate,
        string configPath,
        IForeignSessionStore? sessions = null,
        IFilePickerService? files = null,
        Func<CloudProvider, string, CancellationToken, Task<SshConfigParseResult>>? fetchCloud = null,
        Func<HostProfile, CancellationToken, Task<SshConfigParseResult>>? fetchProxmox = null)
    {
        _fetchProxmox = fetchProxmox;
        _fetchCloud = fetchCloud ?? ((provider, token, ct) => CloudInventory.FetchAsync(provider, token, CloudHttp.Value, ct));
        _importer = importer;
        _catalog = catalog;
        _dialogs = dialogs;
        _vaultGate = vaultGate;
        _configPath = configPath;
        _sessions = sessions;
        _files = files;

        Sources = (sessions?.Available ?? [ImportSource.OpenSsh])
            .Concat([ImportSource.Ansible, ImportSource.Hetzner, ImportSource.DigitalOcean])
            .Concat(fetchProxmox is null ? [] : [ImportSource.Proxmox])
            .Select(s => new ImportSourceOption(s, s switch
            {
                ImportSource.PuTTY => "PuTTY",
                ImportSource.WinScp => "WinSCP",
                ImportSource.MobaXterm => "MobaXterm",
                ImportSource.Ansible => Loc.T("Ansible inventory"),
                ImportSource.Hetzner => Loc.T("Hetzner Cloud"),
                ImportSource.DigitalOcean => "DigitalOcean",
                ImportSource.Proxmox => "Proxmox VE",
                _ => Loc.T("SSH config"),
            }))
            .ToList();
        ProxmoxNodes = catalog.Hosts.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        SelectedProxmoxNode = ProxmoxNodes.FirstOrDefault(h => h.Name.Contains("pve", StringComparison.OrdinalIgnoreCase)
                                                               || h.Name.Contains("proxmox", StringComparison.OrdinalIgnoreCase))
                              ?? ProxmoxNodes.FirstOrDefault();
        SelectedSource = Sources[0];
    }

    public override string Title => Loc.T("Import hosts");

    public override double Width => 560;

    public IReadOnlyList<ImportSourceOption> Sources { get; }

    public bool HasSeveralSources => Sources.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseFile), nameof(NewGroupName), nameof(IsCloud), nameof(CloudHelp), nameof(IsProxmox))]
    public partial ImportSourceOption SelectedSource { get; set; }

    /// <summary>The source is a cloud API: the dialog asks for a token and loads on demand.</summary>
    public bool IsCloud => SelectedSource.Source is ImportSource.Hetzner or ImportSource.DigitalOcean;

    private CloudProvider Provider => SelectedSource.Source == ImportSource.Hetzner ? CloudProvider.Hetzner : CloudProvider.DigitalOcean;

    public string CloudHelp => IsCloud ? Loc.M(CloudInventory.TokenHelp(Provider)) + " " + Loc.T("The token is used once and not saved.") : string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadCloudCommand))]
    public partial string CloudToken { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadCloudCommand), nameof(LoadProxmoxCommand))]
    public partial bool IsFetching { get; private set; }

    /// <summary>The source is a Proxmox VE node: the dialog reads it over SSH through a saved host.</summary>
    public bool IsProxmox => SelectedSource.Source == ImportSource.Proxmox;

    /// <summary>Saved hosts the Proxmox node can be read through.</summary>
    public IReadOnlyList<HostProfile> ProxmoxNodes { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadProxmoxCommand))]
    public partial HostProfile? SelectedProxmoxNode { get; set; }

    /// <summary>
    /// Imported guests connect through the node (as a jump host), for guests on a network only the node reaches.
    /// Loading turns it on when the guests are outside the node's network; the user can still change it.
    /// </summary>
    [ObservableProperty]
    public partial bool ProxmoxThroughNode { get; set; }

    partial void OnProxmoxThroughNodeChanged(bool value)
    {
        if (IsProxmox)
            Load();
    }

    /// <summary>Why the last cloud request failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial string? CloudError { get; private set; }

    /// <summary>The file or registry key the hosts come from.</summary>
    [ObservableProperty]
    public partial string SourcePath { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool ConfigFound { get; private set; }

    public string EmptyText => (SelectedSource.Source, ConfigFound) switch
    {
        (ImportSource.OpenSsh, false) => Loc.T("No SSH config file was found."),
        (ImportSource.OpenSsh, true) => Loc.T("The config file has no concrete Host entries."),
        (ImportSource.MobaXterm, false) => Loc.T("MobaXterm.ini was not found. Choose it if MobaXterm runs portable."),
        (ImportSource.Ansible, false) => Loc.T("Choose an Ansible inventory file (INI or YAML)."),
        (ImportSource.Ansible, true) => Loc.T("The inventory has no hosts sshelfy can connect to."),
        (ImportSource.Hetzner or ImportSource.DigitalOcean, false) => CloudError ?? Loc.T("Paste an API token and choose Load."),
        (ImportSource.Hetzner or ImportSource.DigitalOcean, true) => Loc.T("The account has no servers."),
        (ImportSource.Proxmox, false) => CloudError ?? (ProxmoxNodes.Count == 0
            ? Loc.T("Save the Proxmox node as a host first, then import its guests here.")
            : Loc.T("Choose the saved host of a Proxmox node and choose Load.")),
        (ImportSource.Proxmox, true) => Loc.T("The node has no virtual machines or containers with an IP address."),
        _ => Loc.F("No SSH sessions from {0} were found.", SelectedSource.Name),
    };

    /// <summary>MobaXterm keeps its file next to a portable install, so the user can point at it.</summary>
    public bool CanChooseFile => SelectedSource.Source is ImportSource.MobaXterm or ImportSource.Ansible && _files is not null;

    public bool HasCandidates => Items.Count > 0;

    /// <summary>Only the file-based sources bring key files along; a cloud or Proxmox list has none.</summary>
    public bool ShowsKeyHint => HasCandidates && !IsCloud && !IsProxmox;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarnings), nameof(WarningsText))]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    public string WarningsText => string.Join("\n", Warnings);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKnownHosts), nameof(KnownHostsText))]
    public partial int KnownHostsEntries { get; private set; }

    public bool HasKnownHosts => KnownHostsEntries > 0;

    public string KnownHostsText => Loc.F("Also trust the {0} host key(s) from known_hosts", KnownHostsEntries);

    public ObservableCollection<ImportItemViewModel> Items { get; } = [];

    public ObservableCollection<ImportGroupOption> Groups { get; } = [];

    [ObservableProperty]
    public partial ImportGroupOption SelectedGroup { get; set; } = new(null, string.Empty, false);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool ImportKnownHosts { get; set; }

    /// <summary>The group a "new group" choice creates, named after the source.</summary>
    public string NewGroupName => SelectedSource.Source == ImportSource.OpenSsh ? Loc.T("SSH config") : SelectedSource.Name;

    public int SelectedCount => Items.Count(i => i.IsSelected && i.CanImport);

    public string ImportButtonText => SelectedCount switch
    {
        0 => ImportKnownHosts ? Loc.T("Import host keys") : Loc.T("Import"),
        1 => Loc.T("Import 1 host"),
        var n => Loc.F("Import {0} hosts", n),
    };

    partial void OnSelectedSourceChanged(ImportSourceOption value)
    {
        LoadProxmoxCommand.NotifyCanExecuteChanged();
        Load();
    }

    private void Load()
    {
        var source = SelectedSource.Source;
        SshConfigScan scan;
        if (source == ImportSource.Ansible)
        {
            var text = _ansibleInventory is null ? null : ReadInventory(_ansibleInventory);
            scan = _importer.ScanForeign(text is null ? new SshConfigParseResult([], []) : AnsibleInventory.Parse(text, _importer.HomeDirectory), sourceFound: text is not null);
            SourcePath = _ansibleInventory ?? string.Empty;
        }
        else if (IsCloud)
        {
            var loaded = _cloud.GetValueOrDefault(source);
            scan = _importer.ScanForeign(loaded ?? new SshConfigParseResult([], []), sourceFound: loaded is not null);
            SourcePath = loaded is null ? string.Empty : Loc.F("{0} servers in the account", loaded.Hosts.Count);
        }
        else if (IsProxmox)
        {
            var loaded = _cloud.GetValueOrDefault(source);
            if (loaded is not null && ProxmoxThroughNode && _proxmoxLoadedFrom is { } node)
                loaded = loaded with { Hosts = loaded.Hosts.Select(h => h with { ProxyJump = JumpSpec(node) }).ToList() };
            scan = _importer.ScanForeign(loaded ?? new SshConfigParseResult([], []), sourceFound: loaded is not null);
            SourcePath = loaded is null || _proxmoxLoadedFrom is null ? string.Empty : Loc.F("{0} guests on {1}", loaded.Hosts.Count, _proxmoxLoadedFrom.Name);
        }
        else if (source == ImportSource.OpenSsh || _sessions is null)
        {
            scan = _importer.Scan();
            SourcePath = _configPath;
        }
        else
        {
            _mobaXtermIni ??= source == ImportSource.MobaXterm ? _sessions.FindMobaXtermIni() : null;
            var text = source == ImportSource.MobaXterm && _mobaXtermIni is not null ? _sessions.ReadText(_mobaXtermIni) : null;
            scan = source switch
            {
                ImportSource.PuTTY => _importer.ScanForeign(ForeignSessions.FromPutty(_sessions.PuttySessions())),
                ImportSource.WinScp => _importer.ScanForeign(ForeignSessions.FromWinScp(_sessions.WinScpSessions())),
                _ => _importer.ScanForeign(text is null ? new SshConfigParseResult([], []) : ForeignSessions.FromMobaXterm(text), sourceFound: text is not null),
            };
            SourcePath = source == ImportSource.MobaXterm && _mobaXtermIni is not null ? _mobaXtermIni : _sessions.Describe(source);
        }

        ConfigFound = scan.ConfigFound;
        Warnings = [.. scan.Warnings.Select(w => Loc.M(w))];
        KnownHostsEntries = scan.KnownHostsEntries;
        ImportKnownHosts = scan.KnownHostsEntries > 0;

        Items.Clear();
        foreach (var candidate in scan.Candidates)
        {
            var item = new ImportItemViewModel(candidate);
            item.PropertyChanged += (_, _) => RefreshCounts();
            Items.Add(item);
        }

        Groups.Clear();
        Groups.Add(new ImportGroupOption(null, Loc.F("New group “{0}”", NewGroupName), true));
        Groups.Add(new ImportGroupOption(null, Loc.T("No group"), false));
        foreach (var group in _catalog.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            Groups.Add(new ImportGroupOption(group.Id, group.Name, false));
        SelectedGroup = Groups[0];

        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(ShowsKeyHint));
        OnPropertyChanged(nameof(EmptyText));
        RefreshCounts();
    }

    [RelayCommand]
    private async Task ChooseFile()
    {
        if (_files is null)
            return;
        var ansible = SelectedSource.Source == ImportSource.Ansible;
        var paths = await _files.OpenFilesAsync(ansible ? Loc.T("Choose an Ansible inventory") : Loc.T("Choose MobaXterm.ini"));
        if (paths.Count == 0)
            return;
        if (ansible)
            _ansibleInventory = paths[0];
        else
            _mobaXtermIni = paths[0];
        Load();
    }

    private static string? ReadInventory(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxInventorySize ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool CanLoadCloud => IsCloud && !IsFetching && !string.IsNullOrWhiteSpace(CloudToken);

    [RelayCommand(CanExecute = nameof(CanLoadCloud))]
    private async Task LoadCloud()
    {
        var source = SelectedSource.Source;
        IsFetching = true;
        CloudError = null;
        try
        {
            _cloud[source] = await _fetchCloud(Provider, CloudToken, CancellationToken.None);
            CloudToken = string.Empty;
        }
        catch (CloudInventoryException ex)
        {
            _cloud.Remove(source);
            CloudError = Loc.M(ex.Message);
        }
        catch (TaskCanceledException)
        {
            _cloud.Remove(source);
            CloudError = Loc.T("The API did not answer in time.");
        }
        finally
        {
            IsFetching = false;
        }
        if (SelectedSource.Source == source)
            Load();
    }

    /// <summary>"user@address:port", which the importer matches to the saved node host.</summary>
    private static string JumpSpec(HostProfile node) =>
        $"{(string.IsNullOrEmpty(node.Username) ? string.Empty : node.Username + "@")}{node.Address}:{node.Port}";

    /// <summary>The node's addresses, to compare with the guests'; empty when its name does not resolve.</summary>
    private static async Task<IReadOnlyList<System.Net.IPAddress>> NodeAddressesAsync(string address)
    {
        if (System.Net.IPAddress.TryParse(address, out var ip))
            return [ip];
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            return await System.Net.Dns.GetHostAddressesAsync(address, timeout.Token);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException)
        {
            return [];
        }
    }

    private bool CanLoadProxmox => IsProxmox && !IsFetching && SelectedProxmoxNode is not null && _fetchProxmox is not null;

    [RelayCommand(CanExecute = nameof(CanLoadProxmox))]
    private async Task LoadProxmox()
    {
        var node = SelectedProxmoxNode!;
        IsFetching = true;
        CloudError = null;
        try
        {
            var loaded = await _fetchProxmox!(node, CancellationToken.None);
            _cloud[ImportSource.Proxmox] = loaded;
            _proxmoxLoadedFrom = node;
            ProxmoxThroughNode = node.JumpHostId is not null
                                 || ProxmoxInventory.GuestsNeedNode(await NodeAddressesAsync(node.Address), loaded.Hosts.Select(h => h.HostName));
        }
        catch (CloudInventoryException ex)
        {
            _cloud.Remove(ImportSource.Proxmox);
            CloudError = Loc.M(ex.Message);
        }
        finally
        {
            IsFetching = false;
        }
        if (IsProxmox)
            Load();
    }

    [RelayCommand]
    private void SelectAll()
    {
        var select = Items.Any(i => i.CanImport && !i.IsSelected);
        foreach (var item in Items.Where(i => i.CanImport))
            item.IsSelected = select;
    }

    private bool CanImport => !IsBusy && (SelectedCount > 0 || ImportKnownHosts);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task Import()
    {
        var selected = Items.Where(i => i.IsSelected && i.CanImport).Select(i => i.Candidate).ToList();
        if (selected.Any(c => c.KeyPath is not null) && !await _vaultGate.EnsureUnlockedAsync(Loc.T("Imported keys are stored in the encrypted vault.")))
            return;

        IsBusy = true;
        try
        {
            Guid? groupId = SelectedGroup.Id;
            if (SelectedGroup.IsNew && selected.Count > 0)
            {
                var group = _catalog.Groups.FirstOrDefault(g => g.Name == NewGroupName && g.ParentId is null)
                            ?? new HostGroup { Name = NewGroupName };
                if (_catalog.Groups.All(g => g.Id != group.Id))
                    await _catalog.SaveGroupAsync(group);
                groupId = group.Id;
            }

            var result = await _importer.ImportAsync(selected, groupId, ImportKnownHosts, AskPassphraseAsync);
            Close(result);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or VaultLockedException)
        {
            Error = Loc.M(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<string?> AskPassphraseAsync(string path, SshKeyProblem problem)
    {
        var result = await _dialogs.ShowAsync(new CredentialPromptDialogViewModel(
            Path.GetFileName(path),
            canSave: false,
            problem == SshKeyProblem.WrongPassphrase ? Loc.T("The passphrase is incorrect.") : Loc.T("This key is encrypted."),
            label: Loc.F("Passphrase for {0}", Path.GetFileName(path)),
            confirmText: Loc.T("Unlock key")));
        return result?.Password;
    }

    partial void OnImportKnownHostsChanged(bool value) => RefreshCounts();

    private void RefreshCounts()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(ImportButtonText));
        ImportCommand.NotifyCanExecuteChanged();
    }
}
