import SwiftUI
import ManagerCore

struct Editor: View {
    let item: Resource, config: Configuration, refresh: () -> Void
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var operations = Operations.shared
    @State private var change = Change()
    @State private var preview = false
    @State private var message = ""
    @State private var finished = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Edit container").font(.title2)
            Text(item.id.scope.title + " › " + item.name).textSelection(.enabled)
            if preview {
                ConfigGroup(title: "Differences", entries: change.differences(config))
                if item.id.scope.engine == .docker {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("What happens").font(.headline)
                        Text("• The writable layer is copied into a snapshot image and a stopped copy is created with the name “\(item.name)”.")
                        Text("• The original stays stopped as “\(item.name).cm-backup-…”, with its logs, and can be restored from its page.")
                        Text("• Volumes are shared, not copied: later writes are not undone by a restore. Do not start the copy and the backup together.")
                        Text("• The copy uses the snapshot image: the image “\(config.image)” is no longer linked and its updates will not be applied.")
                        Text("• The bridge network may assign a new IP. If a check fails, the copy and the snapshot are removed.")
                    }.fixedSize(horizontal: false, vertical: true)
                }
                else { Text("The plan does not change the writable layer, the mounts or the Apple container’s configuration.") }
            } else {
                Form {
                    Section("TCP publishing on 127.0.0.1") {
                        TextField("Host port", text: $change.hostPort)
                        TextField("Container port", text: $change.containerPort)
                    }
                    Section("Add or update a variable") {
                        TextField("Name", text: $change.variable)
                        SecureField("Value", text: $change.value)
                    }
                    Section("Attach an existing volume") {
                        TextField("Volume name", text: $change.volume)
                        TextField("New destination", text: $change.destination)
                    }
                }.formStyle(.grouped)
            }
            if let reason = config.limitation { Text(reason).foregroundStyle(.secondary) }
            if !message.isEmpty { Text(message).textSelection(.enabled) }
            if let error = operations.errors[item.id] { Text(error).foregroundStyle(.red) }
            HStack {
                Button("Close") { dismiss() }.keyboardShortcut(.cancelAction)
                Spacer()
                if operations.active.contains(item.id) { ProgressView().controlSize(.small) }
                if preview {
                    Button("Save plan…") {
                        let panel = NSSavePanel()
                        panel.nameFieldStringValue = String(localized: "\(item.name)-changes.txt")
                        if panel.runModal() == .OK, let url = panel.url {
                            do {
                                let lines = [item.id.scope.title, item.name, item.id.uid] + change.differences(config) + [config.limitation ?? ""]
                                try lines.joined(separator: "\n").write(to: url, atomically: true, encoding: .utf8)
                            } catch { message = error.localizedDescription }
                        }
                    }
                    Button("Back") { preview = false }.disabled(finished)
                    Button("Apply") {
                        operations.run(item, operation: {
                            let backup = try await Backend.apply(change, to: item, reviewed: config)
                            message = String(localized: "Original kept as \(backup)"); finished = true
                        }, done: { if finished { refresh() } })
                    }.disabled(config.limitation != nil || finished)
                } else {
                    Button("Preview") {
                        do { try change.validate(); message = ""; preview = true }
                        catch { message = error.localizedDescription }
                    }.keyboardShortcut(.defaultAction)
                }
            }.disabled(operations.active.contains(item.id))
        }.padding(20).frame(width: 560, height: 550).interactiveDismissDisabled(operations.active.contains(item.id))
    }
}
