import Foundation

/// What the user asks for when creating a container. Only plain values: the argument
/// list is built here, never through a shell.
public struct NewContainer {
    public struct Port: Identifiable { public let id = UUID(); public var host = "", container = "", udp = false; public init() {} }
    public struct Variable: Identifiable { public let id = UUID(); public var name = "", value = ""; public init() {} }
    public struct Volume: Identifiable { public let id = UUID(); public var source = "", target = "", readOnly = false; public init() {} }

    public var image = ""
    public var name = ""
    public var ports: [Port] = []
    public var variables: [Variable] = []
    public var volumes: [Volume] = []
    /// Publish ports on 127.0.0.1 only (default), instead of every network interface.
    public var localOnly = true
    public var start = true
    /// Optional command and arguments, split like a shell would but never run by one.
    public var command = ""
    public init() {}

    /// Splits `command` on spaces, honouring single and double quotes and backslashes.
    public static func arguments(_ text: String) throws -> [String] {
        var args: [String] = [], current = "", quote: Character?, escaping = false, started = false
        for char in text {
            if escaping { current.append(char); escaping = false; continue }
            if char == "\\" && quote != "'" { escaping = true; started = true; continue }
            if let q = quote {
                if char == q { quote = nil } else { current.append(char) }
            } else if char == "'" || char == "\"" {
                quote = char; started = true
            } else if char == " " || char == "\t" {
                if started { args.append(current); current = ""; started = false }
            } else { current.append(char); started = true }
        }
        guard quote == nil, !escaping else { throw Failure("Comando non valido: virgolette non chiuse.") }
        if started { args.append(current) }
        return args
    }

    /// Label set on everything the app creates, so it can be recognised later.
    public static let label = "it.ansofts.created-by=ContainerManager"

    public func validate() throws {
        _ = try Self.arguments(command)
        let ref = image.trimmingCharacters(in: .whitespaces)
        guard !ref.isEmpty, !ref.hasPrefix("-"), ref.rangeOfCharacter(from: .whitespacesAndNewlines) == nil,
              ref.range(of: #"^[A-Za-z0-9][A-Za-z0-9._/:@+-]*$"#, options: .regularExpression) != nil else {
            throw Failure("Indica un’immagine valida, per esempio nginx:alpine.")
        }
        if !name.isEmpty, name.range(of: #"^[a-zA-Z0-9][a-zA-Z0-9_.-]*$"#, options: .regularExpression) == nil {
            throw Failure("Il nome può contenere lettere, cifre, punto, trattino e trattino basso.")
        }
        var hostPorts = Set<String>()
        for port in ports where !(port.host.isEmpty && port.container.isEmpty) {
            guard UInt16(port.host).map({ $0 > 0 }) == true, UInt16(port.container).map({ $0 > 0 }) == true else {
                throw Failure("Le porte devono essere comprese tra 1 e 65535.")
            }
            guard hostPorts.insert(port.host + (port.udp ? "/udp" : "/tcp")).inserted else { throw Failure("La porta host \(port.host) è indicata due volte.") }
        }
        var names = Set<String>()
        for variable in variables where !(variable.name.isEmpty && variable.value.isEmpty) {
            guard variable.name.range(of: "^[A-Za-z_][A-Za-z0-9_]*$", options: .regularExpression) != nil,
                  !variable.value.contains("\n"), !variable.value.contains("\0") else {
                throw Failure("Variabile «\(variable.name)» non valida: nome alfanumerico, valore su una sola riga.")
            }
            guard names.insert(variable.name).inserted else { throw Failure("La variabile \(variable.name) è indicata due volte.") }
        }
        for volume in volumes where !(volume.source.isEmpty && volume.target.isEmpty) {
            let named = volume.source.range(of: "^[a-zA-Z0-9][a-zA-Z0-9_.-]*$", options: .regularExpression) != nil
            let bind = volume.source.hasPrefix("/")
            guard named || bind, !volume.source.contains(","), !volume.source.contains("\n") else {
                throw Failure("Sorgente del volume non valida: un nome di volume o un percorso assoluto del Mac.")
            }
            if bind {
                var directory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: volume.source, isDirectory: &directory) else {
                    throw Failure("La cartella \(volume.source) non esiste su questo Mac.")
                }
            }
            guard volume.target.hasPrefix("/"), volume.target != "/", !volume.target.contains(","), !volume.target.contains(":"),
                  !volume.target.split(separator: "/").contains("..") else {
                throw Failure("La destinazione del volume deve essere un percorso assoluto nel container.")
            }
        }
    }

    var activePorts: [Port] { ports.filter { !($0.host.isEmpty && $0.container.isEmpty) } }
    var activeVariables: [Variable] { variables.filter { !($0.name.isEmpty && $0.value.isEmpty) } }
    var activeVolumes: [Volume] { volumes.filter { !($0.source.isEmpty && $0.target.isEmpty) } }

    /// Lines for an env file. Values never appear on a command line, where other local
    /// users could read them with `ps`.
    var envFile: String { activeVariables.map { $0.name + "=" + $0.value }.joined(separator: "\n") + "\n" }

    /// `create` arguments for the engine, without the leading `--context` and with the
    /// env file path supplied by the caller.
    func createArguments(engine: Engine, envFile path: String?) -> [String] {
        var args = ["create"]
        if !name.isEmpty { args += ["--name", name] }
        args += ["--label", Self.label]
        for port in activePorts {
            let ip = localOnly ? "127.0.0.1:" : ""
            args += ["--publish", ip + port.host + ":" + port.container + (port.udp ? "/udp" : "/tcp")]
        }
        if let path { args += ["--env-file", path] }
        for volume in activeVolumes {
            if engine == .docker {
                let type = volume.source.hasPrefix("/") ? "bind" : "volume"
                args += ["--mount", "type=\(type),source=\(volume.source),target=\(volume.target)" + (volume.readOnly ? ",readonly" : "")]
            } else {
                // Apple Container's --mount uses its own types; -v covers bind paths and named volumes.
                args += ["--volume", volume.source + ":" + volume.target + (volume.readOnly ? ":ro" : "")]
            }
        }
        // The image is always last and never starts with "-", so it cannot be read as an option.
        args.append(image.trimmingCharacters(in: .whitespaces))
        args += (try? Self.arguments(command)) ?? []
        return args
    }
}

extension Backend {
    /// Creates (and optionally starts) a container. Image download progress and engine
    /// output stream to `progress`. Returns the container ID printed by the engine.
    public static func create(_ request: NewContainer, in scope: Scope, progress: @escaping (String) -> Void) async throws -> String {
        guard scope.engine != .kube else { throw Failure("Per Kubernetes crea le risorse con un manifest.") }
        try request.validate()
        let docker = scope.engine == .docker
        let prefix = docker ? ["--context", scope.context] : []

        // Refuse occupied host ports before anything is created.
        for port in request.activePorts {
            if docker { try await ensurePortFree(port.host, context: scope.context, excluding: "") }
            else if !hostPortAvailable(UInt16(port.host) ?? 0) {
                throw Failure("La porta 127.0.0.1:\(port.host) è già in uso su questo Mac. Nulla è stato modificato.")
            }
        }
        if !docker, !request.activeVariables.isEmpty {
            let help = String(decoding: try await CLI.run("container", ["create", "--help"]), as: UTF8.self)
            guard help.contains("--env-file") else { throw Failure("Questa versione di Apple Container non supporta --env-file.") }
        }

        var envPath: String?
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("cm-create-" + UUID().uuidString)
        if !request.activeVariables.isEmpty {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            let file = dir.appendingPathComponent("env")
            guard FileManager.default.createFile(atPath: file.path, contents: Data(request.envFile.utf8), attributes: [.posixPermissions: 0o600]) else {
                throw Failure("Impossibile preparare le variabili d’ambiente.")
            }
            envPath = file.path
        }
        defer { try? FileManager.default.removeItem(at: dir) }

        // Stream the output: the engine downloads a missing image first, which can take
        // minutes. The last line printed is the new container's ID.
        let lines = LogBuffer(capacity: 16_384)
        let secrets = request.activeVariables.map(\.value).filter { $0.count >= 4 }
        progress("Creazione da " + request.image + "…\n")
        _ = try await CLI.run(scope.engine.command, prefix + request.createArguments(engine: scope.engine, envFile: envPath),
                              timeout: 1800, secrets: secrets) { chunk in lines.append(chunk); progress(chunk) }
        guard let id = createdID(lines.snapshot(), engine: scope.engine, name: request.name) else {
            throw Failure("Il motore non ha restituito l’identificativo del nuovo container. Aggiorna l’elenco per verificarlo.")
        }
        if request.start {
            progress("Avvio…\n")
            _ = try await CLI.run(scope.engine.command, prefix + ["start", id], timeout: 120)
        }
        progress("Fatto.\n")
        return id
    }

    /// The ID is the last non-empty output line: a 64-hex ID for Docker, the container
    /// name for Apple Container.
    static func createdID(_ output: String, engine: Engine, name: String) -> String? {
        guard let last = output.split(separator: "\n").map({ $0.trimmingCharacters(in: .whitespaces) }).last(where: { !$0.isEmpty }) else { return nil }
        if engine == .docker { return last.range(of: "^[0-9a-f]{64}$", options: .regularExpression) != nil ? last : nil }
        if !name.isEmpty { return last == name ? last : nil }
        return last.range(of: #"^[a-zA-Z0-9][a-zA-Z0-9_.-]*$"#, options: .regularExpression) != nil ? last : nil
    }
}
