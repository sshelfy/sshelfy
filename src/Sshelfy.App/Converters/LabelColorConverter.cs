using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.Converters;

/// <summary>The brush of a label color (tab groups, hosts). Mid tones that read in both the light and the dark theme.</summary>
public sealed class LabelColorConverter : IValueConverter
{
    public static LabelColorConverter Instance { get; } = new();

    private static readonly Dictionary<LabelColor, IImmutableSolidColorBrush> Brushes = new()
    {
        [LabelColor.Blue] = new ImmutableSolidColorBrush(Color.Parse("#3B7BF0")),
        [LabelColor.Green] = new ImmutableSolidColorBrush(Color.Parse("#22A06B")),
        [LabelColor.Yellow] = new ImmutableSolidColorBrush(Color.Parse("#C99700")),
        [LabelColor.Orange] = new ImmutableSolidColorBrush(Color.Parse("#E8742A")),
        [LabelColor.Red] = new ImmutableSolidColorBrush(Color.Parse("#E0484D")),
        [LabelColor.Purple] = new ImmutableSolidColorBrush(Color.Parse("#8A5CF0")),
        [LabelColor.Pink] = new ImmutableSolidColorBrush(Color.Parse("#D9488F")),
        [LabelColor.Gray] = new ImmutableSolidColorBrush(Color.Parse("#7E7E86")),
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is LabelColor color ? Brushes[color] : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
