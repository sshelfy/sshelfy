using Avalonia.Data.Converters;
using Avalonia.Media;
using Sshelfy.App.Localization;

namespace Sshelfy.App.Converters;

public static class AppConverters
{
    public static readonly IValueConverter IsZero =
        new FuncValueConverter<int, bool>(count => count == 0);

    public static readonly IValueConverter IsNotZero =
        new FuncValueConverter<int, bool>(count => count != 0);

    public static readonly IValueConverter ToFontFamily =
        new FuncValueConverter<string?, FontFamily>(name => string.IsNullOrWhiteSpace(name) ? FontFamily.Default : new FontFamily(name));

    public static readonly IValueConverter BoolToFontWeight =
        new FuncValueConverter<bool, FontWeight>(bold => bold ? FontWeight.SemiBold : FontWeight.Normal);

    /// <summary>The name of an enum value in the chosen language.</summary>
    public static readonly IValueConverter Translate =
        new FuncValueConverter<object?, string?>(value => value?.ToString() is { } name ? Loc.T(name) : null);
}
