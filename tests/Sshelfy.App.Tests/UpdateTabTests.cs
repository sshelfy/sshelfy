using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.Controls;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Tabs;
using Sshelfy.Core.Services;

namespace Sshelfy.App.Tests;

public sealed class UpdateTabTests
{
    private const string Notes = """
        ### Hosts and connections

        - Hosts can have a color, tags and a `production` mark. The color shows in the host
          list and as a dot on the host's tabs.
        - See the [release page](https://example.com/notes) for **more**.
        """;

    private sealed class NewerRelease : IUpdateChecker
    {
        public Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ReleaseInfo?>(new ReleaseInfo("99.0.0", "https://example.invalid/release", Notes));
    }

    private sealed class Browser : IShellIntegration
    {
        public List<string> Opened { get; } = [];

        public void OpenFolder(string path)
        {
        }

        public void Reveal(string path)
        {
        }

        public void OpenFile(string path)
        {
        }

        public void OpenUrl(string url) => Opened.Add(url);
    }

    [AvaloniaFact]
    public async Task A_found_release_opens_in_one_tab_with_its_notes_drawn_as_markdown()
    {
        var browser = new Browser();
        var services = Bootstrapper.BuildServices(s =>
        {
            s.AddSingleton<IUpdateChecker>(new NewerRelease());
            s.AddSingleton<IShellIntegration>(browser);
        });
        var shell = services.GetRequiredService<ShellViewModel>();
        Assert.Equal(UpdateCheckResult.Available, await shell.Updates.CheckNowAsync());

        shell.OpenUpdateCommand.Execute(null);
        var tab = Assert.IsType<UpdateTabViewModel>(shell.Workspace.ActiveTab);
        Assert.Equal("sshelfy 99.0.0", tab.Title);
        shell.OpenUpdateCommand.Execute(null);
        Assert.Single(shell.Workspace.Tabs.OfType<UpdateTabViewModel>());

        var view = new UpdateTabView { DataContext = tab };
        UiHelpers.Show(view);
        await UiHelpers.SettleAsync();

        var markdown = view.Find<MarkdownView>();
        Assert.Equal(2, markdown.Children.Count); // the heading and the list
        var heading = Assert.IsType<MarkdownTextBlock>(markdown.Children[0]);
        Assert.Equal(FontWeight.SemiBold, heading.FontWeight);
        Assert.Equal("Hosts and connections", heading.Inlines!.Text);

        var items = markdown.FindAll<MarkdownTextBlock>().Skip(1).ToList();
        Assert.Equal(2, items.Count);
        Assert.Contains("in the host list and as a dot", items[0].Inlines!.Text); // the wrapped line is joined

        var link = Assert.Single(items[1].Links);
        Assert.Equal("https://example.com/notes", link.Url);
        Assert.Equal("release page", items[1].Inlines!.Text!.Substring(link.Start, link.Length));
        var where = items[1].TextLayout.HitTestTextPosition(link.Start + 2);
        Assert.Equal(link.Url, items[1].LinkAt(where.Center));
        Assert.Null(items[1].LinkAt(items[1].TextLayout.HitTestTextPosition(1).Center));

        items[1].OpenLink!(link.Url);
        Assert.Equal(["https://example.com/notes"], browser.Opened);
    }

    [AvaloniaFact]
    public async Task Installing_reports_progress_and_shows_a_failure_in_the_tab()
    {
        var restarted = false;
        var fail = true;
        var tab = new UpdateTabViewModel(
            new ReleaseInfo("99.0.0", "https://example.invalid/release", null),
            whyNot: null,
            install: progress =>
            {
                progress.Report(0.5);
                return fail ? throw new UpdateInstallException("The download does not match the release checksum.") : Task.CompletedTask;
            },
            restart: () => restarted = true,
            new Browser());

        Assert.Equal("No release notes.", tab.Notes);
        await tab.InstallCommand.ExecuteAsync(null);
        Assert.Equal("The download does not match the release checksum.", tab.Problem);
        Assert.False(tab.IsInstalling);
        Assert.True(tab.CanClose);
        Assert.False(restarted);

        fail = false;
        await tab.InstallCommand.ExecuteAsync(null);
        Assert.Null(tab.Problem);
        Assert.True(restarted);
    }

    [AvaloniaFact]
    public void A_build_that_cannot_update_itself_says_why_and_offers_only_the_release_page()
    {
        var tab = new UpdateTabViewModel(new ReleaseInfo("99.0.0", "https://example.invalid/release", "Notes"),
            "This build cannot update itself.", _ => Task.CompletedTask, () => { }, new Browser());
        Assert.False(tab.InstallCommand.CanExecute(null));
        Assert.True(tab.HasProblem);
        Assert.True(tab.OpenReleasePageCommand.CanExecute(null));
    }
}
