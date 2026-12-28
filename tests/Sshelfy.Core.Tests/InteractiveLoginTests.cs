using System.Diagnostics;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Ssh;

namespace Sshelfy.Core.Tests;

/// <summary>Logging in by what the server asks: browser links, one-time codes, and how long all of it may take.</summary>
public sealed class InteractiveLoginTests
{
    private const string BrowserText = "Open the following URL in your browser and provide the code \"K7\" to login: https://sso.example.org/#start/abc";

    private static readonly string TestKey = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "test_ed25519"));

    private static ConnectionTarget Target(FakeSshServer server, string? password = null, string? key = null, int timeout = 15) => new()
    {
        Address = "127.0.0.1",
        Port = server.Port,
        Username = "tester",
        Password = password,
        PrivateKey = key,
        ConnectTimeoutSeconds = timeout,
    };

    private static async Task ConnectAsync(ConnectionTarget target, ILoginPrompt? prompt, CancellationToken cancellationToken = default)
    {
        await using var connection = await new SshNetConnectionFactory(new TrustAll(), login: prompt).ConnectAsync(target, cancellationToken);
        Assert.True(connection.IsConnected);
    }

    [Fact]
    public async Task A_link_is_shown_while_the_server_waits_longer_than_the_connect_timeout()
    {
        await using var server = new FakeSshServer(async login =>
        {
            Assert.Empty(await login.AskAsync(BrowserText));
            await Task.Delay(2500);
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt();

        await ConnectAsync(Target(server, timeout: 1), prompt);

        var request = Assert.Single(prompt.Requests);
        Assert.Equal(BrowserText, request.Message);
        Assert.Empty(request.Questions);
        Assert.Equal("https://sso.example.org/#start/abc", Assert.Single(request.Links).AbsoluteUri);
        Assert.Equal($"tester@127.0.0.1:{server.Port}", request.Endpoint);
        await prompt.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_text_the_server_moves_on_from_at_once_is_not_shown()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("Welcome.");
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt();

        await ConnectAsync(Target(server), prompt);

        Assert.Empty(prompt.Requests);
    }

    [Fact]
    public async Task The_saved_password_answers_the_password_and_the_user_the_code()
    {
        string[] answers = [];
        await using var server = new FakeSshServer(async login =>
        {
            answers = [.. await login.AskAsync("", ("Password: ", false)), .. await login.AskAsync("", ("Verification code: ", false))];
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt(["123456"]);

        await ConnectAsync(Target(server, password: "secret"), prompt);

        Assert.Equal(["secret", "123456"], answers);
        Assert.Equal([new LoginQuestion("Verification code", IsSecret: true)], Assert.Single(prompt.Requests).Questions);
    }

    [Fact]
    public async Task Several_questions_at_once_leave_only_the_unknown_ones_to_the_user()
    {
        string[] answers = [];
        await using var server = new FakeSshServer(async login =>
        {
            answers = await login.AskAsync("Two steps", ("Token: ", true), ("tester's password: ", false), ("PIN: ", false));
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt(["T1", "9999"]);

        await ConnectAsync(Target(server, password: "secret"), prompt);

        Assert.Equal(["T1", "secret", "9999"], answers);
        Assert.Equal([new LoginQuestion("Token", false), new LoginQuestion("PIN", true)], Assert.Single(prompt.Requests).Questions);
    }

    [Fact]
    public async Task A_password_that_is_asked_for_again_is_not_repeated()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Password: ", false));
            return (await login.AskAsync("", ("Password: ", false)))[0] == "right" ? FakeLoginResult.Accept : FakeLoginResult.Refuse;
        });

        await ConnectAsync(Target(server, password: "wrong"), new ScriptedPrompt(["right"]));
    }

    [Fact]
    public async Task A_code_is_asked_for_after_an_accepted_key()
    {
        await using var server = new FakeSshServer(async login =>
            (await login.AskAsync("", ("Verification code: ", false)))[0] == "123456" ? FakeLoginResult.Accept : FakeLoginResult.Refuse)
        {
            Key = FakeLoginResult.Partial,
        };
        var prompt = new ScriptedPrompt(["123456"]);

        await ConnectAsync(Target(server, key: TestKey), prompt);

        Assert.Equal(["publickey", "keyboard-interactive"], server.Tried);
        Assert.False(Assert.Single(prompt.Requests).KeyWasRejected);
    }

    [Fact]
    public async Task A_rejected_key_falls_back_to_the_browser()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync(BrowserText);
            await Task.Delay(1000);
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt();

        await ConnectAsync(Target(server, key: TestKey), prompt);

        Assert.True(Assert.Single(prompt.Requests).KeyWasRejected);
    }

    [Fact]
    public async Task An_expired_certificate_is_named_in_the_question_and_after_cancelling_it()
    {
        const string Problem = "The certificate expired on 2026-12-24 08:00.";
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Password: ", false));
            return FakeLoginResult.Refuse;
        });
        var prompt = new ScriptedPrompt((string[]?)null);

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(
            () => ConnectAsync(Target(server, key: TestKey) with { CertificateProblem = Problem }, prompt));

        Assert.Equal(Problem, Assert.Single(prompt.Requests).CertificateProblem);
        Assert.EndsWith(Problem, ex.Message);
    }

    [Fact]
    public async Task Cancelling_a_question_ends_the_login()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Code: ", false));
            return FakeLoginResult.Accept;
        });

        var ex = await Assert.ThrowsAsync<SshLoginCancelledException>(() => ConnectAsync(Target(server), new ScriptedPrompt((string[]?)null)));

        Assert.Equal("Connection cancelled.", ex.Message);
    }

    [Fact]
    public async Task Cancelling_the_browser_login_ends_it_at_once()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync(BrowserText);
            await Task.Delay(Timeout.Infinite, TestContext());
            return FakeLoginResult.Accept;
        });
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAsync<SshLoginCancelledException>(() => ConnectAsync(Target(server), new ScriptedPrompt((string[]?)null)));

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task Cancelling_after_a_rejected_key_still_says_that_the_key_does_not_work()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Password: ", false));
            return FakeLoginResult.Refuse;
        });

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => ConnectAsync(Target(server, key: TestKey), new ScriptedPrompt((string[]?)null)));

        Assert.StartsWith("Authentication failed for tester@127.0.0.1.", ex.Message);
    }

    [Fact]
    public async Task A_dialog_that_closes_after_the_connection_is_gone_does_no_harm()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Code: ", false));
            return FakeLoginResult.Accept;
        });
        using var tab = new CancellationTokenSource();
        var prompt = new ScriptedPrompt(waitForever: true) { ClosesAfter = TimeSpan.FromMilliseconds(300) };

        var connecting = ConnectAsync(Target(server), prompt, tab.Token);
        await prompt.Asked.WaitAsync(TimeSpan.FromSeconds(5));
        await tab.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);

        // SSH.NET goes on with the answer on a thread of its own, where an exception ends the whole process.
        await prompt.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200);
    }

    [Fact]
    public async Task Closing_the_tab_ends_a_login_that_waits_for_the_user()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync(BrowserText);
            await Task.Delay(Timeout.Infinite, TestContext());
            return FakeLoginResult.Accept;
        });
        using var tab = new CancellationTokenSource();
        var prompt = new ScriptedPrompt();
        var connecting = ConnectAsync(Target(server), prompt, tab.Token);
        await prompt.Asked.WaitAsync(TimeSpan.FromSeconds(10));

        await tab.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(8)));
        await prompt.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_wrong_answer_is_not_blamed_on_the_saved_password()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Password: ", false));
            await login.AskAsync("", ("Verification code: ", false));
            return FakeLoginResult.Refuse;
        });

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => ConnectAsync(Target(server, password: "secret"), new ScriptedPrompt(["000000"])));

        Assert.True(ex.UserTookPart);
        Assert.Equal($"The server did not accept the login for tester@127.0.0.1:{server.Port}.", ex.Message);
    }

    [Fact]
    public async Task A_wrong_password_is_reported_as_before()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync("", ("Password: ", false));
            return FakeLoginResult.Refuse;
        });
        var prompt = new ScriptedPrompt();

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => ConnectAsync(Target(server, password: "wrong"), prompt));

        Assert.False(ex.UserTookPart);
        Assert.StartsWith("Authentication failed for", ex.Message);
        Assert.Empty(prompt.Requests);
    }

    [Fact]
    public async Task The_servers_last_words_explain_a_refused_login()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync(BrowserText);
            await login.AskAsync("Error: you are not a member of \"ops\".");
            return FakeLoginResult.Refuse;
        });

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => ConnectAsync(Target(server), new ScriptedPrompt()));

        Assert.EndsWith(" It said: Error: you are not a member of \"ops\".", ex.Message);
    }

    [Fact]
    public async Task A_server_that_gives_up_waiting_closes_the_question()
    {
        await using var server = new FakeSshServer(async login =>
        {
            await Task.WhenAny(login.AskAsync("", ("Code: ", false)), Task.Delay(1000));
            return FakeLoginResult.Close;
        });
        var prompt = new ScriptedPrompt(waitForever: true);

        var ex = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(Target(server), prompt));

        Assert.Equal($"127.0.0.1:{server.Port} closed the connection before the login was finished.", ex.Message);
        await prompt.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_server_that_says_nothing_runs_into_the_connect_timeout()
    {
        await using var server = new FakeSshServer(async _ =>
        {
            await Task.Delay(Timeout.Infinite, TestContext());
            return FakeLoginResult.Accept;
        });
        var clock = Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(Target(server, timeout: 1), new ScriptedPrompt()));

        Assert.Equal($"Timed out connecting to 127.0.0.1:{server.Port}.", ex.Message);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(8));
    }

    [Theory]
    [InlineData(BrowserText, null)]
    [InlineData("", "Verification code: ")]
    public async Task Nobody_is_asked_when_a_session_reconnects_by_itself(string instruction, string? question)
    {
        await using var server = new FakeSshServer(async login =>
        {
            await login.AskAsync(instruction, question is null ? [] : [(question, false)]);
            return FakeLoginResult.Accept;
        });
        var prompt = new ScriptedPrompt(["1"]);

        var ex = await Assert.ThrowsAsync<SshAuthenticationFailedException>(() => ConnectAsync(Target(server) with { MayAskUser = false }, prompt));

        Assert.Empty(prompt.Requests);
        Assert.Contains("asks for more than the saved login", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Password: ", true)]
    [InlineData("(tester@web.example.com) Password:", true)]
    [InlineData("tester@newton's password: ", true)]
    [InlineData("Hasło: ", true)]
    [InlineData("Mot de passe : ", true)]
    [InlineData("New password: ", false)]
    [InlineData("One-time password (OATH) for `tester': ", false)]
    [InlineData("Verification code: ", false)]
    [InlineData("YubiKey for `tester': ", false)]
    [InlineData("Enter PASSCODE: ", false)]
    public void Password_questions_are_told_from_other_secrets(string prompt, bool expected) =>
        Assert.Equal(expected, ServerText.AsksForPassword(prompt));

    [Theory]
    [InlineData(BrowserText, "K7")]
    [InlineData("Sign in with code \"FZAS-XNDN\": https://sso.example.org/device", "FZAS-XNDN")]
    [InlineData("To sign in, open https://sso.example.org/device and enter the code ABCD12345 to authenticate.", "ABCD12345")]
    [InlineData("Visit https://sso.example.org/device\n\nCode: WX\n", "WX")]
    [InlineData("Otwórz https://sso.example.org i potwierdź kodem „H7”.", "H7")]
    [InlineData("Your code is 123-456. Open https://sso.example.org. Enter the code 123-456 there.", "123-456")]
    [InlineData("Open https://sso.example.org/?code=ABCDEF to log in.", null)]
    [InlineData("Open https://sso.example.org and enter the code below.", null)]
    [InlineData("Open https://sso.example.org, enter the code and click \"Next\".", null)]
    [InlineData("Enter the code https://sso.example.org/ABCD shows you.", null)]
    [InlineData("Code: AAAA for web, code: BBBB for db: https://sso.example.org", null)]
    [InlineData("Error code: 4711. See https://help.example.org", null)]
    [InlineData("Press 1 for a call. Code: ABCD", null)]
    public void The_code_for_the_web_page_is_found_only_when_it_is_certain(string message, string? expected) =>
        Assert.Equal(expected, LoginRequest.Create("tester@web", message, [], keyWasRejected: false).Code);

    [Fact]
    public void A_long_text_from_the_server_keeps_its_link()
    {
        var request = LoginRequest.Create("tester@web", new string('x', 8000) + "\nhttps://sso.example.org/", [], keyWasRejected: false);

        Assert.Single(request.Links);
        Assert.DoesNotContain('…', request.Message);
    }

    [Fact]
    public void Text_in_front_of_a_question_is_shown_above_it()
    {
        var request = LoginRequest.Create("tester@web", "Duo two-factor login",
            [("Enter a passcode or select one of the following options:\r\n\r\n 1. Duo Push\r\n\r\nPasscode or option (1-1): ", true)], keyWasRejected: false);

        Assert.Equal("Duo two-factor login\nEnter a passcode or select one of the following options:\n\n 1. Duo Push", request.Message);
        Assert.Equal([new LoginQuestion("Passcode or option (1-1)", false)], request.Questions);
    }

    [Fact]
    public void Control_characters_and_disguised_links_are_cleaned()
    {
        var request = LoginRequest.Create("tester@web", "\x1b[31mVisit\x1b[0m \u202ehttps://login.example.com/device\u202c. Or (http://10.0.0.1/a), not ftp://x\a", [], keyWasRejected: false);

        Assert.Equal("Visit https://login.example.com/device. Or (http://10.0.0.1/a), not ftp://x", request.Message);
        Assert.Equal(["https://login.example.com/device", "http://10.0.0.1/a"], request.Links.Select(l => l.AbsoluteUri));
    }

    private static CancellationToken TestContext() => new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

    /// <summary>Gives the prepared answers; without any it keeps the text open, like a user who is busy in the browser.</summary>
    private sealed class ScriptedPrompt : ILoginPrompt
    {
        private readonly Queue<string[]?> _answers;
        private readonly bool _waitForever;
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScriptedPrompt(params string[]?[] answers) => _answers = new Queue<string[]?>(answers);

        public ScriptedPrompt(bool waitForever)
            : this() => _waitForever = waitForever;

        public List<LoginRequest> Requests { get; } = [];

        public Task Asked => _asked.Task;

        /// <summary>What a real dialog needs to go away.</summary>
        public TimeSpan ClosesAfter { get; init; }

        /// <summary>The dialog was told that the login is over.</summary>
        public Task Closed => _closed.Task;

        public async Task<IReadOnlyList<string>?> AskAsync(LoginRequest request, CancellationToken loginOver)
        {
            Requests.Add(request);
            _asked.TrySetResult();
            if (_answers.TryDequeue(out var answers))
                return answers;

            Assert.True(_waitForever || request.Questions.Count == 0, "There is no answer for this question.");
            try
            {
                await Task.Delay(Timeout.Infinite, loginOver);
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(ClosesAfter);
                _closed.TrySetResult();
            }

            return [];
        }
    }

    private sealed class TrustAll : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(string address, int port, string algorithm, string fingerprint) => Task.FromResult(true);
    }
}
