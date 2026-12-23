using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Behaviors;
using Sshelfy.App.Controls;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Sidebar;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Security;
using Sshelfy.Core.Services;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.ViewModels;

/// <summary>
/// Root view model of the main window: activity rail, sidebar, workspace tabs, bottom panel,
/// status bar and the dialog overlay.
/// </summary>
public sealed partial class ShellViewModel : ViewModelBase, ICloseGuard
{
    private const double MinSidebarWidth = 220;
    private const double MaxSidebarWidth = 520;
    private const double MinBottomHeight = 120;
    private const double MaxBottomHeight = 600;

    private readonly ISettingsService _settings;
    private readonly IThemeService _theme;
    private readonly ISecretVault _vault;
    private readonly ISessionLauncher _launcher;
    private readonly ISshLinkHandler? _sshLinks;
    private readonly Sshelfy.Core.Hosts.IHostCatalog _catalog;
    private readonly IShellIntegration _shell;
    private readonly string _logDirectory;
    private readonly Sshelfy.Core.Terminal.ISessionLogStore _sessionLogs;
    private readonly IFilePickerService _files;
    private readonly TerminalThemeService _terminalThemes;
    private readonly LayoutService _layouts;
    private readonly string _dataDirectory;

    [RelayCommand]
    private async Task ShowAbout()
    {
        if (await Dialogs.ShowAsync(new AboutDialogViewModel(_shell, _dataDirectory, Updates)) == true)
            OpenUpdate();
    }

    /// <summary>Newer releases (shown in the status bar when one is found).</summary>
    public UpdateService Updates { get; }

    /// <summary>Opens the found release in its own tab (notes, install and restart), or brings that tab to the front.</summary>
    [RelayCommand]
    private void OpenUpdate()
    {
        if (Updates.Available is not { } release)
            return;
        if (FindTab<UpdateTabViewModel>(t => t.Release.Version == release.Version) is { } open)
        {
            Workspace.Activate(open);
            return;
        }

        var installer = _installer;
        var whyNot = installer is null
            ? Loc.T("This build cannot update itself. Download the new version from the release page.")
            : UpdateInstaller.WhyNot(release);
        Workspace.Open(new UpdateTabViewModel(release, whyNot,
            progress => installer?.InstallAsync(release, progress) ?? Task.CompletedTask,
            () =>
            {
                UpdateInstaller.Restart();
                AppLifetime.RequestExit();
            },
            _shell));
    }

    /// <summary>An open tab of type <typeparamref name="T"/>, also one sitting in a split.</summary>
    private T? FindTab<T>(Func<T, bool>? predicate = null) where T : TabViewModel =>
        Workspace.Tabs
            .SelectMany(t => t is SplitTabViewModel split ? split.Panes : (IEnumerable<TabViewModel>)[t])
            .OfType<T>()
            .FirstOrDefault(t => predicate?.Invoke(t) ?? true);

    [RelayCommand]
    private void ReportProblem() => _shell.OpenUrl(UpdateService.ReportProblemUrl());

    public ShellViewModel(
        ISettingsService settings,
        IThemeService theme,
        ISecretVault vault,
        ISessionLauncher launcher,
        Sshelfy.Core.Hosts.IHostCatalog catalog,
        IShellIntegration shell,
        Sshelfy.Infrastructure.Storage.StoragePaths paths,
        Sshelfy.Core.Terminal.ISessionLogStore sessionLogs,
        IFilePickerService files,
        WorkspaceViewModel workspace,
        DialogHostViewModel dialogs,
        StatusBarViewModel statusBar,
        BottomPanelViewModel bottomPanel,
        HostsSidebarViewModel hosts,
        SnippetsSidebarViewModel snippets,
        HistorySidebarViewModel history,
        RecordingsSidebarViewModel recordings,
        KeysSidebarViewModel keys,
        CommandPaletteViewModel commandPalette,
        Sshelfy.Core.Backup.BackupService backup,
        Sshelfy.Core.Backup.IBackupFile backupFile,
        IVaultGate vaultGate,
        Sshelfy.Core.Terminal.ILocalShellLauncher localShells,
        TerminalThemeService terminalThemes,
        LayoutService layouts,
        UpdateService updates,
        ISshLinkHandler? sshLinks = null,
        Services.SyncCoordinator? sync = null,
        UpdateInstaller? installer = null)
    {
        _installer = installer;
        _sync = sync;
        Updates = updates;
        _layouts = layouts;
        _terminalThemes = terminalThemes;
        _localShells = localShells;
        CommandPalette = commandPalette;
        _backup = backup;
        _backupFile = backupFile;
        _vaultGate = vaultGate;
        _settings = settings;
        _theme = theme;
        _vault = vault;
        _launcher = launcher;
        _sshLinks = sshLinks;
        _catalog = catalog;
        _shell = shell;
        _logDirectory = Path.Combine(paths.Root, "logs");
        _dataDirectory = paths.Root;
        _sessionLogs = sessionLogs;
        _files = files;
        Workspace = workspace;
        Dialogs = dialogs;
        StatusBar = statusBar;
        BottomPanel = bottomPanel;

        Hosts = hosts;
        Sections = [hosts, snippets, history, recordings, keys];
        SelectedSection = hosts;

        var s = settings.Current;
        IsSidebarOpen = s.IsSidebarOpen;
        SidebarWidth = Math.Clamp(s.SidebarWidth, MinSidebarWidth, MaxSidebarWidth);
        IsBottomPanelOpen = s.IsBottomPanelOpen;
        IsServerPanelOpen = s.IsServerPanelOpen;
        ServerPanelWidth = Math.Clamp(s.ServerPanelWidth, MinServerPanelWidth, MaxServerPanelWidth);
        BottomPanelHeight = Math.Clamp(s.BottomPanelHeight, MinBottomHeight, MaxBottomHeight);
        UpdateSectionHighlight();

        _theme.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ThemeIcon));
            OnPropertyChanged(nameof(ThemeLabel));
        };
        _vault.StateChanged += (_, _) => OnVaultStateChanged();
        BottomPanel.TransferStarted += (_, _) => IsBottomPanelOpen = true;
        Workspace.ActiveTabChanged += (_, tab) =>
        {
            OpenSftpForActiveCommand.NotifyCanExecuteChanged();
            ToggleRecordingForActiveCommand.NotifyCanExecuteChanged();
            SplitRightCommand.NotifyCanExecuteChanged();
            SplitDownCommand.NotifyCanExecuteChanged();
            SplitSftpRightCommand.NotifyCanExecuteChanged();
            SplitSftpDownCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ActiveSplit));
            OnPropertyChanged(nameof(IsActiveRecording));
            if (_watchedTab is not null)
                _watchedTab.PropertyChanged -= OnActiveTabPropertyChanged;
            _watchedTab = tab;
            if (_watchedTab is not null)
                _watchedTab.PropertyChanged += OnActiveTabPropertyChanged;
            UpdateServerPanelTab();
            OnPropertyChanged(nameof(ActiveServerPanel));
            OnPropertyChanged(nameof(ActiveServerPanelIsProduction));
            OnPropertyChanged(nameof(ServerPanelTitle));
            WindowTitle = tab is null or WelcomeTabViewModel ? "sshelfy" : $"{tab.Title} · sshelfy";
        };

        Workspace.Open(new WelcomeTabViewModel(hosts.NewHostCommand, QuickConnectCommand, ShowAboutCommand));
        _paletteActions = BuildPaletteActions(hosts, snippets, history, recordings);
        foreach (var layout in settings.Current.Layouts)
            Layouts.Add(layout);
        RefreshPaletteActions();
        _ = DetectLocalShellsAsync();
    }

    // ---------------------------------------------------------------- local terminals

    private readonly Sshelfy.Core.Terminal.ILocalShellLauncher _localShells;
    private readonly List<PaletteAction> _paletteActions;

    /// <summary>Shells found on this machine; the first is the default for Ctrl+Shift+T.</summary>
    public ObservableCollection<Sshelfy.Core.Terminal.LocalShellProfile> LocalShells { get; } = [];

    public bool HasLocalShells => LocalShells.Count > 0;

    private async Task DetectLocalShellsAsync()
    {
        if (!_localShells.IsSupported)
            return;
        foreach (var shell in await _localShells.DetectAsync())
            LocalShells.Add(shell);
        OnPropertyChanged(nameof(HasLocalShells));
        NewLocalTerminalCommand.NotifyCanExecuteChanged();
        RefreshPaletteActions();
    }

    /// <summary>The fixed actions plus one per local shell and per saved layout.</summary>
    private void RefreshPaletteActions()
    {
        var actions = new List<PaletteAction>(_paletteActions);
        actions.InsertRange(0, LocalShells.Select(s => new PaletteAction(Loc.F("New terminal: {0}", s.Name), AppIcon.Terminal, () => _launcher.OpenLocalAsync(s))));
        actions.AddRange(Layouts.Select(l => new PaletteAction(Loc.F("Open layout: {0}", l.Name), AppIcon.Columns2, () => OpenLayout(l))));
        actions.AddRange(Layouts.Select(l => new PaletteAction(Loc.F("Delete layout: {0}", l.Name), AppIcon.Columns2, () => DeleteLayout(l))));
        CommandPalette.SetActions(actions);
    }

    // ---------------------------------------------------------------- layouts

    /// <summary>Named sets of tabs and splits (Settings.Layouts).</summary>
    public ObservableCollection<SavedLayout> Layouts { get; } = [];

    public bool HasLayouts => Layouts.Count > 0;

    [RelayCommand]
    private async Task SaveLayout()
    {
        var tabs = _layouts.Capture();
        if (tabs.Count == 0)
        {
            StatusBar.Set(Loc.T("Open saved hosts or local terminals first: other tabs are not kept in a layout."), StatusLevel.Error);
            return;
        }

        var name = await Dialogs.PromptAsync(Loc.T("Save layout"), Loc.T("Name"), Loc.F("Layout {0}", Layouts.Count + 1));
        if (string.IsNullOrWhiteSpace(name))
            return;

        name = name.Trim();
        var layout = new SavedLayout(name, tabs);
        _settings.Update(s => s with { Layouts = [.. s.Layouts.Where(l => l.Name != name), layout] });
        ReloadLayouts();
        StatusBar.Set(tabs.Count == 1 ? Loc.F("Saved layout {0} (1 tab)", name) : Loc.F("Saved layout {0} ({1} tabs)", name, tabs.Count), StatusLevel.Ok);
    }

    [RelayCommand]
    private async Task OpenLayout(SavedLayout? layout)
    {
        if (layout is null)
            return;
        var opened = await _layouts.OpenAsync(layout.Tabs);
        if (opened == 0)
            StatusBar.Set(Loc.F("Nothing to open in {0}: its hosts were deleted.", layout.Name), StatusLevel.Error);
    }

    [RelayCommand]
    private async Task DeleteLayout(SavedLayout? layout)
    {
        if (layout is null || !await Dialogs.ConfirmAsync(Loc.T("Delete layout"), Loc.F("Delete the layout {0}? Hosts are not affected.", layout.Name), Loc.T("Delete"), isDestructive: true))
            return;
        _settings.Update(s => s with { Layouts = s.Layouts.Where(l => l.Name != layout.Name).ToList() });
        ReloadLayouts();
    }

    private void ReloadLayouts()
    {
        Layouts.Clear();
        foreach (var layout in _settings.Current.Layouts)
            Layouts.Add(layout);
        OnPropertyChanged(nameof(HasLayouts));
        RefreshPaletteActions();
    }

    private bool CanOpenLocal(Sshelfy.Core.Terminal.LocalShellProfile? shell) => shell is not null || LocalShells.Count > 0;

    /// <summary>Ctrl+Shift+T: a local terminal with the given shell, or the default one.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenLocal))]
    private Task NewLocalTerminal(Sshelfy.Core.Terminal.LocalShellProfile? shell) =>
        (shell ?? LocalShells.FirstOrDefault()) is { } chosen ? _launcher.OpenLocalAsync(chosen) : Task.CompletedTask;

    /// <summary>Telnet or a serial console in a terminal tab.</summary>
    [RelayCommand]
    private Task OpenTelnet() => OpenOtherConnectionAsync(serial: false);

    [RelayCommand]
    private Task OpenSerial() => OpenOtherConnectionAsync(serial: true);

    private async Task OpenOtherConnectionAsync(bool serial)
    {
        if (await Dialogs.ShowAsync(new OtherConnectionDialogViewModel(serial)) is { } profile)
            await _launcher.OpenLocalAsync(profile);
    }

    public CommandPaletteViewModel CommandPalette { get; }

    private readonly Sshelfy.Core.Backup.BackupService _backup;
    private readonly Sshelfy.Core.Backup.IBackupFile _backupFile;
    private readonly IVaultGate _vaultGate;

    [RelayCommand]
    private async Task ExportData()
    {
        var path = await Dialogs.ShowAsync(new ExportDataDialogViewModel(_backup, _backupFile, _files, _vaultGate, _vault));
        if (path is not null)
            StatusBar.Set(Loc.F("Exported to {0}", path), StatusLevel.Ok);
    }

    [RelayCommand]
    private async Task ImportData()
    {
        var result = await Dialogs.ShowAsync(new ImportDataDialogViewModel(_backup, _backupFile, _files, _vaultGate));
        if (result is not null)
        {
            StatusBar.Set(Loc.F("Imported {0}, replaced {1}, skipped {2}", result.Imported, result.Replaced, result.Skipped) +
                          (result.SecretsSkipped ? Loc.T(". Passwords and keys were not imported (vault locked)") : string.Empty), StatusLevel.Ok);
        }
    }

    [RelayCommand]
    private void OpenCommandPalette() => CommandPalette.Open();

    private List<PaletteAction> BuildPaletteActions(HostsSidebarViewModel hosts, SnippetsSidebarViewModel snippets, HistorySidebarViewModel history, RecordingsSidebarViewModel recordings)
    {
        static PaletteAction Command(string name, AppIcon icon, System.Windows.Input.ICommand command, string? shortcut = null) =>
            new(Loc.T(name), icon, async () =>
            {
                if (command is IAsyncRelayCommand async)
                    await async.ExecuteAsync(null);
                else
                    command.Execute(null);
            }, shortcut, () => command.CanExecute(null));

        PaletteAction Show(string name, AppIcon icon, SidebarSectionViewModel section) => new(name, icon, () =>
        {
            SelectedSection = section;
            IsSidebarOpen = true;
            return Task.CompletedTask;
        });

        PaletteAction Panel(string name, AppIcon icon, Action show) => new(name, icon, () =>
        {
            show();
            IsBottomPanelOpen = true;
            return Task.CompletedTask;
        });

        return
        [
            Command("New host", AppIcon.Server, hosts.NewHostCommand, Shortcuts.Text("NewHost")),
            Command(Loc.T("New group"), AppIcon.Folder, hosts.NewGroupCommand),
            Command("Quick connect", AppIcon.Zap, QuickConnectCommand, Shortcuts.Text("QuickConnect")),
            Command(Loc.T("Telnet connection"), AppIcon.RadioTower, OpenTelnetCommand),
            Command(Loc.T("Serial console"), AppIcon.Link, OpenSerialCommand),
            Command(Loc.T("Import hosts (SSH config, PuTTY, WinSCP, MobaXterm)"), AppIcon.FileText, hosts.ImportSshConfigCommand),
            Command(Loc.T("New snippet"), AppIcon.CodeXml, snippets.NewCommand),
            Command("Find in terminal", AppIcon.SquareTerminal, FindInTerminalCommand, Shortcuts.Text("FindInTerminal")),
            Command("Split terminal right", AppIcon.Columns2, SplitRightCommand, Shortcuts.Text("SplitRight")),
            Command("Split terminal down", AppIcon.Rows2, SplitDownCommand, Shortcuts.Text("SplitDown")),
            Command("Open SFTP to the right", AppIcon.FolderTree, SplitSftpRightCommand, Shortcuts.Text("SplitSftpRight")),
            Command(Loc.T("Open SFTP below"), AppIcon.FolderTree, SplitSftpDownCommand),
            Command(Loc.T("Save open tabs as a layout"), AppIcon.Columns2, SaveLayoutCommand),
            Command(Loc.T("Record session / stop recording"), AppIcon.ScrollText, ToggleRecordingForActiveCommand),
            Command(Loc.T("Browse files on this host (SFTP)"), AppIcon.FolderTree, OpenSftpForActiveCommand),
            Command("Close tab or pane", AppIcon.SquareTerminal, Workspace.CloseActiveCommand, Shortcuts.Text("CloseTab")),
            Command("Next tab", AppIcon.SquareTerminal, Workspace.NextTabCommand, Shortcuts.Text("NextTab")),
            Command("Previous tab", AppIcon.SquareTerminal, Workspace.PreviousTabCommand, Shortcuts.Text("PreviousTab")),
            Show(Loc.T("Show hosts"), AppIcon.Server, hosts),
            Show(Loc.T("Show snippets"), AppIcon.CodeXml, snippets),
            Show(Loc.T("Show command history"), AppIcon.History, history),
            Show(Loc.T("Show recordings"), AppIcon.ScrollText, recordings),
            Panel(Loc.T("Show transfers"), AppIcon.ArrowLeftRight, BottomPanel.ShowTransfers),
            Panel(Loc.T("Show tunnels"), AppIcon.Zap, BottomPanel.ShowTunnels),
            Panel(Loc.T("Show activity log"), AppIcon.Activity, BottomPanel.ShowActivity),
            Command("Toggle sidebar", AppIcon.Settings, ToggleSidebarCommand, Shortcuts.Text("ToggleSidebar")),
            Command("Toggle bottom panel", AppIcon.Settings, ToggleBottomPanelCommand, Shortcuts.Text("ToggleBottomPanel")),
            Command("Toggle server panel", AppIcon.Activity, ToggleServerPanelCommand, Shortcuts.Text("ToggleServerPanel")),
            Command(Loc.T("Switch theme (system / light / dark)"), AppIcon.SunMoon, CycleThemeCommand),
            Command(Loc.T("Lock or unlock the vault"), AppIcon.Lock, ToggleVaultCommand),
            Command("Open settings", AppIcon.Settings, OpenSettingsCommand, Shortcuts.Text("Settings")),
            Command(Loc.T("Export data (backup)"), AppIcon.Download, ExportDataCommand),
            Command(Loc.T("Import data from a backup"), AppIcon.Upload, ImportDataCommand),
            Command(Loc.T("About sshelfy"), AppIcon.Settings, ShowAboutCommand),
            Command(Loc.T("Report a problem"), AppIcon.Settings, ReportProblemCommand),
        ];
    }

    public WorkspaceViewModel Workspace { get; }

    public HostsSidebarViewModel Hosts { get; }

    public DialogHostViewModel Dialogs { get; }

    public StatusBarViewModel StatusBar { get; }

    public BottomPanelViewModel BottomPanel { get; }

    public ObservableCollection<SidebarSectionViewModel> Sections { get; }

    public double SidebarMinWidth => MinSidebarWidth;
    public double SidebarMaxWidth => MaxSidebarWidth;
    public double BottomPanelMinHeight => MinBottomHeight;
    public double BottomPanelMaxHeight => MaxBottomHeight;

    [ObservableProperty]
    public partial SidebarSectionViewModel? SelectedSection { get; set; }

    [ObservableProperty]
    public partial bool IsSidebarOpen { get; set; }

    [ObservableProperty]
    public partial double SidebarWidth { get; set; }

    [ObservableProperty]
    public partial bool IsBottomPanelOpen { get; set; }

    [ObservableProperty]
    public partial double BottomPanelHeight { get; set; }

    private const double MinServerPanelWidth = 240;
    private const double MaxServerPanelWidth = 520;

    public double ServerPanelMinWidth => MinServerPanelWidth;
    public double ServerPanelMaxWidth => MaxServerPanelWidth;

    /// <summary>The panel on the right with the resources of the active tab's server.</summary>
    [ObservableProperty]
    public partial bool IsServerPanelOpen { get; set; }

    [ObservableProperty]
    public partial double ServerPanelWidth { get; set; }

    private TabViewModel? _serverPanelTab;

    public ServerPanelViewModel? ActiveServerPanel => Workspace.ActiveTab?.ServerPanel;

    /// <summary>The panel shows a production server: it carries the terminal's red bar too.</summary>
    public bool ActiveServerPanelIsProduction => IsServerPanelOpen && Workspace.ActiveTab is { ServerPanel: not null, IsProduction: true };

    public string ServerPanelTitle => Workspace.ActiveTab is { ServerPanel: not null } tab ? tab.Title : Loc.T("Server");

    /// <summary>Only the tab the panel shows reads the server's details.</summary>
    private void UpdateServerPanelTab()
    {
        var tab = IsServerPanelOpen ? Workspace.ActiveTab : null;
        if (_serverPanelTab is not null && _serverPanelTab != tab)
            _serverPanelTab.WantsServerDetails = false;
        _serverPanelTab = tab;
        if (tab is not null)
            tab.WantsServerDetails = true;
    }

    public AppIcon ThemeIcon => _theme.Current switch
    {
        AppTheme.Light => AppIcon.Sun,
        AppTheme.Dark => AppIcon.Moon,
        _ => AppIcon.SunMoon,
    };

    public string ThemeLabel => _theme.Current switch
    {
        AppTheme.Light => Loc.T("Light"),
        AppTheme.Dark => Loc.T("Dark"),
        _ => Loc.T("System"),
    };

    [ObservableProperty]
    public partial string WindowTitle { get; private set; } = "sshelfy";

    public bool IsVaultUnlocked => _vault.State == VaultState.Unlocked;

    public string VaultTooltip => _vault.State switch
    {
        VaultState.Unlocked => Loc.T("Vault unlocked. Click to lock"),
        VaultState.Locked => Loc.T("Vault locked. Click to unlock"),
        _ => Loc.T("Set a master password to store secrets"),
    };

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void ToggleBottomPanel() => IsBottomPanelOpen = !IsBottomPanelOpen;

    [RelayCommand]
    private void ToggleServerPanel() => IsServerPanelOpen = !IsServerPanelOpen;

    [RelayCommand]
    private void FindInTerminal() => Workspace.ActiveTerminal?.Search.Open();

    /// <summary>Clicking the active rail item collapses the sidebar, like in most IDEs.</summary>
    [RelayCommand]
    private void ActivateSection(SidebarSectionViewModel section)
    {
        if (SelectedSection == section && IsSidebarOpen)
        {
            IsSidebarOpen = false;
            return;
        }

        SelectedSection = section;
        IsSidebarOpen = true;
    }

    [RelayCommand]
    private void CycleTheme()
    {
        var next = _theme.Current switch
        {
            AppTheme.System => AppTheme.Light,
            AppTheme.Light => AppTheme.Dark,
            _ => AppTheme.System,
        };
        _theme.Apply(next);
        StatusBar.Set(Loc.F("Theme: {0}", ThemeLabel));
    }

    [RelayCommand]
    private async Task ToggleVault()
    {
        if (_vault.State == VaultState.Unlocked)
        {
            _vault.Lock();
            StatusBar.Set(Loc.T("Vault locked"));
            return;
        }

        if (await Dialogs.ShowAsync(new VaultDialogViewModel(_vault)))
            StatusBar.Set(Loc.T("Vault unlocked"), StatusLevel.Ok);
    }

    [RelayCommand]
    private Task QuickConnect() => _launcher.QuickConnectAsync();

    /// <summary>Asks before quitting while work would be lost, then remembers the open tabs.</summary>
    public async Task<bool> CanCloseAsync()
    {
        var sessions = Workspace.Terminals.Count(t => t.IsConnected) + Workspace.Tabs.Count(t => t is SftpTabViewModel { IsReady: true });
        var transfers = BottomPanel.ActiveCount;
        var unsaved = Workspace.Tabs.OfType<EditorTabViewModel>().Count(e => e.IsDirty);

        var parts = new List<string>();
        if (sessions > 0)
            parts.Add(sessions == 1 ? Loc.T("1 session is connected") : Loc.F("{0} sessions are connected", sessions));
        if (transfers > 0)
            parts.Add(transfers == 1 ? Loc.T("1 transfer is running") : Loc.F("{0} transfers are running", transfers));
        if (unsaved > 0)
            parts.Add(unsaved == 1 ? Loc.T("1 file has unsaved changes") : Loc.F("{0} files have unsaved changes", unsaved));

        if (parts.Count > 0)
        {
            var message = string.Join(", ", parts) + ". " + Loc.T("Quit sshelfy anyway?");
            message = char.ToUpperInvariant(message[0]) + message[1..];
            if (!await Dialogs.ConfirmAsync(Loc.T("Quit sshelfy"), message, Loc.T("Quit"), isDestructive: true))
                return false;
        }

        RememberOpenTabs();

        // Close sessions properly: recordings are finished and session ends reach the activity log.
        await Workspace.CloseAllAsync();
        return true;
    }

    /// <summary>
    /// Opens what sshelfy was started with: a saved host (by name or address) connects right away, anything else
    /// opens Quick connect filled in, so a link from a web page never connects without the user confirming it.
    /// </summary>
    public async Task OpenLaunchTargetAsync(IReadOnlyList<string> args)
    {
        if (Sshelfy.Core.Hosts.LaunchArguments.Target(args) is not { } target)
            return;
        if (Sshelfy.Core.Hosts.LaunchArguments.FindHost(_catalog.Hosts, target) is { } host)
            await _launcher.ConnectAsync(host);
        else
            await _launcher.QuickConnectAsync(target);
    }

    /// <summary>Reopens the tabs of the last session when the user enabled it.</summary>
    public async Task RestoreTabsAsync()
    {
        if (!_settings.Current.RestoreTabsOnStartup)
            return;

        await _layouts.OpenAsync(_settings.Current.LastSessionTabs);
    }

    private void RememberOpenTabs()
    {
        // Split tabs keep their panes.
        _settings.Update(s => s with { LastSessionTabs = _layouts.Capture() });
    }

    /// <summary>Opens the settings tab, or brings the open one to the front (it may sit in a split).</summary>
    private readonly Services.SyncCoordinator? _sync;
    private readonly UpdateInstaller? _installer;

    [RelayCommand]
    private void OpenSettings()
    {
        if (FindTab<SettingsTabViewModel>() is { } open)
            Workspace.Activate(open);
        else
            Workspace.Open(new SettingsTabViewModel(_settings, _theme, _vault, Dialogs, _shell, _logDirectory, _sessionLogs, _files, _terminalThemes, _sshLinks, _sync, Updates.ManagedByStore));
    }

    private static bool CanDropOnTerminal(FileDropRequest? request) =>
        request is { Paths.Count: > 0, Target: TerminalTabViewModel terminal } && (!terminal.IsLocal || terminal.IsExternalSsh);

    /// <summary>Files dropped on an SSH terminal go to its current folder over SFTP.</summary>
    [RelayCommand(CanExecute = nameof(CanDropOnTerminal))]
    private Task DropOnTerminal(FileDropRequest? request) =>
        request?.Target is TerminalTabViewModel terminal ? _launcher.UploadNextToAsync(terminal, request.Paths) : Task.CompletedTask;

    /// <summary>Puts the tab in a new group and asks for its name (cancelling keeps the suggested one).</summary>
    [RelayCommand]
    private async Task NewTabGroup(TabViewModel? tab)
    {
        if (Workspace.NewGroup(tab) is { } group)
            await RenameTabGroup(group);
    }

    [RelayCommand]
    private async Task RenameTabGroup(TabGroupViewModel? group)
    {
        if (group is null)
            return;
        var name = await Dialogs.PromptAsync(Loc.T("Name the group"), Loc.T("Name"), group.Name);
        if (!string.IsNullOrWhiteSpace(name))
            group.Name = name.Trim();
    }

    private TabViewModel? _watchedTab;

    public bool IsActiveRecording => Workspace.ActiveTab?.IsRecording == true;

    /// <summary>The active tab when it is split into panes (drives the broadcast toggle).</summary>
    public SplitTabViewModel? ActiveSplit => Workspace.ActiveTab as SplitTabViewModel;

    /// <summary>Turns broadcast typing on or off; turning it on over production servers asks first.</summary>
    [RelayCommand]
    private async Task ToggleBroadcast()
    {
        if (ActiveSplit is not { } split)
            return;
        if (!split.IsBroadcast)
        {
            var production = split.Terminals.Where(t => t.IsProduction).Select(t => t.Host.DisplayName).Distinct().ToList();
            if (production.Count > 0 && !await Dialogs.ConfirmAsync(
                    Loc.T("Broadcast to production"),
                    Loc.F("Typing will go to all {0} terminals in this tab, including production: {1}.", split.Terminals.Count(), string.Join(", ", production)),
                    Loc.T("Broadcast"), isDestructive: true))
            {
                split.RefreshBroadcast();
                return;
            }
        }
        split.IsBroadcast = !split.IsBroadcast;
    }

    private void OnActiveTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.IsRecording))
            OnPropertyChanged(nameof(IsActiveRecording));
        else if (e.PropertyName == nameof(TabViewModel.ServerPanel))
        {
            UpdateServerPanelTab();
            OnPropertyChanged(nameof(ActiveServerPanel));
            OnPropertyChanged(nameof(ActiveServerPanelIsProduction));
            OnPropertyChanged(nameof(ServerPanelTitle));
        }
        else if (e.PropertyName == nameof(TabViewModel.Title))
            OnPropertyChanged(nameof(ServerPanelTitle));
        else if (e.PropertyName == nameof(TabViewModel.IsProduction))
            OnPropertyChanged(nameof(ActiveServerPanelIsProduction));
    }

    private bool CanToggleRecordingForActive => Workspace.ActiveTerminal is not null;

    [RelayCommand(CanExecute = nameof(CanToggleRecordingForActive))]
    private Task ToggleRecordingForActive() =>
        Workspace.ActiveTerminal is { } terminal ? terminal.ToggleRecording() : Task.CompletedTask;

    private bool CanOpenSftpForActive => Workspace.ActiveTerminal is { IsLocal: false } or { IsExternalSsh: true };

    /// <summary>Opens a file browser for the host of the active terminal.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenSftpForActive))]
    private Task OpenSftpForActive() =>
        Workspace.ActiveTerminal is { } terminal ? _launcher.OpenSftpAsync(terminal.Host, terminal.KnownPassword, terminal.WorkingDirectory) : Task.CompletedTask;

    private TabViewModel? SplitSource(TabViewModel? pane) =>
        (pane ?? Workspace.ActivePane) is { } source and (TerminalTabViewModel or SftpTabViewModel) ? source : null;

    private bool CanSplit(TabViewModel? pane) => SplitSource(pane) is not null;

    /// <summary>Opens a terminal to the host of <paramref name="pane"/> (default: the focused terminal or SFTP pane) next to it.</summary>
    [RelayCommand(CanExecute = nameof(CanSplit))]
    private Task SplitRight(TabViewModel? pane) =>
        SplitSource(pane) is { } source ? _launcher.SplitAsync(source, sideBySide: true) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanSplit))]
    private Task SplitDown(TabViewModel? pane) =>
        SplitSource(pane) is { } source ? _launcher.SplitAsync(source, sideBySide: false) : Task.CompletedTask;

    private TerminalTabViewModel? SftpSplitSource(TabViewModel? pane) =>
        (pane ?? Workspace.ActivePane) is TerminalTabViewModel terminal && (!terminal.IsLocal || terminal.IsExternalSsh) ? terminal : null;

    private bool CanSplitSftp(TabViewModel? pane) => SftpSplitSource(pane) is not null;

    [RelayCommand(CanExecute = nameof(CanSplitSftp))]
    private Task SplitSftpRight(TabViewModel? pane) =>
        SftpSplitSource(pane) is { } terminal ? _launcher.SplitSftpAsync(terminal, sideBySide: true) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanSplitSftp))]
    private Task SplitSftpDown(TabViewModel? pane) =>
        SftpSplitSource(pane) is { } terminal ? _launcher.SplitSftpAsync(terminal, sideBySide: false) : Task.CompletedTask;

    partial void OnSelectedSectionChanged(SidebarSectionViewModel? value) => UpdateSectionHighlight();

    partial void OnIsSidebarOpenChanged(bool value)
    {
        UpdateSectionHighlight();
        _settings.Update(s => s with { IsSidebarOpen = value });
    }

    partial void OnSidebarWidthChanged(double value) => _settings.Update(s => s with { SidebarWidth = value });

    partial void OnIsBottomPanelOpenChanged(bool value) => _settings.Update(s => s with { IsBottomPanelOpen = value });

    partial void OnBottomPanelHeightChanged(double value) => _settings.Update(s => s with { BottomPanelHeight = value });

    partial void OnIsServerPanelOpenChanged(bool value)
    {
        _settings.Update(s => s with { IsServerPanelOpen = value });
        UpdateServerPanelTab();
        OnPropertyChanged(nameof(ActiveServerPanelIsProduction));
    }

    partial void OnServerPanelWidthChanged(double value) => _settings.Update(s => s with { ServerPanelWidth = value });

    private void UpdateSectionHighlight()
    {
        // Called from property setters during construction, before Sections exists.
        if (Sections is null)
            return;
        foreach (var section in Sections)
            section.IsSelected = IsSidebarOpen && section == SelectedSection;
    }

    private void OnVaultStateChanged()
    {
        OnPropertyChanged(nameof(IsVaultUnlocked));
        OnPropertyChanged(nameof(VaultTooltip));
    }
}
