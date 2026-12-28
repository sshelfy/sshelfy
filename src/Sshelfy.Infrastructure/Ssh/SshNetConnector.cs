using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using Microsoft.Extensions.Logging;
using Renci.SshNet.Common;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.Infrastructure.Ssh;

/// <summary>
/// Connects SSH.NET clients, optionally through a chain of jump hosts (ProxyJump).
/// Each hop is reached through a local port forward on the previous hop; host keys are
/// always verified against the hop's real address, never the local forward.
/// </summary>
internal static class SshNetConnector
{
    /// <summary>Which login methods will be tried, for the log (never the secrets themselves).</summary>
    private static string Methods(ConnectionTarget target)
    {
        var methods = new List<string>();
        if (target.UseAgent)
            methods.Add("agent");
        if (!string.IsNullOrEmpty(target.PrivateKey))
            methods.Add("key");
        if (!string.IsNullOrEmpty(target.Password))
            methods.Add("password");
        return methods.Count == 0 ? "what the server asks" : string.Join(", ", methods);
    }

    public static async Task<(TClient Client, JumpChain? Chain)> ConnectAsync<TClient>(
        ConnectionTarget target,
        IHostKeyVerifier hostKeys,
        ILoginPrompt? login,
        Func<ConnectionInfo, TClient> createClient,
        CancellationToken cancellationToken,
        ILogger? logger = null)
        where TClient : BaseClient
    {
        logger?.LogInformation("Connecting to {Host}:{Port} as {User}{Via} ({Methods})",
            target.Address, target.Port, target.Username,
            target.Via is null ? string.Empty : " via " + target.Via.Route,
            Methods(target));

        JumpChain? chain = null;
        string? trustedFingerprint = null;
        try
        {
            while (true)
            {
                // On the first round, or again when the jump host went away while the user was deciding.
                if (target.Via is { } via && chain is not { IsConnected: true })
                {
                    chain?.Dispose();
                    chain = await JumpChain.OpenAsync(via, target, hostKeys, login, cancellationToken, logger).ConfigureAwait(false);
                }

                var hostKey = new HostKeyCheck(target, hostKeys, trustedFingerprint, cancellationToken);
                if (await ConnectOnceAsync(target, chain, hostKey, login, createClient, cancellationToken, logger).ConfigureAwait(false) is { } client)
                    return (client, chain);

                logger?.LogInformation("Closed the connection to {Host}:{Port} while the host key question is open", target.Address, target.Port);
                if (!await hostKey.WaitForAnswerAsync().ConfigureAwait(false))
                    throw new HostKeyRejectedException();
                trustedFingerprint = hostKey.Fingerprint;
            }
        }
        catch
        {
            chain?.Dispose();
            throw;
        }
    }

    /// <returns>Null when the connection was given up because the user has not answered the host key question yet.</returns>
    private static async Task<TClient?> ConnectOnceAsync<TClient>(
        ConnectionTarget target,
        JumpChain? chain,
        HostKeyCheck hostKey,
        ILoginPrompt? login,
        Func<ConnectionInfo, TClient> createClient,
        CancellationToken cancellationToken,
        ILogger? logger)
        where TClient : BaseClient
    {
        var host = target.Address;
        var port = target.Port;
        if (chain is not null)
        {
            host = IPAddress.Loopback.ToString();
            port = chain.LocalPort;
            chain.LastError = null; // closing an earlier attempt may have left one behind
        }

        var questions = new InteractiveLogin(target, login, logger, cancellationToken);
        var connectionInfo = SshNetConnectionFactory.CreateConnectionInfo(target, host, port, direct: chain is null, questions);
        var client = createClient(connectionInfo);
        hostKey.Attach(client);

        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            hostKey.HandshakeCompleted();
            logger?.LogInformation("Connected to {Host}:{Port} ({Server}, {Cipher})",
                target.Address, target.Port, client.ConnectionInfo.ServerVersion, client.ConnectionInfo.CurrentServerEncryption);
            return client;
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (hostKey.IsUndecided)
                return null;

            logger?.LogWarning("Connection to {Host}:{Port} failed: {Error} ({Type})", target.Address, target.Port, ex.Message, ex.GetType().Name);
            var translated = SshNetConnectionFactory.Translate(questions.Explain(ex) ?? ex, target, hostKey.IsRejected);
            if (chain is null)
                throw translated;

            // A failing hop tunnel surfaces as a vague handshake error; its own error event may
            // arrive a moment later, so give it a short chance before reporting.
            var tunnelError = chain.LastError;
            var isAboutLogin = translated is SshAuthenticationFailedException or SshLoginCancelledException or HostKeyRejectedException;
            for (var i = 0; tunnelError is null && i < 10 && !isAboutLogin; i++)
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                tunnelError = chain.LastError;
            }

            if (isAboutLogin || translated is OperationCanceledException)
                throw translated;

            var reason = tunnelError ?? translated.Message;
            throw new SshConnectionFailedException($"Could not reach {target.Address}:{target.Port} through {target.Via!.DisplayName}: {reason}", ex);
        }
        finally
        {
            SshNetConnectionFactory.DisposeAuthMethods(connectionInfo);
        }
    }
}

/// <summary>
/// Answers SSH.NET's host key event for one connection attempt. SSH.NET gives the whole key exchange the
/// connect timeout, the time this event blocks included, and the server closes connections that do not log
/// in soon enough (LoginGraceTime). So the connection is held for a quick answer only; a slower one is
/// awaited with the connection closed, and the next attempt starts with the full timeout.
/// </summary>
internal sealed class HostKeyCheck(ConnectionTarget target, IHostKeyVerifier hostKeys, string? trustedFingerprint, CancellationToken cancellationToken)
{
    private static readonly TimeSpan LongestHold = TimeSpan.FromSeconds(10);

    /// <summary>Enough to look up a known key, however late the server sent it.</summary>
    private static readonly TimeSpan ShortestHold = TimeSpan.FromMilliseconds(500);

    private readonly Stopwatch _keyExchange = new();
    private Task<bool>? _answer;
    private bool _handshakeCompleted;

    public string? Fingerprint { get; private set; }

    /// <summary>The attempt was given up before the user answered.</summary>
    public bool IsUndecided { get; private set; }

    public bool IsRejected { get; private set; }

    public void Attach(BaseClient client)
    {
        // Raised right before SSH.NET starts to wait for the key exchange.
        client.ServerIdentificationReceived += (_, _) => _keyExchange.Restart();

        // Raised on SSH.NET's handshake thread, which may block for a while.
        client.HostKeyReceived += (_, e) => e.CanTrust = IsTrusted(e.HostKeyName, "SHA256:" + e.FingerPrintSHA256);
    }

    /// <summary>From here on the event comes from a key re-exchange, which has no connect timeout to respect.</summary>
    public void HandshakeCompleted() => _handshakeCompleted = true;

    /// <summary>Waits for the answer to the question the attempt was given up for.</summary>
    public async Task<bool> WaitForAnswerAsync()
    {
        try
        {
            return await _answer!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw SshNetConnectionFactory.Translate(ex, target, hostKeyRejected: false);
        }
    }

    private bool IsTrusted(string algorithm, string fingerprint)
    {
        // The user has just answered for this very key; a different one is asked about again.
        if (fingerprint == trustedFingerprint)
            return true;

        Fingerprint = fingerprint;
        _answer = hostKeys.VerifyAsync(target.Address, target.Port, algorithm, fingerprint);
        if (!_handshakeCompleted && !IsAnsweredInTime(_answer))
        {
            IsUndecided = true;
            return false;
        }

        var trusted = _answer.GetAwaiter().GetResult();
        IsRejected = !trusted;
        return trusted;
    }

    private bool IsAnsweredInTime(Task answer)
    {
        // Half of the timeout stays for the rest of the key exchange.
        var hold = TimeSpan.FromTicks(Math.Min(target.ConnectTimeout.Ticks / 2, LongestHold.Ticks)) - _keyExchange.Elapsed;
        if (hold < ShortestHold)
            hold = ShortestHold;

        try
        {
            return Task.WaitAny([answer], (int)hold.TotalMilliseconds, cancellationToken) == 0;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>An open jump host connection with a local forward to the next hop.</summary>
internal sealed class JumpChain : IDisposable
{
    private readonly SshClient _jump;
    private readonly ForwardedPortLocal _forward;
    private readonly JumpChain? _inner;
    private int _disposed;

    private JumpChain(SshClient jump, ForwardedPortLocal forward, JumpChain? inner, int localPort)
    {
        _jump = jump;
        _forward = forward;
        _inner = inner;
        LocalPort = localPort;
        _forward.Exception += (_, e) => LastError = SshNetPortForward.Describe(e.Exception, new PortForwardRule
        {
            Kind = ForwardKind.Local,
            BindPort = localPort,
        });
    }

    public int LocalPort { get; }

    public bool IsConnected => _jump.IsConnected && _forward.IsStarted;

    /// <summary>Last error reported by the hop tunnel (e.g. destination unreachable, forwarding disabled).</summary>
    public string? LastError { get; set; }

    public static async Task<JumpChain> OpenAsync(ConnectionTarget via, ConnectionTarget destination, IHostKeyVerifier hostKeys, ILoginPrompt? login, CancellationToken cancellationToken, ILogger? logger = null)
    {
        SshClient jump;
        JumpChain? inner;
        try
        {
            (jump, inner) = await SshNetConnector.ConnectAsync(
                via,
                hostKeys,
                login,
                info => new SshClient(info) { KeepAliveInterval = via.KeepAliveInterval },
                cancellationToken,
                logger).ConfigureAwait(false);
        }
        catch (SshConnectionFailedException ex) when (ex is not (HostKeyRejectedException or SshLoginCancelledException))
        {
            // Not an authentication failure of the destination: don't re-prompt for its password.
            throw new SshConnectionFailedException($"Jump host {via.DisplayName}: {ex.Message}", ex);
        }

        var localPort = FreeLoopbackPort();
        var forward = new ForwardedPortLocal(IPAddress.Loopback.ToString(), (uint)localPort, destination.Address, (uint)destination.Port);
        try
        {
            jump.AddForwardedPort(forward);
            forward.Start();
            return new JumpChain(jump, forward, inner, localPort);
        }
        catch (Exception ex) when (ex is SocketException or SshException or InvalidOperationException)
        {
            forward.Dispose();
            jump.Dispose();
            inner?.Dispose();
            throw new SshConnectionFailedException($"Jump host {via.DisplayName} could not open a tunnel: {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            if (_forward.IsStarted)
                _forward.Stop();
            _jump.Disconnect();
        }
        catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Already gone.
        }

        _forward.Dispose();
        _jump.Dispose();
        _inner?.Dispose();
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
