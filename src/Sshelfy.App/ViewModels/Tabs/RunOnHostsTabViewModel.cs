using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Text;

namespace Sshelfy.App.ViewModels.Tabs;

public enum RunState
{
    Idle,
    Waiting,
    Running,
    Succeeded,
    Failed,
    Skipped,
}

/// <summary>One host in a "run on hosts" tab: whether it takes part, and what the command did there.</summary>
public sealed partial class RunTargetViewModel(HostProfile host) : ViewModelBase
{
    public HostProfile Host { get; } = host;

    public string Name => Host.DisplayName;

    public string Endpoint => Host.Endpoint;

    public bool IsProduction => Host.IsProduction;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone), nameof(IsBusy), nameof(StateText))]
    public partial RunState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial int? ExitCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    public partial TimeSpan? Duration { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstLine))]
    public partial string Output { get; set; } = string.Empty;

    public bool IsDone => State is RunState.Succeeded or RunState.Failed or RunState.Skipped;

    public bool IsBusy => State is RunState.Waiting or RunState.Running;

    public bool IsSucceeded => State == RunState.Succeeded;

    public bool IsFailed => State is RunState.Failed;

    public string StateText => State switch
    {
        RunState.Waiting => Loc.T("Waiting"),
        RunState.Running => Loc.T("Running"),
        RunState.Succeeded => "OK",
        RunState.Failed => ExitCode is { } code ? Loc.F("Exit {0}", code) : Loc.T("Failed"),
        RunState.Skipped => Loc.T("Skipped"),
        _ => string.Empty,
    };

    public string DurationText => Duration is { } d ? (d.TotalSeconds < 10 ? $"{d.TotalSeconds:0.0} s" : $"{d.TotalSeconds:0} s") : string.Empty;

    /// <summary>The first non-empty line of the output, for the results table.</summary>
    public string FirstLine => AnsiText.Strip(Output).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;

    partial void OnStateChanged(RunState value)
    {
        OnPropertyChanged(nameof(IsSucceeded));
        OnPropertyChanged(nameof(IsFailed));
    }

    internal void Reset()
    {
        State = IsChecked ? RunState.Waiting : RunState.Idle;
        ExitCode = null;
        Duration = null;
        Output = string.Empty;
    }
}

/// <summary>
/// Runs one command on many hosts in their own exec channels (not in terminals) and shows a table of results.
/// Credentials are resolved one host at a time (so password prompts do not overlap), commands run in parallel.
/// </summary>
public sealed partial class RunOnHostsTabViewModel : TabViewModel
{
    public const int MaxParallel = 6;

    private readonly IConnectionResolver _resolver;
    private readonly ISshConnectionFactory _connections;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly Sshelfy.Core.Abstractions.IKnownHostsStore? _knownHosts;
    private CancellationTokenSource? _run;

    public RunOnHostsTabViewModel(
        IEnumerable<HostProfile> hosts,
        IEnumerable<Guid> preselected,
        string? command,
        IConnectionResolver resolver,
        ISshConnectionFactory connections,
        IDialogService dialogs,
        IClipboardService clipboard,
        Sshelfy.Core.Abstractions.IKnownHostsStore? knownHosts = null)
    {
        _knownHosts = knownHosts;
        _resolver = resolver;
        _connections = connections;
        _dialogs = dialogs;
        _clipboard = clipboard;

        Title = Loc.T("Run on hosts");
        Command = command ?? string.Empty;
        var chosen = preselected.ToHashSet();
        foreach (var host in hosts.OrderBy(h => h.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var target = new RunTargetViewModel(host) { IsChecked = chosen.Contains(host.Id) };
            target.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RunTargetViewModel.IsChecked))
                    OnSelectionChanged();
            };
            All.Add(target);
        }
        ApplyFilter();
        SelectedTarget = All.FirstOrDefault(t => t.IsChecked);
    }

    public override AppIcon Icon => AppIcon.Zap;

    public ObservableCollection<RunTargetViewModel> All { get; } = [];

    public ObservableCollection<RunTargetViewModel> Visible { get; } = [];

    /// <summary>The hosts of the last run, in the order they were started.</summary>
    public ObservableCollection<RunTargetViewModel> Results { get; } = [];

    public bool HasNoResults => Results.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial string Command { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial RunTargetViewModel? SelectedTarget { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(StopCommand))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial bool IsRunning { get; private set; }

    public int CheckedCount => All.Count(t => t.IsChecked);

    public string Summary
    {
        get
        {
            var ran = Results.Where(t => t.IsDone).ToList();
            if (ran.Count == 0)
                return CheckedCount switch { 0 => Loc.T("Choose hosts"), 1 => Loc.T("1 host selected"), var n => Loc.F("{0} hosts selected", n) };

            var ok = ran.Count(t => t.State == RunState.Succeeded);
            var failed = ran.Count(t => t.State == RunState.Failed);
            var running = Results.Count(t => t.IsBusy);
            var text = Loc.F("{0} succeeded, {1} failed", ok, failed);
            return running > 0 ? text + Loc.F(", {0} running", running) : text;
        }
    }

    public override string? StatusDetail => Summary;

    partial void OnFilterChanged(string value) => ApplyFilter();

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(Summary));
        RunCommand.NotifyCanExecuteChanged();
    }

    private void ApplyFilter()
    {
        var q = Filter.Trim();
        Visible.Clear();
        foreach (var t in All)
        {
            if (q.Length == 0 || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || t.Endpoint.Contains(q, StringComparison.OrdinalIgnoreCase))
                Visible.Add(t);
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var t in Visible)
            t.IsChecked = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var t in Visible)
            t.IsChecked = false;
    }

    /// <summary>Checks only the hosts where the last run failed, to try them again.</summary>
    [RelayCommand]
    private void SelectFailed()
    {
        foreach (var t in All)
            t.IsChecked = t.State == RunState.Failed;
    }

    [RelayCommand]
    private Task CopyOutput(RunTargetViewModel? target) =>
        (target ?? SelectedTarget) is { Output.Length: > 0 } t ? _clipboard.SetTextAsync(AnsiText.Strip(t.Output)) : Task.CompletedTask;

    private bool CanRun => !IsRunning && CheckedCount > 0 && !string.IsNullOrWhiteSpace(Command);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Run()
    {
        var targets = All.Where(t => t.IsChecked).ToList();
        var production = targets.Where(t => t.IsProduction).Select(t => t.Name).ToList();
        if (production.Count > 0 && !await _dialogs.ConfirmAsync(Loc.T("Run on production"),
                production.Count == 1
                    ? Loc.F("{0} is a production host. Run the command there?", production[0])
                    : Loc.F("{0} are production hosts. Run the command there?", string.Join(", ", production)),
                Loc.T("Run"), isDestructive: true))
            return;

        _run = new CancellationTokenSource();
        var token = _run.Token;
        IsRunning = true;
        foreach (var t in All)
            t.Reset();
        Results.Clear();
        foreach (var t in targets)
            Results.Add(t);
        OnPropertyChanged(nameof(HasNoResults));
        if (SelectedTarget is null || !targets.Contains(SelectedTarget))
            SelectedTarget = targets[0];
        OnPropertyChanged(nameof(Summary));

        try
        {
            var command = Command.Replace("\r\n", "\n", StringComparison.Ordinal);
            using var slots = new SemaphoreSlim(MaxParallel);
            var running = new List<Task>();
            foreach (var target in targets)
            {
                if (token.IsCancellationRequested)
                    break;

                // One at a time: the resolver may ask for a password or unlock the vault.
                ConnectionTarget? resolved;
                try
                {
                    resolved = await _resolver.ResolveAsync(target.Host, cancellationToken: token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Finish(target, RunState.Failed, null, Loc.M(ex.Message), TimeSpan.Zero);
                    continue;
                }

                if (resolved is null)
                {
                    Finish(target, RunState.Skipped, null, Loc.T("Cancelled while asking for credentials."), TimeSpan.Zero);
                    continue;
                }

                await slots.WaitAsync(token);
                var connected = new TaskCompletionSource();
                running.Add(RunOneAsync(target, resolved, command, slots, connected, token));

                // A new host asks to trust its key, and the connection times out if that question waits behind others.
                if (_knownHosts is not null && (await _knownHosts.FindAsync(resolved.Address, resolved.Port, token)).Count == 0)
                    await connected.Task;
            }

            await Task.WhenAll(running);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            foreach (var t in targets.Where(t => t.IsBusy))
                Finish(t, RunState.Skipped, null, Loc.T("Stopped."), TimeSpan.Zero);
            _run.Dispose();
            _run = null;
            IsRunning = false;
            HasAlert = !IsActive;
        }
    }

    private async Task RunOneAsync(RunTargetViewModel target, ConnectionTarget resolved, string command, SemaphoreSlim slots, TaskCompletionSource connected, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        target.State = RunState.Running;
        OnPropertyChanged(nameof(Summary));
        try
        {
            // A key that some of the servers do not know is a failure to report, not a dialog for each of them.
            var mayAsk = target.Host.AuthMethod == AuthMethod.Password;
            await using var connection = await _connections.ConnectAsync(mayAsk ? resolved : resolved.WithoutQuestions(), token);
            connected.TrySetResult();
            var result = await connection.RunCommandAsync(command, token);
            var output = string.IsNullOrEmpty(result.Error) ? result.Output
                : string.IsNullOrEmpty(result.Output) ? result.Error
                : result.Output.TrimEnd('\n') + "\n" + result.Error;
            Finish(target, result.ExitCode == 0 ? RunState.Succeeded : RunState.Failed, result.ExitCode, output, clock.Elapsed);
        }
        catch (OperationCanceledException)
        {
            Finish(target, RunState.Skipped, null, Loc.T("Stopped."), clock.Elapsed);
        }
        catch (Exception ex)
        {
            Finish(target, RunState.Failed, null, Loc.M(ex.Message), clock.Elapsed);
        }
        finally
        {
            connected.TrySetResult();
            slots.Release();
        }
    }

    private void Finish(RunTargetViewModel target, RunState state, int? exitCode, string output, TimeSpan duration)
    {
        target.ExitCode = exitCode;
        target.Output = output;
        target.Duration = duration;
        target.State = state;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StatusDetail));
    }

    private bool CanStop => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _run?.Cancel();

    public override async Task<bool> ConfirmCloseAsync() =>
        !IsRunning || await _dialogs.ConfirmAsync(Loc.T("Stop the command?"), Loc.T("The command is still running on some hosts. Close the tab and stop waiting for it?"), Loc.T("Close"));

    public override ValueTask DisposeAsync()
    {
        _run?.Cancel();
        return ValueTask.CompletedTask;
    }
}
