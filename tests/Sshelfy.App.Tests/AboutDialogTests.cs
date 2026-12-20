using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Services;

namespace Sshelfy.App.Tests;

public sealed class AboutDialogTests
{
    private sealed class NewerRelease : IUpdateChecker
    {
        public Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ReleaseInfo?>(new ReleaseInfo("99.0.0", "https://example.invalid/release", null));
    }

    private sealed class Browser : IShellIntegration
    {
        public List<string> OpenedUrls { get; } = [];

        public void OpenFolder(string path)
        {
        }

        public void Reveal(string path)
        {
        }

        public void OpenFile(string path)
        {
        }

        public void OpenUrl(string url) => OpenedUrls.Add(url);
    }

    [AvaloniaFact]
    public async Task Update_installs_through_the_update_dialog_instead_of_opening_the_release_page()
    {
        var services = Bootstrapper.BuildServices();
        var updates = new UpdateService(new NewerRelease(), services.GetRequiredService<ISettingsService>());
        var shell = new Browser();
        var about = new AboutDialogViewModel(shell, "data", updates);

        await about.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(about.IsUpdateAvailable);

        about.InstallUpdateCommand.Execute(null);
        Assert.Equal(true, await about.Completion); // the shell shows the update dialog next
        Assert.Empty(shell.OpenedUrls);
    }

    [AvaloniaFact]
    public async Task Done_closes_without_an_update()
    {
        var about = new AboutDialogViewModel(new NoShell(), "data");
        about.DoneCommand.Execute(null);
        Assert.Equal(false, await about.Completion);
    }
}
