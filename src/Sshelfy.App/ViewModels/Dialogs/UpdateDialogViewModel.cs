using Sshelfy.App.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Services;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <summary>A newer release: its notes, and installing it in place (or the release page when that is not possible).</summary>
public sealed partial class UpdateDialogViewModel : DialogViewModel<bool>
{
    private const int MaxNotes = 2000;

    private readonly ReleaseInfo _release;
    private readonly Func<IProgress<double>, Task> _install;
    private readonly Action _restart;
    private readonly IShellIntegration _shell;

    /// <param name="whyNot">Why installing in place is not possible; null when it is.</param>
    /// <param name="install">Downloads, checks and puts the new build in place.</param>
    /// <param name="restart">Starts the new build and closes this one.</param>
    public UpdateDialogViewModel(ReleaseInfo release, string? whyNot, Func<IProgress<double>, Task> install, Action restart, IShellIntegration shell)
    {
        _release = release;
        _install = install;
        _restart = restart;
        _shell = shell;
        Problem = whyNot;
        CanInstall = whyNot is null;
    }

    public override string Title => $"sshelfy {_release.Version}";

    public override double Width => 520;

    public string Intro => Loc.F("You have {0}. Version {1} is available.", AppInfo.Version, _release.Version);

    public string Notes => _release.Notes is { Length: > 0 } notes
        ? notes.Length > MaxNotes ? notes[..MaxNotes] + "…" : notes
        : Loc.T("No release notes.");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool CanInstall { get; private set; }

    /// <summary>Why the update cannot be installed from here, or why it failed.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial bool IsInstalling { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallText))]
    public partial bool IsInstalled { get; private set; }

    public string InstallText => IsInstalled ? Loc.T("Restart now") : Loc.T("Install and restart");

    [RelayCommand]
    private void OpenReleasePage() => _shell.OpenUrl(_release.Url);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task Install()
    {
        if (IsInstalled)
        {
            Close(true);
            _restart();
            return;
        }

        IsInstalling = true;
        IsBusy = true;
        Problem = null;
        try
        {
            await _install(new Progress<double>(p => Progress = p * 100));
            IsInstalled = true;
            Close(true);
            _restart();
        }
        catch (UpdateInstallException ex)
        {
            Problem = ex.Message;
        }
        finally
        {
            IsInstalling = false;
            IsBusy = false;
        }
    }
}
