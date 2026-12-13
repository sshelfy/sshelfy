using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;

namespace Sshelfy.App.Tests;

public sealed class ConnectionResolverTests
{
    private readonly FakeVault _vault = new();
    private readonly HostCatalog _catalog;

    public ConnectionResolverTests() => _catalog = new HostCatalog(new MemoryHosts(), _vault, new NoKeys());

    [Fact]
    public async Task Saving_the_password_keeps_the_stored_host()
    {
        var host = new HostProfile { Name = "app", Address = "app.example", Username = "deploy", StartupCommand = "tmux attach" };
        await _catalog.SaveHostAsync(host);
        var resolver = new ConnectionResolver(_catalog, _vault, new AskingVaultGate(_vault), new PasswordDialogs());

        // What the containers tab does to open a shell inside a container.
        var target = await resolver.ResolveAsync(host with { StartupCommand = "docker exec -it 'web' sh" }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("pw", target!.Password);
        Assert.Equal("tmux attach", _catalog.FindHost(host.Id)!.StartupCommand);
        Assert.Equal("pw", await _vault.GetAsync(SecretKeys.HostPassword(host.Id), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_proxy_password_unlocks_the_vault_whatever_the_login_method(bool unlocks)
    {
        var host = new HostProfile
        {
            Name = "app", Address = "app.example", Username = "deploy", AuthMethod = AuthMethod.Agent,
            Proxy = ProxyKind.Socks5, ProxyAddress = "proxy.example", ProxyUsername = "me",
        };
        await _catalog.SaveHostAsync(host, null, new SecretUpdate("proxy-pw"));
        _vault.State = VaultState.Locked;
        var gate = new AskingVaultGate(_vault, unlocks);

        var target = await new ConnectionResolver(_catalog, _vault, gate, new ScriptedDialogs()).ResolveAsync(host, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, gate.Asked);
        Assert.Equal(unlocks ? "proxy-pw" : null, target?.ProxyPassword);
        Assert.Equal(unlocks, target is not null);
    }

    /// <summary>Types "pw" and ticks "save".</summary>
    private sealed class PasswordDialogs : IDialogService
    {
        public async Task<TResult?> ShowAsync<TResult>(DialogViewModel<TResult> dialog)
        {
            var prompt = Assert.IsType<CredentialPromptDialogViewModel>(dialog);
            prompt.Password = "pw";
            prompt.Save = true;
            prompt.SubmitCommand.Execute(null);
            return (TResult?)(await dialog.Completion);
        }

        public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", bool isDestructive = false) => Task.FromResult(true);

        public Task<string?> PromptAsync(string title, string label, string? initialValue = null, string confirmText = "Save") => Task.FromResult<string?>(null);
    }
}
