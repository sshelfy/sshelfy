using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sshelfy.Core.Text;

namespace Sshelfy.App.Controls;

/// <summary>
/// Shows Markdown (release notes, changelogs) with the app's own text styles: headings, lists, code, quotes and links.
/// Text can be selected; a click on a link runs <see cref="LinkCommand"/> with its address.
/// </summary>
public sealed class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<MarkdownView, ICommand?>(nameof(LinkCommand));

    public MarkdownView()
    {
        Spacing = 10;
    }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public ICommand? LinkCommand
    {
        get => GetValue(LinkCommandProperty);
        set => SetValue(LinkCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty)
            Build();
    }

    private void Build()
    {
        Children.Clear();
        var first = true;
        foreach (var block in Core.Text.Markdown.Parse(Markdown))
        {
            var control = Render(block);
            if (block is MarkdownHeading && !first)
                control.Margin = new Thickness(0, 10, 0, 0);
            Children.Add(control);
            first = false;
        }
    }

    private Control Render(MarkdownBlock block) => block switch
    {
        MarkdownHeading heading => RenderHeading(heading),
        MarkdownParagraph paragraph => RenderText(paragraph.Content),
        MarkdownList list => RenderList(list),
        MarkdownCodeBlock code => RenderCode(code),
        MarkdownQuote quote => RenderQuote(quote),
        MarkdownRule => RenderRule(),
        _ => new Control(),
    };

    private IReadOnlyList<Control> RenderAll(IEnumerable<MarkdownBlock> blocks) => blocks.Select(Render).ToList();

    private Control RenderHeading(MarkdownHeading heading)
    {
        var text = RenderText(heading.Content);
        text.FontWeight = FontWeight.SemiBold;
        text.FontSize = heading.Level switch
        {
            1 => 20,
            2 => 17,
            3 => 15,
            _ => 13,
        };
        return text;
    }

    private Control RenderList(MarkdownList list)
    {
        var panel = new StackPanel { Spacing = 6 };
        var number = list.Start;
        foreach (var item in list.Items)
        {
            var marker = new TextBlock
            {
                Text = list.Ordered ? $"{number++}." : "•",
                MinWidth = list.Ordered ? 22 : 14,
                Margin = new Thickness(list.Ordered ? 0 : 2, 0, 6, 0),
            };
            Bind(marker, TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            var content = new StackPanel { Spacing = 6 };
            content.Children.AddRange(RenderAll(item));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(content, 1);
            row.Children.Add(marker);
            row.Children.Add(content);
            panel.Children.Add(row);
        }
        return panel;
    }

    private Control RenderCode(MarkdownCodeBlock code)
    {
        var text = new SelectableTextBlock { Text = code.Code, TextWrapping = TextWrapping.NoWrap };
        Bind(text, TextBlock.FontFamilyProperty, "Font.Mono");
        Bind(text, TextBlock.FontSizeProperty, "FontSize.Small");
        var border = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = text,
            },
        };
        Bind(border, Border.BackgroundProperty, "Brush.SurfaceSunken");
        return border;
    }

    private Control RenderQuote(MarkdownQuote quote)
    {
        var content = new StackPanel { Spacing = 6 };
        content.Children.AddRange(RenderAll(quote.Content));
        var border = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2), Child = content };
        Bind(border, Border.BorderBrushProperty, "Brush.Border");
        Bind(content, TextElement.ForegroundProperty, "Brush.Text.Secondary");
        return border;
    }

    private Control RenderRule()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        Bind(line, Border.BackgroundProperty, "Brush.Border");
        return line;
    }

    private LinkTextBlock RenderText(IReadOnlyList<MarkdownInline> inlines)
    {
        var block = new LinkTextBlock { TextWrapping = TextWrapping.Wrap, OpenLink = OpenLink };
        var offset = 0;
        foreach (var inline in inlines)
            block.Inlines!.Add(ToInline(inline, block, ref offset));
        return block;
    }

    private Inline ToInline(MarkdownInline inline, LinkTextBlock block, ref int offset)
    {
        switch (inline)
        {
            case MarkdownText text:
                offset += text.Text.Length;
                return new Run(text.Text);
            case MarkdownLineBreak:
                offset += 1;
                return new Run("\n");
            case MarkdownCode code:
            {
                // Spaces around the code keep its background off the neighbouring letters.
                var run = new Run("\u2009" + code.Text + "\u2009");
                offset += run.Text!.Length;
                Bind(run, TextElement.FontFamilyProperty, "Font.Mono");
                Bind(run, TextElement.FontSizeProperty, "FontSize.Small"); // monospace looks larger than the text font
                Bind(run, TextElement.BackgroundProperty, "Brush.SurfaceSunken");
                return run;
            }
            case MarkdownStrong strong:
                return MakeSpan(strong.Content, block, ref offset, span => span.FontWeight = FontWeight.SemiBold);
            case MarkdownEmphasis emphasis:
                return MakeSpan(emphasis.Content, block, ref offset, span => span.FontStyle = FontStyle.Italic);
            case MarkdownLink link:
            {
                var start = offset;
                var isWeb = Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
                var span = MakeSpan(link.Content, block, ref offset, s =>
                {
                    if (isWeb)
                        Bind(s, TextElement.ForegroundProperty, "Brush.Accent.Text");
                });
                if (isWeb)
                    block.Links.Add(new LinkTextBlock.LinkRange(start, offset - start, uri!.AbsoluteUri));
                return span;
            }
            default:
                return new Run();
        }
    }

    private Span MakeSpan(IReadOnlyList<MarkdownInline> content, LinkTextBlock block, ref int offset, Action<Span> style)
    {
        var span = new Span();
        style(span);
        foreach (var inner in content)
            span.Inlines.Add(ToInline(inner, block, ref offset));
        return span;
    }

    private void OpenLink(string url)
    {
        if (LinkCommand is { } command && command.CanExecute(url))
            command.Execute(url);
    }

    /// <summary>Follows a theme resource, so light and dark switch along.</summary>
    private void Bind(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, this.GetResourceObservable(key));
}

/// <summary>Selectable text whose link ranges open on a click (without dragging a selection) and show a hand.</summary>
internal sealed class LinkTextBlock : SelectableTextBlock
{
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    /// <summary>Without a background only the letters themselves react to the mouse, not the space around them.</summary>
    public LinkTextBlock() => Background = Brushes.Transparent;

    public sealed record LinkRange(int Start, int Length, string Url);

    public List<LinkRange> Links { get; } = [];

    public Action<string>? OpenLink { get; init; }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>The address of the link under <paramref name="point"/> (in this control's coordinates).</summary>
    public string? LinkAt(Point point)
    {
        if (Links.Count == 0)
            return null;
        var hit = TextLayout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        if (!hit.IsInside)
            return null;
        var index = hit.TextPosition;
        return Links.FirstOrDefault(l => index >= l.Start && index < l.Start + l.Length)?.Url;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Links.Count > 0)
            Cursor = LinkAt(e.GetPosition(this)) is null ? null : Hand;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && string.IsNullOrEmpty(SelectedText)
            && LinkAt(e.GetPosition(this)) is { } url)
        {
            OpenLink?.Invoke(url);
            e.Handled = true;
        }
    }
}
