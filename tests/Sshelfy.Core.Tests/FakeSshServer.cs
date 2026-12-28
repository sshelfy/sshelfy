using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Sshelfy.Core.Tests;

public enum FakeLoginResult
{
    Accept,
    Refuse,

    /// <summary>This step is done, but the server wants another one.</summary>
    Partial,

    /// <summary>Drops the connection, like a server whose login time is over.</summary>
    Close,
}

/// <summary>
/// The login half of an SSH server on this computer, for what an OpenSSH server cannot be made to ask in a test. It knows
/// one algorithm of each kind and nothing but logging in.
/// </summary>
internal sealed class FakeSshServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<FakeConversation, Task<FakeLoginResult>> _login;
    private readonly RSA _hostKey = RSA.Create(2048);
    private readonly Task _accepting;

    /// <param name="login">What the server does when the client chooses keyboard-interactive.</param>
    public FakeSshServer(Func<FakeConversation, Task<FakeLoginResult>> login)
    {
        _login = login;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string Methods { get; init; } = "publickey,keyboard-interactive";

    public FakeLoginResult Key { get; init; } = FakeLoginResult.Refuse;

    public string? Password { get; init; }

    /// <summary>The login methods clients tried, without "none".</summary>
    public List<string> Tried { get; } = [];

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _hostKey.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = ServeAsync(client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopped.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await new Connection(this, client.GetStream(), _stop.Token).RunAsync();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The client left, or the test is over.
            }
        }
    }

    private static byte[] Text(string value) => Blob(Encoding.UTF8.GetBytes(value));

    private static byte[] Blob(ReadOnlySpan<byte> value) => [.. Number((uint)value.Length), .. value];

    private static byte[] Number(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Integer(ReadOnlySpan<byte> unsigned) => Blob(new BigInteger(unsigned, isUnsigned: true, isBigEndian: true).ToByteArray(isBigEndian: true));

    private sealed class Connection(FakeSshServer server, NetworkStream stream, CancellationToken stop)
    {
        private const string Version = "SSH-2.0-fake_1.0";
        private readonly Channel<string[]> _answers = Channel.CreateUnbounded<string[]>();
        private readonly SemaphoreSlim _writing = new(1);
        private byte[] _clientVersion = [];
        private byte[] _clientInit = [];
        private byte[] _serverInit = [];
        private byte[] _sessionId = [];
        private Direction? _in, _nextIn, _out;
        private uint _received, _sent;

        public async Task RunAsync()
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(Version + "\r\n"), stop);
            var line = new List<byte>();
            while (line is not [.., (byte)'\n'])
                line.Add((await ReadAsync(1))[0]);
            _clientVersion = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString([.. line]).TrimEnd());

            _serverInit = [20, .. RandomNumberGenerator.GetBytes(16),
                .. Text("ecdh-sha2-nistp256"), .. Text("rsa-sha2-256"), .. Text("aes128-ctr"), .. Text("aes128-ctr"),
                .. Text("hmac-sha2-256"), .. Text("hmac-sha2-256"), .. Text("none"), .. Text("none"), .. Text(""), .. Text(""), 0, .. Number(0)];
            await SendAsync(_serverInit);
            while (await HandleAsync(await ReceiveAsync()))
            {
            }
        }

        private async Task<bool> HandleAsync(byte[] message)
        {
            var reader = new Reader(message);
            switch (message[0])
            {
                case 20:
                    _clientInit = message;
                    break;
                case 21:
                    _in = _nextIn;
                    break;
                case 30:
                    await ExchangeKeysAsync(reader.Blob());
                    break;
                case 5:
                    await SendAsync([6, .. Blob(reader.Blob())]);
                    break;
                case 50:
                    _ = reader.Blob();
                    _ = reader.Blob();
                    return await LogInAsync(Encoding.ASCII.GetString(reader.Blob()), reader);
                case 61:
                    _answers.Writer.TryWrite([.. Enumerable.Range(0, (int)reader.Number()).Select(_ => Encoding.UTF8.GetString(reader.Blob()))]);
                    break;
                case 1:
                    return false;
            }

            return true;
        }

        private async Task ExchangeKeysAsync(byte[] clientPoint)
        {
            using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            using var theirs = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = clientPoint[1..33], Y = clientPoint[33..65] },
            });
            var q = mine.PublicKey.ExportParameters().Q;
            byte[] point = [4, .. q.X!, .. q.Y!];
            var secret = Integer(mine.DeriveRawSecretAgreement(theirs.PublicKey));
            var rsa = server._hostKey.ExportParameters(false);
            byte[] hostKey = [.. Text("ssh-rsa"), .. Integer(rsa.Exponent), .. Integer(rsa.Modulus)];
            var hash = SHA256.HashData([.. Blob(_clientVersion), .. Text(Version), .. Blob(_clientInit), .. Blob(_serverInit),
                .. Blob(hostKey), .. Blob(clientPoint), .. Blob(point), .. secret]);
            if (_sessionId.Length == 0)
                _sessionId = hash;

            byte[] Derive(char letter) => SHA256.HashData([.. secret, .. hash, (byte)letter, .. _sessionId]);
            var signature = server._hostKey.SignData(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            await SendAsync([31, .. Blob(hostKey), .. Blob(point), .. Blob([.. Text("rsa-sha2-256"), .. Blob(signature)])]);
            await SendAsync([21]);
            _out = new Direction(Derive('D')[..16], Derive('B')[..16], Derive('F'));
            _nextIn = new Direction(Derive('C')[..16], Derive('A')[..16], Derive('E'));
        }

        private async Task<bool> LogInAsync(string method, Reader reader)
        {
            if (method != "none")
                server.Tried.Add(method);
            switch (method)
            {
                case "publickey":
                    return await FinishAsync(server.Key);
                case "password":
                    _ = reader.Byte();
                    return await FinishAsync(Encoding.UTF8.GetString(reader.Blob()) == server.Password ? FakeLoginResult.Accept : FakeLoginResult.Refuse);
                case "keyboard-interactive":
                    _ = TalkAsync();
                    return true;
                default:
                    return await FinishAsync(FakeLoginResult.Refuse);
            }
        }

        private async Task TalkAsync()
        {
            try
            {
                if (!await FinishAsync(await server._login(new FakeConversation(AskAsync))))
                    stream.Close();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The client left.
            }
        }

        private async Task<bool> FinishAsync(FakeLoginResult result)
        {
            if (result == FakeLoginResult.Close)
                return false;
            await SendAsync(result == FakeLoginResult.Accept ? [52] : [51, .. Text(server.Methods), (byte)(result == FakeLoginResult.Partial ? 1 : 0)]);
            return true;
        }

        private async Task<string[]> AskAsync(string instruction, (string Text, bool Echo)[] prompts)
        {
            await SendAsync([60, .. Text(""), .. Text(instruction), .. Text(""), .. Number((uint)prompts.Length),
                .. prompts.SelectMany(p => (byte[])[.. Text(p.Text), (byte)(p.Echo ? 1 : 0)])]);
            return await _answers.Reader.ReadAsync(stop);
        }

        private async Task<byte[]> ReadAsync(int count)
        {
            var bytes = new byte[count];
            await stream.ReadExactlyAsync(bytes, stop);
            return bytes;
        }

        private async Task<byte[]> ReceiveAsync()
        {
            var number = Number(_received++);
            if (_in is null)
            {
                var length = await ReadAsync(4);
                var body = await ReadAsync((int)BinaryPrimitives.ReadUInt32BigEndian(length));
                return body[1..^body[0]];
            }

            var start = _in.Apply(await ReadAsync(16));
            var rest = _in.Apply(await ReadAsync((int)BinaryPrimitives.ReadUInt32BigEndian(start) - 12));
            byte[] packet = [.. start, .. rest];
            var mac = await ReadAsync(32);
            if (!_in.Mac(number, packet).SequenceEqual(mac))
                throw new IOException("Wrong MAC.");
            return packet[5..^packet[4]];
        }

        private async Task SendAsync(byte[] payload)
        {
            await _writing.WaitAsync(stop);
            try
            {
                var block = _out is null ? 8 : 16;
                var padding = block - ((payload.Length + 5) % block);
                if (padding < 4)
                    padding += block;
                byte[] packet = [.. Number((uint)(1 + payload.Length + padding)), (byte)padding, .. payload, .. RandomNumberGenerator.GetBytes(padding)];
                var number = Number(_sent++);
                await stream.WriteAsync(_out is null ? packet : [.. _out.Apply(packet), .. _out.Mac(number, packet)], stop);
            }
            finally
            {
                _writing.Release();
            }
        }
    }

    /// <summary>aes128-ctr for one direction; every call takes whole blocks.</summary>
    private sealed class Direction(byte[] key, byte[] counter, byte[] macKey)
    {
        private readonly Aes _aes = Create(key);

        public byte[] Mac(byte[] number, byte[] packet)
        {
            byte[] data = [.. number, .. packet];
            return HMACSHA256.HashData(macKey, data);
        }

        public byte[] Apply(byte[] data)
        {
            var result = new byte[data.Length];
            for (var i = 0; i < data.Length; i++)
            {
                if (i % 16 == 0)
                {
                    _aes.EncryptEcb(counter, _pad, PaddingMode.None);
                    for (var c = 15; c >= 0 && ++counter[c] == 0; c--)
                    {
                    }
                }

                result[i] = (byte)(data[i] ^ _pad[i % 16]);
            }

            return result;
        }

        private readonly byte[] _pad = new byte[16];

        private static Aes Create(byte[] key)
        {
            var aes = Aes.Create();
            aes.Key = key;
            return aes;
        }
    }

    private sealed class Reader(byte[] message)
    {
        private int _position = 1;

        public byte Byte() => message[_position++];

        public uint Number()
        {
            _position += 4;
            return BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(_position - 4));
        }

        public byte[] Blob()
        {
            var length = (int)Number();
            _position += length;
            return message[(_position - length).._position];
        }
    }
}

/// <summary>The server's side of a keyboard-interactive login.</summary>
internal sealed class FakeConversation(Func<string, (string Text, bool Echo)[], Task<string[]>> ask)
{
    public Task<string[]> AskAsync(string instruction, params (string Text, bool Echo)[] prompts) => ask(instruction, prompts);
}
