import SwiftUI
import ManagerCore

/// A file the user dropped or chose, waiting to be added.
struct ImportRequest: Identifiable { let id = UUID(); let url: URL }

/// Sheet that turns an image archive or an exported file system into an image of the
/// selected engine, then hands it to the "Nuovo container" sheet.
struct Importer: View {
    let request: ImportRequest
    let scope: Scope
    let loaded: (LoadedImage) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var plan: ImportPlan?
    @State private var reference = ""
    @State private var output = ""
    @State private var error = ""
    @State private var work: Task<Void, Never>?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Aggiungi container").font(.title2)
            Text("Destinazione: " + scope.title).foregroundStyle(.secondary)
            GroupBox {
                VStack(alignment: .leading, spacing: 8) {
                    Label(request.url.lastPathComponent, systemImage: "doc.zipper").font(.headline)
                    if let plan {
                        Text(plan.summary).fixedSize(horizontal: false, vertical: true)
                        if let nested = plan.nested { Text("Archivio interno: " + nested).font(.caption).foregroundStyle(.secondary) }
                        if plan.kind == .filesystem {
                            TextField("Nome della nuova immagine", text: $reference)
                        }
                    } else if error.isEmpty {
                        HStack { ProgressView().controlSize(.small); Text("Analisi del file…") }
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }
            if !output.isEmpty {
                LogTextView(text: output).frame(minHeight: 120).accessibilityLabel("Avanzamento dell’importazione")
            } else { Spacer() }
            if !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
            HStack {
                Button(work != nil ? "Interrompi" : "Annulla") {
                    if let work { work.cancel() } else { dismiss() }
                }.keyboardShortcut(.cancelAction)
                Spacer()
                if work != nil { ProgressView().controlSize(.small) }
                Button(plan?.kind == .image ? "Carica e continua…" : "Importa e continua…") { start() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(plan == nil || plan?.kind == .compose || work != nil)
            }
        }
        .padding(20)
        .frame(width: 560, height: 420)
        .interactiveDismissDisabled(work != nil)
        .onDisappear { work?.cancel() }
        .task {
            do {
                let result = try await Backend.analyzeImport(request.url)
                plan = result
                reference = Backend.suggestedReference(for: request.url)
                if result.kind == .compose {
                    error = "I progetti Compose non sono ancora supportati: avviali con «docker compose up -d» nella loro cartella."
                } else if scope.engine == .kube {
                    error = "Seleziona Docker o Apple Container: Kubernetes prende le immagini da un registro."
                } else if result.kind == .filesystem && scope.engine == .apple {
                    error = "Apple Container non importa file system esportati: usa un archivio di immagine OCI."
                }
            } catch { self.error = error.localizedDescription }
        }
    }

    private func start() {
        guard let plan else { return }
        error = ""; output = ""
        let buffer = LogBuffer(capacity: 32_768), target = scope, name = reference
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
                let image = try await Backend.performImport(plan, into: target, reference: name, progress: buffer.append)
                loaded(image)
                dismiss()
            } catch {
                self.error = Task.isCancelled ? "Interrotto. L’immagine potrebbe essere stata caricata solo in parte." : error.localizedDescription
            }
        }
    }
}
