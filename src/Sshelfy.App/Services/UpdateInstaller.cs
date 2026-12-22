using Sshelfy.App.Localization;
using System.Diagnostics;
using Sshelfy.Core.Services;

namespace Sshelfy.App.Services;

public sealed class UpdateInstallException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Replaces the running single-file sshelfy.exe with a newer release: downloads it next to the current one, checks it
/// against the release's SHA256SUMS.txt, swaps the files (the old one is kept as sshelfy.exe.old until the next start)
/// and starts the new build, which waits for this process to exit before it takes over.
/// </summary>
public sealed class UpdateInstaller(HttpClient http)
{
    public const string WaitArgument = "--updated-from";
    private const string OldSuffix = ".old";
    private const string DownloadSuffix = ".download";

    /// <summary>The file to replace, or null when this build cannot update itself (not Windows, not a single-file exe, the Store version).</summary>
    public static string? CurrentExe =>
        OperatingSystem.IsWindows() && !StorePackage.IsRunning && Environment.ProcessPath is { } path
        && string.Equals(Path.GetFileName(path), "sshelfy.exe", StringComparison.OrdinalIgnoreCase)
        && !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "sshelfy.dll")) // a framework-dependent dev build
            ? path
            : null;

    /// <summary>Why <paramref name="release"/> cannot be installed from here; null when it can.</summary>
    public static string? WhyNot(ReleaseInfo release, string? exe = null)
    {
        exe ??= CurrentExe;
        if (exe is null)
            return Loc.T("This build cannot update itself. Download the new version from the release page.");
        if (UpdatePackage.WindowsExe(release) is null || UpdatePackage.Checksums(release) is null)
            return Loc.T("The release has no Windows download yet.");
        if (!CanWrite(Path.GetDirectoryName(exe)!))
            return Loc.T("sshelfy cannot write to its own folder. Download the new version from the release page.");
        return null;
    }

    /// <summary>Downloads, checks and puts the new exe in place; then <see cref="Restart"/> starts it.</summary>
    public async Task InstallAsync(ReleaseInfo release, IProgress<double>? progress = null, string? exe = null, CancellationToken cancellationToken = default)
    {
        exe ??= CurrentExe ?? throw new UpdateInstallException(Loc.T("This build cannot update itself."));
        var asset = UpdatePackage.WindowsExe(release) ?? throw new UpdateInstallException(Loc.T("The release has no Windows download."));
        var sums = UpdatePackage.Checksums(release) ?? throw new UpdateInstallException(Loc.T("The release has no checksums."));
        var download = exe + DownloadSuffix;
        var old = exe + OldSuffix;

        try
        {
            var checksums = UpdatePackage.ParseChecksums(await http.GetStringAsync(sums.Url, cancellationToken));
            if (!checksums.TryGetValue(asset.Name, out var expected))
                throw new UpdateInstallException(Loc.F("{0} does not list {1}.", UpdatePackage.ChecksumsName, asset.Name));

            using (var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? asset.Size;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var target = File.Create(download);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    done += read;
                    if (total > 0)
                        progress?.Report(Math.Min(1, (double)done / total));
                }
            }

            await using (var check = File.OpenRead(download))
            {
                if (UpdatePackage.Sha256(check) != expected)
                    throw new UpdateInstallException(Loc.T("The download does not match the release checksum. Nothing was changed."));
            }

            // A running exe cannot be overwritten on Windows, but it can be renamed.
            File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(download, exe);
            }
            catch
            {
                File.Move(old, exe);
                throw;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(Loc.F("The update could not be installed: {0}", Loc.M(ex.Message)), ex);
        }
        finally
        {
            TryDelete(download);
        }
    }

    /// <summary>Starts the (new) exe; it waits until this process has exited.</summary>
    public static void Restart(string? exe = null)
    {
        exe ??= CurrentExe ?? throw new UpdateInstallException(Loc.T("This build cannot update itself."));
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { WaitArgument, Environment.ProcessId.ToString() } });
    }

    /// <summary>
    /// At start-up: with <see cref="WaitArgument"/> waits for the previous process, and removes the old exe.
    /// Returns the arguments without the wait option.
    /// </summary>
    public static string[] OnStartup(string[] args)
    {
        var index = Array.IndexOf(args, WaitArgument);
        if (index < 0)
        {
            if (CurrentExe is { } current)
                TryDelete(current + OldSuffix);
            return args;
        }

        if (index + 1 < args.Length && int.TryParse(args[index + 1], out var pid))
        {
            try
            {
                using var previous = Process.GetProcessById(pid);
                previous.WaitForExit(TimeSpan.FromSeconds(30));
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
        }
        if (CurrentExe is { } exe)
            TryDelete(exe + OldSuffix);
        return [.. args.Take(index), .. args.Skip(index + 2)];
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".sshelfy-write-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use or not ours to delete; try again next time.
        }
    }
}
