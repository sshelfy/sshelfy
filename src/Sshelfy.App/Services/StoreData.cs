using System.Runtime.InteropServices;
using Sshelfy.App.Localization;

namespace Sshelfy.App.Services;

/// <summary>
/// The data of the Microsoft Store version. What a packaged app creates in AppData, Windows keeps in a private place
/// and deletes together with the app, and the vault may hold the only copy of a key. A folder of its own in the user
/// profile, next to .ssh, is an ordinary one and stays.
/// </summary>
internal static class StoreData
{
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sshelfy");

    /// <summary>
    /// Before the first start of the Store version: offers the hosts, the vault and the settings of a copy from GitHub.
    /// Session recordings stay where they are.
    /// </summary>
    /// <returns>True when there was something to ask, so some time has gone by.</returns>
    /// <exception cref="IOException">The files could not be copied; nothing was changed, so the next start asks again.</exception>
    /// <exception cref="UnauthorizedAccessException">Like <see cref="IOException"/>.</exception>
    public static bool OfferCopy(string from, string to, Func<bool> ask)
    {
        if (Directory.Exists(to) || !(File.Exists(Path.Combine(from, "hosts.json")) || File.Exists(Path.Combine(from, "vault.json"))))
            return false;
        // Another start may have asked the same and been answered first.
        if (!ask() || Directory.Exists(to))
            return true;

        // The folder appears with everything in it, or not at all.
        var unfinished = to + ".part";
        if (Directory.Exists(unfinished))
            Directory.Delete(unfinished, recursive: true);
        Directory.CreateDirectory(unfinished);
        foreach (var file in Directory.EnumerateFiles(from).Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            File.Copy(file, Path.Combine(unfinished, Path.GetFileName(file)));
        Directory.Move(unfinished, to);
        return true;
    }

    // Avalonia is not running yet, and the translations are among its assets, hence the plain message boxes and texts.
    public static bool AskToCopy() => Show(
        InPolish
            ? "Na tym komputerze są już dane innej kopii sshelfy. Skopiować z niej hosty, sejf i ustawienia?\n\nObie kopie mają potem osobne dane: zmiany w jednej nie pojawią się w drugiej."
            : "Another copy of sshelfy already has data on this computer. Copy its hosts, vault and settings?\n\nBoth copies then have their own data: changes in one do not show up in the other.",
        YesNo | IconQuestion) == Yes;

    public static void ShowCopyFailed(Exception reason) => Show(
        (InPolish ? "Nie udało się skopiować danych. Uruchom sshelfy ponownie, żeby spróbować jeszcze raz." : "The data could not be copied. Start sshelfy again to try once more.")
        + "\n\n" + reason.Message,
        IconError);

    private static bool InPolish => Loc.Resolve(Environment.GetEnvironmentVariable("SSHELFY_LANGUAGE")) == "pl";

    private const uint YesNo = 0x04;
    private const uint IconError = 0x10;
    private const uint IconQuestion = 0x20;
    private const uint InFront = 0x10000;
    private const int Yes = 6;

    private static int Show(string text, uint kind) => MessageBox(IntPtr.Zero, text, "sshelfy", kind | InFront);

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint kind);
}
