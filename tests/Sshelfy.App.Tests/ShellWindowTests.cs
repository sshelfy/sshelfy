using Avalonia;
using Sshelfy.App.Views;

namespace Sshelfy.App.Tests;

public sealed class ShellWindowTests
{
    [Theory]
    [InlineData(1920, 1032, 1.0, 1280, 800)] // full HD: the size it was designed for
    [InlineData(1366, 720, 1.0, 1280, 680)] // small laptop
    [InlineData(1920, 1008, 1.5, 1264, 632)] // full HD laptop at 150%
    [InlineData(1024, 720, 1.0, 1008, 680)]
    [InlineData(800, 500, 1.0, 820, 520)] // never below the smallest usable size
    public void The_first_size_fits_the_screen(int width, int height, double scaling, double expectedWidth, double expectedHeight) =>
        Assert.Equal(new Size(expectedWidth, expectedHeight),
            ShellWindow.Fit(new Size(1280, 800), new Size(820, 520), new PixelSize(width, height), scaling));
}
