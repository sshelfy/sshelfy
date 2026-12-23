using Avalonia;
using Avalonia.Data;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace Sshelfy.App.Controls;

/// <summary>
/// Text editor for remote files: line numbers and TextMate syntax highlighting picked from the file name,
/// with the colors following the app's light or dark theme. <see cref="Code"/> is the bindable text.
/// </summary>
public sealed class CodeEditor : TextEditor
{
    public static readonly StyledProperty<string?> CodeProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(Code), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> FileNameProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(FileName));

    // Files whose name says what they are better than an extension; the grammars only list extensions.
    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dockerfile"] = ".dockerfile",
        ["Containerfile"] = ".dockerfile",
        ["Makefile"] = ".mk",
        ["GNUmakefile"] = ".mk",
        [".bashrc"] = ".sh",
        [".bash_profile"] = ".sh",
        [".bash_aliases"] = ".sh",
        [".profile"] = ".sh",
        [".zshrc"] = ".sh",
        [".env"] = ".ini",
    };

    // systemd's files are written like .ini files.
    private static readonly HashSet<string> UnitExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".service", ".socket", ".timer", ".mount", ".automount", ".path", ".target", ".slice", ".swap", ".network", ".netdev", ".link",
    };

    private RegistryOptions? _registry;
    private TextMate.Installation? _textMate;
    private bool _syncing;

    public CodeEditor()
    {
        ShowLineNumbers = true;
        // Room around the line numbers: off the window edge, and before the separator and the text.
        foreach (var margin in TextArea.LeftMargins)
            margin.Margin = margin is AvaloniaEdit.Editing.LineNumberMargin ? new Thickness(12, 0, 8, 0) : new Thickness(0, 0, 8, 0);
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        TextChanged += (_, _) =>
        {
            if (!_syncing)
                SetCurrentValue(CodeProperty, Text);
        };
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    public string? Code
    {
        get => GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    /// <summary>Name or path of the file; its extension (or the whole name) selects the grammar.</summary>
    public string? FileName
    {
        get => GetValue(FileNameProperty);
        set => SetValue(FileNameProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _registry ??= new RegistryOptions(ThemeFor(ActualThemeVariant));
        _textMate = this.InstallTextMate(_registry);
        ApplyGrammar();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _textMate?.Dispose();
        _textMate = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CodeProperty)
        {
            var code = change.GetNewValue<string?>() ?? string.Empty;
            if (code != Text)
            {
                _syncing = true;
                Text = code;
                _syncing = false;
            }
        }
        else if (change.Property == FileNameProperty)
        {
            ApplyGrammar();
        }
    }

    private void ApplyTheme()
    {
        if (_textMate is not null && _registry is not null)
            _textMate.SetTheme(_registry.LoadTheme(ThemeFor(ActualThemeVariant)));
    }

    private void ApplyGrammar()
    {
        if (_textMate is null || _registry is null)
            return;
        var language = LanguageFor(FileName);
        _textMate.SetGrammar(language is null ? null : _registry.GetScopeByLanguageId(language.Id));
    }

    private Language? LanguageFor(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName) || _registry is null)
            return null;
        var name = Path.GetFileName(fileName.Replace('\\', '/').Split('/')[^1]);
        var extension = KnownNames.TryGetValue(name, out var mapped) ? mapped : Path.GetExtension(name);
        if (UnitExtensions.Contains(extension))
            extension = ".ini";
        return string.IsNullOrEmpty(extension) ? null : _registry.GetLanguageByExtension(extension);
    }

    private static ThemeName ThemeFor(ThemeVariant variant) =>
        variant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
}
