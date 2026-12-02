using System.Text.Json.Nodes;

namespace ContainerManager.Core;

public static partial class Backend
{
    public static async Task<List<string>> NamespacesAsync(string context, CancellationToken cancellation = default)
    {
        var data = await Cli.RunAsync("kubectl", ["--context", context, "--request-timeout=15s", "get", "namespaces", "-o", "json"], cancellation: cancellation);
        var rows = Json.ParseObject(data)["items"].A() ?? throw new Failure(Messages.NamespaceListIncompatible);
        return rows.Select(row => row?["metadata"]?["name"].S()).OfType<string>().ToList();
    }

    internal static List<Resource> KubeRows(byte[] data, Scope scope)
    {
        var items = Json.ParseObject(data)["items"].A() ?? throw new Failure(Messages.KubernetesResponseIncompatible);
        return items.Select(node =>
        {
            var entry = node.O();
            var meta = entry?["metadata"].O();
            var kind = entry?["kind"].S()?.ToLowerInvariant();
            if (meta?["uid"].S() is not { } uid || meta["name"].S() is not { } name || kind is not ("pod" or "deployment")
                || meta["namespace"].S() != scope.Namespace)
                throw new Failure(Messages.KubernetesIdentityIncomplete);
            var spec = entry!["spec"].O() ?? [];
            var status = entry["status"].O() ?? [];
            var pod = kind == "pod" ? spec : spec["template"]?["spec"].O() ?? [];
            var containers = pod["containers"].Objects().Concat(pod["initContainers"].Objects()).Concat(pod["ephemeralContainers"].Objects()).ToList();
            var replicas = spec["replicas"].I() ?? 0;
            var ready = kind == "deployment" ? status["readyReplicas"].I() ?? 0 : (int?)null;
            var state = status["phase"].S() ?? Localized.F(Messages.ReadyReplicas, ready ?? 0, replicas);
            return new Resource(new ResourceId(scope, kind, uid), name, state,
                string.Join(", ", containers.Select(c => c["image"].S()).OfType<string>()))
            {
                Containers = containers.Select(c => c["name"].S()).OfType<string>().ToList(),
                Replicas = replicas,
                Ready = ready,
            };
        }).ToList();
    }

    internal static async Task<JsonObject> KubeObjectAsync(Resource item, CancellationToken cancellation)
    {
        var result = Json.ParseObject(await Cli.RunAsync("kubectl", [.. item.Id.Scope.KubeRequest, "get", item.Id.Kind, item.Name, "-o", "json"], cancellation: cancellation));
        if (result["metadata"]?["uid"].S() != item.Id.Uid) throw new Failure(Messages.ResourceReplaced);
        return result;
    }

    public static async Task ScaleAsync(Resource item, int count, CancellationToken cancellation = default)
    {
        if (item.Id.Kind != "deployment" || count < 0) throw new Failure(Messages.InvalidReplicas);
        // Status reconciliation also advances resourceVersion. Retry only that
        // conflict, rechecking UID and the user's original replica count each time.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var current = await KubeObjectAsync(item, cancellation);
            if (current["spec"]?["replicas"].I() != item.Replicas || current["metadata"]?["resourceVersion"].S() is not { } version)
                throw new Failure(Messages.DeploymentChanged);
            try
            {
                await Cli.RunAsync("kubectl", [.. item.Id.Scope.KubeRequest, "scale", "deployment/" + item.Name, $"--replicas={count}",
                    $"--current-replicas={item.Replicas}", "--resource-version=" + version], cancellation: cancellation);
                return;
            }
            catch (Failure error) when (attempt < 3 && error.Message.Contains("Expected resource version"))
            {
                await Task.Delay(200, cancellation);
            }
        }
    }
}
