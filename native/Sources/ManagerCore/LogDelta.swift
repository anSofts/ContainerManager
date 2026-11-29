import Foundation

/// Describes how to turn the displayed log into the new one by dropping a prefix
/// (the bounded buffer discarded old lines) and appending new text.
public enum LogDelta {
    /// Returns (UTF-16 units to drop from the start, text to append), or (nil, nil)
    /// when no such edit exists and the text must be replaced.
    public static func between(old: String, new: String) -> (Int?, String?) {
        let oldNS = old as NSString, newNS = new as NSString
        if oldNS.length == 0 { return (0, new) }
        if new.hasPrefix(old) { return (0, newNS.substring(from: oldNS.length)) }
        // The buffer drops whole lines, so the new text starts with a full line of the
        // old one: search for that line (capped) and confirm the overlap below.
        let firstLine = newNS.range(of: "\n")
        let probe = newNS.substring(to: min(256, firstLine.location == NSNotFound ? newNS.length : firstLine.location + 1))
        guard !probe.isEmpty else { return (nil, nil) }
        var search = NSRange(location: 0, length: oldNS.length)
        while true {
            let found = oldNS.range(of: probe, options: .literal, range: search)
            guard found.location != NSNotFound else { return (nil, nil) }
            let tail = oldNS.substring(from: found.location)
            if new.hasPrefix(tail) { return (found.location, newNS.substring(from: (tail as NSString).length)) }
            let next = found.location + 1
            guard next < oldNS.length else { return (nil, nil) }
            search = NSRange(location: next, length: oldNS.length - next)
        }
    }
}
