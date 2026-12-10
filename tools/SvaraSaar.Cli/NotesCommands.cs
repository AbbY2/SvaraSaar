using System.Globalization;
using System.Text;
using SvaraSaar.Ai;
using SvaraSaar.Core;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Cli;

internal static class NotesCommands
{
    /// <summary>Make notes for finished conversations with the model set in settings.json.</summary>
    public static async Task<int> Process(string? day, long? conversation, bool force, CancellationToken ct)
    {
        var paths = new AppPaths();
        var settings = SettingsFile.Load(paths.SettingsPath);
        if (settings.Notes.Engine == NotesEngine.BuiltIn)
        {
            Console.WriteLine("Notes are made by the built-in model inside the SvaraSaar app (Settings › Notes): it runs while the app");
            Console.WriteLine("is open and makes notes after each conversation by itself. Open the app, or press Make notes on Today.");
            return 2;
        }

        if (settings.Notes.Engine != NotesEngine.OpenAiCompatible || settings.Notes.Endpoint is null || settings.Notes.Model.Length == 0)
        {
            Console.WriteLine($"No note-making model is set (notes.engine = {settings.Notes.Engine}). Either:");
            Console.WriteLine("  - in Claude Code, connect the svarasaar MCP server and run the svarasaar-process skill (no API key), or");
            Console.WriteLine($"  - set notes.engine = \"openAiCompatible\", notes.endpoint and notes.model in {paths.SettingsPath}");
            Console.WriteLine("    (Foundry Local / Ollama need no key; for a cloud key run `svarasaar keys set <name>` and set notes.apiKeyName).");
            return 2;
        }

        var key = settings.Notes.ApiKeyName is { } name ? new SecretStore(paths.SecretsPath).Get(name) : null;
        using var model = ChatClientNoteModel.ForOpenAiCompatible(settings.Notes.Endpoint, settings.Notes.Model, key);
        using var db = Open(paths);
        var conversations = new ConversationStore(db, settings.Conversations);
        var notes = new NotesStore(db);
        conversations.CloseIdle(DateTimeOffset.UtcNow);
        var processor = new NotesProcessor(conversations, notes, settings, model);

        if (conversation is { } id)
        {
            Print(await processor.ProcessAsync(id, force, ct).ConfigureAwait(false));
            return 0;
        }

        var summary = await processor.ProcessPendingAsync(ParseDay(day), ct).ConfigureAwait(false);
        foreach (var r in summary.Processed)
        {
            Print(r);
        }

        foreach (var f in summary.Failed)
        {
            Console.Error.WriteLine($"conversation {f.ConversationId} FAILED: {f.Error}");
        }

        Console.WriteLine($"{summary.Processed.Count} processed, {summary.Failed.Count} failed.");
        return summary.Failed.Count == 0 ? 0 : 1;
    }

    /// <summary>Print the day's hand-off page.</summary>
    public static int Day(string? day)
    {
        var paths = new AppPaths();
        var settings = SettingsFile.Load(paths.SettingsPath);
        using var db = Open(paths);
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(new DailyHandoff(new ConversationStore(db, settings.Conversations), new NotesStore(db), null, new EventLog(db)).Build(ParseDay(day) ?? DateOnly.FromDateTime(DateTime.Now)));
        return 0;
    }

    /// <summary>Store an API key sealed to this Windows account. The key is typed by the user and never echoed.</summary>
    public static int SetKey(string name)
    {
        Console.Write($"Paste the API key for '{name}' (input hidden, empty = remove): ");
        var key = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (k.Key == ConsoleKey.Backspace && key.Length > 0)
            {
                key.Length--;
            }
            else if (!char.IsControl(k.KeyChar))
            {
                key.Append(k.KeyChar);
            }
        }

        Console.WriteLine();
        new SecretStore(new AppPaths().SecretsPath).Set(name, key.ToString());
        Console.WriteLine(key.Length == 0 ? $"Removed '{name}'." : $"Saved '{name}' (encrypted for this Windows user).");
        return 0;
    }

    public static int ShowSettings()
    {
        var paths = new AppPaths();
        SettingsFile.Load(paths.SettingsPath);
        Console.WriteLine($"Settings: {paths.SettingsPath}");
        Console.WriteLine($"Data:     {paths.DataDir}");
        Console.WriteLine();
        Console.WriteLine(File.ReadAllText(paths.SettingsPath));
        return 0;
    }

    private static Microsoft.Data.Sqlite.SqliteConnection Open(AppPaths paths)
    {
        paths.EnsureCreated();
        return SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
    }

    private static DateOnly? ParseDay(string? day) =>
        string.IsNullOrWhiteSpace(day) ? null : DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void Print(ImportResult r) =>
        Console.WriteLine(r.Skipped
            ? $"conversation {r.ConversationId}: skipped ({r.Category})"
            : $"conversation {r.ConversationId}: {r.Notes} notes, {r.TodosAdded} new to-dos, {r.TodosUpdated} updated");
}
