using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.Views.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Import;

namespace Sshelfy.App.Tests;

public sealed class ImportSourcesDialogTests
{
    private static async Task<(SshImportDialogViewModel Dialog, HostCatalog Catalog)> CreateAsync(
        Func<CloudProvider, string, CancellationToken, Task<SshConfigParseResult>> fetch)
    {
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys());
        await catalog.InitializeAsync();
        var importer = new SshConfigImporter(catalog, new MemoryKnownHosts(), new NoSshFiles(), new NoKeys());
        return (new SshImportDialogViewModel(importer, catalog, new ScriptedDialogs(), new OpenVaultGate(), "~/.ssh/config", null, new NoFiles(), fetch), catalog);
    }

    [AvaloniaFact]
    public async Task Cloud_servers_load_with_a_token_and_import_into_a_group()
    {
        string? usedToken = null;
        var (dialog, catalog) = await CreateAsync((provider, token, _) =>
        {
            usedToken = token;
            return Task.FromResult(new SshConfigParseResult([new SshConfigHost("web-1", "203.0.113.5", 22, "root", [], null)], []));
        });

        dialog.SelectedSource = dialog.Sources.Single(s => s.Source == ImportSource.Hetzner);
        Assert.True(dialog.IsCloud);
        Assert.False(dialog.HasCandidates);
        Assert.False(dialog.LoadCloudCommand.CanExecute(null));

        dialog.CloudToken = "secret";
        await dialog.LoadCloudCommand.ExecuteAsync(null);

        Assert.Equal("secret", usedToken);
        Assert.Equal(string.Empty, dialog.CloudToken);
        Assert.Equal("web-1", Assert.Single(dialog.Items).Alias);

        var window = UiHelpers.Show(new SshImportDialogView { DataContext = dialog }, 560, 600);
        await UiHelpers.SettleAsync();
        await dialog.ImportCommand.ExecuteAsync(null);
        window.Close();

        var host = Assert.Single(catalog.Hosts);
        Assert.Equal(("203.0.113.5", "root"), (host.Address, host.Username));
        Assert.Equal("Hetzner Cloud", catalog.Groups.Single(g => g.Id == host.GroupId).Name);
    }

    [AvaloniaFact]
    public async Task A_cloud_error_is_shown_instead_of_the_list()
    {
        var (dialog, _) = await CreateAsync((_, _, _) => throw new CloudInventoryException("DigitalOcean rejected the token."));

        dialog.SelectedSource = dialog.Sources.Single(s => s.Source == ImportSource.DigitalOcean);
        dialog.CloudToken = "bad";
        await dialog.LoadCloudCommand.ExecuteAsync(null);

        Assert.Equal("DigitalOcean rejected the token.", dialog.EmptyText);
        Assert.False(dialog.HasCandidates);
    }

    private sealed class NoSshFiles : ILocalSshFiles
    {
        public string HomeDirectory => "/home/me";

        public string LocalUser => "me";

        public string ConfigPath => "~/.ssh/config";

        public string? ReadConfig() => null;

        public IEnumerable<string> ResolveInclude(string pattern) => [];

        public string? ReadKnownHosts() => null;

        public string? ReadKeyFile(string path) => null;
    }
}
