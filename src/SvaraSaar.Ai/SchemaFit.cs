using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SvaraSaar.Ai;

/// <summary>
/// Makes a small local model's answer fit the notes schema, for engines that do not enforce JSON schemas (Foundry
/// Local reads response_format but does not constrain the output). It keeps everything the model got right and only
/// fixes the shape: text before or after the JSON, an answer cut off at the token limit (closed after the last whole
/// item), a sentence where an object belongs, a single object where a list belongs, missing fields (empty), unknown
/// fields (dropped) and values outside a list of allowed words (the nearest, or a neutral one such as "other").
/// The usual checks then run as for any model: evidence quotes are verified and unsure items get low confidence.
/// </summary>
public static class SchemaFit
{
    /// <summary>Neutral choices for an unknown enum value, in order of preference.</summary>
    private static readonly string[] NeutralChoices = ["other", "info", "none", "open", "work"];

    /// <summary>Where a sentence goes when the model wrote one in place of an object.</summary>
    private static readonly string[] WrapInto = ["title", "summary", "text"];

    public static string Fit(string answer, JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var node = Parse(answer) ?? throw new JsonException("The model's answer has no JSON in it.");
        return Coerce(node, schema)!.ToJsonString();
    }

    /// <summary>A compact outline of the schema for the prompt, for models that never see the schema itself.</summary>
    public static string Outline(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var sb = new StringBuilder();
        Write(sb, schema);
        return sb.ToString();

        static void Write(StringBuilder sb, JsonNode? s)
        {
            switch (Kind(s))
            {
                case "object":
                    sb.Append('{');
                    var first = true;
                    foreach (var (name, child) in (JsonObject)s!["properties"]!)
                    {
                        sb.Append(first ? "" : ",").Append('"').Append(name).Append("\":");
                        Write(sb, child);
                        first = false;
                    }

                    sb.Append('}');
                    break;
                case "array":
                    sb.Append('[');
                    Write(sb, s!["items"]);
                    sb.Append(",…]");
                    break;
                case "number":
                    sb.Append("0.8");
                    break;
                default:
                    if (s?["enum"] is JsonArray choices)
                    {
                        // Small models tend to copy the first word shown: put "none" first, so a priority nobody said
                        // does not become P0. (Other lists keep their order: "other" first would pull projects to Other.)
                        var words = choices.Select(c => c!.GetValue<string>()).ToList();
                        if (words.FindIndex(w => string.Equals(w, "none", StringComparison.OrdinalIgnoreCase)) is var none and > 0)
                        {
                            var word = words[none];
                            words.RemoveAt(none);
                            words.Insert(0, word);
                        }

                        sb.Append('"').Append(string.Join("|", words)).Append('"');
                    }
                    else
                    {
                        sb.Append(Nullable(s) ? "\"text or null\"" : "\"text\"");
                    }

                    break;
            }
        }
    }

    // ------------------------------------------------------------------ parsing

    /// <summary>The JSON in the answer, or null. Text around it is ignored; an answer cut off mid-way is closed.</summary>
    internal static JsonNode? Parse(string answer)
    {
        var start = answer.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            return null;
        }

        var text = answer[start..];
        if (TryParse(text, out var node))
        {
            return node;
        }

        // Cut off (token limit) or followed by more text: keep everything up to the last whole item, then close.
        var stack = new Stack<char>();
        var inString = false;
        var escaped = false;
        var safeEnd = -1;
        string? safeClosers = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                escaped = !escaped && c == '\\';
                if (c == '"' && !escaped)
                {
                    inString = false;
                }

                if (c != '\\')
                {
                    escaped = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    stack.Push('}');
                    break;
                case '[':
                    stack.Push(']');
                    break;
                case '}' or ']':
                    if (stack.Count == 0)
                    {
                        break;
                    }

                    stack.Pop();
                    if (stack.Count == 0)
                    {
                        return TryParse(text[..(i + 1)], out var whole) ? whole : null;   // complete, then other text
                    }

                    safeEnd = i + 1;
                    safeClosers = new string([.. stack]);
                    break;
            }
        }

        if (safeEnd < 0)
        {
            return null;
        }

        var cut = text[..safeEnd].TrimEnd().TrimEnd(',');
        return TryParse(cut + safeClosers, out var closed) ? closed : null;
    }

    private static bool TryParse(string text, out JsonNode? node)
    {
        try
        {
            node = JsonNode.Parse(text);
            return node is not null;
        }
        catch (JsonException)
        {
            node = null;
            return false;
        }
    }

    // ------------------------------------------------------------------ shaping

    private static string Kind(JsonNode? schema) => schema?["type"] switch
    {
        JsonValue v => v.GetValue<string>(),
        JsonArray a => a.Select(t => t!.GetValue<string>()).First(t => t != "null"),
        _ => "string",
    };

    private static bool Nullable(JsonNode? schema) => schema?["type"] is JsonArray a && a.Any(t => t!.GetValue<string>() == "null");

    internal static JsonNode? Coerce(JsonNode? value, JsonNode? schema)
    {
        switch (Kind(schema))
        {
            case "object":
                var props = (JsonObject)schema!["properties"]!;
                var source = value switch
                {
                    JsonObject o => o,
                    JsonArray { Count: > 0 } a when a[0] is JsonObject o => o,
                    JsonValue v when Text(v) is { Length: > 0 } s => WrapText(s, props),
                    _ => new JsonObject(),
                };
                var result = new JsonObject();
                foreach (var (name, child) in props)
                {
                    result[name] = Coerce(Find(source, name), child);
                }

                return result;

            case "array":
                var items = value switch
                {
                    JsonArray a => a.ToList(),
                    null => [],
                    JsonValue v when Text(v) is { Length: 0 } => [],
                    _ => [value],
                };
                return new JsonArray([.. items.Select(i => Coerce(i?.DeepClone(), schema!["items"]))]);

            case "number":
                return value is JsonValue n && n.TryGetValue<double>(out var d) ? JsonValue.Create(d)
                    : value is JsonValue t && double.TryParse(Text(t), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? JsonValue.Create(parsed)
                    : JsonValue.Create(0.5);

            default:
                var text = value switch
                {
                    null => null,
                    JsonValue v => Text(v),
                    JsonArray a => string.Join("; ", a.Select(x => x is JsonValue xv ? Text(xv) : x?.ToJsonString())),
                    _ => value.ToJsonString(),
                };
                if (schema?["enum"] is JsonArray allowed)
                {
                    var choices = allowed.Select(c => c!.GetValue<string>()).ToList();
                    return JsonValue.Create(choices.FirstOrDefault(c => string.Equals(c, text?.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? choices.FirstOrDefault(c => text is not null && text.Replace(' ', '_').Contains(c, StringComparison.OrdinalIgnoreCase))
                        ?? NeutralChoices.Select(n => choices.FirstOrDefault(c => string.Equals(c, n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(c => c is not null)
                        ?? choices[0]);
                }

                return string.IsNullOrWhiteSpace(text) || text is "null"
                    ? (Nullable(schema) ? null : JsonValue.Create(""))
                    : JsonValue.Create(text);
        }
    }

    /// <summary>A sentence where an object was wanted: it becomes the object's title (and summary, when there is one).</summary>
    private static JsonObject WrapText(string text, JsonObject props)
    {
        var wrapped = new JsonObject();
        foreach (var name in WrapInto.Where(props.ContainsKey))
        {
            wrapped[name] = text;
        }

        return wrapped;
    }

    /// <summary>A property by name, forgiving case and dashes ("Root-Cause" for root_cause).</summary>
    private static JsonNode? Find(JsonObject source, string name)
    {
        if (source.TryGetPropertyValue(name, out var exact))
        {
            return exact?.DeepClone();
        }

        var key = Key(name);
        return source.FirstOrDefault(p => Key(p.Key) == key).Value?.DeepClone();

        static string Key(string k) => k.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
    }

    private static string? Text(JsonValue v) => v.GetValueKind() switch
    {
        JsonValueKind.String => v.GetValue<string>(),
        JsonValueKind.Null => null,
        _ => v.ToJsonString(),
    };
}
