using System.Net;
using Sshelfy.Core.Import;

namespace Sshelfy.Core.Tests;

public sealed class HostImportSourcesTests
{
    [Fact]
    public void Reads_an_ini_inventory_with_group_vars_and_ranges()
    {
        const string ini = """
            # production
            [web]
            web[01:03].example.com ansible_user=deploy
            lb ansible_host=10.0.0.5 ansible_port=2222 ; load balancer

            [db]
            db1 ansible_host=10.0.1.10

            [db:vars]
            ansible_user=postgres
            ansible_ssh_private_key_file=~/.ssh/db_ed25519

            [servers:children]
            web
            db

            [servers:vars]
            ansible_user=admin

            [local]
            localhost ansible_connection=local
            """;

        var result = AnsibleInventory.Parse(ini, "/home/me");

        Assert.Equal(["web01.example.com", "web02.example.com", "web03.example.com", "lb", "db1"], result.Hosts.Select(h => h.Alias));
        Assert.Equal("deploy", result.Hosts[0].User);
        Assert.Equal("web01.example.com", result.Hosts[0].HostName);
        var lb = result.Hosts[3];
        Assert.Equal(("10.0.0.5", 2222, "admin"), (lb.HostName, lb.Port, lb.User));
        var db = result.Hosts[4];
        Assert.Equal("postgres", db.User);
        Assert.Equal(Path.Combine("/home/me", ".ssh/db_ed25519"), Assert.Single(db.IdentityFiles));
    }

    [Fact]
    public void Reads_a_yaml_inventory()
    {
        const string yaml = """
            ---
            all:
              vars:
                ansible_user: ops
              children:
                web:
                  hosts:
                    web1:
                      ansible_host: 192.0.2.10
                    web2:
                      ansible_host: "192.0.2.11"
                      ansible_port: 2200
                db:
                  hosts:
                    db1:
                  vars:
                    ansible_user: 'dba'
            """;

        var result = AnsibleInventory.Parse(yaml);

        Assert.Equal(["web1", "web2", "db1"], result.Hosts.Select(h => h.Alias));
        Assert.Equal(("192.0.2.10", 22, "ops"), (result.Hosts[0].HostName, result.Hosts[0].Port, result.Hosts[0].User));
        Assert.Equal(("192.0.2.11", 2200), (result.Hosts[1].HostName, result.Hosts[1].Port));
        Assert.Equal(("db1", "dba"), (result.Hosts[2].HostName, result.Hosts[2].User));
    }

    [Fact]
    public void Reads_ports_in_host_names_and_inline_yaml_maps()
    {
        var ini = AnsibleInventory.Parse("[web]\nweb1.example.com:5309\nweb[2:3].example.com:2222 ansible_user=ops\n");
        Assert.Equal([("web1.example.com", 5309), ("web2.example.com", 2222), ("web3.example.com", 2222)], ini.Hosts.Select(h => (h.HostName, h.Port)));

        const string yaml = """
            all:
              vars: {ansible_user: ops}
              hosts:
                web1: {ansible_host: 10.0.0.5, ansible_user: "deploy", ansible_port: 2200}
                web2: { ansible_host: '10.0.0.6' }
                broken: {ansible_host: 10.0.0.7
            """;
        var result = AnsibleInventory.Parse(yaml);
        Assert.Equal(("10.0.0.5", 2200, "deploy"), (result.Hosts[0].HostName, result.Hosts[0].Port, result.Hosts[0].User));
        Assert.Equal(("10.0.0.6", 22, "ops"), (result.Hosts[1].HostName, result.Hosts[1].Port, result.Hosts[1].User));
        Assert.StartsWith("broken:", Assert.Single(result.Warnings));
    }

    [Fact]
    public void Skips_templated_hosts_with_a_warning()
    {
        var result = AnsibleInventory.Parse("app ansible_host={{ lookup('env','APP') }}\n");

        Assert.Empty(result.Hosts);
        Assert.Contains(result.Warnings, w => w.Contains("Jinja", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetches_hetzner_servers_across_pages()
    {
        var handler = new Pages(
            """{"servers":[{"name":"web-1","public_net":{"ipv4":{"ip":"203.0.113.5"},"ipv6":null}}],"meta":{"pagination":{"next_page":2}}}""",
            """{"servers":[{"name":"v6-only","public_net":{"ipv4":null,"ipv6":{"ip":"2001:db8:1::/64"}}},{"name":"none","public_net":{},"private_net":[]}],"meta":{"pagination":{"next_page":null}}}""");

        var result = await CloudInventory.FetchAsync(CloudProvider.Hetzner, "secret", new HttpClient(handler));

        Assert.Equal([("web-1", "203.0.113.5"), ("v6-only", "2001:db8:1::1")], result.Hosts.Select(h => (h.Alias, h.HostName)));
        Assert.All(result.Hosts, h => Assert.Equal("root", h.User));
        Assert.Single(result.Warnings);
        Assert.Equal(["page=1", "page=2"], handler.Requests.Select(u => u.Query.Split('&').Last()));
        Assert.All(handler.Auth, a => Assert.Equal("Bearer secret", a));
    }

    [Fact]
    public async Task Fetches_digitalocean_droplets_preferring_public_ip()
    {
        var handler = new Pages("""{"droplets":[{"name":"api","networks":{"v4":[{"ip_address":"10.1.0.2","type":"private"},{"ip_address":"198.51.100.7","type":"public"}]}}],"links":{}}""");

        var result = await CloudInventory.FetchAsync(CloudProvider.DigitalOcean, "t", new HttpClient(handler));

        Assert.Equal("198.51.100.7", Assert.Single(result.Hosts).HostName);
    }

    [Fact]
    public async Task A_rejected_token_is_reported()
    {
        var handler = new Pages { Status = HttpStatusCode.Unauthorized };

        var ex = await Assert.ThrowsAsync<CloudInventoryException>(() => CloudInventory.FetchAsync(CloudProvider.Hetzner, "bad", new HttpClient(handler)));

        Assert.Equal("Hetzner Cloud rejected the token.", ex.Message);
    }

    private sealed class Pages(params string[] bodies) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public List<Uri> Requests { get; } = [];

        public List<string> Auth { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Auth.Add(request.Headers.Authorization!.ToString());
            var body = bodies.Length == 0 ? "{}" : bodies[Math.Min(Requests.Count - 1, bodies.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body) });
        }
    }
}
