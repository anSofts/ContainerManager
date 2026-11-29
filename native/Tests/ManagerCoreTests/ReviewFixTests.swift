import XCTest
import Darwin
@testable import ManagerCore

/// Regression tests for the findings of docs/review-1.md.
final class ReviewFixTests: XCTestCase {
    // R2: Docker reports unset lists as null; the copy must not be rejected for that.
    func testNormalizedComparisonIgnoresNullVersusEmpty() {
        let expected: Object = ["Binds": ["data:/data"], "Mounts": [Any](), "Links": NSNull(), "Dns": [Any]()]
        let actual: Object = ["Binds": ["data:/data"], "Mounts": NSNull(), "CapAdd": NSNull()]
        XCTAssertEqual(differingFields(expected, actual, prefix: "HostConfig"), [])
    }
    func testNormalizedComparisonStillDetectsRealChanges() {
        let expected: Object = ["Binds": ["data:/data"], "Privileged": false, "PortBindings": ["80/tcp": [["HostPort": "8080"]]]]
        let actual: Object = ["Binds": ["data:/data:rw"], "Privileged": true, "PortBindings": ["80/tcp": [["HostPort": "8080"]]]]
        XCTAssertEqual(differingFields(expected, actual, prefix: "HostConfig"), ["HostConfig.Binds", "HostConfig.Privileged"])
    }

    // R3: backups are recognisable and keep the original name.
    func testBackupNamesRoundTrip() {
        let name = Backend.backupName(for: "web.db_1", token: "306b5d54-aaaa-bbbb")
        XCTAssertEqual(name, "web.db_1.cm-backup-306b5d54")
        XCTAssertEqual(Backend.backupOriginal(name), "web.db_1")
        XCTAssertNil(Backend.backupOriginal("web"))
        XCTAssertNil(Backend.backupOriginal(".cm-backup-306b5d54"))
        XCTAssertNil(Backend.backupOriginal("web.cm-backup-XYZ"))
    }

    // R4: a port already bound on this Mac is detected before any change.
    func testHostPortCheckSeesListeners() throws {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        XCTAssertGreaterThanOrEqual(fd, 0)
        defer { close(fd) }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        address.sin_port = 0
        let bound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        XCTAssertEqual(bound, 0)
        XCTAssertEqual(listen(fd, 1), 0)
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &length) }
        }
        let port = UInt16(bigEndian: address.sin_port)
        XCTAssertFalse(Backend.hostPortAvailable(port))
        close(fd)
        XCTAssertTrue(Backend.hostPortAvailable(port))
    }

    // R1: the bounded buffer drops whole lines and reports changes cheaply.
    func testLogBufferTrimsAtLineBoundaryAndVersions() {
        let buffer = LogBuffer(capacity: 100)
        let (v0, _) = buffer.versioned()
        for i in 0..<30 { buffer.append("riga \(i)\n") }
        let (v1, text) = buffer.versioned()
        XCTAssertNotEqual(v0, v1)
        XCTAssertLessThanOrEqual(text.utf8.count, 100)
        XCTAssertTrue(text.hasPrefix("riga "), text)
        XCTAssertTrue(text.hasSuffix("riga 29\n"))
    }
    func testLogDeltaAppendsAndDropsPrefix() {
        XCTAssertEqual(LogDelta.between(old: "", new: "a\n").1, "a\n")
        let grown = LogDelta.between(old: "a\nb\n", new: "a\nb\nc\n")
        XCTAssertEqual(grown.0, 0); XCTAssertEqual(grown.1, "c\n")
        let trimmed = LogDelta.between(old: "a\nb\nc\n", new: "b\nc\nd\n")
        XCTAssertEqual(trimmed.0, 2); XCTAssertEqual(trimmed.1, "d\n")
        // Repeated lines: the first match is not a valid overlap, a later one is.
        let repeated = LogDelta.between(old: "x\nx\ny\n", new: "x\ny\nz\n")
        XCTAssertEqual(repeated.0, 2); XCTAssertEqual(repeated.1, "z\n")
        XCTAssertNil(LogDelta.between(old: "a\n", new: "q\n").0)
    }

    // R5, R7, R8 through a fake CLI, as an app started from the Finder would run it.
    func testCurrentContextAndStreamErrorClassification() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }
        let previous = UserDefaults.standard.string(forKey: "executable.kubectl")
        defer { UserDefaults.standard.set(previous, forKey: "executable.kubectl") }
        let cli = dir.appendingPathComponent("kubectl")
        try #"""
        #!/bin/sh
        case "$*" in
          'config current-context') echo lab ;;
          *follow*) echo 'normal line'; echo 'Unable to connect to the server: dial tcp: i/o timeout' >&2; exit 1 ;;
          *) exit 3 ;;
        esac
        """#.write(to: cli, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: cli.path)
        UserDefaults.standard.set(cli.path, forKey: "executable.kubectl")

        let current = await Backend.currentContext(.kube)
        XCTAssertEqual(current, "lab")
        let seen = LogBuffer()
        do {
            _ = try await CLI.run("kubectl", ["logs", "--follow"], timeout: 10, stream: seen.append)
            XCTFail("stream should fail")
        } catch {
            XCTAssertTrue(error.localizedDescription.contains("non raggiungibile"), error.localizedDescription)
        }
        XCTAssertTrue(seen.snapshot().contains("normal line"))
        XCTAssertEqual(Scope(.kube, "lab", "dev").kubeRequest.last, "--request-timeout=15s")
        XCTAssertFalse(Scope(.kube, "lab", "dev").kubeArgs.contains { $0.hasPrefix("--request-timeout") })
    }
}
