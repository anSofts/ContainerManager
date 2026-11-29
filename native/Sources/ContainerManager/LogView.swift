import SwiftUI
import AppKit
import ManagerCore

/// Streams logs into a bounded buffer and shows them in an NSTextView.
/// A SwiftUI `Text` re-measures the whole string on every refresh and saturated the
/// main thread at a few hundred lines per second (review R1). NSTextView with
/// non-contiguous layout lays out only what is visible and does not size the window.
struct LogOutput: View {
    let item: Resource, container: String, enabled: Bool
    @State private var text = ""
    @State private var error = ""
    var body: some View {
        VStack(alignment: .leading) {
            if !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
            LogTextView(text: text)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .accessibilityLabel("Log di " + item.name)
        }.task(id: enabled) {
            guard enabled else { return }
            text = ""; error = ""
            let buffer = LogBuffer()
            async let output: Void = Backend.logs(item, container: container, receive: buffer.append)
            let timer = Task {
                var seen = -1
                while !Task.isCancelled {
                    let (version, latest) = buffer.versioned()
                    if version != seen { seen = version; text = latest }
                    try await Task.sleep(nanoseconds: 500_000_000)
                }
            }
            defer { timer.cancel() }
            do { try await output } catch { if !Task.isCancelled { self.error = error.localizedDescription } }
            if !Task.isCancelled { text = buffer.snapshot() }
        }
    }
}

struct LogTextView: NSViewRepresentable {
    let text: String

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .bezelBorder
        if let view = scroll.documentView as? NSTextView {
            view.isEditable = false
            view.isSelectable = true
            view.isRichText = false
            view.usesFindBar = true
            view.isIncrementalSearchingEnabled = true
            view.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
            view.textColor = .textColor
            view.backgroundColor = .textBackgroundColor
            view.layoutManager?.allowsNonContiguousLayout = true
            view.textContainerInset = NSSize(width: 4, height: 4)
        }
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        guard let view = scroll.documentView as? NSTextView, view.string != text else { return }
        // Follow the tail only when the user is already at the bottom, so reading
        // older lines is not interrupted by new output.
        let clip = scroll.contentView
        let atBottom = clip.bounds.maxY >= view.frame.height - 24
        guard let storage = view.textStorage else { return }
        let attributes: [NSAttributedString.Key: Any] = [
            .font: view.font ?? NSFont.monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular),
            .foregroundColor: NSColor.textColor
        ]
        // Edit the storage incrementally: replacing the whole text four times a second
        // forced full redraws and ~120 MB of transient GPU surfaces while streaming.
        let (dropped, added) = LogDelta.between(old: view.string, new: text)
        storage.beginEditing()
        if let dropped, let added {
            if dropped > 0 { storage.deleteCharacters(in: NSRange(location: 0, length: dropped)) }
            storage.append(NSAttributedString(string: added, attributes: attributes))
        } else {
            storage.setAttributedString(NSAttributedString(string: text, attributes: attributes))
        }
        storage.endEditing()
        if atBottom { view.scrollToEndOfDocument(nil) }
    }
}
