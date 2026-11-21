using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Import;
using Sshelfy.Core.Security;

namespace Sshelfy.App.ViewModels.Dialogs;

public sealed partial class ImportItemViewModel : ViewModelBase
{
    public ImportItemViewModel(ImportCandidate candidate)
    {
        Candidate = candidate;
        IsSelected = !candidate.AlreadyExists;
    }

    public ImportCandidate Candidate { get; }

    public string Alias => Candidate.Source.Alias;

    public string Endpoint
    {
        get
        {
            var s = Candidate.Source;
            var user = s.User is null ? string.Empty : s.User + "@";
            var port = s.Port == 22 ? string.Empty : ":" + s.Port;
            var via = s.ProxyJump is null ? string.Empty : $" via {s.ProxyJump}";
            return $"{user}{s.HostName}{port}{via}";
        }
    }

    public string? KeyName => Candidate.KeyPath is { } path ? Path.GetFileName(path) : null;

    public bool CanImport => !Candidate.AlreadyExists;

    public bool AlreadyExists => Candidate.AlreadyExists;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record ImportGroupOption(Guid? Id, string Name, bool IsNew);

public sealed record ImportSourceOption(ImportSource Source, string Name);

/// <summary>Imports hosts (and keys) from ~/.ssh/config, PuTTY, WinSCP or MobaXterm.</summary>
public sealed partial class SshImportDialogViewModel : DialogViewModel<SshImportResult>
{
    private readonly SshConfigImporter _importer;
    private readonly IHostCatalog _catalog;
    private readonly IDialogService _dialogs;
    private readonly IVaultGate _vaultGate;
    private readonly string _configPath;
    private readonly IForeignSessionStore? _sessions;
    private readonly IFilePickerService? _files;
    private string? _mobaXtermIni;

    public SshImportDialogViewModel(
        SshConfigImporter importer,
        IHostCatalog catalog,
        IDialogService dialogs,
        IVaultGate vaultGate,
        string configPath,
        IForeignSessionStore? sessions = null,
        IFilePickerService? files = null)
    {
        _importer = importer;
        _catalog = catalog;
        _dialogs = dialogs;
        _vaultGate = vaultGate;
        _configPath = configPath;
        _sessions = sessions;
        _files = files;

        Sources = (sessions?.Available ?? [ImportSource.OpenSsh])
            .Select(s => new ImportSourceOption(s, s switch
            {
                ImportSource.PuTTY => "PuTTY",
                ImportSource.WinScp => "WinSCP",
                ImportSource.MobaXterm => "MobaXterm",
                _ => "SSH config",
            }))
            .ToList();
        SelectedSource = Sources[0];
    }

    public override string Title => "Import hosts";

    public override double Width => 560;

    public IReadOnlyList<ImportSourceOption> Sources { get; }

    public bool HasSeveralSources => Sources.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseFile), nameof(NewGroupName))]
    public partial ImportSourceOption SelectedSource { get; set; }

    /// <summary>The file or registry key the hosts come from.</summary>
    [ObservableProperty]
    public partial string SourcePath { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool ConfigFound { get; private set; }

    public string EmptyText => (SelectedSource.Source, ConfigFound) switch
    {
        (ImportSource.OpenSsh, false) => "No SSH config file was found.",
        (ImportSource.OpenSsh, true) => "The config file has no concrete Host entries.",
        (ImportSource.MobaXterm, false) => "MobaXterm.ini was not found. Choose it if MobaXterm runs portable.",
        _ => $"No SSH sessions from {SelectedSource.Name} were found.",
    };

    /// <summary>MobaXterm keeps its file next to a portable install, so the user can point at it.</summary>
    public bool CanChooseFile => SelectedSource.Source == ImportSource.MobaXterm && _files is not null;

    public bool HasCandidates => Items.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarnings), nameof(WarningsText))]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    public string WarningsText => string.Join("\n", Warnings);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKnownHosts), nameof(KnownHostsText))]
    public partial int KnownHostsEntries { get; private set; }

    public bool HasKnownHosts => KnownHostsEntries > 0;

    public string KnownHostsText => $"Also trust the {KnownHostsEntries} host key(s) from known_hosts";

    public ObservableCollection<ImportItemViewModel> Items { get; } = [];

    public ObservableCollection<ImportGroupOption> Groups { get; } = [];

    [ObservableProperty]
    public partial ImportGroupOption SelectedGroup { get; set; } = new(null, string.Empty, false);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool ImportKnownHosts { get; set; }

    /// <summary>The group a "new group" choice creates, named after the source.</summary>
    public string NewGroupName => SelectedSource.Source == ImportSource.OpenSsh ? "SSH config" : SelectedSource.Name;

    public int SelectedCount => Items.Count(i => i.IsSelected && i.CanImport);

    public string ImportButtonText => SelectedCount switch
    {
        0 => ImportKnownHosts ? "Import host keys" : "Import",
        1 => "Import 1 host",
        var n => $"Import {n} hosts",
    };

    partial void OnSelectedSourceChanged(ImportSourceOption value) => Load();

    private void Load()
    {
        var source = SelectedSource.Source;
        SshConfigScan scan;
        if (source == ImportSource.OpenSsh || _sessions is null)
        {
            scan = _importer.Scan();
            SourcePath = _configPath;
        }
        else
        {
            _mobaXtermIni ??= source == ImportSource.MobaXterm ? _sessions.FindMobaXtermIni() : null;
            var text = source == ImportSource.MobaXterm && _mobaXtermIni is not null ? _sessions.ReadText(_mobaXtermIni) : null;
            scan = source switch
            {
                ImportSource.PuTTY => _importer.ScanForeign(ForeignSessions.FromPutty(_sessions.PuttySessions())),
                ImportSource.WinScp => _importer.ScanForeign(ForeignSessions.FromWinScp(_sessions.WinScpSessions())),
                _ => _importer.ScanForeign(text is null ? new SshConfigParseResult([], []) : ForeignSessions.FromMobaXterm(text), sourceFound: text is not null),
            };
            SourcePath = source == ImportSource.MobaXterm && _mobaXtermIni is not null ? _mobaXtermIni : _sessions.Describe(source);
        }

        ConfigFound = scan.ConfigFound;
        Warnings = scan.Warnings;
        KnownHostsEntries = scan.KnownHostsEntries;
        ImportKnownHosts = scan.KnownHostsEntries > 0;

        Items.Clear();
        foreach (var candidate in scan.Candidates)
        {
            var item = new ImportItemViewModel(candidate);
            item.PropertyChanged += (_, _) => RefreshCounts();
            Items.Add(item);
        }

        Groups.Clear();
        Groups.Add(new ImportGroupOption(null, $"New group “{NewGroupName}”", true));
        Groups.Add(new ImportGroupOption(null, "No group", false));
        foreach (var group in _catalog.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            Groups.Add(new ImportGroupOption(group.Id, group.Name, false));
        SelectedGroup = Groups[0];

        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(EmptyText));
        RefreshCounts();
    }

    [RelayCommand]
    private async Task ChooseFile()
    {
        if (_files is null)
            return;
        var paths = await _files.OpenFilesAsync("Choose MobaXterm.ini");
        if (paths.Count == 0)
            return;
        _mobaXtermIni = paths[0];
        Load();
    }

    [RelayCommand]
    private void SelectAll()
    {
        var select = Items.Any(i => i.CanImport && !i.IsSelected);
        foreach (var item in Items.Where(i => i.CanImport))
            item.IsSelected = select;
    }

    private bool CanImport => !IsBusy && (SelectedCount > 0 || ImportKnownHosts);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task Import()
    {
        var selected = Items.Where(i => i.IsSelected && i.CanImport).Select(i => i.Candidate).ToList();
        if (selected.Any(c => c.KeyPath is not null) && !await _vaultGate.EnsureUnlockedAsync("Imported keys are stored in the encrypted vault."))
            return;

        IsBusy = true;
        try
        {
            Guid? groupId = SelectedGroup.Id;
            if (SelectedGroup.IsNew && selected.Count > 0)
            {
                var group = _catalog.Groups.FirstOrDefault(g => g.Name == NewGroupName && g.ParentId is null)
                            ?? new HostGroup { Name = NewGroupName };
                if (_catalog.Groups.All(g => g.Id != group.Id))
                    await _catalog.SaveGroupAsync(group);
                groupId = group.Id;
            }

            var result = await _importer.ImportAsync(selected, groupId, ImportKnownHosts, AskPassphraseAsync);
            Close(result);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or VaultLockedException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<string?> AskPassphraseAsync(string path, SshKeyProblem problem)
    {
        var result = await _dialogs.ShowAsync(new CredentialPromptDialogViewModel(
            Path.GetFileName(path),
            canSave: false,
            problem == SshKeyProblem.WrongPassphrase ? "The passphrase is incorrect." : "This key is encrypted.",
            label: $"Passphrase for {Path.GetFileName(path)}",
            confirmText: "Unlock key"));
        return result?.Password;
    }

    partial void OnImportKnownHostsChanged(bool value) => RefreshCounts();

    private void RefreshCounts()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(ImportButtonText));
        ImportCommand.NotifyCanExecuteChanged();
    }
}
