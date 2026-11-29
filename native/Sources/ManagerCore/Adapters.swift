import Foundation

extension Scope {
    var kubeArgs: [String] { ["--context",context,"--namespace",namespace] }
    /// One-shot requests fail fast on an unreachable cluster instead of waiting for the
    /// 30 s process timeout. Never used for `logs --follow`, which must stay open.
    var kubeRequest: [String] { kubeArgs + ["--request-timeout=15s"] }
}
func objects(_ data: Data) throws -> [Object] {
    guard let rows = try JSONSerialization.jsonObject(with: data) as? [Object] else { throw Failure("Atteso un array JSON.") }
    return rows
}
extension Backend {
    public static func namespaces(_ context: String) async throws -> [String] {
        let data = try await CLI.run("kubectl", ["--context",context,"--request-timeout=15s","get","namespaces","-o","json"])
        guard let rows = try object(data)["items"] as? [Object] else { throw Failure("Elenco namespace incompatibile.") }
        return rows.compactMap { ($0["metadata"] as? Object)?["name"] as? String }
    }
    static func appleRows(_ data: Data, _ scope: Scope) throws -> [Resource] {
        try objects(data).map { row in
            guard let config = row["configuration"] as? Object, let name = config["id"] as? String,
                  let state = (row["status"] as? Object)?["state"] as? String ?? row["status"] as? String else {
                throw Failure("Formato elenco Apple Container incompatibile.")
            }
            let stamp = config["creationDate"].map(String.init(describing:)) ?? ""
            return Resource(id: .init(scope: scope, kind: "container", uid: name + "@" + stamp), name: name, state: state,
                            image: (config["image"] as? Object)?["reference"] as? String ?? "", generation: stamp)
        }
    }
    static func verifyApple(_ item: Resource) async throws {
        let data = try await CLI.run("container", ["inspect",item.name])
        guard !item.generation.isEmpty, try appleRows(data, item.id.scope).first?.id == item.id else {
            throw Failure("Identità del container Apple cambiata o non verificabile. Aggiorna l’elenco.")
        }
    }
    static func kubeRows(_ data: Data, _ scope: Scope) throws -> [Resource] {
        guard let items = try object(data)["items"] as? [Object] else { throw Failure("Risposta Kubernetes incompatibile.") }
        return try items.map { entry in
            guard let meta = entry["metadata"] as? Object, let uid = meta["uid"] as? String, let name = meta["name"] as? String,
                  let kind = (entry["kind"] as? String)?.lowercased(), ["pod","deployment"].contains(kind),
                  meta["namespace"] as? String == scope.namespace else { throw Failure("Identità Kubernetes incompleta.") }
            let spec = entry["spec"] as? Object ?? [:], status = entry["status"] as? Object ?? [:]
            let pod = kind == "pod" ? spec : ((spec["template"] as? Object)?["spec"] as? Object ?? [:])
            let containers = (pod["containers"] as? [Object] ?? []) + (pod["initContainers"] as? [Object] ?? []) + (pod["ephemeralContainers"] as? [Object] ?? [])
            let replicas = spec["replicas"] as? Int ?? 0
            let state = status["phase"] as? String ?? "\(status["readyReplicas"] as? Int ?? 0)/\(replicas) pronte"
            return Resource(id: .init(scope: scope, kind: kind, uid: uid), name: name, state: state,
                            image: containers.compactMap { $0["image"] as? String }.joined(separator: ", "),
                            containers: containers.compactMap { $0["name"] as? String }, replicas: replicas)
        }
    }
    static func kubeObject(_ item: Resource) async throws -> Object {
        let result = try object(await CLI.run("kubectl", item.id.scope.kubeRequest + ["get",item.id.kind,item.name,"-o","json"]))
        guard (result["metadata"] as? Object)?["uid"] as? String == item.id.uid else { throw Failure("Risorsa sostituita. Aggiorna l’elenco.") }
        return result
    }
    public static func scale(_ item: Resource, to count: Int) async throws {
        guard item.id.kind == "deployment", count >= 0 else { throw Failure("Numero di repliche non valido.") }
        // Status reconciliation also advances resourceVersion. Retry only that
        // conflict, rechecking UID and the user's original replica count each time.
        for attempt in 0..<4 {
            let current = try await kubeObject(item)
            guard (current["spec"] as? Object)?["replicas"] as? Int == item.replicas,
                  let version = (current["metadata"] as? Object)?["resourceVersion"] as? String else {
                throw Failure("Deployment cambiato. Aggiorna prima di modificare le repliche.")
            }
            do {
                _ = try await CLI.run("kubectl", item.id.scope.kubeRequest + ["scale","deployment/"+item.name,"--replicas=\(count)","--current-replicas=\(item.replicas)","--resource-version="+version])
                return
            } catch let error as Failure where attempt < 3 && error.message.contains("Expected resource version") {
                try await Task.sleep(nanoseconds: 200_000_000)
            }
        }
    }
}
