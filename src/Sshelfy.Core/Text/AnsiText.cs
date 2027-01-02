using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Sshelfy.Core.Terminal;

namespace Sshelfy.Core.Text;

public readonly record struct AnsiSpan(int Start, int Length, TerminalColor Foreground, bool IsBold);

public sealed partial record AnsiText(string Text, IReadOnlyList<AnsiSpan> Spans)
{
    public static string Strip(string raw) => Parse(raw).Text;

    public static AnsiText Parse(string raw)
    {
        var text = new StringBuilder(raw.Length);
        var spans = new List<AnsiSpan>();
        var color = TerminalColor.Default;
        var bold = false;
        var position = 0;

        void Append(int end)
        {
            var start = text.Length;
            for (var i = position; i < end; i++)
            {
                if (raw[i] is '\n' or '\t' || !char.IsControl(raw[i]))
                    text.Append(raw[i]);
            }

            if (text.Length > start && (color != TerminalColor.Default || bold))
                spans.Add(new AnsiSpan(start, text.Length - start, color, bold));
        }

        foreach (Match match in EscapeSequence().Matches(raw))
        {
            Append(match.Index);
            position = match.Index + match.Length;
            if (match.Groups["sgr"] is { Success: true } codes)
                Apply(codes.Value, ref color, ref bold);
        }

        Append(raw.Length);
        return new AnsiText(text.ToString(), spans);
    }

    private static void Apply(string codes, ref TerminalColor color, ref bool bold)
    {
        var values = codes.Split(';', ':')
            .Select(c => int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            switch (values[i])
            {
                case 0:
                    color = TerminalColor.Default;
                    bold = false;
                    break;
                case 1:
                    bold = true;
                    break;
                case 22:
                    bold = false;
                    break;
                case >= 30 and <= 37:
                    color = TerminalColor.Indexed(values[i] - 30);
                    break;
                case >= 90 and <= 97:
                    color = TerminalColor.Indexed(values[i] - 90 + 8);
                    break;
                case 39:
                    color = TerminalColor.Default;
                    break;
                case 38 or 48 or 58:
                    var isForeground = values[i] == 38;
                    var extended = ReadExtended(values, ref i);
                    if (isForeground && extended is { } value)
                        color = value;
                    break;
            }
        }
    }

    private static TerminalColor? ReadExtended(int[] values, ref int i)
    {
        if (i + 2 < values.Length && values[i + 1] == 5)
        {
            i += 2;
            return TerminalColor.Indexed(Math.Min(values[i], 255));
        }

        if (i + 4 < values.Length && values[i + 1] == 2)
        {
            i += 4;
            return TerminalColor.Rgb((byte)values[i - 2], (byte)values[i - 1], (byte)values[i]);
        }

        i = values.Length;
        return null;
    }

    [GeneratedRegex(@"\x1B\[(?<sgr>[0-9;:]*)m|\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[@-_]")]
    private static partial Regex EscapeSequence();
}
