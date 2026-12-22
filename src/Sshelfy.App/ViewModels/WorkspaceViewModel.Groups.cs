using Sshelfy.App.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.ViewModels;

/// <summary>
/// Tab groups. The tabs of a group always sit next to each other in <see cref="Tabs"/>; every change to the
/// tabs or a group refreshes the flags the tab strip draws from (label on the first tab, collapsed tabs hidden).
/// </summary>
public sealed partial class WorkspaceViewModel
{
    private readonly HashSet<TabGroupViewModel> _watchedGroups = [];

    public WorkspaceViewModel()
    {
        Tabs.CollectionChanged += (_, _) => RefreshGroups();
    }

    /// <summary>The groups that have tabs, in strip order.</summary>
    public ObservableCollection<TabGroupViewModel> Groups { get; } = [];

    /// <summary>Starts a new group with <paramref name="tab"/> in it.</summary>
    public TabGroupViewModel? NewGroup(TabViewModel? tab)
    {
        if (tab is null || !Tabs.Contains(tab))
            return null;
        var used = Groups.Select(g => g.Color).ToHashSet();
        var color = Enum.GetValues<LabelColor>().FirstOrDefault(c => !used.Contains(c));
        var group = new TabGroupViewModel(Guid.NewGuid(), NextGroupName(), color);
        Leave(tab);
        tab.Group = group;
        RefreshGroups();
        return group;
    }

    /// <summary>Moves <paramref name="tab"/> into <paramref name="group"/>, next to its other tabs.</summary>
    public void AddToGroup(TabViewModel tab, TabGroupViewModel group)
    {
        if (!Tabs.Contains(tab) || tab.Group == group)
            return;
        Leave(tab);
        var last = Tabs.LastOrDefault(t => t.Group == group);
        tab.Group = group;
        if (last is not null)
            MoveTab(tab, Tabs.IndexOf(last) + (Tabs.IndexOf(tab) > Tabs.IndexOf(last) ? 1 : 0));
        // The active tab never hides in a collapsed group.
        if (group.IsCollapsed && ActiveTab == tab)
            group.IsCollapsed = false;
        RefreshGroups();
    }

    [RelayCommand]
    private void RemoveFromGroup(TabViewModel? tab)
    {
        if (tab?.Group is null)
            return;
        Leave(tab);
        RefreshGroups();
    }

    [RelayCommand]
    private void ToggleGroup(TabGroupViewModel? group)
    {
        if (group is null)
            return;
        group.IsCollapsed = !group.IsCollapsed;
        // The active tab never hides: collapsing its group moves to the nearest visible tab.
        if (group.IsCollapsed && ActiveTab?.Group == group)
            ActiveTab = Tabs.FirstOrDefault(t => t.Group != group) ?? ActiveTab;
    }

    /// <summary>Takes the tabs out of the group; they stay where they are.</summary>
    [RelayCommand]
    private void Ungroup(TabGroupViewModel? group)
    {
        foreach (var tab in Tabs.Where(t => t.Group == group))
            tab.Group = null;
        RefreshGroups();
    }

    [RelayCommand]
    private async Task CloseGroup(TabGroupViewModel? group)
    {
        foreach (var tab in Tabs.Where(t => t.Group == group).ToList())
            await CloseTab(tab);
    }

    private bool CanDropOnTab(EntryDropRequest? request) =>
        request is { Target: TabViewModel target } && Tabs.Contains(target) && request.Payload switch
        {
            TabViewModel tab => Tabs.Contains(tab) && tab != target,
            TabGroupViewModel group => target.Group != group,
            _ => false,
        };

    /// <summary>
    /// A tab dragged onto another tab takes its place and joins its group (or leaves its own); a group's label
    /// dragged onto a tab moves the whole group there, keeping clear of other groups.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDropOnTab))]
    private void DropOnTab(EntryDropRequest? request)
    {
        if (request is not { Target: TabViewModel target } || !CanDropOnTab(request))
            return;

        if (request.Payload is TabViewModel tab)
        {
            // Moving right lands after the target, moving left before it; either way inside the target's group.
            tab.Group = target.Group;
            MoveTab(tab, Tabs.IndexOf(target));
        }
        else if (request.Payload is TabGroupViewModel group)
        {
            var members = Tabs.Where(t => t.Group == group).ToList();
            var forward = Tabs.IndexOf(target) > Tabs.IndexOf(members[0]);
            // Land beside the target's whole group, never inside it.
            var anchor = target.Group is { } other
                ? (forward ? Tabs.Last(t => t.Group == other) : Tabs.First(t => t.Group == other))
                : target;
            // Move (not remove and insert) so the tabs' views stay alive. Each move lands right after the
            // anchor going forward, or right before it going back, so the order is kept by walking the
            // members from the far end going forward.
            foreach (var member in forward ? Enumerable.Reverse(members) : members)
                MoveTab(member, Tabs.IndexOf(anchor));
        }

        RefreshGroups();
    }

    /// <summary>
    /// Restores a saved group onto a reopened tab (layouts, last session). Groups come back expanded, since each
    /// reopened tab becomes active; <see cref="CollapseRestored"/> collapses them once every tab is open.
    /// </summary>
    public void RestoreGroup(TabViewModel tab, SavedTabGroup saved, IDictionary<Guid, TabGroupViewModel> restored)
    {
        if (!restored.TryGetValue(saved.Id, out var group))
            restored[saved.Id] = group = new TabGroupViewModel(Guid.NewGuid(), saved.Name, saved.Color);
        AddToGroup(tab, group);
    }

    public void CollapseRestored(IEnumerable<SavedTabGroup> saved, IDictionary<Guid, TabGroupViewModel> restored)
    {
        foreach (var savedGroup in saved.Where(g => g.IsCollapsed).DistinctBy(g => g.Id))
        {
            if (restored.TryGetValue(savedGroup.Id, out var group) && !group.IsCollapsed)
                ToggleGroup(group);
        }
    }

    /// <summary>Takes <paramref name="tab"/> out of its group, moving it past the group's other tabs first.</summary>
    private void Leave(TabViewModel tab)
    {
        if (tab.Group is not { } group)
            return;
        var last = Tabs.Last(t => t.Group == group);
        if (last != tab)
            MoveTab(tab, Tabs.IndexOf(last));
        tab.Group = null;
    }

    private void MoveTab(TabViewModel tab, int index)
    {
        var from = Tabs.IndexOf(tab);
        index = Math.Clamp(index, 0, Tabs.Count - 1);
        if (from < 0 || from == index)
            return;
        var active = ActiveTab;
        Tabs.Move(from, index);
        // Moving can make the strip's selection jump; keep the tab that was active.
        if (ActiveTab != active)
            ActiveTab = active;
    }

    private string NextGroupName()
    {
        for (var n = 1; ; n++)
        {
            var name = Loc.F("Group {0}", n);
            if (Groups.All(g => g.Name != name))
                return name;
        }
    }

    private void RefreshGroups()
    {
        var present = new List<TabGroupViewModel>();
        TabGroupViewModel? previous = null;
        foreach (var tab in Tabs)
        {
            var group = tab.Group;
            tab.IsFirstInGroup = group is not null && group != previous;
            tab.IsInCollapsedGroup = group?.IsCollapsed == true;
            if (group is not null && !present.Contains(group))
                present.Add(group);
            previous = group;
        }

        foreach (var gone in _watchedGroups.Except(present).ToList())
        {
            gone.PropertyChanged -= OnGroupChanged;
            _watchedGroups.Remove(gone);
        }
        foreach (var group in present.Where(_watchedGroups.Add))
            group.PropertyChanged += OnGroupChanged;

        if (!Groups.SequenceEqual(present))
        {
            Groups.Clear();
            foreach (var group in present)
                Groups.Add(group);
        }

        foreach (var tab in Tabs)
        {
            var current = tab;
            tab.GroupChoices = present
                .Where(g => g != current.Group)
                .Select(g => new TabGroupChoice(g, new RelayCommand(() => AddToGroup(current, g))))
                .ToList();
        }
    }

    private void OnGroupChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabGroupViewModel.IsCollapsed))
            RefreshGroups();
    }
}
