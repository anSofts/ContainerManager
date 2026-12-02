import SwiftUI
import ManagerCore

@main
struct ManagerApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
    init() {
        // Restoring only the Settings window would leave the single `Window` scene hidden.
        UserDefaults.standard.register(defaults: ["ApplePersistenceIgnoreState": true])
    }
    var body: some Scene {
        // The first scene is the one presented at launch: keep the main window first.
        Window("ContainerManager", id: "main") { Browser().frame(minWidth: 760, minHeight: 470) }
            .commands {
                CommandGroup(replacing: .newItem) {
                    Button("Create container…") { NotificationCenter.default.post(name: .createContainer, object: nil) }
                        .keyboardShortcut("n")
                    Button("Add container from file…") { NotificationCenter.default.post(name: .addContainer, object: nil) }
                        .keyboardShortcut("o")
                }
                CommandMenu("Engines") {
                    ForEach(Array(Engine.allCases.enumerated()), id: \.offset) { index, engine in
                        Button(engine.rawValue) { NotificationCenter.default.post(name: .chooseEngine, object: engine) }
                            .keyboardShortcut(KeyEquivalent(Character(String(index + 1))))
                    }
                }
            }
        Settings { ToolSettings() }
    }
}

extension Notification.Name {
    static let chooseEngine = Notification.Name("ChooseContainerManagerEngine")
    static let createContainer = Notification.Name("ContainerManagerCreate")
    static let addContainer = Notification.Name("ContainerManagerAdd")
    /// Files opened from Finder or dropped on the Dock icon; `object` is a URL.
    static let openFile = Notification.Name("ContainerManagerOpenFile")
}

struct Browser: View {
    @State private var engine = Engine.docker
    @State private var contexts: [String] = []
    @State private var context = ""
    @State private var items: [Resource] = []
    @State private var selection: ResourceID?
    @State private var error = ""
    @State private var reload = UUID()
    @State private var namespace = ""
    @State private var namespaces: [String] = []
    @State private var discovery = UUID()
    @State private var loading = false
    @State private var namespaceHint = ""
    @State private var namespaceInput = ""
    @State private var creating = false
    @State private var creatorStart = NewContainer()
    @State private var creatorNote = ""
    /// New identity for every opening, so the sheet never reuses an old form.
    @State private var creatorToken = UUID()
    @State private var importing: ImportRequest?
    /// Image loaded by an import, used to open "New container" once the import sheet closes.
    @State private var afterImport: LoadedImage?
    @State private var dropTargeted = false
    var canAdd: Bool { engine != .kube && !scope.context.isEmpty && error.isEmpty }
    /// ID or name of a container just created, selected once the list shows it.
    @State private var pendingSelection: String?
    var scope: Scope { Scope(engine, context, engine == .kube ? namespace : "") }
    var body: some View {
        NavigationSplitView {
            VStack(alignment: .leading, spacing: 0) {
                Form {
                    Picker("Engine", selection: $engine) {
                        ForEach(Engine.allCases) { Text($0.rawValue).tag($0) }
                    }
                    if !contexts.isEmpty && engine != .apple {
                        Picker("Context", selection: $context) {
                            ForEach(contexts, id: \.self) { Text($0).tag($0) }
                        }
                    }
                }.padding(12)
                if engine == .kube && !context.isEmpty {
                    Form {
                        if !namespaces.isEmpty {
                            Picker("Namespace", selection: $namespace) {
                                ForEach(namespaces, id: \.self) { Text($0).tag($0) }
                            }
                        } else {
                            TextField("Namespace name", text: $namespaceInput).onSubmit { namespace = namespaceInput }
                            if !namespaceHint.isEmpty { Text(namespaceHint).font(.caption) }
                        }
                    }.padding(12)
                }
                Divider()
                List(selection: $selection) {
                Section("Resources") {
                    ForEach(items.filter { $0.id.scope == scope }) { item in
                        VStack(alignment: .leading) { Text(item.name); Text(item.id.kind + " · " + item.state).font(.caption).foregroundStyle(.secondary) }.tag(item.id)
                    }
                }
                }
            }.navigationSplitViewColumnWidth(min: 220, ideal: 255)
        } detail: {
            if let item = items.first(where: { $0.id == selection && $0.id.scope == scope }) {
                Inspector(item: item, revision: reload) { reload = UUID() }.id(item.id)
            } else {
                ContentUnavailableView(error.isEmpty ? (loading ? "Loading…" : "No resource selected") : "Environment not available",
                                       systemImage: "shippingbox", description: Text(error.isEmpty ? scope.title : error))
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: .chooseEngine)) { if let next = $0.object as? Engine { engine = next } }
        .toolbar {
            Menu {
                Button("Create container…") { openCreator() }
                Button("Add container from file…") { chooseFile() }
            } label: { Label("New container", systemImage: "plus") }
                .help(engine == .kube ? String(localized: "For Kubernetes, create resources with a manifest.") : String(localized: "Create or add a container in \(scope.title)"))
                .disabled(!canAdd)
            Button { if contexts.isEmpty { discovery = UUID() } else { reload = UUID() } } label: { Label("Refresh", systemImage: "arrow.clockwise") }.keyboardShortcut("r")
        }
        .sheet(isPresented: $creating) {
            Creator(scope: scope, note: creatorNote, initial: creatorStart, created: { id in pendingSelection = id; reload = UUID() })
                .id(creatorToken)
        }
        .sheet(item: $importing, onDismiss: {
            guard let image = afterImport else { return }
            afterImport = nil
            openCreator(image: image.reference ?? "",
                        note: image.needsCommand ? String(localized: "The imported file system has no default command: enter one, for example /bin/sh -c \"sleep infinity\".") : "")
        }) { request in
            Importer(request: request, scope: scope) { image in afterImport = image; reload = UUID() }
        }
        .onReceive(NotificationCenter.default.publisher(for: .createContainer)) { _ in if canAdd { openCreator() } }
        .onReceive(NotificationCenter.default.publisher(for: .addContainer)) { _ in if canAdd { chooseFile() } }
        .onReceive(NotificationCenter.default.publisher(for: .openFile)) { note in
            if let url = note.object as? URL { AppDelegate.pendingFile = nil; importing = ImportRequest(url: url) }
        }
        .onAppear {
            if let url = AppDelegate.pendingFile { AppDelegate.pendingFile = nil; importing = ImportRequest(url: url) }
        }
        .onDrop(of: [.fileURL], isTargeted: $dropTargeted) { providers in
            guard let provider = providers.first else { return false }
            _ = provider.loadObject(ofClass: URL.self) { url, _ in
                if let url { DispatchQueue.main.async { importing = ImportRequest(url: url) } }
            }
            return true
        }
        .overlay {
            if dropTargeted {
                RoundedRectangle(cornerRadius: 14).stroke(Color.accentColor, style: StrokeStyle(lineWidth: 3, dash: [10, 6]))
                    .background(RoundedRectangle(cornerRadius: 14).fill(Color.accentColor.opacity(0.08)))
                    .overlay(Label("Drop to add a container in \(scope.title)", systemImage: "tray.and.arrow.down")
                        .font(.title3).padding(14).background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10)))
                    .padding(8).allowsHitTesting(false)
            }
        }
        .task(id: ListRequest(scope: Scope(engine), reload: discovery)) {
            contexts = []; context = ""; items = []; selection = nil; error = ""
            do {
                let values = try await Backend.contexts(engine)
                let current = await Backend.currentContext(engine)
                try Task.checkCancellation()
                contexts = values
                context = current.flatMap { values.contains($0) ? $0 : nil } ?? values.first ?? ""; if values.isEmpty { error = String(localized: "No context configured.") }
            } catch { if !Task.isCancelled { self.error = error.localizedDescription } }
        }
        .task(id: Scope(engine, context)) {
            namespaces = []; namespace = ""; namespaceHint = ""; namespaceInput = ""
            guard engine == .kube, !context.isEmpty else { return }
            do {
                let values = try await Backend.namespaces(context)
                try Task.checkCancellation()
                namespaces = values
                namespace = values.contains("default") ? "default" : values.first ?? ""
            } catch { if !Task.isCancelled { namespaceHint = String(localized: "\(error.localizedDescription) Enter a namespace you can access.") } }
        }
        .task(id: ListRequest(scope: scope, reload: reload)) {
            guard !scope.context.isEmpty, engine != .kube || !namespace.isEmpty else { return }
            loading = true
            defer { if !Task.isCancelled { loading = false } }
            do {
                let rows = try await Backend.list(scope)
                try Task.checkCancellation()
                items = rows; error = ""
                if let wanted = pendingSelection, let match = rows.first(where: { $0.id.uid == wanted || $0.name == wanted }) {
                    selection = match.id; pendingSelection = nil
                } else if !rows.contains(where: { $0.id == selection }) { selection = rows.first?.id }
            } catch { if !Task.isCancelled { items = []; self.error = error.localizedDescription } }
        }
    }
}
extension Browser {
    func openCreator(image: String = "", note: String = "") {
        var start = NewContainer(); start.image = image
        creatorStart = start; creatorNote = note; creatorToken = UUID(); creating = true
    }
    func chooseFile() {
        let panel = NSOpenPanel()
        panel.message = String(localized: "Choose an image archive (docker save, OCI) or an exported file system. Also .tar.gz, .tar.xz or .zip.")
        panel.canChooseDirectories = false; panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url { importing = ImportRequest(url: url) }
    }
}
struct ListRequest: Hashable { let scope: Scope; let reload: UUID }

@MainActor final class Operations: ObservableObject {
    static let shared = Operations()
    @Published var active: Set<ResourceID> = []
    @Published var errors: [ResourceID: String] = [:]
    func run(_ item: Resource, operation: @escaping () async throws -> Void, done: @escaping () -> Void) {
        guard active.insert(item.id).inserted else { return }
        errors[item.id] = nil
        Task {
            defer { active.remove(item.id); done() }
            do { try await operation() } catch { errors[item.id] = error.localizedDescription }
        }
    }
}
struct Inspector: View {
    let item: Resource
    let revision: UUID
    let refresh: () -> Void
    @ObservedObject var operations = Operations.shared
    @State private var streaming = false
    @State private var container = ""
    @State private var replicas = 1
    @State private var edit = false
    @State private var details: Configuration?
    @State private var detailError = ""
    @State private var tab = "state"
    @State private var confirmScale = false
    @State private var confirmBackupStart = false
    @State private var confirmRestore = false
    @State private var notice = ""
    /// Name before the edit, when this container is a backup left by the editor.
    var backupOf: String? { item.id.scope.engine == .docker ? Backend.backupOriginal(item.name) : nil }
    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(item.id.scope.title).foregroundStyle(.secondary)
            Text(item.name).font(.title).textSelection(.enabled)
            Picker("Section", selection: $tab) {
                Text("State").tag("state")
                Text("Configuration").tag("config")
                Text("Log").tag("log")
            }.pickerStyle(.segmented)
            if tab == "state" {
                LabeledContent("Type", value: item.id.kind)
                LabeledContent("State", value: item.state)
                LabeledContent("Image", value: item.image)
                LabeledContent("Identifier", value: item.id.uid).textSelection(.enabled)
                if let original = backupOf {
                    GroupBox {
                        VStack(alignment: .leading, spacing: 8) {
                            Label("Backup created by editing “\(original)”", systemImage: "exclamationmark.triangle")
                                .font(.headline)
                            Text("This is the original container before the edit. It shares its volumes with “\(original)”: do not run them together. To restore it, first stop “\(original)”, which will be kept as “\(original).cm-replaced-…”.")
                                .fixedSize(horizontal: false, vertical: true)
                            Button("Restore as “\(original)”…") { confirmRestore = true }
                                .disabled(item.state == "running" || operations.active.contains(item.id))
                        }.frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
                HStack {
                    if item.id.scope.engine != .kube {
                        ForEach(["start","stop","restart"], id: \.self) { action in
                            Button((["start": "Start", "stop": "Stop", "restart": "Restart"] as [String: LocalizedStringKey])[action]!) {
                                if backupOf != nil && action != "stop" { confirmBackupStart = true; return }
                                operations.run(item, operation: { try await Backend.act(action, item) }, done: refresh)
                            }.disabled(action == "start" && item.state == "running" || action == "stop" && item.state != "running")
                        }
                    } else if item.id.kind == "deployment" {
                        TextField("Replicas", value: $replicas, format: .number).frame(width: 75)
                        Button("Change replicas…") { confirmScale = true }.disabled(replicas < 0 || replicas == item.replicas)
                    }
                    if operations.active.contains(item.id) { ProgressView().controlSize(.small) }
                }.disabled(operations.active.contains(item.id))
                Spacer()
            } else if tab == "config" {
                if let details {
                    ScrollView {
                        VStack(alignment: .leading, spacing: 10) {
                            ConfigGroup(title: "Published ports", entries: details.ports)
                            ConfigGroup(title: "Environment", entries: details.variables.map { $0+" = ••••" })
                            ConfigGroup(title: "Volumes and mounts", entries: details.mounts)
                        }.frame(maxWidth: .infinity, alignment: .leading)
                    }
                    Button("Edit…") { edit = true }.disabled(operations.active.contains(item.id))
                } else if item.id.scope.engine == .kube {
                    LabeledContent("Containers", value: item.containers.joined(separator: ", "))
                    LabeledContent("Images", value: item.image)
                    if item.id.kind == "deployment" { LabeledContent("Desired replicas", value: String(item.replicas)) }
                    Spacer()
                } else if !detailError.isEmpty { Text(detailError); Spacer() }
                else { ProgressView(); Spacer() }
            } else {
                if !item.containers.isEmpty {
                    Picker("Container", selection: $container) { ForEach(item.containers, id: \.self) { Text($0).tag($0) } }
                }
                Toggle("Follow log", isOn: $streaming)
                if item.id.kind == "deployment" {
                    Text("Log of a single pod of the deployment, chosen by kubectl. To see a specific pod, select it in the list.")
                        .font(.caption).foregroundStyle(.secondary)
                }
                LogOutput(item: item, container: container, enabled: streaming).id(container)

            }
            if !notice.isEmpty { Text(notice).textSelection(.enabled) }
            if let error = operations.errors[item.id] { Text(error).foregroundStyle(.red).textSelection(.enabled) }
        }.padding(20)
        .onAppear { container = item.containers.first ?? ""; replicas = item.replicas }
        .onChange(of: item.replicas) { _, new in replicas = new }
        .confirmationDialog("Change replicas", isPresented: $confirmScale) {
            Button("Apply") { let count = replicas; operations.run(item, operation: { try await Backend.scale(item, to: count) }, done: refresh) }
        } message: { Text("\(item.id.scope.title) › \(item.name) · \(item.replicas) → \(replicas)") }
        .confirmationDialog("Start the backup?", isPresented: $confirmBackupStart) {
            Button("Start anyway", role: .destructive) {
                operations.run(item, operation: { try await Backend.act("start", item) }, done: refresh)
            }
        } message: { Text("“\(item.name)” shares its volumes with “\(backupOf ?? "")”. If both are running, the data on the volumes can be corrupted.") }
        .confirmationDialog("Restore the backup?", isPresented: $confirmRestore) {
            Button("Restore") {
                let target = item
                operations.run(item, operation: {
                    let replaced = try await Backend.restoreBackup(target)
                    notice = replaced.isEmpty ? String(localized: "Restored as “\(backupOf ?? "")”.")
                        : String(localized: "Restored. The edited container is kept as “\(replaced)”.")
                }, done: refresh)
            }
        } message: { Text("\(item.id.scope.title) › “\(item.name)” will be renamed back to “\(backupOf ?? "")”. Both containers must be stopped.") }
        .task(id: revision) {
            guard item.id.scope.engine != .kube else { return }
            details = nil; detailError = ""
            do { let result = try await Backend.configuration(item); try Task.checkCancellation(); details = result }
            catch { if !Task.isCancelled { detailError = error.localizedDescription } }
        }
        .sheet(isPresented: $edit) {
            if let details { Editor(item: item, config: details, refresh: refresh) }
        }
    }
}

struct ConfigGroup: View {
    let title: LocalizedStringKey, entries: [String]
    var body: some View {
        GroupBox(title) {
            VStack(alignment: .leading) {
                if entries.isEmpty { Text("None").foregroundStyle(.secondary) }
                ForEach(Array(entries.enumerated()), id: \.offset) { Text($0.element).textSelection(.enabled) }
            }.frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

struct ToolSettings: View {
    @State var revision = 0
    var body: some View {
        Form {
            ForEach(Engine.allCases) { engine in
                LabeledContent(engine.command) {
                    Text((try? CLI.executable(engine.command).path) ?? String(localized: "Missing")).font(.caption)
                    Button("Choose…") {
                        let panel = NSOpenPanel()
                        if panel.runModal() == .OK, let url = panel.url, FileManager.default.isExecutableFile(atPath: url.path) {
                            UserDefaults.standard.set(url.path, forKey: "executable."+engine.command); revision += 1
                        }
                    }
                    Button("Automatic") { UserDefaults.standard.removeObject(forKey: "executable."+engine.command); revision += 1 }
                }
            }
        }.id(revision).padding().frame(minWidth: 570)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationWillTerminate(_ notification: Notification) { CLI.stopStreams() }
    /// Files dropped on the Dock icon or opened with "Apri con".
    /// A file received before the main window exists (app launched by opening it).
    static var pendingFile: URL?
    func application(_ application: NSApplication, open urls: [URL]) {
        guard let url = urls.first(where: \.isFileURL) else { return }
        AppDelegate.pendingFile = url
        NotificationCenter.default.post(name: .openFile, object: url)
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
}
