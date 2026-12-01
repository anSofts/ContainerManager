// Adapted from Podman Desktop, packages/api/src/container-info.ts and container-inspect-info.ts.
// Copyright (C) 2022 Red Hat, Inc. SPDX-License-Identifier: Apache-2.0
using System.Text;
using System.Text.Json.Nodes;

namespace ContainerManager.Core;

public static partial class Backend
{
    private static string Text(byte[] data) => Encoding.UTF8.GetString(data);

    private static List<string> Lines(byte[] data) =>
        Text(data).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    public static async Task<List<string>> ContextsAsync(Engine engine, CancellationToken cancellation = default)
    {
        var args = engine switch
        {
            Engine.Docker => new[] { "context", "ls", "--format", "{{.Name}}" },
            Engine.Podman => ["system", "connection", "list", "--format", "{{.Name}}"],
            _ => ["config", "get-contexts", "-o", "name"],
        };
        var names = Lines(await Cli.RunAsync(engine.Command(), args, cancellation: cancellation));
        // Native Podman (Linux) needs no connection: offer the local service first.
        if (engine == Engine.Podman && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) names.Insert(0, Scope.LocalPodman);
        return names;
    }

    /// <summary>
    /// The context the user's own CLI currently points at, so the app opens on the same
    /// engine or cluster the user expects. It is only read, never changed.
    /// </summary>
    public static async Task<string?> CurrentContextAsync(Engine engine, CancellationToken cancellation = default)
    {
        try
        {
            // On Linux the podman CLI uses the local service unless told otherwise.
            if (engine == Engine.Podman && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return Scope.LocalPodman;
            if (engine == Engine.Podman)
            {
                var rows = Lines(await Cli.RunAsync("podman", ["system", "connection", "list", "--format", "{{.Name}} {{.Default}}"], cancellation: cancellation));
                return rows.Select(row => row.Split(' ')).FirstOrDefault(parts => parts.Length == 2 && parts[1] == "true")?[0];
            }
            var args = engine == Engine.Docker ? new[] { "context", "show" } : ["config", "current-context"];
            var name = Text(await Cli.RunAsync(engine.Command(), args, cancellation: cancellation)).Trim();
            return name.Length == 0 ? null : name;
        }
        catch (Failure)
        {
            return null;
        }
    }

    public static async Task<List<Resource>> ListAsync(Scope scope, CancellationToken cancellation = default)
    {
        if (scope.Context.Length == 0) throw new Failure("Seleziona un contesto.");
        switch (scope.Engine)
        {
            case Engine.Kubernetes:
                if (scope.Namespace.Length == 0) throw new Failure("Seleziona contesto e namespace.");
                return KubeRows(await Cli.RunAsync("kubectl", [.. scope.KubeRequest, "get", "pods,deployments", "-o", "json"], cancellation: cancellation), scope);
            case Engine.Podman:
                return PodmanRows(await Cli.RunAsync("podman", [.. scope.EngineArgs, "ps", "-a", "--format", "json"], cancellation: cancellation), scope);
            default:
                return DockerRows(await Cli.RunAsync("docker", [.. scope.EngineArgs, "ps", "-a", "--no-trunc", "--format", "{{json .}}"], cancellation: cancellation), scope);
        }
    }

    internal static List<Resource> DockerRows(byte[] data, Scope scope) =>
        Lines(data).Select(line =>
        {
            var row = Json.ParseObject(Encoding.UTF8.GetBytes(line));
            if (row["ID"].S() is not { } uid || row["Names"].S() is not { } name) throw new Failure("Elenco Docker incompatibile.");
            return new Resource(new ResourceId(scope, "container", uid), name, row["State"].S() ?? "", row["Image"].S() ?? "");
        }).ToList();

    internal static List<Resource> PodmanRows(byte[] data, Scope scope) =>
        Json.ParseObjects(data).Select(row =>
        {
            var name = row["Names"].Strings().FirstOrDefault() ?? row["Names"].S();
            if (row["Id"].S() is not { Length: > 0 } uid || name is null) throw new Failure("Elenco Podman incompatibile.");
            return new Resource(new ResourceId(scope, "container", uid), name, row["State"].S() ?? "", row["Image"].S() ?? "");
        }).ToList();

    public static async Task ActAsync(string action, Resource item, CancellationToken cancellation = default)
    {
        if (action is not ("start" or "stop" or "restart")) throw new Failure("Operazione sconosciuta.");
        if (!item.Id.Scope.Engine.RunsContainers()) throw new Failure("Azione non disponibile per Kubernetes.");
        await Cli.RunAsync(item.Id.Scope.Engine.Command(), [.. item.Id.Scope.EngineArgs, action, item.Id.Uid],
            timeout: TimeSpan.FromSeconds(90), cancellation: cancellation);
    }

    /// <summary>Inspects one container of Docker or Podman, checking that it is still the same one.</summary>
    internal static async Task<JsonObject> InspectAsync(Resource item, CancellationToken cancellation)
    {
        var scope = item.Id.Scope;
        var data = await Cli.RunAsync(scope.Engine.Command(), [.. scope.EngineArgs, "inspect", "--type", "container", item.Id.Uid], cancellation: cancellation);
        return Json.ParseObjects(data).FirstOrDefault() ?? throw new Failure("Risorsa assente.");
    }

    /// <summary>Values of variables with a sensitive name, so log lines that print them are masked.</summary>
    private static IEnumerable<string> SecretValues(IEnumerable<string> environment) =>
        environment.Select(entry => entry.Split('=', 2)).Where(parts => parts.Length == 2 && Cli.Redact(parts[0]) != parts[0]).Select(parts => parts[1]);

    public static async Task LogsAsync(Resource item, string container, Action<string> receive, CancellationToken cancellation = default)
    {
        var scope = item.Id.Scope;
        var secrets = new List<string>();
        if (scope.Engine == Engine.Kubernetes)
        {
            var resource = await KubeObjectAsync(item, cancellation);
            var spec = resource["spec"].O() ?? [];
            var pod = item.Id.Kind == "pod" ? spec : spec["template"]?["spec"].O() ?? [];
            foreach (var key in new[] { "containers", "initContainers", "ephemeralContainers" })
            {
                var target = pod[key].Objects().FirstOrDefault(entry => entry["name"].S() == container);
                foreach (var env in target?["env"].Objects() ?? [])
                {
                    if (env["name"].S() is { } name && Cli.Redact(name) != name && env["value"].S() is { } value) secrets.Add(value);
                }
            }
            if (!item.Containers.Contains(container)) throw new Failure("Seleziona un container per i log.");
            await Cli.RunAsync("kubectl", [.. scope.KubeArgs, "logs", item.Id.Kind + "/" + item.Name, "-c", container, "--tail=100", "--follow"],
                timeout: Timeout.InfiniteTimeSpan, secrets: secrets, stream: receive, cancellation: cancellation);
            return;
        }
        var row = await InspectAsync(item, cancellation);
        secrets.AddRange(SecretValues(row["Config"]?["Env"].Strings() ?? []));
        await Cli.RunAsync(scope.Engine.Command(), [.. scope.EngineArgs, "logs", "--tail", "100", "--follow", item.Id.Uid],
            timeout: Timeout.InfiniteTimeSpan, secrets: secrets, stream: receive, cancellation: cancellation);
    }
}
