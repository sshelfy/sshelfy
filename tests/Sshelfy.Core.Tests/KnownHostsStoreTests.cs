using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Storage;

namespace Sshelfy.Core.Tests;

public sealed class KnownHostsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sshelfy-known-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Remove_forgets_one_key_and_keeps_the_others()
    {
        var ct = CancellationToken.None;
        var store = new JsonKnownHostsStore(new StoragePaths(_dir));
        var ed = new KnownHost("web.example", 22, "ssh-ed25519", "SHA256:one", DateTimeOffset.UtcNow);
        var rsa = new KnownHost("web.example", 22, "ssh-rsa", "SHA256:two", DateTimeOffset.UtcNow);
        await store.AddAsync(ed, ct);
        await store.AddAsync(rsa, ct);

        await store.RemoveAsync(ed with { Host = "WEB.example" }, ct);

        var left = Assert.Single(await new JsonKnownHostsStore(new StoragePaths(_dir)).ListAsync(ct));
        Assert.Equal("ssh-rsa", left.Algorithm);
    }
}
