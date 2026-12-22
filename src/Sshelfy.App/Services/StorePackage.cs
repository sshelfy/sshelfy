using System.Runtime.InteropServices;

namespace Sshelfy.App.Services;

/// <summary>
/// The Microsoft Store version (an MSIX package, packaging/msix). The Store installs its updates, and Windows knows
/// its ssh:// links from the package manifest, so sshelfy leaves both alone there.
/// </summary>
internal static class StorePackage
{
    private const int Success = 0;
    private const int InsufficientBuffer = 122;

    /// <summary>This process is the copy that came in the package.</summary>
    public static bool IsRunning { get; } = OperatingSystem.IsWindows() && Contains(CurrentPackagePath(), Environment.ProcessPath);

    /// <summary>
    /// Whether <paramref name="exe"/> lies in <paramref name="packagePath"/>. A program started by a packaged app (a
    /// terminal, for example) can carry that app's package identity, so having an identity alone proves nothing.
    /// </summary>
    public static bool Contains(string? packagePath, string? exe) =>
        !string.IsNullOrEmpty(packagePath) && !string.IsNullOrEmpty(exe)
        && exe.StartsWith(Path.TrimEndingDirectorySeparator(packagePath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder of the package this process belongs to, or null outside a package.</summary>
    private static string? CurrentPackagePath()
    {
        uint length = 0;
        if (GetCurrentPackagePath(ref length, null) != InsufficientBuffer)
            return null;
        var path = new char[length];
        return GetCurrentPackagePath(ref length, path) == Success ? new string(path, 0, (int)length - 1) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackagePath(ref uint pathLength, [Out] char[]? path);
}
