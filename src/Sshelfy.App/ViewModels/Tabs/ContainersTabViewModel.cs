using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Containers;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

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
        Subtitle = "Containers";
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
        : $"{Containers.Count(c => c.IsRunning)} running, {Containers.Count(c => !c.IsRunning)} stopped  ·  {_engine}";

    partial void OnSelectedChanged(ContainerItemViewModel? value)
    {
        if (value is not null)
            _ = ShowLogs(value);
    }

    /// <summary>Connects (asking for credentials as usual) and loads the list.</summary>
    [RelayCommand]
    public async Task Refresh()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            if (_connection is not { IsConnected: true })
            {
                if (_connection is not null)
                    await _connection.DisposeAsync();
                _connection = null;
                var target = await _resolver.ResolveAsync(_host);
                if (target is null)
                {
                    Problem = Loc.T("Not connected.");
                    return;
                }
                _connection = await _connections.ConnectAsync(target);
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
                    : FirstLine(list.Error) ?? $"{_engine} ps failed with exit code {list.ExitCode}.";
                return;
            }

            var selected = Selected?.Name;
            Containers.Clear();
            foreach (var info in ContainerCommands.ParseList(list.Output))
                Containers.Add(new ContainerItemViewModel(info, this));
            Problem = Containers.Count == 0 ? Loc.F("No containers on this server ({0}).", _engine) : null;
            Selected = Containers.FirstOrDefault(c => c.Name == selected);
            OnPropertyChanged(nameof(StatusDetail));
        }
        catch (SshConnectionFailedException ex)
        {
            Problem = ex.Message;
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
        OutputTitle = Loc.F("Logs: {0} (last {1} lines)", c.Name, LogLines);
        var result = await _connection.RunCommandAsync(ContainerCommands.Logs(_engine, c.Name, LogLines));
        if (Selected == c || item == c)
            Output = result.Output.Length > 0 ? result.Output : "(no output)";
    }

    [RelayCommand]
    private Task CopyOutput() => Output.Length > 0 ? _clipboard.SetTextAsync(Output) : Task.CompletedTask;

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
        if (action != ContainerAction.Start && _host.IsProduction
            && !await _dialogs.ConfirmAsync($"{action} container", $"{_host.DisplayName} is a production host. {action} {c.Name}?", action.ToString(), isDestructive: true))
            return;

        IsBusy = true;
        try
        {
            var result = await _connection.RunCommandAsync(ContainerCommands.Run(_engine, action, c.Name));
            OutputTitle = $"{_engine} {verb} {c.Name}";
            Output = result.ExitCode == 0 ? $"{c.Name}: {verb} done." : (FirstLine(result.Error) ?? Loc.F("Exit code {0}", result.ExitCode));
        }
        finally
        {
            IsBusy = false;
        }
        await Refresh();
    }

    private static string? FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    public override async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
        _connection = null;
    }
}
