using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;
using Sshelfy.Infrastructure.Ssh;

namespace Sshelfy.Core.Tests;

public sealed class ServerDetailsTests
{
    private const string Output =
        "cpu  1000 0 500 8000 500 0 0 0 0 0\n" +
        "cpu0 600 0 300 3900 200 0 0 0 0 0\n" +
        "cpu1 400 0 200 4100 300 0 0 0 0 0\n" +
        "--sshelfy--\n" +
        "MemTotal:        4000000 kB\n" +
        "MemFree:          500000 kB\n" +
        "MemAvailable:    3000000 kB\n" +
        "SwapTotal:       2000000 kB\n" +
        "SwapFree:        1500000 kB\n" +
        "--sshelfy--\n" +
        "Filesystem     1024-blocks     Used Available Capacity Mounted on\n" +
        "/dev/vda1         80000000 31000000  49000000      39% /\n" +
        "tmpfs               400000      100    399900       1% /run\n" +
        "/dev/vda15          106858     6186    100673       6% /boot/efi\n" +
        "/dev/vdb1        200000000 118000000 82000000      59% /srv\n" +
        "/dev/vdb1        200000000 118000000 82000000      59% /var/www\n" +
        "/dev/vdc1         10000000  1000000   9000000      10% /mnt/my backups\n" +
        "/dev/vda1         80000000 31000000  49000000      39% /etc/hosts\n" +
        "--sshelfy--\n" +
        "/dev/vda1 / ext4 rw,relatime 0 0\n" +
        "tmpfs /run tmpfs rw 0 0\n" +
        "/dev/vda15 /boot/efi vfat rw 0 0\n" +
        "/dev/vdb1 /srv xfs rw 0 0\n" +
        "/dev/vdb1 /var/www xfs rw 0 0\n" +
        "/dev/vdc1 /mnt/my\\040backups ext4 rw 0 0\n" +
        "/dev/vda1 /etc/hosts ext4 rw 0 0\n" +
        "--sshelfy--\n" +
        "273600.51 1000000.00\n" +
        "0.42 0.38 0.35 1/234 5678\n" +
        "--sshelfy--\n" +
        "Inter-|   Receive                                                |  Transmit\n" +
        " face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed\n" +
        "    lo:  5000 50 0 0 0 0 0 0 5000 50 0 0 0 0 0 0\n" +
        "  eth0: 1000000 900 0 0 0 0 0 0 200000 800 0 0 0 0 0 0\n" +
        "docker0: 300 3 0 0 0 0 0 0 400 4 0 0 0 0 0 0\n" +
        "veth12ab: 300 3 0 0 0 0 0 0 400 4 0 0 0 0 0 0\n" +
        "--sshelfy--\n" +
        "1234 37.5 204800 node\n" +
        "99 2.0 1024 Web Content\n" +
        "--sshelfy--\n" +
        "kernel=6.8.0-45-generic\n" +
        "os=Ubuntu 24.04.1 LTS\n" +
        "cpu= Intel(R) Xeon(R) Gold 6248R CPU @ 3.00GHz\n" +
        "route=eth0\n";

    [Fact]
    public void Parses_everything_the_panel_shows()
    {
        var snapshot = ServerDetailsProbe.Parse(Output);

        Assert.NotNull(snapshot);
        Assert.Equal(new CpuTimes(1_500, 10_000), snapshot.Cpu);
        Assert.Equal([new CpuTimes(900, 5_000), new CpuTimes(600, 5_000)], snapshot.Cores);
        Assert.Equal(3_000_000, snapshot.MemoryAvailableKb);
        Assert.Equal((2_000_000, 1_500_000), (snapshot.SwapTotalKb, snapshot.SwapFreeKb));
        Assert.Equal((0.42, 0.38, 0.35), (snapshot.Load1, snapshot.Load5, snapshot.Load15));
        Assert.Equal(("Ubuntu 24.04.1 LTS", "6.8.0-45-generic", "Intel(R) Xeon(R) Gold 6248R CPU @ 3.00GHz", "eth0"),
            (snapshot.OperatingSystem, snapshot.Kernel, snapshot.CpuModel, snapshot.DefaultInterface));

        // Pseudo filesystems, /boot, files bind-mounted into containers and second mounts of a device are left out.
        Assert.Equal(["/", "/mnt/my backups", "/srv"], snapshot.Disks.Select(d => d.Mount));
        Assert.Equal(("xfs", 59.0), (snapshot.Disks[2].Type, snapshot.Disks[2].Percent));

        Assert.Equal(["eth0"], snapshot.Interfaces.Select(i => i.Name));
        Assert.Equal([new TopProcess(1234, "node", 37.5, 204_800), new TopProcess(99, "Web Content", 2.0, 1_024)], snapshot.Processes);

        var sample = snapshot.ToSample();
        Assert.Equal((80_000_000, 31_000_000), (sample.DiskTotalKb, sample.DiskUsedKb));
    }

    [Fact]
    public void Rates_come_from_two_snapshots()
    {
        var first = ServerDetailsProbe.Parse(Output)!;
        var second = first with
        {
            Cpu = new CpuTimes(1_500 + 500, 10_000 + 2_000),
            Cores = [new CpuTimes(900 + 400, 5_000 + 1_000), new CpuTimes(600 + 100, 5_000 + 1_000)],
            Interfaces = [new NetworkCounters("eth0", 1_000_000 + 2_000_000, 200_000 + 100_000)],
            Uptime = first.Uptime + TimeSpan.FromSeconds(2),
        };

        var start = ServerRates.Between(null, first);
        var rates = ServerRates.Between(first, second);

        Assert.Null(start.CpuPercent);
        Assert.Equal(0, start.Total!.ReceivedPerSecond);
        Assert.Equal(25, rates.CpuPercent);
        Assert.Equal([40.0, 10.0], rates.CorePercents);
        Assert.Equal((1_000_000.0, 50_000.0), (rates.Total!.ReceivedPerSecond, rates.Total.SentPerSecond));
    }

    [Fact]
    public void Without_a_default_route_several_interfaces_have_no_total()
    {
        var snapshot = ServerDetailsProbe.Parse(Output)! with
        {
            DefaultInterface = null,
            Interfaces = [new NetworkCounters("eth0", 1, 1), new NetworkCounters("eth1", 1, 1)],
        };

        Assert.Null(ServerRates.Between(null, snapshot).Total);
    }

    [Theory]
    [InlineData("")]
    [InlineData("grep: /proc/stat: No such file or directory\n")]
    [InlineData("cpu  1 2 3 4 5\n--sshelfy--\nnothing\n--sshelfy--\n--sshelfy--\n--sshelfy--\n1 2\n--sshelfy--\n--sshelfy--\n--sshelfy--\n")]
    public void Output_from_other_systems_is_rejected(string output) => Assert.Null(ServerDetailsProbe.Parse(output));

    [SshFact]
    public async Task Reads_the_test_server()
    {
        var spec = Environment.GetEnvironmentVariable("SSHELFY_TEST_SSH")!;
        var at = spec.LastIndexOf('@');
        var credentials = spec[..at].Split(':', 2);
        var endpoint = spec[(at + 1)..].Split(':');
        var target = new ConnectionTarget { Address = endpoint[0], Port = int.Parse(endpoint[1]), Username = credentials[0], Password = credentials[1] };
        await using var connection = await new SshNetConnectionFactory(new AlwaysTrust()).ConnectAsync(target);

        var result = await connection.RunCommandAsync(ServerDetailsProbe.Command);
        var snapshot = ServerDetailsProbe.Parse(result.Output);

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(snapshot);
        Assert.NotEmpty(snapshot.Cores);
        Assert.NotNull(snapshot.RootDisk);
        Assert.NotEmpty(snapshot.Processes);
        Assert.False(string.IsNullOrEmpty(snapshot.Kernel));
    }

    private sealed class AlwaysTrust : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(string host, int port, string algorithm, string fingerprint) => Task.FromResult(true);
    }
}
