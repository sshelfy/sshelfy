using System.Text;
using Sshelfy.Core.Systemd;

namespace Sshelfy.Core.Tests;

public sealed class SystemdTests
{
    // From systemd 257 and 259, shortened.
    private const string Overview = """
        time=1798052163
        uid=1000
        user=deploy
        systemd=systemd 257 (257.13-1~deb13u1)
        os=Debian GNU/Linux 13 (trixie)
        journal=own
        --sshelfy--
        Result=success
        NRestarts=0
        ExecMainCode=0
        ExecMainStatus=0
        MemoryCurrent=7962624
        Id=ssh.service
        TriggeredBy=ssh.socket
        Description=OpenBSD Secure Shell server
        LoadState=loaded
        ActiveState=active
        SubState=running
        UnitFileState=enabled
        ActiveEnterTimestamp=Wed 2026-12-23 18:50:01 UTC
        InactiveEnterTimestamp=

        Id=api.service
        Description=Shop API
        LoadState=loaded
        ActiveState=failed
        SubState=failed
        UnitFileState=enabled
        Result=exit-code
        ExecMainCode=1
        ExecMainStatus=1
        NRestarts=5
        MemoryCurrent=[not set]
        ActiveEnterTimestamp=Wed 2026-12-23 18:52:45 UTC
        InactiveEnterTimestamp=Wed 2026-12-23 18:52:47 UTC
        TriggeredBy=

        Id=apparmor.service
        Description=Load AppArmor profiles
        LoadState=loaded
        ActiveState=active
        SubState=exited
        MemoryCurrent=18446744073709551615

        Id=sync.service
        Description=sync.service
        LoadState=loaded
        ActiveState=activating
        SubState=auto-restart
        ExecMainCode=2
        ExecMainStatus=9

        Id=rsync.service
        LoadState=loaded
        ActiveState=inactive
        SubState=dead
        UnitFileState=disabled

        Id=ssh.service
        Description=the same one again, listed under its alias
        LoadState=loaded
        ActiveState=active
        SubState=running

        Id=ntpd.service
        LoadState=not-found
        ActiveState=inactive

        Id=nftables.service
        LoadState=masked
        ActiveState=inactive

        Id=--help.service
        LoadState=loaded
        ActiveState=active
        """;

    private static ServicesOverview Parsed { get; } = ServiceCommands.ParseOverview(Overview)!;

    private static ServiceInfo Service(string name) => Parsed.Services.Single(s => s.Name == name);

    [Fact]
    public void Lists_every_real_service_once_with_the_broken_ones_first()
    {
        Assert.Equal(["api.service", "sync.service", "ssh.service", "apparmor.service", "rsync.service"], Parsed.Services.Select(s => s.Name));
        Assert.Equal([ServiceState.Failed, ServiceState.Restarting, ServiceState.Running, ServiceState.Completed, ServiceState.Stopped],
            Parsed.Services.Select(s => s.State));
    }

    [Fact]
    public void Reads_what_the_server_says_about_itself_and_the_user()
    {
        Assert.Equal(1798052163, Parsed.ServerTime.ToUnixTimeSeconds());
        Assert.Equal("deploy", Parsed.UserName);
        Assert.False(Parsed.IsRoot);
        Assert.Equal(257, Parsed.SystemdVersion);
        Assert.Equal("Debian GNU/Linux 13 (trixie)", Parsed.OperatingSystem);
        Assert.Equal(JournalAccess.OwnEntries, Parsed.JournalAccess);
    }

    [Fact]
    public void Reads_the_details_of_a_service()
    {
        var api = Service("api.service");
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 18, 52, 47, TimeSpan.Zero), api.Since);
        Assert.Equal((1, false, 5, "exit-code"), (api.ExitStatus, api.KilledBySignal, api.Restarts, api.Result));
        Assert.Null(api.MemoryBytes);
        Assert.True(api.StartsAtBoot);
        Assert.False(api.IsActive);

        var ssh = Service("ssh.service");
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 18, 50, 1, TimeSpan.Zero), ssh.Since);
        Assert.Equal(7962624, ssh.MemoryBytes);
        Assert.Equal("ssh.socket", ssh.TriggeredBy);
        Assert.Equal("OpenBSD Secure Shell server", ssh.Description);

        Assert.True(Service("sync.service").KilledBySignal);
        Assert.Equal(string.Empty, Service("sync.service").Description); // only repeats the name
        Assert.Null(Service("apparmor.service").MemoryBytes);
        Assert.Null(Service("rsync.service").Since);
        Assert.False(Service("rsync.service").StartsAtBoot);
    }

    [Fact]
    public void Output_of_a_server_without_a_shell_is_no_overview()
    {
        Assert.Null(ServiceCommands.ParseOverview(string.Empty));
        Assert.Null(ServiceCommands.ParseOverview("'sh' is not recognized as an internal or external command\r\n"));
    }

    [Fact]
    public void One_service_is_read_in_the_same_format()
    {
        Assert.EndsWith(" sh 'api.service'", ServiceCommands.Details("api.service"));
        Assert.Equal("api.service", Assert.Single(ServiceCommands.ParseOverview("time=1798052163\n--sshelfy--\nId=api.service\nActiveState=active\nSubState=running\n")!.Services).Name);
    }

    [Fact]
    public void The_overview_runs_under_sh_with_unix_line_ends()
    {
        Assert.StartsWith("sh -c '", ServiceCommands.Overview);
        Assert.DoesNotContain('\r', ServiceCommands.Overview);
    }

    [Fact]
    public void Starting_with_the_system_can_be_switched_where_the_file_allows_it()
    {
        Assert.Equal("systemctl enable 'api.service'", ServiceCommands.SetStartup(true, "api.service"));
        Assert.Equal("systemctl disable 'api.service'", ServiceCommands.SetStartup(false, "api.service"));
        var service = ServiceCommands.ParseOverview(Overview)!.Services.Single(s => s.Name == "api.service");
        Assert.Equal([true, true, false, false], new[] { "enabled", "disabled", "static", "enabled-runtime" }
            .Select(state => (service with { StartupState = state }).CanChangeStartup));
    }

    [Fact]
    public void Names_are_quoted()
    {
        Assert.Equal("systemctl restart 'getty@tty1.service'", ServiceCommands.Run(ServiceAction.Restart, "getty@tty1.service"));
        Assert.Contains("-u 'a'\\''b.service'", JournalCommands.Read("a'b.service", null, 10, 257));
    }

    [Fact]
    public void Journal_commands_ask_for_what_the_version_knows()
    {
        var since = DateTimeOffset.FromUnixTimeSeconds(1798050000);
        var now = JournalCommands.Read("api.service", since, 2000, 257);
        Assert.Contains("--output-fields=", now);
        Assert.EndsWith("-u 'api.service' -n 2000 --since=@1798050000", now);
        Assert.DoesNotContain("--output-fields", JournalCommands.Read("api.service", since, 2000, 219));

        Assert.EndsWith("-f --no-tail --after-cursor='s=1;i=2'", JournalCommands.Follow("api.service", "s=1;i=2", since, 257));
        Assert.EndsWith("-f --no-tail --since=@1798050000", JournalCommands.Follow("api.service", null, since, 257));
        Assert.Equal("sudo journalctl -f -n 100 -u 'api.service'", JournalCommands.FollowInTerminal("api.service", withSudo: true));
    }

    [Fact]
    public void Reads_a_journal_entry()
    {
        var entry = JournalCommands.ParseLine("""{"_PID":"3040","PRIORITY":"6","__CURSOR":"s=5b;i=33bf","MESSAGE":"Accepted publickey for deploy","__REALTIME_TIMESTAMP":"1798051917255047","SYSLOG_IDENTIFIER":"sshd-session"}""");

        Assert.NotNull(entry);
        Assert.Equal("s=5b;i=33bf", entry.Cursor);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMicroseconds(1798051917255047), entry.Time);
        Assert.Equal(("Accepted publickey for deploy", 3040, "sshd-session"), (entry.Message, entry.ProcessId, entry.Source));
        Assert.Equal(JournalLevel.Other, entry.Level);
    }

    [Fact]
    public void A_message_with_colours_comes_as_bytes_and_is_read_without_them()
    {
        var bytes = string.Join(',', Encoding.UTF8.GetBytes("\e[31mERROR\e[0m zażółć gęślą jaźń\r"));
        var entry = JournalCommands.ParseLine($$"""{"__REALTIME_TIMESTAMP":"1798051917255047","PRIORITY":"6","MESSAGE":[{{bytes}}]}""");

        Assert.Equal("ERROR zażółć gęślą jaźń", entry?.Message);
        Assert.Equal(JournalLevel.Error, entry?.Level);
    }

    [Fact]
    public void Odd_journal_lines_do_no_harm()
    {
        const string output = """
            -- No entries --
            {"__REALTIME_TIMESTAMP":"1798051917255047","MESSAGE":null}
            {"__REALTIME_TIMESTAMP":"1798051917255048","MESSAGE":["one","two"]}
            {"__REALTIME_TIMESTAMP":"17980519172
            {"MESSAGE":"no time"}
            """;

        Assert.Equal(["", "one\ntwo"], JournalCommands.Parse(output).Select(e => e.Message));
    }

    [Theory]
    [InlineData("3", "Failed to start api.service - Shop API.", JournalLevel.Error)]
    [InlineData("4", "api.service: Failed with result 'exit-code'.", JournalLevel.Warning)]
    [InlineData("4", "ERROR in a warning", JournalLevel.Error)]
    [InlineData("3", "WARNING in an error", JournalLevel.Error)]
    [InlineData("6", "GET /health 200 2ms", JournalLevel.Other)]
    [InlineData("6", "WARNING: job sync-stock retry in 60s", JournalLevel.Warning)]
    [InlineData("6", "2026/12/23 18:52:46 [error] 31#31: *1 connect() failed", JournalLevel.Error)]
    [InlineData("6", "2026/12/23 18:52:46 [warn] 31#31: conflicting server name", JournalLevel.Warning)]
    [InlineData("6", "error: sorry, too many clients already", JournalLevel.Error)]
    [InlineData("6", """{"time":"18:52","level":"error","msg":"no route"}""", JournalLevel.Error)]
    [InlineData("6", "time=18:52 level=warn msg=slow", JournalLevel.Warning)]
    [InlineData("6", "0 errors found, no warning", JournalLevel.Other)]
    [InlineData("6", "GET /error 200", JournalLevel.Other)]
    [InlineData(null, "no priority", JournalLevel.Other)]
    public void Takes_the_level_from_the_priority_and_from_clear_markers_in_the_text(string? priority, string message, JournalLevel expected)
    {
        var fields = new Dictionary<string, string> { ["__REALTIME_TIMESTAMP"] = "1798051917255047", ["MESSAGE"] = message };
        if (priority is not null)
            fields["PRIORITY"] = priority;

        Assert.Equal(expected, JournalCommands.ParseLine(System.Text.Json.JsonSerializer.Serialize(fields))?.Level);
    }

    [Fact]
    public void Counts_entries_per_slice_of_time()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1798050000);
        JournalEntry At(double minutes, JournalLevel level) => new("", start.AddMinutes(minutes), level, "", null, "");

        var bars = JournalHistogram.Build(
            [At(-1, JournalLevel.Error), At(0, JournalLevel.Error), At(0.9, JournalLevel.Other), At(1, JournalLevel.Warning), At(4, JournalLevel.Other), At(5, JournalLevel.Error)],
            start, start.AddMinutes(4), 4);

        Assert.Equal([new JournalBar(1, 0, 1), new JournalBar(0, 1, 0), default, new JournalBar(0, 0, 1)], bars);
        Assert.All(JournalHistogram.Build([At(0, JournalLevel.Error)], start, start, 3), bar => Assert.Equal(0, bar.Total));
    }
}
