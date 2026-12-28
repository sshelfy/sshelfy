using Sshelfy.App.Services;

namespace Sshelfy.App.Tests;

public sealed class StoreDataTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("sshelfy-store-");

    private string From => Path.Combine(_root.FullName, "sshelfy");

    private string To => Path.Combine(_root.FullName, ".sshelfy");

    public void Dispose() => _root.Delete(recursive: true);

    private void OtherCopyHas(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(From, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "content of " + file);
        }
    }

    private static bool NotAsked() => throw new InvalidOperationException("There was nothing to ask.");

    [Fact]
    public void The_data_of_another_copy_is_taken_over_when_the_user_wants_it()
    {
        OtherCopyHas("hosts.json", "vault.json", "vault.device", "settings.json", "hosts.json.tmp", "logs/sessions/web.log");
        Directory.CreateDirectory(To + ".part");
        File.WriteAllText(Path.Combine(To + ".part", "hosts.json"), "a copy that was interrupted");

        Assert.True(StoreData.OfferCopy(From, To, () => true));

        Assert.Equal(["hosts.json", "settings.json", "vault.device", "vault.json"], Directory.EnumerateFileSystemEntries(To).Select(Path.GetFileName).Order());
        Assert.Equal("content of hosts.json", File.ReadAllText(Path.Combine(To, "hosts.json")));
        Assert.True(File.Exists(Path.Combine(From, "vault.json")));
        Assert.False(Directory.Exists(To + ".part"));
        Assert.False(StoreData.OfferCopy(From, To, NotAsked));
    }

    [Fact]
    public void Nothing_is_copied_when_the_user_does_not_want_it()
    {
        OtherCopyHas("hosts.json");

        Assert.True(StoreData.OfferCopy(From, To, () => false));

        Assert.False(Directory.Exists(To));
    }

    [Fact]
    public void Without_another_copy_there_is_no_question()
    {
        Assert.False(StoreData.OfferCopy(From, To, NotAsked));
        OtherCopyHas("logs/sshelfy.log");
        Assert.False(StoreData.OfferCopy(From, To, NotAsked));
    }

    [Fact]
    public void A_copy_that_fails_leaves_nothing_behind_that_looks_finished()
    {
        OtherCopyHas("hosts.json", "vault.json");
        using (new FileStream(Path.Combine(From, "vault.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => StoreData.OfferCopy(From, To, () => true));

        Assert.False(Directory.Exists(To));
        Assert.True(StoreData.OfferCopy(From, To, () => true));
        Assert.True(File.Exists(Path.Combine(To, "vault.json")));
    }

    [Fact]
    public void The_answer_of_an_earlier_start_counts()
    {
        OtherCopyHas("hosts.json");

        Assert.True(StoreData.OfferCopy(From, To, () =>
        {
            Directory.CreateDirectory(To);
            return true;
        }));

        Assert.Empty(Directory.EnumerateFileSystemEntries(To));
    }
}
