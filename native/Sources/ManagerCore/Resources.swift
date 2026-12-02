// Adapted from Podman Desktop, packages/api/src/container-info.ts and container-inspect-info.ts.
// Copyright (C) 2022 Red Hat, Inc. SPDX-License-Identifier: Apache-2.0
import Foundation

public enum Engine: String, CaseIterable, Identifiable {
    case docker = "Docker", apple = "Apple Container", kube = "Kubernetes"
    public var id: Self { self }
    public var command: String { switch self { case .docker: return "docker"; case .apple: return "container"; case .kube: return "kubectl" } }
}
public struct Scope: Hashable {
    public let engine: Engine
    public var context: String
    public var namespace: String
    public init(_ engine: Engine, _ context: String = "", _ namespace: String = "") {
        self.engine = engine; self.context = context; self.namespace = namespace
    }
    public var title: String { [engine.rawValue, context, namespace].filter { !$0.isEmpty }.joined(separator: " › ") }
}
public struct ResourceID: Hashable {
    public let scope: Scope
    public let kind: String
    public let uid: String
}
public struct Resource: Identifiable {
    public let id: ResourceID
    public let name: String
    public let state: String
    public let image: String
    public var containers: [String] = []
    public var generation = ""
    public var replicas: Int = 0
}
public typealias Object = [String: Any]
func object(_ data: Data) throws -> Object {
    guard let value = try JSONSerialization.jsonObject(with: data) as? Object else { throw Failure("Unexpected JSON format.") }
    return value
}
public enum Backend {
    public static func contexts(_ engine: Engine) async throws -> [String] {
        if engine == .apple {
            let help = try await CLI.run("container", ["list", "--help"])
            guard String(decoding: help, as: UTF8.self).contains("--format") else { throw Failure("The Apple CLI has no JSON list.") }
            return [String(localized: "Local")]
        }
        if engine == .kube {
            let data = try await CLI.run("kubectl", ["config", "get-contexts", "-o", "name"])
            return String(decoding: data, as: UTF8.self).split(separator: "\n").map(String.init)
        }
        let data = try await CLI.run("docker", ["context", "ls", "--format", "{{.Name}}"])
        return String(decoding: data, as: UTF8.self).split(separator: "\n").map(String.init)
    }
    /// The context the user's own CLI currently points at, so the app opens on the same
    /// engine or cluster the user expects. It is only read, never changed.
    public static func currentContext(_ engine: Engine) async -> String? {
        let args: [String]
        switch engine {
        case .docker: args = ["context", "show"]
        case .kube: args = ["config", "current-context"]
        case .apple: return nil
        }
        guard let data = try? await CLI.run(engine.command, args) else { return nil }
        let name = String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        return name.isEmpty ? nil : name
    }
    public static func list(_ scope: Scope) async throws -> [Resource] {
        if scope.engine == .apple {
            return try appleRows(await CLI.run("container", ["list", "--all", "--format", "json"]), scope)
        }
        if scope.engine == .kube {
            guard !scope.context.isEmpty, !scope.namespace.isEmpty else { throw Failure("Select a context and a namespace.") }
            return try kubeRows(await CLI.run("kubectl", scope.kubeRequest + ["get","pods,deployments","-o","json"]), scope)
        }
        let data = try await CLI.run("docker", ["--context", scope.context, "ps", "-a", "--no-trunc", "--format", "{{json .}}"])
        return try data.split(separator: 10).map { line in
            let row = try object(Data(line))
            guard let uid = row["ID"] as? String, let name = row["Names"] as? String else { throw Failure("Unexpected Docker list format.") }
            return Resource(id: .init(scope: scope, kind: "container", uid: uid), name: name, state: row["State"] as? String ?? "", image: row["Image"] as? String ?? "")
        }
    }
    public static func act(_ action: String, _ item: Resource) async throws {
        guard ["start","stop","restart"].contains(action) else { throw Failure("Unknown operation.") }
        if item.id.scope.engine == .apple {
            try await verifyApple(item)
            if action == "restart" {
                if item.state == "running" { _ = try await CLI.run("container", ["stop",item.name], timeout: 90) }
                try await verifyApple(item)
                _ = try await CLI.run("container", ["start",item.name], timeout: 90)
            } else { _ = try await CLI.run("container", [action,item.name], timeout: 90) }
            return
        }
        guard item.id.scope.engine == .docker else { throw Failure("Action not available for Kubernetes.") }
        _ = try await CLI.run("docker", ["--context",item.id.scope.context,action,item.id.uid], timeout: 90)
    }
    public static func logs(_ item: Resource, container: String, receive: @escaping (String) -> Void) async throws {
        var secrets: [String] = []
        if item.id.scope.engine != .kube {
            let args = item.id.scope.engine == .docker ? ["--context",item.id.scope.context,"inspect",item.id.uid] : ["inspect",item.name]
            let data = try await CLI.run(item.id.scope.engine.command,args)
            guard let row = try objects(data).first else { throw Failure("Resource not found.") }
            let process = (row["configuration"] as? Object)?["initProcess"] as? Object
            let env = (row["Config"] as? Object)?["Env"] as? [String] ?? process?["environment"] as? [String] ?? []
            secrets = env.compactMap { entry in
                let parts = entry.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
                guard parts.count == 2, CLI.redact(String(parts[0])) != String(parts[0]) else { return nil }
                return String(parts[1])
            }
        }
        if item.id.scope.engine == .apple {
            try await verifyApple(item)
            let help = String(decoding: try await CLI.run("container", ["logs","--help"]), as: UTF8.self)
            guard help.contains("--follow"), help.contains("-n ") else { throw Failure("The Apple CLI does not support bounded log streaming.") }
            _ = try await CLI.run("container", ["logs","-n","100","--follow",item.name], timeout: .infinity, secrets: secrets, stream: receive)
            return
        }
        if item.id.scope.engine == .kube {
            let resource = try await kubeObject(item)
            let spec = resource["spec"] as? Object ?? [:]
            let pod = item.id.kind == "pod" ? spec : (spec["template"] as? Object)?["spec"] as? Object ?? [:]
            for key in ["containers","initContainers","ephemeralContainers"] {
                let target = (pod[key] as? [Object] ?? []).first { $0["name"] as? String == container }
                for env in target?["env"] as? [Object] ?? [] {
                    if let name = env["name"] as? String, CLI.redact(name) != name, let value = env["value"] as? String { secrets.append(value) }
                }
            }
            guard item.containers.contains(container) else { throw Failure("Select a container for the logs.") }
            _ = try await CLI.run("kubectl", item.id.scope.kubeArgs + ["logs",item.id.kind + "/" + item.name,"-c",container,"--tail=100","--follow"], timeout: .infinity, secrets: secrets, stream: receive)
            return
        }
        _ = try await CLI.run("docker", ["--context",item.id.scope.context,"logs","--tail","100","--follow",item.id.uid], timeout: .infinity, secrets: secrets, stream: receive)
    }
}

public final class LogBuffer: @unchecked Sendable {
    private let lock = NSLock()
    private var data = Data()
    private var version = 0
    public let capacity: Int
    public func append(_ text: String) {
        lock.lock(); defer { lock.unlock() }
        data.append(contentsOf: text.utf8.suffix(capacity))
        if data.count > capacity {
            var kept = Data(data.suffix(capacity))
            // Drop the partial first line (and any split UTF-8 sequence) when a line
            // break is close to the cut, so the view never starts mid-character.
            if let newline = kept.prefix(4096).firstIndex(of: 10) { kept = Data(kept[kept.index(after: newline)...]) }
            data = kept
        }
        version &+= 1
    }
    public func snapshot() -> String {
        lock.lock(); defer { lock.unlock() }
        return String(decoding: data, as: UTF8.self)
    }
    /// Returns a change counter with the text so callers can skip identical refreshes
    /// without comparing up to `capacity` bytes on every tick.
    public func versioned() -> (Int, String) {
        lock.lock(); defer { lock.unlock() }
        return (version, String(decoding: data, as: UTF8.self))
    }
    public init(capacity: Int = 65536) { self.capacity = capacity }
}
