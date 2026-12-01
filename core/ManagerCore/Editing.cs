using System.IO.Pipes;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ContainerManager.Core;

public sealed class Configuration
{
    internal JsonObject Raw { get; init; } = [];
    public IReadOnlyList<string> Ports { get; init; } = [];
    public IReadOnlyList<string> Variables { get; init; } = [];
    public IReadOnlyList<string> Mounts { get; init; } = [];
    public string? Limitation { get; init; }
    /// <summary>
    /// Local Docker Engine endpoint used for the verified re-creation: the named pipe name
    /// on Windows, the Unix socket path elsewhere.
    /// </summary>
    public string? Endpoint { get; init; }
    /// <summary>Image reference the container was created from.</summary>
    public string Image { get; init; } = "";
}

public sealed class Change
{
    public string HostPort { get; set; } = "";
    public string ContainerPort { get; set; } = "";
    public string Variable { get; set; } = "";
    public string Value { get; set; } = "";
    public string Volume { get; set; } = "";
    public string Destination { get; set; } = "";

    public bool Empty => new[] { HostPort, ContainerPort, Variable, Value, Volume, Destination }.All(s => s.Length == 0);

    public void Validate()
    {
        if (HostPort.Length > 0 || ContainerPort.Length > 0)
        {
            if (!(ushort.TryParse(HostPort, out var host) && host > 0) || !(ushort.TryParse(ContainerPort, out var inner) && inner > 0))
                throw new Failure("Le porte devono essere comprese tra 1 e 65535.");
        }
        if (Variable.Length > 0 || Value.Length > 0)
        {
            if (!Regex.IsMatch(Variable, "^[A-Za-z_][A-Za-z0-9_]*$") || Value.Contains('\0'))
                throw new Failure("Nome o valore della variabile non valido.");
        }
        if (Volume.Length > 0 || Destination.Length > 0)
        {
            if (!Regex.IsMatch(Volume, "^[a-zA-Z0-9][a-zA-Z0-9_.-]*$") || !NewContainer.ValidTarget(Destination))
                throw new Failure("Indica un volume nominato e un percorso assoluto nel container.");
        }
        if (Empty) throw new Failure("Nessuna modifica proposta.");
    }

    public List<string> Differences(Configuration config)
    {
        var rows = new List<string>();
        if (HostPort.Length > 0)
        {
            var previous = config.Ports.Where(p => p.EndsWith(" → " + ContainerPort + "/tcp", StringComparison.Ordinal)).ToList();
            rows.Add((previous.Count == 0 ? "Nessuna porta pubblicata" : string.Join(", ", previous)) + " → 127.0.0.1:" + HostPort + " → " + ContainerPort + "/tcp");
        }
        if (Variable.Length > 0) rows.Add(Variable + (config.Variables.Contains(Variable) ? ": •••• → nuovo valore ••••" : ": assente → ••••"));
        if (Volume.Length > 0) rows.Add("Aggiungi volume " + Volume + " → " + Destination + " (lettura/scrittura)");
        return rows;
    }
}

public static partial class Backend
{
    public static async Task<Configuration> ConfigurationAsync(Resource item, CancellationToken cancellation = default)
    {
        var scope = item.Id.Scope;
        if (!scope.Engine.RunsContainers()) throw new Failure("Configurazione governata da Kubernetes.");
        var raw = await InspectAsync(item, cancellation);
        if (raw["Id"].S() != item.Id.Uid || raw["Config"] is not JsonObject config || raw["HostConfig"] is not JsonObject host)
            throw new Failure("Ispezione del container incompatibile.");
        var mounts = raw["Mounts"].Objects().ToList();
        var entries = mounts.Select(m =>
        {
            var source = m["Name"].S() is { Length: > 0 } named ? named : m["Source"].Text();
            return $"{source} → {m["Destination"].Text()} ({(m["RW"].B() == true ? "rw" : "ro")})";
        }).ToList();
        var ports = (host["PortBindings"].O() ?? [])
            .SelectMany(pair => pair.Value.Objects().Select(b => $"{b["HostIp"].S() ?? ""}:{b["HostPort"].S() ?? ""} → {pair.Key}"))
            .Order(StringComparer.Ordinal).ToList();
        var variables = Keys(config["Env"].Strings());
        var image = config["Image"].S() ?? "";
        var reason = Owner(config);
        if (scope.Engine == Engine.Podman)
        {
            return new Configuration
            {
                Raw = raw, Ports = ports, Variables = variables, Mounts = entries, Image = image,
                Limitation = reason ?? "Podman: la ricreazione verificata con backup è disponibile solo per Docker. È disponibile il piano delle modifiche.",
            };
        }
        var endpoint = Text(await Cli.RunAsync("docker", ["context", "inspect", scope.Context, "--format", "{{.Endpoints.docker.Host}}"], cancellation: cancellation)).Trim();
        var local = LocalEndpoint(endpoint);
        if (reason is null)
        {
            var networks = raw["NetworkSettings"]?["Networks"].O() ?? [];
            if (local is null) reason = "La ricreazione verificata richiede l’endpoint locale di Docker (named pipe su Windows, socket Unix su Linux).";
            else if (raw["State"]?["Status"].S() is not ("created" or "exited")) reason = "Ferma il container prima della ricreazione.";
            else if (host["AutoRemove"].B() == true || host["RestartPolicy"]?["Name"].S() is not (null or "" or "no"))
                reason = "Rimozione o avvio automatico incompatibili con il ripristino.";
            else if (host["NetworkMode"].S() is not ("default" or "bridge" or null) || networks.Any(n => n.Key != "bridge"))
                reason = "La rete personalizzata richiede la configurazione originale.";
            else if (mounts.Any(m => m["Type"].S() is not ("volume" or "bind")) || host["VolumesFrom"].Strings().Any() || host["Links"].Strings().Any())
                reason = "Mount speciali o riferimenti ad altri container richiedono ripristino manuale.";
        }
        return new Configuration { Raw = raw, Ports = ports, Variables = variables, Mounts = entries, Limitation = reason, Endpoint = local, Image = image };
    }

    /// <summary>
    /// The local part of a Docker endpoint: the pipe name of npipe:////./pipe/NAME on
    /// Windows, the socket path of unix:///PATH elsewhere. Remote endpoints give null.
    /// </summary>
    internal static string? LocalEndpoint(string endpoint)
    {
        if (OperatingSystem.IsWindows())
        {
            const string pipePrefix = "npipe:////./pipe/";
            if (!endpoint.StartsWith(pipePrefix, StringComparison.OrdinalIgnoreCase)) return null;
            var name = endpoint[pipePrefix.Length..];
            return Regex.IsMatch(name, "^[A-Za-z0-9_.-]+$") ? name : null;
        }
        const string socketPrefix = "unix://";
        if (!endpoint.StartsWith(socketPrefix, StringComparison.Ordinal)) return null;
        var path = endpoint[socketPrefix.Length..];
        return path.StartsWith('/') && !path.Split('/').Contains("..") && !path.Contains('\0') ? path : null;
    }

    private static List<string> Keys(IEnumerable<string> env) =>
        env.Select(entry => entry.Split('=', 2)[0]).Order(StringComparer.Ordinal).ToList();

    private static string? Owner(JsonObject config)
    {
        var labels = (config["Labels"] ?? config["labels"]).O() ?? [];
        if (labels.Any(l => l.Key.StartsWith("com.docker.compose.", StringComparison.Ordinal)))
            return "Risorsa Compose. Aggiorna il servizio nel file Compose.";
        if (labels.Any(l => l.Key.StartsWith("io.kubernetes.", StringComparison.Ordinal) || l.Key.StartsWith("com.docker.swarm.", StringComparison.Ordinal)))
            return "Risorsa orchestrata. Aggiorna il manifest del controller.";
        return null;
    }

    /// <summary>
    /// Applies a reviewed change by re-creating a Docker container: snapshot of the writable
    /// layer, a stopped copy created through the Engine API, field-by-field verification, then
    /// a name swap. The original stays as a backup. Returns the backup's name.
    /// </summary>
    public static async Task<string> ApplyAsync(Change change, Resource item, Configuration reviewed, CancellationToken cancellation = default)
    {
        change.Validate();
        var fresh = await ConfigurationAsync(item, cancellation);
        if (fresh.Limitation is { } limit) throw new Failure(limit);
        if (fresh.Endpoint is not { } endpoint || endpoint != reviewed.Endpoint || !JsonNode.DeepEquals(fresh.Raw, reviewed.Raw)
            || fresh.Raw["Config"]?.DeepClone() is not JsonObject config || fresh.Raw["HostConfig"]?.DeepClone() is not JsonObject host)
            throw new Failure("Configurazione cambiata. Riapri l’anteprima.");
        var scope = item.Id.Scope;
        var prefix = scope.EngineArgs;
        var token = Token();
        string backup = BackupName(item.Name, token), staging = "cm-staged-" + token;
        if (change.HostPort.Length > 0) await EnsurePortFreeAsync(change.HostPort, scope, item.Id.Uid, cancellation);

        var mounts = fresh.Raw["Mounts"].Objects().ToList();
        var bindings = host["Binds"].Strings().ToList();
        var mountSpecs = host["Mounts"].Objects().Select(m => (JsonObject)m.DeepClone()).ToList();
        foreach (var mount in mounts.Where(m => m["Type"].S() == "volume"))
        {
            if (mount["Destination"].S() is not { } destination || mount["Name"].S() is not { } name) throw new Failure("Identità volume non verificabile.");
            var spec = mountSpecs.FindIndex(m => m["Target"].S() == destination);
            var bound = bindings.FindIndex(b => b == destination || b.StartsWith(destination + ":", StringComparison.Ordinal));
            if (spec >= 0) mountSpecs[spec]["Source"] = name;
            else if (bound >= 0) bindings[bound] = name + ":" + bindings[bound];
            else if (!bindings.Any(b => b.Split(':').Skip(1).FirstOrDefault() == destination))
                bindings.Add(name + ":" + destination + (mount["RW"].B() == false ? ":ro" : ":rw"));
        }
        if (change.Volume.Length > 0)
        {
            if (mounts.Any(m => m["Destination"].S() == change.Destination)) throw new Failure("Destinazione già montata. Il volume esistente viene conservato.");
            await Cli.RunAsync("docker", [.. prefix, "volume", "inspect", "--format", "{{.Name}}", change.Volume], cancellation: cancellation);
            mountSpecs.Add(new JsonObject
            {
                ["Type"] = "volume", ["Source"] = change.Volume, ["Target"] = change.Destination,
                ["VolumeOptions"] = new JsonObject { ["NoCopy"] = true },
            });
        }
        // Keep null lists null: Docker reports an unset list as null and a copy created
        // with [] would otherwise look "normalized" and be rejected.
        SetList(host, "Binds", bindings.Select(b => (JsonNode?)b));
        SetList(host, "Mounts", mountSpecs);
        if (change.HostPort.Length > 0)
        {
            var key = change.ContainerPort + "/tcp";
            var exposed = config["ExposedPorts"].O() ?? [];
            var ports = host["PortBindings"].O() ?? [];
            exposed[key] = new JsonObject();
            ports[key] = new JsonArray(new JsonObject { ["HostIp"] = "127.0.0.1", ["HostPort"] = change.HostPort });
            config["ExposedPorts"] = exposed.Parent is null ? exposed : exposed.DeepClone();
            host["PortBindings"] = ports.Parent is null ? ports : ports.DeepClone();
        }
        if (change.Variable.Length > 0)
        {
            var env = config["Env"].Strings().Where(e => !e.StartsWith(change.Variable + "=", StringComparison.Ordinal)).ToList();
            env.Add(change.Variable + "=" + change.Value);
            config["Env"] = new JsonArray(env.Select(e => (JsonNode?)e).ToArray());
        }
        var image = Text(await Cli.RunAsync("docker", [.. prefix, "commit", "--message", "ContainerManager snapshot of " + item.Name, item.Id.Uid],
            timeout: TimeSpan.FromMinutes(3), cancellation: cancellation)).Trim();
        if (!image.StartsWith("sha256:", StringComparison.Ordinal)) throw new Failure("Snapshot Docker non confermato.");
        config["Image"] = image;
        config["HostConfig"] = host;

        // Until the names are swapped, the snapshot and the staged copy are ours and
        // unused: remove them on any failure so a rejected edit leaves nothing behind.
        string? created = null;
        var keepForManualRestore = false;
        try
        {
            created = await CreateStagedAsync(config, staging, endpoint, prefix, cancellation) ?? throw new Failure("Creazione della copia non confermata.");
            // Inspect the staged copy before either public name changes. Docker may
            // normalize or discard a field even after accepting the create request.
            var staged = Json.ParseObjects(await Cli.RunAsync("docker", [.. prefix, "inspect", "--type", "container", created], cancellation: cancellation)).FirstOrDefault();
            if (staged?["Config"] is not JsonObject stagedConfig || staged["HostConfig"] is not JsonObject stagedHost)
                throw new Failure("Ispezione della copia non disponibile.");
            var expectedConfig = (JsonObject)config.DeepClone();
            expectedConfig.Remove("HostConfig");
            // Docker 29 returns false for the default (null) OOM-killer opt-out on API creation.
            if (host["OomKillDisable"] is null && stagedHost["OomKillDisable"].B() == false) host["OomKillDisable"] = false;
            var fields = DifferingFields(expectedConfig, stagedConfig, "Config").Concat(DifferingFields(host, stagedHost, "HostConfig")).ToList();
            if (fields.Count > 0) throw new Failure("Il motore ha modificato impostazioni della copia (" + string.Join(", ", fields.Take(4)) + ").");
            var current = await ConfigurationAsync(item, cancellation);
            if (current.Limitation is not null || !JsonNode.DeepEquals(current.Raw, fresh.Raw)) throw new Failure("L’originale è cambiato durante la modifica.");
            // From here on the swap must not be interrupted halfway.
            await Cli.RunAsync("docker", [.. prefix, "rename", item.Id.Uid, backup]);
            try
            {
                await Cli.RunAsync("docker", [.. prefix, "rename", created, item.Name]);
            }
            catch (Failure)
            {
                try
                {
                    await Cli.RunAsync("docker", [.. prefix, "rename", item.Id.Uid, item.Name]);
                }
                catch (Failure)
                {
                    // Both names are now in an unexpected state: keep every container for the user.
                    keepForManualRestore = true;
                    throw new Failure("Ripristino manuale necessario: originale " + backup + ", copia " + staging + ".");
                }
                throw;
            }
            return backup;
        }
        catch (Exception error) when (!keepForManualRestore)
        {
            if (created is not null) await Quietly(() => Cli.RunAsync("docker", [.. prefix, "rm", created]));
            await Quietly(() => Cli.RunAsync("docker", [.. prefix, "image", "rm", image]));
            var reason = error is OperationCanceledException ? "Modifica interrotta." : error.Message;
            throw new Failure(reason + " Copia e snapshot rimossi, originale invariato.");
        }
    }

    private static async Task Quietly(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Failure)
        {
        }
    }

    /// <summary>
    /// Creates the stopped copy through the Docker Engine API on the local endpoint: the
    /// named pipe on Windows, the Unix socket elsewhere (curl --unix-socket in the macOS app).
    /// </summary>
    private static async Task<string?> CreateStagedAsync(JsonObject config, string name, string endpoint, IReadOnlyList<string> prefix, CancellationToken cancellation)
    {
        var version = Text(await Cli.RunAsync("docker", [.. prefix, "version", "--format", "{{.Server.APIVersion}}"], cancellation: cancellation)).Trim();
        if (!Regex.IsMatch(version, @"^[0-9]+\.[0-9]+$")) throw new Failure("Versione API Docker non valida.");
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                if (OperatingSystem.IsWindows())
                {
                    var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(10_000, token);
                    return pipe;
                }
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        using var body = new StringContent(config.ToJsonString(), Encoding.UTF8);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await client.PostAsync($"http://localhost/v{version}/containers/create?name={Uri.EscapeDataString(name)}", body, cancellation);
        var text = await response.Content.ReadAsByteArrayAsync(cancellation);
        if (!response.IsSuccessStatusCode)
            throw new Failure("Docker ha rifiutato la copia: " + Cli.Redact(Encoding.UTF8.GetString(text).Trim()));
        return Json.ParseObject(text)["Id"].S() is { Length: 64 } id ? id : null;
    }

    /// <summary>
    /// Treats null, missing keys, empty lists and empty objects as the same value,
    /// as Docker does when it stores a create request.
    /// </summary>
    internal static JsonNode? Normalized(JsonNode? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonObject dict:
                var kept = new JsonObject();
                foreach (var (key, child) in dict)
                {
                    if (Normalized(child) is { } normal) kept[key] = normal;
                }
                return kept.Count == 0 ? null : kept;
            case JsonArray list:
                return list.Count == 0 ? null : new JsonArray(list.Select(Normalized).ToArray());
            default:
                return value.DeepClone();
        }
    }

    /// <summary>Names of the top-level fields whose normalized values differ.</summary>
    internal static List<string> DifferingFields(JsonObject expected, JsonObject actual, string prefix) =>
        expected.Select(p => p.Key).Union(actual.Select(p => p.Key)).Order(StringComparer.Ordinal)
            .Where(key => !JsonNode.DeepEquals(Normalized(expected[key]), Normalized(actual[key])))
            .Select(key => prefix + "." + key).ToList();

    private static void SetList(JsonObject target, string key, IEnumerable<JsonNode?> values)
    {
        var list = values.ToArray();
        if (list.Length == 0 && target[key] is null) return;
        target[key] = new JsonArray(list.Select(v => v?.Parent is null ? v : v.DeepClone()).ToArray());
    }
}
