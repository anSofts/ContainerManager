import Foundation
import Darwin

/// Backups left by the Docker editor and the checks that protect them.
extension Backend {
    static let backupMarker = ".cm-backup-"

    static func backupName(for name: String, token: String) -> String {
        name + backupMarker + String(token.filter(\.isHexDigit).prefix(8))
    }

    /// The name the container had before an edit, when `name` is an editor backup.
    public static func backupOriginal(_ name: String) -> String? {
        guard let range = name.range(of: #"\.cm-backup-[0-9a-f]{8}$"#, options: .regularExpression),
              range.lowerBound > name.startIndex else { return nil }
        return String(name[..<range.lowerBound])
    }

    /// Fails when the host port is published by a running container of the same engine
    /// or is already bound on this Mac. Checked before any snapshot is taken, so a
    /// refused edit changes nothing (review R4).
    static func ensurePortFree(_ port: String, context: String, excluding uid: String) async throws {
        guard let number = UInt16(port), number > 0 else { throw Failure("Porta non valida.") }
        let prefix = ["--context", context]
        let ids = String(decoding: try await CLI.run("docker", prefix + ["ps","-q","--no-trunc"]), as: UTF8.self)
            .split(separator: "\n").map(String.init).filter { $0 != uid }
        if !ids.isEmpty {
            for row in try objects(await CLI.run("docker", prefix + ["inspect","--type","container"] + ids)) {
                let bindings = (row["HostConfig"] as? Object)?["PortBindings"] as? [String: [Object]] ?? [:]
                if bindings.values.joined().contains(where: { $0["HostPort"] as? String == port }) {
                    let name = (row["Name"] as? String ?? "").trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                    throw Failure("La porta \(port) è già pubblicata dal container in esecuzione «\(name)». Nessuna modifica applicata.")
                }
            }
        }
        guard hostPortAvailable(number) else {
            throw Failure("La porta 127.0.0.1:\(port) è già in uso su questo Mac. Nessuna modifica applicata.")
        }
    }

    /// True when nothing on this Mac listens on 127.0.0.1:port (or on the wildcard
    /// address). SO_REUSEADDR is deliberately not set so wildcard listeners conflict.
    static func hostPortAvailable(_ port: UInt16) -> Bool {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return false }
        defer { close(fd) }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = port.bigEndian
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        return withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) == 0 }
        }
    }

    /// Swaps an editor backup back under its original name. The container that holds
    /// that name now is kept, stopped, as `<name>.cm-replaced-…`. Both must be stopped,
    /// because they share the same volumes.
    public static func restoreBackup(_ backup: Resource) async throws -> String {
        guard backup.id.scope.engine == .docker, let original = backupOriginal(backup.name) else {
            throw Failure("Non è un backup creato dall’editor.")
        }
        let prefix = ["--context", backup.id.scope.context]
        guard let row = try objects(await CLI.run("docker", prefix + ["inspect","--type","container",backup.id.uid])).first,
              row["Id"] as? String == backup.id.uid, row["Name"] as? String == "/" + backup.name else {
            throw Failure("Backup cambiato. Aggiorna l’elenco.")
        }
        guard (row["State"] as? Object)?["Running"] as? Bool != true else { throw Failure("Ferma il backup prima di ripristinarlo.") }
        // Exact name match: `docker inspect <name>` would also accept an ID prefix.
        let pattern = "^/" + NSRegularExpression.escapedPattern(for: original) + "$"
        let holders = String(decoding: try await CLI.run("docker", prefix + ["ps","-a","--no-trunc","--filter","name="+pattern,"--format","{{.ID}} {{.State}}"]), as: UTF8.self)
            .split(separator: "\n").map { $0.split(separator: " ").map(String.init) }
        guard holders.count <= 1 else { throw Failure("Più container corrispondono a «\(original)». Ripristino annullato.") }
        var replaced = ""
        if let holder = holders.first, holder.count == 2 {
            guard holder[1] != "running" else { throw Failure("Ferma «\(original)» prima di ripristinare il backup: condividono i volumi.") }
            replaced = original + ".cm-replaced-" + String(UUID().uuidString.lowercased().filter(\.isHexDigit).prefix(8))
            _ = try await CLI.run("docker", prefix + ["rename", holder[0], replaced])
            do { _ = try await CLI.run("docker", prefix + ["rename", backup.id.uid, original]) }
            catch {
                _ = try? await CLI.run("docker", prefix + ["rename", holder[0], original])
                throw Failure("Ripristino non riuscito; nomi lasciati invariati. " + ((error as? Failure)?.message ?? ""))
            }
        } else {
            _ = try await CLI.run("docker", prefix + ["rename", backup.id.uid, original])
        }
        return replaced
    }
}
