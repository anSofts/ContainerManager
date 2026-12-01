using Xunit;

namespace ContainerManager.Core.Tests;

public class ImportTests : IDisposable
{
    private readonly Workspace space = new();

    public void Dispose() => space.Dispose();

    private string ImageTree() => space.Write(new()
    {
        ["manifest.json"] = """[{"Config":"blobs/sha256/c","RepoTags":["demo:1"],"Layers":[]}]""",
        ["blobs/sha256/c"] = "{}",
        ["oci-layout"] = """{"imageLayoutVersion":"1.0.0"}""",
    }, "image");

    [Fact]
    public async Task RecognisesImageArchivesInEveryWrapper()
    {
        var tree = ImageTree();
        var plain = space.Archive(tree, "image.tar", "-cf");
        var gz = space.Archive(tree, "image.tar.gz", "-czf");
        var zip = space.Archive(tree, "image.zip", "--format", "zip", "-cf");
        foreach (var (path, format) in new[] { (plain, ArchiveFormat.Tar), (gz, ArchiveFormat.Gzip), (zip, ArchiveFormat.Zip) })
        {
            var plan = await Backend.AnalyzeImportAsync(path);
            Assert.Equal(ImportKind.Image, plan.Kind);
            Assert.Equal(format, plan.Format);
            Assert.Null(plan.Nested);
        }
        // A .tar.gz wrapped in a .zip, as often sent by mail.
        var wrapper = Path.Combine(space.Dir, "wrap");
        Directory.CreateDirectory(wrapper);
        File.Copy(gz, Path.Combine(wrapper, "image.tar.gz"));
        var nested = await Backend.AnalyzeImportAsync(space.Archive(wrapper, "bundle.zip", "--format", "zip", "-cf"));
        Assert.Equal(ImportKind.Image, nested.Kind);
        Assert.Equal("image.tar.gz", nested.Nested);
    }

    [Fact]
    public async Task RecognisesFileSystemsComposeAndRejectsOthers()
    {
        var rootfs = space.Write(new() { ["bin/sh"] = "x", ["etc/passwd"] = "root:x:0:0", ["usr/lib/x"] = "x", ["var/log/x"] = "" }, "rootfs");
        var fs = await Backend.AnalyzeImportAsync(space.Archive(rootfs, "export.tar.xz", "-cJf"));
        Assert.Equal((ImportKind.Filesystem, ArchiveFormat.Xz), (fs.Kind, fs.Format));

        var project = space.Write(new() { ["compose.yaml"] = "services: {}", ["app/Dockerfile"] = "FROM alpine" }, "project");
        Assert.Equal(ImportKind.Compose, (await Backend.AnalyzeImportAsync(space.Archive(project, "project.zip", "--format", "zip", "-cf"))).Kind);
        var yaml = Path.Combine(space.Dir, "docker-compose.yml");
        File.WriteAllText(yaml, "services: {}");
        Assert.Equal(ImportKind.Compose, (await Backend.AnalyzeImportAsync(yaml)).Kind);

        var text = Path.Combine(space.Dir, "note.txt");
        File.WriteAllText(text, "hello");
        await Assert.ThrowsAsync<Failure>(() => Backend.AnalyzeImportAsync(text));
        var other = space.Write(new() { ["README.md"] = "x", ["src/main.c"] = "x" }, "other");
        await Assert.ThrowsAsync<Failure>(() => Backend.AnalyzeImportAsync(space.Archive(other, "other.tar", "-cf")));
        await Assert.ThrowsAsync<Failure>(() => Backend.AnalyzeImportAsync(Path.Combine(space.Dir, "missing.tar")));
    }

    [Fact]
    public async Task ListingsPastTheLimitAreEnoughToClassify()
    {
        // tar may print a small listing in one read, before it can be stopped: the
        // contract is only that passing the limit is not an error.
        var files = Enumerable.Range(0, 60).ToDictionary(i => $"bin/f{i}", _ => "x");
        files["etc/hosts"] = "x";
        files["usr/x"] = "x";
        var root = space.Write(files, "big");
        var entries = await Backend.ListEntriesAsync(space.Archive(root, "big.tar", "-cf"), limit: 10);
        Assert.True(entries.Count > 10);
        Assert.Equal(ImportKind.Filesystem, Backend.Classify(entries));
    }

    [Fact]
    public void Helpers()
    {
        Assert.Equal("cm-import/my-app:latest", Backend.SuggestedReference(Path.Combine(space.Dir, "My App.tar.gz")));
        Assert.Equal("cm-import/immagine:latest", Backend.SuggestedReference(Path.Combine(space.Dir, ".zip")));
        Assert.Equal("demo:1", Backend.LoadedReference("abc: Loading layer\nLoaded image: demo:1\n"));
        Assert.Equal("sha256:0123", Backend.LoadedReference("Loaded image ID: sha256:0123\n"));
        Assert.Equal("localhost/demo:1", Backend.LoadedReference("Loaded image(s): localhost/demo:1\n"));
        Assert.Null(Backend.LoadedReference("nothing here"));
        Assert.Equal(new[] { "/bin/sh", "-c", "sleep infinity", "it's" }, NewContainer.Arguments("""/bin/sh -c "sleep infinity" it\'s"""));
        Assert.Empty(NewContainer.Arguments("  "));
        Assert.Throws<Failure>(() => NewContainer.Arguments("echo \"open"));
        var request = new NewContainer { Image = "cm-import/app:latest", Command = "/bin/sh -c 'sleep 5'" };
        Assert.Equal(new[] { "cm-import/app:latest", "/bin/sh", "-c", "sleep 5" }, request.CreateArguments(Engine.Docker, null).TakeLast(4));
    }

    private static Rule[] Loader(string reply) =>
    [
        new(" load --input ", Stdout: "Loading layer done\n" + reply + "\n"),
        new(" import --message ", Stdout: reply + "\n"),
    ];

    [Fact]
    public async Task DockerLoadsZipAfterConvertingAndKeepsGzipAsIs()
    {
        using var docker = new FakeEngine("docker", Loader("Loaded image: demo:1"));
        var tree = ImageTree();
        var zipPlan = await Backend.AnalyzeImportAsync(space.Archive(tree, "image.zip", "--format", "zip", "-cf"));
        var progress = new LogBuffer();
        var loaded = await Backend.PerformImportAsync(zipPlan, new Scope(Engine.Docker, "lab"), "", progress.Append);
        Assert.Equal(new LoadedImage("demo:1", false), loaded);
        Assert.Contains("Conversione in archivio tar", progress.Snapshot());
        var gz = space.Archive(tree, "image.tar.gz", "-czf");
        await Backend.PerformImportAsync(await Backend.AnalyzeImportAsync(gz), new Scope(Engine.Docker, "lab"), "", _ => { });
        var calls = docker.Calls;
        Assert.Equal(2, calls.Count(c => c.StartsWith("--context lab load --input", StringComparison.Ordinal)));
        Assert.Equal(1, calls.Count(c => c == "plain-tar")); // the zip, converted
        Assert.Equal(1, calls.Count(c => c == "compressed")); // gzip passed through
        // Temporary conversions are gone.
        Assert.Empty(Directory.EnumerateDirectories(Path.GetTempPath(), "cm-import-*"));
    }

    [Fact]
    public async Task FileSystemImportAndEngineRules()
    {
        using var docker = new FakeEngine("docker", Loader("sha256:abc"));
        var rootfs = space.Write(new() { ["bin/sh"] = "x", ["etc/hosts"] = "x", ["usr/x"] = "x" }, "rootfs");
        var plan = await Backend.AnalyzeImportAsync(space.Archive(rootfs, "fs.tgz", "-czf"));
        var image = await Backend.PerformImportAsync(plan, new Scope(Engine.Docker, "lab"), "cm-import/fs:latest", _ => { });
        Assert.Equal(new LoadedImage("cm-import/fs:latest", true), image);
        Assert.Contains(docker.Calls, c => c.Contains("import --message Importata da ContainerManager"));
        await Assert.ThrowsAsync<Failure>(() => Backend.PerformImportAsync(plan, new Scope(Engine.Docker, "lab"), "Bad Name", _ => { }));
        await Assert.ThrowsAsync<Failure>(() => Backend.PerformImportAsync(plan, new Scope(Engine.Kubernetes, "c", "n"), "x", _ => { }));

        // Podman reads plain or gzip archives: xz is converted first.
        using var podman = new FakeEngine("podman", Loader("Loaded image(s): localhost/demo:1"));
        var xz = space.Archive(ImageTree(), "oci.tar.xz", "-cJf");
        var loaded = await Backend.PerformImportAsync(await Backend.AnalyzeImportAsync(xz), new Scope(Engine.Podman, "machine"), "", _ => { });
        Assert.Equal("localhost/demo:1", loaded.Reference);
        Assert.Contains(podman.Calls, c => c.StartsWith("--connection machine load --input", StringComparison.Ordinal));
        Assert.Contains("plain-tar", podman.Calls);
    }
}
