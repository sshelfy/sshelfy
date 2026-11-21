using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.Converters;

/// <summary>The brush of a tab group color. Mid tones that read on both the light and the dark tab strip.</summary>
public sealed class TabGroupColorConverter : IValueConverter
{
    public static TabGroupColorConverter Instance { get; } = new();

    private static readonly Dictionary<TabGroupColor, IImmutableSolidColorBrush> Brushes = new()
    {
        [TabGroupColor.Blue] = new ImmutableSolidColorBrush(Color.Parse("#3B7BF0")),
        [TabGroupColor.Green] = new ImmutableSolidColorBrush(Color.Parse("#22A06B")),
        [TabGroupColor.Yellow] = new ImmutableSolidColorBrush(Color.Parse("#C99700")),
        [TabGroupColor.Orange] = new ImmutableSolidColorBrush(Color.Parse("#E8742A")),
        [TabGroupColor.Red] = new ImmutableSolidColorBrush(Color.Parse("#E0484D")),
        [TabGroupColor.Purple] = new ImmutableSolidColorBrush(Color.Parse("#8A5CF0")),
        [TabGroupColor.Pink] = new ImmutableSolidColorBrush(Color.Parse("#D9488F")),
        [TabGroupColor.Gray] = new ImmutableSolidColorBrush(Color.Parse("#7E7E86")),
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is TabGroupColor color ? Brushes[color] : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
