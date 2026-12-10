using System.ClientModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI;

namespace SvaraSaar.Ai;

/// <summary>A model's answer: the JSON text and the token counts when the provider reports them.</summary>
public sealed record ModelAnswer(string Json, long? InputTokens = null, long? OutputTokens = null);

/// <summary>Something that turns the prompt and one conversation into extraction JSON.</summary>
public interface INoteModel
{
    /// <summary>For processing_runs and the status bar, for example "openai-compatible:phi-4-mini".</summary>
    string Name { get; }

    Task<ModelAnswer> ExtractAsync(string systemPrompt, string input, JsonObject schema, CancellationToken cancellationToken);

    /// <summary>
    /// True for small local models: a note or to-do whose evidence quote is not in the transcript is dropped instead
    /// of kept with lower confidence (small models sometimes copy items from the prompt's context).
    /// </summary>
    bool RequiresEvidence => false;
}

/// <summary>
/// Any chat model behind Microsoft.Extensions.AI's IChatClient, asked for strict JSON-schema output.
/// <see cref="ForOpenAiCompatible"/> covers Foundry Local, Ollama, OpenAI, Groq and other OpenAI-style endpoints.
/// </summary>
public sealed class ChatClientNoteModel(IChatClient client, string name) : INoteModel, IDisposable
{
    public string Name { get; } = name;

    public static ChatClientNoteModel ForOpenAiCompatible(Uri endpoint, string model, string? apiKey) =>
        ForOpenAiCompatible(endpoint, model, apiKey, null);

    /// <summary>
    /// <paramref name="smallLocal"/>: a small model on this PC (the built-in engine). It can take minutes for one meeting,
    /// so the client waits that long (instead of the SDK's 100 seconds) and does not retry, which would only repeat the
    /// same work. Its server does not enforce JSON schemas, so the model is shown the expected shape in the prompt, may
    /// write a longer answer, and its answer is fitted to the schema (<see cref="SchemaFit"/>).
    /// </summary>
    public static ChatClientNoteModel ForOpenAiCompatible(Uri endpoint, string model, string? apiKey, TimeSpan? smallLocal)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var options = new OpenAIClientOptions { Endpoint = endpoint };
        if (smallLocal is { } wait)
        {
            options.NetworkTimeout = wait;
            options.RetryPolicy = new System.ClientModel.Primitives.ClientRetryPolicy(maxRetries: 0);
        }

        // Local endpoints ignore the key, but the SDK requires one.
        var chat = new OpenAI.Chat.ChatClient(model, new ApiKeyCredential(string.IsNullOrEmpty(apiKey) ? "local" : apiKey), options);
        return new ChatClientNoteModel(chat.AsIChatClient(), $"openai-compatible:{model}") { FitToSchema = smallLocal is not null };
    }

    /// <summary>For models whose server does not enforce the schema: show the shape, allow room, fit the answer.</summary>
    public bool FitToSchema { get; init; }

    public bool RequiresEvidence => FitToSchema;

    public async Task<ModelAnswer> ExtractAsync(string systemPrompt, string input, JsonObject schema, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var options = new ChatOptions
        {
            Temperature = 0.2f,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonSerializer.SerializeToElement(schema), "conversation_notes"),
        };
        if (FitToSchema)
        {
            options.MaxOutputTokens = 4096;      // the local server stops at 2,048 by default, mid-answer
            systemPrompt += "\n\nReply with one JSON object only, no other text, in exactly this shape " +
                            "(a|b means one of those words; keep every key; use [] or null when there is nothing; be brief). " +
                            "Every evidence_quote is words copied exactly from the transcript, as spoken. Only list what was said " +
                            "in this transcript; open to-dos listed in the input are only for same_as, never copy them:\n" +
                            SchemaFit.Outline(schema);
        }

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, systemPrompt), new ChatMessage(ChatRole.User, input)], options, cancellationToken)
            .ConfigureAwait(false);
        var json = FitToSchema ? SchemaFit.Fit(response.Text, schema) : response.Text;
        return new ModelAnswer(json, response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount);
    }

    public void Dispose() => client.Dispose();
}
