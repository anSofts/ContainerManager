using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ContainerManager.Core;

/// <summary>
/// Runs the official CLIs with separate arguments (never through cmd.exe or a shell),
/// bounded output, redaction of secrets and a timeout.
/// </summary>
public static class Cli
{
    private static readonly object Gate = new();
    private static readonly HashSet<Process> Children = [];
    private static bool terminating;

    /// <summary>Kills every streaming process (log follow, pulls). Called when the app closes.</summary>
    public static void StopStreams()
    {
        lock (Gate)
        {
            terminating = true;
            foreach (var child in Children) Kill(child, wait: false);
        }
    }

    private static void Register(Process child)
    {
        lock (Gate)
        {
            if (terminating) Kill(child, wait: false);
            else Children.Add(child);
        }
    }

    private static void Unregister(Process child)
    {
        lock (Gate) Children.Remove(child);
    }

    /// <summary>Standard install folders, searched after PATH (an app started from the Start menu may have a stale PATH).</summary>
    public static IReadOnlyList<string> Directories { get; } = BuildDirectories();

    private static List<string> BuildDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!OperatingSystem.IsWindows())
        {
            return new[]
            {
                "/usr/local/bin", "/usr/bin", "/bin", "/snap/bin", "/var/lib/flatpak/exports/bin",
                "/home/linuxbrew/.linuxbrew/bin",
                Path.Combine(home, ".local", "bin"),
                Path.Combine(home, ".docker", "bin"),
                Path.Combine(home, ".rd", "bin"),
            }.Where(Path.IsPathFullyQualified).ToList();
        }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Path.Combine(programFiles, "Docker", "Docker", "resources", "bin"),
            Path.Combine(programData, "DockerDesktop", "version-bin"),
            Path.Combine(programFiles, "RedHat", "Podman"),
            Path.Combine(local, "Programs", "Rancher Desktop", "resources", "resources", "win32", "bin"),
            Path.Combine(home, ".rd", "bin"),
            Path.Combine(local, "Microsoft", "WinGet", "Links"),
            Path.Combine(programData, "chocolatey", "bin"),
            Path.Combine(home, "scoop", "shims"),
        }.Where(Path.IsPathFullyQualified).ToList();
    }

    /// <summary>Folders whose programs may be called by absolute path without lookup.</summary>
    private static IEnumerable<string> SystemDirectories =>
        OperatingSystem.IsWindows() ? [Environment.SystemDirectory] : ["/usr/bin", "/bin"];

    /// <summary>
    /// The archiver. Windows 10 1803+ ships bsdtar, which reads tar, gzip, bzip2, xz and zip.
    /// On Linux bsdtar (libarchive-tools) is preferred when installed; otherwise GNU tar
    /// handles tar, gzip, bzip2 and xz, and zip archives are read by .NET.
    /// </summary>
    public static string Tar => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.SystemDirectory, "tar.exe")
        : TarIsBsd ? "/usr/bin/bsdtar" : "/usr/bin/tar";

    /// <summary>True when <see cref="Tar"/> is bsdtar (reads zip and converts with @archive).</summary>
    public static bool TarIsBsd => OperatingSystem.IsWindows() || File.Exists("/usr/bin/bsdtar");

    private static bool IsExecutable(string file)
    {
        if (!File.Exists(file)) return false;
        if (OperatingSystem.IsWindows()) return true;
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(file) & execute) != 0;
    }

    /// <summary>
    /// Resolves a CLI. On Windows only .exe files are accepted: a .cmd or .bat would be run
    /// by cmd.exe, which re-parses the arguments. On Unix the file must be executable.
    /// </summary>
    public static string Executable(string name)
    {
        // System tools (tar, xz) are called by absolute path and never looked up.
        if (Path.IsPathFullyQualified(name))
        {
            var folder = Path.GetDirectoryName(name);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!SystemDirectories.Any(dir => string.Equals(folder, dir, comparison)) || !IsExecutable(name))
                throw new Failure("Programma di sistema mancante: " + name);
            return name;
        }
        var custom = ToolSettings.Executable(name);
        if (!string.IsNullOrEmpty(custom))
        {
            if (!Path.IsPathFullyQualified(custom) || !IsExecutable(custom)
                || (OperatingSystem.IsWindows() && !custom.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                throw new Failure("Percorso configurato non eseguibile: " + name);
            return custom;
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var dirs = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => dir.Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Concat(Directories);
        var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var dir in dirs)
        {
            var file = Path.Combine(dir, fileName);
            if (IsExecutable(file)) return file;
        }
        throw new Failure("Programma mancante: " + name + ". Controllati PATH e percorsi standard di " + (OperatingSystem.IsWindows() ? "Windows." : "Linux."));
    }

    private static readonly Regex[] Sensitive =
    [
        new(@"(?i)pass(word|wd)?|secret|token|api.?key|authorization|credential|private.?key|bearer |cookie", RegexOptions.Compiled),
        new(@"://[^ /]+:[^ /]+@", RegexOptions.Compiled),
        new(@"gh[pousr]_[A-Za-z0-9]+|AKIA[A-Z0-9]{16}|eyJ[A-Za-z0-9_-]+\.", RegexOptions.Compiled),
    ];

    public static string Redact(string text) =>
        string.Join("\n", text.Split('\n').Select(line => Sensitive.Any(pattern => pattern.IsMatch(line)) ? "[riga riservata]" : line));

    /// <summary>
    /// Runs a CLI and returns its standard output. With <paramref name="stream"/>, output
    /// and errors are delivered as complete, filtered lines (a credential split across two
    /// reads is masked together) and the return value is empty.
    /// </summary>
    public static async Task<byte[]> RunAsync(string name, IReadOnlyList<string> args, TimeSpan? timeout = null,
        IReadOnlyCollection<string>? secrets = null, bool redacting = true, Action<string>? stream = null,
        CancellationToken cancellation = default) =>
        await RunAsync(name, args, timeout, secrets, redacting, stream, output: null, cancellation);

    /// <summary>Runs a CLI writing its standard output, without size limit, to <paramref name="output"/>.</summary>
    public static Task RunToStreamAsync(string name, IReadOnlyList<string> args, Stream output, TimeSpan? timeout = null,
        CancellationToken cancellation = default) =>
        RunAsync(name, args, timeout, null, true, null, output, cancellation);

    private static async Task<byte[]> RunAsync(string name, IReadOnlyList<string> args, TimeSpan? timeout,
        IReadOnlyCollection<string>? secrets, bool redacting, Action<string>? stream, Stream? output,
        CancellationToken cancellation)
    {
        var file = Executable(name);
        var label = Path.IsPathFullyQualified(name) ? Path.GetFileNameWithoutExtension(name) : name;
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        cancellation.ThrowIfCancellationRequested();

        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.Environment["PATH"] = string.Join(Path.PathSeparator, new[] { info.Environment.TryGetValue("PATH", out var current) ? current ?? "" : "" }.Concat(Directories));
        // Parseable, untranslated messages: errors are classified by their English text.
        if (!OperatingSystem.IsWindows()) info.Environment["LC_ALL"] = "C.UTF-8";

        using var child = new Process { StartInfo = info };
        try
        {
            child.Start();
        }
        catch (Win32Exception error)
        {
            throw new Failure("Impossibile avviare " + label + ": " + error.Message);
        }
        if (OperatingSystem.IsWindows()) JobObject.Assign(child);
        try
        {
            child.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        if (stream is not null) Register(child);

        using var deadline = new CancellationTokenSource();
        if (limit != Timeout.InfiniteTimeSpan) deadline.CancelAfter(limit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        var reader = new OutputReader(stream, secrets ?? [], redacting, output);
        try
        {
            var pumps = Task.WhenAll(
                Task.Run(() => reader.Pump(child.StandardOutput.BaseStream, 0), CancellationToken.None),
                Task.Run(() => reader.Pump(child.StandardError.BaseStream, 1), CancellationToken.None));
            // ForceYielding: a stream callback may cancel the token while the reader holds
            // its lock; the rest of this method must not run inline on that thread.
            await pumps.WaitAsync(linked.Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await child.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new Failure("Tempo scaduto: " + label);
        }
        finally
        {
            if (stream is not null) Unregister(child);
            Kill(child, wait: true);
        }
        reader.Flush();
        if (child.ExitCode != 0) throw Classify(label, child.ExitCode, reader.ErrorText());
        return reader.Output();
    }

    /// <summary>Turns the CLI's own error into a message that says what to check.</summary>
    internal static Failure Classify(string name, int code, string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (new[] { "permission denied", "forbidden", "unauthorized", "access denied", "access is denied" }.Any(lower.Contains))
            return new Failure("Accesso negato da " + name + ". Verifica permessi e credenziali.");
        if (new[]
            {
                "cannot connect", "connection refused", "daemon is not running", "service is not running", "apiserver is not running",
                "is the docker daemon running", "error during connect", "docker desktop is not running", "unable to connect to podman",
                "podman machine start", "connectex", "no connection could be made",
            }.Any(lower.Contains))
            return new Failure("Motore o endpoint " + name + " non raggiungibile. Verifica che sia avviato.");
        if (new[]
            {
                "unable to connect to the server", "no such host", "i/o timeout", "tls handshake timeout", "context deadline exceeded",
                "client.timeout exceeded", "request timeout",
            }.Any(lower.Contains))
            return new Failure("Cluster o endpoint di " + name + " non raggiungibile: controlla rete, VPN e contesto selezionato.");
        return new Failure(name + " (uscita " + code + ") " + Redact(raw.Trim()));
    }

    private static void Kill(Process child, bool wait)
    {
        try
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            if (wait) child.WaitForExit(5000);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    /// <summary>Drains standard output and error together, line by line when streaming.</summary>
    private sealed class OutputReader(Action<string>? stream, IReadOnlyCollection<string> secrets, bool redacting, Stream? sink)
    {
        private const int MaxOutput = 8 * 1024 * 1024, MaxErrors = 64 * 1024, LineLimit = 8192, TailLimit = 4096;
        private readonly object gate = new();
        private readonly MemoryStream output = new(), errors = new();
        private readonly byte[][] tails = [[], []];
        private readonly LineState[] lines = [new(), new()];
        private bool inPrivateKey;

        private sealed class LineState
        {
            public readonly List<byte> Pending = [];
            public bool Dropping;
        }

        public async Task Pump(Stream source, int index)
        {
            var buffer = new byte[8192];
            while (true)
            {
                var count = await source.ReadAsync(buffer).ConfigureAwait(false);
                if (count <= 0) return;
                lock (gate) Consume(buffer.AsSpan(0, count), index);
            }
        }

        private void Consume(ReadOnlySpan<byte> bytes, int index)
        {
            if (stream is null)
            {
                if (index == 0 && sink is not null) sink.Write(bytes);
                else if (index == 0)
                {
                    if (output.Length + bytes.Length > MaxOutput) throw new Failure("Risposta troppo grande: restringere la selezione.");
                    output.Write(bytes);
                }
                else if (errors.Length < MaxErrors)
                {
                    // Keep the start of the error output: the cause is printed first.
                    errors.Write(bytes[..(int)Math.Min(bytes.Length, MaxErrors - errors.Length)]);
                }
                return;
            }
            var state = lines[index];
            var text = new StringBuilder();
            foreach (var value in bytes)
            {
                if (value == (byte)'\n')
                {
                    text.Append(Filtered(state)).Append('\n');
                    state.Pending.Clear();
                    state.Dropping = false;
                }
                else if (state.Pending.Count < LineLimit) state.Pending.Add(value);
                else state.Dropping = true;
            }
            if (text.Length > 0) stream(text.ToString());
            // Keep the tail of each pipe so a failing stream can still be classified. The
            // pipes are read in parallel: only the error pipe tells why the CLI failed.
            var kept = tails[index];
            kept = [.. kept, .. bytes];
            tails[index] = kept.Length > TailLimit ? kept[^TailLimit..] : kept;
        }

        private string Filtered(LineState state)
        {
            var line = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(state.Pending));
            if (line.EndsWith('\r')) line = line[..^1];
            if (line.Contains("-----BEGIN ") && line.Contains("PRIVATE KEY-----")) inPrivateKey = true;
            try
            {
                if (state.Dropping) return "[riga lunga omessa]";
                // Internal parsing (e.g. archive listings) is never displayed and must see real names.
                if (!redacting) return line;
                if (inPrivateKey || secrets.Any(secret => secret.Length > 0 && line.Contains(secret, StringComparison.Ordinal))) return "[riga riservata]";
                return Redact(line);
            }
            finally
            {
                if (line.Contains("-----END ") && line.Contains("PRIVATE KEY-----")) inPrivateKey = false;
            }
        }

        public void Flush()
        {
            lock (gate)
            {
                if (stream is null) return;
                foreach (var state in lines.Where(state => state.Pending.Count > 0))
                {
                    stream(Filtered(state));
                    state.Pending.Clear();
                }
            }
        }

        public string ErrorText()
        {
            lock (gate)
            {
                if (stream is null) return Encoding.UTF8.GetString(errors.ToArray().AsSpan(0, (int)Math.Min(errors.Length, 4096)));
                string Last(byte[] bytes) =>
                    Encoding.UTF8.GetString(bytes).Split('\n').Select(line => line.TrimEnd('\r')).LastOrDefault(line => line.Length > 0) ?? "";
                var error = Last(tails[1]);
                return error.Length > 0 ? error : Last(tails[0]);
            }
        }

        public byte[] Output()
        {
            lock (gate) return output.ToArray();
        }
    }
}
