using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using Sshelfy.App.Localization;

namespace Sshelfy.App.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"\{\d+[^}]*\}")]
    private static partial Regex Placeholder();

    [AvaloniaFact]
    public void Polish_texts_keep_every_placeholder_of_the_english_text()
    {
        using var stream = AssetLoader.Open(new Uri("avares://sshelfy/Assets/i18n/pl.json"));
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;

        Assert.True(texts.Count > 500);
        Assert.Equal("Ustawienia", texts["Settings"]);
        foreach (var (english, polish) in texts)
        {
            Assert.False(string.IsNullOrWhiteSpace(polish), english);
            Assert.Equal(Placeholder().Matches(english).Select(m => m.Value).Order(), Placeholder().Matches(polish).Select(m => m.Value).Order());
            _ = string.Format(CultureInfo.InvariantCulture, polish, Enumerable.Repeat<object>(DateTime.Now, 5).ToArray());
        }
    }

    [Fact]
    public void The_language_follows_the_setting_or_the_system()
    {
        Assert.Equal("pl", Loc.Resolve("pl", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("en", Loc.Resolve("en", CultureInfo.GetCultureInfo("pl-PL")));
        Assert.Equal("pl", Loc.Resolve(null, CultureInfo.GetCultureInfo("pl-PL")));
        Assert.Equal("en", Loc.Resolve(null, CultureInfo.GetCultureInfo("de-DE")));
    }

    [Fact]
    public void Untranslated_text_stays_in_english() =>
        Assert.Equal("Nothing like this is translated", Loc.T("Nothing like this is translated"));
}
