import Foundation
import Darwin

public struct Failure: LocalizedError {
    public let message: String
    /// Localized message: literals are looked up in Localizable.strings of the app.
    public init(_ message: String.LocalizationValue) { self.message = String(localized: message) }
    /// Text already in the user's language, or from an engine.
    public init(verbatim message: String) { self.message = message }
    public var errorDescription: String? { message }
}

public enum CLI {
    private static let streamLock = NSLock()
    private static var children: [ObjectIdentifier: Process] = [:]
    private static var terminating = false
    public static func stopStreams() {
        streamLock.lock(); defer { streamLock.unlock() }
        terminating = true
        for child in children.values where child.isRunning { kill(child.processIdentifier, SIGKILL) }
    }
    private static func register(_ child: Process) {
        streamLock.lock(); defer { streamLock.unlock() }
        if terminating && child.isRunning { kill(child.processIdentifier, SIGKILL) }
        else { children[ObjectIdentifier(child)] = child }
    }
    private static func unregister(_ child: Process) {
        streamLock.lock(); defer { streamLock.unlock() }
        children.removeValue(forKey: ObjectIdentifier(child))
    }
    public static let directories = [
        "/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin",
        "/Applications/Docker.app/Contents/Resources/bin",
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".docker/bin").path,
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".orbstack/bin").path,
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".rd/bin").path,
        "/usr/bin", "/bin"
    ]

    public static func executable(_ name: String) throws -> URL {
        // System tools (curl, tar) are called by absolute path and never looked up.
        if name.hasPrefix("/usr/bin/") {
            guard FileManager.default.isExecutableFile(atPath: name) else { throw Failure("System program missing: \(name)") }
            return URL(fileURLWithPath: name)
        }
        if let custom = UserDefaults.standard.string(forKey: "executable." + name), !custom.isEmpty {
            guard custom.hasPrefix("/"), FileManager.default.isExecutableFile(atPath: custom) else { throw Failure("The configured path is not executable: \(name)") }
            return URL(fileURLWithPath: custom)
        }
        let path = ProcessInfo.processInfo.environment["PATH"] ?? ""
        let dirs = path.components(separatedBy: ":").filter { $0.hasPrefix("/") } + directories
        for dir in dirs {
            let url = URL(fileURLWithPath: dir).appendingPathComponent(name)
            if FileManager.default.isExecutableFile(atPath: url.path) { return url }
        }
        throw Failure("Program not found: \(name). Checked PATH and the standard macOS locations.")
    }

    public static func redact(_ text: String) -> String {
        text.components(separatedBy: "\n").map { line in
            let patterns = ["(?i)pass(word|wd)?|secret|token|api.?key|authorization|credential|private.?key|bearer |cookie", "://[^ /]+:[^ /]+@", "gh[pousr]_[A-Za-z0-9]+|AKIA[A-Z0-9]{16}|eyJ[A-Za-z0-9_-]+\\."]
            return patterns.contains { line.range(of: $0, options: .regularExpression) != nil }
                ? String(localized: "[line hidden]") : line
        }.joined(separator: "\n")
    }

    // Drain both descriptors without waiting on the UI thread. Stream callbacks receive
    // complete lines only, so a credential split across two reads is masked together.
    public static func run(_ name: String, _ args: [String], timeout: TimeInterval = 30,
                           secrets: [String] = [], redacting: Bool = true,
                           stream: ((String) -> Void)? = nil) async throws -> Data {
        let url = try executable(name)
        let task = Task.detached(priority: .utility) { () throws -> Data in
            let child = Process(), stdout = Pipe(), stderr = Pipe()
            child.executableURL = url
            child.arguments = args
            var env = ProcessInfo.processInfo.environment
            env["PATH"] = ([env["PATH"] ?? ""] + directories).joined(separator: ":")
            child.environment = env
            child.standardInput = FileHandle.nullDevice
            child.standardOutput = stdout
            child.standardError = stream == nil ? stderr : stdout
            try Task.checkCancellation()
            try child.run()
            if stream != nil { register(child) }
            defer {
                if stream != nil { unregister(child) }
                if child.isRunning { kill(child.processIdentifier, SIGKILL) }
                child.waitUntilExit()
            }
            let readers = stream == nil ? [stdout, stderr] : [stdout]
            var descriptors = readers.map { pollfd(fd: $0.fileHandleForReading.fileDescriptor, events: Int16(POLLIN), revents: 0) }
            var buffers = [Data(), Data()]
            var pending = Data(), dropping = false, inPrivateKey = false
            func filteredLine() -> String {
                let line = String(decoding: pending, as: UTF8.self)
                if line.contains("-----BEGIN "), line.contains("PRIVATE KEY-----") { inPrivateKey = true }
                defer { if line.contains("-----END "), line.contains("PRIVATE KEY-----") { inPrivateKey = false } }
                if dropping { return String(localized: "[long line omitted]") }
                // Internal parsing (e.g. archive listings) is never displayed and must see real names.
                guard redacting else { return line }
                if inPrivateKey || secrets.contains(where: { !($0.isEmpty) && line.contains($0) }) { return String(localized: "[line hidden]") }
                return redact(line)
            }
            var bytes = [UInt8](repeating: 0, count: 8192)
            let start = ProcessInfo.processInfo.systemUptime
            while descriptors.contains(where: { $0.fd >= 0 }) || child.isRunning {
                try Task.checkCancellation()
                if ProcessInfo.processInfo.systemUptime - start > timeout { throw Failure("Timed out: \(name)") }
                let count = nfds_t(descriptors.count)
                let ready = poll(&descriptors, count, 100)
                if ready < 0 && errno != EINTR { throw Failure("Error while reading \(name)") }
                for i in descriptors.indices where descriptors[i].revents != 0 {
                    let n = read(descriptors[i].fd, &bytes, bytes.count)
                    if n <= 0 { descriptors[i].fd = -1; continue }
                    if let stream {
                        var lines = ""
                        for byte in bytes.prefix(n) {
                            if byte == 10 {
                                lines += filteredLine() + "\n"
                                pending.removeAll(keepingCapacity: true); dropping = false
                            } else if pending.count < 8192 { pending.append(byte) }
                            else { dropping = true }
                        }
                        if !lines.isEmpty { stream(lines) }
                        // Keep the tail so a failing stream can still be classified.
                        buffers[1].append(contentsOf: bytes.prefix(n))
                        if buffers[1].count > 4096 { buffers[1] = Data(buffers[1].suffix(4096)) }
                    } else {
                        guard buffers[i].count + n <= 8 * 1024 * 1024 else { throw Failure("Response too large: narrow the selection.") }
                        buffers[i].append(contentsOf: bytes.prefix(n))
                    }
                }
            }
            child.waitUntilExit()
            if let stream, !pending.isEmpty { stream(filteredLine()) }
            guard child.terminationStatus == 0 else {
                let raw = stream == nil ? String(decoding: buffers[1].prefix(4096), as: UTF8.self)
                    : String(String(decoding: buffers[1], as: UTF8.self).split(separator: "\n").last ?? "")
                let lower = raw.lowercased()
                if ["permission denied", "forbidden", "unauthorized", "access denied"].contains(where: lower.contains) {
                    throw Failure("Access denied by \(name). Check permissions and credentials.")
                }
                if ["cannot connect", "connection refused", "daemon is not running", "service is not running", "apiserver is not running", "is the docker daemon running", "xpc connection error", "ensure container system service"].contains(where: lower.contains) {
                    throw Failure("Engine or endpoint \(name) unreachable. Check that it is running.")
                }
                if ["unable to connect to the server", "no such host", "i/o timeout", "tls handshake timeout", "context deadline exceeded", "client.timeout exceeded", "request timeout"].contains(where: lower.contains) {
                    throw Failure("Cluster or endpoint of \(name) unreachable: check the network, VPN and the selected context.")
                }
                throw Failure("\(name) (exit \(String(child.terminationStatus))) \(redact(raw))")
            }
            return buffers[0]
        }
        return try await withTaskCancellationHandler { try await task.value } onCancel: { task.cancel() }
    }
}
