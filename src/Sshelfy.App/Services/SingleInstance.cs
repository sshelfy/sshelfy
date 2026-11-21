using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sshelfy.App.Services;

/// <summary>
/// Keeps one sshelfy per user and data folder: the first instance listens on a named pipe that only the same
/// user can open, and a later launch (a second shortcut click, an ssh:// link, <c>sshelfy host</c>) hands its
/// arguments over and exits instead of opening a second window on the same vault.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const int MaxMessage = 64 * 1024;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    public SingleInstance(string pipeName) => _pipeName = pipeName;

    /// <summary>One pipe per user and data folder, so a test or portable copy with its own data runs on its own.</summary>
    public static string PipeNameFor(string dataDirectory)
    {
        var key = Environment.UserName + "|" + Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        return "sshelfy-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
    }

    /// <summary>Sends the arguments to a running instance; false when none is running.</summary>
    public static bool TryHandOff(string pipeName, string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(TimeSpan.FromMilliseconds(400));
            client.Write(JsonSerializer.SerializeToUtf8Bytes(args));
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Receives the arguments of later launches until disposed; <paramref name="received"/> runs on a background thread.</summary>
    public void Listen(Action<string[]> received) => _ = ListenAsync(received);

    private async Task ListenAsync(Action<string[]> received)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[4096];
                int read;
                while ((read = await server.ReadAsync(chunk, _stop.Token)) > 0 && buffer.Length <= MaxMessage)
                    buffer.Write(chunk, 0, read);
                if (buffer.Length is > 0 and <= MaxMessage && JsonSerializer.Deserialize<string[]>(buffer.ToArray()) is { } args)
                    received(args);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A broken or foreign message: ignore it and keep listening.
                await Task.Delay(200);
            }
        }
    }

    public void Dispose() => _stop.Cancel();
}
