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
            Text("Modifica container").font(.title2)
            Text(item.id.scope.title + " › " + item.name).textSelection(.enabled)
            if preview {
                ConfigGroup(title: "Differenze", entries: change.differences(config))
                if item.id.scope.engine == .docker {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("Cosa succede").font(.headline)
                        Text("• Lo strato scrivibile viene copiato in un’immagine snapshot e nasce una copia ferma con il nome «\(item.name)».")
                        Text("• L’originale resta fermo come «\(item.name).cm-backup-…», con i suoi log, e si può ripristinare dalla sua scheda.")
                        Text("• I volumi sono condivisi, non copiati: le scritture future non si annullano con il ripristino. Non avviare insieme copia e backup.")
                        Text("• La copia usa l’immagine snapshot: l’immagine «\(config.image)» non è più collegata e un suo aggiornamento non verrà applicato.")
                        Text("• La rete bridge può assegnare un nuovo IP. Se un controllo fallisce, copia e snapshot vengono rimossi.")
                    }.fixedSize(horizontal: false, vertical: true)
                }
                else { Text("Il piano non modifica lo strato scrivibile, i mount o la configurazione del container Apple.") }
            } else {
                Form {
                    Section("Pubblicazione TCP su 127.0.0.1") {
                        TextField("Porta host", text: $change.hostPort)
                        TextField("Porta container", text: $change.containerPort)
                    }
                    Section("Aggiungi o aggiorna una variabile") {
                        TextField("Nome", text: $change.variable)
                        SecureField("Valore", text: $change.value)
                    }
                    Section("Collega un volume esistente") {
                        TextField("Nome volume", text: $change.volume)
                        TextField("Nuova destinazione", text: $change.destination)
                    }
                }.formStyle(.grouped)
            }
            if let reason = config.limitation { Text(reason).foregroundStyle(.secondary) }
            if !message.isEmpty { Text(message).textSelection(.enabled) }
            if let error = operations.errors[item.id] { Text(error).foregroundStyle(.red) }
            HStack {
                Button("Chiudi") { dismiss() }.keyboardShortcut(.cancelAction)
                Spacer()
                if operations.active.contains(item.id) { ProgressView().controlSize(.small) }
                if preview {
                    Button("Salva piano…") {
                        let panel = NSSavePanel()
                        panel.nameFieldStringValue = item.name+"-modifiche.txt"
                        if panel.runModal() == .OK, let url = panel.url {
                            do {
                                let lines = [item.id.scope.title, item.name, item.id.uid] + change.differences(config) + [config.limitation ?? ""]
                                try lines.joined(separator: "\n").write(to: url, atomically: true, encoding: .utf8)
                            } catch { message = error.localizedDescription }
                        }
                    }
                    Button("Indietro") { preview = false }.disabled(finished)
                    Button("Applica") {
                        operations.run(item, operation: {
                            let backup = try await Backend.apply(change, to: item, reviewed: config)
                            message = "Originale conservato come "+backup; finished = true
                        }, done: { if finished { refresh() } })
                    }.disabled(config.limitation != nil || finished)
                } else {
                    Button("Anteprima") {
                        do { try change.validate(); message = ""; preview = true }
                        catch { message = error.localizedDescription }
                    }.keyboardShortcut(.defaultAction)
                }
            }.disabled(operations.active.contains(item.id))
        }.padding(20).frame(width: 560, height: 550).interactiveDismissDisabled(operations.active.contains(item.id))
    }
}
