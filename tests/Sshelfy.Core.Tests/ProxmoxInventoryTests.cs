using Sshelfy.Core.Import;
using Sshelfy.Core.Ssh;

namespace Sshelfy.Core.Tests;

public sealed class ProxmoxInventoryTests
{
    private const string Resources = """
        [
          {"id":"lxc/101","type":"lxc","vmid":101,"name":"web","node":"pve1","status":"running","template":0},
          {"id":"qemu/102","type":"qemu","vmid":102,"name":"db","node":"pve2","status":"running"},
          {"id":"qemu/103","type":"qemu","vmid":103,"name":"cloud","node":"pve1","status":"stopped"},
          {"id":"lxc/104","type":"lxc","vmid":104,"name":"dhcp-box","node":"pve1","status":"stopped"},
          {"id":"qemu/9000","type":"qemu","vmid":9000,"name":"debian-template","node":"pve1","status":"stopped","template":1},
          {"id":"qemu/105","type":"qemu","vmid":105,"name":"no-agent","node":"pve1","status":"running"},
          {"id":"lxc/106","type":"lxc","vmid":106,"name":"evil","node":"pve1; rm -rf /","status":"running"},
          {"id":"storage/pve1/local","type":"storage","node":"pve1"}
        ]
        """;

    /// <summary>A node that answers like pvesh, so the whole exchange can be checked without Proxmox.</summary>
    private static Func<string, CancellationToken, Task<SshCommandResult>> FakeNode(List<string> commands) => (command, _) =>
    {
        commands.Add(command);
        if (command == ProxmoxInventory.ListCommand)
            return Task.FromResult(new SshCommandResult(0, Resources, string.Empty));

        var answers = new Dictionary<string, string>
        {
            ["/nodes/pve1/lxc/101/interfaces"] = """[{"name":"lo","inet":"127.0.0.1/8"},{"name":"docker0","inet":"172.17.0.1/16"},{"name":"eth0","inet":"10.0.0.5/24","inet6":"fe80::1/64"}]""",
            ["/nodes/pve1/lxc/101/config"] = """{"hostname":"web","net0":"name=eth0,bridge=vmbr0,ip=dhcp"}""",
            ["/nodes/pve2/qemu/102/agent/network-get-interfaces"] = """{"result":[{"name":"lo","ip-addresses":[{"ip-address":"127.0.0.1"}]},{"name":"ens18","ip-addresses":[{"ip-address":"fe80::2"},{"ip-address":"192.168.1.20"}]}]}""",
            ["/nodes/pve2/qemu/102/config"] = """{"name":"db","agent":"1"}""",
            ["/nodes/pve1/qemu/103/config"] = """{"name":"cloud","ciuser":"debian","ipconfig0":"ip=10.0.0.7/24,gw=10.0.0.1"}""",
            ["/nodes/pve1/lxc/104/config"] = """{"hostname":"dhcp-box","net0":"name=eth0,bridge=vmbr0,ip=dhcp"}""",
            ["/nodes/pve1/qemu/105/config"] = """{"name":"no-agent"}""",
        };

        // The details script: answer each "pvesh get PATH" in the order the script prints them.
        var paths = System.Text.RegularExpressions.Regex.Matches(command, @"\$P get (\S+) --output-format json >""\$d/(\d+)""")
            .Select(m => m.Groups[1].Value).ToList();
        var output = string.Concat(paths.Select((path, i) => $"\n@@ {i}\n{answers.GetValueOrDefault(path, string.Empty)}\n"));
        return Task.FromResult(new SshCommandResult(0, output, string.Empty));
    };

    [Fact]
    public async Task Lists_guests_with_live_or_static_addresses()
    {
        var commands = new List<string>();
        var result = await ProxmoxInventory.FetchAsync(FakeNode(commands));

        Assert.Equal(2, commands.Count); // the list, then every detail in one go
        Assert.Collection(result.Hosts,
            h => Assert.Equal(("web", "10.0.0.5", "root"), (h.Alias, h.HostName, h.User)),
            h => Assert.Equal(("db", "192.168.1.20", (string?)null), (h.Alias, h.HostName, h.User)),
            h => Assert.Equal(("cloud", "10.0.0.7", "debian"), (h.Alias, h.HostName, h.User)));
        Assert.All(result.Hosts, h => Assert.Equal(22, h.Port));

        Assert.Contains(result.Warnings, w => w.StartsWith("dhcp-box (104): stopped", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("no-agent (105):", StringComparison.Ordinal) && w.Contains("guest agent", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("evil (106): unexpected node name", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Hosts, h => h.Alias == "debian-template");
        Assert.DoesNotContain("pve1; rm", commands[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_without_pvesh_or_root_gets_a_clear_message()
    {
        var notProxmox = await Assert.ThrowsAsync<CloudInventoryException>(() => ProxmoxInventory.FetchAsync(
            (_, _) => Task.FromResult(new SshCommandResult(ProxmoxInventory.NotProxmox, string.Empty, string.Empty))));
        Assert.Contains("not a Proxmox VE node", notProxmox.Message, StringComparison.Ordinal);

        var noRoot = await Assert.ThrowsAsync<CloudInventoryException>(() => ProxmoxInventory.FetchAsync(
            (_, _) => Task.FromResult(new SshCommandResult(1, string.Empty, "sudo: a password is required\n"))));
        Assert.Contains("needs root", noRoot.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Details_run_a_few_at_a_time_and_come_back_by_index()
    {
        var guests = Enumerable.Range(1, 10).Select(i => new ProxmoxGuest(100 + i, $"ct{i}", "pve1", true, IsRunning: true)).ToList();
        var requests = ProxmoxInventory.DetailRequests(guests);
        Assert.Equal(20, requests.Count);

        var script = ProxmoxInventory.DetailsCommand(requests);
        Assert.Equal(20 / 8 + 1, script.Split("wait;").Length - 1);

        var details = ProxmoxInventory.ParseDetails("noise\n@@ 0\n[{\"name\":\"eth0\"}]\n\n@@ 1\n\n@@ 3\n{\"a\":1}\n", requests);
        Assert.Equal(2, details.Count);
        Assert.Equal("[{\"name\":\"eth0\"}]", details[(101, ProxmoxInventory.DetailKind.Network)]);
        Assert.Equal("{\"a\":1}", details[(102, ProxmoxInventory.DetailKind.Config)]);
    }

    [Theory]
    [InlineData("192.168.1.10", "192.168.1.20,192.168.1.30", false)] // one home network: connect directly
    [InlineData("192.168.1.10", "192.168.1.20,10.10.10.5", true)]    // a guest on the node's private bridge
    [InlineData("127.0.0.1", "172.30.0.101", true)]                  // a forwarded port: only the node reaches them
    [InlineData("203.0.113.7", "10.0.0.5", true)]                   // a rented server with guests behind it
    [InlineData("2001:db8:1::10", "2001:db8:1::20", false)]
    [InlineData("2001:db8:1::10", "192.168.1.20", true)]
    [InlineData("", "192.168.1.20", true)]                          // the node's name did not resolve
    public void Guests_outside_the_nodes_network_go_through_it(string node, string guests, bool expected)
    {
        var nodeAddresses = node.Length == 0 ? [] : new[] { System.Net.IPAddress.Parse(node) };
        Assert.Equal(expected, ProxmoxInventory.GuestsNeedNode(nodeAddresses, guests.Split(',')));
    }

    [Fact]
    public void Same_names_get_their_id_and_ipv6_is_the_fallback()
    {
        var guests = new List<ProxmoxGuest> { new(201, "app", "pve1", true, true), new(202, "app", "pve2", true, true) };
        var details = new Dictionary<(int, ProxmoxInventory.DetailKind), string>
        {
            [(201, ProxmoxInventory.DetailKind.Network)] = """[{"name":"eth0","inet6":"2001:db8::5/64"}]""",
            [(202, ProxmoxInventory.DetailKind.Config)] = """{"net0":"name=eth0,ip=203.0.113.9/24"}""",
        };

        var hosts = ProxmoxInventory.BuildHosts(guests, details, []);

        Assert.Equal(["app-201", "app-202"], hosts.Select(h => h.Alias));
        Assert.Equal(["2001:db8::5", "203.0.113.9"], hosts.Select(h => h.HostName));
    }
}
