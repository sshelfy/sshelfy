using System.Text;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Systemd;

namespace Sshelfy.Core.Tests;

public sealed class UnitFileTests
{
    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Reads_the_files_of_a_service_once_each()
    {
        var files = UnitFileCommands.ParseRead($"""
            file=/usr/lib/systemd/system/nginx.service
            data={Base64("[Unit]\nDescription=zażółć\n")}
            file=/etc/systemd/system/nginx.service.d/override.conf
            data={Base64("[Service]\n")}
            file=/etc/systemd/system/nginx.service.d/secret.conf
            denied=1
            file=/etc/systemd/system/nginx.service.d/override.conf
            data={Base64("[Service]\n")}
            """);

        Assert.Equal(
            ["/usr/lib/systemd/system/nginx.service", "/etc/systemd/system/nginx.service.d/override.conf", "/etc/systemd/system/nginx.service.d/secret.conf"],
            files.Select(f => f.Path));
        Assert.Equal("[Unit]\nDescription=zażółć\n", Encoding.UTF8.GetString(files[0].Content!));
        Assert.Equal([false, true, true], files.Select(f => f.IsOwn));
        Assert.Equal((true, null), (files[2].Exists, files[2].Content));
        Assert.Equal(UnitFileCommands.VersionOf("[Service]\n"u8.ToArray()), files[1].Version);
    }

    [Fact]
    public void A_file_that_is_not_there_yet_is_expected_to_be_missing()
    {
        var file = Assert.Single(UnitFileCommands.ParseRead("file=/etc/systemd/system/cron.service.d/override.conf\r\nmissing=1\r\n"));
        Assert.False(file.Exists);
        Assert.Equal("none", file.Version);
    }

    [Fact]
    public void An_empty_file_is_a_file()
    {
        var file = Assert.Single(UnitFileCommands.ParseRead("file=/etc/systemd/system/a.service\ndata=\n"));
        Assert.True(file.Exists);
        Assert.Equal([], file.Content!);
        Assert.NotEqual("none", file.Version);
    }

    [Fact]
    public void Commands_carry_their_arguments_apart_from_the_script()
    {
        var read = UnitFileCommands.Read("a'b.service");
        Assert.StartsWith("sh -c '", read);
        Assert.EndsWith("""' sh 'a'\''b.service' '/etc/systemd/system/a'\''b.service.d/override.conf'""", read);
        Assert.DoesNotContain('\r', read);

        var write = UnitFileCommands.Write("getty@tty1.service", UnitFileCommands.OverridePath("getty@tty1.service"), 12, "none",
            "/usr/lib/systemd/system/getty@.service", "mark");
        Assert.EndsWith("' sh 'mark' '/etc/systemd/system/getty@tty1.service.d/override.conf' '12' 'none' '/usr/lib/systemd/system/getty@tty1.service'", write);
        Assert.Contains("' '12' 'any' '", UnitFileCommands.Write("a.service", "/etc/systemd/system/a.service", 12, null, "/etc/systemd/system/a.service", "mark"));
    }

    [Fact]
    public void Tells_what_became_of_a_save()
    {
        Assert.Equal(UnitFileSaveResult.Changed, UnitFileCommands.ParseWrite(new SshCommandResult(91, "", ""), "api.service").Result);
        Assert.Equal(UnitFileSaveResult.Failed, UnitFileCommands.ParseWrite(new SshCommandResult(1, "", "mktemp: Read-only file system"), "api.service").Result);

        var saved = UnitFileCommands.ParseWrite(new SshCommandResult(0, """
            --sshelfy-saved--
            /etc/systemd/system/api.service:5: Unknown key 'Restrat' in section [Service], ignoring.
            /usr/lib/systemd/system/other.service:9: Unknown key 'Foo' in section [Service], ignoring.
            api.service: Command /no/such is not executable: No such file or directory
            """, ""), "api.service");
        Assert.Equal(UnitFileSaveResult.Saved, saved.Result);
        Assert.Equal(2, saved.Problems.Count);

        var notLoaded = UnitFileCommands.ParseWrite(new SshCommandResult(1, "--sshelfy-saved--\n", "Failed to reload daemon: Access denied\n"), "api.service");
        Assert.Equal(UnitFileSaveResult.Saved, notLoaded.Result);
        Assert.Equal(["Failed to reload daemon: Access denied"], notLoaded.Problems);

        var instance = UnitFileCommands.ParseWrite(new SshCommandResult(0,
            "--sshelfy-saved--\n/etc/systemd/system/app@.service:2: Unknown key 'X' in section [Service], ignoring.\n", ""), "app@1.service");
        Assert.Single(instance.Problems);
    }
}
