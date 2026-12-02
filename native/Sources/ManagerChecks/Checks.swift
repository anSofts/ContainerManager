import Foundation
import ManagerCore

@main struct Checks {
    static func main() async throws {
        switch CommandLine.arguments.dropFirst().first {
        case "kubernetes": try await kubernetes(); return
        case "editor": try await editor(); return
        case "docker": break
        default: try independent(); return
        }
        guard let uid = ProcessInfo.processInfo.environment["CM_TEST_CONTAINER_ID"], uid.count == 64 else {
            throw Failure(verbatim: "Requires the ID of a dedicated cm-native-probe test container.")
        }
        let scope = Scope(.docker, "cmtest")
        let data = try await CLI.run("docker", ["--context","cmtest","inspect","--format","{{index .Config.Labels \"it.ansofts.test\"}}", uid])
        guard String(decoding: data, as: UTF8.self) == "disposable\n" else { throw Failure(verbatim: "Missing disposable label") }
        let rows = try await Backend.list(scope)
        guard let item = rows.first(where: { $0.id.uid == uid && $0.name == "cm-native-probe" }) else { throw Failure(verbatim: "Missing test resource") }
        try await Backend.act("start", item)
        let buffer = LogBuffer()
        let stream = Task { try await Backend.logs(item, container: "", receive: buffer.append) }
        defer { stream.cancel() }
        for _ in 0..<50 where !buffer.snapshot().contains("cm-log-probe") { try await Task.sleep(nanoseconds: 100_000_000) }
        guard buffer.snapshot().contains("cm-log-probe") else { throw Failure(verbatim: "Expected log line") }
        stream.cancel()
        _ = await stream.result
        try await Backend.act("restart", item)
        try await Backend.act("stop", item)
        let after = try await Backend.list(scope)
        guard after.first(where: { $0.id == item.id })?.state == "exited" else { throw Failure(verbatim: "Stop failed") }; print("PASS Docker list/select/start/log/cancel/restart/stop")
    }
}

extension Checks {
    static func expect(_ condition: Bool, _ message: String) throws {
        if !condition { throw Failure(verbatim: message) }
    }
    static func independent() throws {
        let buffer = LogBuffer()
        for _ in 0..<4000 { buffer.append(String(repeating: "x", count: 100)) }
        try expect(buffer.snapshot().utf8.count == 65536, "Log cap")
        try expect(!CLI.redact("Authorization: Bearer dummy").contains("dummy"), "Redaction")
        var invalid = Change(); invalid.hostPort = "65536"; invalid.containerPort = "80"
        do { try invalid.validate(); throw Failure(verbatim: "Accepted invalid port") }
        catch let e as Failure where e.message.contains("65535") {}
        try expect(Scope(.docker,"one") != Scope(.docker,"two"), "Context collision")
        print("PASS log cap, redaction, validation, scope identity")
    }
    static func kubernetes() async throws {
        let env = ProcessInfo.processInfo.environment
        guard let podID = env["CM_TEST_POD_UID"], let deployID = env["CM_TEST_DEPLOY_UID"] else { throw Failure(verbatim: "Dedicated resource UIDs required") }
        let scope = Scope(.kube,"default","cm-native-lab")
        try expect(try await Backend.namespaces(scope.context).contains(scope.namespace), "Namespace lookup")
        let rows = try await Backend.list(scope)
        guard let pod = rows.first(where: { $0.id.uid == podID && $0.name == "cm-probe" }),
              let deployment = rows.first(where: { $0.id.uid == deployID && $0.name == "cm-web" }) else { throw Failure(verbatim: "Dedicated resources missing") }
        for (container, expected) in [("one","first"),("two","second")] {
            let buffer = LogBuffer()
            let stream = Task { try await Backend.logs(pod, container: container, receive: buffer.append) }
            for _ in 0..<50 where !buffer.snapshot().contains(expected) { try await Task.sleep(nanoseconds: 100_000_000) }
            stream.cancel(); _ = await stream.result
            try expect(buffer.snapshot().contains(expected), "Container-specific log")
        }
        try await Backend.scale(deployment, to: 2)
        guard let next = try await Backend.list(scope).first(where: { $0.id == deployment.id }) else { throw Failure(verbatim: "Missing deployment") }
        try expect(next.replicas == 2, "Scale up")
        try await Backend.scale(next, to: deployment.replicas)
        print("PASS Kubernetes namespace, scoped list, multi-container logs, scale and restore")
    }
    static func editor() async throws {
        let env = ProcessInfo.processInfo.environment
        guard let uid = env["CM_TEST_EDIT_ID"], uid.count == 64 else { throw Failure(verbatim: "Dedicated editor container ID required") }
        let scope = Scope(.docker,"cmtest"), prefix = ["--context","cmtest"]
        guard let item = try await Backend.list(scope).first(where: { $0.id.uid == uid && $0.name == "cm-edit-probe" }) else { throw Failure(verbatim: "Dedicated editor fixture missing") }
        let label = try await CLI.run("docker",prefix+["inspect","--format","{{index .Config.Labels \"it.ansofts.test\"}}",uid])
        try expect(String(decoding: label, as: UTF8.self) == "disposable\n","Dedicated label")
        let before = try await Backend.configuration(item)
        var change = Change()
        change.hostPort = "38127"; change.containerPort = "8080"
        change.variable = "CM_EDIT_MARK"; change.value = "sample"
        change.volume = "cm-native-extra"; change.destination = "/extra"
        let backup = try await Backend.apply(change, to: item, reviewed: before)
        let rows = try await Backend.list(scope)
        guard let edited = rows.first(where: { $0.name == item.name && $0.id != item.id }),
              rows.contains(where: { $0.name == backup && $0.id == item.id }) else { throw Failure(verbatim: "Replacement or backup identity missing") }
        let after = try await Backend.configuration(edited)
        try expect(after.variables.contains("CM_EDIT_MARK") && after.ports.contains("127.0.0.1:38127 → 8080/tcp"), "Edited configuration")
        try expect(after.mounts.contains(where: { $0.contains("/extra") }) && Set(before.mounts).isSubset(of: Set(after.mounts)), "Mount preservation")
        try await Backend.act("start", edited)
        _ = try await CLI.run("docker",prefix+["exec",edited.id.uid,"sh","-c","test -f /cm-layer && test -f /data/cm-volume && test \"$CM_EDIT_MARK\" = sample"])
        try await Backend.act("stop", edited)
        print("PASS Docker edit: backup ID, writable layer, volumes, env, port, restart")
    }
}
