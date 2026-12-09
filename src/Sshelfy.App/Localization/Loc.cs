using System.Globalization;
using System.Text.Json;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace Sshelfy.App.Localization;

/// <summary>
/// UI text in the chosen language. The English text is the key: a translation file maps it to the other language, and
/// anything without a translation stays in English. The language is picked once at start-up.
/// </summary>
public static class Loc
{
    private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();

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
        _texts = Language == "en" ? new Dictionary<string, string>() : Read(Language);
    }

    /// <summary>For tests: a language with the given translations.</summary>
    internal static void Use(string language, IReadOnlyDictionary<string, string> texts)
    {
        Language = language;
        _texts = texts;
    }

    public static string T(string text) => _texts.TryGetValue(text, out var translated) ? translated : text;

    /// <summary><see cref="T"/>, then <see cref="string.Format(IFormatProvider, string, object[])"/>.</summary>
    public static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(format), args);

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
