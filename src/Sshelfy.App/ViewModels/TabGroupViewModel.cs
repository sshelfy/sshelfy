using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.ViewModels;

/// <summary>A named, colored set of neighboring tabs in the tab strip; it can be collapsed to its label.</summary>
public sealed partial class TabGroupViewModel : ViewModelBase
{
    public TabGroupViewModel(Guid id, string name, TabGroupColor color, bool isCollapsed = false)
    {
        Id = id;
        Name = name;
        Color = color;
        IsCollapsed = isCollapsed;
        ColorChoices = Enum.GetValues<TabGroupColor>()
            .Select(c => new TabGroupColorChoice(c, new RelayCommand(() => Color = c)))
            .ToList();
    }

    public Guid Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial TabGroupColor Color { get; set; }

    [ObservableProperty]
    public partial bool IsCollapsed { get; set; }

    /// <summary>The colors offered in the group's menu.</summary>
    public IReadOnlyList<TabGroupColorChoice> ColorChoices { get; }

    public SavedTabGroup ToSaved() => new(Id, Name, Color, IsCollapsed);
}

public sealed record TabGroupColorChoice(TabGroupColor Color, ICommand Command)
{
    public string Name => Color.ToString();
}

/// <summary>An entry of a tab's "Add to group" menu.</summary>
public sealed record TabGroupChoice(TabGroupViewModel Group, ICommand Command);
