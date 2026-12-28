using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using Sshelfy.App.Localization;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"\{\d+[^}]*\}")]
    private static partial Regex Placeholder();

    [AvaloniaFact]
    public void Polish_texts_keep_every_placeholder_of_the_english_text()
    {
        var texts = Read("pl");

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

    [GeneratedRegex("""Loc\.[TF]\(\s*("(?:[^"\\]|\\.)*")""")]
    private static partial Regex CodeText();

    [GeneratedRegex(@"(?:\{l:Tr\s+|Label=)'((?:[^'\\]|\\.)*)'")]
    private static partial Regex MarkupText();

    [AvaloniaFact]
    public void Every_text_of_the_app_has_a_polish_text()
    {
        var texts = Read("pl");
        var used = Sources("Sshelfy.App", "*.cs").SelectMany(s => CodeText().Matches(s).Select(m => JsonSerializer.Deserialize<string>(m.Groups[1].Value)!))
            .Concat(Sources("Sshelfy.App", "*.axaml").SelectMany(s => MarkupText().Matches(s).Select(m => Regex.Replace(WebUtility.HtmlDecode(m.Groups[1].Value), @"\\(.)", "$1"))))
            .Distinct().ToList();

        Assert.True(used.Count > 900, $"Only {used.Count} texts found.");
        Assert.DoesNotContain(used, text => !texts.ContainsKey(text));
        // Words in a binding's format need a translation too: StringFormat={l:Tr 'Theme: {0}'}.
        Assert.All(Sources("Sshelfy.App", "*.axaml"), s => Assert.DoesNotMatch("(StringFormat|FallbackValue|TargetNullValue)='[^']*[a-z]{2}", s));
    }

    [AvaloniaFact]
    public void Polish_messages_fit_the_messages_the_lower_layers_write()
    {
        // The messages are matched by their wording, so a reworded one would silently show up in English.
        var sources = string.Concat(new[] { "Sshelfy.Core", "Sshelfy.Infrastructure", "Sshelfy.Infrastructure.Windows" }.SelectMany(p => Sources(p, "*.cs")));
        foreach (var (english, polish) in Read("pl.messages"))
        {
            Assert.False(string.IsNullOrWhiteSpace(polish), english);
            Assert.Equal(Placeholder().Matches(english).Select(m => m.Value).Order(), Placeholder().Matches(polish).Select(m => m.Value.Replace(":m", string.Empty)).Order());
            var words = Placeholder().Split(english).Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
            Assert.NotEmpty(words);
            Assert.All(words, w => Assert.Contains(w.Replace("\"", "\\\""), sources));
        }
    }

    [AvaloniaTheory]
    [InlineData("The vault is locked.", "Sejf jest zablokowany.")]
    [InlineData("Connection refused by 10.0.0.5:22.", "10.0.0.5:22 odrzucił połączenie.")]
    [InlineData("Jump host bastion: Connection refused by 10.0.0.5:22.", "Host pośredni bastion: 10.0.0.5:22 odrzucił połączenie.")]
    [InlineData("Could not reach web:22 through bastion: Could not reach web:22 (No route to host).",
        "Nie udało się połączyć z web:22 przez bastion: Nie udało się połączyć z web:22 (No route to host).")]
    [InlineData("Port 8080 is already in use on this computer.", "Port 8080 jest już zajęty na tym komputerze.")]
    [InlineData("Upload of report.pdf failed: Permission denied.", "Wysyłanie report.pdf nie powiodło się: Odmowa dostępu.")]
    [InlineData("Uploaded new (3 KB)", "Wysłano new (3 KB)")] // a file named like a word of a message keeps its name
    [InlineData("The command before connecting failed (exit code 1): vpn: no route (code 7).", "Polecenie przed połączeniem nie powiodło się (kod wyjścia 1): vpn: no route (code 7).")]
    [InlineData("CPU 4%  ·  RAM 1.2/3.8 GB  ·  Disk 41%  ·  up 3d 4h", "CPU 4%  ·  RAM 1.2/3.8 GB  ·  Dysk 41%  ·  działa 3d 4h")]
    [InlineData("Load 0.42  ·  RAM 1.2/3.8 GB  ·  Disk 41%  ·  up 5m", "Obciążenie 0.42  ·  RAM 1.2/3.8 GB  ·  Dysk 41%  ·  działa 5m")]
    [InlineData("Authentication failed for deploy@web. Check the username, password or key.", "Logowanie jako deploy@web nie powiodło się. Sprawdź nazwę użytkownika, hasło lub klucz.")]
    [InlineData(@"Authentication failed for deploy@10.0.0.5. The certificate file C:\keys\id-cert.pub cannot be used: This certificate was issued for a different key.",
        @"Logowanie jako deploy@10.0.0.5 nie powiodło się. Pliku certyfikatu C:\keys\id-cert.pub nie da się użyć: Ten certyfikat wydano dla innego klucza.")]
    [InlineData("Could not start bash: Permission denied.", "Nie udało się uruchomić bash: Permission denied.")]
    [InlineData("Could not attach the terminal: Bad file descriptor.", "Nie udało się podłączyć terminala: Bad file descriptor.")]
    [InlineData("Something only the server says", "Something only the server says")]
    public void Finished_messages_are_shown_in_polish(string english, string polish) => InPolish(() => Assert.Equal(polish, Loc.M(english)));

    [AvaloniaFact]
    public void Messages_built_by_the_lower_layers_are_recognized() => InPolish(() =>
    {
        var remote = new PortForwardRule { Kind = ForwardKind.Remote, BindPort = 8080, DestinationPort = 0 };
        Assert.Equal("serwer 127.0.0.1:8080 → localhost:0", Loc.M(remote.Describe()));
        Assert.Equal("Port docelowy musi być z zakresu od 1 do 65535.", Loc.M(remote.Validate()));
        Assert.Equal("Sejf jest zablokowany.", Loc.M(new VaultLockedException().Message));
        Assert.Null(Loc.M(null));
    });

    /// <summary>The language is a static of the whole app: back to English for the tests that follow on the same thread.</summary>
    private static void InPolish(Action check)
    {
        var language = Loc.Language;
        Loc.Use("pl");
        try
        {
            check();
        }
        finally
        {
            Loc.Use(language);
        }
    }

    private static Dictionary<string, string> Read(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://sshelfy/Assets/i18n/{name}.json"));
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static IEnumerable<string> Sources(string project, string pattern, [CallerFilePath] string thisFile = "")
    {
        var folder = Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", project);
        return Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            .Select(File.ReadAllText);
    }
}
