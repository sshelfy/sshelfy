using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Systemd;

namespace Sshelfy.App.ViewModels.Tabs;

/// <summary>One unit file in the editor.</summary>
public sealed partial class UnitFileViewModel : ViewModelBase
{
    private readonly bool _usesCrLf;
    private readonly bool _isText;
    private string _savedText;

    /// <param name="starter">What to begin with when there is no file yet.</param>
    public UnitFileViewModel(UnitFile file, string starter)
    {
        Path = file.Path;
        Version = file.Version;
        IsOwn = file.IsOwn;
        IsNew = !file.Exists;
        IsDenied = file is { Exists: true, Content: null };

        var text = file.Content is null ? string.Empty : Encoding.UTF8.GetString(file.Content);
        // Bytes that are not UTF-8 would be lost by saving.
        _isText = file.Content is null || Encoding.UTF8.GetBytes(text).AsSpan().SequenceEqual(file.Content);
        _usesCrLf = text.Contains("\r\n");
        _savedText = IsNew ? starter : text.Replace("\r\n", "\n");
        Text = _savedText;
    }

    public string Path { get; }

    /// <summary>The server's copy as last read or written here.</summary>
    public string Version { get; private set; }

    public bool IsOwn { get; }

    /// <summary>The user may not read it.</summary>
    public bool IsDenied { get; }

    public bool CanEdit => IsOwn && !IsDenied && _isText;

    /// <summary>Why it can only be read here; null when it can be changed, or not be read at all.</summary>
    public string? ReadOnlyReason => IsDenied ? null
        : !IsOwn ? Loc.T("This file comes with the system, and an update would overwrite changes to it. Your own settings go to a separate file, which wins over this one.")
        : !_isText ? Loc.T("This file is not UTF-8 text, so it can only be read here.")
        : null;

    public bool OffersOwnSettings => !IsOwn && !IsDenied;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Kind))]
    public partial bool IsNew { get; private set; }

    /// <summary>Shown after the path in the list of files.</summary>
    public string? Kind => IsNew ? Loc.T("not there yet") : IsOwn ? null : Loc.T("read-only");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    public partial string Text { get; set; }

    public bool IsDirty => Text != _savedText;

    public string Encode(string text) => _usesCrLf ? text.Replace("\n", "\r\n") : text;

    public void MarkSaved(string text)
    {
        _savedText = text;
        Version = UnitFileCommands.VersionOf(Encoding.UTF8.GetBytes(Encode(text)));
        IsNew = false;
        OnPropertyChanged(nameof(IsDirty));
    }

    public void Discard() => Text = _savedText;
}

/// <summary>
/// The unit files of the service a <see cref="ServicesTabViewModel"/> shows: its own file and those with further
/// settings. Unsaved changes stay here while the user looks at other services.
/// </summary>
public sealed partial class ServiceFilesViewModel(ServicesTabViewModel owner, IDialogService dialogs) : ViewModelBase
{
    private const int MaxProblems = 6;

    private readonly Dictionary<string, List<UnitFileViewModel>> _drafts = new(StringComparer.Ordinal);
    private string? _service;

    public ServicesTabViewModel Owner => owner;

    /// <summary>The file of the service first.</summary>
    public ObservableCollection<UnitFileViewModel> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFile))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    public partial UnitFileViewModel? Selected { get; set; }

    public bool HasSeveral => Files.Count > 1;

    /// <summary>There is text to show.</summary>
    public bool HasFile => Selected is { IsDenied: false };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Why no file is shown.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>What became of the last save.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    /// <summary>The message is about something to put right.</summary>
    [ObservableProperty]
    public partial bool IsWarning { get; private set; }

    /// <summary>The service runs with the settings from before.</summary>
    [ObservableProperty]
    public partial bool OffersRestart { get; private set; }

    /// <summary>The files on screen have unsaved changes.</summary>
    public bool HasUnsaved => Files.Any(f => f.IsDirty);

    public bool IsUnsaved(string service) => service == _service ? HasUnsaved : _drafts.TryGetValue(service, out var draft) && draft.Any(f => f.IsDirty);

    public IReadOnlyList<string> UnsavedServices =>
        [.. _drafts.Keys.Where(IsUnsaved).Concat(HasUnsaved && _service is not null ? [_service] : []).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Shows the files of a service: with the changes left there, or as they are on the server.</summary>
    public async Task ShowAsync(string service)
    {
        if (service == _service && HasUnsaved)
            return;
        if (_service is not null && HasUnsaved)
            _drafts[_service] = [.. Files];

        _service = service;
        Tell(null);
        Problem = null;
        // Without a change when a save that was still running then has finished since.
        if (_drafts.Remove(service, out var draft) && draft.FirstOrDefault(f => f.IsDirty) is { } changed)
            Replace(draft, changed);
        else
            await ReadAsync(service);
    }

    /// <summary>Reads the files again, unless that would lose changes.</summary>
    public Task ReloadAsync() => _service is null || HasUnsaved ? Task.CompletedTask : ReadAsync(_service);

    private async Task ReadAsync(string service)
    {
        var path = Files.Count > 0 && Files.Any(f => IsFileOf(f, service)) ? Selected?.Path : null;
        if (path is null)
            Replace([], null);
        IsBusy = true;
        try
        {
            var result = await owner.RunAsync(UnitFileCommands.Read(service));
            if (service == _service)
                Take(service, result, path);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            if (service == _service)
                Problem = Loc.M(ex.Message);
        }
        finally
        {
            if (service == _service)
                IsBusy = false;
        }
    }

    // Reading again keeps the file that was open.
    private static bool IsFileOf(UnitFileViewModel file, string service) => file.Path == UnitFileCommands.OverridePath(service) || file.Path.EndsWith("/" + service, StringComparison.Ordinal);

    private void Take(string service, SshCommandResult result, string? path)
    {
        var files = UnitFileCommands.ParseRead(result.Output);
        // The administrator's own file is changed directly; a second one next to it would only confuse.
        var shown = files.Where(f => f.Exists || !files[0].IsOwn).ToList();
        if (files.Count == 0 || !files[0].Exists)
        {
            Replace([], null);
            Problem = Loc.F("{0} has no file: a program created it.", service);
            return;
        }

        Problem = null;
        var starter = $"""
            # Settings here win over those in {files[0].Path}, for example:
            #   Environment=NAME=value
            # A new command needs an empty line first, to clear the old one:
            #   ExecStart=
            #   ExecStart=/usr/local/bin/program

            [Service]

            """.ReplaceLineEndings("\n");
        var models = shown.Select(f => new UnitFileViewModel(f, starter)).ToList();
        Replace(models, models.FirstOrDefault(f => f.Path == path)
                        ?? (models[0].IsOwn ? models[0] : models.LastOrDefault(f => f is { IsOwn: true, IsNew: false }) ?? models[0]));
    }

    private void Replace(IReadOnlyList<UnitFileViewModel> files, UnitFileViewModel? selected)
    {
        foreach (var file in Files)
            file.PropertyChanged -= OnFileChanged;
        Selected = null;
        Files.Clear();
        foreach (var file in files)
        {
            file.PropertyChanged += OnFileChanged;
            Files.Add(file);
        }

        OnPropertyChanged(nameof(HasSeveral));
        Selected = selected;
        OnPropertyChanged(nameof(HasUnsaved));
    }

    private void OnFileChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UnitFileViewModel.IsDirty))
            return;
        OnPropertyChanged(nameof(HasUnsaved));
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedChanged(UnitFileViewModel? value)
    {
        if (value is not null)
            Tell(null);
    }

    private void Tell(string? message, bool isWarning = false, bool offersRestart = false)
    {
        Message = message;
        IsWarning = isWarning;
        OffersRestart = offersRestart;
    }

    /// <summary>The service runs with the saved settings now.</summary>
    internal void ServiceRestarted(string service)
    {
        if (OffersRestart && service == _service)
            Tell(null);
    }

    [RelayCommand]
    private void OpenOwnSettings() => Selected = Files.LastOrDefault(f => f.IsOwn) ?? Selected;

    [RelayCommand]
    private void DismissMessage() => Tell(null);

    [RelayCommand]
    private async Task ReadWithSudo()
    {
        if (_service is not { } service)
            return;
        try
        {
            var result = await owner.RunAsRootAsync(UnitFileCommands.Read(service), (asksPassword, error) => new SudoDialogViewModel(
                Loc.F("Read the file of {0} with sudo", service),
                Loc.T("The password stays in memory until this tab is closed and is not saved anywhere."),
                Loc.T("Read file"), isDestructive: false, asksPassword ? owner.PasswordLabel : null, canRemember: false, error), alwaysConfirm: false);
            if (result is null || service != _service)
                return;
            if (result.ExitCode != 0)
                Tell(owner.Explain(result), isWarning: true);
            else
                Take(service, result, Selected?.Path);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            Tell(Loc.M(ex.Message), isWarning: true);
        }
    }

    private bool CanDiscard => Selected is { IsDirty: true };

    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void Discard() => Selected?.Discard();

    private bool CanSave => Selected is { CanEdit: true, IsDirty: true } && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (Selected is not { } file || _service is not { } service)
            return;
        IsBusy = true;
        Tell(null);
        try
        {
            // Typing can go on during the upload; what is typed then stays unsaved.
            var text = file.Text;
            var content = file.Encode(text);
            var version = file.Version;
            var mainPath = Files[0].Path;
            var confirm = owner.IsProduction;
            while (true)
            {
                var marker = "sshelfy-" + Guid.NewGuid().ToString("N");
                var command = UnitFileCommands.Write(service, file.Path, Encoding.UTF8.GetByteCount(content), version, mainPath, marker);
                var result = await owner.RunAsRootAsync(command, (asksPassword, error) => new SudoDialogViewModel(
                    Loc.F("Save the file of {0}?", service),
                    owner.WithHostNote(Loc.T("systemd reads the new settings right away. A running service gets them when it is restarted.")),
                    Loc.T("Save"), isDestructive: false, asksPassword ? owner.PasswordLabel : null, canRemember: true, error), confirm,
                    UnitFileCommands.WriteInput(marker, content));
                if (result is null)
                    return;

                var save = UnitFileCommands.ParseWrite(result, service);
                if (save.Result == UnitFileSaveResult.Changed)
                {
                    // Declining keeps the conflict: the next save asks again rather than overwriting silently.
                    if (!await dialogs.ConfirmAsync(Loc.T("File changed on the server"),
                            Loc.F("{0} was changed by someone else since you opened it. Saving replaces their version.", file.Path), Loc.T("Overwrite"), isDestructive: true))
                        return;
                    version = null;
                    confirm = false;
                    continue;
                }

                if (save.Result == UnitFileSaveResult.Failed)
                {
                    Tell(Loc.F("Could not save: {0}", owner.Explain(result)), isWarning: true);
                    return;
                }

                file.MarkSaved(text);
                if (service == _service)
                {
                    if (save.Problems.Count > 0)
                        Tell(Loc.T("Saved, but systemd found something wrong:") + "\n" + string.Join('\n', save.Problems.Take(MaxProblems)), isWarning: true);
                    else if (owner.IsActiveService(service))
                        Tell(Loc.T("Saved. The running service gets the new settings when it is restarted."), offersRestart: true);
                    else
                        Tell(Loc.T("Saved. The service gets the new settings when it starts."));
                }

                await owner.FileSavedAsync(service);
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SshConnectionFailedException or ObjectDisposedException)
        {
            Tell(Loc.F("Could not save: {0}", Loc.M(ex.Message)), isWarning: true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
