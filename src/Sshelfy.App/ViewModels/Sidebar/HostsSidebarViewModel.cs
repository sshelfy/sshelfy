using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Hosts;

namespace Sshelfy.App.ViewModels.Sidebar;

/// <summary>Host tree with folders, search and quick actions.</summary>
public sealed partial class HostsSidebarViewModel : SidebarSectionViewModel
{
    private readonly IHostCatalog _catalog;
    private readonly IDialogService _dialogs;
    private readonly IVaultGate _vaultGate;
    private readonly IFilePickerService _files;
    private readonly ISessionLauncher _launcher;
    private readonly StatusBarViewModel _status;
    private readonly Sshelfy.Core.Import.SshConfigImporter _importer;
    private readonly Sshelfy.Core.Import.ILocalSshFiles _sshFiles;
    private readonly Sshelfy.Core.Import.IForeignSessionStore? _foreignSessions;
    private readonly Sshelfy.Core.Ssh.ISshAgentClient _agent;

    public HostsSidebarViewModel(
        IHostCatalog catalog,
        IDialogService dialogs,
        IVaultGate vaultGate,
        IFilePickerService files,
        ISessionLauncher launcher,
        StatusBarViewModel status,
        Sshelfy.Core.Import.SshConfigImporter importer,
        Sshelfy.Core.Import.ILocalSshFiles sshFiles,
        Sshelfy.Core.Ssh.ISshAgentClient agent,
        IKeyService keys,
        PreConnectGate? preConnect = null,
        Sshelfy.Core.Import.IForeignSessionStore? foreignSessions = null,
        IRunOnHostsLauncher? runOnHosts = null,
        IContainersLauncher? containers = null,
        IProxmoxInventoryService? proxmox = null,
        IServicesLauncher? services = null)
    {
        _services = services;
        _proxmox = proxmox;
        _containers = containers;
        _runOnHosts = runOnHosts;
        _foreignSessions = foreignSessions;
        _keys = keys;
        _preConnect = preConnect;
        _agent = agent;
        _importer = importer;
        _sshFiles = sshFiles;
        _catalog = catalog;
        _dialogs = dialogs;
        _vaultGate = vaultGate;
        _files = files;
        _launcher = launcher;
        _status = status;

        _catalog.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public override string Title => Loc.T("Hosts");

    public override AppIcon Icon => AppIcon.Server;

    public ObservableCollection<HostTreeNodeViewModel> Nodes { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSelectedCommand))]
    public partial HostTreeNodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    public partial bool IsCatalogEmpty { get; private set; }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasNoResults => !IsCatalogEmpty && IsSearching && Nodes.Count == 0;

    /// <summary>Search text that looks like user@host can be connected to directly.</summary>
    public bool CanQuickConnectFromSearch => QuickConnectParser.TryParse(SearchText, out _, out _, out _);

    partial void OnSearchTextChanged(string value)
    {
        Rebuild();
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(CanQuickConnectFromSearch));
    }

    internal void OnGroupExpansionChanged(GroupNodeViewModel node, bool isExpanded)
    {
        if (!IsSearching)
            _ = _catalog.SetGroupExpandedAsync(node.Id, isExpanded);
    }

    [RelayCommand]
    private async Task NewHost(HostTreeNodeViewModel? context)
    {
        var groupId = (context ?? SelectedNode) switch
        {
            GroupNodeViewModel g => g.Id,
            HostNodeViewModel h => h.Host.GroupId,
            _ => null,
        };

        var saved = await _dialogs.ShowAsync(new HostEditorDialogViewModel(_catalog, _dialogs, _vaultGate, _files, _agent, null, groupId, false, _keys));
        if (saved is not null)
        {
            _preConnect?.Approve(saved);
            Select(saved.Id);
            _status.Set(Loc.F("Saved {0}", saved.DisplayName));
        }
    }

    [RelayCommand]
    private async Task NewGroup(HostTreeNodeViewModel? context)
    {
        Guid? parentId = context is GroupNodeViewModel g ? g.Id : null;
        var name = await _dialogs.PromptAsync(parentId is null ? Loc.T("New group") : Loc.T("New subgroup"), Loc.T("Name"), confirmText: Loc.T("Create"));
        if (name is null)
            return;

        var group = new HostGroup { Name = name, ParentId = parentId };
        await _catalog.SaveGroupAsync(group);
        Select(group.Id);
    }

    [RelayCommand]
    private async Task Edit(HostTreeNodeViewModel? node)
    {
        switch (node ?? SelectedNode)
        {
            case HostNodeViewModel h:
                var hasPassword = await _catalog.HasSavedPasswordAsync(h.Host.Id);
                var saved = await _dialogs.ShowAsync(
                    new HostEditorDialogViewModel(_catalog, _dialogs, _vaultGate, _files, _agent, h.Host, h.Host.GroupId, hasPassword, _keys));
                if (saved is not null)
                {
                    // A command the user changed is theirs; an unchanged one (maybe imported) still asks before its first run.
                    if (saved.PreConnectCommand != h.Host.PreConnectCommand)
                        _preConnect?.Approve(saved);
                    Select(saved.Id);
                }
                break;

            case GroupNodeViewModel g:
                var name = await _dialogs.PromptAsync(Loc.T("Rename group"), Loc.T("Name"), g.Name, Loc.T("Rename"));
                if (name is not null && name != g.Name)
                    await _catalog.SaveGroupAsync(g.Group with { Name = name });
                break;
        }
    }

    [RelayCommand]
    private async Task Duplicate(HostTreeNodeViewModel? node)
    {
        if ((node ?? SelectedNode) is not HostNodeViewModel h)
            return;

        // Secrets are not copied: the copy asks for its own password.
        var copy = h.Host with
        {
            Id = Guid.NewGuid(),
            Name = Loc.F("{0} copy", h.Host.DisplayName),
            CreatedAt = DateTimeOffset.UtcNow,
            LastConnectedAt = null,
        };
        await _catalog.SaveHostAsync(copy);
        Select(copy.Id);
    }

    [RelayCommand]
    private async Task Delete(HostTreeNodeViewModel? node)
    {
        switch (node ?? SelectedNode)
        {
            case HostNodeViewModel h:
                if (await _dialogs.ConfirmAsync(Loc.T("Delete host"), Loc.F("Delete \"{0}\" and its saved password? This cannot be undone.", h.Name), Loc.T("Delete"), true))
                {
                    await _catalog.DeleteHostAsync(h.Id);
                    _status.Set(Loc.F("Deleted {0}", h.Name));
                }

                break;

            case GroupNodeViewModel g:
                var message = g.HostCount == 0
                    ? Loc.F("Delete the group \"{0}\"?", g.Name)
                    : Loc.F("Delete the group \"{0}\"? Its {1} host(s) will move to the parent group.", g.Name, g.HostCount);
                if (await _dialogs.ConfirmAsync(Loc.T("Delete group"), message, Loc.T("Delete"), true))
                    await _catalog.DeleteGroupAsync(g.Id);
                break;
        }
    }

    [RelayCommand]
    private Task Connect(HostTreeNodeViewModel? node) =>
        (node ?? SelectedNode) is HostNodeViewModel h ? _launcher.ConnectAsync(h.Host) : Task.CompletedTask;

    /// <summary>Terminal and SFTP side by side in one tab.</summary>
    [RelayCommand]
    private Task ConnectWithFiles(HostTreeNodeViewModel? node) =>
        (node ?? SelectedNode) is HostNodeViewModel h ? _launcher.ConnectWithFilesAsync(h.Host) : Task.CompletedTask;

    private readonly IKeyService _keys;
    private readonly PreConnectGate? _preConnect;

    /// <summary>Puts a key's public half on the host so it can log in without a password.</summary>
    [RelayCommand]
    private Task InstallKey(HostTreeNodeViewModel? node) =>
        (node ?? SelectedNode) is HostNodeViewModel h ? _keys.InstallOnHostAsync(h.Host) : Task.CompletedTask;

    private readonly IRunOnHostsLauncher? _runOnHosts;
    private readonly IContainersLauncher? _containers;
    private readonly IProxmoxInventoryService? _proxmox;
    private readonly IServicesLauncher? _services;

    [RelayCommand]
    private Task OpenServices(HostTreeNodeViewModel? node) =>
        _services is not null && (node ?? SelectedNode) is HostNodeViewModel h ? _services.OpenAsync(h.Host) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenContainers(HostTreeNodeViewModel? node) =>
        _containers is not null && (node ?? SelectedNode) is HostNodeViewModel h ? _containers.OpenAsync(h.Host) : Task.CompletedTask;

    /// <summary>Opens a "run on hosts" tab with the host, or every host of the group, ticked.</summary>
    [RelayCommand]
    private void RunOnHosts(HostTreeNodeViewModel? node)
    {
        if (_runOnHosts is null || (node ?? SelectedNode) is not { } n)
            return;
        _runOnHosts.Open(HostsUnder(n).Select(h => h.Host));
    }

    private static IEnumerable<HostNodeViewModel> HostsUnder(HostTreeNodeViewModel node) => node switch
    {
        HostNodeViewModel h => [h],
        GroupNodeViewModel g => g.Children.SelectMany(HostsUnder),
        _ => [],
    };

    [RelayCommand]
    private Task OpenSftp(HostTreeNodeViewModel? node) =>
        (node ?? SelectedNode) is HostNodeViewModel h ? _launcher.OpenSftpAsync(h.Host) : Task.CompletedTask;

    private bool CanConnectSelected => SelectedNode is HostNodeViewModel;

    [RelayCommand(CanExecute = nameof(CanConnectSelected))]
    private Task ConnectSelected() => Connect(SelectedNode);

    /// <summary>Enter in the search box: quick connect if it looks like user@host, else connect to the first match.</summary>
    [RelayCommand]
    private async Task SubmitSearch()
    {
        if (CanQuickConnectFromSearch)
        {
            await _launcher.QuickConnectAsync(SearchText);
            return;
        }

        if (FirstHost(Nodes) is { } first)
            await _launcher.ConnectAsync(first.Host);
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private async Task ImportSshConfig()
    {
        var result = await _dialogs.ShowAsync(new SshImportDialogViewModel(_importer, _catalog, _dialogs, _vaultGate, _sshFiles.ConfigPath, _foreignSessions, _files,
            fetchProxmox: _proxmox is null ? null : _proxmox.FetchAsync));
        if (result is null)
            return;

        var parts = new List<string> { result.HostsImported == 1 ? Loc.T("1 host") : Loc.F("{0} hosts", result.HostsImported) };
        if (result.KeysImported > 0)
            parts.Add(result.KeysImported == 1 ? Loc.T("1 key") : Loc.F("{0} keys", result.KeysImported));
        if (result.KnownHostsAdded > 0)
            parts.Add(Loc.F("{0} host keys", result.KnownHostsAdded));
        _status.Set(Loc.F("Imported {0}", string.Join(", ", parts)), StatusLevel.Ok);

        if (result.Warnings.Count > 0)
            await _dialogs.ConfirmAsync(Loc.T("Imported with notes"), string.Join("\n\n", result.Warnings.Select(w => Loc.M(w))), "OK");
    }

    private void Select(Guid id)
    {
        SelectedNode = Find(Nodes, id);
    }

    private void Rebuild()
    {
        var selectedId = SelectedNode?.Id;
        var filter = SearchText.Trim();
        var searching = filter.Length > 0;

        Nodes.Clear();
        foreach (var node in BuildLevel(null, filter, searching))
            Nodes.Add(node);

        IsCatalogEmpty = _catalog.Hosts.Count == 0 && _catalog.Groups.Count == 0;
        OnPropertyChanged(nameof(HasNoResults));

        if (selectedId is { } id)
            SelectedNode = Find(Nodes, id);
    }

    private IEnumerable<HostTreeNodeViewModel> BuildLevel(Guid? parentId, string filter, bool searching)
    {
        var comparer = StringComparer.CurrentCultureIgnoreCase;

        foreach (var group in _catalog.Groups.Where(g => g.ParentId == parentId).OrderBy(g => g.Name, comparer))
        {
            var node = new GroupNodeViewModel(this, group, searching || group.IsExpanded);
            foreach (var child in BuildLevel(group.Id, filter, searching))
                node.Children.Add(child);

            var groupMatches = searching && group.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
            if (!searching || groupMatches || node.Children.Count > 0)
            {
                if (groupMatches && node.Children.Count == 0)
                {
                    // Show the full content of a group whose name matches.
                    foreach (var child in BuildLevel(group.Id, string.Empty, false))
                        node.Children.Add(child);
                }

                yield return node;
            }
        }

        foreach (var host in _catalog.Hosts.Where(h => h.GroupId == parentId).OrderBy(h => h.DisplayName, comparer))
        {
            if (searching && !Matches(host, filter))
                continue;

            var keyName = host.KeyId is { } keyId ? _catalog.FindKey(keyId)?.Name : null;
            var jumpName = host.JumpHostId is { } jumpId ? _catalog.FindHost(jumpId)?.DisplayName : null;
            yield return new HostNodeViewModel(this, host, keyName, jumpName);
        }
    }

    private static bool Matches(HostProfile host, string filter) =>
        host.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || host.Address.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || host.Username.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || (host.Notes?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false)
        || host.Tags.Any(t => t.Contains(filter, StringComparison.CurrentCultureIgnoreCase));

    private static HostTreeNodeViewModel? Find(IEnumerable<HostTreeNodeViewModel> nodes, Guid id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id)
                return node;
            if (Find(node.Children, id) is { } found)
                return found;
        }

        return null;
    }

    private static HostNodeViewModel? FirstHost(IEnumerable<HostTreeNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node is HostNodeViewModel h)
                return h;
            if (FirstHost(node.Children) is { } nested)
                return nested;
        }

        return null;
    }
}
