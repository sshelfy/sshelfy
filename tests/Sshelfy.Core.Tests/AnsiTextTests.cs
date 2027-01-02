using Sshelfy.Core.Terminal;
using Sshelfy.Core.Text;

namespace Sshelfy.Core.Tests;

public sealed class AnsiTextTests
{
    [Fact]
    public void Colors_become_spans_and_codes_disappear()
    {
        var log = AnsiText.Parse("a \e[32mgreen\e[39m \e[1;91mbad\e[0m \e[38;5;3mWARN\e[m \e[38;2;1;2;3mrgb");

        Assert.Equal("a green bad WARN rgb", log.Text);
        Assert.Equal(
            [
                new AnsiSpan(2, 5, TerminalColor.Indexed(2), false),
                new AnsiSpan(8, 3, TerminalColor.Indexed(9), true),
                new AnsiSpan(12, 4, TerminalColor.Indexed(3), false),
                new AnsiSpan(17, 3, TerminalColor.Rgb(1, 2, 3), false),
            ],
            log.Spans);
    }

    [Theory]
    [InlineData("line\r\nnext\ttab", "line\nnext\ttab")]
    [InlineData("\e]0;title\atext\e[2K\e[1A", "text")]
    [InlineData("\e[48;5;1mbackground\e[38;5m", "background")]
    [InlineData("cut off \e[3", "cut off 3")]
    public void Other_control_codes_are_dropped(string raw, string expected) => Assert.Equal(expected, AnsiText.Strip(raw));
}
