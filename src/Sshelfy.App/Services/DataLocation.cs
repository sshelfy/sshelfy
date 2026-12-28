namespace Sshelfy.App.Services;

/// <summary>
/// Where sshelfy keeps its data: the folder in SSHELFY_DATA_DIR; otherwise a <c>sshelfy-data</c> folder next to
/// the program (portable mode, e.g. on a USB stick); otherwise the user's application data folder, or
/// <see cref="StoreData.Folder"/> in the Microsoft Store version.
/// </summary>
public static class DataLocation
{
    public const string PortableFolderName = "sshelfy-data";

    private static readonly (string? Override, bool Portable) Current =
        Resolve(Environment.GetEnvironmentVariable("SSHELFY_DATA_DIR"), AppContext.BaseDirectory, StorePackage.IsRunning ? StoreData.Folder : null);

    /// <summary>The folder to use instead of the default, or null for the default.</summary>
    public static string? Override => Current.Override;

    /// <summary>The data lives next to the program.</summary>
    public static bool IsPortable => Current.Portable;

    /// <summary>The data folder in use.</summary>
    /// <remarks>Create: without it the path is empty on a new Linux account that has no ~/.config yet.</remarks>
    public static string Directory => Override ?? Default;

    /// <summary>The user's application data folder, which every version but the one from the Microsoft Store uses.</summary>
    public static string Default =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "sshelfy");

    /// <param name="storeFolder">Set in the Microsoft Store version.</param>
    public static (string? Override, bool Portable) Resolve(string? environmentValue, string? programDirectory, string? storeFolder = null)
    {
        if (!string.IsNullOrWhiteSpace(environmentValue))
            return (environmentValue, false);
        if (!string.IsNullOrEmpty(programDirectory))
        {
            var portable = Path.Combine(programDirectory, PortableFolderName);
            if (System.IO.Directory.Exists(portable))
                return (portable, true);
        }

        return (storeFolder, false);
    }
}
