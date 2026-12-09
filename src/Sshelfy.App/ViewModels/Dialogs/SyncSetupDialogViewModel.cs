using Sshelfy.App.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Sync;

namespace Sshelfy.App.ViewModels.Dialogs;

public sealed record SyncSetup(string Folder, string Password);

/// <summary>Turns sync on: a folder that another tool keeps in sync, and the password of the sync file.</summary>
public sealed partial class SyncSetupDialogViewModel : DialogViewModel<SyncSetup>
{
    public const int MinimumLength = 8;

    private readonly IFilePickerService _files;

    public SyncSetupDialogViewModel(IFilePickerService files) => _files = files;

    public override string Title => Loc.T("Turn on sync");

    public override double Width => 480;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyPropertyChangedFor(nameof(JoinsExisting), nameof(NeedsConfirmation), nameof(PasswordHint))]
    public partial string Folder { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Confirmation { get; set; } = string.Empty;

    /// <summary>The folder already holds a sync file from another device: its password is needed, not a new one.</summary>
    public bool JoinsExisting => Folder.Length > 0 && File.Exists(SyncService.PathIn(Folder));

    public bool NeedsConfirmation => !JoinsExisting;

    public string PasswordHint => JoinsExisting
        ? Loc.T("This folder already has a sync file. Enter the sync password you chose on your other device.")
        : Loc.F("At least {0} characters. Use the same password on every device. It is separate from your master password.", MinimumLength);

    [RelayCommand]
    private async Task ChooseFolder()
    {
        if (await _files.PickFolderAsync(Loc.T("Choose the sync folder")) is { } folder)
            Folder = folder;
    }

    private bool CanSave => Folder.Length > 0 && Password.Length > 0 && (JoinsExisting || Confirmation.Length > 0);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (!Directory.Exists(Folder))
        {
            Error = Loc.T("The folder does not exist.");
            return;
        }
        if (!JoinsExisting)
        {
            if (Password.Length < MinimumLength)
            {
                Error = Loc.F("Use at least {0} characters.", MinimumLength);
                return;
            }
            if (Password != Confirmation)
            {
                Error = Loc.T("The passwords do not match.");
                return;
            }
        }
        Close(new SyncSetup(Folder, Password));
    }
}
