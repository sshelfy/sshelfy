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
    IClipboardService clipboard) : IRunOnHostsLauncher
{
    public void Open(IEnumerable<HostProfile> preselected, string? command = null) =>
        workspace.Open(new RunOnHostsTabViewModel(catalog.Hosts, preselected.Select(h => h.Id), command, resolver, connections, dialogs, clipboard));
}
