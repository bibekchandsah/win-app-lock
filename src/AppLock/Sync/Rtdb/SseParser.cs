using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace AppLock.Sync.Rtdb;

/// <summary>The Realtime Database stream frame kinds (spec 8.1).</summary>
public enum RtdbEventKind
{
    Put,
    Patch,
    KeepAlive,
    Cancel,
    AuthRevoked,
}

/// <summary>One parsed frame. <see cref="Path"/> is the stream path the frame applies to.</summary>
public sealed record RtdbEvent(RtdbEventKind Kind, string Path, JsonElement? Data);

/// <summary>
/// Incremental Server-Sent Events parser for the Realtime Database REST stream. Frames arrive in
/// chunks that split anywhere, so partial lines are buffered until their newline arrives. Unknown
/// event names and malformed JSON are dropped instead of throwing: the stream reconnects regardless.
/// </summary>
public sealed class SseParser
{
    private readonly StringBuilder _pending = new();
    private readonly List<string> _data = new();
    private string? _eventName;

    /// <summary>Feeds a chunk of text and returns every frame that became complete.</summary>
    public IReadOnlyList<RtdbEvent> Feed(string chunk)
    {
        var events = new List<RtdbEvent>();
        if (string.IsNullOrEmpty(chunk)) return events;

        _pending.Append(chunk);

        var text = _pending.ToString();
        var start = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;

            var line = text[start..i];
            start = i + 1;
            if (line.EndsWith('\r')) line = line[..^1];

            HandleLine(line, events);
        }

        _pending.Clear();
        if (start < text.Length) _pending.Append(text[start..]);

        return events;
    }

    public void Reset()
    {
        _pending.Clear();
        _data.Clear();
        _eventName = null;
    }

    private void HandleLine(string line, List<RtdbEvent> events)
    {
        if (line.Length == 0)
        {
            if (_eventName is not null) Emit(events);
            return;
        }

        // A leading colon is a comment; the Realtime Database also uses it for hint frames.
        if (line[0] == ':') return;

        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? string.Empty : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];

        switch (field)
        {
            case "event":
                _eventName = value;
                break;
            case "data":
                _data.Add(value);
                break;
            // "id" and "retry" carry nothing the Realtime Database needs here.
        }
    }

    private void Emit(List<RtdbEvent> events)
    {
        var kind = _eventName switch
        {
            "put" => RtdbEventKind.Put,
            "patch" => RtdbEventKind.Patch,
            "keep-alive" => RtdbEventKind.KeepAlive,
            "cancel" => RtdbEventKind.Cancel,
            "auth_revoked" => RtdbEventKind.AuthRevoked,
            _ => (RtdbEventKind?)null,
        };

        var payload = string.Join('\n', _data);
        _eventName = null;
        _data.Clear();

        if (kind is null) return;

        if (kind is RtdbEventKind.KeepAlive or RtdbEventKind.AuthRevoked)
        {
            events.Add(new RtdbEvent(kind.Value, "/", null));
            return;
        }

        ParsePayload(kind.Value, payload, events);
    }

    private static void ParsePayload(RtdbEventKind kind, string payload, List<RtdbEvent> events)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            // A cancel only carries a path, and a put without data is a deletion.
            events.Add(new RtdbEvent(kind, "/", null));
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            var path = root.TryGetProperty("path", out var pathElement) &&
                       pathElement.ValueKind == JsonValueKind.String
                ? pathElement.GetString() ?? "/"
                : "/";

            var data = root.TryGetProperty("data", out var dataElement) ? dataElement.Clone() : (JsonElement?)null;

            events.Add(new RtdbEvent(kind, path, data));
        }
        catch (JsonException)
        {
            // A malformed frame is skipped; the next keep-alive still proves the stream is alive.
        }
    }
}
