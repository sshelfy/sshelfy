using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.XUnit;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Services;

namespace Sshelfy.App.Tests;

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sshelfy-update-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] NewBuild = Encoding.UTF8.GetBytes("new build");

    public UpdateInstallerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ReleaseInfo Release => new("9.9.0", "https://github.com/sshelfy/sshelfy/releases/tag/v9.9.0", "Notes")
    {
        Assets =
        [
            new ReleaseAsset("sshelfy-9.9.0-win-x64.zip", "https://github.com/sshelfy/sshelfy/releases/download/v9.9.0/sshelfy-9.9.0-win-x64.zip", 10),
            new ReleaseAsset("sshelfy-9.9.0-win-x64.exe", "https://github.com/sshelfy/sshelfy/releases/download/v9.9.0/sshelfy-9.9.0-win-x64.exe", NewBuild.Length),
            new ReleaseAsset("SHA256SUMS.txt", "https://github.com/sshelfy/sshelfy/releases/download/v9.9.0/SHA256SUMS.txt", 100),
        ],
    };

    private string Exe()
    {
        var exe = Path.Combine(_dir, "sshelfy.exe");
        File.WriteAllText(exe, "old build");
        return exe;
    }

    private static string Sums(byte[] content) =>
        $"{Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()}  sshelfy-9.9.0-win-x64.exe\n" +
        $"{new string('0', 64)}  sshelfy-9.9.0-win-x64.zip\n";

    [Fact]
    public async Task Installs_a_verified_build_and_keeps_the_old_one_aside()
    {
        var exe = Exe();
        var installer = new UpdateInstaller(new HttpClient(new Server(NewBuild, Sums(NewBuild))));
        var reports = new List<double>();

        await installer.InstallAsync(Release, new SyncProgress(reports), exe, TestContext.Current.CancellationToken);

        Assert.Equal(NewBuild, await File.ReadAllBytesAsync(exe, TestContext.Current.CancellationToken));
        Assert.Equal("old build", await File.ReadAllTextAsync(exe + ".old", TestContext.Current.CancellationToken));
        Assert.False(File.Exists(exe + ".download"));
        Assert.Equal(1, reports[^1]);
    }

    [Fact]
    public async Task A_checksum_mismatch_changes_nothing()
    {
        var exe = Exe();
        var installer = new UpdateInstaller(new HttpClient(new Server(Encoding.UTF8.GetBytes("tampered"), Sums(NewBuild))));

        var ex = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.InstallAsync(Release, null, exe, TestContext.Current.CancellationToken));

        Assert.Contains("does not match", ex.Message);
        Assert.Equal("old build", await File.ReadAllTextAsync(exe, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(exe + ".old"));
        Assert.False(File.Exists(exe + ".download"));
    }

    [Fact]
    public void Only_releases_with_a_windows_exe_and_checksums_can_be_installed()
    {
        var exe = Exe();
        Assert.Null(UpdateInstaller.WhyNot(Release, exe));
        Assert.Equal("The release has no Windows download yet.", UpdateInstaller.WhyNot(Release with { Assets = [Release.Assets[0]] }, exe));
    }

    [Fact]
    public void Checksums_are_parsed_like_sha256sum_writes_them()
    {
        var hash = new string('a', 64);
        var map = UpdatePackage.ParseChecksums($"{hash}  sshelfy-1.0.0-win-x64.exe\r\n{hash} *SHA.zip\nnot a line\n");

        Assert.Equal(hash, map["sshelfy-1.0.0-win-x64.exe"]);
        Assert.Equal(hash, map["SHA.zip"]);
        Assert.Equal(2, map.Count);
    }

    [Fact]
    public void The_wait_option_is_removed_from_the_arguments()
    {
        var args = UpdateInstaller.OnStartup(["--updated-from", "999999", "user@host"]);

        Assert.Equal(["user@host"], args);
    }

    [AvaloniaFact]
    public async Task The_dialog_shows_why_an_update_failed()
    {
        var restarted = false;
        var dialog = new UpdateDialogViewModel(Release, null, _ => throw new UpdateInstallException("Network down."), () => restarted = true, new NoShell());

        await dialog.InstallCommand.ExecuteAsync(null);

        Assert.Equal("Network down.", dialog.Problem);
        Assert.False(restarted);
        Assert.False(dialog.IsInstalling);
    }

    [AvaloniaFact]
    public async Task The_dialog_restarts_after_installing()
    {
        var restarted = false;
        var dialog = new UpdateDialogViewModel(Release, null, _ => Task.CompletedTask, () => restarted = true, new NoShell());

        await dialog.InstallCommand.ExecuteAsync(null);

        Assert.True(restarted);
    }

    [AvaloniaFact]
    public void The_dialog_offers_only_the_release_page_when_it_cannot_install()
    {
        var dialog = new UpdateDialogViewModel(Release, "This build cannot update itself.", _ => Task.CompletedTask, () => { }, new NoShell());

        Assert.False(dialog.InstallCommand.CanExecute(null));
        Assert.Equal("This build cannot update itself.", dialog.Problem);
    }

    private sealed class SyncProgress(List<double> reports) : IProgress<double>
    {
        public void Report(double value) => reports.Add(value);
    }

    private sealed class Server(byte[] exe, string sums) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            HttpContent content = path.EndsWith(".exe", StringComparison.Ordinal) ? new ByteArrayContent(exe) : new StringContent(sums);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
