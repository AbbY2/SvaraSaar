namespace SvaraSaar.Core.Settings;

/// <summary>Which model makes notes.</summary>
public enum NotesEngine
{
    /// <summary>No automatic notes; Claude Code (or another MCP client) makes them through the MCP server.</summary>
    Assistant,

    /// <summary>Any OpenAI-compatible chat endpoint: Foundry Local, Ollama, OpenAI, Groq and others.</summary>
    OpenAiCompatible,

    /// <summary>A small model SvaraSaar downloads once and runs on this PC (Foundry Local, in the app): no key, no setup.</summary>
    BuiltIn,
}

public sealed record NotesSettings
{
    public NotesEngine Engine { get; init; } = NotesEngine.Assistant;

    /// <summary>For <see cref="NotesEngine.OpenAiCompatible"/>, for example http://localhost:5273/v1 (Foundry Local).</summary>
    public Uri? Endpoint { get; init; }

    public string Model { get; init; } = "";

    /// <summary>For <see cref="NotesEngine.BuiltIn"/>: the Foundry Local catalog alias of the model to run.</summary>
    public string BuiltInModel { get; init; } = "qwen3.5-2b-text";

    /// <summary>Name of the stored API key (DPAPI); null for local endpoints that need none.</summary>
    public string? ApiKeyName { get; init; }

    /// <summary>How the user is named in prompts and transcripts.</summary>
    public string MyName { get; init; } = "Me";

    /// <summary>Ask also finds what was said in other words (a 118 MB model on this PC; indexing waits for the charger).</summary>
    public bool MeaningSearch { get; init; } = true;

    /// <summary>Free-text profile: role, projects, people and how their names get misheard, side projects to keep out.</summary>
    public string Profile { get; init; } = "I work in software. I speak English, Hindi and Hinglish.";

    public IReadOnlyList<string> Projects { get; init; } = ["Work", "Personal", "Other"];

    /// <summary>Transcript size per model call; long calls are sent in parts and merged.</summary>
    public int ChunkTokens { get; init; } = 6000;

    /// <summary>Default note template id (general, standup, client, sales, interview, one-on-one).</summary>
    public string Template { get; init; } = "general";

    /// <summary>Also delete the transcript of conversations skipped as personal or small talk.</summary>
    public bool DeleteNonWorkText { get; init; }
}
