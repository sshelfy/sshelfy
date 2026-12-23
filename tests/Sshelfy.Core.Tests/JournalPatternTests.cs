using Sshelfy.Core.Systemd;

namespace Sshelfy.Core.Tests;

public sealed class JournalPatternTests
{
    private static JournalEntry Entry(string message, int minute = 0, JournalLevel level = JournalLevel.Error, string source = "api") =>
        new($"c{minute}", DateTimeOffset.UnixEpoch.AddMinutes(minute), level, message, 1, source);

    [Theory]
    [InlineData("job sync-stock 9690 failed", "job sync-stock 9697 failed")]
    [InlineData("timeout after 1500ms", "timeout after 30.5ms")]
    [InlineData("no route to 10.0.0.7:5432", "no route to 192.168.1.20:3306")]
    [InlineData("order 0b9c1f3e-7f7e-4a51-9d0c-3e1a2b4c5d6e rejected", "order 7d1e88a0-1111-4222-8333-abcdefabcdef rejected")]
    [InlineData("2026-12-23T19:52:43.123Z crashed", "2026-12-24 07:00:01 crashed")]
    [InlineData("commit 9fceb02d0ae598e9 is missing", "commit 1234567890abcdef is missing")]
    [InlineData("neighbour fe80::1:2:3 is gone", "neighbour 2a02:a31b:0:0:0:0:0:1 is gone")]
    [InlineData("access violation at 0x7ffd12", "access violation at 0x0")]
    [InlineData("failed: 1\n  at a.js:1", "failed: 2\n  at b.js:9")]
    public void Numbers_ids_addresses_and_times_make_no_difference(string one, string other) =>
        Assert.Equal(MessageTemplate.Of(one).Key, MessageTemplate.Of(other).Key);

    [Theory]
    [InlineData("relation \"users\" does not exist", "relation \"orders\" does not exist")]
    [InlineData("the page was defaced", "the page was effaced")]
    [InlineData("failed", "failed 1")]
    public void Different_words_stay_different(string one, string other) =>
        Assert.NotEqual(MessageTemplate.Of(one).Key, MessageTemplate.Of(other).Key);

    [Fact]
    public void A_group_counts_and_shows_what_differs()
    {
        var groups = new JournalGroups();
        groups.Add(Entry("job 7 failed on db-01:5432", 1));
        groups.Add(Entry("job 8 failed on db-01:5432", 2));
        groups.Add(Entry("job 8 failed on db-01:5432", 3, JournalLevel.Warning));
        groups.Add(Entry("job 8 failed on db-01:5432", 4, source: "systemd"));
        var group = groups.Add(Entry("job 9 failed on db-01:5432", 5));

        Assert.Equal(3, groups.All.Count);
        Assert.Equal(3, group.Count);
        Assert.Equal("job * failed on db-01:5432", group.Pattern);
        Assert.Equal(("c1", "c5"), (group.First.Cursor, group.Last.Cursor));
    }

    [Fact]
    public void The_pattern_of_an_entry_finds_all_like_it()
    {
        JournalEntry[] entries = [Entry("retry 1 in 60s", 1), Entry("other", 2), Entry("retry 2 in 60s", 3)];
        Assert.Equal("retry * in 60s", JournalGroup(entries[0], entries));
        Assert.Equal("other", JournalGroup(entries[1], entries));
        Assert.Equal("gone 5", JournalGroup(Entry("gone 5"), entries)); // no longer among those kept
        Assert.Equal([true, false, true], entries.Select(e => JournalFilter.Matches("retry * in 60s", e.Message)));

        static string JournalGroup(JournalEntry entry, JournalEntry[] all) => JournalGroups.Like(entry, all).Pattern;
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("*", true)]
    [InlineData("SYNC-stock", true)]
    [InlineData("job * failed", true)]
    [InlineData("failed * job", false)]
    [InlineData("job*job", false)]
    [InlineData("failed*", true)]
    public void The_filter_takes_a_star_for_anything(string filter, bool expected) =>
        Assert.Equal(expected, JournalFilter.Matches(filter, "job sync-stock 9690 failed"));
}
