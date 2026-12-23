using Sshelfy.Core.Ssh;

namespace Sshelfy.Core.Tests;

public sealed class SudoTests
{
    private static SudoProblem Check(int exitCode, string error) => Sudo.Check(new SshCommandResult(exitCode, string.Empty, error));

    [Fact]
    public void The_password_goes_to_standard_input_and_never_into_the_command()
    {
        Assert.Equal("LC_ALL=C sudo -S -p '' systemctl restart 'nginx.service'", Sudo.Wrap("systemctl restart 'nginx.service'", withPassword: true));
        Assert.Equal("LC_ALL=C sudo -n systemctl restart 'nginx.service'", Sudo.Wrap("systemctl restart 'nginx.service'", withPassword: false));
        Assert.Equal("secret\n", Sudo.Input("secret"));
    }

    // Copied from sudo 1.9.16 on Debian 13 and sudo-rs 0.2.13 on Ubuntu 26.04.
    [Theory]
    [InlineData("Sorry, try again.\n\nsudo: no password was provided\nsudo: 1 incorrect password attempt\n", SudoProblem.WrongPassword)]
    [InlineData("\nsudo: Authentication failed, try again.\n\nsudo: Authentication required but not attempted\n", SudoProblem.WrongPassword)]
    [InlineData("\nsudo: no password was provided\nsudo: a password is required\n", SudoProblem.PasswordNeeded)]
    [InlineData("sudo: a password is required\n", SudoProblem.PasswordNeeded)]
    [InlineData("sudo: interactive authentication is required\n", SudoProblem.PasswordNeeded)]
    [InlineData("\nsudo: Authentication required but not attempted\n", SudoProblem.PasswordNeeded)]
    [InlineData("deploy is not in the sudoers file.\n", SudoProblem.NotAllowed)]
    [InlineData("Sorry, user deploy is not allowed to execute '/usr/bin/systemctl restart nginx.service' as root on web-01.\n", SudoProblem.NotAllowed)]
    [InlineData("sudo: I'm sorry deploy. I'm afraid I can't do that\n", SudoProblem.NotAllowed)]
    [InlineData("Job for api.service failed because the control process exited with error code.\n", SudoProblem.None)]
    public void Tells_why_sudo_refused(string error, SudoProblem expected) => Assert.Equal(expected, Check(1, error));

    [Fact]
    public void A_missing_sudo_and_a_success_are_told_apart()
    {
        Assert.Equal(SudoProblem.NotInstalled, Check(127, "bash: line 1: sudo: command not found\n"));
        Assert.Equal(SudoProblem.None, Check(0, "sudo: unable to resolve host web-01: Name or service not known\n"));
    }
}
