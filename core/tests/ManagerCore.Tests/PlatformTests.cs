using Xunit;

namespace ContainerManager.Core.Tests;

/// <summary>Behaviour that differs between Windows and Linux: processes, endpoints, permissions, settings.</summary>
public class PlatformTests
{
    private static string LocalEngine => OperatingSystem.IsWindows() ? "npipe:////./pipe/dockerDesktopLinuxEngine" : "unix:///var/run/docker.sock";
    private static string LocalAddress => OperatingSystem.IsWindows() ? "dockerDesktopLinuxEngine" : "/var/run/docker.sock";

    [Fact]
    public async Task TimeoutAndCancellationKillTheProcess()
    {
        using var docker = new FakeEngine("docker", new Rule("^slow$", Stdout: "started\n", SleepMs: 20_000));
        var timedOut = await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["slow"], TimeSpan.FromSeconds(1)));
        Assert.Contains("Tempo scaduto", timedOut.Message);

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var started = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Cli.RunAsync("docker", ["slow"], Timeout.InfiniteTimeSpan, stream: _ => { }, cancellation: cancel.Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ErrorsAreClassifiedAndRedacted()
    {
        using var docker = new FakeEngine("docker",
            new Rule("^ps$", Stderr: "error during connect: open //./pipe/dockerDesktopLinuxEngine: The system cannot find the file specified.\n", Exit: 1),
            new Rule("^info$", Stderr: "Cannot connect to the Docker daemon at unix:///var/run/docker.sock. Is the docker daemon running?\n", Exit: 1),
            new Rule("^images$", Stderr: "permission denied while trying to connect to the Docker daemon socket at unix:///var/run/docker.sock\n", Exit: 1),
            new Rule("^pull$", Stderr: "failed: password=hunter2\nsomething else\n", Exit: 1));
        Assert.Contains("non raggiungibile", (await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["ps"]))).Message);
        Assert.Contains("non raggiungibile", (await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["info"]))).Message);
        Assert.Contains("Accesso negato", (await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["images"]))).Message);
        var other = await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["pull"]));
        Assert.DoesNotContain("hunter2", other.Message);
        Assert.Contains("[riga riservata]", other.Message);
    }

    [Fact]
    public void OnlyExecutablesAreAccepted()
    {
        var dir = SecureTemp.CreateDirectory("cm-tests-");
        try
        {
            // Windows: a script would be run by cmd.exe. Unix: a file without the execute bit.
            var script = Path.Combine(dir, OperatingSystem.IsWindows() ? "docker.cmd" : "docker");
            File.WriteAllText(script, "x");
            ToolSettings.SetExecutable("docker", script);
            Assert.Throws<Failure>(() => Cli.Executable("docker"));
            ToolSettings.SetExecutable("docker", "docker");
            Assert.Throws<Failure>(() => Cli.Executable("docker"));
            Assert.Throws<Failure>(() => Cli.Executable(Path.Combine(dir, "tar")));
            Assert.Equal(Cli.Tar, Cli.Executable(Cli.Tar));
        }
        finally
        {
            ToolSettings.SetExecutable("docker", null);
            SecureTemp.Remove(dir);
        }
    }

    [Fact]
    public async Task TemporaryDirectoriesArePrivate()
    {
        var dir = SecureTemp.CreateDirectory("cm-tests-");
        try
        {
            var file = Path.Combine(dir, "env");
            await SecureTemp.WriteFileAsync(file, "A=B", CancellationToken.None);
            Assert.True(SecureTemp.IsPrivate(dir));
            Assert.True(SecureTemp.IsPrivate(file));
            await Assert.ThrowsAsync<IOException>(() => SecureTemp.WriteFileAsync(file, "again", CancellationToken.None));
        }
        finally
        {
            SecureTemp.Remove(dir);
        }
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void LocalEndpoints()
    {
        Assert.Equal(LocalAddress, Backend.LocalEndpoint(LocalEngine));
        Assert.Null(Backend.LocalEndpoint("tcp://10.0.0.5:2376"));
        Assert.Null(Backend.LocalEndpoint("ssh://user@host"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("docker_engine", Backend.LocalEndpoint("npipe:////./pipe/docker_engine"));
            Assert.Null(Backend.LocalEndpoint("npipe:////server/pipe/docker_engine"));
            Assert.Null(Backend.LocalEndpoint("unix:///var/run/docker.sock"));
        }
        else
        {
            Assert.Equal("/run/user/1000/docker.sock", Backend.LocalEndpoint("unix:///run/user/1000/docker.sock"));
            Assert.Null(Backend.LocalEndpoint("unix://relative.sock"));
            Assert.Null(Backend.LocalEndpoint("unix:///run/../etc/x.sock"));
            Assert.Null(Backend.LocalEndpoint("npipe:////./pipe/docker_engine"));
        }
    }

    [Fact]
    public void PodmanConnectionOptions()
    {
        Assert.Equal(new[] { "--connection", "machine" }, new Scope(Engine.Podman, "machine").EngineArgs);
        Assert.Empty(new Scope(Engine.Podman, Scope.LocalPodman).EngineArgs);
    }

    private static Rule[] DockerInspect(string id, string status, string endpoint, string labels = "{}") =>
    [
        new($"^--context lab inspect --type container {id}$", Stdout: $$$"""
            [{"Id":"{{{id}}}","Name":"/web","Config":{"Env":["A=1"],"Image":"nginx","Labels":{{{labels}}}},
              "HostConfig":{"PortBindings":{},"NetworkMode":"bridge","RestartPolicy":{"Name":"no"}},
              "NetworkSettings":{"Networks":{"bridge":{} } },"Mounts":[],"State":{"Status":"{{{status}}}","Running":false} }]
            """),
        new("^context inspect lab ", Stdout: endpoint + "\n"),
    ];

    [Fact]
    public async Task DockerEditorRequiresAStoppedContainerOnTheLocalEndpoint()
    {
        var id = string.Concat(Enumerable.Repeat("d4", 32));
        var item = new Resource(new ResourceId(new Scope(Engine.Docker, "lab"), "container", id), "web", "exited", "nginx");
        using (new FakeEngine("docker", DockerInspect(id, "exited", LocalEngine)))
        {
            var ready = await Backend.ConfigurationAsync(item);
            Assert.Null(ready.Limitation);
            Assert.Equal(LocalAddress, ready.Endpoint);
            Assert.Equal("nginx", ready.Image);
        }
        using (new FakeEngine("docker", DockerInspect(id, "running", LocalEngine)))
            Assert.Contains("Ferma il container", (await Backend.ConfigurationAsync(item)).Limitation);
        using (new FakeEngine("docker", DockerInspect(id, "exited", "tcp://10.0.0.5:2376")))
            Assert.Contains("endpoint locale", (await Backend.ConfigurationAsync(item)).Limitation);
        using (new FakeEngine("docker", DockerInspect(id, "exited", LocalEngine, """{"com.docker.compose.project":"x"}""")))
            Assert.Contains("Compose", (await Backend.ConfigurationAsync(item)).Limitation);
    }

    [Fact]
    public async Task RestoreRefusesARunningHolder()
    {
        var id = string.Concat(Enumerable.Repeat("e5", 32));
        var backup = new Resource(new ResourceId(new Scope(Engine.Docker, "lab"), "container", id), "web.cm-backup-0123abcd", "exited", "nginx");
        using var docker = new FakeEngine("docker",
            new Rule($"^--context lab inspect --type container {id}$", Stdout: $$$"""[{"Id":"{{{id}}}","Name":"/web.cm-backup-0123abcd","State":{"Running":false}}]"""),
            new Rule("^--context lab ps -a --no-trunc --filter name=\\^/web\\$ ", Stdout: "f00 running\n"));
        var error = await Assert.ThrowsAsync<Failure>(() => Backend.RestoreBackupAsync(backup));
        Assert.Contains("Ferma «web»", error.Message);
        Assert.DoesNotContain(docker.Calls, c => c.Contains(" rename "));
    }
}
