import Foundation

public struct Configuration {
    let raw: Object
    public let ports: [String]
    public let variables: [String]
    public let mounts: [String]
    public let limitation: String?
    public let socket: String?
    /// Image reference the container was created from.
    public var image = ""
}

public struct Change {
    public var hostPort = "", containerPort = "", variable = "", value = "", volume = "", destination = ""
    public init() {}
    public var empty: Bool { [hostPort,containerPort,variable,value,volume,destination].allSatisfy(\.isEmpty) }
    public func validate() throws {
        if !hostPort.isEmpty || !containerPort.isEmpty {
            guard UInt16(hostPort).map({ $0 > 0 }) == true, UInt16(containerPort).map({ $0 > 0 }) == true else { throw Failure("Ports must be between 1 and 65535.") }
        }
        if !variable.isEmpty || !value.isEmpty {
            guard variable.range(of: "^[A-Za-z_][A-Za-z0-9_]*$", options: .regularExpression) != nil, !value.contains("\0") else { throw Failure("Invalid variable name or value.") }
        }
        if !volume.isEmpty || !destination.isEmpty {
            guard volume.range(of: "^[a-zA-Z0-9][a-zA-Z0-9_.-]*$", options: .regularExpression) != nil,
                  destination.hasPrefix("/"), destination != "/", !destination.contains(":"), !destination.split(separator: "/").contains("..") else { throw Failure("Enter a named volume and an absolute path in the container.") }
        }
        if empty { throw Failure("No change proposed.") }
    }
    public func differences(_ config: Configuration) -> [String] {
        var rows: [String] = []
        if !hostPort.isEmpty {
            let previous = config.ports.filter { $0.hasSuffix(" → "+containerPort+"/tcp") }
            rows.append((previous.isEmpty ? String(localized: "No published port") : previous.joined(separator: ", ")) + " → 127.0.0.1:"+hostPort+" → "+containerPort+"/tcp")
        }
        if !variable.isEmpty { rows.append(config.variables.contains(variable) ? String(localized: "\(variable): •••• → new value ••••") : String(localized: "\(variable): absent → ••••")) }
        if !volume.isEmpty { rows.append(String(localized: "Add volume \(volume) → \(destination) (read/write)")) }
        return rows
    }
}

extension Backend {
    public static func configuration(_ item: Resource) async throws -> Configuration {
        let docker = item.id.scope.engine == .docker
        guard docker || item.id.scope.engine == .apple else { throw Failure("Configuration managed by Kubernetes.") }
        let args = docker ? ["--context", item.id.scope.context, "inspect", "--type", "container",item.id.uid] : ["inspect",item.name]
        let data = try await CLI.run(item.id.scope.engine.command, args)
        guard let raw = try objects(data).first else { throw Failure("Configurazione assente.") }
        if !docker {
            guard try appleRows(data,item.id.scope).first?.id == item.id else { throw Failure("Apple container replaced.") }
            let config = raw["configuration"] as? Object ?? [:]
            let process = config["initProcess"] as? Object ?? [:]
            let env = process["environment"] as? [String] ?? []
            let ports = (config["publishedPorts"] as? [Object] ?? []).map { p in
                "\(p["hostAddress"] ?? "*"):\(p["hostPort"] ?? "?") → \(p["containerPort"] ?? "?")/\(p["proto"] ?? "tcp")"
            }
            let mounts = (config["mounts"] as? [Object] ?? []).map { "\($0["source"] ?? "?") → \($0["destination"] ?? "?")" }
            return Configuration(raw: raw, ports: ports, variables: keys(env), mounts: mounts,
                                 limitation: owner(config) ?? String(localized: "Apple Container: atomic rename and restore of the configuration and writable layer are not verified. The plan of changes is available."), socket: nil,
                                 image: (config["image"] as? Object)?["reference"] as? String ?? "")
        }
        guard raw["Id"] as? String == item.id.uid, let config = raw["Config"] as? Object, let host = raw["HostConfig"] as? Object else { throw Failure("Unexpected Docker inspection format.") }
        let mounts = raw["Mounts"] as? [Object] ?? []
        let entries = mounts.map { m in "\(m["Name"] ?? m["Source"] ?? "?") → \(m["Destination"] ?? "?") (\(m["RW"] as? Bool == true ? "rw" : "ro"))" }
        let ports = (host["PortBindings"] as? [String:[Object]] ?? [:]).flatMap { key, rows in
            rows.map { "\($0["HostIp"] as? String ?? ""):\($0["HostPort"] as? String ?? "") → "+key }
        }.sorted()
        let endpoint = try await CLI.run("docker", ["context","inspect",item.id.scope.context,"--format","{{.Endpoints.docker.Host}}"])
        let url = String(decoding: endpoint, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        let socket = url.hasPrefix("unix:///") ? String(url.dropFirst(7)) : nil
        var reason = owner(config)
        if reason == nil {
            if socket == nil { reason = String(localized: "The verified re-creation needs a local Unix socket.") }
            else if !["created","exited"].contains((raw["State"] as? Object)?["Status"] as? String ?? "") { reason = String(localized: "Stop the container before re-creating it.") }
            else if host["AutoRemove"] as? Bool == true || !["","no"].contains((host["RestartPolicy"] as? Object)?["Name"] as? String ?? "") { reason = String(localized: "Automatic removal or restart are incompatible with the restore.") }
            else if !["default","bridge"].contains(host["NetworkMode"] as? String ?? "") ||
                        ((raw["NetworkSettings"] as? Object)?["Networks"] as? Object ?? [:]).keys.contains(where: { $0 != "bridge" }) { reason = String(localized: "A custom network needs the original configuration.") }
            else if mounts.contains(where: { !["volume","bind"].contains($0["Type"] as? String ?? "") }) ||
                        !(host["VolumesFrom"] as? [String] ?? []).isEmpty ||
                        !(host["Links"] as? [String] ?? []).isEmpty { reason = String(localized: "Special mounts or references to other containers need a manual restore.") }
        }
        return Configuration(raw: raw, ports: ports, variables: keys(config["Env"] as? [String] ?? []), mounts: entries, limitation: reason, socket: socket,
                             image: config["Image"] as? String ?? "")
    }
    private static func keys(_ env: [String]) -> [String] {
        env.map { String($0.prefix(while: { $0 != "=" })) }.sorted()
    }
    private static func owner(_ config: Object) -> String? {
        let labels = (config["Labels"] ?? config["labels"]) as? Object ?? [:]
        if labels.keys.contains(where: { $0.hasPrefix("com.docker.compose.") }) { return String(localized: "Compose resource. Update the service in the Compose file.") }
        if labels.keys.contains(where: { $0.hasPrefix("io.kubernetes.") || $0.hasPrefix("com.docker.swarm.") }) { return String(localized: "Orchestrated resource. Update the controller’s manifest.") }
        return nil
    }
    public static func apply(_ change: Change, to item: Resource, reviewed: Configuration) async throws -> String {
        try change.validate()
        let fresh = try await configuration(item)
        if let limit = fresh.limitation { throw Failure(verbatim: limit) }
        guard let socket = fresh.socket, socket == reviewed.socket,
              (fresh.raw as NSDictionary).isEqual(to: reviewed.raw),
              var config = fresh.raw["Config"] as? Object, var host = fresh.raw["HostConfig"] as? Object else {
            throw Failure("The configuration has changed. Open the preview again.")
        }
        let prefix = ["--context",item.id.scope.context]
        let token = UUID().uuidString.lowercased()
        let backup = backupName(for: item.name, token: token), staging = "cm-staged-"+token
        if !change.hostPort.isEmpty { try await ensurePortFree(change.hostPort, context: item.id.scope.context, excluding: item.id.uid) }
        let mounts = fresh.raw["Mounts"] as? [Object] ?? []
        var bindings = host["Binds"] as? [String] ?? []
        var mountSpecs = host["Mounts"] as? [Object] ?? []
        for mount in mounts where mount["Type"] as? String == "volume" {
            guard let dest = mount["Destination"] as? String, let name = mount["Name"] as? String else { throw Failure("Volume identity cannot be verified.") }
            if let index = mountSpecs.firstIndex(where: { $0["Target"] as? String == dest }) {
                mountSpecs[index]["Source"] = name
            } else if let i = bindings.firstIndex(where: { $0 == dest || $0.hasPrefix(dest+":") }) {
                bindings[i] = name + ":" + bindings[i]
            } else if !bindings.contains(where: { $0.split(separator: ":").dropFirst().first.map(String.init) == dest }) {
                bindings.append(name + ":" + dest + (mount["RW"] as? Bool == false ? ":ro" : ":rw"))
            }
        }
        if !change.volume.isEmpty {
            guard !mounts.contains(where: { $0["Destination"] as? String == change.destination }) else { throw Failure("Destination already mounted. The existing volume is kept.") }
            _ = try await CLI.run("docker", prefix + ["volume","inspect","--format","{{.Name}}",change.volume])
            mountSpecs.append(["Type":"volume","Source":change.volume,"Target":change.destination,"VolumeOptions":["NoCopy":true]])
        }
        // Keep null lists null: Docker reports an unset list as null and a copy created
        // with [] would otherwise look "normalized" and be rejected (review R2).
        setList(&host, "Binds", bindings); setList(&host, "Mounts", mountSpecs)
        if !change.hostPort.isEmpty {
            let key = change.containerPort+"/tcp"
            var exposed = config["ExposedPorts"] as? Object ?? [:]
            var ports = host["PortBindings"] as? Object ?? [:]
            exposed[key] = Object(); ports[key] = [["HostIp":"127.0.0.1","HostPort":change.hostPort]]
            config["ExposedPorts"] = exposed; host["PortBindings"] = ports
        }
        if !change.variable.isEmpty {
            var env = config["Env"] as? [String] ?? []
            env.removeAll { $0.hasPrefix(change.variable+"=") }
            env.append(change.variable+"="+change.value); config["Env"] = env
        }
        let image = String(decoding: try await CLI.run("docker", prefix+["commit","--message","ContainerManager snapshot of "+item.name,item.id.uid], timeout: 180), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        guard image.hasPrefix("sha256:") else { throw Failure("Docker snapshot not confirmed.") }
        config["Image"] = image; config["HostConfig"] = host
        // Until the names are swapped, the snapshot and the staged copy are ours and
        // unused: remove them on any failure so a rejected edit leaves nothing behind.
        var created: String?
        var keepForManualRestore = false
        do {
            created = try await createStaged(config, name: staging, socket: socket, prefix: prefix, token: token)
            guard let newID = created else { throw Failure("Creation of the copy not confirmed.") }
            // Inspect the staged copy before either public name changes. Docker may
            // normalize or discard a field even after accepting the create request.
            let stagedData = try await CLI.run("docker",prefix+["inspect","--type","container",newID])
            guard let staged = try objects(stagedData).first, let stagedConfig = staged["Config"] as? Object,
                  let stagedHost = staged["HostConfig"] as? Object else { throw Failure("Inspection of the copy not available.") }
            let expectedConfig = config.filter { $0.key != "HostConfig" }
            // Docker 29 returns false for the default (null) OOM-killer opt-out on API creation.
            if host["OomKillDisable"] is NSNull || host["OomKillDisable"] == nil, stagedHost["OomKillDisable"] as? Bool == false {
                host["OomKillDisable"] = false
            }
            let fields = differingFields(expectedConfig, stagedConfig, prefix: "Config") + differingFields(host, stagedHost, prefix: "HostConfig")
            guard fields.isEmpty else {
                throw Failure("The engine changed settings of the copy (\(fields.prefix(4).joined(separator: ", "))).")
            }
            let current = try await configuration(item)
            guard current.limitation == nil, (current.raw as NSDictionary).isEqual(to: fresh.raw) else { throw Failure("The original changed during the edit.") }
            let rename = prefix + ["rename"]
            _ = try await CLI.run("docker",rename+[item.id.uid,backup])
            do { _ = try await CLI.run("docker",rename+[newID,item.name]) }
            catch {
                do { _ = try await CLI.run("docker",rename+[item.id.uid,item.name]) }
                catch {
                    // Both names are now in an unexpected state: keep every container for the user.
                    keepForManualRestore = true
                    throw Failure("Manual restore needed: original \(backup), copy \(staging).")
                }
                throw error
            }
            return backup
        } catch {
            if keepForManualRestore { throw error }
            if let created { _ = try? await CLI.run("docker", prefix+["rm",created]) }
            _ = try? await CLI.run("docker", prefix+["image","rm",image])
            let reason = (error as? Failure)?.message ?? error.localizedDescription
            throw Failure("\(reason) Copy and snapshot removed, original unchanged.")
        }
    }

    private static func createStaged(_ config: Object, name: String, socket: String, prefix: [String], token: String) async throws -> String? {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(token)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false, attributes: [.posixPermissions:0o700])
        defer { try? FileManager.default.removeItem(at: dir) }
        let file = dir.appendingPathComponent("create.json")
        try JSONSerialization.data(withJSONObject: config).write(to: file, options: .withoutOverwriting)
        let version = String(decoding: try await CLI.run("docker",prefix+["version","--format","{{.Server.APIVersion}}"]), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        guard version.range(of: "^[0-9]+\\.[0-9]+$", options: .regularExpression) != nil else { throw Failure("Invalid Docker API version.") }
        let response = try await CLI.run("/usr/bin/curl", ["--disable","--silent","--show-error","--fail","--noproxy","*","--unix-socket",socket,"-H","Content-Type: application/json","--data-binary","@"+file.path,"http://localhost/v"+version+"/containers/create?name="+name])
        guard let id = try object(response)["Id"] as? String, id.count == 64 else { return nil }
        return id
    }
}

/// Treats null, missing keys, empty lists and empty objects as the same value,
/// as Docker does when it stores a create request.
func normalizedJSON(_ value: Any?) -> Any? {
    switch value {
    case nil, is NSNull: return nil
    case let dict as [String: Any]:
        let kept = dict.compactMapValues { normalizedJSON($0) }
        return kept.isEmpty ? nil : kept
    case let list as [Any]:
        let kept = list.map { normalizedJSON($0) ?? NSNull() }
        return kept.isEmpty ? nil : kept
    default: return value
    }
}

/// Names of the top-level fields whose normalized values differ.
func differingFields(_ expected: Object, _ actual: Object, prefix: String) -> [String] {
    Set(expected.keys).union(actual.keys).sorted().filter { key in
        let left = normalizedJSON(expected[key]), right = normalizedJSON(actual[key])
        switch (left, right) {
        case (nil, nil): return false
        case let (l?, r?): return !(NSArray(object: l)).isEqual(to: [r])
        default: return true
        }
    }.map { prefix + "." + $0 }
}

private func setList(_ object: inout Object, _ key: String, _ value: [Any]) {
    if value.isEmpty, object[key] == nil || object[key] is NSNull { return }
    object[key] = value
}
