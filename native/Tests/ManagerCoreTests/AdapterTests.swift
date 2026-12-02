import XCTest
@testable import ManagerCore

final class AdapterTests: XCTestCase {
    func testAppleStatusFormatsAndRecreatedIdentity() throws {
        func read(_ status: Any, _ date: Int) throws -> Resource {
            let row: Object = ["configuration":["id":"sample","creationDate":date,"image":["reference":"example:v1"]],"status":status]
            return try XCTUnwrap(Backend.appleRows(JSONSerialization.data(withJSONObject: [row]),Scope(.apple,"Locale")).first)
        }
        let one = try read("running",1), two = try read(["state":"running"],1)
        XCTAssertEqual(one.id,two.id)
        XCTAssertEqual(one.image,"example:v1")
        XCTAssertNotEqual(one.id,try read("running",2).id)
        XCTAssertThrowsError(try Backend.appleRows(Data("[{}]".utf8),Scope(.apple)))
    }
    func testScopedKubernetesIdentityAndContainerPicker() throws {
        let scope = Scope(.kube,"lab","dev")
        let row: Object = ["metadata":["name":"sample","namespace":"dev","uid":"immutable"],"kind":"Pod","spec":["containers":[["name":"one"],["name":"two"]],"initContainers":[["name":"init"]]],"status":["phase":"Running"]]
        let data = try JSONSerialization.data(withJSONObject:["items":[row]])
        let item = try XCTUnwrap(Backend.kubeRows(data,scope).first)
        XCTAssertEqual(item.containers,["one","two","init"])
        XCTAssertNotEqual(item.id, try Backend.kubeRows(data,Scope(.kube,"other","dev")).first?.id)
        XCTAssertThrowsError(try Backend.kubeRows(data,Scope(.kube,"lab","other")))
    }
    func testValidationAndBoundedLogs() throws {
        var change = Change()
        XCTAssertThrowsError(try change.validate())
        change.hostPort = "65536"; change.containerPort = "80"
        XCTAssertThrowsError(try change.validate())
        change.hostPort = "1234"; try change.validate()
        change.volume = "test"; change.destination = "/../shared"
        XCTAssertThrowsError(try change.validate())
        let buffer = LogBuffer(); buffer.append(String(repeating:"a",count:100_000))
        XCTAssertEqual(buffer.snapshot().utf8.count,65536)
    }
    func testManagedAppleLifecycleThroughCLI() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }
        let previous = UserDefaults.standard.string(forKey:"executable.container")
        defer { UserDefaults.standard.set(previous, forKey:"executable.container") }
        let cli = dir.appendingPathComponent("container")
        let script = #"""
        #!/bin/sh
        cd "$(dirname "$0")"
        case "$*" in
          'list --help') echo '--format' ;;
          'list --all --format json'|'inspect sample')
            state=$(cat state)
            printf '[{"configuration":{"id":"sample","creationDate":1,"image":{"reference":"app"},"initProcess":{"environment":["PASSWORD=fixture-value"]}},"status":{"state":"%s"}}]' "$state" ;;
          'start sample') echo running > state ;;
          'stop sample') echo stopped > state ;;
          'logs --help') echo '-n <n> --follow' ;;
          'logs -n 100 --follow sample') printf 'normal\nfixture-value\n' ;;
          *) exit 25 ;;
        esac
        """#
        try script.write(to:cli,atomically:true,encoding:.utf8)
        try FileManager.default.setAttributes([.posixPermissions:0o700],ofItemAtPath:cli.path)
        try "stopped".write(to:dir.appendingPathComponent("state"),atomically:true,encoding:.utf8)
        UserDefaults.standard.set(cli.path,forKey:"executable.container")
        let scope = Scope(.apple,"Locale")
        let initial = try await Backend.list(scope)
        let item = try XCTUnwrap(initial.first)
        try await Backend.act("start",item)
        let started = try await Backend.list(scope)
        let running = try XCTUnwrap(started.first)
        XCTAssertEqual(running.state,"running")
        try await Backend.act("restart",running)
        let output = LogBuffer()
        try await Backend.logs(running,container:"",receive:output.append)
        XCTAssertEqual(output.snapshot(),"normal\n[line hidden]\n")
        let config = try await Backend.configuration(running)
        XCTAssertNotNil(config.limitation)
        var change = Change(); change.variable = "PASSWORD"; change.value = "replacement-secret"
        XCTAssertFalse(change.differences(config).joined().contains("replacement-secret"))
        do { _ = try await Backend.apply(change,to:running,reviewed:config); XCTFail("unsafe apply") }
        catch { XCTAssertTrue(error.localizedDescription.contains("Apple")) }
        try await Backend.act("stop",running)
        let stopped = try await Backend.list(scope)
        XCTAssertEqual(stopped.first?.state,"stopped")
    }
}
