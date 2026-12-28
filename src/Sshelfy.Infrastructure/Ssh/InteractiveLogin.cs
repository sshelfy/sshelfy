using Microsoft.Extensions.Logging;
using Renci.SshNet;
using Renci.SshNet.Common;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.Infrastructure.Ssh;

/// <summary>
/// Login by what the server asks (keyboard-interactive): the password, a one-time code, or nothing but a text with a
/// link to sign in with in the browser. SSH.NET gives a login method the connect timeout, the time the user needs
/// included, so the time is kept here: the server has the connect timeout to say something, and the user as long as the
/// server keeps the connection open.
/// </summary>
internal sealed class InteractiveLogin : KeyboardInteractiveAuthenticationMethod
{
    /// <summary>A text the server moves on from by itself is not worth a dialog that is gone at once.</summary>
    private static readonly TimeSpan NoticeDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>For the server to check an answer; it may be waiting for a tap on the user's phone.</summary>
    private static readonly TimeSpan CheckTime = TimeSpan.FromMinutes(2);

    private enum EndedBy
    {
        Nobody,
        User,
        Caller,
        Silence,
        NobodyToAsk,
    }

    private readonly ConnectionTarget _target;
    private readonly ILoginPrompt? _prompt;
    private readonly CancellationToken _cancellationToken;
    private readonly ILogger? _logger;
    private readonly Lock _sync = new();
    private Session? _session;
    private Timer? _silence;
    private CancellationTokenSource? _loginOver;
    private CancellationTokenSource? _notice;
    private EndedBy _endedBy;
    private bool _passwordUsed;
    private bool _userTookPart;
    private bool _isUserBusy;
    private string? _lastWords;

    public InteractiveLogin(ConnectionTarget target, ILoginPrompt? prompt, ILogger? logger, CancellationToken cancellationToken)
        : base(target.Username)
    {
        _target = target;
        _prompt = target.MayAskUser ? prompt : null;
        _logger = logger;
        _cancellationToken = cancellationToken;
        AuthenticationPrompt += (_, e) => Answer(e);
    }

    /// <summary>A key was tried and the server did not accept it (being asked for more after it was accepted is something else).</summary>
    public bool KeyWasRejected { get; set; }

    public override AuthenticationResult Authenticate(Session session)
    {
        var connectTimeout = session.ConnectionInfo.Timeout;
        session.ConnectionInfo.Timeout = Timeout.InfiniteTimeSpan;
        var loginOver = new CancellationTokenSource();
        using var silence = new Timer(_ => End(EndedBy.Silence));
        lock (_sync)
        {
            _session = session;
            _loginOver = loginOver;
            _silence = silence;
        }

        ExpectServerWithin(connectTimeout);
        using var cancelled = _cancellationToken.Register(() => End(EndedBy.Caller));
        try
        {
            return base.Authenticate(session);
        }
        finally
        {
            lock (_sync)
            {
                _session = null;
                _loginOver = null;
                _silence = null;
                _notice = null;
            }

            loginOver.Cancel();
            session.ConnectionInfo.Timeout = connectTimeout;
        }
    }

    /// <summary>Runs on a thread of its own for each message of the server; what it throws ends the login.</summary>
    private void Answer(AuthenticationPromptEventArgs e)
    {
        CancellationToken loginOver;
        lock (_sync)
        {
            if (_loginOver is null)
                throw new SshAuthenticationException("The login is over.");
            loginOver = _loginOver.Token;
            _notice?.Cancel();
            _notice = null;
            _isUserBusy = false;
        }

        ExpectServerWithin(null);
        foreach (var prompt in e.Prompts)
        {
            // Many servers (PAM) ask for the password this way only. It answers one question: asked again, it was not right.
            if (!_passwordUsed && !prompt.IsEchoed && !string.IsNullOrEmpty(_target.Password) && ServerText.AsksForPassword(prompt.Request))
            {
                prompt.Response = _target.Password;
                _passwordUsed = true;
            }
        }

        var open = e.Prompts.Where(p => p.Response is null).OrderBy(p => p.Id).ToList();
        var request = LoginRequest.Create(_target.Endpoint, e.Instruction, open.Select(p => (p.Request, p.IsEchoed)), KeyWasRejected)
            with { CertificateProblem = KeyWasRejected ? _target.CertificateProblem : null };
        if (open.Count > 0)
            AskUser(request, open, loginOver);
        else if (e.Prompts.Count == 0 && request.Message.Length > 0)
            ShowNotice(request, loginOver);
        else
            ExpectServerWithin(CheckTime);
    }

    private void AskUser(LoginRequest request, List<AuthenticationPrompt> open, CancellationToken loginOver)
    {
        _lastWords = null;
        if (_prompt is null)
        {
            _endedBy = EndedBy.NobodyToAsk;
            throw new SshAuthenticationException("The server asks the user something.");
        }

        _logger?.LogInformation("{Host}:{Port} asks the user {Count} question(s) to log in", _target.Address, _target.Port, open.Count);
        _userTookPart = _isUserBusy = true;
        var answers = _prompt.AskAsync(request, loginOver).GetAwaiter().GetResult();
        if (answers is null && !loginOver.IsCancellationRequested)
            _endedBy = EndedBy.User;
        if (answers is null || answers.Count != open.Count)
            throw new SshAuthenticationException("The questions were not answered.");

        _isUserBusy = false;
        for (var i = 0; i < open.Count; i++)
            open[i].Response = answers[i];
        ExpectServerWithin(CheckTime);
    }

    /// <summary>The server gets its (empty) answer right away and works on; the text stays up until it is done.</summary>
    private void ShowNotice(LoginRequest request, CancellationToken loginOver)
    {
        _lastWords = request.Links.Count == 0 ? request.Message : null;
        if (_prompt is null)
        {
            if (request.Links.Count > 0)
            {
                _endedBy = EndedBy.NobodyToAsk;
                throw new SshAuthenticationException("The server waits for the user.");
            }

            ExpectServerWithin(CheckTime);
            return;
        }

        _logger?.LogInformation("{Host}:{Port} waits for the user to log in elsewhere", _target.Address, _target.Port);
        var notice = CancellationTokenSource.CreateLinkedTokenSource(loginOver);
        lock (_sync)
        {
            _notice = notice;
            _userTookPart = _isUserBusy = true;
        }

        _ = ShowNoticeAsync(_prompt, request, notice.Token);
    }

    private async Task ShowNoticeAsync(ILoginPrompt prompt, LoginRequest request, CancellationToken noticeOver)
    {
        try
        {
            await Task.Delay(NoticeDelay, noticeOver).ConfigureAwait(false);
            if (await prompt.AskAsync(request, noticeOver).ConfigureAwait(false) is null && !noticeOver.IsCancellationRequested)
                End(EndedBy.User);
        }
        catch (OperationCanceledException)
        {
            // The server went on before there was anything to see.
        }
    }

    /// <param name="time">Null while it is the user's turn.</param>
    private void ExpectServerWithin(TimeSpan? time)
    {
        lock (_sync)
            _silence?.Change(time ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void End(EndedBy by)
    {
        Session? session;
        lock (_sync)
        {
            session = _session;
            if (session is null || _endedBy != EndedBy.Nobody)
                return;
            _endedBy = by;
        }

        // Wakes up the login that waits for the server. It blocks until SSH.NET's reader has stopped, and this may be the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                session.Disconnect();
            }
            catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // The connection went away by itself.
            }
        });
    }

    /// <summary>
    /// Leaves the base class alone: its thread may still be on the way back from a dialog that closes only now, and
    /// signalling the event that disposing takes away would end the whole app. The event is left to the garbage collector.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
    }

    /// <summary>Why the login failed, when it is about what the server asked; null leaves it to the usual explanation.</summary>
    public Exception? Explain(Exception ex) => _endedBy switch
    {
        EndedBy.Caller => new OperationCanceledException(ex.Message, ex, _cancellationToken),
        EndedBy.Silence => new SshOperationTimeoutException(ex.Message, ex),
        // Falling back to questions must not hide that the key does not work.
        EndedBy.User or EndedBy.NobodyToAsk when KeyWasRejected => new SshAuthenticationException(ex.Message, ex),
        EndedBy.User => new SshLoginCancelledException(ex),
        EndedBy.NobodyToAsk => new SshAuthenticationFailedException(
            $"{_target.Endpoint} asks for more than the saved login, such as a one-time code.", ex) { UserTookPart = true },
        _ when ex is SshAuthenticationException && _userTookPart => new SshAuthenticationFailedException(
            string.IsNullOrEmpty(_lastWords)
                ? $"The server did not accept the login for {_target.Endpoint}."
                : $"The server did not accept the login for {_target.Endpoint}. It said: {_lastWords}", ex) { UserTookPart = true },
        _ when ex is SshConnectionException && _isUserBusy => new SshConnectionFailedException(
            $"{_target.Address}:{_target.Port} closed the connection before the login was finished.", ex),
        _ => null,
    };
}

/// <summary>Remembers that the server did not take the key: what it asks next is then a second way in, not a second step.</summary>
internal sealed class KeyLogin(string username, InteractiveLogin questions, params IPrivateKeySource[] keys) : PrivateKeyAuthenticationMethod(username, keys)
{
    public override AuthenticationResult Authenticate(Session session)
    {
        var result = base.Authenticate(session);
        questions.KeyWasRejected = result == AuthenticationResult.Failure;
        return result;
    }
}
