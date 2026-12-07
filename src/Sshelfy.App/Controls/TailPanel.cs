using Avalonia;
using Avalonia.Controls;

namespace Sshelfy.App.Controls;

/// <summary>
/// Shows its child at its natural width; when that does not fit, the end stays visible and the start is cut off.
/// Used for the path bar, where the current folder matters more than the root.
/// </summary>
public sealed class TailPanel : Decorator
{
    public TailPanel()
    {
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child)
            return default;

        child.Measure(availableSize.WithWidth(double.PositiveInfinity));
        return new Size(Math.Min(child.DesiredSize.Width, availableSize.Width), child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } child)
        {
            var width = child.DesiredSize.Width;
            child.Arrange(new Rect(Math.Min(0, finalSize.Width - width), 0, width, finalSize.Height));
        }

        return finalSize;
    }
}
