using System.Text.Json;
using System.Text.Json.Nodes;
using SvaraSaar.Ai;

namespace SvaraSaar.Tests;

public sealed class SchemaFitTests
{
    private static readonly JsonObject Schema = ExtractionSchema.Build(["Work", "CRM"]);

    private static ExtractionResult Read(string json) => ExtractionJson.Parse(json);

    [Fact]
    public void A_sentence_where_the_conversation_object_belongs_becomes_its_title_and_summary()
    {
        // What Qwen 3.5 2B actually wrote on Foundry Local (shortened): "conversation" as a sentence, no todos key.
        var answer = """
            Here are the notes:
            {"conversation": "Invoice API timeout fix and dashboard timezone bug",
             "topics": [{"title": "Invoice API timeout fix", "same_as": null, "summary": "Index on the stored procedure.", "points": ["Fix by Thursday"]}],
             "notes": [{"type": "Decision", "project": "crm", "topic": "Sprint", "title": "Angular upgrade next sprint",
                        "decision": "Upgrade next sprint", "evidence_quote": "is sprint mein Angular upgrade nahi karenge", "extra": 1}]}
            Hope this helps!
            """;
        var fitted = JsonNode.Parse(SchemaFit.Fit(answer, Schema))!;

        Assert.Equal("Invoice API timeout fix and dashboard timezone bug", (string?)fitted["conversation"]!["title"]);
        Assert.Equal("Invoice API timeout fix and dashboard timezone bug", (string?)fitted["conversation"]!["summary"]);
        Assert.Equal("Other", (string?)fitted["conversation"]!["project"]);       // missing → neutral choice
        Assert.Equal("work", (string?)fitted["conversation"]!["category"]);
        Assert.Equal("decision", (string?)fitted["notes"]![0]!["type"]);          // case fixed
        Assert.Equal("CRM", (string?)fitted["notes"]![0]!["project"]);
        Assert.Null(fitted["notes"]![0]!["extra"]);                              // unknown key dropped
        Assert.Empty(fitted["todos"]!.AsArray());                               // missing list → empty

        var e = Read(fitted.ToJsonString());                                     // and the importer's types accept it
        Assert.Equal("Invoice API timeout fix", e.Topics[0].Title);
    }

    [Fact]
    public void An_answer_cut_off_at_the_token_limit_keeps_every_whole_item()
    {
        var cut = """
            {"conversation": {"title": "Standup", "summary": "Fixes", "people": ["Ravi"], "project": "Work", "category": "work"},
             "topics": [],
             "notes": [],
             "todos": [
               {"title": "Fix invoice API timeout", "detail": "Add index", "kind": "bug_fix", "priority": "P1", "owner": "Ravi",
                "due": "Thursday", "project": "CRM", "topic": "Invoice", "status": "open", "same_as": null,
                "evidence_quote": "Thursday tak QA ko build bhej dunga", "confidence": 0.9},
               {"title": "Fix dashboard filter", "detail": "UTC shown instead of IST", "kind": "bug_fix", "prio
            """;
        var fitted = JsonNode.Parse(SchemaFit.Fit(cut, Schema))!;

        var todo = Assert.Single(fitted["todos"]!.AsArray());
        Assert.Equal("Fix invoice API timeout", (string?)todo!["title"]);
        Assert.Equal(0.9, (double)todo["confidence"]!);
        Assert.Equal("Standup", (string?)fitted["conversation"]!["title"]);
    }

    [Fact]
    public void Values_of_the_wrong_kind_are_turned_into_the_kind_the_schema_wants()
    {
        var answer = """
            {"conversation": {"title": "x", "summary": "y", "people": "Ravi", "project": "Work", "category": "WORK"},
             "todos": {"title": "Send payment key", "priority": "urgent", "confidence": "0.7", "due": null, "owner": ["Abby"], "kind": "follow up"}}
            """;
        var fitted = JsonNode.Parse(SchemaFit.Fit(answer, Schema))!;

        Assert.Equal("Ravi", (string?)fitted["conversation"]!["people"]![0]);   // one value → list of one
        var todo = fitted["todos"]![0]!;                                       // one object → list of one
        Assert.Equal(0.7, (double)todo["confidence"]!);                         // "0.7" → 0.7
        Assert.Equal("Abby", (string?)todo["owner"]);                           // list → text
        Assert.Equal("follow_up", (string?)todo["kind"]);                       // nearest allowed word
        Assert.Equal("none", (string?)todo["priority"], ignoreCase: true);      // unknown → neutral
        Assert.Null(todo["due"]);                                              // nullable stays null
        Assert.Equal("", (string?)todo["evidence_quote"]);                      // missing → empty (checked later)
    }

    [Fact]
    public void An_answer_with_no_json_is_refused_and_the_outline_lists_every_key()
    {
        Assert.Throws<JsonException>(() => SchemaFit.Fit("Sorry, I cannot help with that.", Schema));
        var outline = SchemaFit.Outline(Schema);
        foreach (var key in new[] { "\"conversation\":", "\"evidence_quote\":", "\"todos\":", "\"confidence\":0.8" })
        {
            Assert.Contains(key, outline, StringComparison.Ordinal);
        }

        Assert.Contains("work|personal|small_talk", outline, StringComparison.Ordinal);
        Assert.Contains("\"priority\":\"none|P0|P0-1", outline, StringComparison.Ordinal);   // a small model copying the first word gets no priority, not P0
        Assert.Contains("\"project\":\"Work|CRM|Personal|Other\"", outline, StringComparison.Ordinal);
    }
}
