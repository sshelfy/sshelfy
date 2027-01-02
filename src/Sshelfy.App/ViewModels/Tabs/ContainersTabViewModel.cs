using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Containers;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Text;

namespace Sshelfy.App.ViewModels.Tabs;

public sealed class ContainerItemViewModel(ContainerInfo info, ContainersTabViewModel owner) : ViewModelBase
{
    public ContainerInfo Info { get; } = info;

    public ContainersTabViewModel Owner { get; } = owner;

    public string Name => Info.Name;

    public string Image => Info.Image;

    public string Status => Info.Status;

    public string Ports => Info.Ports;

    public bool IsRunning => Info.IsRunning;

    public bool IsStopped => !Info.IsRunning;
}

/// <summary>The containers on one server (docker or podman), with logs, a shell and start / stop / restart.</summary>
public sealed partial class ContainersTabViewModel : TabViewModel
{
    public const int LogLines = 500;

    private readonly HostProfile _host;
    private readonly IConnectionResolver _resolver;
    private readonly ISshConnectionFactory _connections;
    private readonly ISessionLauncher? _launcher;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private ISshConnection? _connection;
    private string _engine = "docker";
    private readonly CancellationTokenSource _closing = new();
    private int _outputRequest; // the latest log load or action; an older one that answers late is dropped
    private bool _keepOutput;

    public ContainersTabViewModel(HostProfile host, IConnectionResolver resolver, ISshConnectionFactory connections,
        ISessionLauncher? launcher, IDialogService dialogs, IClipboardService clipboard)
    {
        _host = host;
        _resolver = resolver;
        _connections = connections;
        _launcher = launcher;
        _dialogs = dialogs;
        _clipboard = clipboard;
        Title = host.DisplayName;
        Subtitle = Loc.T("Containers");
    }

    public override AppIcon Icon => AppIcon.Archive;

    public HostProfile Host => _host;

    public override bool IsProduction => _host.IsProduction;

    public override Sshelfy.Core.Settings.LabelColor? HostColor => _host.Color;

    public override bool IsConnected => _connection?.IsConnected == true;

    public ObservableCollection<ContainerItemViewModel> Containers { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowLogsCommand), nameof(OpenShellCommand), nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand))]
    public partial ContainerItemViewModel? Selected { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>Why the list is empty or could not be loaded; null when all is well.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial string Output { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string OutputTitle { get; private set; } = Loc.T("Logs");

    public string EngineName => _engine;

    public override string? StatusDetail => Containers.Count == 0 ? null
        : Loc.F("{0} running, {1} stopped", Containers.Count(c => c.IsRunning), Containers.Count(c => !c.IsRunning)) + "  ·  " + _engine;

    partial void OnSelectedChanged(ContainerItemViewModel? value)
    {
        if (value is not null && !_keepOutput)
            _ = ShowLogs(value);
    }

    /// <summary>Connects (asking for credentials as usual) and loads the list.</summary>
    [RelayCommand]
    public Task Refresh() => LoadAsync(keepOutput: false);

    /// <param name="keepOutput">Leave the output pane alone (it explains why an action failed) instead of loading logs.</param>
    private async Task LoadAsync(bool keepOutput)
    {
        if (IsBusy || _closing.IsCancellationRequested)
            return;
        IsBusy = true;
        try
        {
            if (_connection is not { IsConnected: true })
            {
                if (_connection is not null)
                    await _connection.DisposeAsync();
                _connection = null;
                var target = await _resolver.ResolveAsync(_host, cancellationToken: _closing.Token);
                if (target is null)
                {
                    Problem = Loc.T("Not connected.");
                    return;
                }
                var connection = await _connections.ConnectAsync(target, _closing.Token);
                if (_closing.IsCancellationRequested)
                {
                    await connection.DisposeAsync(); // the tab was closed meanwhile
                    return;
                }
                _connection = connection;
                OnPropertyChanged(nameof(IsConnected));

                var detect = await _connection.RunCommandAsync(ContainerCommands.DetectEngine);
                if (detect.ExitCode == ContainerCommands.NotInstalled)
                {
                    Problem = Loc.T("Neither docker nor podman is installed on this server.");
                    return;
                }
                _engine = detect.Output.Trim() == "podman" ? "podman" : "docker";
                OnPropertyChanged(nameof(EngineName));
            }

            var list = await _connection.RunCommandAsync(ContainerCommands.List(_engine));
            if (list.ExitCode != 0)
            {
                Problem = ContainerCommands.IsPermissionProblem(list.Error)
                    ? Loc.F("Your user may not use {0} on this server. Add it to the docker group (sudo usermod -aG docker $USER) and log in again.", _engine)
                    : FirstLine(list.Error) ?? Loc.F("{0} ps failed with exit code {1}.", _engine, list.ExitCode);
                return;
            }

            var selected = Selected?.Name;
            Containers.Clear();
            foreach (var info in ContainerCommands.ParseList(list.Output))
                Containers.Add(new ContainerItemViewModel(info, this));
            Problem = Containers.Count == 0 ? Loc.F("No containers on this server ({0}).", _engine) : null;
            _keepOutput = keepOutput;
            Selected = Containers.FirstOrDefault(c => c.Name == selected);
            _keepOutput = false;
            OnPropertyChanged(nameof(StatusDetail));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            Problem = Loc.M(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool HasSelection => Selected is not null;

    private bool CanStart => Selected is { IsRunning: false };

    private bool CanStop => Selected is { IsRunning: true };

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ShowLogs(ContainerItemViewModel? item)
    {
        if ((item ?? Selected) is not { } c || _connection is null)
            return;
        var request = ++_outputRequest;
        OutputTitle = Loc.F("Logs: {0} (last {1} lines)", c.Name, LogLines);
        var text = await RunAsync(ContainerCommands.Logs(_engine, c.Name, LogLines)) is var (result, error) && result is not null
            ? result.Output.Length > 0 ? ContainerCommands.ShortenTimes(result.Output, DateTimeOffset.Now) : Loc.T("(no output)")
            : error;
        if (request == _outputRequest)
            Output = text ?? string.Empty;
    }

    /// <summary>Runs a command; a dropped connection comes back as a message instead of an exception.</summary>
    private async Task<(SshCommandResult? Result, string? Error)> RunAsync(string command)
    {
        try
        {
            return (await _connection!.RunCommandAsync(command), null);
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException or OperationCanceledException)
        {
            return (null, Loc.M(ex.Message));
        }
    }

    [RelayCommand]
    private Task CopyOutput() => Output.Length > 0 ? _clipboard.SetTextAsync(AnsiText.Strip(Output)) : Task.CompletedTask;

    /// <summary>Opens a terminal to the server that starts a shell inside the container.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task OpenShell(ContainerItemViewModel? item) =>
        (item ?? Selected) is { } c && _launcher is not null
            ? _launcher.ConnectAsync(_host with { StartupCommand = ContainerCommands.Shell(_engine, c.Name) })
            : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start(ContainerItemViewModel? item) => RunActionAsync(item, ContainerAction.Start);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop(ContainerItemViewModel? item) => RunActionAsync(item, ContainerAction.Stop);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Restart(ContainerItemViewModel? item) => RunActionAsync(item, ContainerAction.Restart);

    private async Task RunActionAsync(ContainerItemViewModel? item, ContainerAction action)
    {
        if ((item ?? Selected) is not { } c || _connection is null)
            return;

        var verb = action.ToString().ToLowerInvariant();
        if (action != ContainerAction.Start && _host.IsProduction)
        {
            var confirmed = action == ContainerAction.Stop
                ? await _dialogs.ConfirmAsync(Loc.T("Stop container"), Loc.F("{0} is a production host. Stop {1}?", _host.DisplayName, c.Name), Loc.T("Stop"), isDestructive: true)
                : await _dialogs.ConfirmAsync(Loc.T("Restart container"), Loc.F("{0} is a production host. Restart {1}?", _host.DisplayName, c.Name), Loc.T("Restart"), isDestructive: true);
            if (!confirmed)
                return;
        }

        IsBusy = true;
        var failed = true;
        try
        {
            var (result, error) = await RunAsync(ContainerCommands.Run(_engine, action, c.Name));
            failed = result is not { ExitCode: 0 };
            _outputRequest++;
            OutputTitle = $"{_engine} {verb} {c.Name}";
            Output = result is null ? error ?? string.Empty
                : failed ? FirstLine(result.Error) ?? Loc.F("Exit code {0}", result.ExitCode)
                : Loc.F("{0}: {1} done.", c.Name, verb);
        }
        finally
        {
            IsBusy = false;
        }
        await LoadAsync(keepOutput: failed);
    }

    private static string? FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    public override async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        if (_connection is not null)
            await _connection.DisposeAsync();
        _connection = null;
    }
}
