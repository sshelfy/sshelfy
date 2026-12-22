using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace Sshelfy.App.Localization;

/// <summary>
/// UI text in the chosen language. The English text is the key: a translation file maps it to the other language, and
/// anything without a translation stays in English. The language is picked once at start-up.
/// </summary>
public static partial class Loc
{
    private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();
    private static IReadOnlyDictionary<string, string> _messages = new Dictionary<string, string>();
    private static IReadOnlyList<(Regex Pattern, string Text)> _templates = [];

    /// <summary>Settings value → name shown in the language picker ("" follows the system).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Languages { get; } =
    [
        new(string.Empty, "System"),
        new("en", "English"),
        new("pl", "Polski"),
    ];

    /// <summary>"en" or "pl".</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>"pl"/"en" as chosen; anything else follows the system's display language.</summary>
    public static string Resolve(string? setting, CultureInfo? system = null) => setting switch
    {
        "en" or "pl" => setting,
        _ => (system ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName == "pl" ? "pl" : "en",
    };

    public static void Use(string? setting)
    {
        Language = Resolve(setting);
        if (Language == "en")
            Use(Language, new Dictionary<string, string>());
        else
            Use(Language, Read(Language), Read(Language + ".messages"));
    }

    /// <summary>For tests: a language with the given translations.</summary>
    internal static void Use(string language, IReadOnlyDictionary<string, string> texts, IReadOnlyDictionary<string, string>? messages = null)
    {
        Language = language;
        _texts = texts;
        _messages = messages ?? new Dictionary<string, string>();
        // The most specific one first: "Could not reach {0} through {1}: {2}" before "Could not reach {0} ({1}).".
        _templates = [.. _messages.Where(m => Placeholder().IsMatch(m.Key))
            .OrderByDescending(m => Placeholder().Replace(m.Key, string.Empty).Length)
            .Select(m => (ToPattern(m.Key), m.Value))];
    }

    public static string T(string text) => _texts.TryGetValue(text, out var translated) ? translated : text;

    /// <summary><see cref="T"/>, then <see cref="string.Format(IFormatProvider, string, object[])"/>.</summary>
    public static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(format), args);

    /// <summary>
    /// A finished message from the layers below the UI. Those write English, also to the log files, so it is matched
    /// here with the texts in "pl.messages.json" ("Connection refused by {0}."). "{1:m}" in the translation marks a part
    /// that is such a message itself; the other parts are names and are never touched, so a file called "new" keeps its
    /// name. Anything unknown (the server's own words, .NET errors) stays as it is.
    /// </summary>
    [return: NotNullIfNotNull(nameof(message))]
    public static string? M(string? message)
    {
        if (message is null)
            return null;
        if (_messages.TryGetValue(message, out var text))
            return text;

        foreach (var (pattern, translated) in _templates)
        {
            if (pattern.Match(message) is not { Success: true } match)
                continue;
            return Placeholder().Replace(translated, p =>
            {
                var part = match.Groups["p" + p.Groups[1].Value].Value;
                return p.Groups[2].Success ? M(part) : part; // always shorter than the message: every template has text of its own
            });
        }

        return message;
    }

    [GeneratedRegex(@"\{(\d)(:m)?\}")]
    private static partial Regex Placeholder();

    private static Regex ToPattern(string template)
    {
        var pattern = new StringBuilder("^");
        var end = 0;
        foreach (Match placeholder in Placeholder().Matches(template))
        {
            pattern.Append(Regex.Escape(template[end..placeholder.Index])).Append($"(?<p{placeholder.Groups[1].Value}>.+?)");
            end = placeholder.Index + placeholder.Length;
        }

        pattern.Append(Regex.Escape(template[end..])).Append(@"\z");
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    private static Dictionary<string, string> Read(string language)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://sshelfy/Assets/i18n/{language}.json"));
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FileNotFoundException)
        {
            return [];
        }
    }
}

/// <summary>XAML: <c>Text="{l:Tr 'Quick connect'}"</c>.</summary>
public sealed class TrExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(text);
}
