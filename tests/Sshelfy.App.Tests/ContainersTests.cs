using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Tabs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed class ContainersTests
{
    private const string Ps = """
        {"ID":"a1","Image":"nginx:1.27","Names":"web","Ports":"0.0.0.0:80->80/tcp","State":"running","Status":"Up 3 days"}
        {"ID":"b2","Image":"postgres:16","Names":"db","Ports":"5432/tcp","State":"running","Status":"Up 3 days (healthy)"}
        {"ID":"c3","Image":"alpine:3.20","Names":"nightly-backup","Ports":"","State":"exited","Status":"Exited (0) 6 hours ago"}
        """;

    private static (ContainersTabViewModel Tab, FakeServer Server) Create(FakeServer? server = null, bool production = false)
    {
        server ??= new FakeServer();
        var host = new HostProfile { Name = "app-01", Address = "app.example", Username = "deploy", IsProduction = production };
        return (new ContainersTabViewModel(host, new DirectResolver(), server, null, new ScriptedDialogs(), new NoClipboard()), server);
    }

    [AvaloniaFact]
    public async Task Lists_containers_running_first()
    {
        var (tab, _) = Create();

        await tab.Refresh();

        Assert.Null(tab.Problem);
        Assert.Equal(["db", "web", "nightly-backup"], tab.Containers.Select(c => c.Name));
        Assert.Equal("2 running, 1 stopped  ·  docker", tab.StatusDetail);
    }

    [AvaloniaFact]
    public async Task Selecting_a_container_shows_its_logs()
    {
        var (tab, server) = Create();
        await tab.Refresh();

        tab.Selected = tab.Containers[1];
        await UiHelpers.SettleAsync();

        Assert.Contains("docker logs --tail 500 --timestamps 'web' 2>&1", server.Commands);
        Assert.Equal("log of 'web'", tab.Output);
    }

    [AvaloniaFact]
    public async Task Restart_runs_the_command_and_reloads()
    {
        var (tab, server) = Create();
        await tab.Refresh();
        tab.Selected = tab.Containers[0];

        Assert.False(tab.StartCommand.CanExecute(null));
        await tab.RestartCommand.ExecuteAsync(null);

        Assert.Contains("docker restart 'db'", server.Commands);
        Assert.Equal(2, server.Commands.Count(c => c.Contains(" ps -a ", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task A_failed_action_keeps_its_reason_on_screen()
    {
        var (tab, _) = Create(new FakeServer { StartError = "port is already allocated\n" });
        await tab.Refresh();
        tab.Selected = tab.Containers[2];

        await tab.StartCommand.ExecuteAsync(null);
        await UiHelpers.SettleAsync();

        Assert.Equal("port is already allocated", tab.Output);
        Assert.Equal("nightly-backup", tab.Selected?.Name);
    }

    [AvaloniaFact]
    public async Task Late_logs_of_another_container_are_dropped()
    {
        var slow = new TaskCompletionSource();
        var (tab, _) = Create(new FakeServer { LogsOfDb = slow.Task });
        await tab.Refresh();

        tab.Selected = tab.Containers[0]; // db
        tab.Selected = tab.Containers[1]; // web
        await UiHelpers.SettleAsync();
        slow.SetResult();
        await UiHelpers.SettleAsync();

        Assert.Equal("log of 'web'", tab.Output);
    }

    [AvaloniaFact]
    public async Task A_dropped_connection_is_explained()
    {
        var server = new FakeServer();
        var (tab, _) = Create(server);
        await tab.Refresh();
        server.Dropped = true;

        tab.Selected = tab.Containers[0];
        await UiHelpers.SettleAsync();

        Assert.Equal("Not connected", tab.Output);
    }

    [AvaloniaFact]
    public async Task Closing_the_tab_while_it_connects_drops_the_connection()
    {
        var server = new FakeServer { Connecting = new TaskCompletionSource() };
        var (tab, _) = Create(server);
        var loading = tab.Refresh();

        await tab.DisposeAsync();
        server.Connecting.SetResult();
        await loading;

        Assert.True(server.Disposed);
        Assert.Empty(server.Commands);
    }

    [AvaloniaFact]
    public async Task Explains_when_docker_is_missing_or_forbidden()
    {
        var (missing, _) = Create(new FakeServer { Engine = null });
        await missing.Refresh();
        Assert.Equal("Neither docker nor podman is installed on this server.", missing.Problem);

        var (forbidden, _) = Create(new FakeServer { Forbidden = true });
        await forbidden.Refresh();
        Assert.StartsWith("Your user may not use docker", forbidden.Problem);
    }

    [AvaloniaFact]
    public async Task View_renders_the_list()
    {
        var (tab, _) = Create();
        var window = UiHelpers.Show(new ContainersTabView { DataContext = tab });
        await tab.Refresh();
        tab.Selected = tab.Containers[1];
        await UiHelpers.SettleAsync();

        var texts = window.FindAll<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("nightly-backup", texts);
        Assert.Contains("Logs: web (last 500 lines)", texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Logs_show_colors_instead_of_escape_codes()
    {
        var (tab, _) = Create(new FakeServer { Log = "2026-01-02T03:04:05.123Z \e[32mGET /health 200\e[39m\r\nplain" });
        var window = UiHelpers.Show(new ContainersTabView { DataContext = tab });
        await tab.Refresh();
        tab.Selected = tab.Containers[1];
        await UiHelpers.SettleAsync();

        var view = Assert.Single(window.FindAll<Sshelfy.App.Controls.LogView>());
        Assert.EndsWith("GET /health 200\nplain", view.Text);
        Assert.DoesNotContain('\e', view.Text);
        window.Close();
    }

    private sealed class FakeServer : ISshConnectionFactory, ISshConnection
    {
        public string? Engine { get; init; } = "docker";

        public bool Forbidden { get; init; }

        public string? StartError { get; init; }

        public string? Log { get; init; }

        public Task? LogsOfDb { get; init; }

        public TaskCompletionSource? Connecting { get; init; }

        public bool Dropped { get; set; }

        public bool Disposed { get; private set; }

        public List<string> Commands { get; } = [];

        public bool IsConnected => true;

        public string? CipherName => null;

        public event EventHandler<string?>? Disconnected { add { } remove { } }

        public async Task<ISshConnection> ConnectAsync(ConnectionTarget target, CancellationToken cancellationToken = default)
        {
            if (Connecting is not null)
                await Connecting.Task; // like a handshake that cannot be cancelled any more
            return this;
        }

        public Task<IShellChannel> OpenShellAsync(int columns, int rows, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IPortForward> StartForwardAsync(PortForwardRule rule, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<SshCommandResult> RunCommandAsync(string command, CancellationToken cancellationToken = default)
        {
            if (Dropped)
                throw new SshConnectionFailedException("Not connected");
            Commands.Add(command);
            if (LogsOfDb is not null && command.Contains(" logs ", StringComparison.Ordinal) && command.Contains("'db'", StringComparison.Ordinal))
                await LogsOfDb;
            if (StartError is not null && command.StartsWith("docker start ", StringComparison.Ordinal))
                return new SshCommandResult(1, "", StartError);
            SshCommandResult result =
                command.StartsWith("if command -v docker", StringComparison.Ordinal) ? (Engine is null ? new(127, "", "") : new(0, Engine + "\n", ""))
                : command.Contains(" ps -a ", StringComparison.Ordinal) ? (Forbidden
                    ? new(1, "", "permission denied while trying to connect to the Docker daemon socket at unix:///var/run/docker.sock")
                    : new(0, Ps, ""))
                : command.Contains(" logs ", StringComparison.Ordinal) ? new(0, Log ?? "log of " + command.Split(' ')[^2], "")
                : new(0, "", "");
            return result;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
