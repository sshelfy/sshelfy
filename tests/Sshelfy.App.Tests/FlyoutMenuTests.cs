using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Terminal;

namespace Sshelfy.App.Tests;

public sealed class FlyoutMenuTests
{
    [AvaloniaFact]
    public async Task The_terminal_menu_runs_the_choice_and_closes()
    {
        var (window, shell) = await ShowAsync();
        var popup = await OpenMenuAsync(window, "Test shell");

        Choose(popup, "Test shell");
        await UiHelpers.SettleAsync();

        Assert.Equal("Test shell", Assert.IsType<TerminalTabViewModel>(shell.Workspace.ActiveTab).LocalShell?.Name);
        Assert.False(popup.IsOpen);
        await shell.Workspace.CloseAllAsync();
    }

    [AvaloniaFact]
    public async Task The_terminal_menu_closes_before_a_dialog_opens_under_it()
    {
        var (window, shell) = await ShowAsync();
        var popup = await OpenMenuAsync(window, "Test shell");

        Choose(popup, "Telnet…");
        await UiHelpers.SettleAsync();

        Assert.IsType<OtherConnectionDialogViewModel>(shell.Dialogs.Current);
        Assert.False(popup.IsOpen);
    }

    private static async Task<(ShellWindow Window, ShellViewModel Shell)> ShowAsync()
    {
        var services = Bootstrapper.BuildServices(s => s.AddSingleton<ILocalShellLauncher, OneShell>());
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        await UiHelpers.SettleAsync();
        return (window, shell);
    }

    /// <summary>Opens the flyout that offers the given entry, with a click on its button.</summary>
    private static async Task<Popup> OpenMenuAsync(ShellWindow window, string entry)
    {
        foreach (var button in window.FindAll<Button>().Where(b => b is { Flyout: Flyout, IsEffectivelyVisible: true }).ToList())
        {
            window.Click(button);
            await UiHelpers.SettleAsync();
            var content = (Control)((Flyout)button.Flyout!).Content!;
            if (content.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == entry))
                return content.FindLogicalAncestorOfType<Popup>()!;
            button.Flyout!.Hide();
        }

        throw new InvalidOperationException($"No menu offers \"{entry}\".");
    }

    private static void Choose(Popup popup, string entry)
    {
        var text = popup.Child!.Find<TextBlock>(t => t.Text == entry);
        TopLevel.GetTopLevel(text)!.Click(text);
    }

    private sealed class OneShell : ILocalShellLauncher
    {
        public bool IsSupported => true;

        public Task<IReadOnlyList<LocalShellProfile>> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LocalShellProfile>>([new("test", "Test shell", "test")]);

        public Task<IShellChannel> StartAsync(LocalShellProfile profile, int columns, int rows, string? workingDirectory = null, CancellationToken cancellationToken = default) =>
            throw new LocalShellException("Not started in this test.");
    }
}
