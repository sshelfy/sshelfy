using Sshelfy.App.Localization;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.Core.Sftp;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <summary>"The file already exists": overwrite, skip, keep both or resume.</summary>
public sealed partial class TransferConflictDialogViewModel(TransferConflict conflict) : DialogViewModel<ConflictDecision>
{
    public override string Title => Loc.T("File already exists");

    public override double Width => 480;

    public string Message => conflict.Direction == TransferDirection.Upload
        ? Loc.F("\"{0}\" already exists on the server in {1}.", conflict.Name, RemotePath.Parent(conflict.TargetPath))
        : Loc.F("\"{0}\" already exists in {1}.", conflict.Name, Path.GetDirectoryName(conflict.TargetPath));

    public string ExistingText => Describe(conflict.ExistingSize, conflict.ExistingModified);

    public string SourceText => Describe(conflict.SourceSize, conflict.SourceModified);

    public bool CanResume => conflict.CanResume;

    public string ResumeHint => Loc.F("The existing file looks like an interrupted copy: {0} of {1}.", ByteSize.Format(conflict.ExistingSize), ByteSize.Format(conflict.SourceSize));

    /// <summary>Only offered while copying a folder, where more conflicts may follow.</summary>
    public bool CanApplyToAll => conflict.IsPartOfFolder;

    [ObservableProperty]
    public partial bool ApplyToAll { get; set; }

    [RelayCommand]
    private void Choose(ConflictChoice choice) => Close(new ConflictDecision(choice, ApplyToAll));

    [RelayCommand]
    private void CancelTransfer() => Close(new ConflictDecision(ConflictChoice.Cancel));

    private static string Describe(long size, DateTimeOffset modified) =>
        $"{ByteSize.Format(size)}  ·  {(modified == default ? Loc.T("unknown date") : modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}";
}
