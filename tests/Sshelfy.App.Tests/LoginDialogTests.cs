using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Sshelfy.App.Controls;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

/// <summary>Logins where the server asks: the dialog, the host setting, and what a session does when one fails.</summary>
public sealed class LoginDialogTests
{
    private static LoginRequest Browser { get; } = new("tester@web.example", "Open https://sso.example.org/#start/abc to log in.", [], KeyWasRejected: false);

    [AvaloniaFact]
    public async Task A_browser_login_opens_and_copies_the_link_and_closes_when_it_is_over()
    {
        var browser = new WebBrowser();
        var clipboard = new Clipboard();
        var dialog = new LoginDialogViewModel(Browser, browser, clipboard);
        var window = UiHelpers.Show(new LoginDialogView { DataContext = dialog });

        Assert.Empty(browser.Opened);
        Assert.Equal("Finish logging in with your browser", dialog.Title);
        Assert.DoesNotContain(window.FindAll<TextBlock>(), t => t.IsEffectivelyVisible && t.Text is "Your code" or "Full message from the server");
        var open = window.Find<Button>(b => b.Content is "Open in browser");
        var next = open.Background;
        window.Click(open);

        // The step is done: the button steps back, and the text says what sshelfy waits for.
        Assert.Equal("Open the page again", open.Content);
        Assert.NotEqual(next, open.Background);
        Assert.Contains(window.FindAll<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Waiting for the login in the browser");
        Assert.Equal(["https://sso.example.org/#start/abc"], browser.Opened);
        Assert.Null(clipboard.Text);

        var copy = window.Find<Button>(b => b.Content is "Copy link");
        window.Click(copy);
        Assert.Equal("https://sso.example.org/#start/abc", clipboard.Text);
        Assert.Equal("Copied", copy.Content);
        Assert.False(window.Find<Button>(b => b.Content is "Continue").IsEffectivelyVisible);
        Assert.False(dialog.Completion.IsCompleted);

        dialog.LoginOver();
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(await dialog.Completion));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("K7", "Open in browser", null)]
    [InlineData("FZAS-XNDN", "Copy the code and open the page", "FZAS-XNDN")]
    [InlineData("ABCDEFGHIJ-KLMNOPQRST", "Copy the code and open the page", "ABCDEFGHIJ-KLMNOPQRST")]
    public void The_code_stands_out_and_all_of_the_text_stays(string code, string button, string? copied)
    {
        const string Page = "https://sso.example.org/#start/abc";
        var text = $"Open the following URL in your browser and provide the code \"{code}\" to login: {Page}";
        var browser = new WebBrowser();
        var clipboard = new Clipboard();
        var dialog = new LoginDialogViewModel(new LoginRequest("tester@web.example", text, [], KeyWasRejected: false), browser, clipboard);
        var window = UiHelpers.Show(new LoginDialogView { DataContext = dialog }, width: dialog.Width);

        var shown = window.Find<SelectableTextBlock>(t => t.Text == code);
        Assert.True(shown.IsEffectivelyVisible);
        var (left, right) = (shown.TranslatePoint(default, window)!.Value.X, shown.TranslatePoint(new(shown.Bounds.Width, 0), window)!.Value.X);
        Assert.InRange(left, 24, dialog.Width);
        Assert.InRange(right, left, dialog.Width - 24);
        var message = Assert.Single(window.FindAll<LinkTextBlock>(), t => t.IsEffectivelyVisible);
        Assert.Equal(text, string.Concat(message.Inlines!.OfType<Run>().Select(r => r.Text)));

        window.Click(window.Find<Button>(b => b.Content as string == button));
        Assert.Equal([Page], browser.Opened);
        Assert.Equal(copied, clipboard.Text);

        // Opening it once more must not replace what the user copied since.
        clipboard.Text = "mine";
        window.Click(window.Find<Button>(b => b.Content is "Open the page again"));
        Assert.Equal([Page, Page], browser.Opened);
        Assert.Equal("mine", clipboard.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_link_in_the_text_opens_the_page_only()
    {
        const string Page = "https://sso.example.org/";
        var browser = new WebBrowser();
        var clipboard = new Clipboard();
        var dialog = new LoginDialogViewModel(new LoginRequest("tester@web.example", $"{Page} asks for the code ABCD-EFGH", [], KeyWasRejected: false), browser, clipboard);
        var window = UiHelpers.Show(new LoginDialogView { DataContext = dialog }, width: dialog.Width);
        var text = window.Find<LinkTextBlock>();
        var link = text.TranslatePoint(text.TextLayout.HitTestTextPosition(Page.Length / 2).Center, window)!.Value;

        window.MouseDown(link, MouseButton.Left);
        window.MouseUp(link, MouseButton.Left);

        Assert.Equal([Page], browser.Opened);
        Assert.Null(clipboard.Text);
        Assert.True(dialog.HasOpenedPage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Answers_are_typed_and_sent_with_enter()
    {
        var request = new LoginRequest("tester@web.example", string.Empty, [new("Token", IsSecret: false), new("PIN", IsSecret: true)], KeyWasRejected: true)
        {
            CertificateProblem = "The certificate expired on 2026-12-24 08:00.",
        };
        var dialog = new LoginDialogViewModel(request, new NoShell(), new NoClipboard());
        var window = UiHelpers.Show(new LoginDialogView { DataContext = dialog });
        await UiHelpers.SettleAsync();
        var boxes = window.FindAll<TextBox>().ToList();

        Assert.True(boxes[0].IsFocused);
        Assert.Equal('\0', boxes[0].PasswordChar);
        Assert.Equal('•', boxes[1].PasswordChar);
        Assert.Contains(window.FindAll<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "The server did not accept your key and offers another way to log in.");
        Assert.Contains(window.FindAll<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == request.CertificateProblem);
        window.Type(boxes[0], "T1");
        window.Type(boxes[1], "9999");
        window.Press(Key.Enter, physical: PhysicalKey.Enter);

        Assert.Equal(["T1", "9999"], Assert.IsAssignableFrom<IReadOnlyList<string>>(await dialog.Completion.WaitAsync(TimeSpan.FromSeconds(5))));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_question_goes_away_with_the_login_and_cancelling_is_told_apart()
    {
        var dialogs = new DialogHostViewModel();
        var prompt = new LoginPrompt(dialogs, new NoShell(), new NoClipboard());
        using var login = new CancellationTokenSource();

        var asking = prompt.AskAsync(Browser, login.Token);
        await UiHelpers.SettleAsync();
        Assert.IsType<LoginDialogViewModel>(dialogs.Current);
        await login.CancelAsync();
        await UiHelpers.SettleAsync();
        Assert.Empty((await asking)!);
        Assert.Null(dialogs.Current);

        asking = prompt.AskAsync(Browser, CancellationToken.None);
        await UiHelpers.SettleAsync();
        dialogs.Current!.Cancel();
        Assert.Null(await asking);

        // The server was faster than the dialog.
        Assert.Empty((await prompt.AskAsync(Browser, login.Token))!);
    }

    [AvaloniaFact]
    public async Task A_host_whose_server_asks_connects_without_a_question_first()
    {
        var vault = new FakeVault();
        var catalog = new HostCatalog(new MemoryHosts(), vault, new NoKeys());
        await catalog.InitializeAsync();
        var dialog = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), null, null, false)
        {
            Address = "web.example",
            Username = "deploy",
        };
        var window = UiHelpers.Show(new HostEditorDialogView { DataContext = dialog });
        window.Click(window.Find<RadioButton>(b => b.GroupName == "auth" && b.FindAll<TextBlock>().Any(t => t.Text == "Server asks")));
        Assert.True(dialog.IsServerAuth);
        Assert.False(dialog.IsPasswordAuth);
        await dialog.SaveCommand.ExecuteAsync(null);
        window.Close();

        var host = Assert.Single(catalog.Hosts);
        Assert.True(host.ServerAsks);
        Assert.False(host.UsesPassword);
        var dialogs = new ScriptedDialogs();
        var target = await new ConnectionResolver(catalog, vault, new OpenVaultGate(), dialogs).ResolveAsync(host);
        Assert.NotNull(target);
        Assert.Null(target.Password);
        Assert.Empty(dialogs.Shown);

        var edit = new HostEditorDialogViewModel(catalog, new ScriptedDialogs(), new OpenVaultGate(), new NoFiles(), new NoAgent(), host, null, false);
        Assert.True(edit.IsServerAuth);
        edit.IsPasswordAuth = true;
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.False(catalog.Hosts[0].ServerAsks);
    }

    [AvaloniaTheory]
    [InlineData("Connect", true)]
    [InlineData("Unlock", false)]
    public void Only_a_login_password_may_be_left_empty(string confirmText, bool expected) =>
        Assert.Equal(expected, new CredentialPromptDialogViewModel("deploy@web", true, null, confirmText: confirmText).SubmitCommand.CanExecute(null));

    [AvaloniaTheory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task The_password_is_asked_for_again_only_when_it_was_the_problem(bool userTookPart, int attempts)
    {
        var server = new Refusing(userTookPart);
        var tab = CreateTab(server, new HostProfile { Address = "web.example", Username = "deploy" });

        await tab.ConnectAsync();

        Assert.Equal(attempts, server.Targets.Count);
        Assert.Equal("refused", tab.ErrorMessage);
        await tab.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task A_session_that_comes_back_by_itself_asks_nothing()
    {
        var status = new StatusBarViewModel();
        var server = new Refusing(userTookPart: true) { AcceptFirst = true };
        var tab = CreateTab(server, new HostProfile { Address = "web.example", Username = "deploy", ServerAsks = true }, status);
        await tab.ConnectAsync();
        Assert.True(Assert.Single(server.Targets).MayAskUser);

        server.Drop();
        for (var i = 0; i < 100 && (server.Targets.Count < 2 || tab.IsReconnecting); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            await UiHelpers.SettleAsync();
        }

        Assert.Equal([true, false], server.Targets.Select(t => t.MayAskUser));
        Assert.False(tab.IsReconnecting);
        Assert.Equal("refused", status.Message);
        await tab.DisposeAsync();
    }

    private static TerminalTabViewModel CreateTab(ISshConnectionFactory server, HostProfile host, StatusBarViewModel? status = null) =>
        new(host, null, server, new DirectResolver(), new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys()), new MemorySettings(), status ?? new StatusBarViewModel(),
            new NoLogs(), new ScriptedDialogs(), new OpenVaultGate(), new NoActivity());

    private sealed class WebBrowser : IShellIntegration
    {
        public List<string> Opened { get; } = [];

        public void OpenFolder(string path) => throw new NotSupportedException();

        public void Reveal(string path) => throw new NotSupportedException();

        public void OpenFile(string path) => throw new NotSupportedException();

        public void OpenUrl(string url) => Opened.Add(url);
    }

    private sealed class Clipboard : IClipboardService
    {
        public string? Text { get; set; }

        public Task SetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }

    /// <summary>Refuses logins, except the first one when told so.</summary>
    private sealed class Refusing(bool userTookPart) : ISshConnectionFactory, ISshConnection, IShellChannel
    {
        public bool AcceptFirst { get; init; }

        public List<ConnectionTarget> Targets { get; } = [];

        public Task<ISshConnection> ConnectAsync(ConnectionTarget target, CancellationToken cancellationToken = default)
        {
            Targets.Add(target);
            return AcceptFirst && Targets.Count == 1
                ? Task.FromResult<ISshConnection>(this)
                : Task.FromException<ISshConnection>(new SshAuthenticationFailedException("refused") { UserTookPart = userTookPart });
        }

        public void Drop() => Disconnected?.Invoke(this, "The network went away.");

        public bool IsConnected => true;

        public string? CipherName => null;

        public event EventHandler<string?>? Disconnected;

        public event Action<byte[]>? DataReceived { add { } remove { } }

        public event EventHandler? Closed { add { } remove { } }

        public Task<IShellChannel> OpenShellAsync(int columns, int rows, CancellationToken cancellationToken = default) => Task.FromResult<IShellChannel>(this);

        public Task<IPortForward> StartForwardAsync(PortForwardRule rule, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SshCommandResult> RunCommandAsync(string command, CancellationToken cancellationToken = default) => Task.FromResult(new SshCommandResult(1, string.Empty, string.Empty));

        public void Write(byte[] data)
        {
        }

        public void Resize(int columns, int rows)
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
