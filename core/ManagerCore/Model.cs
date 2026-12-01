// Adapted from Podman Desktop, packages/api/src/container-info.ts and container-inspect-info.ts.
// Copyright (C) 2022 Red Hat, Inc. SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;

namespace ContainerManager.Core;

/// <summary>Error shown to the user as is, already in Italian.</summary>
public sealed class Failure(string message) : Exception(message);

/// <summary>
/// Container engines available on Windows. Podman takes the place that Apple Container
/// has in the macOS app: a second local engine with a Docker-compatible CLI.
/// </summary>
public enum Engine { Docker, Podman, Kubernetes }

public static class Engines
{
    public static IReadOnlyList<Engine> All { get; } = [Engine.Docker, Engine.Podman, Engine.Kubernetes];

    public static string Title(this Engine engine) => engine switch
    {
        Engine.Docker => "Docker",
        Engine.Podman => "Podman",
        _ => "Kubernetes",
    };

    public static string Command(this Engine engine) => engine switch
    {
        Engine.Docker => "docker",
        Engine.Podman => "podman",
        _ => "kubectl",
    };

    /// <summary>Docker and Podman share the same container commands and inspect format.</summary>
    public static bool RunsContainers(this Engine engine) => engine != Engine.Kubernetes;
}

public sealed record Scope(Engine Engine, string Context = "", string Namespace = "")
{
    public string Title => string.Join(" › ", new[] { Engine.Title(), Context, Namespace }.Where(s => s.Length > 0));

    /// <summary>
    /// Podman on Linux runs without a machine: this pseudo-connection uses the local
    /// service of the current user, with no <c>--connection</c> option.
    /// </summary>
    public const string LocalPodman = "Locale";

    /// <summary>Global options that pin every command to the selected context or connection.</summary>
    public IReadOnlyList<string> EngineArgs => Engine switch
    {
        Engine.Docker => ["--context", Context],
        Engine.Podman when Context == LocalPodman => [],
        Engine.Podman => ["--connection", Context],
        _ => KubeArgs,
    };

    public IReadOnlyList<string> KubeArgs => ["--context", Context, "--namespace", Namespace];

    /// <summary>
    /// One-shot requests fail fast on an unreachable cluster instead of waiting for the
    /// 30 s process timeout. Never used for <c>logs --follow</c>, which must stay open.
    /// </summary>
    public IReadOnlyList<string> KubeRequest => [.. KubeArgs, "--request-timeout=15s"];
}

public sealed record ResourceId(Scope Scope, string Kind, string Uid);

public sealed record Resource(ResourceId Id, string Name, string State, string Image)
{
    public IReadOnlyList<string> Containers { get; init; } = [];
    public int Replicas { get; init; }
}

/// <summary>Typed reads on System.Text.Json nodes that never throw on a type mismatch.</summary>
internal static class Json
{
    public static string? S(this JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static int? I(this JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    public static bool? B(this JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    public static JsonObject? O(this JsonNode? node) => node as JsonObject;

    public static JsonArray? A(this JsonNode? node) => node as JsonArray;

    public static IEnumerable<JsonObject> Objects(this JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];

    public static IEnumerable<string> Strings(this JsonNode? node) =>
        node is JsonArray array ? array.Select(S).OfType<string>() : [];

    /// <summary>Text form of a scalar, as Swift's String(describing:) would print it.</summary>
    public static string Text(this JsonNode? node) => node switch
    {
        null => "",
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => node.ToJsonString(),
    };

    public static JsonObject ParseObject(byte[] data)
    {
        try
        {
            return JsonNode.Parse(data) as JsonObject ?? throw new Failure("Formato JSON imprevisto.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new Failure("Formato JSON imprevisto.");
        }
    }

    public static List<JsonObject> ParseObjects(byte[] data)
    {
        try
        {
            var node = data.Length == 0 ? null : JsonNode.Parse(data);
            // Podman prints "null" or nothing for an empty list.
            if (node is null) return [];
            if (node is not JsonArray array || array.Any(row => row is not JsonObject)) throw new Failure("Atteso un array JSON.");
            return array.Cast<JsonObject>().ToList();
        }
        catch (System.Text.Json.JsonException)
        {
            throw new Failure("Atteso un array JSON.");
        }
    }
}
