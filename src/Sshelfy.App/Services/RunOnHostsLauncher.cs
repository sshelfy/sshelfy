using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Localization;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Import;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Services;

/// <summary>Opens a "run on hosts" tab with some hosts already ticked and, optionally, a command filled in.</summary>
public interface IRunOnHostsLauncher
{
    void Open(IEnumerable<HostProfile> preselected, string? command = null);
}

internal sealed class RunOnHostsLauncher(
    WorkspaceViewModel workspace,
    IHostCatalog catalog,
    IConnectionResolver resolver,
    ISshConnectionFactory connections,
    IDialogService dialogs,
    IClipboardService clipboard,
    Sshelfy.Core.Abstractions.IKnownHostsStore knownHosts) : IRunOnHostsLauncher
{
    public void Open(IEnumerable<HostProfile> preselected, string? command = null) =>
        workspace.Open(new RunOnHostsTabViewModel(catalog.Hosts, preselected.Select(h => h.Id), command, resolver, connections, dialogs, clipboard, knownHosts));
}

/// <summary>Reads the virtual machines and containers of a Proxmox VE node over SSH, for the import dialog.</summary>
public interface IProxmoxInventoryService
{
    /// <exception cref="CloudInventoryException">Not connected, or the node could not be read.</exception>
    Task<SshConfigParseResult> FetchAsync(HostProfile node, CancellationToken cancellationToken = default);
}

internal sealed class ProxmoxInventoryService(IConnectionResolver resolver, ISshConnectionFactory connections) : IProxmoxInventoryService
{
    public async Task<SshConfigParseResult> FetchAsync(HostProfile node, CancellationToken cancellationToken = default)
    {
        var target = await resolver.ResolveAsync(node, cancellationToken: cancellationToken)
                     ?? throw new CloudInventoryException(Loc.T("Not connected."));
        try
        {
            await using var connection = await connections.ConnectAsync(target, cancellationToken);
            return await ProxmoxInventory.FetchAsync(connection.RunCommandAsync, cancellationToken);
        }
        catch (SshConnectionFailedException ex)
        {
            throw new CloudInventoryException(ex.Message, ex);
        }
    }
}

/// <summary>Opens the containers tab of a host (one per host; an open one is brought to the front).</summary>
public interface IServicesLauncher
{
    Task OpenAsync(HostProfile host);
}

internal sealed class ServicesLauncher(
    WorkspaceViewModel workspace,
    IConnectionResolver resolver,
    ISshConnectionFactory connections,
    ISessionLauncher launcher,
    IDialogService dialogs,
    IClipboardService clipboard) : IServicesLauncher
{
    public async Task OpenAsync(HostProfile host)
    {
        if (workspace.Tabs.OfType<ServicesTabViewModel>().FirstOrDefault(t => t.Host.Id == host.Id) is { } open)
        {
            workspace.Activate(open);
            return;
        }

        var tab = new ServicesTabViewModel(host, resolver, connections, launcher, dialogs, clipboard);
        workspace.Open(tab);
        await tab.Refresh();
    }
}

public interface IContainersLauncher
{
    Task OpenAsync(HostProfile host);
}

internal sealed class ContainersLauncher(
    WorkspaceViewModel workspace,
    IConnectionResolver resolver,
    ISshConnectionFactory connections,
    ISessionLauncher launcher,
    IDialogService dialogs,
    IClipboardService clipboard) : IContainersLauncher
{
    public async Task OpenAsync(HostProfile host)
    {
        if (workspace.Tabs.OfType<ContainersTabViewModel>().FirstOrDefault(t => t.Host.Id == host.Id) is { } open)
        {
            workspace.Activate(open);
            return;
        }

        var tab = new ContainersTabViewModel(host, resolver, connections, launcher, dialogs, clipboard);
        workspace.Open(tab);
        await tab.Refresh();
    }
}
