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

    [AvaloniaFact]
    public async Task Proxmox_guests_load_through_a_saved_node_and_can_use_it_as_jump_host()
    {
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys());
        await catalog.InitializeAsync();
        var node = new HostProfile { Name = "pve", Address = "192.0.2.10", Port = 22, Username = "root" };
        await catalog.SaveHostAsync(node);
        var importer = new SshConfigImporter(catalog, new MemoryKnownHosts(), new NoSshFiles(), new NoKeys());
        HostProfile? usedNode = null;
        var dialog = new SshImportDialogViewModel(importer, catalog, new ScriptedDialogs(), new OpenVaultGate(), "~/.ssh/config", null, new NoFiles(),
            fetchProxmox: (n, _) =>
            {
                usedNode = n;
                return Task.FromResult(new SshConfigParseResult([new SshConfigHost("web", "10.0.0.5", 22, "root", [], null)], []));
            });

        dialog.SelectedSource = dialog.Sources.Single(s => s.Source == ImportSource.Proxmox);
        Assert.True(dialog.IsProxmox);
        Assert.Equal(node.Id, dialog.SelectedProxmoxNode?.Id);
        await dialog.LoadProxmoxCommand.ExecuteAsync(null);
        Assert.Equal(node.Id, usedNode?.Id);

        Assert.True(dialog.ProxmoxThroughNode); // 10.0.0.5 is not on the node's network
        Assert.Equal("root@10.0.0.5 via root@192.0.2.10:22", Assert.Single(dialog.Items).Endpoint);

        var window = UiHelpers.Show(new SshImportDialogView { DataContext = dialog }, 560, 640);
        await UiHelpers.SettleAsync();
        await dialog.ImportCommand.ExecuteAsync(null);
        window.Close();

        var guest = Assert.Single(catalog.Hosts, h => h.Name == "web");
        Assert.Equal(node.Id, guest.JumpHostId);
        Assert.Equal("Proxmox VE", catalog.Groups.Single(g => g.Id == guest.GroupId).Name);
    }

    [AvaloniaFact]
    public async Task Proxmox_guests_on_the_nodes_network_connect_directly()
    {
        var catalog = new HostCatalog(new MemoryHosts(), new FakeVault(), new NoKeys());
        await catalog.InitializeAsync();
        await catalog.SaveHostAsync(new HostProfile { Name = "pve", Address = "192.168.1.10", Username = "root" });
        var importer = new SshConfigImporter(catalog, new MemoryKnownHosts(), new NoSshFiles(), new NoKeys());
        var dialog = new SshImportDialogViewModel(importer, catalog, new ScriptedDialogs(), new OpenVaultGate(), "~/.ssh/config", null, new NoFiles(),
            fetchProxmox: (_, _) => Task.FromResult(new SshConfigParseResult([new SshConfigHost("web", "192.168.1.20", 22, "root", [], null)], [])));

        dialog.SelectedSource = dialog.Sources.Single(s => s.Source == ImportSource.Proxmox);
        await dialog.LoadProxmoxCommand.ExecuteAsync(null);

        Assert.False(dialog.ProxmoxThroughNode);
        Assert.Equal("root@192.168.1.20", Assert.Single(dialog.Items).Endpoint);
    }

    [AvaloniaFact]
    public async Task Proxmox_is_offered_only_when_the_app_can_read_a_node()
    {
        var (dialog, _) = await CreateAsync((_, _, _) => Task.FromResult(new SshConfigParseResult([], [])));
        Assert.DoesNotContain(dialog.Sources, s => s.Source == ImportSource.Proxmox);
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
