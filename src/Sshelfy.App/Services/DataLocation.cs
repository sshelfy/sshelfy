namespace Sshelfy.App.Services;

/// <summary>
/// Where sshelfy keeps its data: the folder in SSHELFY_DATA_DIR; otherwise a <c>sshelfy-data</c> folder next to
/// the program (portable mode, e.g. on a USB stick); otherwise the user's application data folder.
/// </summary>
public static class DataLocation
{
    public const string PortableFolderName = "sshelfy-data";

    private static readonly (string? Override, bool Portable) Current =
        Resolve(Environment.GetEnvironmentVariable("SSHELFY_DATA_DIR"), AppContext.BaseDirectory);

    /// <summary>The folder to use instead of the default, or null for the default.</summary>
    public static string? Override => Current.Override;

    /// <summary>The data lives next to the program.</summary>
    public static bool IsPortable => Current.Portable;

    /// <summary>The data folder in use.</summary>
    /// <remarks>Create: without it the path is empty on a new Linux account that has no ~/.config yet.</remarks>
    public static string Directory =>
        Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "sshelfy");

    public static (string? Override, bool Portable) Resolve(string? environmentValue, string? programDirectory)
    {
        if (!string.IsNullOrWhiteSpace(environmentValue))
            return (environmentValue, false);
        if (!string.IsNullOrEmpty(programDirectory))
        {
            var portable = Path.Combine(programDirectory, PortableFolderName);
            if (System.IO.Directory.Exists(portable))
                return (portable, true);
        }

        return (null, false);
    }
}
