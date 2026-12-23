using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Controls;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Systemd;

namespace Sshelfy.App.ViewModels.Tabs;

/// <param name="Length">Null shows the newest entries, however old.</param>
/// <param name="Bars">Number of bars in the chart; chosen so that one bar is a round amount of time.</param>
public sealed record JournalRange(string Name, TimeSpan? Length, int Bars, string? BarText);

/// <summary>Runs a journalctl command on the server, with sudo when the user asked for that.</summary>
public delegate Task<SshCommandResult> JournalReader(string command, Action<string>? onLine, CancellationToken cancellationToken);

/// <summary>One line of the log; the same message several times in a row is a single line with a count.</summary>
public partial class JournalRowViewModel(JournalEntry entry, bool withDate) : ViewModelBase
{
    private readonly JournalEntry _first = entry;
    private JournalEntry _last = entry;

    public JournalEntry Entry => _first;

    public string TimeText => _last.Time.ToLocalTime().ToString(withDate ? "MM-dd HH:mm:ss" : "HH:mm:ss", CultureInfo.InvariantCulture);

    public bool IsError => _first.Level == JournalLevel.Error;

    public bool IsWarning => _first.Level == JournalLevel.Warning;

    public bool HasLevel => _first.Level != JournalLevel.Other;

    public string LevelText => _first.Level switch
    {
        JournalLevel.Error => Loc.T("error"),
        JournalLevel.Warning => Loc.T("warn"),
        _ => Loc.T("info"),
    };

    /// <summary>The first line of the message. What systemd says about the service is marked, as it is not the service talking.</summary>
    public string Text => (_first.Source == "systemd" ? "systemd: " : string.Empty) + FirstLine;

    public string Message => _last.Message;

    protected virtual string FirstLine => _first.Message.Split('\n')[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepeats), nameof(RepeatsText), nameof(TimeText), nameof(DetailsText))]
    public partial int Count { get; private set; } = 1;

    public bool HasRepeats => Count > 1;

    public string RepeatsText => "× " + Count.ToString(CultureInfo.CurrentCulture);

    public string DetailsText
    {
        get
        {
            var text = Count > 1
                ? Loc.F("{0} times, from {1} to {2}", Count, Full(_first.Time), Full(_last.Time))
                : Full(_first.Time);
            if (_first.Source.Length > 0)
                text += "  ·  " + _first.Source;
            return _last.ProcessId is { } pid ? text + "  ·  PID " + pid.ToString(CultureInfo.InvariantCulture) : text;
        }
    }

    /// <summary>Counts the entry here when it says the same; false when it needs a line of its own.</summary>
    /// <param name="before">The entry written right before it. A filter hides what was in between, and then the times matter.</param>
    public bool TryAdd(JournalEntry next, JournalEntry? before)
    {
        if (!ReferenceEquals(before, _last) || next.Level != _first.Level || next.Source != _first.Source || next.Message != _first.Message)
            return false;
        Set(next, Count + 1);
        return true;
    }

    protected void Set(JournalEntry last, int count)
    {
        _last = last;
        Count = count;
    }

    private static string Full(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return local.ToString(local.Date == DateTimeOffset.Now.Date ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}

/// <summary>One line of the list of repeated problems: all entries that say the same apart from numbers and the like.</summary>
public sealed class JournalGroupViewModel : JournalRowViewModel
{
    public JournalGroupViewModel(JournalGroup group, bool withDate) : base(group.First, withDate)
    {
        Group = group;
        Set(group.Last, group.Count);
    }

    public JournalGroup Group { get; }

    protected override string FirstLine => Group.Pattern;

    public void Update()
    {
        if (Count == Group.Count)
            return;
        Set(Group.Last, Group.Count);
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Message));
    }
}

/// <summary>The journal of one service: reads a time range, then follows new entries as they are written.</summary>
public sealed partial class JournalViewModel : ViewModelBase, IDisposable
{
    /// <summary>The most entries read at once; about 1 MB.</summary>
    public const int MaxEntries = 2000;

    /// <summary>Following for hours must not fill the memory: past this the oldest entries go.</summary>
    internal const int MaxKept = 5000;

    private readonly JournalReader _read;
    private readonly Func<DateTimeOffset> _serverNow;
    private readonly IClipboardService _clipboard;
    private readonly List<JournalEntry> _entries = [];
    private JournalEntry? _previous;
    private JournalGroups _groups = new();
    private CancellationTokenSource? _load;
    private string? _service;
    private string? _likeFilter;
    private int _systemdVersion;
    private bool _isTruncated;

    public JournalViewModel(JournalReader read, Func<DateTimeOffset> serverNow, IClipboardService clipboard)
    {
        _read = read;
        _serverNow = serverNow;
        _clipboard = clipboard;
        SelectedRange = Ranges[1];
    }

    /// <summary>systemd itself wrote about the service, so its state has probably changed.</summary>
    public event Action? ServiceChanged;

    /// <summary>New entries are gathered for this long before they are shown, so a chatty service does not stall the window.</summary>
    internal TimeSpan BatchDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    public IReadOnlyList<JournalRange> Ranges { get; } =
    [
        new(Loc.T("Last 15 minutes"), TimeSpan.FromMinutes(15), 60, Loc.T("entries per 15 seconds")),
        new(Loc.T("Last hour"), TimeSpan.FromHours(1), 60, Loc.T("entries per minute")),
        new(Loc.T("Last 24 hours"), TimeSpan.FromHours(24), 48, Loc.T("entries per half hour")),
        new(Loc.T("Last 7 days"), TimeSpan.FromDays(7), 56, Loc.T("entries per 3 hours")),
        new(Loc.T("Newest entries"), null, 60, null),
    ];

    [ObservableProperty]
    public partial JournalRange SelectedRange { get; set; }

    [ObservableProperty]
    public partial bool IsLive { get; set; } = true;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowErrors { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowWarnings { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowOther { get; set; } = true;

    [ObservableProperty]
    public partial int Errors { get; private set; }

    [ObservableProperty]
    public partial int Warnings { get; private set; }

    [ObservableProperty]
    public partial int Other { get; private set; }

    [ObservableProperty]
    public partial ObservableCollection<JournalRowViewModel> Rows { get; private set; } = [];

    /// <summary>The line whose details are open under the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepsToEnd), nameof(Details))]
    public partial JournalRowViewModel? SelectedRow { get; set; }

    /// <summary>Errors and warnings that came more than once, the most frequent first.</summary>
    public ObservableCollection<JournalGroupViewModel> Repeated { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    public partial JournalGroupViewModel? SelectedRepeated { get; set; }

    /// <summary>Show <see cref="Repeated"/> instead of <see cref="Rows"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details), nameof(EmptyText))]
    public partial bool ShowsRepeated { get; set; }

    public JournalRowViewModel? Details => ShowsRepeated ? SelectedRepeated : SelectedRow;

    [ObservableProperty]
    public partial IReadOnlyList<StackedBar> Bars { get; private set; } = [];

    /// <summary>Times under the chart: the start of each quarter, then the end.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> AxisLabels { get; private set; } = ["", "", "", "", ""];

    /// <summary>What one bar stands for, or that there are more entries than shown.</summary>
    [ObservableProperty]
    public partial string? ChartNote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(CanLookFurther))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Why the journal could not be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(CanLookFurther))]
    public partial string? Problem { get; private set; }

    /// <summary>Why new entries stopped coming; what was read before stays on screen.</summary>
    [ObservableProperty]
    public partial string? Interruption { get; private set; }

    public string? EmptyText => (ShowsRepeated ? Repeated.Count : Rows.Count) > 0 || IsLoading ? null
        : Problem ?? (_entries.Count > 0 && ShowsRepeated ? Loc.T("No error or warning repeats.")
            : _entries.Count > 0 ? Loc.T("No entry matches the filter.")
            : SelectedRange.Length is null ? Loc.T("This service has written nothing to the journal.")
            : Loc.T("No entries in this period."));

    public bool CanLookFurther => !IsLoading && Problem is null && _entries.Count == 0 && SelectedRange.Length is not null;

    /// <summary>The list keeps to the newest entry while nobody is reading a chosen one.</summary>
    public bool KeepsToEnd => IsLive && SelectedRow is null;

    /// <summary>Reads the journal of a service and, when <see cref="IsLive"/>, goes on with new entries.</summary>
    public async Task LoadAsync(string service, int systemdVersion)
    {
        Stop();
        var load = _load = new CancellationTokenSource();
        var token = load.Token;
        if (service != _service)
        {
            _service = service;
            // What one service writes finds nothing in the log of another.
            if (FilterText == _likeFilter)
                FilterText = string.Empty;
            _entries.Clear();
            Rebuild();
        }

        _systemdVersion = systemdVersion;
        Problem = null;
        Interruption = null;
        IsLoading = true;
        var started = _serverNow();
        try
        {
            var since = started - SelectedRange.Length;
            var result = await _read(JournalCommands.Read(service, since, MaxEntries, systemdVersion), null, token);
            var entries = await Task.Run(() => JournalCommands.Parse(result.Output), token);
            if (token.IsCancellationRequested)
                return;
            _entries.Clear();
            _entries.AddRange(entries);
            _isTruncated = SelectedRange.Length is not null && entries.Count >= MaxEntries;
            if (entries.Count == 0 && result.ExitCode != 0)
                Problem = Explain(result);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            if (token.IsCancellationRequested)
                return;
            Problem = Loc.M(ex.Message);
        }
        finally
        {
            if (load == _load)
                IsLoading = false;
        }

        Rebuild();
        if (IsLive && Problem is null)
            _ = FollowAsync(service, started, token);
    }

    /// <summary>Stops reading; what is on screen stays.</summary>
    public void Stop()
    {
        _load?.Cancel();
        _load?.Dispose();
        _load = null;
    }

    public void Clear()
    {
        Stop();
        _service = null;
        _entries.Clear();
        Problem = null;
        Interruption = null;
        IsLoading = false;
        Rebuild();
    }

    public void Dispose() => Stop();

    private Task ReloadAsync() => _service is null ? Task.CompletedTask : LoadAsync(_service, _systemdVersion);

    private async Task FollowAsync(string service, DateTimeOffset started, CancellationToken token)
    {
        var incoming = new ConcurrentQueue<JournalEntry>();
        var waiting = 0;
        _ = MoveChartAsync(token);
        string? reason;
        try
        {
            var cursor = _entries.Count > 0 ? _entries[^1].Cursor : null;
            var result = await _read(JournalCommands.Follow(service, cursor, started, _systemdVersion), line =>
            {
                if (JournalCommands.ParseLine(line) is not { } entry)
                    return;
                incoming.Enqueue(entry);
                if (Interlocked.Exchange(ref waiting, 1) == 0)
                    _ = TakeInAsync();
            }, token);
            reason = Explain(result);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            reason = Loc.M(ex.Message);
        }

        if (token.IsCancellationRequested)
            return;
        Stop();
        IsLive = false;
        Interruption = Loc.F("New entries no longer arrive: {0}", reason);

        async Task TakeInAsync()
        {
            await Task.Delay(BatchDelay, CancellationToken.None).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref waiting, 0);
                var batch = new List<JournalEntry>();
                while (incoming.TryDequeue(out var entry))
                    batch.Add(entry);
                if (!token.IsCancellationRequested && batch.Count > 0)
                    Append(batch);
            });
        }
    }

    // The chart ends "now", also while the service is silent.
    private async Task MoveChartAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                UpdateChart();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Append(List<JournalEntry> batch)
    {
        _entries.AddRange(batch);
        if (_entries.Count > MaxKept)
        {
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
            _isTruncated = SelectedRange.Length is not null;
            Rebuild();
        }
        else
        {
            foreach (var entry in batch)
                AddTo(Rows, entry);
            UpdateRepeated();
            UpdateChart();
            OnPropertyChanged(nameof(EmptyText));
            OnPropertyChanged(nameof(CanLookFurther));
        }

        if (batch.Any(e => e.Source == "systemd"))
            ServiceChanged?.Invoke();
    }

    private void Rebuild()
    {
        var rows = new List<JournalRowViewModel>();
        _previous = null;
        _groups = new JournalGroups();
        foreach (var entry in _entries)
            AddTo(rows, entry);
        SelectedRow = null;
        Rows = new ObservableCollection<JournalRowViewModel>(rows);
        SelectedRepeated = null;
        Repeated.Clear();
        UpdateRepeated();
        UpdateChart();
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanLookFurther));
    }

    private void AddTo(IList<JournalRowViewModel> rows, JournalEntry entry)
    {
        var before = _previous;
        _previous = entry;
        if (!Matches(entry))
            return;
        if (entry.Level != JournalLevel.Other)
            _groups.Add(entry);
        if (rows.Count == 0 || !rows[^1].TryAdd(entry, before))
            rows.Add(new JournalRowViewModel(entry, WithDate));
    }

    private bool WithDate => SelectedRange.Length is not { TotalHours: <= 1 };

    private void UpdateRepeated()
    {
        var shown = Repeated.ToDictionary(r => r.Group);
        var wanted = _groups.All.Where(g => g.Count > 1).OrderByDescending(g => g.Count).ThenByDescending(g => g.Last.Time).ToList();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (!shown.TryGetValue(wanted[i], out var row))
            {
                Repeated.Insert(SelectedRepeated is null ? i : Repeated.Count, new JournalGroupViewModel(wanted[i], WithDate));
                continue;
            }

            row.Update();
            // The lines keep their places while somebody reads one of them.
            if (SelectedRepeated is null && Repeated[i] != row)
                Repeated.Move(Repeated.IndexOf(row), i);
        }
    }

    private bool Matches(JournalEntry entry) => MatchesText(entry) && entry.Level switch
    {
        JournalLevel.Error => ShowErrors,
        JournalLevel.Warning => ShowWarnings,
        _ => ShowOther,
    };

    private bool MatchesText(JournalEntry entry) =>
        JournalFilter.Matches(FilterText, entry.Message) || JournalFilter.Matches(FilterText, entry.Source);

    private void UpdateChart()
    {
        var now = _serverNow();
        // The server's clock is only known to about a second, so its newest entry can lie just ahead.
        var end = _entries.Count > 0 && (_entries[^1].Time > now || SelectedRange.Length is null && !IsLive) ? _entries[^1].Time : now;
        // With more entries than were read, the time before the first one is unknown, not quiet.
        var start = SelectedRange.Length is { } length && !_isTruncated ? end - length
            : _entries.Count > 0 ? _entries[0].Time : end;
        if (end - start < TimeSpan.FromMinutes(1))
            start = end - TimeSpan.FromMinutes(1);

        var count = SelectedRange.Bars;
        var bars = JournalHistogram.Build(_entries.Where(MatchesText), start, end, count);
        DateTimeOffset At(double part) => start + (end - start) * part;
        var format = end - start > TimeSpan.FromHours(24) ? "MM-dd HH:mm" : "HH:mm";
        string Label(DateTimeOffset time, string f) => time.ToLocalTime().ToString(f, CultureInfo.InvariantCulture);
        var tipFormat = end - start < TimeSpan.FromMinutes(count) ? "HH:mm:ss" : format;

        Bars = [.. bars.Select((bar, i) => new StackedBar(bar.Errors, bar.Warnings, bar.Other,
            Label(At((double)i / count), tipFormat) + " – " + Label(At((i + 1.0) / count), tipFormat) + "\n"
            + Loc.F("Errors: {0}, warnings: {1}, other: {2}", bar.Errors, bar.Warnings, bar.Other)))];
        AxisLabels = [Label(At(0), format), Label(At(0.25), format), Label(At(0.5), format), Label(At(0.75), format), Label(end, format)];
        Errors = bars.Sum(b => b.Errors);
        Warnings = bars.Sum(b => b.Warnings);
        Other = bars.Sum(b => b.Other);
        ChartNote = _isTruncated ? Loc.F("only the newest {0} entries", _entries.Count) : SelectedRange.BarText;
    }

    partial void OnFilterTextChanged(string value) => Rebuild();

    partial void OnShowErrorsChanged(bool value) => Rebuild();

    partial void OnShowWarningsChanged(bool value) => Rebuild();

    partial void OnShowOtherChanged(bool value) => Rebuild();

    partial void OnSelectedRangeChanged(JournalRange value) => _ = ReloadAsync();

    partial void OnIsLiveChanged(bool value)
    {
        OnPropertyChanged(nameof(KeepsToEnd));
        if (value)
            _ = ReloadAsync(); // also fetches what was written while it was off
        else if (!IsLoading)
            Stop();
    }

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    [RelayCommand]
    private void LookFurther() => SelectedRange = Ranges[^1];

    [RelayCommand]
    private void CloseDetails()
    {
        if (ShowsRepeated)
            SelectedRepeated = null;
        else
            SelectedRow = null;
    }

    [RelayCommand]
    private Task CopyRow() => Details is { } row ? _clipboard.SetTextAsync(row.Message) : Task.CompletedTask;

    [RelayCommand]
    private void ShowOnlyLike()
    {
        if (Details is not { } row)
            return;
        var filter = (row as JournalGroupViewModel)?.Group.Pattern ?? JournalGroups.Like(row.Entry, _entries).Pattern;
        ShowsRepeated = false;
        FilterText = _likeFilter = filter;
    }

    private static string Explain(SshCommandResult result) =>
        result.Error.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? Loc.F("Exit code {0}", result.ExitCode);
}
