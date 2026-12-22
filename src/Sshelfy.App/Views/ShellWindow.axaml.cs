using Avalonia;
using Avalonia.Controls;

namespace Sshelfy.App.Views;

public partial class ShellWindow : Window
{
    /// <summary>Room for the title bar and borders of the system, which Width and Height do not include.</summary>
    private static readonly Size Frame = new(16, 40);

    public ShellWindow()
    {
        InitializeComponent();

        // The window opens centered, so on a smaller screen its title bar would end up above the top edge.
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen)
            (Width, Height) = Fit(new Size(Width, Height), new Size(MinWidth, MinHeight), screen.WorkingArea.Size, screen.Scaling);
    }

    /// <summary>The wanted size, or as much of it as the work area (in pixels) has room for.</summary>
    internal static Size Fit(Size wanted, Size smallest, PixelSize workArea, double scaling)
    {
        var room = workArea.ToSize(scaling);
        return new Size(
            Math.Max(smallest.Width, Math.Min(wanted.Width, room.Width - Frame.Width)),
            Math.Max(smallest.Height, Math.Min(wanted.Height, room.Height - Frame.Height)));
    }
}
