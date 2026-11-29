import XCTest
@testable import ManagerCore

final class ImportTests: XCTestCase {
    var dir: URL!

    override func setUpWithError() throws {
        dir = FileManager.default.temporaryDirectory.appendingPathComponent("import-tests-" + UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
    }
    override func tearDownWithError() throws { try? FileManager.default.removeItem(at: dir) }

    func write(_ files: [String: String], in folder: String) throws -> URL {
        let root = dir.appendingPathComponent(folder)
        for (path, content) in files {
            let url = root.appendingPathComponent(path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try content.write(to: url, atomically: true, encoding: .utf8)
        }
        return root
    }
    func archive(_ root: URL, _ name: String, _ flags: [String]) throws -> URL {
        let out = dir.appendingPathComponent(name)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/tar")
        process.arguments = flags + [out.path, "-C", root.path] + (try FileManager.default.contentsOfDirectory(atPath: root.path)).sorted()
        try process.run(); process.waitUntilExit()
        XCTAssertEqual(process.terminationStatus, 0)
        return out
    }
    func imageTree() throws -> URL {
        try write(["manifest.json": #"[{"Config":"blobs/sha256/c","RepoTags":["demo:1"],"Layers":[]}]"#,
                   "blobs/sha256/c": "{}", "oci-layout": #"{"imageLayoutVersion":"1.0.0"}"#], in: "image")
    }

    func testRecognisesImageArchivesInEveryWrapper() async throws {
        let tree = try imageTree()
        let plain = try archive(tree, "image.tar", ["-cf"])
        let gz = try archive(tree, "image.tar.gz", ["-czf"])
        let zip = try archive(tree, "image.zip", ["--format", "zip", "-cf"])
        for (url, format) in [(plain, ArchiveFormat.tar), (gz, .gzip), (zip, .zip)] {
            let plan = try await Backend.analyzeImport(url)
            XCTAssertEqual(plan.kind, .image, url.lastPathComponent)
            XCTAssertEqual(plan.format, format, url.lastPathComponent)
            XCTAssertNil(plan.nested)
        }
        // A .tar.gz wrapped in a .zip, as often sent by mail.
        let wrapper = dir.appendingPathComponent("wrap"); try FileManager.default.createDirectory(at: wrapper, withIntermediateDirectories: false)
        try FileManager.default.copyItem(at: gz, to: wrapper.appendingPathComponent("image.tar.gz"))
        let nested = try archive(wrapper, "bundle.zip", ["--format", "zip", "-cf"])
        let plan = try await Backend.analyzeImport(nested)
        XCTAssertEqual(plan.kind, .image)
        XCTAssertEqual(plan.nested, "image.tar.gz")
    }

    func testRecognisesFileSystemsComposeAndRejectsOthers() async throws {
        let rootfs = try write(["bin/sh": "x", "etc/passwd": "root:x:0:0", "usr/lib/x": "x", "var/log/x": ""], in: "rootfs")
        let exported = try archive(rootfs, "export.tar.xz", ["-cJf"])
        let fs = try await Backend.analyzeImport(exported)
        XCTAssertEqual(fs.kind, .filesystem)
        XCTAssertEqual(fs.format, .xz)

        let project = try write(["compose.yaml": "services: {}", "app/Dockerfile": "FROM alpine"], in: "project")
        let composeZip = try archive(project, "project.zip", ["--format", "zip", "-cf"])
        let compose = try await Backend.analyzeImport(composeZip)
        XCTAssertEqual(compose.kind, .compose)
        let yaml = dir.appendingPathComponent("docker-compose.yml"); try "services: {}".write(to: yaml, atomically: true, encoding: .utf8)
        let yamlPlan = try await Backend.analyzeImport(yaml)
        XCTAssertEqual(yamlPlan.kind, .compose)

        let text = dir.appendingPathComponent("note.txt"); try "hello".write(to: text, atomically: true, encoding: .utf8)
        do { _ = try await Backend.analyzeImport(text); XCTFail("text accepted") } catch {}
        let other = try write(["README.md": "x", "src/main.c": "x"], in: "other")
        let otherTar = try archive(other, "other.tar", ["-cf"])
        do { _ = try await Backend.analyzeImport(otherTar); XCTFail("unrelated tar accepted") } catch {}
    }

    func testHelpers() throws {
        XCTAssertEqual(Backend.suggestedReference(for: URL(fileURLWithPath: "/x/My App.tar.gz")), "cm-import/my-app:latest")
        XCTAssertEqual(Backend.suggestedReference(for: URL(fileURLWithPath: "/x/.zip")), "cm-import/immagine:latest")
        XCTAssertEqual(Backend.loadedReference("abc: Loading layer\nLoaded image: demo:1\n"), "demo:1")
        XCTAssertEqual(Backend.loadedReference("Loaded image ID: sha256:0123\n"), "sha256:0123")
        XCTAssertNil(Backend.loadedReference("nothing here"))
        XCTAssertEqual(try NewContainer.arguments(#"/bin/sh -c "sleep infinity" it\'s"#), ["/bin/sh", "-c", "sleep infinity", "it's"])
        XCTAssertEqual(try NewContainer.arguments("  "), [])
        XCTAssertThrowsError(try NewContainer.arguments(#"echo "open"#))
        var request = NewContainer(); request.image = "cm-import/app:latest"; request.command = "/bin/sh -c 'sleep 5'"
        XCTAssertEqual(Array(request.createArguments(engine: .docker, envFile: nil).suffix(4)), ["cm-import/app:latest", "/bin/sh", "-c", "sleep 5"])
    }

    /// Fake engine CLI: records arguments and whether the archive it gets is a plain tar.
    func fakeCLI(_ name: String, reply: String) throws -> (URL, String?) {
        let log = dir.appendingPathComponent(name + ".log")
        let cli = dir.appendingPathComponent(name)
        try """
        #!/bin/sh
        echo "$*" >> '\(log.path)'
        prev=''
        for a in "$@"; do
          if [ "$prev" = "--input" ]; then
            if [ "$(dd if="$a" bs=1 skip=257 count=5 2>/dev/null)" = "ustar" ]; then echo "plain-tar" >> '\(log.path)'; else echo "compressed" >> '\(log.path)'; fi
          fi
          prev="$a"
        done
        echo 'Loading layer done'
        echo '\(reply)'
        """.write(to: cli, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: cli.path)
        let previous = UserDefaults.standard.string(forKey: "executable." + name)
        UserDefaults.standard.set(cli.path, forKey: "executable." + name)
        return (log, previous)
    }

    func testDockerLoadsZipAfterConvertingAndKeepsGzipAsIs() async throws {
        let (log, previous) = try fakeCLI("docker", reply: "Loaded image: demo:1")
        defer { UserDefaults.standard.set(previous, forKey: "executable.docker") }
        let tree = try imageTree()
        let zip = try archive(tree, "image.zip", ["--format", "zip", "-cf"])
        let zipPlan = try await Backend.analyzeImport(zip)
        let progress = LogBuffer()
        let loaded = try await Backend.performImport(zipPlan, into: Scope(.docker, "lab"), reference: "", progress: progress.append)
        XCTAssertEqual(loaded, LoadedImage(reference: "demo:1", needsCommand: false))
        XCTAssertTrue(progress.snapshot().contains("Conversione in archivio tar"))
        let gz = try archive(tree, "image.tar.gz", ["-czf"])
        _ = try await Backend.performImport(try await Backend.analyzeImport(gz), into: Scope(.docker, "lab"), reference: "", progress: { _ in })
        let calls = try String(contentsOf: log, encoding: .utf8).split(separator: "\n").map(String.init)
        XCTAssertEqual(calls.filter { $0.hasPrefix("--context lab load --input") }.count, 2)
        XCTAssertEqual(calls.filter { $0 == "plain-tar" }.count, 1)   // the zip, converted
        XCTAssertEqual(calls.filter { $0 == "compressed" }.count, 1)  // gzip passed through
        // Temporary conversions are gone.
        let leftovers = try FileManager.default.contentsOfDirectory(atPath: FileManager.default.temporaryDirectory.path)
            .filter { $0.hasPrefix("cm-import-") }
        XCTAssertTrue(leftovers.isEmpty, "\(leftovers)")
    }

    func testFileSystemImportAndAppleRules() async throws {
        let (log, previous) = try fakeCLI("docker", reply: "sha256:abc")
        defer { UserDefaults.standard.set(previous, forKey: "executable.docker") }
        let rootfs = try write(["bin/sh": "x", "etc/hosts": "x", "usr/x": "x"], in: "rootfs")
        let plan = try await Backend.analyzeImport(try archive(rootfs, "fs.tgz", ["-czf"]))
        let image = try await Backend.performImport(plan, into: Scope(.docker, "lab"), reference: "cm-import/fs:latest", progress: { _ in })
        XCTAssertEqual(image, LoadedImage(reference: "cm-import/fs:latest", needsCommand: true))
        XCTAssertTrue(try String(contentsOf: log, encoding: .utf8).contains("import --message Importata da ContainerManager"))
        do { _ = try await Backend.performImport(plan, into: Scope(.docker, "lab"), reference: "Bad Name", progress: { _ in }); XCTFail() } catch {}
        do { _ = try await Backend.performImport(plan, into: Scope(.apple, "Locale"), reference: "x", progress: { _ in }); XCTFail() } catch {}
        do { _ = try await Backend.performImport(plan, into: Scope(.kube, "c", "n"), reference: "x", progress: { _ in }); XCTFail() } catch {}

        let (appleLog, applePrevious) = try fakeCLI("container", reply: "Loaded image: demo:1")
        defer { UserDefaults.standard.set(applePrevious, forKey: "executable.container") }
        let gz = try archive(try imageTree(), "oci.tar.gz", ["-czf"])
        let loaded = try await Backend.performImport(try await Backend.analyzeImport(gz), into: Scope(.apple, "Locale"), reference: "", progress: { _ in })
        XCTAssertEqual(loaded.reference, "demo:1")
        let appleCalls = try String(contentsOf: appleLog, encoding: .utf8)
        XCTAssertTrue(appleCalls.contains("image load --input"))
        XCTAssertTrue(appleCalls.contains("plain-tar"), "Apple Container must receive a plain tar")
    }
}
