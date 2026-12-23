using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Sftp;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Systemd;

namespace Sshelfy.App.ViewModels.Tabs;

public sealed partial class ServiceItemViewModel(ServiceInfo info, DateTimeOffset now, ServicesTabViewModel owner) : ViewModelBase
{
    private DateTimeOffset _now = now;

    public ServicesTabViewModel Owner { get; } = owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFailed), nameof(IsWorking), nameof(IsIdle), nameof(CanStart), nameof(CanStop), nameof(Summary), nameof(StateText), nameof(FactsText))]
    public partial ServiceInfo Info { get; private set; } = info;

    public string Name => Info.Name;

    public string Description => Info.Description;

    public bool IsFailed => Info.IsFailed;

    public bool IsWorking => Info.State is ServiceState.Running or ServiceState.Starting or ServiceState.Stopping;

    public bool IsIdle => !IsFailed && !IsWorking;

    public bool CanStart => !Info.IsActive;

    public bool CanStop => Info.IsActive;

    /// <summary>The second line in the list.</summary>
    public string Summary => Info.State switch
    {
        ServiceState.Failed => Info.Since is { } since ? Loc.F("not working since {0}", When(since)) : Loc.T("not working"),
        ServiceState.Restarting => Loc.T("keeps crashing"),
        ServiceState.Running => (Info.Since is { } since ? Loc.F("running for {0}", Duration(_now - since)) : Loc.T("running"))
            + (Info.MemoryBytes is { } memory ? " · " + ByteSize.Format(memory) : string.Empty),
        ServiceState.Completed => Info.Since is { } since ? Loc.F("ran at {0}", When(since)) : Loc.T("has run"),
        ServiceState.Starting => Loc.T("starting"),
        ServiceState.Stopping => Loc.T("stopping"),
        _ => Loc.T("stopped"),
    };

    public string StateText => Info.State switch
    {
        ServiceState.Failed => Loc.T("Not working"),
        ServiceState.Restarting => Loc.T("Keeps crashing"),
        ServiceState.Running => Loc.T("Running"),
        ServiceState.Completed => Loc.T("Has run"),
        ServiceState.Starting => Loc.T("Starting"),
        ServiceState.Stopping => Loc.T("Stopping"),
        _ => Loc.T("Not running"),
    };

    /// <summary>What else is worth knowing, after <see cref="StateText"/>.</summary>
    public string FactsText
    {
        get
        {
            var facts = new List<string>();
            if (Info.IsFailed)
            {
                facts.Add(Info.Result switch
                {
                    "timeout" => Loc.T("it took too long to start or stop"),
                    "oom-kill" => Loc.T("the server ran out of memory"),
                    "watchdog" => Loc.T("it stopped responding"),
                    _ when Info.KilledBySignal => Loc.F("killed by signal {0}", Info.ExitStatus),
                    _ => Loc.F("exit code {0}", Info.ExitStatus),
                });
                if (Info.State == ServiceState.Failed && Info.Restarts > 0)
                    facts.Add(Loc.F("restarts before systemd gave up: {0}", Info.Restarts));
            }

            if (Info.State != ServiceState.Failed && Info.Restarts > 0)
                facts.Add(Loc.F("restarted after a crash: {0} ×", Info.Restarts));
            if (Info.Since is { } since && Info.State is ServiceState.Failed or ServiceState.Running or ServiceState.Completed or ServiceState.Stopped)
                facts.Add(Loc.F("since {0}", When(since)));
            if (Info is { State: ServiceState.Running, MemoryBytes: { } memory })
                facts.Add(ByteSize.Format(memory));
            if (Info.StartsAtBoot)
                facts.Add(Loc.T("starts with the system"));
            else if (Info.TriggeredBy is { } trigger)
                facts.Add(Loc.F("started by {0}", trigger));
            else if (Info.StartupState == "disabled")
                facts.Add(Loc.T("does not start with the system"));
            return string.Join(" · ", facts);
        }
    }

    public void Update(ServiceInfo info, DateTimeOffset now)
    {
        _now = now;
        if (Info == info)
        {
            OnPropertyChanged(nameof(Summary)); // "running for" goes on
            return;
        }

        Info = info;
        OnPropertyChanged(nameof(Description));
    }

    private string When(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return local.ToString(local.Date == _now.ToLocalTime().Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static string Duration(TimeSpan time) =>
        time.TotalDays >= 2 ? Loc.F("{0} days", (int)time.TotalDays)
        : time.TotalHours >= 1 ? Loc.F("{0} h", (int)time.TotalHours)
        : Loc.F("{0} min", time.TotalMinutes >= 1 ? (int)time.TotalMinutes : "< 1");
}

public enum ServiceFilter
{
    All,
    NotWorking,
    Working,
}

/// <summary>The systemd services of one server: which work, what they write to the journal, and start / stop / restart.</summary>
public sealed partial class ServicesTabViewModel : TabViewModel
{
    private enum RootAccess
    {
        IsRoot,
        WithoutPassword,
        WithPassword,
        NoSudo,
    }

    private readonly HostProfile _host;
    private readonly IConnectionResolver _resolver;
    private readonly ISshConnectionFactory _connections;
    private readonly ISessionLauncher? _launcher;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, ServiceItemViewModel> _items = new(StringComparer.Ordinal);
    private ISshConnection? _connection;
    private ServicesOverview? _overview;
    private List<ServiceItemViewModel> _all = [];
    private TimeSpan _clockOffset;
    private RootAccess? _rootAccess;
    private string? _sudoPassword; // only here, for as long as the tab is open; never logged or saved
    private bool _readsJournalAsRoot;
    private bool _statusCheckWaits;
    private bool _updatingList;

    public ServicesTabViewModel(HostProfile host, IConnectionResolver resolver, ISshConnectionFactory connections,
        ISessionLauncher? launcher, IDialogService dialogs, IClipboardService clipboard)
    {
        _host = host;
        _resolver = resolver;
        _connections = connections;
        _launcher = launcher;
        _dialogs = dialogs;
        _clipboard = clipboard;
        Title = Loc.F("{0}: services", host.DisplayName);
        Subtitle = Loc.T("Services and logs");
        Journal = new JournalViewModel(ReadJournalAsync, () => DateTimeOffset.UtcNow + _clockOffset, clipboard);
        Journal.ServiceChanged += () => _ = CheckStatusSoonAsync();
    }

    public override AppIcon Icon => AppIcon.ScrollText;

    public HostProfile Host => _host;

    public override bool IsProduction => _host.IsProduction;

    public override Sshelfy.Core.Settings.LabelColor? HostColor => _host.Color;

    public override bool IsConnected => _connection?.IsConnected == true;

    public JournalViewModel Journal { get; }

    /// <summary>How long after systemd's own words in the journal the state is read again; a crash loop writes every second.</summary>
    internal TimeSpan StatusDelay { get; set; } = TimeSpan.FromSeconds(1.5);

    public ObservableCollection<ServiceItemViewModel> Visible { get; } = [];

    /// <summary>The row marked in the list; null while the service on the right is hidden by the filter.</summary>
    [ObservableProperty]
    public partial ServiceItemViewModel? Selected { get; set; }

    /// <summary>The service shown on the right.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(ShowsHint))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand))]
    public partial ServiceItemViewModel? Current { get; private set; }

    public bool HasCurrent => Current is not null;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAll), nameof(ShowsNotWorking), nameof(ShowsWorking))]
    public partial ServiceFilter Filter { get; set; }

    public bool ShowsAll { get => Filter == ServiceFilter.All; set => Choose(value, ServiceFilter.All); }

    public bool ShowsNotWorking { get => Filter == ServiceFilter.NotWorking; set => Choose(value, ServiceFilter.NotWorking); }

    public bool ShowsWorking { get => Filter == ServiceFilter.Working; set => Choose(value, ServiceFilter.Working); }

    private void Choose(bool isChecked, ServiceFilter filter)
    {
        if (isChecked)
            Filter = filter;
    }

    public int AllCount => _all.Count;

    public int NotWorkingCount => _all.Count(s => s.IsFailed);

    public int WorkingCount => _all.Count(s => s.IsWorking);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyListText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Why there is nothing to show at all; null when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    public partial string? Problem { get; private set; }

    /// <summary>The server is reachable but runs another init system; its logs are files.</summary>
    [ObservableProperty]
    public partial bool HasNoSystemd { get; private set; }

    /// <summary>Why the last action failed.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    public string? EmptyListText => _all.Count == 0 || Visible.Count > 0 || IsBusy ? null
        : SearchText.Length > 0 ? Loc.T("No service matches the search.")
        : Filter == ServiceFilter.NotWorking ? Loc.T("Every service works.")
        : Loc.T("No service is running.");

    public bool ShowsHint => Current is null && Problem is null && _all.Count > 0;

    /// <summary>The user may not read the system journal, so the log shows less than there is.</summary>
    public bool SeesOwnEntriesOnly => _overview?.JournalAccess == JournalAccess.OwnEntries && !_readsJournalAsRoot;

    public string LimitedText => Loc.F("Some entries are missing: {0} may not read the system journal", UserName);

    public string JournalGroupCommand => $"sudo usermod -aG systemd-journal {UserName}";

    private string UserName => _overview?.UserName is { Length: > 0 } name ? name : _host.Username;

    public override string? StatusDetail => _overview is null ? null
        : $"systemd {_overview.SystemdVersion}" + (_overview.OperatingSystem is { } os ? "  ·  " + os : string.Empty);

    partial void OnSelectedChanged(ServiceItemViewModel? value)
    {
        if (value is not null && !_updatingList)
            Show(value);
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnFilterChanged(ServiceFilter value) => ApplyFilter();

    private void Show(ServiceItemViewModel item)
    {
        if (item == Current)
            return;
        Current = item;
        Notice = null;
        _ = Journal.LoadAsync(item.Name, _overview?.SystemdVersion ?? 0);
    }

    /// <summary>Connects (asking for credentials as usual), loads the list and reads the log of the current service again.</summary>
    [RelayCommand]
    public async Task Refresh()
    {
        if (await LoadServicesAsync() && Current is not null)
            await Journal.LoadAsync(Current.Name, _overview?.SystemdVersion ?? 0);
    }

    private async Task<bool> LoadServicesAsync()
    {
        if (IsBusy || _closing.IsCancellationRequested)
            return false;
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
                    return false;
                }

                var connection = await _connections.ConnectAsync(target, _closing.Token);
                if (_closing.IsCancellationRequested)
                {
                    await connection.DisposeAsync(); // the tab was closed meanwhile
                    return false;
                }

                _connection = connection;
                OnPropertyChanged(nameof(IsConnected));
            }

            var result = await _connection.RunCommandAsync(ServiceCommands.Overview, _closing.Token);
            var overview = ServiceCommands.ParseOverview(result.Output);
            HasNoSystemd = overview is null;
            if (overview is null)
            {
                Problem = Loc.T("This server does not use systemd");
                return false;
            }

            if (overview.Services.Count == 0)
            {
                Problem = FirstLine(result.Error) ?? Loc.F("Exit code {0}", result.ExitCode);
                return false;
            }

            Problem = null;
            Apply(overview);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            // With a list on screen the message goes above the log instead of over everything.
            if (_all.Count == 0)
                Problem = Loc.M(ex.Message);
            else
                Notice = Loc.M(ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(ServicesOverview overview)
    {
        _overview = overview;
        _clockOffset = overview.ServerTime - DateTimeOffset.UtcNow;
        foreach (var name in _items.Keys.Except(overview.Services.Select(s => s.Name)).ToList())
            _items.Remove(name);
        _all = [.. overview.Services.Select(info =>
        {
            if (_items.TryGetValue(info.Name, out var item))
                item.Update(info, overview.ServerTime);
            else
                _items[info.Name] = item = new ServiceItemViewModel(info, overview.ServerTime, this);
            return item;
        })];
        ApplyFilter();
        RefreshCommands();
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(ShowsHint));
        OnPropertyChanged(nameof(SeesOwnEntriesOnly));
        OnPropertyChanged(nameof(LimitedText));
        OnPropertyChanged(nameof(JournalGroupCommand));

        // What does not work is most likely what the user came for.
        if (Current is null && _all.FirstOrDefault(s => s.IsFailed) is { } failed)
            Selected = failed;
    }

    private void ApplyFilter()
    {
        var search = SearchText.Trim();
        var wanted = _all.Where(s =>
                (Filter == ServiceFilter.All || (Filter == ServiceFilter.NotWorking ? s.IsFailed : s.IsWorking))
                && (search.Length == 0
                    || s.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || s.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        // Changed in place, so the list keeps its scroll position and the marked row.
        _updatingList = true;
        for (var i = Visible.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Visible[i]))
                Visible.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var at = Visible.IndexOf(wanted[i]);
            if (at < 0)
                Visible.Insert(i, wanted[i]);
            else if (at != i)
                Visible.Move(at, i);
        }

        Selected = Current is not null && Visible.Contains(Current) ? Current : null;
        _updatingList = false;
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(NotWorkingCount));
        OnPropertyChanged(nameof(WorkingCount));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void RefreshCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- state of the current service

    private async Task CheckStatusSoonAsync()
    {
        if (_statusCheckWaits)
            return;
        _statusCheckWaits = true;
        try
        {
            await Task.Delay(StatusDelay, _closing.Token);
            _statusCheckWaits = false; // from here on a new entry asks again
            if (Current is not { } item || _connection is null)
                return;
            var result = await _connection.RunCommandAsync(ServiceCommands.Details(item.Name), _closing.Token);
            if (ServiceCommands.ParseOverview(result.Output) is not { Services: [var info] } details || info.Name != item.Name)
                return;
            item.Update(info, details.ServerTime);
            ApplyFilter(); // the order stays until the next refresh: rows must not jump while they are being read
            RefreshCommands();
        }
        catch (Exception ex) when (ex is OperationCanceledException or SshConnectionFailedException or ObjectDisposedException)
        {
            // Following the journal notices a lost connection as well, and says so.
        }
        finally
        {
            _statusCheckWaits = false;
        }
    }

    // ---------------------------------------------------------------- administrator rights

    private Task<SshCommandResult> ReadJournalAsync(string command, Action<string>? onLine, CancellationToken cancellationToken)
    {
        if (_connection is null)
            throw new SshConnectionFailedException("Not connected");
        return _readsJournalAsRoot
            ? RunWithSudoAsync(command, _sudoPassword, onLine, cancellationToken)
            : _connection.RunCommandAsync(command, null, onLine, cancellationToken);
    }

    private Task<SshCommandResult> RunWithSudoAsync(string command, string? password, Action<string>? onLine, CancellationToken cancellationToken) =>
        _connection!.RunCommandAsync(Sudo.Wrap(command, password is not null), password is null ? null : Sudo.Input(password), onLine, cancellationToken);

    /// <summary>
    /// Runs a command as root, asking for the sudo password when one is needed. Whether it is needed is only tried
    /// when there is something to run, because servers log every refusal.
    /// </summary>
    /// <param name="createDialog">Gets whether to ask for the password, and why the last one failed.</param>
    /// <param name="alwaysConfirm">Show the dialog even when there is no password to ask for.</param>
    /// <returns>Null when the user cancelled.</returns>
    private async Task<SshCommandResult?> RunAsRootAsync(string command, Func<bool, string?, SudoDialogViewModel> createDialog, bool alwaysConfirm)
    {
        var connection = _connection ?? throw new SshConnectionFailedException("Not connected");
        if (_rootAccess is null)
        {
            if (_overview?.IsRoot == true)
            {
                _rootAccess = RootAccess.IsRoot;
            }
            else
            {
                var probe = await connection.RunCommandAsync(Sudo.Probe, _closing.Token);
                _rootAccess = probe.ExitCode == 0 ? RootAccess.WithoutPassword
                    : Sudo.Check(probe) == SudoProblem.NotInstalled ? RootAccess.NoSudo
                    : RootAccess.WithPassword;
            }
        }

        string? error = null;
        while (true)
        {
            var asksPassword = _rootAccess == RootAccess.WithPassword && _sudoPassword is null;
            var answer = new SudoAnswer(null, false);
            if (asksPassword || alwaysConfirm)
            {
                if (await _dialogs.ShowAsync(createDialog(asksPassword, error)) is not { } given)
                    return null;
                answer = given;
            }

            alwaysConfirm = false; // confirmed; from here on only a wrong password brings the dialog back
            IsBusy = true;
            try
            {
                // Without sudo the server may still allow it (polkit), or says why not.
                if (_rootAccess is RootAccess.IsRoot or RootAccess.NoSudo)
                    return await connection.RunCommandAsync(command, _closing.Token);

                var password = answer.Password ?? _sudoPassword;
                var result = await RunWithSudoAsync(command, password, null, _closing.Token);
                switch (Sudo.Check(result))
                {
                    case SudoProblem.WrongPassword:
                        _sudoPassword = null;
                        _rootAccess = RootAccess.WithPassword;
                        error = Loc.T("Wrong password. Try again.");
                        continue;
                    case SudoProblem.PasswordNeeded:
                        _sudoPassword = null;
                        _rootAccess = RootAccess.WithPassword;
                        error = asksPassword ? Loc.T("sudo needs the password.") : null;
                        continue;
                }

                if (answer is { Password: not null, Remember: true })
                    _sudoPassword = answer.Password;
                return result;
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    private string PasswordLabel => Loc.F("sudo password of {0}", UserName);

    /// <summary>What to tell about a failed command; sudo's own chatter comes before the reason.</summary>
    private string Explain(SshCommandResult result) =>
        Sudo.Check(result) == SudoProblem.NotAllowed
            ? Loc.F("{0} may not do this with sudo on this server.", UserName)
            : FirstLine(string.Join('\n', result.Error.Split('\n').Where(l => !l.StartsWith("sudo:", StringComparison.Ordinal))))
              ?? FirstLine(result.Error) ?? Loc.F("Exit code {0}", result.ExitCode);

    /// <summary>Reads the journal with sudo from now on, until the tab is closed.</summary>
    [RelayCommand]
    private async Task ReadWithSudo()
    {
        try
        {
            var result = await RunAsRootAsync(JournalCommands.AccessCheck, (asksPassword, error) => new SudoDialogViewModel(
                Loc.T("Read the journal with sudo"),
                Loc.T("The password stays in memory until this tab is closed and is not saved anywhere."),
                Loc.T("Read journal"), isDestructive: false, asksPassword ? PasswordLabel : null, canRemember: false, error), alwaysConfirm: false);
            if (result is null)
                return;
            if (result.ExitCode != 0)
            {
                Notice = Explain(result);
                return;
            }

            Notice = null;
            _readsJournalAsRoot = true;
            OnPropertyChanged(nameof(SeesOwnEntriesOnly));
            if (Current is not null)
                await Journal.LoadAsync(Current.Name, _overview?.SystemdVersion ?? 0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            Notice = Loc.M(ex.Message);
        }
    }

    // ---------------------------------------------------------------- start, stop, restart

    private bool CanStart(ServiceItemViewModel? item) => !IsBusy && (item ?? Current) is { CanStart: true };

    private bool CanStop(ServiceItemViewModel? item) => !IsBusy && (item ?? Current) is { CanStop: true };

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start(ServiceItemViewModel? item) => RunActionAsync(item, ServiceAction.Start);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop(ServiceItemViewModel? item) => RunActionAsync(item, ServiceAction.Stop);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Restart(ServiceItemViewModel? item) => RunActionAsync(item, ServiceAction.Restart);

    private async Task RunActionAsync(ServiceItemViewModel? item, ServiceAction action)
    {
        if ((item ?? Current) is not { } service || _connection is null || IsBusy)
            return;

        Selected = service; // the outcome shows in its log
        Notice = null;
        try
        {
            var result = await RunAsRootAsync(ServiceCommands.Run(action, service.Name),
                (asksPassword, error) => CreateActionDialog(service.Name, action, asksPassword, error), alwaysConfirm: true);
            if (result is null)
                return;
            if (result.ExitCode != 0)
                Notice = Explain(result);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            Notice = Loc.M(ex.Message);
            return;
        }

        // Other services can have started or stopped with it.
        if (await LoadServicesAsync() && !Journal.IsLive && Current is not null)
            await Journal.LoadAsync(Current.Name, _overview?.SystemdVersion ?? 0);
    }

    private SudoDialogViewModel CreateActionDialog(string service, ServiceAction action, bool asksPassword, string? error)
    {
        var (title, text, button) = action switch
        {
            ServiceAction.Start => (Loc.F("Start {0}?", service), Loc.T("The service starts right away."), Loc.T("Start service")),
            ServiceAction.Stop => (Loc.F("Stop {0}?", service), Loc.T("The service stays off until you start it, or until the server restarts if it starts with the system."), Loc.T("Stop")),
            _ => (Loc.F("Restart {0}?", service), Loc.T("The service will not respond for a moment."), Loc.T("Restart")),
        };
        if (action != ServiceAction.Start && IsWayIn(service))
            text = Loc.T("Your connection to the server depends on this service. If it does not come back, you may not be able to log in again.");
        if (_host.IsProduction)
            text = Loc.F("{0} is a production host.", _host.DisplayName) + " " + text;
        return new SudoDialogViewModel(title, text, button, isDestructive: action == ServiceAction.Stop || action == ServiceAction.Restart && _host.IsProduction,
            asksPassword ? PasswordLabel : null, canRemember: true, error);
    }

    // The SSH server and what gives the machine its network.
    private static bool IsWayIn(string service) =>
        service is "ssh.service" or "sshd.service" or "dropbear.service" or "NetworkManager.service" or "systemd-networkd.service"
            or "networking.service" or "network.service" or "wpa_supplicant.service" or "tailscaled.service"
        || service.StartsWith("wg-quick@", StringComparison.Ordinal);

    // ---------------------------------------------------------------- the rest

    /// <summary>Opens a terminal to the server that follows the log there.</summary>
    [RelayCommand]
    private Task FollowInTerminal(ServiceItemViewModel? item) =>
        (item ?? Current) is { } service && _launcher is not null
            ? _launcher.ConnectAsync(_host with { StartupCommand = JournalCommands.FollowInTerminal(service.Name, withSudo: _overview is { IsRoot: false, JournalAccess: JournalAccess.OwnEntries }) })
            : Task.CompletedTask;

    [RelayCommand]
    private Task CopyName(ServiceItemViewModel? item) =>
        (item ?? Current) is { } service ? _clipboard.SetTextAsync(service.Name) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyGroupCommand() => _clipboard.SetTextAsync(JournalGroupCommand);

    [RelayCommand]
    private Task OpenLogFolder() => _launcher?.OpenSftpAsync(_host, startPath: "/var/log") ?? Task.CompletedTask;

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    private static string? FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    public override async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        Journal.Dispose();
        _sudoPassword = null;
        if (_connection is not null)
            await _connection.DisposeAsync();
        _connection = null;
    }
}
