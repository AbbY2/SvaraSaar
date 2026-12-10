using System.Text.Json.Nodes;

namespace SvaraSaar.Ai;

/// <summary>
/// JSON schema for one conversation's notes. Strict-mode safe for every provider: every object has
/// additionalProperties false and lists every property as required; notes use one flat shape (no anyOf).
/// The project list comes from settings, so renaming projects needs no code change.
/// </summary>
public static class ExtractionSchema
{
    public static readonly string[] NoteTypes = ["bug_explanation", "feature_requirement", "decision", "info", "question"];

    public static readonly string[] TodoKinds =
        ["bug_fix", "enhancement", "deploy", "git", "test_verify", "follow_up", "decision_pending", "learning", "personal", "other"];

    public static readonly string[] Categories = ["work", "personal", "small_talk"];

    public static JsonObject Build(IEnumerable<string> projects)
    {
        var projectNames = projects.Concat(["Personal", "Other"]).Distinct(StringComparer.Ordinal).ToArray();
        JsonObject Project() => Enum(projectNames);

        return Obj(new()
        {
            ["conversation"] = Obj(new()
            {
                ["title"] = Str(), ["summary"] = Str(), ["people"] = StrList(), ["project"] = Project(), ["category"] = Enum(Categories),
            }),
            ["topics"] = List(Obj(new()
            {
                ["title"] = Str(), ["same_as"] = StrOrNull(), ["summary"] = Str(), ["points"] = StrList(),
            })),
            ["notes"] = List(Obj(new()
            {
                ["type"] = Enum(NoteTypes), ["project"] = Project(), ["topic"] = Str(), ["title"] = Str(),
                ["problem"] = StrOrNull(), ["root_cause"] = StrOrNull(), ["fix"] = StrOrNull(), ["modules_or_files"] = StrList(),
                ["how_to_verify"] = StrOrNull(), ["what"] = StrOrNull(), ["why"] = StrOrNull(), ["acceptance_criteria"] = StrList(),
                ["screens_apis_db"] = StrList(), ["decision"] = StrOrNull(), ["by_whom"] = StrOrNull(), ["reason"] = StrOrNull(),
                ["text"] = StrOrNull(), ["question"] = StrOrNull(), ["waiting_on"] = StrOrNull(), ["evidence_quote"] = Str(),
            })),
            ["todos"] = List(Obj(new()
            {
                ["title"] = Str(), ["detail"] = Str(), ["kind"] = Enum(TodoKinds), ["priority"] = Enum(Core.Model.Priorities.Order),
                ["owner"] = Str(), ["due"] = StrOrNull(), ["project"] = Project(), ["topic"] = Str(),
                ["status"] = Enum(["open", "done"]), ["same_as"] = StrOrNull(), ["evidence_quote"] = Str(), ["confidence"] = new JsonObject { ["type"] = "number" },
            })),
        });
    }

    private static JsonObject Obj(Dictionary<string, JsonNode> properties)
    {
        var props = new JsonObject();
        foreach (var (k, v) in properties)
        {
            props[k] = v;
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray([.. properties.Keys.Select(k => (JsonNode)k)]),
            ["additionalProperties"] = false,
        };
    }

    private static JsonObject Str() => new() { ["type"] = "string" };

    private static JsonObject StrOrNull() => new() { ["type"] = new JsonArray("string", "null") };

    private static JsonObject StrList() => List(Str());

    private static JsonObject List(JsonNode items) => new() { ["type"] = "array", ["items"] = items };

    private static JsonObject Enum(IEnumerable<string> values) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]) };
}
