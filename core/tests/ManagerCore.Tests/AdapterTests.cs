using System.Text;
using Xunit;

namespace ContainerManager.Core.Tests;

public class AdapterTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void ScopedKubernetesIdentityAndContainerPicker()
    {
        var scope = new Scope(Engine.Kubernetes, "lab", "dev");
        var data = Bytes("""
            {"items":[{"metadata":{"name":"sample","namespace":"dev","uid":"immutable"},"kind":"Pod",
              "spec":{"containers":[{"name":"one"},{"name":"two"}],"initContainers":[{"name":"init"}]},"status":{"phase":"Running"}}]}
            """);
        var item = Assert.Single(Backend.KubeRows(data, scope));
        Assert.Equal(new[] { "one", "two", "init" }, item.Containers);
        Assert.Equal("Running", item.State);
        Assert.NotEqual(item.Id, Backend.KubeRows(data, new Scope(Engine.Kubernetes, "other", "dev")).Single().Id);
        Assert.Throws<Failure>(() => Backend.KubeRows(data, new Scope(Engine.Kubernetes, "lab", "other")));
    }

    [Fact]
    public void DeploymentStateAndReplicas()
    {
        var data = Bytes("""
            {"items":[{"metadata":{"name":"api","namespace":"dev","uid":"u1"},"kind":"Deployment",
              "spec":{"replicas":3,"template":{"spec":{"containers":[{"name":"api","image":"api:2"}]}}},"status":{"readyReplicas":2}}]}
            """);
        var item = Assert.Single(Backend.KubeRows(data, new Scope(Engine.Kubernetes, "lab", "dev")));
        Assert.Equal(("deployment", "2/3 pronte", 3, "api:2"), (item.Id.Kind, item.State, item.Replicas, item.Image));
        Assert.Equal(2, item.Ready);
    }

    [Fact]
    public void DockerAndPodmanRows()
    {
        var docker = Backend.DockerRows(Bytes("{\"ID\":\"abc\",\"Names\":\"web\",\"State\":\"running\",\"Image\":\"nginx\"}\r\n"), new Scope(Engine.Docker, "lab"));
        Assert.Equal(("abc", "web", "running", "nginx"), (docker[0].Id.Uid, docker[0].Name, docker[0].State, docker[0].Image));
        Assert.Throws<Failure>(() => Backend.DockerRows(Bytes("{\"Names\":\"web\"}"), new Scope(Engine.Docker, "lab")));

        var podman = Backend.PodmanRows(Bytes("[{\"Id\":\"def\",\"Names\":[\"db\"],\"State\":\"exited\",\"Image\":\"postgres\"}]"), new Scope(Engine.Podman, "machine"));
        Assert.Equal(("def", "db", "exited"), (podman[0].Id.Uid, podman[0].Name, podman[0].State));
        Assert.Empty(Backend.PodmanRows(Bytes("null"), new Scope(Engine.Podman, "machine")));
        Assert.Empty(Backend.PodmanRows([], new Scope(Engine.Podman, "machine")));
        Assert.Throws<Failure>(() => Backend.PodmanRows(Bytes("[{}]"), new Scope(Engine.Podman, "machine")));
    }

    [Fact]
    public void ValidationAndBoundedLogs()
    {
        var change = new Change();
        Assert.Throws<Failure>(change.Validate);
        change.HostPort = "65536";
        change.ContainerPort = "80";
        Assert.Throws<Failure>(change.Validate);
        change.HostPort = "1234";
        change.Validate();
        change.Volume = "test";
        change.Destination = "/../shared";
        Assert.Throws<Failure>(change.Validate);
        var buffer = new LogBuffer();
        buffer.Append(new string('a', 100_000));
        Assert.Equal(65536, Encoding.UTF8.GetByteCount(buffer.Snapshot()));
    }

    [Fact]
    public async Task ManagedPodmanLifecycleThroughCli()
    {
        var id = string.Concat(Enumerable.Repeat("c3", 32));
        using var podman = new FakeEngine("podman",
            new Rule("^--connection lab ps -a --format json$", Stdout: $$"""[{"Id":"{{id}}","Names":["sample"],"State":"{state}","Image":"app"}]"""),
            new Rule($"^--connection lab start {id}$", SetState: "running"),
            new Rule($"^--connection lab stop {id}$", SetState: "exited"),
            new Rule($"^--connection lab restart {id}$", SetState: "running"),
            new Rule($"^--connection lab inspect --type container {id}$", Stdout: $$$"""
                [{"Id":"{{{id}}}","Name":"sample","Config":{"Env":["PASSWORD=fixture-value","HOME=/root"],"Image":"app","Labels":{}},
                  "HostConfig":{"PortBindings":{"80/tcp":[{"HostIp":"127.0.0.1","HostPort":"8080"}]}},
                  "Mounts":[{"Type":"volume","Name":"data","Destination":"/data","RW":true}],"State":{"Status":"{state}"}}]
                """),
            new Rule($"^--connection lab logs --tail 100 --follow {id}$", Stdout: "normal\nfixture-value\n"));
        podman.State = "exited";
        var scope = new Scope(Engine.Podman, "lab");
        var item = Assert.Single(await Backend.ListAsync(scope));
        Assert.Equal("exited", item.State);
        await Backend.ActAsync("start", item);
        var running = Assert.Single(await Backend.ListAsync(scope));
        Assert.Equal("running", running.State);
        await Backend.ActAsync("restart", running);

        var output = new LogBuffer();
        await Backend.LogsAsync(running, "", output.Append);
        Assert.Equal("normal\n[riga riservata]\n", output.Snapshot());

        var config = await Backend.ConfigurationAsync(running);
        Assert.Contains("Podman", config.Limitation);
        Assert.Equal(new[] { "127.0.0.1:8080 → 80/tcp" }, config.Ports);
        Assert.Equal(new[] { "HOME", "PASSWORD" }, config.Variables);
        Assert.Equal(new[] { "data → /data (rw)" }, config.Mounts);
        var change = new Change { Variable = "PASSWORD", Value = "new" };
        Assert.DoesNotContain("new", string.Concat(change.Differences(config)));
        var refused = await Assert.ThrowsAsync<Failure>(() => Backend.ApplyAsync(change, running, config));
        Assert.Contains("Podman", refused.Message);

        await Backend.ActAsync("stop", running);
        Assert.Equal("exited", Assert.Single(await Backend.ListAsync(scope)).State);
        await Assert.ThrowsAsync<Failure>(() => Backend.ActAsync("rm", running));
    }
}
