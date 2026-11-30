using Xunit;

namespace ContainerManager.Core.Tests;

/// <summary>Behaviour specific to the Windows port: process handling, pipes, ACLs, settings.</summary>
public class WindowsTests
{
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
            new Rule("^pull$", Stderr: "failed: password=hunter2\nsomething else\n", Exit: 1));
        var down = await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("docker", ["ps"]));
        Assert.Contains("non raggiungibile", down.Message);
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
            var script = Path.Combine(dir, "docker.cmd");
            File.WriteAllText(script, "@echo off");
            ToolSettings.SetExecutable("docker", script);
            Assert.Throws<Failure>(() => Cli.Executable("docker"));
            ToolSettings.SetExecutable("docker", "docker.exe");
            Assert.Throws<Failure>(() => Cli.Executable("docker"));
            Assert.Throws<Failure>(() => Cli.Executable(@"C:\elsewhere\tar.exe"));
            Assert.Equal(Cli.Tar, Cli.Executable(Cli.Tar));
        }
        finally
        {
            ToolSettings.SetExecutable("docker", null);
            SecureTemp.Remove(dir);
        }
    }

    [Fact]
    public void TemporaryDirectoriesArePrivate()
    {
        var dir = SecureTemp.CreateDirectory("cm-tests-");
        try
        {
            var file = Path.Combine(dir, "env");
            File.WriteAllText(file, "A=B");
            Assert.True(SecureTemp.IsPrivate(dir));
            Assert.True(SecureTemp.IsPrivate(file));
        }
        finally
        {
            SecureTemp.Remove(dir);
        }
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void LocalPipeEndpoints()
    {
        Assert.Equal("dockerDesktopLinuxEngine", Backend.LocalPipe("npipe:////./pipe/dockerDesktopLinuxEngine"));
        Assert.Equal("docker_engine", Backend.LocalPipe("npipe:////./pipe/docker_engine"));
        Assert.Null(Backend.LocalPipe("npipe:////server/pipe/docker_engine"));
        Assert.Null(Backend.LocalPipe("tcp://10.0.0.5:2376"));
        Assert.Null(Backend.LocalPipe("unix:///var/run/docker.sock"));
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
    public async Task DockerEditorRequiresAStoppedContainerOnTheLocalPipe()
    {
        var id = string.Concat(Enumerable.Repeat("d4", 32));
        var item = new Resource(new ResourceId(new Scope(Engine.Docker, "lab"), "container", id), "web", "exited", "nginx");
        using (new FakeEngine("docker", DockerInspect(id, "exited", "npipe:////./pipe/dockerDesktopLinuxEngine")))
        {
            var ready = await Backend.ConfigurationAsync(item);
            Assert.Null(ready.Limitation);
            Assert.Equal("dockerDesktopLinuxEngine", ready.Pipe);
            Assert.Equal("nginx", ready.Image);
        }
        using (new FakeEngine("docker", DockerInspect(id, "running", "npipe:////./pipe/dockerDesktopLinuxEngine")))
            Assert.Contains("Ferma il container", (await Backend.ConfigurationAsync(item)).Limitation);
        using (new FakeEngine("docker", DockerInspect(id, "exited", "tcp://10.0.0.5:2376")))
            Assert.Contains("named pipe", (await Backend.ConfigurationAsync(item)).Limitation);
        using (new FakeEngine("docker", DockerInspect(id, "exited", "npipe:////./pipe/docker_engine", """{"com.docker.compose.project":"x"}""")))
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
