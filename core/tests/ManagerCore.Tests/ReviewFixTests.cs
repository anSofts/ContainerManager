using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Xunit;

namespace ContainerManager.Core.Tests;

/// <summary>Regression tests for the findings of native/docs/review-1.md, carried over to Windows.</summary>
public class ReviewFixTests
{
    // R2: Docker reports unset lists as null; the copy must not be rejected for that.
    [Fact]
    public void NormalizedComparisonIgnoresNullVersusEmpty()
    {
        var expected = JsonNode.Parse("""{"Binds":["data:/data"],"Mounts":[],"Links":null,"Dns":[]}""")!.AsObject();
        var actual = JsonNode.Parse("""{"Binds":["data:/data"],"Mounts":null,"CapAdd":null}""")!.AsObject();
        Assert.Empty(Backend.DifferingFields(expected, actual, "HostConfig"));
    }

    [Fact]
    public void NormalizedComparisonStillDetectsRealChanges()
    {
        var expected = JsonNode.Parse("""{"Binds":["data:/data"],"Privileged":false,"PortBindings":{"80/tcp":[{"HostPort":"8080"}]}}""")!.AsObject();
        var actual = JsonNode.Parse("""{"Binds":["data:/data:rw"],"Privileged":true,"PortBindings":{"80/tcp":[{"HostPort":"8080"}]}}""")!.AsObject();
        Assert.Equal(new[] { "HostConfig.Binds", "HostConfig.Privileged" }, Backend.DifferingFields(expected, actual, "HostConfig"));
    }

    // R3: backups are recognisable and keep the original name.
    [Fact]
    public void BackupNamesRoundTrip()
    {
        var name = Backend.BackupName("web.db_1", "306b5d54-aaaa-bbbb");
        Assert.Equal("web.db_1.cm-backup-306b5d54", name);
        Assert.Equal("web.db_1", Backend.BackupOriginal(name));
        Assert.Null(Backend.BackupOriginal("web"));
        Assert.Null(Backend.BackupOriginal(".cm-backup-306b5d54"));
        Assert.Null(Backend.BackupOriginal("web.cm-backup-XYZ"));
    }

    // R4: a port already bound on this PC is detected before any change, including a
    // wildcard listener, which Windows would let a specific bind ignore.
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    public void HostPortCheckSeesListeners(string address)
    {
        var listener = new TcpListener(IPAddress.Parse(address), 0);
        listener.Start();
        var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.False(Backend.HostPortAvailable(port));
        listener.Stop();
        Assert.True(Backend.HostPortAvailable(port));
    }

    // R1: the bounded buffer drops whole lines and reports changes cheaply.
    [Fact]
    public void LogBufferTrimsAtLineBoundaryAndVersions()
    {
        var buffer = new LogBuffer(100);
        var (v0, _) = buffer.Versioned();
        for (var i = 0; i < 30; i++) buffer.Append($"riga {i}\n");
        var (v1, text) = buffer.Versioned();
        Assert.NotEqual(v0, v1);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= 100);
        Assert.StartsWith("riga ", text);
        Assert.EndsWith("riga 29\n", text);
    }

    [Fact]
    public void LogDeltaAppendsAndDropsPrefix()
    {
        Assert.Equal("a\n", LogDelta.Between("", "a\n").Added);
        Assert.Equal((0, "c\n"), LogDelta.Between("a\nb\n", "a\nb\nc\n"));
        Assert.Equal((2, "d\n"), LogDelta.Between("a\nb\nc\n", "b\nc\nd\n"));
        // Repeated lines: the first match is not a valid overlap, a later one is.
        Assert.Equal((2, "z\n"), LogDelta.Between("x\nx\ny\n", "x\ny\nz\n"));
        Assert.Null(LogDelta.Between("a\n", "q\n").Dropped);
    }

    // R5, R7, R8 through a fake CLI.
    [Fact]
    public async Task CurrentContextAndStreamErrorClassification()
    {
        using var kubectl = new FakeEngine("kubectl",
            new Rule("^config current-context$", Stdout: "lab\r\n"),
            new Rule("follow", Stdout: "normal line\n", Stderr: "Unable to connect to the server: dial tcp: i/o timeout\n", Exit: 1));
        Assert.Equal("lab", await Backend.CurrentContextAsync(Engine.Kubernetes));
        var seen = new LogBuffer();
        var error = await Assert.ThrowsAsync<Failure>(() => Cli.RunAsync("kubectl", ["logs", "--follow"], TimeSpan.FromSeconds(10), stream: seen.Append));
        Assert.Contains("non raggiungibile", error.Message);
        Assert.Contains("normal line", seen.Snapshot());
        Assert.Equal("--request-timeout=15s", new Scope(Engine.Kubernetes, "lab", "dev").KubeRequest[^1]);
        Assert.DoesNotContain(new Scope(Engine.Kubernetes, "lab", "dev").KubeArgs, a => a.StartsWith("--request-timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PodmanDefaultConnectionIsTheCurrentContext()
    {
        using var podman = new FakeEngine("podman",
            new Rule("^system connection list --format \\{\\{\\.Name\\}\\} \\{\\{\\.Default\\}\\}$", Stdout: "machine false\nmachine-root true\n"));
        // On Linux the podman CLI uses the local service unless told otherwise.
        var expected = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? "machine-root" : Scope.LocalPodman;
        Assert.Equal(expected, await Backend.CurrentContextAsync(Engine.Podman));
    }
}
