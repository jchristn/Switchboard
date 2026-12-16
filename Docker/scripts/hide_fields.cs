// Sample script: remove internal fields from JSON responses.
//
// It needs "OnRequest": false and "OnResponse": "Buffered". See docs/SCRIPTING.md for everything a script gets and can
// return.

static readonly string[] Hidden = { "passwordHash", "internalNotes" };

static object? Process(JsonNode req)
{
    string type = (string?)req["contentType"] ?? "";
    if (req["body"] == null || !type.Contains("json")) return null;

    JsonNode? document = JsonNode.Parse((string)req["body"]!);
    return Hide(document) ? new { body = document, contentType = type } : null;
}

static bool Hide(JsonNode? node)
{
    bool changed = false;
    if (node is JsonArray items)
    {
        foreach (JsonNode? item in items) changed |= Hide(item);
    }
    else if (node is JsonObject fields)
    {
        foreach (string name in Hidden) changed |= fields.Remove(name);
        foreach (KeyValuePair<string, JsonNode?> field in fields) changed |= Hide(field.Value);
    }

    return changed;
}
