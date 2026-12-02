import SwiftUI
import ManagerCore

/// A file the user dropped or chose, waiting to be added.
struct ImportRequest: Identifiable { let id = UUID(); let url: URL }

/// Sheet that turns an image archive or an exported file system into an image of the
/// selected engine, then hands it to the "New container" sheet.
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
            Text("Add container").font(.title2)
            Text("Destination: \(scope.title)").foregroundStyle(.secondary)
            GroupBox {
                VStack(alignment: .leading, spacing: 8) {
                    Label(request.url.lastPathComponent, systemImage: "doc.zipper").font(.headline)
                    if let plan {
                        Text(plan.summary).fixedSize(horizontal: false, vertical: true)
                        if let nested = plan.nested { Text("Inner archive: \(nested)").font(.caption).foregroundStyle(.secondary) }
                        if plan.kind == .filesystem {
                            TextField("Name of the new image", text: $reference)
                        }
                    } else if error.isEmpty {
                        HStack { ProgressView().controlSize(.small); Text("Analysing the file…") }
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }
            if !output.isEmpty {
                LogTextView(text: output).frame(minHeight: 120).accessibilityLabel("Import progress")
            } else { Spacer() }
            if !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
            HStack {
                Button(work != nil ? "Interrupt" : "Cancel") {
                    if let work { work.cancel() } else { dismiss() }
                }.keyboardShortcut(.cancelAction)
                Spacer()
                if work != nil { ProgressView().controlSize(.small) }
                Button(plan?.kind == .image ? "Load and continue…" : "Import and continue…") { start() }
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
                    error = String(localized: "Compose projects are not supported yet: start them with “docker compose up -d” in their folder.")
                } else if scope.engine == .kube {
                    error = String(localized: "Select Docker or Apple Container: Kubernetes takes images from a registry.")
                } else if result.kind == .filesystem && scope.engine == .apple {
                    error = String(localized: "Apple Container does not import exported file systems: use an OCI image archive.")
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
                self.error = Task.isCancelled ? String(localized: "Stopped. The image may have been loaded only in part.") : error.localizedDescription
            }
        }
    }
}
