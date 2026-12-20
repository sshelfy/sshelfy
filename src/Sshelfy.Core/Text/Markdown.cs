using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Sshelfy.Core.Text;

public abstract record MarkdownBlock;

public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Content) : MarkdownBlock;

public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Content) : MarkdownBlock;

/// <summary>A bullet or numbered list; each item is a list of blocks (paragraphs, nested lists…).</summary>
public sealed record MarkdownList(bool Ordered, int Start, IReadOnlyList<IReadOnlyList<MarkdownBlock>> Items) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Code, string? Language) : MarkdownBlock;

public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Content) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

public abstract record MarkdownInline;

public sealed record MarkdownText(string Text) : MarkdownInline;

public sealed record MarkdownCode(string Text) : MarkdownInline;

public sealed record MarkdownStrong(IReadOnlyList<MarkdownInline> Content) : MarkdownInline;

public sealed record MarkdownEmphasis(IReadOnlyList<MarkdownInline> Content) : MarkdownInline;

public sealed record MarkdownLink(string Url, IReadOnlyList<MarkdownInline> Content) : MarkdownInline;

public sealed record MarkdownLineBreak : MarkdownInline;

/// <summary>
/// The part of Markdown that release notes and changelogs use: headings, paragraphs, bullet and numbered lists (nested,
/// with wrapped lines), quotes, fenced code, rules, and inline code, bold, italics and links. Raw HTML stays text.
/// </summary>
public static partial class Markdown
{
    private const int MaxDepth = 12;

    public static IReadOnlyList<MarkdownBlock> Parse(string? text)
    {
        var lines = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');
        return ParseBlocks(lines, 0);
    }

    /// <summary>The plain text of inlines (link labels included), e.g. for tests and accessibility.</summary>
    public static string TextOf(IEnumerable<MarkdownInline> inlines)
    {
        var text = new StringBuilder();
        foreach (var inline in inlines)
        {
            text.Append(inline switch
            {
                MarkdownText t => t.Text,
                MarkdownCode c => c.Text,
                MarkdownStrong s => TextOf(s.Content),
                MarkdownEmphasis e => TextOf(e.Content),
                MarkdownLink l => TextOf(l.Content),
                MarkdownLineBreak => "\n",
                _ => string.Empty,
            });
        }
        return text.ToString();
    }

    // ---------------------------------------------------------------- blocks

    private sealed record Marker(int Indent, bool Ordered, char Delimiter, int Number, int ContentIndent, string Content);

    [GeneratedRegex(@"^( {0,3})([-*+]|(\d{1,9})([.)]))( +|$)(.*)$")]
    private static partial Regex ListMarkerPattern();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ ]+(.*?))?(?:[ ]+#+)?[ ]*$")]
    private static partial Regex HeadingPattern();

    private static List<MarkdownBlock> ParseBlocks(IReadOnlyList<string> lines, int depth)
    {
        var blocks = new List<MarkdownBlock>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (IsBlank(line))
            {
                i++;
                continue;
            }

            var trimmed = line.TrimStart();
            if (depth >= MaxDepth)
            {
                blocks.Add(new MarkdownParagraph([new MarkdownText(string.Join(' ', lines.Skip(i).Select(l => l.Trim())).Trim())]));
                break;
            }

            if (Fence(line) is { } fence)
            {
                var indent = Indent(line);
                var code = new List<string>();
                i++;
                while (i < lines.Count && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    code.Add(Unindent(lines[i], indent));
                    i++;
                }
                i++;
                var language = trimmed[fence.Length..].Trim();
                blocks.Add(new MarkdownCodeBlock(string.Join('\n', code), language.Length > 0 ? language : null));
                continue;
            }

            if (HeadingPattern().Match(line) is { Success: true } heading)
            {
                blocks.Add(new MarkdownHeading(heading.Groups[1].Length, ParseInlines(heading.Groups[2].Value.Trim(), 0)));
                i++;
                continue;
            }

            if (IsRule(line))
            {
                blocks.Add(new MarkdownRule());
                i++;
                continue;
            }

            if (IsQuote(line))
            {
                var quoted = new List<string>();
                while (i < lines.Count && IsQuote(lines[i]))
                {
                    var content = lines[i].TrimStart()[1..];
                    quoted.Add(content.StartsWith(' ') ? content[1..] : content);
                    i++;
                }
                blocks.Add(new MarkdownQuote(ParseBlocks(quoted, depth + 1)));
                continue;
            }

            if (ListMarkerOf(line) is { } marker)
            {
                i = ParseList(lines, i, marker, blocks, depth);
                continue;
            }

            // A paragraph runs until a blank line or another block; "Text" over "===" or "---" is a heading.
            var paragraph = new List<string> { line };
            i++;
            int? setext = null;
            while (i < lines.Count && !IsBlank(lines[i]))
            {
                var next = lines[i].Trim();
                if (Indent(lines[i]) < 4 && next.Length > 0 && (next.All(c => c == '=') || next.All(c => c == '-')))
                {
                    setext = next[0] == '=' ? 1 : 2;
                    i++;
                    break;
                }
                if (StartsBlock(lines[i]))
                    break;
                paragraph.Add(lines[i]);
                i++;
            }
            var inlines = ParseInlines(JoinLines(paragraph), 0);
            blocks.Add(setext is { } level ? new MarkdownHeading(level, inlines) : new MarkdownParagraph(inlines));
        }
        return blocks;
    }

    private static int ParseList(IReadOnlyList<string> lines, int start, Marker first, List<MarkdownBlock> blocks, int depth)
    {
        var items = new List<IReadOnlyList<MarkdownBlock>>();
        var i = start;
        while (i < lines.Count && ListMarkerOf(lines[i]) is { } marker && SameList(marker, first))
        {
            var item = new List<string> { marker.Content };
            i++;
            while (i < lines.Count)
            {
                var line = lines[i];
                if (IsBlank(line))
                {
                    var next = i;
                    while (next < lines.Count && IsBlank(lines[next]))
                        next++;
                    if (next < lines.Count && Indent(lines[next]) >= marker.ContentIndent)
                    {
                        for (; i < next; i++)
                            item.Add(string.Empty);
                        continue;
                    }
                    break;
                }

                var indent = Indent(line);
                if (indent >= marker.ContentIndent)
                {
                    item.Add(line[marker.ContentIndent..]);
                    i++;
                    continue;
                }
                if (ListMarkerOf(line) is { } inner)
                {
                    if (inner.Indent <= marker.Indent)
                        break;
                    // Indented less than the item's text but more than its marker: still meant as a nested list.
                    item.Add(line[Math.Min(indent, marker.ContentIndent)..]);
                    i++;
                    continue;
                }
                // A wrapped line that is not indented continues the item's text.
                if (item[^1].Length > 0 && !StartsBlock(line))
                {
                    item.Add(line.TrimStart());
                    i++;
                    continue;
                }
                break;
            }
            items.Add(ParseBlocks(item, depth + 1));

            var after = i;
            while (after < lines.Count && IsBlank(lines[after]))
                after++;
            if (after < lines.Count && after > i && ListMarkerOf(lines[after]) is { } following && SameList(following, first))
                i = after;
        }
        blocks.Add(new MarkdownList(first.Ordered, first.Number, items));
        return i;
    }

    private static bool SameList(Marker marker, Marker first) =>
        marker.Ordered == first.Ordered && marker.Delimiter == first.Delimiter && marker.Indent <= first.ContentIndent - 1;

    private static Marker? ListMarkerOf(string line)
    {
        var match = ListMarkerPattern().Match(line);
        if (!match.Success)
            return null;
        var indent = match.Groups[1].Length;
        var ordered = match.Groups[3].Success;
        var markerLength = match.Groups[2].Length;
        var spaces = match.Groups[5].Length;
        var content = match.Groups[6].Value;
        // Five or more spaces after the marker start indented content; the item's text then begins one space in.
        if (spaces > 4)
        {
            content = new string(' ', spaces - 1) + content;
            spaces = 1;
        }
        var contentIndent = indent + markerLength + Math.Max(spaces, 1);
        return new Marker(
            indent,
            ordered,
            ordered ? match.Groups[4].Value[0] : match.Groups[2].Value[0],
            ordered ? int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 1,
            contentIndent,
            content);
    }

    private static bool StartsBlock(string line) =>
        Fence(line) is not null
        || HeadingPattern().IsMatch(line)
        || IsRule(line)
        || IsQuote(line)
        || ListMarkerOf(line) is { } marker && (!marker.Ordered || marker.Number == 1) && marker.Content.Length > 0;

    private static string? Fence(string line)
    {
        if (Indent(line) >= 4)
            return null;
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("```", StringComparison.Ordinal) ? "```"
            : trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~"
            : null;
    }

    private static bool IsRule(string line)
    {
        if (Indent(line) >= 4)
            return false;
        var chars = line.Where(c => c != ' ').ToArray();
        return chars.Length >= 3 && chars[0] is '-' or '*' or '_' && chars.All(c => c == chars[0]);
    }

    private static bool IsQuote(string line) => Indent(line) < 4 && line.TrimStart().StartsWith('>');

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static int Indent(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
            count++;
        return count;
    }

    private static string Unindent(string line, int indent) => line[Math.Min(indent, Indent(line))..];

    /// <summary>Lines of a paragraph: wrapped lines become spaces, two trailing spaces or a backslash a line break.</summary>
    private static string JoinLines(IReadOnlyList<string> lines)
    {
        var text = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].TrimStart();
            var last = i == lines.Count - 1;
            if (!last && line.EndsWith("  ", StringComparison.Ordinal))
                text.Append(line.TrimEnd()).Append('\n');
            else if (!last && line.EndsWith('\\') && !line.EndsWith(@"\\", StringComparison.Ordinal))
                text.Append(line[..^1]).Append('\n');
            else
                text.Append(line.TrimEnd()).Append(last ? string.Empty : " ");
        }
        return text.ToString();
    }

    // ---------------------------------------------------------------- inlines

    [GeneratedRegex(@"^https?://[^\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrlPattern();

    private static List<MarkdownInline> ParseInlines(string text, int depth)
    {
        var result = new List<MarkdownInline>();
        var plain = new StringBuilder();

        void Flush()
        {
            if (plain.Length == 0)
                return;
            result.Add(new MarkdownText(WebUtility.HtmlDecode(plain.ToString())));
            plain.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '\n')
            {
                Flush();
                result.Add(new MarkdownLineBreak());
                i++;
                continue;
            }

            if (c == '`')
            {
                var run = RunLength(text, i, '`');
                var close = FindRun(text, i + run, '`', run);
                if (close >= 0)
                {
                    Flush();
                    var code = text[(i + run)..close];
                    if (code.Length > 2 && code[0] == ' ' && code[^1] == ' ')
                        code = code[1..^1];
                    result.Add(new MarkdownCode(code));
                    i = close + run;
                    continue;
                }
                plain.Append(text, i, run);
                i += run;
                continue;
            }

            if (depth < MaxDepth && (c == '[' || c == '!' && i + 1 < text.Length && text[i + 1] == '['))
            {
                var open = c == '!' ? i + 1 : i;
                if (LinkAt(text, open) is { } link)
                {
                    Flush();
                    result.Add(new MarkdownLink(link.Url, ParseInlines(link.Label, depth + 1)));
                    i = link.End;
                    continue;
                }
            }

            if (c == '<')
            {
                var end = text.IndexOf('>', i + 1);
                if (end > i && BareUrlPattern().Match(text[(i + 1)..end]) is { Success: true } auto && auto.Length == end - i - 1)
                {
                    Flush();
                    result.Add(new MarkdownLink(auto.Value, [new MarkdownText(auto.Value)]));
                    i = end + 1;
                    continue;
                }
            }

            if ((c == 'h' || c == 'H') && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && BareUrlPattern().Match(text[i..]) is { Success: true } bare)
            {
                var url = TrimUrl(bare.Value);
                Flush();
                result.Add(new MarkdownLink(url, [new MarkdownText(url)]));
                i += url.Length;
                continue;
            }

            if ((c == '*' || c == '_') && depth < MaxDepth && Emphasis(text, i, depth) is { } emphasis)
            {
                Flush();
                result.Add(emphasis.Inline);
                i = emphasis.End;
                continue;
            }

            plain.Append(c);
            i++;
        }
        Flush();
        return result;
    }

    private static (MarkdownInline Inline, int End)? Emphasis(string text, int start, int depth)
    {
        var c = text[start];
        var run = RunLength(text, start, c);
        var width = Math.Min(run, 3);
        var after = start + run;
        // An opening run is followed by text, and an underscore one does not sit inside a word (snake_case).
        if (after >= text.Length || char.IsWhiteSpace(text[after]))
            return null;
        if (c == '_' && start > 0 && char.IsLetterOrDigit(text[start - 1]))
            return null;

        for (var close = after; close < text.Length; close++)
        {
            if (text[close] == '`')
            {
                var codeRun = RunLength(text, close, '`');
                var codeEnd = FindRun(text, close + codeRun, '`', codeRun);
                if (codeEnd >= 0)
                    close = codeEnd + codeRun - 1;
                continue;
            }
            if (text[close] != c)
                continue;
            var closeRun = RunLength(text, close, c);
            if (char.IsWhiteSpace(text[close - 1]))
            {
                close += closeRun - 1; // an opening run inside, e.g. the "**" of "*a **b** c*"
                continue;
            }
            // "**" inside an italic span is bold of its own, and a short run cannot close a longer one.
            if (closeRun < width || width == 1 && closeRun == 2)
            {
                close += closeRun - 1;
                continue;
            }
            var end = close + closeRun;
            if (c == '_' && end < text.Length && char.IsLetterOrDigit(text[end]))
            {
                close += closeRun - 1;
                continue;
            }

            // The closing delimiter is the last characters of the run ("**bold *italic***").
            var inner = ParseInlines(text[(start + width)..(end - width)], depth + 1);
            MarkdownInline inline = width switch
            {
                1 => new MarkdownEmphasis(inner),
                2 => new MarkdownStrong(inner),
                _ => new MarkdownStrong([new MarkdownEmphasis(inner)]),
            };
            return (inline, end);
        }
        return null;
    }

    private sealed record LinkMatch(string Label, string Url, int End);

    /// <summary>[label](url "title") starting at <paramref name="open"/> (the '[').</summary>
    private static LinkMatch? LinkAt(string text, int open)
    {
        var level = 0;
        var close = -1;
        for (var j = open; j < text.Length; j++)
        {
            if (text[j] == '\\')
            {
                j++;
                continue;
            }
            if (text[j] == '`')
            {
                var run = RunLength(text, j, '`');
                var end = FindRun(text, j + run, '`', run);
                j = end >= 0 ? end + run - 1 : j + run - 1;
                continue;
            }
            if (text[j] == '[')
                level++;
            else if (text[j] == ']' && --level == 0)
            {
                close = j;
                break;
            }
        }
        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(')
            return null;

        var depth = 0;
        for (var j = close + 2; j < text.Length; j++)
        {
            if (text[j] == '(')
                depth++;
            else if (text[j] == ')' && depth-- == 0)
            {
                var target = text[(close + 2)..j].Trim();
                var space = target.IndexOf(' ');
                var url = (space > 0 ? target[..space] : target).Trim('<', '>');
                return new LinkMatch(text[(open + 1)..close], url, j + 1);
            }
        }
        return null;
    }

    /// <summary>Drops punctuation that ends a sentence rather than the address, and an unmatched closing parenthesis.</summary>
    private static string TrimUrl(string url)
    {
        while (url.Length > 0)
        {
            var last = url[^1];
            if (last is '.' or ',' or ':' or ';' or '!' or '?' or '\'' or '"' or '*' or '_')
                url = url[..^1];
            else if (last == ')' && url.Count(ch => ch == ')') > url.Count(ch => ch == '('))
                url = url[..^1];
            else
                break;
        }
        return url;
    }

    private static bool IsEscapable(char c) => c < 128 && !char.IsAsciiLetterOrDigit(c) && !char.IsWhiteSpace(c);

    private static int RunLength(string text, int start, char c)
    {
        var end = start;
        while (end < text.Length && text[end] == c)
            end++;
        return end - start;
    }

    /// <summary>The next run of exactly <paramref name="length"/> characters <paramref name="c"/>, or -1.</summary>
    private static int FindRun(string text, int from, char c, int length)
    {
        for (var j = from; j < text.Length; j++)
        {
            if (text[j] != c)
                continue;
            var run = RunLength(text, j, c);
            if (run == length)
                return j;
            j += run - 1;
        }
        return -1;
    }
}
