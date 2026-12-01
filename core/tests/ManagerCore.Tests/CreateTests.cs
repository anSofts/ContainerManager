using Xunit;

namespace ContainerManager.Core.Tests;

public class CreateTests
{
    private static NewContainer Sample() => new()
    {
        Image = "nginx:alpine",
        Name = "web",
        Ports = [new() { Host = "8080", Container = "80" }],
        Variables = [new() { Name = "API_TOKEN", Value = "s3cret-value" }],
        Volumes = [new() { Source = "web-data", Target = "/data" }],
    };

    private static NewContainer With(Action<NewContainer> change)
    {
        var request = Sample();
        change(request);
        return request;
    }

    [Fact]
    public void Validation()
    {
        Sample().Validate();
        Assert.Throws<Failure>(() => With(r => r.Image = "-rm").Validate());
        Assert.Throws<Failure>(() => With(r => r.Image = "nginx latest").Validate());
        Assert.Throws<Failure>(() => With(r => r.Name = "bad name").Validate());
        Assert.Throws<Failure>(() => With(r => r.Ports[0].Host = "70000").Validate());
        Assert.Throws<Failure>(() => With(r => r.Ports.Add(r.Ports[0])).Validate());
        Assert.Throws<Failure>(() => With(r => r.Variables[0].Value = "two\nlines").Validate());
        Assert.Throws<Failure>(() => With(r => r.Volumes[0].Target = "/../etc").Validate());
        Assert.Throws<Failure>(() => With(r => r.Volumes[0].Source = Path.Combine(Path.GetTempPath(), "percorso-che-non-esiste")).Validate());
        // A path of the other family names nothing on this computer.
        Assert.Throws<Failure>(() => With(r => r.Volumes[0].Source = OperatingSystem.IsWindows() ? "/var/data" : @"C:\dati").Validate());
        With(r => r.Volumes[0].Source = Path.TrimEndingDirectorySeparator(Path.GetTempPath())).Validate();
        var empty = new NewContainer { Image = "alpine", Ports = [new()], Variables = [new()] };
        empty.Validate(); // blank rows are ignored
    }

    [Fact]
    public void DockerArgumentsKeepSecretsOffTheCommandLine()
    {
        var args = Sample().CreateArguments(Engine.Docker, @"C:\Temp\env");
        Assert.Equal(new[]
        {
            "create", "--name", "web", "--label", NewContainer.Label, "--publish", "127.0.0.1:8080:80/tcp",
            "--env-file", @"C:\Temp\env", "--mount", "type=volume,source=web-data,target=/data", "nginx:alpine",
        }, args);
        Assert.DoesNotContain("s3cret", string.Concat(args));
        var folder = OperatingSystem.IsWindows() ? @"C:\Users\dev\site" : "/home/dev/site";
        var bind = With(r => r.Volumes[0].Source = folder).CreateArguments(Engine.Docker, null);
        Assert.Contains($"type=bind,source={folder},target=/data", bind);
    }

    [Fact]
    public void PodmanArgumentsAndAllInterfaces()
    {
        var request = With(r => { r.LocalOnly = false; r.Volumes[0].ReadOnly = true; });
        var args = request.CreateArguments(Engine.Podman, @"C:\Temp\env");
        Assert.Contains("8080:80/tcp", args);
        Assert.Equal(new[] { "--volume", "web-data:/data:ro", "nginx:alpine" }, args.TakeLast(3));
        Assert.Equal("API_TOKEN=s3cret-value\n", request.EnvFile);
    }

    [Fact]
    public void CreatedIdParsing()
    {
        var id = string.Concat(Enumerable.Repeat("a1", 32));
        Assert.Equal(id, Backend.CreatedId($"Pulling…\r\nStatus: Downloaded\r\n{id}\r\n"));
        Assert.Equal(id, Backend.CreatedId($"{id}\nUnable to find image locally\n"));
        Assert.Null(Backend.CreatedId("Error: no space\n"));
        Assert.Null(Backend.CreatedId("Digest: sha256:" + id + "\n"));
    }

    [Fact]
    public async Task CreateFlowThroughFakeDocker()
    {
        var id = string.Concat(Enumerable.Repeat("b2", 32));
        using var docker = new FakeEngine("docker",
            new Rule(" ps -q --no-trunc$", Stdout: ""),
            new Rule("^--context lab create ", Stderr: "Unable to find image locally\n",
                Stdout: $"alpine: Pulling from library/nginx\nStatus: Downloaded newer image\n{id}\n"),
            new Rule($"^--context lab start {id}$", Stdout: id + "\n"));
        var request = Sample();
        request.Ports[0].Host = FreePort().ToString();
        var progress = new LogBuffer();
        var created = await Backend.CreateAsync(request, new Scope(Engine.Docker, "lab"), progress.Append);
        Assert.Equal(id, created);
        var calls = docker.Calls;
        Assert.Contains(calls, c => c.StartsWith("--context lab create --name web", StringComparison.Ordinal));
        // The env file exists only for the call, readable by the current user alone.
        Assert.Contains("envfile=API_TOKEN=s3cret-value private=True", calls);
        Assert.Contains($"--context lab start {id}", calls);
        Assert.DoesNotContain(calls.Where(c => c.StartsWith("--context", StringComparison.Ordinal)), c => c.Contains("s3cret"));
        Assert.Contains("Pulling from", progress.Snapshot());
        Assert.Contains("Fatto.", progress.Snapshot());
        var createLine = calls.First(c => c.StartsWith("--context lab create", StringComparison.Ordinal));
        var envPath = createLine.Split("--env-file ")[1].Split(' ')[0];
        Assert.False(File.Exists(envPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(envPath)));
    }

    [Fact]
    public async Task OccupiedPortIsRefusedBeforeCreating()
    {
        using var docker = new FakeEngine("docker", new Rule(" ps -q --no-trunc$", Stdout: ""));
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var request = Sample();
        request.Ports[0].Host = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString();
        var error = await Assert.ThrowsAsync<Failure>(() => Backend.CreateAsync(request, new Scope(Engine.Docker, "lab"), _ => { }));
        Assert.Contains("già in uso", error.Message);
        Assert.DoesNotContain(docker.Calls, c => c.Contains(" create "));
    }

    [Fact]
    public async Task KubernetesIsRefused()
    {
        var error = await Assert.ThrowsAsync<Failure>(() => Backend.CreateAsync(Sample(), new Scope(Engine.Kubernetes, "c", "n"), _ => { }));
        Assert.Contains("manifest", error.Message);
    }

    private static ushort FreePort()
    {
        for (var i = 0; i < 50; i++)
        {
            var port = (ushort)Random.Shared.Next(40000, 60000);
            if (Backend.HostPortAvailable(port)) return port;
        }
        throw new Failure("no free port");
    }
}
