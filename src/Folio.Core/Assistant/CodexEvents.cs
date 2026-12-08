using System.Text.Json;

namespace Folio.Assistant;

/// <summary>Reads the JSONL events printed by <c>codex exec --json</c>.</summary>
public static class CodexEvents
{
    public enum Kind { Other, Message, Error, Done }

    /// <summary>One event: an agent message, an error (with a readable message) or the end of the turn.</summary>
    public static (Kind Kind, string Text) Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return (Kind.Other, "");
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "item.completed" when root.TryGetProperty("item", out var item):
                    var itemType = item.TryGetProperty("type", out var it) ? it.GetString() : null;
                    var text = item.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
                    return itemType switch
                    {
                        "agent_message" => (Kind.Message, text),
                        // Codex reports non-fatal notices (such as missing model metadata) as error items; not fatal.
                        _ => (Kind.Other, ""),
                    };
                case "turn.failed":
                    return (Kind.Error, Readable(root.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null));
                case "error":
                    return (Kind.Error, Readable(root.TryGetProperty("message", out var em) ? em.GetString() : null));
                case "turn.completed":
                    return (Kind.Done, "");
                default:
                    return (Kind.Other, "");
            }
        }
        catch (JsonException)
        {
            return (Kind.Other, "");
        }
    }

    /// <summary>Codex wraps API errors as JSON inside the message; dig out the human part.</summary>
    public static string Readable(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Codex reported an error.";
        var trimmed = message.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(trimmed);
                if (json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object &&
                    e.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } inner)
                    return inner;
                if (json.RootElement.TryGetProperty("message", out var top) && top.GetString() is { Length: > 0 } msg) return msg;
            }
            catch (JsonException)
            {
            }
        }
        return trimmed;
    }
}
