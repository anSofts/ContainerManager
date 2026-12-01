using System.Text;
using System.Text.RegularExpressions;

namespace ContainerManager.Core;

/// <summary>
/// What the user asks for when creating a container. Only plain values: the argument
/// list is built here, never through a shell.
/// </summary>
public sealed class NewContainer
{
    public sealed class Port
    {
        public string Host { get; set; } = "";
        public string Container { get; set; } = "";
        public bool Udp { get; set; }
    }

    public sealed class Variable
    {
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }

    public sealed class Volume
    {
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public bool ReadOnly { get; set; }
    }

    public string Image { get; set; } = "";
    public string Name { get; set; } = "";
    public List<Port> Ports { get; set; } = [];
    public List<Variable> Variables { get; set; } = [];
    public List<Volume> Volumes { get; set; } = [];
    /// <summary>Publish ports on 127.0.0.1 only (default), instead of every network interface.</summary>
    public bool LocalOnly { get; set; } = true;
    public bool Start { get; set; } = true;
    /// <summary>Optional command and arguments, split like a shell would but never run by one.</summary>
    public string Command { get; set; } = "";

    /// <summary>Label set on everything the app creates, so it can be recognised later.</summary>
    public const string Label = "it.ansofts.created-by=ContainerManager";

    /// <summary>Splits <paramref name="text"/> on spaces, honouring single and double quotes and backslashes.</summary>
    public static List<string> Arguments(string text)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        bool escaping = false, started = false;
        foreach (var c in text)
        {
            if (escaping) { current.Append(c); escaping = false; continue; }
            if (c == '\\' && quote != '\'') { escaping = true; started = true; continue; }
            if (quote is { } q)
            {
                if (c == q) quote = null; else current.Append(c);
            }
            else if (c is '\'' or '"') { quote = c; started = true; }
            else if (c is ' ' or '\t')
            {
                if (started) { args.Add(current.ToString()); current.Clear(); started = false; }
            }
            else { current.Append(c); started = true; }
        }
        if (quote is not null || escaping) throw new Failure("Comando non valido: virgolette non chiuse.");
        if (started) args.Add(current.ToString());
        return args;
    }

    private static readonly Regex ImagePattern = new(@"^[A-Za-z0-9][A-Za-z0-9._/:@+-]*$");
    private static readonly Regex NamePattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]*$");
    private static readonly Regex VariablePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$");
    /// <summary>Absolute Windows path on a drive, as Docker Desktop and Podman accept for bind mounts.</summary>
    internal static readonly Regex WindowsPath = new(@"^[A-Za-z]:\\");

    /// <summary>A folder of this computer: a drive path on Windows, an absolute path elsewhere.</summary>
    internal static bool IsBind(string source) => OperatingSystem.IsWindows() ? WindowsPath.IsMatch(source) : source.StartsWith('/');

    private static string BindExample => OperatingSystem.IsWindows() ? "un percorso assoluto di Windows, per esempio C:\\dati" : "un percorso assoluto, per esempio /home/utente/dati";

    internal static bool ValidTarget(string target) =>
        target.StartsWith('/') && target != "/" && !target.Contains(',') && !target.Contains(':') && !target.Split('/').Contains("..");

    public void Validate()
    {
        Arguments(Command);
        var reference = Image.Trim();
        if (reference.Length == 0 || reference.StartsWith('-') || reference.Any(char.IsWhiteSpace) || !ImagePattern.IsMatch(reference))
            throw new Failure("Indica un’immagine valida, per esempio nginx:alpine.");
        if (Name.Length > 0 && !NamePattern.IsMatch(Name))
            throw new Failure("Il nome può contenere lettere, cifre, punto, trattino e trattino basso.");
        var hostPorts = new HashSet<string>();
        foreach (var port in ActivePorts)
        {
            if (!(ushort.TryParse(port.Host, out var host) && host > 0) || !(ushort.TryParse(port.Container, out var inner) && inner > 0))
                throw new Failure("Le porte devono essere comprese tra 1 e 65535.");
            if (!hostPorts.Add(port.Host + (port.Udp ? "/udp" : "/tcp"))) throw new Failure($"La porta host {port.Host} è indicata due volte.");
        }
        var names = new HashSet<string>();
        foreach (var variable in ActiveVariables)
        {
            if (!VariablePattern.IsMatch(variable.Name) || variable.Value.Contains('\n') || variable.Value.Contains('\r') || variable.Value.Contains('\0'))
                throw new Failure($"Variabile «{variable.Name}» non valida: nome alfanumerico, valore su una sola riga.");
            if (!names.Add(variable.Name)) throw new Failure($"La variabile {variable.Name} è indicata due volte.");
        }
        foreach (var volume in ActiveVolumes)
        {
            var named = NamePattern.IsMatch(volume.Source);
            var bind = IsBind(volume.Source);
            if (!(named || bind) || volume.Source.Contains(',') || volume.Source.Contains('\n'))
                throw new Failure("Sorgente del volume non valida: un nome di volume o " + BindExample + ".");
            if (bind && !Directory.Exists(volume.Source) && !File.Exists(volume.Source))
                throw new Failure($"La cartella {volume.Source} non esiste su questo PC.");
            if (!ValidTarget(volume.Target))
                throw new Failure("La destinazione del volume deve essere un percorso assoluto nel container.");
        }
    }

    internal IEnumerable<Port> ActivePorts => Ports.Where(p => !(p.Host.Length == 0 && p.Container.Length == 0));
    internal IEnumerable<Variable> ActiveVariables => Variables.Where(v => !(v.Name.Length == 0 && v.Value.Length == 0));
    internal IEnumerable<Volume> ActiveVolumes => Volumes.Where(v => !(v.Source.Length == 0 && v.Target.Length == 0));

    /// <summary>
    /// Lines for an env file. Values never appear on a command line, where other local
    /// users could read them from the process list.
    /// </summary>
    internal string EnvFile => string.Join("\n", ActiveVariables.Select(v => v.Name + "=" + v.Value)) + "\n";

    /// <summary>
    /// <c>create</c> arguments for the engine, without the leading context option and
    /// with the env file path supplied by the caller.
    /// </summary>
    internal List<string> CreateArguments(Engine engine, string? envFile)
    {
        var args = new List<string> { "create" };
        if (Name.Length > 0) args.AddRange(["--name", Name]);
        args.AddRange(["--label", Label]);
        foreach (var port in ActivePorts)
        {
            var ip = LocalOnly ? "127.0.0.1:" : "";
            args.AddRange(["--publish", ip + port.Host + ":" + port.Container + (port.Udp ? "/udp" : "/tcp")]);
        }
        if (envFile is not null) args.AddRange(["--env-file", envFile]);
        foreach (var volume in ActiveVolumes)
        {
            if (engine == Engine.Docker)
            {
                var type = IsBind(volume.Source) ? "bind" : "volume";
                args.AddRange(["--mount", $"type={type},source={volume.Source},target={volume.Target}" + (volume.ReadOnly ? ",readonly" : "")]);
            }
            else
            {
                // Podman translates Windows paths into the machine's mount points only with --volume.
                args.AddRange(["--volume", volume.Source + ":" + volume.Target + (volume.ReadOnly ? ":ro" : "")]);
            }
        }
        // The image is always last and never starts with "-", so it cannot be read as an option.
        args.Add(Image.Trim());
        args.AddRange(Arguments(Command));
        return args;
    }

    public NewContainer Copy() => new()
    {
        Image = Image, Name = Name, LocalOnly = LocalOnly, Start = Start, Command = Command,
        Ports = Ports.Select(p => new Port { Host = p.Host, Container = p.Container, Udp = p.Udp }).ToList(),
        Variables = Variables.Select(v => new Variable { Name = v.Name, Value = v.Value }).ToList(),
        Volumes = Volumes.Select(v => new Volume { Source = v.Source, Target = v.Target, ReadOnly = v.ReadOnly }).ToList(),
    };
}

public static partial class Backend
{
    private static readonly Regex ContainerId = new("^[0-9a-f]{64}$");

    /// <summary>
    /// Creates (and optionally starts) a container. Image download progress and engine
    /// output stream to <paramref name="progress"/>. Returns the container ID printed by the engine.
    /// </summary>
    public static async Task<string> CreateAsync(NewContainer request, Scope scope, Action<string> progress, CancellationToken cancellation = default)
    {
        if (!scope.Engine.RunsContainers()) throw new Failure("Per Kubernetes crea le risorse con un manifest.");
        request.Validate();
        // Refuse occupied host ports before anything is created.
        foreach (var port in request.ActivePorts) await EnsurePortFreeAsync(port.Host, scope, excluding: "", cancellation);

        string? directory = null, envPath = null;
        try
        {
            if (request.ActiveVariables.Any())
            {
                directory = SecureTemp.CreateDirectory("cm-create-");
                envPath = Path.Combine(directory, "env");
                await SecureTemp.WriteFileAsync(envPath, request.EnvFile, cancellation);
            }
            // Stream the output: the engine downloads a missing image first, which can take
            // minutes. The last line printed is the new container's ID.
            var lines = new LogBuffer(16_384);
            var secrets = request.ActiveVariables.Select(v => v.Value).Where(v => v.Length >= 4).ToList();
            progress("Creazione da " + request.Image + "…\n");
            await Cli.RunAsync(scope.Engine.Command(), [.. scope.EngineArgs, .. request.CreateArguments(scope.Engine, envPath)],
                timeout: TimeSpan.FromMinutes(30), secrets: secrets,
                stream: chunk => { lines.Append(chunk); progress(chunk); }, cancellation: cancellation);
            var id = CreatedId(lines.Snapshot())
                ?? throw new Failure("Il motore non ha restituito l’identificativo del nuovo container. Aggiorna l’elenco per verificarlo.");
            if (request.Start)
            {
                progress("Avvio…\n");
                await Cli.RunAsync(scope.Engine.Command(), [.. scope.EngineArgs, "start", id], timeout: TimeSpan.FromMinutes(2), cancellation: cancellation);
            }
            progress("Fatto.\n");
            return id;
        }
        finally
        {
            SecureTemp.Remove(directory);
        }
    }

    /// <summary>
    /// The ID is the last line made of a 64-hex ID, for Docker and Podman. Standard output and
    /// errors are separate pipes on Windows, read in parallel, so a pull message on stderr
    /// may arrive after the ID: the last line overall is not reliable.
    /// </summary>
    internal static string? CreatedId(string output) =>
        output.Split('\n').Select(line => line.Trim()).LastOrDefault(ContainerId.IsMatch);
}
