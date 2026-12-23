using Avalonia.Headless.XUnit;
using Sshelfy.App.ViewModels;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Sftp;

namespace Sshelfy.App.Tests;

/// <summary>Saving in the built-in editor when the file may have changed on the server meanwhile.</summary>
public sealed class EditorSaveTests
{
    private const string Notes = "/home/me/notes.txt";

    private readonly MemorySftp _server = new("/home/me", Notes);
    private readonly ScriptedDialogs _dialogs = new();

    private async Task<EditorTabViewModel> OpenAsync(string content, string? changedAfterListing = null)
    {
        _server.Write(Notes, content);
        var workspace = new WorkspaceViewModel();
        var tab = new SftpTabViewModel(new HostProfile { Address = "server", Username = "me" }, null, null, _server, new DirectResolver(),
            new TransferQueue(), _dialogs, new NoFiles(), new MemorySettings(), new NoClipboard(), workspace,
            new StatusBarViewModel(), new NoActivity(), new NoLocalFiles(), new NoShell());
        await tab.ConnectAsync();
        if (changedAfterListing is not null)
            _server.Write(Notes, changedAfterListing);
        await tab.OpenCommand.ExecuteAsync(tab.Entries.Single(e => e.Name == "notes.txt"));
        return Assert.IsType<EditorTabViewModel>(workspace.ActiveTab);
    }

    [AvaloniaTheory]
    [InlineData("changed by a colleague")]
    [InlineData("0riginal")] // the same length: only the time tells
    public async Task A_file_changed_on_the_server_is_not_overwritten_without_asking(string theirs)
    {
        var editor = await OpenAsync("original");
        _server.Write(Notes, theirs);
        editor.Text = "mine";

        _dialogs.ConfirmResult = false;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["File changed on the server"], _dialogs.Asked);
        Assert.Equal(theirs, _server.Read(Notes));
        Assert.True(editor.IsDirty);

        // Declining does not settle it: the next save asks again.
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, _dialogs.Asked.Count);
        Assert.Empty(_server.Uploaded);

        _dialogs.ConfirmResult = true;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("mine", _server.Read(Notes));
        Assert.False(editor.IsDirty);

        // Overwritten once, the file is this tab's again.
        editor.Text = "mine again";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(3, _dialogs.Asked.Count);
        Assert.Equal("mine again", _server.Read(Notes));
    }

    [AvaloniaFact]
    public async Task Saving_again_and_again_asks_nothing()
    {
        var editor = await OpenAsync("original");

        foreach (var text in new[] { "first", "second", "a longer third" })
        {
            editor.Text = text;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Equal(text, _server.Read(Notes));
        }

        Assert.Empty(_dialogs.Asked);
    }

    [AvaloniaFact]
    public async Task The_same_content_saved_by_somebody_else_is_no_conflict()
    {
        var editor = await OpenAsync("original");
        _server.Write(Notes, "original");

        editor.Text = "mine";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Asked);
        Assert.Equal("mine", _server.Read(Notes));
    }

    [AvaloniaFact]
    public async Task A_change_made_before_the_file_was_opened_is_no_conflict()
    {
        var editor = await OpenAsync("original", changedAfterListing: "newer than the list");
        Assert.Equal("newer than the list", editor.Text);

        editor.Text = "mine";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Asked);
        Assert.Equal("mine", _server.Read(Notes));
    }

    [AvaloniaFact]
    public async Task Text_typed_during_the_upload_stays_unsaved()
    {
        var editor = await OpenAsync("original");
        var gate = new TaskCompletionSource();
        _server.UploadGate = gate.Task;

        editor.Text = "sent";
        var saving = editor.SaveCommand.ExecuteAsync(null);
        editor.Text = "sent and more";
        gate.SetResult();
        await saving;

        Assert.Equal("sent", _server.Read(Notes));
        Assert.True(editor.IsDirty);
        Assert.True(editor.SaveCommand.CanExecute(null));
    }
}
