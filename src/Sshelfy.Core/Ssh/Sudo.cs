namespace Sshelfy.Core.Ssh;

/// <summary>Why sudo did not run a command.</summary>
public enum SudoProblem
{
    /// <summary>sudo itself was fine; a failure came from the command.</summary>
    None,
    PasswordNeeded,
    WrongPassword,

    /// <summary>The user may not use sudo here, or not for this command.</summary>
    NotAllowed,
    NotInstalled,
}

/// <summary>
/// Running single commands with sudo over an exec channel, which has no terminal for a password prompt. The password
/// goes in through standard input: on the command line every user of the server could read it with <c>ps</c>.
/// </summary>
public static class Sudo
{
    /// <summary>Succeeds when sudo asks this user for no password.</summary>
    public const string Probe = "sudo -n true";

    /// <param name="withPassword">The password follows on standard input (<see cref="Input"/>).</param>
    public static string Wrap(string command, bool withPassword) =>
        "LC_ALL=C sudo " + (withPassword ? "-S -p '' " : "-n ") + command;

    public static string Input(string password) => password + "\n";

    /// <summary>Tells a refusal by sudo (or its Rust rewrite, the default since Ubuntu 25.10) from a failure of the command.</summary>
    public static SudoProblem Check(SshCommandResult result)
    {
        if (result.ExitCode == 0)
            return SudoProblem.None;

        var lines = result.Error.Split('\n').Select(l => l.Trim()).ToList();
        // First: after a wrong password sudo also says that no further one was given.
        if (lines.Any(l => l.StartsWith("Sorry, try again", StringComparison.Ordinal)
                           || FromSudo(l, "incorrect password attempt")
                           || FromSudo(l, "Authentication failed")))
            return SudoProblem.WrongPassword;
        if (lines.Any(l => FromSudo(l, "password is required")
                           || FromSudo(l, "no password was provided")
                           || FromSudo(l, "authentication is required")
                           || FromSudo(l, "Authentication required")))
            return SudoProblem.PasswordNeeded;
        if (lines.Any(l => l.Contains("is not in the sudoers file", StringComparison.Ordinal)
                           || l.StartsWith("Sorry, user ", StringComparison.Ordinal)
                           || FromSudo(l, "you must have a tty")
                           || FromSudo(l, "I'm sorry")))
            return SudoProblem.NotAllowed;
        return result.ExitCode == 127 && lines.Any(l => l.Contains("sudo", StringComparison.Ordinal))
            ? SudoProblem.NotInstalled
            : SudoProblem.None;
    }

    private static bool FromSudo(string line, string text) =>
        line.StartsWith("sudo:", StringComparison.Ordinal) && line.Contains(text, StringComparison.Ordinal);
}
