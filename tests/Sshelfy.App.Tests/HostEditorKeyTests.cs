using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.Views.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Tests;

namespace Sshelfy.App.Tests;

public sealed class HostEditorKeyTests : IDisposable
{
    private static readonly byte[] KeyBlob = [0, 0, 0, 11, .. "ssh-ed25519"u8, 0, 0, 0, 32, .. new byte[32]];

    private static string PublicKey => "ssh-ed25519 " + Convert.ToBase64String(KeyBlob);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("sshelfy-editor-");

    public void Dispose() => _folder.Delete(recursive: true);

    [AvaloniaFact]
    public async Task An_attached_certificate_is_read_from_its_file_again()
    {
        var file = Path.Combine(_folder.FullName, "id-cert.pub");
        await File.WriteAllTextAsync(file, TestCertificates.For(PublicKey, "monday"));
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new OneKey());
        await catalog.InitializeAsync();
        var key = await catalog.ImportKeyAsync("deploy", "private", null);
        var host = new HostProfile { Address = "web", Username = "deploy", AuthMethod = AuthMethod.PrivateKey, KeyId = key.Id };
        await catalog.SaveHostAsync(host);

        var dialog = Editor(catalog, host, new NoAgent(), new PickFile(file));
        var window = UiHelpers.Show(new HostEditorDialogView { DataContext = dialog });
        window.Click(window.Find<Button>(b => b.Command == dialog.AttachCertificateCommand));
        await WaitForAsync(() => dialog.KeyDetail?.Contains("monday") == true);

        Assert.Equal(file, catalog.FindKey(key.Id)!.CertificatePath);
        Assert.EndsWith($"\nRead from {file} for every connection", dialog.KeyDetail);

        // Renewed by another program; opening the editor again shows the new one.
        await File.WriteAllTextAsync(file, TestCertificates.For(PublicKey, "tuesday", validBefore: DateTimeOffset.UtcNow.AddHours(8)));
        dialog = Editor(catalog, host, new NoAgent());
        await WaitForAsync(() => dialog.HasKeyDetail);
        Assert.StartsWith("User certificate \"tuesday\" for deploy · valid until ", dialog.KeyDetail);

        File.Delete(file);
        dialog = Editor(catalog, host, new NoAgent());
        await WaitForAsync(() => dialog.HasKeyDetail);
        Assert.EndsWith($"The certificate file {file} is missing.", dialog.KeyDetail);

        await dialog.RemoveCertificateCommand.ExecuteAsync(null);
        Assert.False(dialog.HasKeyDetail);
        Assert.Null(catalog.FindKey(key.Id)!.CertificatePath);
    }

    [AvaloniaFact]
    public async Task A_key_and_its_certificate_in_the_agent_are_one_choice()
    {
        var certificate = Convert.FromBase64String(TestCertificates.For(PublicKey, "monday").Split(' ')[1]);
        var plain = AgentKey.Create("ssh-ed25519", KeyBlob, "me@laptop");
        var signed = AgentKey.Create("ssh-ed25519-cert-v01@openssh.com", certificate, "me@laptop");
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys());
        await catalog.InitializeAsync();

        // Saved by a version that told certificates apart from their keys.
        var host = new HostProfile { Address = "web", Username = "deploy", AuthMethod = AuthMethod.Agent, AgentKeyFingerprint = OpenSshKeyFile.Fingerprint(certificate) };
        await catalog.SaveHostAsync(host);

        var dialog = Editor(catalog, host, new Agent(plain, signed));
        await WaitForAsync(() => dialog.IsAgentAvailable && dialog.SelectedAgentKey is not null);

        Assert.Equal(["Any key from the agent", "me@laptop"], dialog.AgentKeys.Select(k => k.Name));
        Assert.Equal("ssh-ed25519 with a certificate", dialog.AgentKeys[1].Detail);
        Assert.Equal("Test agent · 1 key loaded", dialog.AgentStatus);
        Assert.Same(dialog.AgentKeys[1], dialog.SelectedAgentKey);

        dialog.SaveCommand.Execute(null);
        await UiHelpers.SettleAsync();
        Assert.Equal(plain.Fingerprint, catalog.FindHost(host.Id)!.AgentKeyFingerprint);
    }

    private static HostEditorDialogViewModel Editor(HostCatalog catalog, HostProfile host, ISshAgentClient agent, IFilePickerService? files = null) =>
        new(catalog, new ScriptedDialogs(), new OpenVaultGate(), files ?? new NoFiles(), agent, host, null, false);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
            await UiHelpers.SettleAsync();
        }

        Assert.True(condition());
    }

    private sealed class OneKey : ISshKeyInspector
    {
        public SshKeyInfo? Inspect(string privateKey, string? passphrase, out SshKeyProblem problem)
        {
            problem = SshKeyProblem.None;
            return new SshKeyInfo("ssh-ed25519", OpenSshKeyFile.Fingerprint(KeyBlob));
        }
    }

    private sealed class Agent(params AgentKey[] keys) : ISshAgentClient
    {
        public Task<SshAgentStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SshAgentStatus(true, "Test agent", keys, null));
    }

    private sealed class PickFile(string path) : IFilePickerService
    {
        public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool allowMultiple = false, string? startDirectory = null) =>
            Task.FromResult<IReadOnlyList<string>>([path]);

        public Task<string?> PickFolderAsync(string title, string? startDirectory = null) => Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedName, string? startDirectory = null) => Task.FromResult<string?>(null);
    }
}
