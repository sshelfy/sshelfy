using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.Core.Services;

namespace Sshelfy.App.ViewModels.Tabs;

/// <summary>A newer release in its own tab: its notes (Markdown), and installing it in place, or its release page.</summary>
public sealed partial class UpdateTabViewModel : TabViewModel
{
    private readonly Func<IProgress<double>, Task> _install;
    private readonly Action _restart;
    private readonly IShellIntegration _shell;

    /// <param name="whyNot">Why installing in place is not possible; null when it is.</param>
    /// <param name="install">Downloads, checks and puts the new build in place.</param>
    /// <param name="restart">Starts the new build and closes this one.</param>
    public UpdateTabViewModel(ReleaseInfo release, string? whyNot, Func<IProgress<double>, Task> install, Action restart, IShellIntegration shell)
    {
        Release = release;
        _install = install;
        _restart = restart;
        _shell = shell;
        Problem = whyNot;
        CanInstall = whyNot is null;
        Title = $"sshelfy {release.Version}";
    }

    public ReleaseInfo Release { get; }

    public override AppIcon Icon => AppIcon.Download;

    public override bool CanClose => !IsInstalling;

    public string Heading => $"sshelfy {Release.Version}";

    public string Intro => Loc.F("You have {0}. Version {1} is available.", AppInfo.Version, Release.Version);

    public string Notes => string.IsNullOrWhiteSpace(Release.Notes) ? Loc.T("No release notes.") : Release.Notes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool CanInstall { get; private set; }

    /// <summary>Why the update cannot be installed from here, or why it failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool IsInstalling { get; private set; }

    [RelayCommand]
    private void OpenReleasePage() => _shell.OpenUrl(Release.Url);

    [RelayCommand]
    private void OpenLink(string? url)
    {
        if (!string.IsNullOrEmpty(url))
            _shell.OpenUrl(url);
    }

    private bool CanRunInstall => CanInstall && !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanRunInstall))]
    private async Task Install()
    {
        IsInstalling = true;
        Problem = null;
        Progress = 0;
        try
        {
            await _install(new Progress<double>(p => Progress = p * 100));
            _restart();
        }
        catch (UpdateInstallException ex)
        {
            Problem = Loc.M(ex.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }
}
