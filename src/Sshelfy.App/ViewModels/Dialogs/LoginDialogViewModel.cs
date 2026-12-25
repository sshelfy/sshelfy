using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <summary>A web page the server wants the user to log in on.</summary>
public sealed partial class LoginLinkViewModel(Uri address, bool isOnly, IShellIntegration shell, IClipboardService clipboard) : ViewModelBase
{
    /// <summary>Tells several links apart; a single one is in the server's text right above.</summary>
    public string? Label { get; } = isOnly ? null : address.AbsoluteUri;

    [RelayCommand]
    private void Open() => shell.OpenUrl(address.AbsoluteUri);

    [RelayCommand]
    private Task Copy() => clipboard.SetTextAsync(address.AbsoluteUri);
}

public sealed partial class LoginAnswerViewModel(LoginQuestion question, bool isFirst) : ViewModelBase
{
    public string Label { get; } = question.Text.Length > 0 ? question.Text : Loc.T("Answer");

    public bool IsFirst { get; } = isFirst;

    /// <summary>'\0' shows what is typed.</summary>
    public char Mask { get; } = question.IsSecret ? '•' : '\0';

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;
}

/// <summary>
/// What the server says and asks before it lets the user in. Without questions it stays open while the server waits for
/// the browser or the phone, and closes by itself when the login is over.
/// </summary>
public sealed partial class LoginDialogViewModel : DialogViewModel<IReadOnlyList<string>>
{
    public LoginDialogViewModel(LoginRequest request, IShellIntegration shell, IClipboardService clipboard)
    {
        Endpoint = request.Endpoint;
        Message = request.Message;
        KeyWasRejected = request.KeyWasRejected;
        Links = [.. request.Links.Select(link => new LoginLinkViewModel(link, request.Links.Count == 1, shell, clipboard))];
        Answers = [.. request.Questions.Select((question, i) => new LoginAnswerViewModel(question, i == 0))];
    }

    public override string Title => Loc.T("Finish logging in");

    public override double Width => 460;

    public string Endpoint { get; }

    public string Message { get; }

    public bool HasMessage => Message.Length > 0;

    public bool KeyWasRejected { get; }

    public IReadOnlyList<LoginLinkViewModel> Links { get; }

    public IReadOnlyList<LoginAnswerViewModel> Answers { get; }

    public bool HasQuestions => Answers.Count > 0;

    public bool IsWaiting => !HasQuestions;

    /// <summary>An empty answer is fine: some servers only want Enter.</summary>
    [RelayCommand]
    private void Submit() => Close([.. Answers.Select(a => a.Text)]);

    /// <summary>The server let the user in, gave up, or went on to the next question.</summary>
    public void LoginOver() => Close([]);
}
