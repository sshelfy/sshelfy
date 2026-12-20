using Sshelfy.Core.Text;
using Xunit;

namespace Sshelfy.Core.Tests;

public sealed class MarkdownTests
{
    private static string Text(MarkdownBlock block) => block switch
    {
        MarkdownHeading h => Markdown.TextOf(h.Content),
        MarkdownParagraph p => Markdown.TextOf(p.Content),
        _ => throw new InvalidOperationException(block.GetType().Name),
    };

    [Fact]
    public void A_changelog_section_keeps_its_headings_and_joins_wrapped_list_lines()
    {
        var blocks = Markdown.Parse("""
            ### Hosts and connections

            - Hosts can have a color, tags and a production mark (host editor, General page). The color shows in the host
              list and as a dot on the host's tabs.
            - SOCKS5, SOCKS4 and HTTP proxies per host.

            ### Fixes

            - One more.
            """);

        Assert.Collection(blocks,
            b => Assert.Equal((3, "Hosts and connections"), (((MarkdownHeading)b).Level, Text(b))),
            b =>
            {
                var list = Assert.IsType<MarkdownList>(b);
                Assert.False(list.Ordered);
                Assert.Equal(2, list.Items.Count);
                Assert.Equal(
                    "Hosts can have a color, tags and a production mark (host editor, General page). The color shows in the host list and as a dot on the host's tabs.",
                    Text(Assert.Single(list.Items[0])));
            },
            b => Assert.Equal("Fixes", Text(b)),
            b => Assert.Single(((MarkdownList)b).Items));
    }

    [Fact]
    public void Nested_and_numbered_lists()
    {
        var blocks = Markdown.Parse("""
            1. First
               - inner a
               - inner b
            2. Second

               More text of the second item.
            3. Third
            """);

        var list = Assert.IsType<MarkdownList>(Assert.Single(blocks));
        Assert.True(list.Ordered);
        Assert.Equal(3, list.Items.Count);
        Assert.Equal(2, Assert.IsType<MarkdownList>(list.Items[0][1]).Items.Count);
        Assert.Equal(["Second", "More text of the second item."], list.Items[1].Select(Text));
    }

    [Fact]
    public void Inline_code_bold_italics_and_links()
    {
        var paragraph = Assert.IsType<MarkdownParagraph>(Assert.Single(Markdown.Parse(
            "Run `./install.sh --uninstall`, choose **More info → Run anyway**, see *the* [release page](https://github.com/sshelfy/sshelfy/releases) or https://example.com/a_b.")));

        Assert.Collection(paragraph.Content,
            i => Assert.Equal("Run ", ((MarkdownText)i).Text),
            i => Assert.Equal("./install.sh --uninstall", ((MarkdownCode)i).Text),
            i => Assert.Equal(", choose ", ((MarkdownText)i).Text),
            i => Assert.Equal("More info → Run anyway", Markdown.TextOf(((MarkdownStrong)i).Content)),
            i => Assert.Equal(", see ", ((MarkdownText)i).Text),
            i => Assert.Equal("the", Markdown.TextOf(((MarkdownEmphasis)i).Content)),
            i => Assert.Equal(" ", ((MarkdownText)i).Text),
            i => Assert.Equal(("https://github.com/sshelfy/sshelfy/releases", "release page"), (((MarkdownLink)i).Url, Markdown.TextOf(((MarkdownLink)i).Content))),
            i => Assert.Equal(" or ", ((MarkdownText)i).Text),
            i => Assert.Equal("https://example.com/a_b", ((MarkdownLink)i).Url),
            i => Assert.Equal(".", ((MarkdownText)i).Text));
    }

    [Theory]
    [InlineData("snake_case_name stays", "snake_case_name stays")]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    [InlineData(@"\*not italic\*", "*not italic*")]
    [InlineData("a ** b", "a ** b")]
    [InlineData("&lt;tag&gt; &amp; more", "<tag> & more")]
    [InlineData("an `unclosed code", "an `unclosed code")]
    [InlineData("[not a link] here", "[not a link] here")]
    public void Text_that_only_looks_like_markup_stays_text(string markdown, string expected)
    {
        var paragraph = Assert.IsType<MarkdownParagraph>(Assert.Single(Markdown.Parse(markdown)));
        Assert.All(paragraph.Content, i => Assert.IsType<MarkdownText>(i));
        Assert.Equal(expected, Markdown.TextOf(paragraph.Content));
    }

    [Fact]
    public void Bold_with_italics_inside_and_italics_with_bold_inside()
    {
        var bold = (MarkdownStrong)((MarkdownParagraph)Markdown.Parse("**bold *italic***")[0]).Content[0];
        Assert.IsType<MarkdownEmphasis>(bold.Content[1]);

        var italic = (MarkdownEmphasis)((MarkdownParagraph)Markdown.Parse("*a **b** c*")[0]).Content[0];
        Assert.Equal("a b c", Markdown.TextOf(italic.Content));
        Assert.IsType<MarkdownStrong>(italic.Content[1]);
    }

    [Fact]
    public void Code_blocks_quotes_rules_and_underlined_headings()
    {
        var blocks = Markdown.Parse("""
            Title
            =====

            ```powershell
            winget install sshelfy
              indented line
            ```

            > Quoted **text**
            > on two lines.

            ---
            Line one\
            line two
            """);

        Assert.Collection(blocks,
            b => Assert.Equal(1, ((MarkdownHeading)b).Level),
            b => Assert.Equal(("winget install sshelfy\n  indented line", "powershell"), (((MarkdownCodeBlock)b).Code, ((MarkdownCodeBlock)b).Language)),
            b => Assert.Equal("Quoted text on two lines.", Text(Assert.Single(((MarkdownQuote)b).Content))),
            b => Assert.IsType<MarkdownRule>(b),
            b => Assert.Equal("Line one\nline two", Text(b)));
        Assert.Equal("two trailing spaces\nbreak the line", Text(Markdown.Parse("two trailing spaces  \nbreak the line")[0]));
    }

    [Fact]
    public void Empty_or_missing_notes()
    {
        Assert.Empty(Markdown.Parse(null));
        Assert.Empty(Markdown.Parse("\r\n  \r\n"));
    }

    [Fact]
    public void Very_deep_nesting_does_not_overflow()
    {
        var deep = string.Concat(Enumerable.Range(0, 200).Select(i => new string(' ', i * 2) + "- item\n"));
        Assert.Single(Markdown.Parse(deep));
        Assert.Single(Markdown.Parse(new string('>', 500) + " deep"));
        Assert.Single(Markdown.Parse(new string('[', 2000) + "x" + new string('*', 2000)));
    }
}
