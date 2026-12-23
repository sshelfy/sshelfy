using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Dialogs;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Dialogs;
using Sshelfy.App.Views.Tabs;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.App.Tests;

public sealed class ServicesTests
{
    private static (ServicesTabViewModel Tab, FakeServer Server, Answers Dialogs) Create(FakeServer? server = null, bool production = false)
    {
        server ??= new FakeServer();
        var dialogs = new Answers();
        var host = new HostProfile { Name = "web-01", Address = "web-01.example", Username = "deploy", IsProduction = production };
        var tab = new ServicesTabViewModel(host, new DirectResolver(), server, null, dialogs, new NoClipboard()) { StatusDelay = TimeSpan.Zero };
        tab.Journal.BatchDelay = TimeSpan.Zero;
        return (tab, server, dialogs);
    }

    private static async Task<(ServicesTabViewModel Tab, FakeServer Server, Answers Dialogs)> OpenAsync(FakeServer? server = null, bool production = false)
    {
        var created = Create(server, production);
        await created.Tab.Refresh();
        await WaitAsync(() => created.Tab.Journal is { IsLoading: false } && created.Server.Follower is not null);
        return created;
    }

    /// <summary>Reading and following the journal go through the thread pool.</summary>
    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
            await UiHelpers.SettleAsync();
        }

        Assert.True(done(), "It did not happen within two seconds.");
    }

    [AvaloniaFact]
    public async Task Shows_the_broken_service_first_and_opens_its_log()
    {
        var (tab, server, _) = await OpenAsync();

        Assert.Null(tab.Problem);
        Assert.Equal(["api.service", "cron.service", "nginx.service", "rsync.service"], tab.Visible.Select(s => s.Name));
        Assert.Equal((1, 2, 4), (tab.NotWorkingCount, tab.WorkingCount, tab.AllCount));
        Assert.Equal("api.service", tab.Current?.Name);
        Assert.Equal(tab.Current, tab.Selected);
        Assert.Equal("Not working", tab.Current?.StateText);
        Assert.StartsWith("exit code 1 · restarts before systemd gave up: 5 · since ", tab.Current?.FactsText);
        Assert.Equal("systemd 255  ·  Ubuntu 24.04.3 LTS", tab.StatusDetail);
        Assert.Equal(["listening on :3000", "error: too many clients", "systemd: Failed with result 'exit-code'."], tab.Journal.Rows.Select(r => r.Text));
        Assert.Equal((2, 1, 1), (tab.Journal.Errors, tab.Journal.Warnings, tab.Journal.Other));
        Assert.Contains("--after-cursor='c4'", server.Commands[^1]);
    }

    [AvaloniaFact]
    public async Task The_same_message_in_a_row_is_one_line_with_a_count()
    {
        var (tab, server, _) = await OpenAsync();
        Assert.Equal(["", "× 2", ""], tab.Journal.Rows.Select(r => r.HasRepeats ? r.RepeatsText : ""));

        server.Write("systemd", 4, "Failed with result 'exit-code'.");
        server.Write("api", 6, "listening on :3000");
        await WaitAsync(() => tab.Journal.Rows.Count == 4);

        Assert.Equal("× 2", tab.Journal.Rows[2].RepeatsText);
        Assert.Contains("2 times, from ", tab.Journal.Rows[2].DetailsText);
        Assert.Equal("listening on :3000", tab.Journal.Rows[3].Text);

        // What a filter hides still lies in between: each time is its own line.
        tab.Journal.FilterText = "listening";
        Assert.Equal([false, false], tab.Journal.Rows.Select(r => r.HasRepeats));
        server.Write("api", 6, "GET /health 200");
        server.Write("api", 6, "listening on :3000");
        server.Write("api", 6, "listening on :3000");
        await WaitAsync(() => tab.Journal.Rows.Count == 3 && tab.Journal.Rows[2].HasRepeats);
        Assert.Equal([1, 1, 2], tab.Journal.Rows.Select(r => r.Count));
    }

    [AvaloniaFact]
    public async Task Entries_are_filtered_by_text_and_level()
    {
        var (tab, server, _) = await OpenAsync();

        tab.Journal.ShowOther = false;
        Assert.Equal(2, tab.Journal.Rows.Count);
        tab.Journal.ShowOther = true;
        tab.Journal.FilterText = "CLIENTS";
        Assert.Equal("error: too many clients", Assert.Single(tab.Journal.Rows).Text);

        server.Write("api", 6, "GET /health 200");
        server.Write("api", 6, "too many clients again");
        await WaitAsync(() => tab.Journal.Rows.Count == 2);
        Assert.Equal("too many clients again", tab.Journal.Rows[1].Text);

        tab.Journal.FilterText = "nothing like it";
        Assert.Equal("No entry matches the filter.", tab.Journal.EmptyText);
        Assert.False(tab.Journal.CanLookFurther);
    }

    [AvaloniaFact]
    public async Task Choosing_another_service_drops_the_log_still_being_read()
    {
        var slow = new TaskCompletionSource();
        var (tab, server, _) = await OpenAsync();
        server.Reading["cron.service"] = slow.Task;

        tab.Selected = tab.Visible[1]; // cron
        await UiHelpers.SettleAsync();
        Assert.True(tab.Journal.IsLoading);
        Assert.Empty(tab.Journal.Rows);
        tab.Selected = tab.Visible[2]; // nginx
        await WaitAsync(() => !tab.Journal.IsLoading);
        slow.SetResult();
        await UiHelpers.SettleAsync();

        Assert.Equal("entry of nginx.service", Assert.Single(tab.Journal.Rows).Text);
    }

    [AvaloniaFact]
    public async Task Live_can_be_paused_and_catches_up_when_switched_on()
    {
        var (tab, server, _) = await OpenAsync();

        tab.Journal.IsLive = false;
        await WaitAsync(() => server.Follower is null);
        Assert.Equal(3, tab.Journal.Rows.Count);
        var reads = server.Commands.Count(c => c.Contains(" -n 2000", StringComparison.Ordinal));

        tab.Journal.IsLive = true;
        await WaitAsync(() => server.Follower is not null);
        Assert.Equal(reads + 1, server.Commands.Count(c => c.Contains(" -n 2000", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task A_dropped_connection_ends_live_and_keeps_what_was_read()
    {
        var (tab, server, _) = await OpenAsync();

        server.Drop();
        await WaitAsync(() => tab.Journal.Interruption is not null);

        Assert.Equal("New entries no longer arrive: The connection was lost.", tab.Journal.Interruption);
        Assert.False(tab.Journal.IsLive);
        Assert.Equal(3, tab.Journal.Rows.Count);
    }

    [AvaloniaFact]
    public async Task The_state_is_read_again_when_systemd_writes_about_the_service()
    {
        var (tab, server, _) = await OpenAsync();
        server.ApiState = "ActiveState=active\nSubState=running";

        server.Write("systemd", 6, "Started api.service - Shop API.");
        await WaitAsync(() => tab.Current is { IsWorking: true });

        Assert.Equal((0, 3), (tab.NotWorkingCount, tab.WorkingCount));
        Assert.True(tab.StopCommand.CanExecute(null));
        Assert.False(tab.StartCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_filter_can_hide_the_open_service_without_closing_it()
    {
        var (tab, _, _) = await OpenAsync();

        tab.SearchText = "web SERVER"; // the description of nginx
        Assert.Equal("nginx.service", Assert.Single(tab.Visible).Name);
        Assert.Null(tab.Selected);
        Assert.Equal("api.service", tab.Current?.Name);

        tab.SearchText = string.Empty;
        Assert.Equal("api.service", tab.Selected?.Name);

        tab.ShowsWorking = true;
        Assert.Equal(["cron.service", "nginx.service"], tab.Visible.Select(s => s.Name));
        tab.SearchText = "api";
        Assert.Equal("No service matches the search.", tab.EmptyListText);
    }

    [AvaloniaFact]
    public async Task Restart_asks_for_the_sudo_password_once_and_keeps_it_out_of_the_command()
    {
        var (tab, server, dialogs) = await OpenAsync();
        tab.Selected = tab.Visible[2]; // nginx
        dialogs.Next(new SudoAnswer("right", Remember: true));

        await tab.RestartCommand.ExecuteAsync(null);

        var asked = Assert.Single(dialogs.Shown);
        Assert.Equal(("Restart nginx.service?", "sudo password of deploy"), (asked.Title, asked.PasswordLabel));
        Assert.Contains(("LC_ALL=C sudo -S -p '' systemctl restart 'nginx.service'", "right\n"), server.Runs);
        Assert.DoesNotContain(server.Commands, c => c.Contains("right", StringComparison.Ordinal));
        Assert.Null(tab.Notice);

        dialogs.Next(new SudoAnswer(null, Remember: true));
        await tab.StopCommand.ExecuteAsync(null);
        Assert.False(dialogs.Shown[1].AsksPassword);
        Assert.Contains(("LC_ALL=C sudo -S -p '' systemctl stop 'nginx.service'", "right\n"), server.Runs);
        Assert.Single(server.Commands, "sudo -n true");
    }

    [AvaloniaFact]
    public async Task A_wrong_password_is_asked_for_again_and_an_unremembered_one_every_time()
    {
        var (tab, server, dialogs) = await OpenAsync();
        dialogs.Next(new SudoAnswer("wrong", Remember: true));
        dialogs.Next(new SudoAnswer("right", Remember: false));

        await tab.StartCommand.ExecuteAsync(null);

        Assert.Null(dialogs.Shown[0].Message);
        Assert.Equal("Wrong password. Try again.", dialogs.Shown[1].Message);
        Assert.Equal(["wrong\n", "right\n"], server.Runs.Where(r => r.Command.EndsWith("start 'api.service'", StringComparison.Ordinal)).Select(r => r.Input));

        dialogs.Next(null);
        await tab.StartCommand.ExecuteAsync(null);
        Assert.True(dialogs.Shown[2].AsksPassword);
    }

    [AvaloniaFact]
    public async Task Cancelling_runs_nothing()
    {
        var (tab, server, dialogs) = await OpenAsync(production: true);
        dialogs.Next(null);

        await tab.StartCommand.ExecuteAsync(null);

        Assert.StartsWith("web-01 is a production host.", Assert.Single(dialogs.Shown).Text);
        Assert.DoesNotContain(server.Commands, c => c.Contains("systemctl start", StringComparison.Ordinal));
        Assert.False(tab.IsBusy);
    }

    [AvaloniaFact]
    public async Task Root_needs_no_sudo_but_still_confirms()
    {
        var (tab, server, dialogs) = await OpenAsync(new FakeServer { User = "root" });
        dialogs.Next(new SudoAnswer(null, true));

        await tab.StartCommand.ExecuteAsync(null);

        Assert.False(Assert.Single(dialogs.Shown).AsksPassword);
        Assert.Contains("systemctl start 'api.service'", server.Commands);
        Assert.DoesNotContain(server.Commands, c => c.Contains("sudo", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Tells_why_an_action_failed()
    {
        var (tab, server, dialogs) = await OpenAsync();
        server.ActionError = "sudo: unable to resolve host web-01: Name or service not known\nJob for api.service failed because the control process exited with error code.\n";
        dialogs.Next(new SudoAnswer("right", true));
        await tab.StartCommand.ExecuteAsync(null);
        Assert.Equal("Job for api.service failed because the control process exited with error code.", tab.Notice);

        server.ActionError = "deploy is not in the sudoers file.\n";
        dialogs.Next(new SudoAnswer(null, true));
        await tab.StartCommand.ExecuteAsync(null);
        Assert.Equal("deploy may not do this with sudo on this server.", tab.Notice);
    }

    [AvaloniaFact]
    public async Task Stopping_the_way_into_the_server_is_warned_about()
    {
        var (tab, _, dialogs) = await OpenAsync(new FakeServer { NginxName = "ssh.service" });
        tab.Selected = tab.Visible.Single(s => s.Name == "ssh.service");
        dialogs.Next(null);

        await tab.StopCommand.ExecuteAsync(null);

        Assert.StartsWith("Your connection to the server depends on this service.", Assert.Single(dialogs.Shown).Text);
    }

    [AvaloniaFact]
    public async Task The_whole_journal_can_be_read_with_sudo()
    {
        var (tab, server, dialogs) = await OpenAsync(new FakeServer { Journal = "own" });
        Assert.True(tab.SeesOwnEntriesOnly);
        Assert.Equal("sudo usermod -aG systemd-journal deploy", tab.JournalGroupCommand);
        dialogs.Next(new SudoAnswer("right", true));

        await tab.ReadWithSudoCommand.ExecuteAsync(null);
        await WaitAsync(() => server.Follower is not null && !tab.Journal.IsLoading);

        Assert.False(tab.SeesOwnEntriesOnly);
        Assert.All(server.Runs.TakeLast(2), run =>
        {
            Assert.StartsWith("LC_ALL=C sudo -S -p '' journalctl ", run.Command);
            Assert.Equal("right\n", run.Input);
        });
    }

    [AvaloniaFact]
    public async Task Other_servers_are_explained()
    {
        var (tab, _, _) = Create(new FakeServer { HasSystemd = false });
        await tab.Refresh();
        Assert.Equal("This server does not use systemd", tab.Problem);
        Assert.True(tab.HasNoSystemd);
    }

    [AvaloniaFact]
    public async Task Closing_the_tab_while_it_connects_drops_the_connection()
    {
        var (tab, server, _) = Create(new FakeServer { Connecting = new TaskCompletionSource() });
        var loading = tab.Refresh();

        await tab.DisposeAsync();
        server.Connecting!.SetResult();
        await loading;

        Assert.True(server.Disposed);
        Assert.Empty(server.Commands);
    }

    [AvaloniaFact]
    public async Task View_shows_the_list_the_log_and_the_details_of_a_line()
    {
        var (tab, server, _) = Create();
        var window = UiHelpers.Show(new ServicesTabView { DataContext = tab }, 1200, 760);
        await tab.Refresh();
        await WaitAsync(() => server.Follower is not null && !tab.Journal.IsLoading);

        TextBlock? Line() => window.FindAll<TextBlock>().SingleOrDefault(t => t.Text == "error: too many clients");
        await WaitAsync(() => Line() is not null);
        window.Click(Line()!);
        await UiHelpers.SettleAsync();

        Assert.Equal(tab.Journal.Rows[1], tab.Journal.SelectedRow);
        Assert.Contains(window.FindAll<SelectableTextBlock>(), t => t.IsEffectivelyVisible && t.Text == "error: too many clients\n    at Pool.connect");
        tab.Journal.ShowOnlyLikeCommand.Execute(null);
        Assert.Equal("error: too many clients", Assert.Single(tab.Journal.Rows).Text);
        Assert.Null(tab.Journal.SelectedRow);
        tab.Journal.FilterText = string.Empty;
        Assert.Contains(window.FindAll<TextBlock>(), t => t.Text == "Shop API");

        window.Click(window.FindAll<TextBlock>().Single(t => t.Text == "nginx.service"));
        await WaitAsync(() => tab.Journal.Rows is [{ Text: "entry of nginx.service" }]);

        // In a narrow window the buttons keep only their icons, so the name of the service fits.
        bool RestartHasText() => window.FindAll<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "Restart");
        Assert.True(RestartHasText());
        window.Width = 800;
        await WaitAsync(() => !RestartHasText());
        window.Close();
        await tab.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task The_list_stays_at_the_newest_entry_unless_the_user_scrolled_up()
    {
        var server = new FakeServer { LongLog = true };
        var (tab, _, _) = Create(server);
        var window = UiHelpers.Show(new ServicesTabView { DataContext = tab }, 1200, 760);
        await tab.Refresh();
        await WaitAsync(() => server.Follower is not null && !tab.Journal.IsLoading);
        var scroll = window.FindAll<ListBox>().Single(l => l.ItemsSource == tab.Journal.Rows).Find<ScrollViewer>();
        bool AtEnd() => scroll.Offset.Y > 0 && scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 8;
        await WaitAsync(AtEnd);

        for (var i = 0; i < 30; i++)
            server.Write("api", 6, $"new {i}");
        await WaitAsync(() => tab.Journal.Rows.Count == 330 && AtEnd());

        // Opening the details of the last line takes room from the list; the line stays in view, and so does the list's place.
        var list = window.FindAll<ListBox>().Single(l => l.ItemsSource == tab.Journal.Rows);
        tab.Journal.SelectedRow = tab.Journal.Rows[^1];
        await UiHelpers.SettleAsync();
        bool InView(int index) => list.ContainerFromIndex(index) is { } row && row.TranslatePoint(default, scroll) is { } at && at.Y >= 0 && at.Y + row.Bounds.Height <= scroll.Bounds.Height + 1;
        await WaitAsync(() => InView(329));
        server.Write("api", 6, "while reading");
        await WaitAsync(() => tab.Journal.Rows.Count == 331);
        Assert.True(InView(329));
        Assert.Equal("new 29", tab.Journal.SelectedRow?.Text);
        tab.Journal.SelectedRow = null;
        await UiHelpers.SettleAsync();

        scroll.Offset = new Vector(0, 100);
        await UiHelpers.SettleAsync();
        server.Write("api", 6, "one more");
        await WaitAsync(() => tab.Journal.Rows.Count == 332);
        Assert.Equal(100, scroll.Offset.Y);
        window.Close();
        await tab.DisposeAsync();
    }

    [AvaloniaFact]
    public void The_sudo_dialog_hands_over_what_was_typed()
    {
        var dialog = new SudoDialogViewModel("Stop nginx.service?", "text", "Stop", true, "sudo password of deploy", canRemember: true, "Wrong password. Try again.");
        var window = UiHelpers.Show(new SudoDialogView { DataContext = dialog }, 440, 320);

        window.Type(window.Find<TextBox>(), "secret");
        dialog.Remember = false;
        window.Click(window.Find<Button>(b => b.IsEffectivelyVisible && Equals(b.Content, "Stop")));

        Assert.Equal(new SudoAnswer("secret", false), dialog.Completion.Result);
        window.Close();
    }

    // ---------------------------------------------------------------- repeated entries

    [AvaloniaFact]
    public async Task Repeated_problems_are_counted_the_most_frequent_first()
    {
        var (tab, server, _) = await OpenAsync();
        var journal = tab.Journal;
        Assert.Equal(["error: too many clients × 2"], Repeated());

        foreach (var number in new[] { 101, 102, 103 })
            server.Write("api", 4, $"job sync-stock {number} retry in 60s");
        server.Write("api", 6, "listening on :3000");
        server.Write("api", 6, "listening on :3000");
        await WaitAsync(() => journal.Rows.Count == 7);
        Assert.Equal(["job sync-stock * retry in 60s × 3", "error: too many clients × 2"], Repeated());

        // While one of them is being read the lines keep their places, but still count.
        tab.ShowsRepeated = true;
        journal.SelectedRepeated = journal.Repeated[1];
        Assert.Contains("2 times, from ", journal.Details?.DetailsText);
        server.Write("api", 3, "error: too many clients");
        server.Write("api", 3, "error: too many clients");
        await WaitAsync(() => journal.Repeated[1].Count == 4);
        Assert.Equal("job sync-stock * retry in 60s × 3", Repeated()[0]);

        // Only these: back to the entries, and all of them.
        journal.SelectedRepeated = journal.Repeated[0];
        Assert.Equal("job sync-stock 103 retry in 60s", journal.Details?.Message);
        journal.ShowOnlyLikeCommand.Execute(null);
        Assert.True(tab.ShowsEntries);
        Assert.Equal("job sync-stock * retry in 60s", journal.FilterText);
        Assert.Equal(["job sync-stock 101 retry in 60s", "job sync-stock 102 retry in 60s", "job sync-stock 103 retry in 60s"], journal.Rows.Select(r => r.Text));

        // The same from a single entry.
        journal.FilterText = string.Empty;
        journal.SelectedRow = journal.Rows.First(r => r.Text.Contains("102"));
        journal.ShowOnlyLikeCommand.Execute(null);
        Assert.Equal(3, journal.Rows.Count);

        // Another service writes other things, so this filter ends here; one the user typed stays.
        tab.Selected = tab.Visible.Single(s => s.Name == "nginx.service");
        Assert.Equal(string.Empty, journal.FilterText);
        journal.FilterText = "entry";
        tab.Selected = tab.Visible.Single(s => s.Name == "cron.service");
        Assert.Equal("entry", journal.FilterText);

        string[] Repeated() => [.. journal.Repeated.Select(r => r.Text + " " + r.RepeatsText)];
    }

    [AvaloniaFact]
    public async Task Says_when_nothing_repeats()
    {
        var (tab, _, _) = await OpenAsync();
        tab.ShowsRepeated = true;
        Assert.Null(tab.Journal.EmptyText);
        tab.Journal.ShowErrors = false;
        Assert.Equal("No error or warning repeats.", tab.Journal.EmptyText);
    }

    // ---------------------------------------------------------------- start with the system

    [AvaloniaFact]
    public async Task Starting_with_the_system_is_switched_with_sudo()
    {
        var (tab, server, dialogs) = await OpenAsync();
        Assert.True(tab.CanChangeStartup);
        Assert.True(tab.StartsWithSystem);

        dialogs.Next(new SudoAnswer("right", Remember: true));
        await tab.ChangeStartupAsync(false);
        Assert.Contains("LC_ALL=C sudo -S -p '' systemctl disable 'api.service'", server.Commands);
        Assert.False(tab.StartsWithSystem);
        Assert.Contains("api.service will stay off after the server restarts", dialogs.Shown[0].Text);

        await tab.ChangeStartupAsync(true); // the password is known, and nothing is at risk: no dialog
        Assert.True(tab.StartsWithSystem);
        Assert.Single(dialogs.Shown);
        Assert.Null(tab.Notice);

        tab.Selected = tab.Visible.Single(s => s.Name == "cron.service");
        Assert.False(tab.CanChangeStartup); // its file does not say
    }

    [AvaloniaFact]
    public async Task The_switch_goes_back_when_the_change_did_not_happen()
    {
        var (tab, server, dialogs) = await OpenAsync();
        var window = UiHelpers.Show(new ServicesTabView { DataContext = tab }, 1200, 760);
        await UiHelpers.SettleAsync();
        var toggle = window.Find<ToggleSwitch>();
        Assert.True(toggle.IsChecked);

        dialogs.Next(null);
        window.Click(toggle);
        await WaitAsync(() => dialogs.Shown.Count == 1);
        await WaitAsync(() => toggle.IsChecked == true);
        Assert.DoesNotContain(server.Commands, c => c.Contains("systemctl disable"));

        server.ActionError = "Synchronizing state of api.service with SysV service script\nFailed to disable unit: Access denied";
        dialogs.Next(new SudoAnswer("right", Remember: false));
        window.Click(toggle);
        await WaitAsync(() => tab.Notice is not null && toggle.IsChecked == true);
        Assert.Equal("Failed to disable unit: Access denied", tab.Notice);

        server.ActionError = null;
        dialogs.Next(new SudoAnswer("right", Remember: false));
        window.Click(toggle);
        await WaitAsync(() => !tab.StartsWithSystem && !tab.IsBusy);
        Assert.False(toggle.IsChecked);
        window.Close();
        await tab.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Switching_off_the_way_into_the_server_is_warned_about()
    {
        var (tab, server, dialogs) = await OpenAsync(new FakeServer { User = "root", NginxName = "ssh.service", NginxStartup = "enabled" });
        tab.Selected = tab.Visible.Single(s => s.Name == "ssh.service");
        dialogs.Next(null);
        await tab.ChangeStartupAsync(false);
        var dialog = Assert.Single(dialogs.Shown);
        Assert.True(dialog.IsDestructive);
        Assert.Contains("you may not be able to log in again", dialog.Text);
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("systemctl disable", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- unit files

    private const string ApiFile = "/etc/systemd/system/api.service";
    private const string NginxFile = "/usr/lib/systemd/system/nginx.service";
    private const string NginxOverride = "/etc/systemd/system/nginx.service.d/override.conf";

    [AvaloniaFact]
    public async Task An_own_file_is_edited_and_saved_with_sudo()
    {
        var (tab, server, dialogs) = await OpenAsync();
        server.ApiState = "ActiveState=active\nSubState=running";
        await tab.Refresh();
        tab.ShowsFile = true;
        await WaitAsync(() => tab.Files.HasFile);
        var file = tab.Files.Selected!;
        Assert.Equal((ApiFile, true, false), (file.Path, file.CanEdit, tab.Files.HasSeveral));
        Assert.False(tab.Files.SaveCommand.CanExecute(null));

        file.Text = file.Text.Replace("on-failure", "always");
        Assert.True(tab.HasUnsavedFile);
        dialogs.Next(new SudoAnswer("wrong", Remember: true));
        dialogs.Next(new SudoAnswer("right", Remember: true));
        await tab.Files.SaveCommand.ExecuteAsync(null);

        Assert.Equal("[Service]\nExecStart=/srv/api\nRestart=always\n", server.UnitFiles[ApiFile]);
        Assert.False(tab.HasUnsavedFile);
        Assert.Equal("Wrong password. Try again.", dialogs.Shown[1].Message);
        // Neither the password nor the file is in a command, and a wrong password is tried without the file.
        Assert.DoesNotContain(server.Commands, c => c.Contains("right") || c.Contains("Restart=always"));
        Assert.All(server.Runs.Where(r => r.Input?.StartsWith("wrong") == true), r => Assert.Equal("wrong\n", r.Input));

        Assert.True(tab.Files.OffersRestart);
        dialogs.Next(new SudoAnswer(null, Remember: false));
        await tab.RestartCommand.ExecuteAsync(null);
        Assert.Null(tab.Files.Message);

        // A second save knows what the first one wrote.
        file.Text += "User=api\n";
        await tab.Files.SaveCommand.ExecuteAsync(null);
        Assert.EndsWith("User=api\n", server.UnitFiles[ApiFile]);
        Assert.Empty(dialogs.Confirmed);
    }

    [AvaloniaFact]
    public async Task A_file_of_the_system_is_read_only_and_own_settings_go_next_to_it()
    {
        var (tab, server, _) = await OpenAsync(new FakeServer { User = "root" });
        tab.ShowFileCommand.Execute(tab.Visible.Single(s => s.Name == "nginx.service"));
        await WaitAsync(() => tab.Files.HasFile);
        var files = tab.Files;
        Assert.Equal((NginxFile, false), (files.Selected!.Path, files.Selected.CanEdit));
        Assert.Contains("comes with the system", files.Selected.ReadOnlyReason);

        files.OpenOwnSettingsCommand.Execute(null);
        Assert.Equal((NginxOverride, true, true), (files.Selected.Path, files.Selected.CanEdit, files.Selected.IsNew));
        Assert.Contains(NginxFile, files.Selected.Text);
        Assert.False(files.SaveCommand.CanExecute(null)); // only the hints so far

        files.Selected.Text = "[Service]\nFoo=1\n";
        server.VerifyOutput = NginxOverride + ":2: Unknown key 'Foo' in section [Service], ignoring.";
        await files.SaveCommand.ExecuteAsync(null);
        Assert.Equal("[Service]\nFoo=1\n", server.UnitFiles[NginxOverride]);
        Assert.False(files.Selected.IsNew);
        Assert.True(files.IsWarning);
        Assert.Contains("Unknown key 'Foo'", files.Message);

        // Next time the own settings come first.
        tab.Selected = tab.Visible.Single(s => s.Name == "api.service");
        await WaitAsync(() => files.Selected?.Path == ApiFile);
        tab.Selected = tab.Visible.Single(s => s.Name == "nginx.service");
        await WaitAsync(() => files.Selected?.Path == NginxOverride);
    }

    [AvaloniaFact]
    public async Task A_file_changed_by_someone_else_is_not_overwritten_unasked()
    {
        var (tab, server, dialogs) = await OpenAsync(new FakeServer { User = "root" }, production: true);
        tab.ShowsFile = true;
        await WaitAsync(() => tab.Files.HasFile);
        tab.Files.Selected!.Text = "[Service]\nExecStart=/mine\n";
        server.UnitFiles[ApiFile] = "[Service]\nExecStart=/theirs\n";

        dialogs.Next(null);
        await tab.Files.SaveCommand.ExecuteAsync(null); // a production host: Cancel in the confirmation
        Assert.Contains("web-01 is a production host.", dialogs.Shown[0].Text);
        Assert.Empty(dialogs.Confirmed);

        dialogs.Next(new SudoAnswer(null, Remember: false));
        dialogs.Confirms.Enqueue(false);
        await tab.Files.SaveCommand.ExecuteAsync(null);
        Assert.Equal("File changed on the server", Assert.Single(dialogs.Confirmed));
        Assert.Contains("/theirs", server.UnitFiles[ApiFile]);
        Assert.True(tab.HasUnsavedFile);

        dialogs.Next(new SudoAnswer(null, Remember: false));
        dialogs.Confirms.Enqueue(true);
        await tab.Files.SaveCommand.ExecuteAsync(null);
        Assert.Contains("/mine", server.UnitFiles[ApiFile]);
        Assert.False(tab.HasUnsavedFile);
    }

    [AvaloniaFact]
    public async Task Unsaved_changes_wait_while_other_services_are_looked_at()
    {
        var (tab, _, dialogs) = await OpenAsync();
        Assert.True(await tab.ConfirmCloseAsync());
        tab.ShowsFile = true;
        await WaitAsync(() => tab.Files.HasFile);
        tab.Files.Selected!.Text = "draft";

        await tab.Refresh();
        Assert.Equal("draft", tab.Files.Selected!.Text);
        tab.Selected = tab.Visible.Single(s => s.Name == "nginx.service");
        await WaitAsync(() => tab.Files.Selected?.Path == NginxFile);
        Assert.False(tab.HasUnsavedFile);

        dialogs.Confirms.Enqueue(false);
        Assert.False(await tab.ConfirmCloseAsync());

        tab.Selected = tab.Visible.Single(s => s.Name == "api.service");
        await WaitAsync(() => tab.HasUnsavedFile);
        Assert.Equal("draft", tab.Files.Selected!.Text);
        tab.Files.DiscardCommand.Execute(null);
        Assert.Contains("ExecStart=/srv/api", tab.Files.Selected.Text);
        Assert.True(await tab.ConfirmCloseAsync());
    }

    [AvaloniaFact]
    public async Task A_file_the_user_may_not_read_is_read_with_sudo()
    {
        var server = new FakeServer();
        server.Denied.Add(ApiFile);
        var (tab, _, dialogs) = await OpenAsync(server);
        tab.ShowsFile = true;
        await WaitAsync(() => tab.Files.Selected is not null);
        Assert.True(tab.Files.Selected!.IsDenied);
        Assert.False(tab.Files.HasFile);

        dialogs.Next(new SudoAnswer("right", Remember: true));
        await tab.Files.ReadWithSudoCommand.ExecuteAsync(null);
        Assert.True(tab.Files.Selected is { CanEdit: true });
        Assert.Contains("ExecStart=/srv/api", tab.Files.Selected.Text);
    }

    [AvaloniaFact]
    public async Task A_service_without_a_file_says_so()
    {
        var (tab, _, _) = await OpenAsync();
        tab.ShowFileCommand.Execute(tab.Visible.Single(s => s.Name == "rsync.service"));
        await WaitAsync(() => tab.Files.Problem is not null);
        Assert.Equal("rsync.service has no file: a program created it.", tab.Files.Problem);
        Assert.False(tab.Files.HasFile);
    }

    [AvaloniaFact]
    public async Task View_switches_between_the_log_the_repeated_entries_and_the_file()
    {
        var server = new FakeServer { LongLog = true };
        var (tab, _, _) = Create(server);
        var window = UiHelpers.Show(new ServicesTabView { DataContext = tab }, 1200, 760);
        await tab.Refresh();
        await WaitAsync(() => server.Follower is not null && !tab.Journal.IsLoading);
        RadioButton View(string text) => window.FindAll<RadioButton>().Single(b => b.GroupName == "view" && (Equals(b.Content, text) || b.FindAll<TextBlock>().Any(t => t.Text == text)));

        window.Click(View("Service file"));
        await WaitAsync(() => tab.Files.HasFile);
        var editor = window.Find<Sshelfy.App.Controls.CodeEditor>();
        await WaitAsync(() => editor.Text.Contains("ExecStart=/srv/api"));
        Assert.False(editor.IsReadOnly);
        Assert.DoesNotContain(window.FindAll<TextBox>(), t => t.IsEffectivelyVisible && t.PlaceholderText == "Filter entries");
        editor.CaretOffset = editor.Text.Length;
        window.Type(editor.TextArea, "User=api");
        Assert.EndsWith("\nUser=api", tab.Files.Selected!.Text);
        Assert.True(tab.HasUnsavedFile);

        // A log that arrives while it is hidden still opens at its newest entry.
        await tab.Journal.LoadAsync("api.service", 255);
        window.Click(View("Entries"));
        var log = window.FindAll<ListBox>().Single(l => l.ItemsSource == tab.Journal.Rows).Find<ScrollViewer>();
        await WaitAsync(() => log.Offset.Y > 0 && log.Offset.Y >= log.Extent.Height - log.Viewport.Height - 8);

        window.Click(View("Repeated"));
        await UiHelpers.SettleAsync();
        Assert.True(tab.ShowsRepeated);
        Assert.Contains(window.FindAll<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "No error or warning repeats.");

        window.Click(View("Service file"));
        await UiHelpers.SettleAsync();
        Assert.EndsWith("User=api", editor.Text);

        // In a narrow window the filter goes under the switch.
        window.Click(View("Entries"));
        await UiHelpers.SettleAsync();
        var filter = window.FindAll<TextBox>().Single(t => t.PlaceholderText == "Filter entries");
        double Below() => filter.TranslatePoint(default, window)!.Value.Y - View("Entries").TranslatePoint(default, window)!.Value.Y;
        Assert.InRange(Below(), -10, 10);
        window.Width = 900;
        await WaitAsync(() => Below() > 20);
        window.Close();
        await tab.DisposeAsync();
    }

    /// <summary>Answers the sudo dialogs in order; null is a click on Cancel.</summary>
    private sealed class Answers : IDialogService
    {
        private readonly Queue<SudoAnswer?> _next = new();

        public List<SudoDialogViewModel> Shown { get; } = [];

        public void Next(SudoAnswer? answer) => _next.Enqueue(answer);

        public Task<TResult?> ShowAsync<TResult>(DialogViewModel<TResult> dialog)
        {
            Shown.Add((SudoDialogViewModel)(object)dialog);
            return Task.FromResult((TResult?)(object?)_next.Dequeue());
        }

        public Queue<bool> Confirms { get; } = new();

        public List<string> Confirmed { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", bool isDestructive = false)
        {
            Confirmed.Add(title);
            return Task.FromResult(Confirms.Dequeue());
        }

        public Task<string?> PromptAsync(string title, string label, string? initialValue = null, string confirmText = "Save") => throw new NotSupportedException();
    }

    private sealed class FakeServer : ISshConnectionFactory, ISshConnection
    {
        private readonly Lock _lock = new();
        private int _entries = 4;

        public string User { get; init; } = "deploy";
        public string Journal { get; init; } = "full";
        public string NginxName { get; init; } = "nginx.service";
        public bool HasSystemd { get; init; } = true;
        public bool LongLog { get; init; }
        public TaskCompletionSource? Connecting { get; init; }
        public string ApiState { get; set; } = "ActiveState=failed\nSubState=failed";
        public string? ActionError { get; set; }
        public string ApiStartup { get; private set; } = "enabled";
        public string NginxStartup { get; init; } = "";
        public string VerifyOutput { get; set; } = "";
        public HashSet<string> Denied { get; } = [];
        public Dictionary<string, string> UnitFiles { get; } = new()
        {
            [ApiFile] = "[Service]\nExecStart=/srv/api\nRestart=on-failure\n",
            [NginxFile] = "[Service]\nExecStart=/usr/sbin/nginx\n",
        };
        public Dictionary<string, Task> Reading { get; } = [];
        public bool Disposed { get; private set; }

        public List<(string Command, string? Input)> Runs { get; } = [];
        public List<string> Commands => [.. Runs.Select(r => r.Command)];

        /// <summary>Set while a journalctl -f runs.</summary>
        public Action<string>? Follower { get; private set; }

        private TaskCompletionSource? _following;

        public bool IsConnected { get; private set; } = true;
        public string? CipherName => null;
        public event EventHandler<string?>? Disconnected { add { } remove { } }

        public async Task<ISshConnection> ConnectAsync(ConnectionTarget target, CancellationToken cancellationToken = default)
        {
            if (Connecting is not null)
                await Connecting.Task;
            return this;
        }

        public void Drop()
        {
            IsConnected = false;
            _following?.TrySetException(new SshConnectionFailedException("The connection was lost."));
        }

        public void Write(string source, int priority, string message) => Follower!(Entry(++_entries, source, priority, message));

        private static string Entry(int number, string source, int priority, string message) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["__CURSOR"] = $"c{number}",
            ["__REALTIME_TIMESTAMP"] = (DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds() * 1000 + number).ToString(),
            ["PRIORITY"] = priority.ToString(),
            ["SYSLOG_IDENTIFIER"] = source,
            ["_PID"] = "4159",
            ["MESSAGE"] = message,
        });

        private string Api => $"Id=api.service\nDescription=Shop API\nLoadState=loaded\n{ApiState}\nUnitFileState={ApiStartup}\nResult=exit-code\nExecMainCode=1\nExecMainStatus=1\nNRestarts=5\nActiveEnterTimestamp=Wed 2026-12-23 10:00:00 UTC\nInactiveEnterTimestamp=Wed 2026-12-23 10:43:22 UTC\n";

        private string Overview => $"""
            time={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}
            uid={(User == "root" ? 0 : 1000)}
            user={User}
            systemd=systemd 255 (255.4-1ubuntu8)
            os=Ubuntu 24.04.3 LTS
            journal={Journal}
            --sshelfy--
            Id={NginxName}
            Description=A web server
            LoadState=loaded
            ActiveState=active
            SubState=running
            UnitFileState={NginxStartup}
            MemoryCurrent=39845888

            {Api}
            Id=rsync.service
            LoadState=loaded
            ActiveState=inactive
            SubState=dead

            Id=cron.service
            LoadState=loaded
            ActiveState=active
            SubState=running
            """;

        public Task<SshCommandResult> RunCommandAsync(string command, CancellationToken cancellationToken = default) =>
            RunCommandAsync(command, null, null, cancellationToken);

        public async Task<SshCommandResult> RunCommandAsync(string command, string? input, Action<string>? onLine, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                Runs.Add((command, input));
            if (!IsConnected)
                throw new SshConnectionFailedException("Not connected");

            if (command.Contains("sudo -S", StringComparison.Ordinal) && input?.StartsWith("right\n", StringComparison.Ordinal) != true)
                return new SshCommandResult(1, "", "Sorry, try again.\n\nsudo: no password was provided\nsudo: 1 incorrect password attempt\n");
            if (command.Contains("sudo -n", StringComparison.Ordinal))
                return new SshCommandResult(1, "", "sudo: a password is required\n");
            if (command.Contains("list-unit-files", StringComparison.Ordinal))
                return HasSystemd ? new SshCommandResult(0, Overview, "") : new SshCommandResult(127, "", "");
            if (command.Contains("FragmentPath=", StringComparison.Ordinal))
                return new SshCommandResult(0, ReadUnitFiles(command), "");
            if (command.Contains("daemon-reload", StringComparison.Ordinal))
                return WriteUnitFile(command, input!);
            if (command.StartsWith("sh -c", StringComparison.Ordinal))
                return new SshCommandResult(0, $"time=1\n--sshelfy--\n{Api}", "");
            if (command.Contains("journalctl", StringComparison.Ordinal) && onLine is not null)
            {
                _following = new TaskCompletionSource();
                Follower = onLine;
                try
                {
                    await _following.Task.WaitAsync(cancellationToken);
                }
                finally
                {
                    Follower = null;
                }
            }

            if (command.Contains("journalctl", StringComparison.Ordinal))
            {
                foreach (var (service, wait) in Reading.Where(r => command.Contains(r.Key, StringComparison.Ordinal)))
                    await wait;
                return new SshCommandResult(0, Log(command), "");
            }

            if (ActionError is null && command.Contains("systemctl disable", StringComparison.Ordinal))
                ApiStartup = "disabled";
            if (ActionError is null && command.Contains("systemctl enable", StringComparison.Ordinal))
                ApiStartup = "enabled";
            return ActionError is null ? new SshCommandResult(0, "", "") : new SshCommandResult(1, "", ActionError);
        }

        // The words after the script: sh -c '…' sh 'word' 'word'
        private static string[] Arguments(string command) =>
            [.. command[(command.LastIndexOf("' sh '", StringComparison.Ordinal) + 6)..].TrimEnd('\'').Split("' '")];

        private string ReadUnitFiles(string command)
        {
            var (service, overrides) = (Arguments(command)[0], Arguments(command)[1]);
            var main = UnitFiles.Keys.SingleOrDefault(p => p.EndsWith("/" + service, StringComparison.Ordinal));
            return string.Concat(new[] { main, overrides }.Where(p => p is not null).Select(p => $"file={p}\n" + (
                !UnitFiles.TryGetValue(p!, out var text) ? "missing=1\n"
                : Denied.Contains(p!) && !command.Contains("sudo", StringComparison.Ordinal) ? "denied=1\n"
                : $"data={Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))}\n")));
        }

        private SshCommandResult WriteUnitFile(string command, string input)
        {
            var (marker, path, length, version) = (Arguments(command)[0], Arguments(command)[1], Arguments(command)[2], Arguments(command)[3]);
            var content = input[(input.IndexOf(marker + "\n", StringComparison.Ordinal) + marker.Length + 1)..];
            Assert.Equal(length, content.Length.ToString());
            var now = UnitFiles.TryGetValue(path, out var text) ? Sshelfy.Core.Systemd.UnitFileCommands.VersionOf(System.Text.Encoding.UTF8.GetBytes(text)) : "none";
            if (version != "any" && version != now)
                return new SshCommandResult(91, "", "");
            UnitFiles[path] = content;
            return new SshCommandResult(0, "--sshelfy-saved--\n" + VerifyOutput, "");
        }

        private string Log(string command)
        {
            if (LongLog)
                return string.Join('\n', Enumerable.Range(0, 300).Select(i => Entry(i, "api", 6, $"line {i}")));
            if (!command.Contains("api.service", StringComparison.Ordinal))
                return Entry(1, "x", 6, "entry of " + command.Split("-u '")[^1].Split('\'')[0]);
            const string stack = "error: too many clients\n    at Pool.connect";
            return string.Join('\n', Entry(1, "api", 6, "listening on :3000"), Entry(2, "api", 3, stack), Entry(3, "api", 3, stack),
                Entry(4, "systemd", 4, "Failed with result 'exit-code'."));
        }

        public Task<IShellChannel> OpenShellAsync(int columns, int rows, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IPortForward> StartForwardAsync(PortForwardRule rule, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
