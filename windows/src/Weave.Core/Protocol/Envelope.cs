using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Weave.Core.Protocol;

/// <summary>A parsed protocol message (PROTOCOL.md §3).</summary>
public sealed record Envelope(int V, string Type, string Id, string? ReplyTo, JsonElement Body)
{
    public T BodyAs<T>() =>
        Body.Deserialize<T>(ProtocolJson.Options)
        ?? throw new ProtocolException($"Empty body for '{Type}'");
}

public sealed class ProtocolException(string message) : Exception(message);

public static class ProtocolJson
{
    public const int Version = 1;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string NewId() => Guid.NewGuid().ToString();

    public static string Serialize<T>(string type, T body, string? replyTo = null, string? id = null)
    {
        var node = new JsonObject
        {
            ["v"] = Version,
            ["type"] = type,
            ["id"] = id ?? NewId(),
        };
        if (replyTo is not null) node["replyTo"] = replyTo;
        node["body"] = JsonSerializer.SerializeToNode(body, Options) ?? new JsonObject();
        return node.ToJsonString();
    }

    /// <summary>Parses an envelope. Unknown fields are ignored; missing required fields throw.</summary>
    public static Envelope Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new ProtocolException("Malformed JSON: " + e.Message); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ProtocolException("Envelope must be an object");

            int v = root.TryGetProperty("v", out var ve) && ve.TryGetInt32(out var vi)
                ? vi : throw new ProtocolException("Missing 'v'");
            string type = root.TryGetProperty("type", out var te) && te.ValueKind == JsonValueKind.String
                ? te.GetString()! : throw new ProtocolException("Missing 'type'");
            string id = root.TryGetProperty("id", out var ie) && ie.ValueKind == JsonValueKind.String
                ? ie.GetString()! : throw new ProtocolException("Missing 'id'");
            string? replyTo = root.TryGetProperty("replyTo", out var re) && re.ValueKind == JsonValueKind.String
                ? re.GetString() : null;
            var body = root.TryGetProperty("body", out var be) && be.ValueKind == JsonValueKind.Object
                ? be.Clone() : JsonDocument.Parse("{}").RootElement.Clone();

            return new Envelope(v, type, id, replyTo, body);
        }
    }
}
