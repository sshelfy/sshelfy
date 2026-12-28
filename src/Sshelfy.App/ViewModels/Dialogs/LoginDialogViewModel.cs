using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sshelfy.App.Localization;
using Sshelfy.App.Services;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <summary>A web page the server wants the user to log in on.</summary>
/// <param name="codeToPaste">Copied with the first click on the button, so it only has to be pasted on the page.</param>
/// <param name="opened">Called when the page was opened.</param>
public sealed partial class LoginLinkViewModel(Uri address, bool isOnly, string? codeToPaste, IShellIntegration shell, IClipboardService clipboard, Action opened) : ViewModelBase
{
    /// <summary>The address as the server wrote it.</summary>
    public string Address { get; } = address.OriginalString;

    /// <summary>Tells several links apart; a single one is in the server's text.</summary>
    public string? Label { get; } = isOnly ? null : address.AbsoluteUri;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenText))]
    public partial bool IsOpened { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    public partial bool IsCopied { get; private set; }

    public string OpenText => IsOpened ? Loc.T("Open the page again")
        : codeToPaste is null ? Loc.T("Open in browser")
        : Loc.T("Copy the code and open the page");

    public string CopyText => IsCopied ? Loc.T("Copied") : Loc.T("Copy link");

    /// <summary>The button: copies the code too when its text says so.</summary>
    [RelayCommand]
    private async Task OpenAsync()
    {
        try
        {
            if (!IsOpened && codeToPaste is not null)
                await clipboard.SetTextAsync(codeToPaste);
        }
        finally
        {
            OpenPage();
        }
    }

    /// <summary>The link in the server's text: nothing but the page.</summary>
    public void OpenPage()
    {
        shell.OpenUrl(address.AbsoluteUri);
        IsOpened = true;
        opened();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CopyAsync()
    {
        await clipboard.SetTextAsync(address.AbsoluteUri);
        IsCopied = true;
        await Task.Delay(TimeSpan.FromSeconds(1.6));
        IsCopied = false;
    }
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
    /// <summary>A code this short is compared or picked on the page, not typed; copying it would not help.</summary>
    private const int LongestCodeToCompare = 3;

    public LoginDialogViewModel(LoginRequest request, IShellIntegration shell, IClipboardService clipboard)
    {
        Endpoint = request.Endpoint;
        Message = request.Message;
        KeyWasRejected = request.KeyWasRejected;
        CertificateProblem = Loc.M(request.CertificateProblem);
        Code = request.Code;
        var codeToPaste = IsShortCode ? null : Code;
        Links = [.. request.Links.Select(link => new LoginLinkViewModel(link, request.Links.Count == 1, codeToPaste, shell, clipboard, () => HasOpenedPage = true))];
        Answers = [.. request.Questions.Select((question, i) => new LoginAnswerViewModel(question, i == 0))];
    }

    public override string Title => Links.Count > 0 ? Loc.T("Finish logging in with your browser") : Loc.T("Finish logging in");

    public override double Width => 460;

    public string Endpoint { get; }

    public string Message { get; }

    /// <summary>The code the web page asks for; null when the text has none, or not clearly.</summary>
    public string? Code { get; }

    public bool HasCode => Code is not null;

    public bool IsShortCode => Code?.Length <= LongestCodeToCompare;

    /// <summary>The server's text comes first, unless the code in it does.</summary>
    public bool IsMessageFirst => Message.Length > 0 && !HasCode;

    public bool KeyWasRejected { get; }

    /// <summary>Why the server probably did not accept the key; renewing the certificate is then better than answering.</summary>
    public string? CertificateProblem { get; }

    public IReadOnlyList<LoginLinkViewModel> Links { get; }

    public IReadOnlyList<LoginAnswerViewModel> Answers { get; }

    public bool HasQuestions => Answers.Count > 0;

    public bool IsWaiting => !HasQuestions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingText))]
    public partial bool HasOpenedPage { get; private set; }

    public string WaitingText => HasOpenedPage ? Loc.T("Waiting for the login in the browser") : Loc.T("This window closes by itself after the login");

    /// <summary>An empty answer is fine: some servers only want Enter.</summary>
    [RelayCommand]
    private void Submit() => Close([.. Answers.Select(a => a.Text)]);

    /// <summary>The server let the user in, gave up, or went on to the next question.</summary>
    public void LoginOver() => Close([]);
}
