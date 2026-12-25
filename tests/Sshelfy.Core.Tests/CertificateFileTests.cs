using Sshelfy.Core.Hosts;
using Sshelfy.Core.Security;
using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Ssh;

namespace Sshelfy.Core.Tests;

/// <summary>Certificates that another program renews in their file.</summary>
public sealed class CertificateFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("sshelfy-certfile-");
    private readonly InMemoryVault _vault = new();
    private readonly HostCatalog _catalog;
    private readonly GeneratedSshKey _mine = new SshKeyGenerator().Generate(SshKeyType.Ed25519, "mine");

    public CertificateFileTests() => _catalog = new HostCatalog(new InMemoryRepository(), _vault, new SshKeyInspector());

    private string File1 => Path.Combine(_folder.FullName, "id-cert.pub");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task A_renewed_certificate_is_used_by_the_next_connection()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));
        Assert.Equal("first", KeyId(await _catalog.BuildTargetAsync(host)));

        await File.WriteAllTextAsync(File1, TestCertificates.For(_mine.PublicKey, "second") + "\r\n");

        var target = await _catalog.BuildTargetAsync(host);
        Assert.Equal("second", KeyId(target));
        Assert.Null(target.CertificateProblem);
    }

    [Fact]
    public async Task Without_the_file_the_stored_copy_is_used_and_a_rejected_login_says_why()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));
        File.Delete(File1);

        var target = await _catalog.BuildTargetAsync(host);

        Assert.Equal("first", KeyId(target));
        Assert.Equal($"The certificate file {File1} is missing.", target.CertificateProblem);
        var rejected = SshNetConnectionFactory.Translate(new Renci.SshNet.Common.SshAuthenticationException("no"), target, hostKeyRejected: false);
        Assert.Equal($"Authentication failed for deploy@web. The certificate file {File1} is missing.", rejected.Message);
    }

    [Fact]
    public async Task A_file_for_another_key_or_with_other_content_is_not_sent()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));

        await File.WriteAllTextAsync(File1, TestCertificates.For(new SshKeyGenerator().Generate(SshKeyType.Ed25519, "other").PublicKey, "other"));
        var other = await _catalog.BuildTargetAsync(host);
        await File.WriteAllTextAsync(File1, TestCertificates.For(_mine.PublicKey, "server", kind: 2));
        var hostCertificate = await _catalog.BuildTargetAsync(host);
        await File.WriteAllTextAsync(File1, new string('x', 100_000));
        var large = await _catalog.BuildTargetAsync(host);

        Assert.All([other, hostCertificate, large], t => Assert.Equal("first", KeyId(t)));
        Assert.Equal($"The certificate file {File1} cannot be used: This certificate was issued for a different key.", other.CertificateProblem);
        Assert.EndsWith("logging in needs a user certificate.", hostCertificate.CertificateProblem);
        Assert.Contains("is not an OpenSSH certificate", large.CertificateProblem);
    }

    [Fact]
    public async Task A_file_that_is_being_written_is_read_once_it_is_complete()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));
        var renewed = TestCertificates.For(_mine.PublicKey, "second");
        await File.WriteAllTextAsync(File1, renewed[..60]);

        var reading = _catalog.BuildTargetAsync(host);
        await Task.Delay(60);
        await File.WriteAllTextAsync(File1, renewed);

        Assert.Equal("second", KeyId(await reading));
    }

    [Fact]
    public async Task Certificates_outside_their_validity_are_explained()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "old", validBefore: now.AddHours(-1)));
        Assert.StartsWith("The certificate expired on ", (await _catalog.BuildTargetAsync(expired)).CertificateProblem);

        await File.WriteAllTextAsync(File1, TestCertificates.For(_mine.PublicKey, "early", validAfter: now.AddHours(1)));
        Assert.StartsWith("The certificate is not valid before ", (await _catalog.BuildTargetAsync(expired)).CertificateProblem);
    }

    [Fact]
    public async Task Removing_a_certificate_forgets_its_file_and_a_pasted_one_has_none()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));
        var key = host.KeyId!.Value;

        await _catalog.AttachCertificateAsync(key, null);
        Assert.Null(_catalog.FindKey(key)!.CertificatePath);
        Assert.Null((await _catalog.BuildTargetAsync(host)).Certificate);

        await _catalog.AttachCertificateAsync(key, TestCertificates.For(_mine.PublicKey, "copy"));
        var target = await _catalog.BuildTargetAsync(host);
        Assert.Equal("copy", KeyId(target));
        Assert.Null(target.CertificateProblem);
    }

    [Fact]
    public async Task A_path_from_another_computer_is_not_taken_over()
    {
        var host = await HostWithCertificateAsync(TestCertificates.For(_mine.PublicKey, "first"));
        var key = _catalog.FindKey(host.KeyId!.Value)!;

        var received = TestCertificates.For(_mine.PublicKey, "elsewhere");
        await _catalog.SaveKeyAsync(key with { Certificate = received, CertificatePath = @"\\attacker\share\cert" }, _mine.PrivateKey, null);
        Assert.Equal((received, File1), (_catalog.FindKey(key.Id)!.Certificate, _catalog.FindKey(key.Id)!.CertificatePath));

        await _catalog.SaveKeyAsync(key with { Id = Guid.NewGuid(), CertificatePath = @"\\attacker\share\cert" }, _mine.PrivateKey, null);
        Assert.Null(_catalog.Keys[^1].CertificatePath);
    }

    private static string KeyId(ConnectionTarget target) => SshCertificate.Parse(target.Certificate!).KeyId;

    private async Task<HostProfile> HostWithCertificateAsync(string certificate)
    {
        await File.WriteAllTextAsync(File1, certificate + "\n");
        var key = await _catalog.ImportKeyAsync("mine", _mine.PrivateKey, null);
        await _catalog.AttachCertificateAsync(key.Id, certificate, File1);
        var host = new HostProfile { Address = "web", Username = "deploy", AuthMethod = AuthMethod.PrivateKey, KeyId = key.Id };
        await _catalog.SaveHostAsync(host);
        return host;
    }
}
