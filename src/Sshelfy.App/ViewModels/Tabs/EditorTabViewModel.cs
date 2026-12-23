using Sshelfy.App.Localization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Services;
using Sshelfy.Core.Sftp;

namespace Sshelfy.App.ViewModels.Tabs;

/// <summary>Plain-text editor for a remote file, saved back over SFTP.</summary>
public sealed partial class EditorTabViewModel : TabViewModel
{
    private readonly SftpTabViewModel _owner;
    private readonly IDialogService _dialogs;
    private readonly StatusBarViewModel _status;
    private readonly bool _usesCrLf;
    private readonly bool _hasBom;
    private string _savedText;

    // The server's copy as this tab last read or wrote it: a different one means somebody else changed the file.
    private RemoteFileEntry _serverFile;
    private long _serverLength;
    private byte[] _serverHash;

    /// <param name="file">The file as the server described it just before <paramref name="content"/> was downloaded.</param>
    public EditorTabViewModel(SftpTabViewModel owner, ISftpSession session, RemoteFileEntry file, byte[] content, IDialogService dialogs, StatusBarViewModel status)
    {
        _owner = owner;
        Session = session;
        RemotePath = file.FullPath;
        _serverFile = file;
        _serverLength = content.Length;
        _serverHash = SHA256.HashData(content);
        _dialogs = dialogs;
        _status = status;
        owner.AcquireSession();

        _hasBom = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF;
        var text = Encoding.UTF8.GetString(content, _hasBom ? 3 : 0, content.Length - (_hasBom ? 3 : 0));
        _usesCrLf = text.Contains("\r\n");
        _savedText = text.Replace("\r\n", "\n");
        Text = _savedText;

        Title = Sshelfy.Core.Sftp.RemotePath.Name(RemotePath);
        Subtitle = $"{owner.Host.DisplayName}:{RemotePath}";
    }

    public ISftpSession Session { get; }

    public string RemotePath { get; }

    public override AppIcon Icon => AppIcon.FileText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(StatusDetail))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Text { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsDirty => Text != _savedText;

    public override string? StatusDetail =>
        Loc.F("{0} lines", Text.Count(c => c == '\n') + 1) + (_usesCrLf ? "  ·  UTF-8  ·  CRLF" : "  ·  UTF-8  ·  LF") + (IsDirty ? "  ·  " + Loc.T("modified") : string.Empty);

    partial void OnTextChanged(string value)
    {
        var name = Sshelfy.Core.Sftp.RemotePath.Name(RemotePath);
        Title = IsDirty ? name + " •" : name;
    }

    private bool CanSave => IsDirty && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsSaving = true;
        try
        {
            // Typing can go on during the upload; what is typed then stays unsaved.
            var text = Text;
            var content = Encode(text);

            // Declining keeps the conflict: the next save asks again rather than overwriting silently.
            if (await ChangedOnServerAsync() && !await _owner.ConfirmOverwriteAsync(RemotePath))
                return;

            using var stream = new MemoryStream(content);
            await Session.UploadAsync(stream, RemotePath, null);
            _savedText = text;
            _serverLength = content.Length;
            _serverHash = SHA256.HashData(content);
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(StatusDetail));
            OnTextChanged(Text);
            _status.Set(Loc.F("Saved {0}", RemotePath), StatusLevel.Ok);
            await RememberServerFileAsync();
            await _owner.RefreshIfShowingAsync(Sshelfy.Core.Sftp.RemotePath.Parent(RemotePath));
        }
        catch (SftpOperationException ex)
        {
            _status.Set(Loc.F("Could not save: {0}", Loc.M(ex.Message)), StatusLevel.Error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private byte[] Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(_usesCrLf ? text.Replace("\n", "\r\n") : text);
        return _hasBom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    /// <summary>Whether the server's copy has other content than this tab last read or wrote. A deleted file is no conflict: saving brings it back.</summary>
    private async Task<bool> ChangedOnServerAsync()
    {
        var now = await Session.StatAsync(RemotePath);
        if (now is null || (now.Modified == _serverFile.Modified && now.Size == _serverFile.Size))
            return false;
        // Checked before downloading, because the file may have grown to any size meanwhile.
        if (now.Size != _serverFile.Size && now.Size != _serverLength)
            return true;

        // The time alone also changes when somebody saves the same content again.
        using var buffer = new MemoryStream();
        await Session.DownloadAsync(RemotePath, buffer, null);
        if (!SHA256.HashData(buffer.ToArray()).AsSpan().SequenceEqual(_serverHash))
            return true;

        _serverFile = now;
        return false;
    }

    private async Task RememberServerFileAsync()
    {
        try
        {
            _serverFile = await Session.StatAsync(RemotePath) ?? _serverFile;
        }
        catch (SftpOperationException)
        {
            // The file is saved; the next save finds an unknown time and compares the content instead.
        }
    }

    public override async Task<bool> ConfirmCloseAsync() =>
        !IsDirty || await _dialogs.ConfirmAsync(Loc.T("Unsaved changes"), Loc.F("Close \"{0}\" without saving?", Sshelfy.Core.Sftp.RemotePath.Name(RemotePath)), Loc.T("Discard changes"), isDestructive: true);

    public override ValueTask DisposeAsync()
    {
        _owner.ReleaseSession();
        return ValueTask.CompletedTask;
    }

    /// <summary>NUL bytes in the first 8 KB are a reliable sign of binary content.</summary>
    public static bool LooksBinary(byte[] content) => content.AsSpan(0, Math.Min(content.Length, 8192)).IndexOf((byte)0) >= 0;
}
