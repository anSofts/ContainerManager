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
            Text("Nuovo container").font(.title2)
            Text("Destinazione: " + scope.title).foregroundStyle(.secondary)
            if !note.isEmpty { Label(note, systemImage: "info.circle").fixedSize(horizontal: false, vertical: true) }
            Form {
                Section("Immagine") {
                    TextField("Immagine", text: $request.image, prompt: Text("es. nginx:alpine"))
                    TextField("Nome", text: $request.name, prompt: Text("facoltativo"))
                    TextField("Comando", text: $request.command, prompt: Text("facoltativo, es. /bin/sh -c \"sleep infinity\""))
                }
                Section {
                    ForEach($request.ports) { $port in
                        HStack {
                            TextField("Porta sul Mac", text: $port.host, prompt: Text("8080")).labelsHidden()
                            Image(systemName: "arrow.right").foregroundStyle(.secondary).accessibilityHidden(true)
                            TextField("Porta nel container", text: $port.container, prompt: Text("80")).labelsHidden()
                            Toggle("UDP", isOn: $port.udp).toggleStyle(.checkbox)
                            removeButton { request.ports.removeAll { $0.id == port.id } }
                        }
                    }
                    Button("Aggiungi porta") { request.ports.append(.init()) }
                    Toggle("Raggiungibile solo da questo Mac (127.0.0.1)", isOn: $request.localOnly)
                } header: { Text("Porte") }
                Section {
                    ForEach($request.variables) { $variable in
                        HStack {
                            TextField("Nome variabile", text: $variable.name, prompt: Text("NOME")).labelsHidden()
                            SecureField("Valore", text: $variable.value, prompt: Text("valore")).labelsHidden()
                            removeButton { request.variables.removeAll { $0.id == variable.id } }
                        }
                    }
                    Button("Aggiungi variabile") { request.variables.append(.init()) }
                } header: { Text("Variabili d’ambiente") } footer: {
                    Text("I valori passano al motore tramite un file temporaneo leggibile solo da te, mai sulla riga di comando.")
                }
                Section {
                    ForEach($request.volumes) { $volume in
                        HStack {
                            TextField("Volume o cartella", text: $volume.source, prompt: Text("nome-volume o /percorso")).labelsHidden()
                            Button("Cartella…") {
                                let panel = NSOpenPanel()
                                panel.canChooseDirectories = true; panel.canChooseFiles = false
                                if panel.runModal() == .OK, let url = panel.url { volume.source = url.path }
                            }
                            Image(systemName: "arrow.right").foregroundStyle(.secondary).accessibilityHidden(true)
                            TextField("Percorso nel container", text: $volume.target, prompt: Text("/data")).labelsHidden()
                            Toggle("Sola lettura", isOn: $volume.readOnly).toggleStyle(.checkbox)
                            removeButton { request.volumes.removeAll { $0.id == volume.id } }
                        }
                    }
                    Button("Aggiungi volume") { request.volumes.append(.init()) }
                } header: { Text("Volumi") }
                Toggle("Avvia dopo la creazione", isOn: $request.start)
            }
            .formStyle(.grouped)
            .disabled(running)

            if !output.isEmpty {
                LogTextView(text: output).frame(height: 110).accessibilityLabel("Avanzamento della creazione")
            }
            if !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
            HStack {
                Button(running ? "Interrompi" : "Annulla") {
                    if let work { work.cancel() } else { dismiss() }
                }.keyboardShortcut(.cancelAction)
                Spacer()
                if running { ProgressView().controlSize(.small) }
                Button("Crea") { start() }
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
            .buttonStyle(.borderless).accessibilityLabel("Rimuovi")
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
                error = "Interrotto. Se il container era già stato creato, comparirà nell’elenco dopo l’aggiornamento."
            } catch {
                self.error = Task.isCancelled
                    ? "Interrotto. Se il container era già stato creato, comparirà nell’elenco dopo l’aggiornamento."
                    : error.localizedDescription
            }
        }
    }
}
