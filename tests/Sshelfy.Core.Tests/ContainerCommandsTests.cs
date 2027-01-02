using Sshelfy.Core.Containers;

namespace Sshelfy.Core.Tests;

public sealed class ContainerCommandsTests
{
    [Fact]
    public void Parses_docker_output_running_first()
    {
        const string output = """
            {"Command":"\"nginx\"","ID":"aaa","Image":"nginx:1.27","Names":"web","Ports":"0.0.0.0:80->80/tcp","State":"running","Status":"Up 3 days"}
            {"Command":"\"sh\"","ID":"bbb","Image":"alpine","Names":"batch","Ports":"","State":"exited","Status":"Exited (0) 2 hours ago"}
            {"ID":"ccc","Image":"postgres:16","Names":"db","Ports":"5432/tcp","State":"running","Status":"Up 3 days (healthy)"}
            not json
            """;

        var list = ContainerCommands.ParseList(output);

        Assert.Equal(["db", "web", "batch"], list.Select(c => c.Name));
        Assert.True(list[0].IsRunning);
        Assert.Equal("nginx:1.27", list[1].Image);
        Assert.Equal("0.0.0.0:80->80/tcp", list[1].Ports);
        Assert.False(list[2].IsRunning);
    }

    [Fact]
    public void Parses_podman_output()
    {
        const string output = """{"Id":"ddd","Image":"docker.io/library/redis:7","Names":["cache"],"Ports":[{"host_ip":"","container_port":6379,"host_port":6379}],"State":"running","Status":"Up 5 minutes"}""";

        var c = Assert.Single(ContainerCommands.ParseList(output));

        Assert.Equal("cache", c.Name);
        Assert.Equal("ddd", c.Id);
        Assert.Equal("6379->6379", c.Ports);
    }

    [Fact]
    public void Log_times_are_short_and_local()
    {
        var now = new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.FromHours(1));

        var log = ContainerCommands.ShortenTimes("2026-12-30T23:45:13.123456789Z started\n2026-12-29T10:00:00Z old\nno time", now);

        Assert.Equal("\e[36m00:45:13\e[39m started\n\e[36m2026-12-29 11:00:00\e[39m old\nno time", log);
    }

    [Fact]
    public void Container_names_are_quoted()
    {
        Assert.Equal("docker restart 'we'\\''b'", ContainerCommands.Run("docker", ContainerAction.Restart, "we'b"));
        Assert.Equal("podman logs --tail 200 --timestamps 'db' 2>&1", ContainerCommands.Logs("podman", "db", 200));
        Assert.Equal("docker logs --tail 1 --timestamps 'db' 2>&1", ContainerCommands.Logs("evil; rm", "db", 0));
    }

    [Fact]
    public void Recognises_a_socket_permission_error()
    {
        Assert.True(ContainerCommands.IsPermissionProblem(
            "permission denied while trying to connect to the Docker daemon socket at unix:///var/run/docker.sock"));
        Assert.False(ContainerCommands.IsPermissionProblem("No such container: web"));
    }
}
