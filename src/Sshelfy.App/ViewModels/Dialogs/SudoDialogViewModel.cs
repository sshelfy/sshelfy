using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Sshelfy.App.ViewModels.Dialogs;

/// <param name="Password">Null when none was asked for or typed.</param>
/// <param name="Remember">Keep the password in memory for the next time.</param>
public sealed record SudoAnswer(string? Password, bool Remember);

/// <summary>Confirms something that needs administrator rights and, where sudo wants one, asks for the password in the same step.</summary>
/// <param name="passwordLabel">Null when no password is needed.</param>
/// <param name="canRemember">Let the user choose; otherwise the text says what happens to the password.</param>
/// <param name="error">Why the last attempt failed.</param>
public sealed partial class SudoDialogViewModel(string title, string text, string confirmText, bool isDestructive,
    string? passwordLabel, bool canRemember, string? error) : DialogViewModel<SudoAnswer>
{
    public override string Title => title;

    public override double Width => 440;

    public string Text => text;

    public string ConfirmText => confirmText;

    public bool IsDestructive => isDestructive;

    public string? PasswordLabel => passwordLabel;

    public bool AsksPassword => passwordLabel is not null;

    public bool CanRemember => AsksPassword && canRemember;

    public string? Message => error;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Remember { get; set; } = true;

    // An empty password is let through: sudo can allow single commands without one.
    [RelayCommand]
    private void Confirm() => Close(new SudoAnswer(AsksPassword && Password.Length > 0 ? Password : null, Remember || !canRemember));
}
