import XCTest
@testable import ManagerCore

final class CreateTests: XCTestCase {
    func sample() -> NewContainer {
        var request = NewContainer()
        request.image = "nginx:alpine"; request.name = "web"
        var port = NewContainer.Port(); port.host = "8080"; port.container = "80"; request.ports = [port]
        var variable = NewContainer.Variable(); variable.name = "API_TOKEN"; variable.value = "s3cret-value"; request.variables = [variable]
        var volume = NewContainer.Volume(); volume.source = "web-data"; volume.target = "/data"; request.volumes = [volume]
        return request
    }

    func testValidation() throws {
        try sample().validate()
        var bad = sample(); bad.image = "-rm"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.image = "nginx latest"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.name = "bad name"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.ports[0].host = "70000"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.ports.append(bad.ports[0])
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.variables[0].value = "two\nlines"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.volumes[0].target = "/../etc"
        XCTAssertThrowsError(try bad.validate())
        bad = sample(); bad.volumes[0].source = "/percorso/che/non/esiste"
        XCTAssertThrowsError(try bad.validate())
        var empty = NewContainer(); empty.image = "alpine"; empty.ports = [.init()]; empty.variables = [.init()]
        try empty.validate()   // blank rows are ignored
    }

    func testDockerArgumentsKeepSecretsOffTheCommandLine() {
        let args = sample().createArguments(engine: .docker, envFile: "/tmp/env")
        XCTAssertEqual(args, ["create", "--name", "web", "--label", NewContainer.label,
                              "--publish", "127.0.0.1:8080:80/tcp", "--env-file", "/tmp/env",
                              "--mount", "type=volume,source=web-data,target=/data", "nginx:alpine"])
        XCTAssertFalse(args.joined().contains("s3cret"))
    }

    func testAppleArgumentsAndAllInterfaces() {
        var request = sample(); request.localOnly = false; request.volumes[0].readOnly = true
        let args = request.createArguments(engine: .apple, envFile: "/tmp/env")
        XCTAssertTrue(args.contains("8080:80/tcp"))
        XCTAssertEqual(Array(args.suffix(3)), ["--volume", "web-data:/data:ro", "nginx:alpine"])
        XCTAssertEqual(request.envFile, "API_TOKEN=s3cret-value\n")
    }

    func testCreatedIDParsing() {
        let id = String(repeating: "a1", count: 32)
        XCTAssertEqual(Backend.createdID("Pulling…\nStatus: Downloaded\n\(id)\n", engine: .docker, name: ""), id)
        XCTAssertNil(Backend.createdID("Error: no space\n", engine: .docker, name: ""))
        XCTAssertEqual(Backend.createdID("web\n", engine: .apple, name: "web"), "web")
        XCTAssertNil(Backend.createdID("other\n", engine: .apple, name: "web"))
    }

    func testCreateFlowThroughFakeDocker() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }
        let previous = UserDefaults.standard.string(forKey: "executable.docker")
        defer { UserDefaults.standard.set(previous, forKey: "executable.docker") }
        let log = dir.appendingPathComponent("calls.log")
        let id = String(repeating: "b2", count: 32)
        let cli = dir.appendingPathComponent("docker")
        try """
        #!/bin/sh
        echo "$*" >> '\(log.path)'
        case "$*" in
          *' ps -q --no-trunc') ;;
          *' create '*)
            for a in "$@"; do if [ "$prev" = "--env-file" ]; then echo "mode=$(stat -f %Lp "$a") content=$(cat "$a")" >> '\(log.path)'; fi; prev="$a"; done
            echo 'Unable to find image locally' >&2
            echo 'alpine: Pulling from library/nginx'
            echo 'Status: Downloaded newer image'
            echo '\(id)' ;;
          *' start \(id)') echo '\(id)' ;;
          *) exit 9 ;;
        esac
        """.write(to: cli, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: cli.path)
        UserDefaults.standard.set(cli.path, forKey: "executable.docker")

        var request = sample()
        request.ports[0].host = String(try freePort())
        let progress = LogBuffer()
        let created = try await Backend.create(request, in: Scope(.docker, "lab"), progress: progress.append)
        XCTAssertEqual(created, id)
        let calls = try String(contentsOf: log, encoding: .utf8)
        XCTAssertTrue(calls.contains("--context lab create --name web"))
        XCTAssertTrue(calls.contains("mode=600 content=API_TOKEN=s3cret-value"))
        XCTAssertTrue(calls.contains("--context lab start \(id)"))
        let commandLines = calls.split(separator: "\n").filter { $0.hasPrefix("--context") }
        XCTAssertFalse(commandLines.contains { $0.contains("s3cret") }, "secret on a command line")
        XCTAssertTrue(progress.snapshot().contains("Pulling from"))
        XCTAssertTrue(progress.snapshot().contains("Fatto."))
        // The env file is gone once creation returns.
        let envPath = calls.split(separator: "\n").first { $0.hasPrefix("--context lab create") }?
            .components(separatedBy: "--env-file ").last?.split(separator: " ").first.map(String.init)
        XCTAssertNotNil(envPath)
        XCTAssertFalse(FileManager.default.fileExists(atPath: envPath ?? ""))
    }

    func testKubernetesIsRefused() async {
        do { _ = try await Backend.create(sample(), in: Scope(.kube, "c", "n"), progress: { _ in }); XCTFail() }
        catch { XCTAssertTrue(error.localizedDescription.contains("manifest")) }
    }

    private func freePort() throws -> UInt16 {
        for _ in 0..<50 {
            let port = UInt16.random(in: 40000...60000)
            if Backend.hostPortAvailable(port) { return port }
        }
        throw Failure("no free port")
    }
}
