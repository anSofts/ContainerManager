import Foundation

/// Compression or container format, read from the first bytes of a file.
public enum ArchiveFormat: String {
    case tar, gzip, bzip2, xz, zip, zstd, yaml, unknown

    public static func sniff(_ url: URL) -> ArchiveFormat {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return .unknown }
        defer { try? handle.close() }
        let head = (try? handle.read(upToCount: 512)) ?? Data()
        let bytes = [UInt8](head)
        func starts(_ prefix: [UInt8]) -> Bool { bytes.count >= prefix.count && Array(bytes.prefix(prefix.count)) == prefix }
        if starts([0x1f, 0x8b]) { return .gzip }
        if starts([0x42, 0x5a, 0x68]) { return .bzip2 }
        if starts([0xfd, 0x37, 0x7a, 0x58, 0x5a, 0x00]) { return .xz }
        if starts([0x50, 0x4b, 0x03, 0x04]) { return .zip }
        if starts([0x28, 0xb5, 0x2f, 0xfd]) { return .zstd }
        if bytes.count >= 262, String(decoding: bytes[257..<262], as: UTF8.self) == "ustar" { return .tar }
        if ["yml", "yaml"].contains(url.pathExtension.lowercased()) { return .yaml }
        return .unknown
    }
}

/// What a dropped or chosen file contains.
public enum ImportKind: Equatable {
    /// `docker save` or OCI image layout: loads one or more images.
    case image
    /// `docker export` root filesystem: becomes a new image.
    case filesystem
    /// Docker Compose project.
    case compose
}

/// The result of inspecting a file before anything is sent to an engine.
public struct ImportPlan {
    public let source: URL
    public let kind: ImportKind
    public let format: ArchiveFormat
    /// Path inside an outer archive when the real archive is nested (e.g. a .tar.gz in a .zip).
    public let nested: String?
    public var summary: String {
        let name = source.lastPathComponent
        switch kind {
        case .image: return String(localized: "“\(name)” contains an image (docker save or OCI archive). It will be loaded into the engine; then you can create the container.")
        case .filesystem: return String(localized: "“\(name)” contains a container’s file system (docker export). It will become a new image; then you can create the container by giving a command.")
        case .compose: return String(localized: "“\(name)” is a Docker Compose project.")
        }
    }
}

/// An image made available by an import.
public struct LoadedImage: Equatable {
    public let reference: String?
    public let needsCommand: Bool
}

extension Backend {
    static let tar = "/usr/bin/tar"
    static let composeNames: Set<String> = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"]
    static let systemDirs: Set<String> = ["bin", "etc", "usr", "lib", "sbin", "var", "root", "home"]

    /// Inspects a file and decides how it can be added. Nothing is written or loaded.
    public static func analyzeImport(_ url: URL) async throws -> ImportPlan {
        guard (try? url.checkResourceIsReachable()) == true else { throw Failure("File not found: \(url.path)") }
        let format = ArchiveFormat.sniff(url)
        switch format {
        case .yaml:
            return ImportPlan(source: url, kind: .compose, format: format, nested: nil)
        case .zstd:
            throw Failure("zstd archives are not supported on this Mac: use .tar, .tar.gz, .tar.xz or .zip.")
        case .unknown:
            throw Failure("“\(url.lastPathComponent)” is not a recognised archive: use .tar, .tar.gz, .tar.bz2, .tar.xz or .zip.")
        default: break
        }
        let entries = try await listEntries(url)
        if let kind = classify(entries) { return ImportPlan(source: url, kind: kind, format: format, nested: nil) }
        // A single archive wrapped in another one, typically image.tar.gz inside a .zip.
        let archives = entries.filter { $0.range(of: #"\.(tar|tar\.gz|tgz|tar\.bz2|tbz2?|tar\.xz|txz)$"#, options: .regularExpression) != nil }
        let files = entries.filter { !$0.hasSuffix("/") && !$0.hasPrefix("__MACOSX/") && !$0.hasSuffix(".DS_Store") }
        if archives.count == 1, files.count == 1, let inner = archives.first {
            let dir = try temporaryDirectory()
            defer { try? FileManager.default.removeItem(at: dir) }
            let extracted = try await extract(inner, from: url, into: dir)
            let innerEntries = try await listEntries(extracted)
            if let kind = classify(innerEntries), kind != .compose {
                return ImportPlan(source: url, kind: kind, format: format, nested: inner)
            }
        }
        throw Failure("“\(url.lastPathComponent)” contains no image, exported file system or Compose project.")
    }

    /// Decides the kind from the archive's top-level entries.
    static func classify(_ entries: [String]) -> ImportKind? {
        let roots = Set(entries.map { entry -> String in
            let clean = entry.hasPrefix("./") ? String(entry.dropFirst(2)) : entry
            return String(clean.split(separator: "/", maxSplits: 1).first ?? "")
        }.filter { !$0.isEmpty })
        if roots.contains("manifest.json") || (roots.contains("index.json") && roots.contains("oci-layout")) { return .image }
        if !roots.isDisjoint(with: composeNames) { return .compose }
        if roots.intersection(systemDirs).count >= 3 { return .filesystem }
        return nil
    }

    /// Lists archive entries with bsdtar (reads tar, gzip, bzip2, xz and zip), stopping
    /// after enough lines to classify very large filesystem exports.
    static func listEntries(_ url: URL, limit: Int = 4000) async throws -> [String] {
        final class Collector: @unchecked Sendable {
            let lock = NSLock(); var lines: [String] = []; var pending = ""
            func add(_ chunk: String) -> Int {
                lock.lock(); defer { lock.unlock() }
                let text = pending + chunk
                var parts = text.components(separatedBy: "\n")
                pending = parts.removeLast()
                lines += parts.filter { !$0.isEmpty }
                return lines.count
            }
        }
        let collector = Collector()
        do {
            // The callback runs inside the reading task: cancelling it stops tar early.
            _ = try await CLI.run(tar, ["-tf", url.path], timeout: 300, redacting: false) { chunk in
                if collector.add(chunk) > limit { withUnsafeCurrentTask { $0?.cancel() } }
            }
        } catch is CancellationError where collector.lock.withLock({ collector.lines.count }) > limit {
            // Enough entries to classify.
        } catch {
            throw Failure("Unreadable archive: \((error as? Failure)?.message ?? error.localizedDescription)")
        }
        return collector.lock.withLock { collector.lines }
    }

    static func extract(_ entry: String, from archive: URL, into dir: URL) async throws -> URL {
        // bsdtar refuses absolute paths and ".." components unless -P is given.
        _ = try await CLI.run(tar, ["-xf", archive.path, "-C", dir.path, "--", entry], timeout: 1800)
        let out = dir.appendingPathComponent(entry)
        guard out.standardizedFileURL.path.hasPrefix(dir.standardizedFileURL.path + "/"),
              FileManager.default.fileExists(atPath: out.path) else { throw Failure("Extraction failed.") }
        return out
    }

    static func temporaryDirectory() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("cm-import-" + UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        return dir
    }

    /// Suggested tag for an imported file system, derived from the file name.
    public static func suggestedReference(for url: URL) -> String {
        var base = url.lastPathComponent.lowercased()
        for suffix in [".zip", ".tgz", ".txz", ".tbz2", ".tbz", ".gz", ".bz2", ".xz", ".tar"] where base.hasSuffix(suffix) {
            base = String(base.dropLast(suffix.count))
        }
        base = String(base.map { $0.isLetter || $0.isNumber || $0 == "-" || $0 == "_" || $0 == "." ? $0 : "-" })
            .trimmingCharacters(in: CharacterSet(charactersIn: "-._"))
        return "cm-import/" + (base.isEmpty ? "image" : String(base.prefix(60))) + ":latest"
    }

    /// Loads or imports the file into the engine of `scope`, streaming progress.
    public static func performImport(_ plan: ImportPlan, into scope: Scope, reference: String,
                                      progress: @escaping (String) -> Void) async throws -> LoadedImage {
        guard scope.engine != .kube else { throw Failure("Kubernetes does not load images from files: use a registry.") }
        switch plan.kind {
        case .compose:
            throw Failure("Compose projects are not supported yet: start them with “docker compose up -d” in their folder.")
        case .filesystem where scope.engine == .apple:
            throw Failure("Apple Container does not import exported file systems: use an OCI image archive.")
        case .filesystem:
            guard reference.range(of: #"^[a-z0-9][a-z0-9._/-]*(:[A-Za-z0-9_.-]+)?$"#, options: .regularExpression) != nil else {
                throw Failure("Invalid image name, for example cm-import/app:latest.")
            }
        case .image: break
        }
        let dir = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }

        // Bring the archive to a form the engine accepts.
        var file = plan.source, format = plan.format
        if let nested = plan.nested {
            progress(String(localized: "Extracting \(nested)…") + "\n")
            file = try await extract(nested, from: plan.source, into: dir)
            format = ArchiveFormat.sniff(file)
        }
        let accepted: Set<ArchiveFormat> = scope.engine == .docker ? [.tar, .gzip, .bzip2, .xz] : [.tar]
        if !accepted.contains(format) {
            progress(String(localized: "Converting to a tar archive…") + "\n")
            let converted = dir.appendingPathComponent("import.tar")
            _ = try await CLI.run(tar, ["-cf", converted.path, "@" + file.path], timeout: 1800)
            file = converted
        }

        let docker = scope.engine == .docker
        let prefix = docker ? ["--context", scope.context] : []
        let output = LogBuffer(capacity: 16_384)
        let sink: (String) -> Void = { output.append($0); progress($0) }
        switch plan.kind {
        case .image:
            progress(String(localized: "Loading the image…") + "\n")
            let args = docker ? prefix + ["load", "--input", file.path] : ["image", "load", "--input", file.path]
            _ = try await CLI.run(scope.engine.command, args, timeout: 3600, stream: sink)
            progress(String(localized: "Done.") + "\n")
            return LoadedImage(reference: loadedReference(output.snapshot()), needsCommand: false)
        case .filesystem:
            progress(String(localized: "Importing the file system as \(reference)…") + "\n")
            _ = try await CLI.run("docker", prefix + ["import", "--message", "Imported by ContainerManager", file.path, reference], timeout: 3600, stream: sink)
            progress(String(localized: "Done.") + "\n")
            return LoadedImage(reference: reference, needsCommand: true)
        case .compose:
            throw Failure("Unsupported format.")
        }
    }

    /// First image named in `docker load` / `container image load` output.
    static func loadedReference(_ output: String) -> String? {
        for line in output.split(separator: "\n") {
            let text = line.trimmingCharacters(in: .whitespaces)
            for marker in ["Loaded image: ", "Loaded image ID: ", "Loaded images: ", "Loaded: "] where text.hasPrefix(marker) {
                let value = text.dropFirst(marker.count).split(separator: ",").first.map { String($0).trimmingCharacters(in: .whitespaces) }
                if let value, !value.isEmpty, !value.contains(" ") { return value }
            }
        }
        return nil
    }
}
