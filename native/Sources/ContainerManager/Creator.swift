import SwiftUI
import AppKit
import ManagerCore

/// Sheet that creates a container in the selected Docker context or in Apple Container.
struct Creator: View {
    let scope: Scope
    /// Note shown above the form, e.g. after importing a file system without a command.
    var note = ""
    /// Values to start from (e.g. the image just imported).
    var initial = NewContainer()
    let created: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var request = NewContainer()
    @State private var prepared = false
    @State private var output = ""
    @State private var error = ""
    @State private var work: Task<Void, Never>?
    var running: Bool { work != nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("New container").font(.title2)
            Text("Destination: \(scope.title)").foregroundStyle(.secondary)
            if !note.isEmpty { Label(note, systemImage: "info.circle").fixedSize(horizontal: false, vertical: true) }
            Form {
                Section("Image") {
                    TextField("Image", text: $request.image, prompt: Text("e.g. nginx:alpine"))
                    TextField("Name", text: $request.name, prompt: Text("optional"))
                    TextField("Command", text: $request.command, prompt: Text("optional, e.g. /bin/sh -c \"sleep infinity\""))
                }
                Section {
                    ForEach($request.ports) { $port in
                        HStack {
                            TextField("Port on this Mac", text: $port.host, prompt: Text(verbatim: "8080")).labelsHidden()
                            Image(systemName: "arrow.right").foregroundStyle(.secondary).accessibilityHidden(true)
                            TextField("Port in the container", text: $port.container, prompt: Text(verbatim: "80")).labelsHidden()
                            Toggle("UDP", isOn: $port.udp).toggleStyle(.checkbox)
                            removeButton { request.ports.removeAll { $0.id == port.id } }
                        }
                    }
                    Button("Add port") { request.ports.append(.init()) }
                    Toggle("Reachable only from this Mac (127.0.0.1)", isOn: $request.localOnly)
                } header: { Text("Ports") }
                Section {
                    ForEach($request.variables) { $variable in
                        HStack {
                            TextField("Variable name", text: $variable.name, prompt: Text("NAME")).labelsHidden()
                            SecureField("Value", text: $variable.value, prompt: Text("value")).labelsHidden()
                            removeButton { request.variables.removeAll { $0.id == variable.id } }
                        }
                    }
                    Button("Add variable") { request.variables.append(.init()) }
                } header: { Text("Environment variables") } footer: {
                    Text("Values reach the engine through a temporary file readable only by you, never on the command line.")
                }
                Section {
                    ForEach($request.volumes) { $volume in
                        HStack {
                            TextField("Volume or folder", text: $volume.source, prompt: Text("volume-name or /path")).labelsHidden()
                            Button("Folder…") {
                                let panel = NSOpenPanel()
                                panel.canChooseDirectories = true; panel.canChooseFiles = false
                                if panel.runModal() == .OK, let url = panel.url { volume.source = url.path }
                            }
                            Image(systemName: "arrow.right").foregroundStyle(.secondary).accessibilityHidden(true)
                            TextField("Path in the container", text: $volume.target, prompt: Text(verbatim: "/data")).labelsHidden()
                            Toggle("Read-only", isOn: $volume.readOnly).toggleStyle(.checkbox)
                            removeButton { request.volumes.removeAll { $0.id == volume.id } }
                        }
                    }
                    Button("Add volume") { request.volumes.append(.init()) }
                } header: { Text("Volumes") }
                Toggle("Start after creating", isOn: $request.start)
            }
            .formStyle(.grouped)
            .disabled(running)

            if !output.isEmpty {
                LogTextView(text: output).frame(height: 110).accessibilityLabel("Creation progress")
            }
            if !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
            HStack {
                Button(running ? "Interrupt" : "Cancel") {
                    if let work { work.cancel() } else { dismiss() }
                }.keyboardShortcut(.cancelAction)
                Spacer()
                if running { ProgressView().controlSize(.small) }
                Button("Create") { start() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(running || request.image.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
        .padding(20)
        .frame(width: 640, height: 620)
        .interactiveDismissDisabled(running)
        .onAppear { if !prepared { request = initial; prepared = true } }
        .onDisappear { work?.cancel() }
    }

    private func removeButton(_ action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: "minus.circle") }
            .buttonStyle(.borderless).accessibilityLabel("Remove")
    }

    private func start() {
        error = ""
        do { try request.validate() } catch { self.error = error.localizedDescription; return }
        output = ""
        let snapshot = request, target = scope
        let buffer = LogBuffer(capacity: 32_768)
        work = Task {
            let pump = Task {
                while !Task.isCancelled {
                    let (_, text) = buffer.versioned()
                    if text != output { output = text }
                    try await Task.sleep(nanoseconds: 300_000_000)
                }
            }
            defer { pump.cancel(); output = buffer.snapshot(); work = nil }
            do {
                let id = try await Backend.create(snapshot, in: target, progress: buffer.append)
                created(id)
                dismiss()
            } catch is CancellationError {
                error = String(localized: "Stopped. If the container had already been created, it will appear in the list after refreshing.")
            } catch {
                self.error = Task.isCancelled
                    ? String(localized: "Stopped. If the container had already been created, it will appear in the list after refreshing.")
                    : error.localizedDescription
            }
        }
    }
}
