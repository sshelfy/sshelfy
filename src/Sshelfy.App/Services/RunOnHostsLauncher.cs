using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Hosts;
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

/// <summary>Opens the containers tab of a host (one per host; an open one is brought to the front).</summary>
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
