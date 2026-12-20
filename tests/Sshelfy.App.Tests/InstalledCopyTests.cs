using Sshelfy.App.Services;

namespace Sshelfy.App.Tests;

public sealed class InstalledCopyTests
{
    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\sshelfy\", @"C:\Users\me\AppData\Local\Programs\sshelfy\sshelfy.exe", true)]
    [InlineData(@"c:\users\me\appdata\local\programs\sshelfy", @"C:\Users\me\AppData\Local\Programs\sshelfy\sshelfy.exe", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\sshelfy\", @"D:\Tools\sshelfy.exe", false)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\sshelfy\", @"C:\Users\me\AppData\Local\Programs\sshelfy-old\sshelfy.exe", false)]
    [InlineData(null, @"C:\Tools\sshelfy.exe", false)]
    [InlineData("", @"C:\Tools\sshelfy.exe", false)]
    public void Only_the_installed_copy_updates_the_installed_apps_entry(string? installLocation, string exe, bool expected)
    {
        if (!OperatingSystem.IsWindows())
            return; // Windows paths
        Assert.Equal(expected, InstalledCopy.IsThisCopy(installLocation, exe));
    }
}
