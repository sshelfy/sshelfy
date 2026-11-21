using Sshelfy.Core.Hosts;

namespace Sshelfy.Core.Tests;

public sealed class LaunchArgumentsTests
{
    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "--verbose" }, null)]
    [InlineData(new[] { "prod-db" }, "prod-db")]
    [InlineData(new[] { "deploy@web.example.com:2222" }, "deploy@web.example.com:2222")]
    [InlineData(new[] { "ssh://deploy@web.example.com" }, "deploy@web.example.com")]
    [InlineData(new[] { "ssh://deploy@web.example.com:2222/" }, "deploy@web.example.com:2222")]
    [InlineData(new[] { "ssh://deploy:hunter2@web.example.com" }, "deploy@web.example.com")]
    [InlineData(new[] { "ssh://web.example.com" }, "web.example.com")]
    [InlineData(new[] { "ssh://me@[2001:db8::1]:2200" }, "me@[2001:db8::1]:2200")]
    [InlineData(new[] { "ssh://" }, null)]
    public void Finds_the_target_among_the_arguments(string[] args, string? expected) =>
        Assert.Equal(expected, LaunchArguments.Target(args));

    [Fact]
    public void Matches_a_saved_host_by_name_then_by_endpoint()
    {
        HostProfile[] hosts =
        [
            new() { Name = "Prod DB", Address = "10.0.0.5", Username = "postgres" },
            new() { Name = "web", Address = "web.example.com", Port = 2222, Username = "deploy" },
        ];

        Assert.Same(hosts[0], LaunchArguments.FindHost(hosts, "prod db"));
        Assert.Same(hosts[1], LaunchArguments.FindHost(hosts, "deploy@web.example.com:2222"));
        Assert.Same(hosts[1], LaunchArguments.FindHost(hosts, "WEB.example.com:2222"));
        Assert.Same(hosts[0], LaunchArguments.FindHost(hosts, "10.0.0.5"));
        Assert.Null(LaunchArguments.FindHost(hosts, "root@web.example.com:2222"));
        Assert.Null(LaunchArguments.FindHost(hosts, "web.example.com"));
    }
}
