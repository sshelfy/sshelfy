using Avalonia.Headless.XUnit;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.Core.Services;

namespace Sshelfy.App.Tests;

public sealed class StorePackageTests
{
    private const string Package = @"C:\Program Files\WindowsApps\sshelfy_1.3.0.0_x64__abc";

    private sealed class CountingChecker : IUpdateChecker
    {
        public int Calls { get; private set; }

        public Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<ReleaseInfo?>(null);
        }
    }

    [Theory]
    [InlineData(Package, Package + @"\sshelfy.exe", true)]
    [InlineData(Package + @"\", Package + @"\SSHELFY.EXE", true)]
    // Started from another packaged app (Windows Terminal) with that app's identity.
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1", @"C:\Tools\sshelfy.exe", false)]
    [InlineData(Package, Package + @"2\sshelfy.exe", false)]
    [InlineData(null, @"C:\Tools\sshelfy.exe", false)]
    public void Only_the_copy_inside_the_package_is_the_store_version(string? packagePath, string exe, bool expected) =>
        Assert.Equal(expected, StorePackage.Contains(packagePath, exe));

    [Fact]
    public void A_normal_build_is_not_the_store_version() => Assert.False(StorePackage.IsRunning);

    [Fact]
    public async Task The_store_version_never_asks_github_for_updates()
    {
        var checker = new CountingChecker();
        var settings = new MemorySettings();
        Assert.True(settings.Current.CheckForUpdates);

        await new UpdateService(checker, settings, managedByStore: true).CheckInBackgroundAsync();

        Assert.Equal(0, checker.Calls);
    }

    [AvaloniaFact]
    public void About_names_the_store_instead_of_offering_an_update_check()
    {
        var store = new AboutDialogViewModel(new NoShell(), "data", new UpdateService(new CountingChecker(), new MemorySettings(), managedByStore: true));
        Assert.False(store.CanCheckForUpdates);
        Assert.NotNull(store.StoreNote);

        var normal = new AboutDialogViewModel(new NoShell(), "data", new UpdateService(new CountingChecker(), new MemorySettings()));
        Assert.True(normal.CanCheckForUpdates);
        Assert.Null(normal.StoreNote);
    }
}
