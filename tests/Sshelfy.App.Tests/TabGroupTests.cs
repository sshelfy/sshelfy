using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;

namespace Sshelfy.App.Tests;

public sealed class TabGroupTests
{
    private static readonly ICommand Nothing = new RelayCommand(() => { });

    private static (WorkspaceViewModel Workspace, TabViewModel[] Tabs) Open(int count)
    {
        var workspace = new WorkspaceViewModel();
        var tabs = Enumerable.Range(0, count).Select(i => (TabViewModel)new WelcomeTabViewModel(Nothing, Nothing) { Title = $"t{i}" }).ToArray();
        foreach (var tab in tabs)
            workspace.Open(tab);
        return (workspace, tabs);
    }

    private static string Order(WorkspaceViewModel workspace) => string.Join(" ", workspace.Tabs.Select(t => t.Title));

    [Fact]
    public void Adding_a_tab_to_a_group_moves_it_next_to_the_others_and_marks_the_first()
    {
        var (workspace, t) = Open(4);
        var group = workspace.NewGroup(t[0])!;

        workspace.AddToGroup(t[3], group);

        Assert.Equal("t0 t3 t1 t2", Order(workspace));
        Assert.True(t[0].IsFirstInGroup);
        Assert.False(t[3].IsFirstInGroup);
        Assert.Same(group, t[3].Group);
        Assert.Equal([group], workspace.Groups);
        Assert.Contains(t[1].GroupChoices, c => c.Group == group);
        Assert.DoesNotContain(t[3].GroupChoices, c => c.Group == group);
    }

    [Fact]
    public void Removing_a_tab_from_a_group_puts_it_after_the_group()
    {
        var (workspace, t) = Open(3);
        var group = workspace.NewGroup(t[0])!;
        workspace.AddToGroup(t[1], group);

        workspace.RemoveFromGroupCommand.Execute(t[0]);

        Assert.Equal("t1 t0 t2", Order(workspace));
        Assert.Null(t[0].Group);
        Assert.True(t[1].IsFirstInGroup);
    }

    [Fact]
    public void A_collapsed_group_keeps_only_its_label_and_opens_again_when_one_of_its_tabs_is_activated()
    {
        var (workspace, t) = Open(3);
        var group = workspace.NewGroup(t[0])!;
        workspace.AddToGroup(t[1], group);
        workspace.ActiveTab = t[2];

        workspace.ToggleGroupCommand.Execute(group);

        Assert.True(group.IsCollapsed);
        Assert.True(t[0].ShowsInStrip);   // the label
        Assert.True(t[0].IsInCollapsedGroup);
        Assert.False(t[1].ShowsInStrip);
        Assert.True(t[2].ShowsInStrip);

        workspace.ActiveTab = t[1];

        Assert.False(group.IsCollapsed);
        Assert.True(t[1].ShowsInStrip);
    }

    [Fact]
    public void Collapsing_the_group_of_the_active_tab_moves_to_a_visible_tab()
    {
        var (workspace, t) = Open(2);
        var group = workspace.NewGroup(t[1])!;
        workspace.ActiveTab = t[1];

        workspace.ToggleGroupCommand.Execute(group);

        Assert.True(group.IsCollapsed);
        Assert.Same(t[0], workspace.ActiveTab);
    }

    [Fact]
    public void A_dragged_group_moves_as_a_block_and_lands_beside_another_group()
    {
        var (workspace, t) = Open(5);
        var first = workspace.NewGroup(t[0])!;
        workspace.AddToGroup(t[1], first);
        var second = workspace.NewGroup(t[3])!;
        workspace.AddToGroup(t[4], second);

        workspace.DropOnTabCommand.Execute(new EntryDropRequest(first, t[3]));

        Assert.Equal("t2 t3 t4 t0 t1", Order(workspace));
        Assert.True(t[3].IsFirstInGroup);
        Assert.True(t[0].IsFirstInGroup);

        workspace.DropOnTabCommand.Execute(new EntryDropRequest(first, t[2]));

        Assert.Equal("t0 t1 t2 t3 t4", Order(workspace));
    }

    [Fact]
    public void A_tab_dragged_onto_a_grouped_tab_joins_that_group()
    {
        var (workspace, t) = Open(3);
        var group = workspace.NewGroup(t[0])!;

        workspace.DropOnTabCommand.Execute(new EntryDropRequest(t[2], t[0]));

        Assert.Equal("t2 t0 t1", Order(workspace));
        Assert.Same(group, t[2].Group);
        Assert.True(t[2].IsFirstInGroup);
        Assert.False(t[0].IsFirstInGroup);
    }

    [Fact]
    public void Ungrouping_keeps_the_tabs_in_place()
    {
        var (workspace, t) = Open(3);
        var group = workspace.NewGroup(t[1])!;
        workspace.AddToGroup(t[2], group);

        workspace.UngroupCommand.Execute(group);

        Assert.Equal("t0 t1 t2", Order(workspace));
        Assert.All(t, tab => Assert.Null(tab.Group));
        Assert.Empty(workspace.Groups);
    }
}
