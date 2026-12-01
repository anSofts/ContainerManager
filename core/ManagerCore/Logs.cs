using System.Text;

namespace ContainerManager.Core;

/// <summary>Bounded, thread-safe log buffer (64 KB by default) that drops whole lines.</summary>
public sealed class LogBuffer(int capacity = 65536)
{
    private readonly object gate = new();
    private byte[] data = [];
    private int version;

    public int Capacity { get; } = capacity;

    public void Append(string text)
    {
        lock (gate)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length > Capacity) bytes = bytes[^Capacity..];
            data = [.. data, .. bytes];
            if (data.Length > Capacity)
            {
                var kept = data[^Capacity..];
                // Drop the partial first line (and any split UTF-8 sequence) when a line
                // break is close to the cut, so the view never starts mid-character.
                var newline = Array.IndexOf(kept, (byte)'\n', 0, Math.Min(4096, kept.Length));
                if (newline >= 0) kept = kept[(newline + 1)..];
                data = kept;
            }
            version = unchecked(version + 1);
        }
    }

    public string Snapshot()
    {
        lock (gate) return Encoding.UTF8.GetString(data);
    }

    /// <summary>
    /// Returns a change counter with the text so callers can skip identical refreshes
    /// without comparing up to <see cref="Capacity"/> bytes on every tick.
    /// </summary>
    public (int Version, string Text) Versioned()
    {
        lock (gate) return (version, Encoding.UTF8.GetString(data));
    }

    public int Version
    {
        get { lock (gate) return version; }
    }
}

/// <summary>
/// Describes how to turn the displayed log into the new one by dropping a prefix
/// (the bounded buffer discarded old lines) and appending new text.
/// </summary>
public static class LogDelta
{
    /// <summary>
    /// Returns (UTF-16 units to drop from the start, text to append), or (null, null)
    /// when no such edit exists and the text must be replaced.
    /// </summary>
    public static (int? Dropped, string? Added) Between(string old, string @new)
    {
        if (old.Length == 0) return (0, @new);
        if (@new.StartsWith(old, StringComparison.Ordinal)) return (0, @new[old.Length..]);
        // The buffer drops whole lines, so the new text starts with a full line of the
        // old one: search for that line (capped) and confirm the overlap below.
        var firstLine = @new.IndexOf('\n');
        var probe = @new[..Math.Min(256, firstLine < 0 ? @new.Length : firstLine + 1)];
        if (probe.Length == 0) return (null, null);
        var start = 0;
        while (true)
        {
            var found = old.IndexOf(probe, start, StringComparison.Ordinal);
            if (found < 0) return (null, null);
            var tail = old.AsSpan(found);
            if (@new.AsSpan().StartsWith(tail, StringComparison.Ordinal)) return (found, @new[tail.Length..]);
            start = found + 1;
            if (start >= old.Length) return (null, null);
        }
    }
}
