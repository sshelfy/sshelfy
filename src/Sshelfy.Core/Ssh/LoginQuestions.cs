using System.Text.RegularExpressions;

namespace Sshelfy.Core.Ssh;

/// <summary>Something the server wants to know at login.</summary>
/// <param name="Text">The server's words without the colon at the end, e.g. "Verification code".</param>
/// <param name="IsSecret">The answer must not be readable on the screen.</param>
public sealed record LoginQuestion(string Text, bool IsSecret);

/// <summary>
/// What a server says and asks while the user logs in (keyboard-interactive): a one-time code, or only a text with a
/// link to sign in with in the browser.
/// </summary>
/// <param name="Endpoint">The account it is about, "user@host"; may be a jump host.</param>
/// <param name="Message">The server's text above the questions; may be empty and have several lines.</param>
/// <param name="Questions">Empty when the server only tells something and goes on by itself.</param>
/// <param name="KeyWasRejected">A key was offered first and the server did not accept it.</param>
public sealed record LoginRequest(string Endpoint, string Message, IReadOnlyList<LoginQuestion> Questions, bool KeyWasRejected)
{
    /// <summary>Web pages mentioned in <see cref="Message"/>.</summary>
    public IReadOnlyList<Uri> Links { get; } = ServerText.FindLinks(Message);

    /// <param name="prompts">The prompts as they were sent; PAM puts everything it has to say in front of the question.</param>
    public static LoginRequest Create(string endpoint, string? instruction, IEnumerable<(string Text, bool IsEchoed)> prompts, bool keyWasRejected)
    {
        List<string> message = [ServerText.Clean(instruction)];
        List<LoginQuestion> questions = [];
        foreach (var (text, isEchoed) in prompts)
        {
            var clean = ServerText.Clean(text);
            var lastLine = clean.LastIndexOf('\n') + 1;
            message.Add(clean[..lastLine].TrimEnd());
            questions.Add(new LoginQuestion(clean[lastLine..].TrimEnd(' ', ':'), !isEchoed));
        }

        return new LoginRequest(endpoint, string.Join('\n', message.Where(m => m.Length > 0)), questions, keyWasRejected);
    }
}

/// <summary>Puts the server's questions to the user.</summary>
public interface ILoginPrompt
{
    /// <summary>
    /// Asks the questions, or shows the message until the login is over when there are none (the server waits for
    /// something that happens elsewhere, such as in the browser).
    /// </summary>
    /// <param name="loginOver">The answers are not needed any more: close the question.</param>
    /// <returns>One answer for each question, or null when the user does not want to log in any more.</returns>
    Task<IReadOnlyList<string>?> AskAsync(LoginRequest request, CancellationToken loginOver);
}

/// <summary>Text from a server that is shown to the user or acted on.</summary>
public static partial class ServerText
{
    private const int LongestText = 4000;
    private const int MostLinks = 3;

    /// <summary>Without colours and control characters, also those that change the reading direction and can disguise a link.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        text = ControlCharacters().Replace(EscapeSequences().Replace(text, string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal), string.Empty).Trim();
        return text.Length <= LongestText ? text : text[..LongestText] + "…";
    }

    /// <summary>The http and https addresses in a text.</summary>
    public static IReadOnlyList<Uri> FindLinks(string text) =>
    [
        .. WebAddress().Matches(text)
            .Select(m => Uri.TryCreate(m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}'), UriKind.Absolute, out var uri) ? uri : null)
            .OfType<Uri>()
            .Distinct()
            .Take(MostLinks),
    ];

    /// <summary>
    /// Whether a prompt asks for the account's password, so a password the user has already given can answer it. One-time
    /// codes and new passwords are something else, and so is anything unknown: the user is asked then.
    /// </summary>
    public static bool AsksForPassword(string prompt) => PasswordWords().IsMatch(prompt) && !OtherSecrets().IsMatch(prompt);

    [GeneratedRegex(@"\x1b(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)?|[@-Z\\^_])")]
    private static partial Regex EscapeSequences();

    [GeneratedRegex(@"[\p{Cc}\u200e\u200f\u202a-\u202e\u2066-\u2069-[\n\t]]")]
    private static partial Regex ControlCharacters();

    [GeneratedRegex(@"https?://[^\s<>""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    // The server words its prompts in its own language.
    [GeneratedRegex("password|passwor[dt]|kennwort|has[łl]o|mot de passe|contrase[ñn]a|senha|palavra-passe|wachtwoord|l[öo]senord|passord|adgangskode|salasana|heslo|jelsz[óo]|parola|пароль|密码|密碼|口令|パスワード|비밀번호|암호",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordWords();

    [GeneratedRegex(@"\b(new|nowe|neues|nouveau|nueva|nova|nieuw|one[- ]?time|jednorazowe|einmal\w*|otp|totp|code|token|verification)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherSecrets();
}
