using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Tabs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed class RunOnHostsTests
{
    private static readonly HostProfile Web = new() { Name = "web", Address = "web.example", Username = "deploy" };
    private static readonly HostProfile Db = new() { Name = "db", Address = "db.example", Username = "deploy" };
    private static readonly HostProfile Down = new() { Name = "down", Address = "down.example", Username = "deploy" };
    private static readonly HostProfile Prod = new() { Name = "prod", Address = "prod.example", Username = "deploy", IsProduction = true };

    private static RunOnHostsTabViewModel Create(ScriptedConnections connections, ScriptedDialogs? dialogs = null, params HostProfile[] ticked) =>
        new([Web, Db, Down, Prod], ticked.Select(h => h.Id), "uptime", new DirectResolver(), connections, dialogs ?? new ScriptedDialogs(), new NoClipboard());

    [AvaloniaFact]
    public async Task Runs_on_ticked_hosts_and_reports_each_result()
    {
        var connections = new ScriptedConnections();
        var tab = Create(connections, null, Web, Db, Down);

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal(["db", "down", "web"], tab.Results.Select(r => r.Name));
        Assert.Equal(RunState.Failed, tab.Results[0].State);
        Assert.Equal("Exit 2", tab.Results[0].StateText);
        Assert.Contains("disk full", tab.Results[0].Output);
        Assert.Equal(RunState.Failed, tab.Results[1].State);
        Assert.Equal("Connection refused", tab.Results[1].Output);
        Assert.Equal(RunState.Succeeded, tab.Results[2].State);
        Assert.Equal("up 3 days", tab.Results[2].FirstLine);
        Assert.Equal("1 succeeded, 2 failed", tab.Summary);
        Assert.Equal(["uptime", "uptime"], connections.Commands);
    }

    [AvaloniaFact]
    public async Task Failed_hosts_can_be_ticked_again()
    {
        var tab = Create(new ScriptedConnections(), null, Web, Db, Down);
        await tab.RunCommand.ExecuteAsync(null);

        tab.SelectFailedCommand.Execute(null);

        Assert.Equal(["db", "down"], tab.All.Where(t => t.IsChecked).Select(t => t.Name).Order());
    }

    [AvaloniaFact]
    public async Task Production_hosts_need_a_confirmation()
    {
        var connections = new ScriptedConnections();
        var dialogs = new ScriptedDialogs { ConfirmResult = false };
        var tab = Create(connections, dialogs, Web, Prod);

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Empty(connections.Commands);
        Assert.Empty(tab.Results);
    }

    [AvaloniaFact]
    public async Task Cannot_run_without_hosts_or_command()
    {
        var tab = Create(new ScriptedConnections());
        Assert.False(tab.RunCommand.CanExecute(null));

        tab.All[0].IsChecked = true;
        Assert.True(tab.RunCommand.CanExecute(null));

        tab.Command = "  ";
        Assert.False(tab.RunCommand.CanExecute(null));
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task View_shows_the_results()
    {
        var tab = Create(new ScriptedConnections(), null, Web, Db);
        var window = UiHelpers.Show(new RunOnHostsTabView { DataContext = tab });
        await tab.RunCommand.ExecuteAsync(null);
        await UiHelpers.SettleAsync();

        var texts = window.FindAll<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("1 succeeded, 1 failed", texts);
        Assert.Contains("Exit 2", texts);
        window.Close();
    }

    private sealed class ScriptedConnections : ISshConnectionFactory
    {
        public List<string> Commands { get; } = [];

        public Task<ISshConnection> ConnectAsync(ConnectionTarget target, CancellationToken cancellationToken = default) =>
            target.Address == "down.example"
                ? throw new SshConnectionFailedException("Connection refused")
                : Task.FromResult<ISshConnection>(new Connection(target.Address, this));

        private sealed class Connection(string address, ScriptedConnections owner) : ISshConnection
        {
            public bool IsConnected => true;

            public string? CipherName => null;

            public event EventHandler<string?>? Disconnected { add { } remove { } }

            public Task<IShellChannel> OpenShellAsync(int columns, int rows, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<IPortForward> StartForwardAsync(PortForwardRule rule, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<SshCommandResult> RunCommandAsync(string command, CancellationToken cancellationToken = default)
            {
                owner.Commands.Add(command);
                return Task.FromResult(address == "db.example"
                    ? new SshCommandResult(2, string.Empty, "disk full\n")
                    : new SshCommandResult(0, "\n up 3 days\n", string.Empty));
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
