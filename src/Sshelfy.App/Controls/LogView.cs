using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Sshelfy.Core.Text;

namespace Sshelfy.App.Controls;

public sealed class LogView : TextEditor
{
    public static readonly StyledProperty<string?> LogProperty =
        AvaloniaProperty.Register<LogView, string?>(nameof(Log));

    public static readonly StyledProperty<TerminalPalette?> PaletteProperty =
        AvaloniaProperty.Register<LogView, TerminalPalette?>(nameof(Palette));

    public static readonly StyledProperty<bool> StartsAtEndProperty =
        AvaloniaProperty.Register<LogView, bool>(nameof(StartsAtEnd));

    private readonly AnsiColorizer _colorizer = new();

    public LogView()
    {
        IsReadOnly = true;
        WordWrap = true;
        Options.AllowScrollBelowDocument = false;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        TextArea.TextView.LineTransformers.Add(_colorizer);
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    public string? Log
    {
        get => GetValue(LogProperty);
        set => SetValue(LogProperty, value);
    }

    public TerminalPalette? Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public bool StartsAtEnd
    {
        get => GetValue(StartsAtEndProperty);
        set => SetValue(StartsAtEndProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LogProperty)
        {
            var log = AnsiText.Parse((change.GetNewValue<string?>() ?? string.Empty).TrimEnd('\n'));
            _colorizer.Spans = log.Spans;
            Text = log.Text;
            Dispatcher.UIThread.Post(() =>
            {
                if (StartsAtEnd)
                    ScrollToEnd();
                else
                    ScrollToHome();
            }, DispatcherPriority.Background);
        }
        else if (change.Property == PaletteProperty && change.GetNewValue<TerminalPalette?>() is { } palette)
        {
            _colorizer.Palette = palette;
            SetCurrentValue(BackgroundProperty, palette.Brush(palette.Background));
            SetCurrentValue(ForegroundProperty, palette.Brush(palette.Foreground));
            TextArea.TextView.Redraw();
        }
    }

    private sealed class AnsiColorizer : DocumentColorizingTransformer
    {
        public IReadOnlyList<AnsiSpan> Spans { get; set; } = [];

        public TerminalPalette? Palette { get; set; }

        protected override void ColorizeLine(DocumentLine line)
        {
            if (Palette is not { } palette)
                return;
            for (var i = FirstEndingAfter(line.Offset); i < Spans.Count && Spans[i].Start < line.EndOffset; i++)
            {
                var span = Spans[i];
                var start = Math.Max(span.Start, line.Offset);
                var end = Math.Min(span.Start + span.Length, line.EndOffset);
                if (start >= end)
                    continue;
                ChangeLinePart(start, end, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(palette.Brush(palette.Resolve(span.Foreground, foreground: true)));
                    if (span.IsBold)
                        element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, weight: FontWeight.Bold));
                });
            }
        }

        private int FirstEndingAfter(int offset)
        {
            var (low, high) = (0, Spans.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (Spans[middle].Start + Spans[middle].Length <= offset)
                    low = middle + 1;
                else
                    high = middle;
            }

            return low;
        }
    }
}
