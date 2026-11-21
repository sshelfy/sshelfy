using Sshelfy.Core.Import;

namespace Sshelfy.Core.Tests;

public sealed class ForeignSessionsTests
{
    private static ForeignSession Session(string name, params (string Key, string Value)[] values) =>
        new(name, values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void Putty_ssh_sessions_become_hosts_and_the_rest_is_skipped()
    {
        var result = ForeignSessions.FromPutty(
        [
            Session("Default%20Settings", ("HostName", ""), ("Protocol", "ssh")),
            Session("my%20web", ("HostName", "web.example.com"), ("PortNumber", "2222"), ("UserName", "deploy"), ("Protocol", "ssh"),
                ("PublicKeyFile", @"C:\keys\web.ppk"), ("ProxyMethod", "2")),
            Session("router", ("HostName", "192.168.1.1"), ("Protocol", "telnet")),
            Session("serial", ("HostName", ""), ("Protocol", "serial")),
            Session("inline", ("HostName", "root@db.example.com"), ("Protocol", "ssh")),
        ]);

        Assert.Equal(["my web", "inline"], result.Hosts.Select(h => h.Alias));
        var web = result.Hosts[0];
        Assert.Equal(("web.example.com", 2222, "deploy"), (web.HostName, web.Port, web.User));
        Assert.Equal([@"C:\keys\web.ppk"], web.IdentityFiles);
        Assert.Equal(("db.example.com", 22, "root"), (result.Hosts[1].HostName, result.Hosts[1].Port, result.Hosts[1].User));
        Assert.Contains(result.Warnings, w => w.Contains("my web") && w.Contains("proxy"));
    }

    [Fact]
    public void WinScp_ini_sites_over_ssh_become_hosts()
    {
        const string ini = """
            [Configuration\Interface]
            Theme=dark

            [Sessions\Default%20Settings]
            HostName=

            [Sessions\Servers/backup]
            HostName=backup.example.com
            UserName=admin
            PublicKeyFile=C:%5Ckeys%5Cbackup.ppk

            [Sessions\ftp%20site]
            HostName=ftp.example.com
            FSProtocol=5

            [Sessions\scp]
            HostName=scp.example.com
            PortNumber=2022
            FSProtocol=0
            """;

        var result = ForeignSessions.FromWinScp(ForeignSessions.ParseWinScpIni(ini));

        Assert.Equal(["Servers/backup", "scp"], result.Hosts.Select(h => h.Alias));
        Assert.Equal(("backup.example.com", 22, "admin"), (result.Hosts[0].HostName, result.Hosts[0].Port, result.Hosts[0].User));
        Assert.Equal([@"C:\keys\backup.ppk"], result.Hosts[0].IdentityFiles);
        Assert.Equal(2022, result.Hosts[1].Port);
    }

    [Fact]
    public void MobaXterm_ssh_bookmarks_become_hosts()
    {
        const string ini = """
            [Bookmarks]
            SubRep=
            ImgNum=42
            web=#109#0%web.example.com%22%deploy%%-1%-1%%%22%%0%0%0%%%-1%0%0%0%%1080%%0%0%1#MobaFont%10%0%0%-1%15#0# #-1
            rdp=#91#4%win.example.com%3389%admin%0%-1#MobaFont%10#0# #-1

            [Bookmarks_1]
            SubRep=Databases
            ImgNum=41
            db=#109#0%10.0.0.7%2200%%%-1%-1#MobaFont%10#0# #-1
            """;

        var result = ForeignSessions.FromMobaXterm(ini);

        Assert.Equal(["web", "db"], result.Hosts.Select(h => h.Alias));
        Assert.Equal(("web.example.com", 22, "deploy"), (result.Hosts[0].HostName, result.Hosts[0].Port, result.Hosts[0].User));
        Assert.Equal(("10.0.0.7", 2200, (string?)null), (result.Hosts[1].HostName, result.Hosts[1].Port, result.Hosts[1].User));
    }
}
