using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Sshelfy.App.Behaviors;

/// <summary>
/// Keeps a list at its newest (last) row while rows are added, the way a terminal does: only when it is there already,
/// so reading further up is not disturbed. A new set of rows always starts at the end.
/// </summary>
public static class StickToEnd
{
    /// <summary>Null leaves the list alone; false only jumps to the end for a new set of rows.</summary>
    public static readonly AttachedProperty<bool?> IsActiveProperty =
        AvaloniaProperty.RegisterAttached<ListBox, bool?>("IsActive", typeof(StickToEnd));

    private static readonly AttachedProperty<bool> IsAtEndProperty =
        AvaloniaProperty.RegisterAttached<ListBox, bool>("IsAtEnd", typeof(StickToEnd), defaultValue: true);

    // New rows came while the list was hidden and could not scroll.
    private static readonly AttachedProperty<bool> IsWaitingProperty =
        AvaloniaProperty.RegisterAttached<ListBox, bool>("IsWaiting", typeof(StickToEnd));

    static StickToEnd()
    {
        IsActiveProperty.Changed.AddClassHandler<ListBox>((list, _) =>
        {
            list.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
            list.PropertyChanged -= OnListChanged;
            if (GetIsActive(list) is null)
                return;
            list.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
            list.PropertyChanged += OnListChanged;
        });
    }

    public static bool? GetIsActive(ListBox list) => list.GetValue(IsActiveProperty);

    public static void SetIsActive(ListBox list, bool? value) => list.SetValue(IsActiveProperty, value);

    private static void OnListChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not ListBox list || e.Property != ItemsControl.ItemsSourceProperty)
            return;
        list.SetValue(IsAtEndProperty, true);
        list.SetValue(IsWaitingProperty, !list.IsEffectivelyVisible);
        ScrollSoon(list);
    }

    private static void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ListBox list || e.Source is not ScrollViewer scroll)
            return;

        if (list.GetValue(IsWaitingProperty))
        {
            list.SetValue(IsWaitingProperty, false);
            list.SetValue(IsAtEndProperty, true);
            ScrollSoon(list);
        }
        else if (e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0)
            list.SetValue(IsAtEndProperty, scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 8); // the user scrolled
        else if (list.SelectedItem is { } chosen && e.ViewportDelta.Y != 0)
            Dispatcher.UIThread.Post(() => list.ScrollIntoView(chosen), DispatcherPriority.Background); // its details took the room it was in
        else if (GetIsActive(list) == true && list.GetValue(IsAtEndProperty))
            ScrollSoon(list);
    }

    // After layout: the rows that were just added have no size before.
    private static void ScrollSoon(ListBox list) => Dispatcher.UIThread.Post(() =>
    {
        if (list.ItemCount > 0 && list.GetValue(IsAtEndProperty))
            list.ScrollIntoView(list.ItemCount - 1);
    }, DispatcherPriority.Background);
}
