using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ContainerManager.Core;

/// <summary>Compression or container format, read from the first bytes of a file.</summary>
public enum ArchiveFormat { Tar, Gzip, Bzip2, Xz, Zip, Zstd, Yaml, Unknown }

public static class ArchiveFormats
{
    public static ArchiveFormat Sniff(string path)
    {
        byte[] head;
        try
        {
            using var file = File.OpenRead(path);
            head = new byte[512];
            var count = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            head = head[..count];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ArchiveFormat.Unknown;
        }
        bool Starts(params byte[] prefix) => head.AsSpan().StartsWith(prefix);
        if (Starts(0x1f, 0x8b)) return ArchiveFormat.Gzip;
        if (Starts(0x42, 0x5a, 0x68)) return ArchiveFormat.Bzip2;
        if (Starts(0xfd, 0x37, 0x7a, 0x58, 0x5a, 0x00)) return ArchiveFormat.Xz;
        if (Starts(0x50, 0x4b, 0x03, 0x04)) return ArchiveFormat.Zip;
        if (Starts(0x28, 0xb5, 0x2f, 0xfd)) return ArchiveFormat.Zstd;
        if (head.Length >= 262 && Encoding.ASCII.GetString(head, 257, 5) == "ustar") return ArchiveFormat.Tar;
        if (Path.GetExtension(path).ToLowerInvariant() is ".yml" or ".yaml") return ArchiveFormat.Yaml;
        return ArchiveFormat.Unknown;
    }
}

/// <summary>What a dropped or chosen file contains.</summary>
public enum ImportKind
{
    /// <summary><c>docker save</c> or OCI image layout: loads one or more images.</summary>
    Image,
    /// <summary><c>docker export</c> root filesystem: becomes a new image.</summary>
    Filesystem,
    /// <summary>Docker Compose project.</summary>
    Compose,
}

/// <summary>The result of inspecting a file before anything is sent to an engine.</summary>
public sealed record ImportPlan(string Source, ImportKind Kind, ArchiveFormat Format, string? Nested)
{
    public string Summary
    {
        get
        {
            var name = Path.GetFileName(Source);
            return Kind switch
            {
                ImportKind.Image => $"«{name}» contiene un’immagine (archivio di docker save o OCI). Verrà caricata nel motore; poi potrai creare il container.",
                ImportKind.Filesystem => $"«{name}» contiene il file system di un container (docker export). Diventerà una nuova immagine; poi potrai creare il container indicando un comando.",
                _ => $"«{name}» è un progetto Docker Compose.",
            };
        }
    }
}

/// <summary>An image made available by an import.</summary>
public sealed record LoadedImage(string? Reference, bool NeedsCommand);

public static partial class Backend
{
    internal static readonly HashSet<string> ComposeNames = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];
    internal static readonly HashSet<string> SystemDirs = ["bin", "etc", "usr", "lib", "sbin", "var", "root", "home"];
    public const string ComposeUnsupported = "I progetti Compose non sono ancora supportati: avviali con «docker compose up -d» nella loro cartella.";

    /// <summary>Inspects a file and decides how it can be added. Nothing is written or loaded.</summary>
    public static async Task<ImportPlan> AnalyzeImportAsync(string path, CancellationToken cancellation = default)
    {
        if (!File.Exists(path)) throw new Failure("File non trovato: " + path);
        var format = ArchiveFormats.Sniff(path);
        switch (format)
        {
            case ArchiveFormat.Yaml:
                return new ImportPlan(path, ImportKind.Compose, format, null);
            case ArchiveFormat.Zstd:
                throw new Failure("Gli archivi zstd non sono supportati: usa .tar, .tar.gz, .tar.xz o .zip.");
            case ArchiveFormat.Unknown:
                throw new Failure($"«{Path.GetFileName(path)}» non è un archivio riconosciuto: usa .tar, .tar.gz, .tar.bz2, .tar.xz o .zip.");
        }
        var entries = await ListEntriesAsync(path, cancellation: cancellation);
        if (Classify(entries) is { } kind) return new ImportPlan(path, kind, format, null);
        // A single archive wrapped in another one, typically image.tar.gz inside a .zip.
        var archives = entries.Where(e => Regex.IsMatch(e, @"\.(tar|tar\.gz|tgz|tar\.bz2|tbz2?|tar\.xz|txz)$")).ToList();
        var files = entries.Where(e => !e.EndsWith('/') && !e.StartsWith("__MACOSX/", StringComparison.Ordinal) && !e.EndsWith(".DS_Store", StringComparison.Ordinal)).ToList();
        if (archives.Count == 1 && files.Count == 1)
        {
            var dir = SecureTemp.CreateDirectory("cm-import-");
            try
            {
                var extracted = await ExtractAsync(archives[0], path, dir, cancellation);
                if (Classify(await ListEntriesAsync(extracted, cancellation: cancellation)) is { } inner && inner != ImportKind.Compose)
                    return new ImportPlan(path, inner, format, archives[0]);
            }
            finally
            {
                SecureTemp.Remove(dir);
            }
        }
        throw new Failure($"«{Path.GetFileName(path)}» non contiene un’immagine, un file system esportato o un progetto Compose.");
    }

    /// <summary>Decides the kind from the archive's top-level entries.</summary>
    internal static ImportKind? Classify(IEnumerable<string> entries)
    {
        var roots = entries.Select(entry =>
        {
            var clean = entry.StartsWith("./", StringComparison.Ordinal) ? entry[2..] : entry;
            return clean.Split('/', 2)[0];
        }).Where(root => root.Length > 0).ToHashSet();
        if (roots.Contains("manifest.json") || (roots.Contains("index.json") && roots.Contains("oci-layout"))) return ImportKind.Image;
        if (roots.Overlaps(ComposeNames)) return ImportKind.Compose;
        if (roots.Intersect(SystemDirs).Count() >= 3) return ImportKind.Filesystem;
        return null;
    }

    /// <summary>
    /// Lists archive entries with the bsdtar shipped with Windows (reads tar, gzip, bzip2,
    /// xz and zip), stopping after enough lines to classify very large filesystem exports.
    /// </summary>
    internal static async Task<List<string>> ListEntriesAsync(string path, int limit = 4000, CancellationToken cancellation = default)
    {
        if (!Cli.TarIsBsd && ArchiveFormats.Sniff(path) == ArchiveFormat.Zip) return ZipEntries(path, limit);
        var lines = new List<string>();
        var pending = "";
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        try
        {
            await Cli.RunAsync(Cli.Tar, ["-tf", path], timeout: TimeSpan.FromMinutes(5), redacting: false, stream: chunk =>
            {
                var parts = (pending + chunk).Split('\n');
                pending = parts[^1];
                lines.AddRange(parts[..^1].Where(p => p.Length > 0));
                // Stopping the listing kills tar early.
                if (lines.Count > limit && !enough.IsCancellationRequested) enough.Cancel();
            }, cancellation: enough.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && lines.Count > limit)
        {
            // Enough entries to classify.
        }
        catch (Failure error)
        {
            throw new Failure("Archivio illeggibile: " + error.Message);
        }
        return lines;
    }

    internal static async Task<string> ExtractAsync(string entry, string archive, string dir, CancellationToken cancellation)
    {
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var output = Path.GetFullPath(Path.Combine(dir, entry.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // Checked before writing too: the entry name comes from the archive.
        if (!output.StartsWith(root, comparison)) throw new Failure("Estrazione non riuscita.");
        if (!Cli.TarIsBsd && ArchiveFormats.Sniff(archive) == ArchiveFormat.Zip)
        {
            using var zip = ZipFile.OpenRead(archive);
            var item = zip.GetEntry(entry) ?? throw new Failure("Estrazione non riuscita.");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await using var source = item.Open();
            await using var target = new FileStream(output, FileMode.CreateNew);
            await source.CopyToAsync(target, cancellation);
        }
        else
        {
            // tar refuses absolute paths and ".." components unless told otherwise.
            await Cli.RunAsync(Cli.Tar, ["-xf", archive, "-C", dir, "--", entry], timeout: TimeSpan.FromMinutes(30), cancellation: cancellation);
        }
        if (!File.Exists(output)) throw new Failure("Estrazione non riuscita.");
        return output;
    }

    private static List<string> ZipEntries(string path, int limit)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Take(limit + 1).Select(e => e.FullName.Replace('\\', '/')).ToList();
        }
        catch (InvalidDataException error)
        {
            throw new Failure("Archivio illeggibile: " + error.Message);
        }
    }

    /// <summary>
    /// Writes <paramref name="file"/> as an uncompressed tar. bsdtar converts any format with
    /// <c>@archive</c>; with GNU tar, zip archives are rewritten by .NET and compressed tars
    /// are decompressed by gzip/bzip2/xz, since the stream inside is already a tar.
    /// </summary>
    private static async Task ConvertToTarAsync(string file, ArchiveFormat format, string converted, CancellationToken cancellation)
    {
        if (Cli.TarIsBsd)
        {
            await Cli.RunAsync(Cli.Tar, ["-cf", converted, "@" + file], timeout: TimeSpan.FromMinutes(30), cancellation: cancellation);
            return;
        }
        await using var target = new FileStream(converted, FileMode.CreateNew);
        switch (format)
        {
            case ArchiveFormat.Zip:
                using (var zip = ZipFile.OpenRead(file))
                await using (var writer = new TarWriter(target, TarEntryFormat.Pax, leaveOpen: true))
                {
                    foreach (var item in zip.Entries)
                    {
                        var name = item.FullName.Replace('\\', '/');
                        if (name.StartsWith('/') || name.Split('/').Contains("..")) throw new Failure("Archivio zip con percorsi non sicuri.");
                        var directory = name.EndsWith('/');
                        var entry = new PaxTarEntry(directory ? TarEntryType.Directory : TarEntryType.RegularFile, name)
                        {
                            ModificationTime = item.LastWriteTime,
                            Mode = directory ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
                        };
                        if (!directory) entry.DataStream = item.Open();
                        await writer.WriteEntryAsync(entry, cancellation);
                        if (entry.DataStream is { } data) await data.DisposeAsync();
                    }
                }
                break;
            case ArchiveFormat.Gzip:
                await using (var gzip = new GZipStream(File.OpenRead(file), CompressionMode.Decompress))
                    await gzip.CopyToAsync(target, cancellation);
                break;
            case ArchiveFormat.Bzip2 or ArchiveFormat.Xz:
                var tool = format == ArchiveFormat.Xz ? "/usr/bin/xz" : "/usr/bin/bzip2";
                if (!File.Exists(tool)) throw new Failure($"Per questo archivio serve {Path.GetFileName(tool)}: installalo dal gestore di pacchetti.");
                await Cli.RunToStreamAsync(tool, ["-dc", "--", file], target, TimeSpan.FromMinutes(30), cancellation);
                break;
            default:
                throw new Failure("Formato non convertibile.");
        }
    }

    /// <summary>Suggested tag for an imported file system, derived from the file name.</summary>
    public static string SuggestedReference(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        foreach (var suffix in new[] { ".zip", ".tgz", ".txz", ".tbz2", ".tbz", ".gz", ".bz2", ".xz", ".tar" })
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal)) name = name[..^suffix.Length];
        }
        name = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray()).Trim('-', '.', '_');
        return "cm-import/" + (name.Length == 0 ? "immagine" : name[..Math.Min(60, name.Length)]) + ":latest";
    }

    /// <summary>Loads or imports the file into the engine of <paramref name="scope"/>, streaming progress.</summary>
    public static async Task<LoadedImage> PerformImportAsync(ImportPlan plan, Scope scope, string reference, Action<string> progress, CancellationToken cancellation = default)
    {
        if (!scope.Engine.RunsContainers()) throw new Failure("Kubernetes non carica immagini da file: usa un registro.");
        switch (plan.Kind)
        {
            case ImportKind.Compose:
                throw new Failure(ComposeUnsupported);
            case ImportKind.Filesystem when !Regex.IsMatch(reference, @"^[a-z0-9][a-z0-9._/-]*(:[A-Za-z0-9_.-]+)?$"):
                throw new Failure("Nome dell’immagine non valido, per esempio cm-import/app:latest.");
        }
        var dir = SecureTemp.CreateDirectory("cm-import-");
        try
        {
            // Bring the archive to a form the engine accepts.
            var file = plan.Source;
            var format = plan.Format;
            if (plan.Nested is { } nested)
            {
                progress($"Estrazione di {nested}…\n");
                file = await ExtractAsync(nested, plan.Source, dir, cancellation);
                format = ArchiveFormats.Sniff(file);
            }
            HashSet<ArchiveFormat> accepted = scope.Engine == Engine.Docker
                ? [ArchiveFormat.Tar, ArchiveFormat.Gzip, ArchiveFormat.Bzip2, ArchiveFormat.Xz]
                : [ArchiveFormat.Tar, ArchiveFormat.Gzip];
            if (!accepted.Contains(format))
            {
                progress("Conversione in archivio tar…\n");
                var converted = Path.Combine(dir, "import.tar");
                await ConvertToTarAsync(file, format, converted, cancellation);
                file = converted;
            }
            var command = scope.Engine.Command();
            var output = new LogBuffer(16_384);
            void Sink(string chunk) { output.Append(chunk); progress(chunk); }
            if (plan.Kind == ImportKind.Image)
            {
                progress("Caricamento dell’immagine…\n");
                await Cli.RunAsync(command, [.. scope.EngineArgs, "load", "--input", file], timeout: TimeSpan.FromHours(1), stream: Sink, cancellation: cancellation);
                progress("Fatto.\n");
                return new LoadedImage(LoadedReference(output.Snapshot()), false);
            }
            progress($"Importazione del file system come {reference}…\n");
            await Cli.RunAsync(command, [.. scope.EngineArgs, "import", "--message", "Importata da ContainerManager", file, reference],
                timeout: TimeSpan.FromHours(1), stream: Sink, cancellation: cancellation);
            progress("Fatto.\n");
            return new LoadedImage(reference, true);
        }
        finally
        {
            SecureTemp.Remove(dir);
        }
    }

    /// <summary>First image named in <c>docker load</c> / <c>podman load</c> output.</summary>
    internal static string? LoadedReference(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var text = line.Trim();
            foreach (var marker in new[] { "Loaded image: ", "Loaded image ID: ", "Loaded images: ", "Loaded image(s): ", "Loaded: " })
            {
                if (!text.StartsWith(marker, StringComparison.Ordinal)) continue;
                var value = text[marker.Length..].Split(',')[0].Trim();
                if (value.Length > 0 && !value.Contains(' ')) return value;
            }
        }
        return null;
    }
}
