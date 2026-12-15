using CommunityToolkit.Mvvm.ComponentModel;

namespace Sshelfy.App.ViewModels.Tabs;

/// <summary>A document in the main tab strip (terminal, SFTP browser, welcome page…).</summary>
public abstract partial class TabViewModel : ViewModelBase, IAsyncDisposable
{
    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Subtitle { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public abstract AppIcon Icon { get; }

    /// <summary>True while the tab's session is being recorded (shows a dot on the tab).</summary>
    public virtual bool IsRecording => false;

    /// <summary>Something happened while the tab was in the background (a highlight trigger, a long command finished).</summary>
    [ObservableProperty]
    public partial bool HasAlert { get; set; }

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
            HasAlert = false;
    }

    // ---------------------------------------------------------------- tab group (kept up to date by the workspace)

    [ObservableProperty]
    public partial TabGroupViewModel? Group { get; internal set; }

    /// <summary>The group's label is drawn before this tab.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsInStrip))]
    public partial bool IsFirstInGroup { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsInStrip))]
    public partial bool IsInCollapsedGroup { get; internal set; }

    /// <summary>A collapsed group keeps only its label (on its first tab) in the strip.</summary>
    public bool ShowsInStrip => !IsInCollapsedGroup || IsFirstInGroup;

    /// <summary>The groups this tab can join, for its context menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupChoices))]
    public partial IReadOnlyList<TabGroupChoice> GroupChoices { get; internal set; } = [];

    public bool HasGroupChoices => GroupChoices.Count > 0;

    /// <summary>The color mark of the tab's host (shown as a dot on the tab).</summary>
    public virtual Sshelfy.Core.Settings.LabelColor? HostColor => null;

    /// <summary>The tab works on a production server (red mark on the tab).</summary>
    public virtual bool IsProduction => false;

    /// <summary>Context shown on the right side of the status bar while this tab is active.</summary>
    public virtual string? StatusDetail => null;

    /// <summary>Resource usage of the tab's server, shown in the status bar (null hides it).</summary>
    public virtual string? ServerStats => null;

    /// <summary>The server panel's data for this tab's SSH session (null for tabs without one).</summary>
    public virtual ServerPanelViewModel? ServerPanel => null;

    /// <summary>Set while the server panel shows this tab, so the session reads the details more often.</summary>
    public virtual bool WantsServerDetails { get; set; }

    public virtual bool IsConnected => false;

    public virtual bool CanClose => true;

    /// <summary>Gives the tab a chance to cancel closing (e.g. unsaved changes).</summary>
    public virtual Task<bool> ConfirmCloseAsync() => Task.FromResult(true);

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
