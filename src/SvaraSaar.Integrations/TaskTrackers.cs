using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Integrations;

/// <summary>
/// Task sync clients. Each creates an item from a to-do (title, detail, the quote it came from) and closes it when the
/// to-do is done. External ids are stored as "github:42", "jira:ABC-12", "ado:1234", "todo:AAMk…".
/// Nothing is sent unless the user presses "Send to …"; only the to-do itself is sent, never the transcript.
/// </summary>
public static class TaskTrackers
{
    public static ITaskSync? Create(TaskSyncSettings settings, string? token, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        return settings.Target switch
        {
            TaskTarget.GitHub when settings.GitHubRepo.Contains('/', StringComparison.Ordinal) => new GitHubIssues(http, settings.GitHubRepo, token),
            TaskTarget.Jira when settings.JiraSite.Length > 0 && settings.JiraProject.Length > 0 =>
                new JiraIssues(http, new Uri(settings.JiraSite), settings.JiraProject, settings.JiraEmail, token),
            TaskTarget.AzureDevOps when settings.AdoOrganization.Length > 0 && settings.AdoProject.Length > 0 =>
                new AzureDevOpsWorkItems(http, settings.AdoOrganization, settings.AdoProject, settings.AdoDoneState, token),
            TaskTarget.MicrosoftToDo when settings.ToDoListId.Length > 0 => new MicrosoftToDoTasks(http, settings.ToDoListId, token),
            _ => null,
        };
    }

    internal static string Body(Todo todo) =>
        new StringBuilder()
            .AppendLine(todo.Detail)
            .AppendLine()
            .AppendLine(string.IsNullOrWhiteSpace(todo.Evidence) ? "" : $"Heard: \"{todo.Evidence}\"")
            .Append(CultureInfo.InvariantCulture, $"From SvaraSaar meeting notes (T{todo.Id}, {todo.LocalDay:yyyy-MM-dd})")
            .Append(todo.Priority == Priorities.None ? "" : $", priority {todo.Priority}")
            .Append(todo.Due is { } d ? string.Create(CultureInfo.InvariantCulture, $", due {d:yyyy-MM-dd}") : "")
            .ToString();

    internal static async Task<JsonNode> SendAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}: {(text.Length > 300 ? text[..300] : text)}");
        }

        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
    }

    internal static string Id(string externalId, string prefix) =>
        externalId.StartsWith(prefix + ":", StringComparison.Ordinal) ? externalId[(prefix.Length + 1)..] : throw new ArgumentException($"Not a {prefix} item: {externalId}");
}

/// <summary>GitHub Issues (REST, fine-grained or classic personal access token with issues:write).</summary>
public sealed class GitHubIssues(HttpClient http, string repo, string token) : ITaskSync
{
    public string Name => $"GitHub {repo}";

    public async Task<string> PushAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        using var request = Request(HttpMethod.Post, $"https://api.github.com/repos/{repo}/issues", new { title = todo.Title, body = TaskTrackers.Body(todo) });
        var issue = await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
        return "github:" + issue["number"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture);
    }

    public async Task UpdateStatusAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var number = TaskTrackers.Id(todo.ExternalId ?? "", "github");
        using var request = Request(HttpMethod.Patch, $"https://api.github.com/repos/{repo}/issues/{number}",
            new { state = todo.Status == TodoStatus.Open ? "open" : "closed", state_reason = todo.Status == TodoStatus.Dropped ? "not_planned" : todo.Status == TodoStatus.Done ? "completed" : null });
        await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string url, object body)
    {
        var r = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        r.Headers.UserAgent.ParseAdd("SvaraSaar/0.1");
        r.Headers.Accept.ParseAdd("application/vnd.github+json");
        return r;
    }
}

/// <summary>Jira Cloud issues (REST v3, account email + API token).</summary>
public sealed class JiraIssues(HttpClient http, Uri site, string project, string email, string token) : ITaskSync
{
    public string Name => $"Jira {project}";

    public async Task<string> PushAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var description = new
        {
            type = "doc",
            version = 1,
            content = new[] { new { type = "paragraph", content = new[] { new { type = "text", text = TaskTrackers.Body(todo) } } } },
        };
        using var request = Request(HttpMethod.Post, "rest/api/3/issue",
            new { fields = new { project = new { key = project }, summary = todo.Title, issuetype = new { name = "Task" }, description } });
        var issue = await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
        return "jira:" + issue["key"]!.GetValue<string>();
    }

    public async Task UpdateStatusAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        if (todo.Status == TodoStatus.Open)
        {
            return;
        }

        var key = TaskTrackers.Id(todo.ExternalId ?? "", "jira");
        using var list = Request(HttpMethod.Get, $"rest/api/3/issue/{key}/transitions", null);
        var transitions = (await TaskTrackers.SendAsync(http, list, cancellationToken).ConfigureAwait(false))["transitions"]?.AsArray() ?? [];
        var done = transitions.FirstOrDefault(t => t?["to"]?["statusCategory"]?["key"]?.GetValue<string>() == "done")
                   ?? transitions.FirstOrDefault(t => (t?["name"]?.GetValue<string>() ?? "").Contains("Done", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException($"No 'done' transition for {key}.");
        using var move = Request(HttpMethod.Post, $"rest/api/3/issue/{key}/transitions", new { transition = new { id = done["id"]!.GetValue<string>() } });
        await TaskTrackers.SendAsync(http, move, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string path, object? body)
    {
        var r = new HttpRequestMessage(method, new Uri(site, path)) { Content = body is null ? null : JsonContent.Create(body) };
        r.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}")));
        r.Headers.Accept.ParseAdd("application/json");
        return r;
    }
}

/// <summary>Azure DevOps work items (REST 7.1, personal access token with Work Items read and write).</summary>
public sealed class AzureDevOpsWorkItems(HttpClient http, string organization, string project, string doneState, string token) : ITaskSync
{
    public string Name => $"Azure DevOps {project}";

    public async Task<string> PushAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        using var request = Request(HttpMethod.Post, "$Task",
        [
            new { op = "add", path = "/fields/System.Title", value = todo.Title },
            new { op = "add", path = "/fields/System.Description", value = TaskTrackers.Body(todo).Replace("\n", "<br>", StringComparison.Ordinal) },
        ]);
        var item = await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
        return "ado:" + item["id"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture);
    }

    public async Task UpdateStatusAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        if (todo.Status == TodoStatus.Open)
        {
            return;
        }

        var id = TaskTrackers.Id(todo.ExternalId ?? "", "ado");
        using var request = Request(HttpMethod.Patch, id, [new { op = "add", path = "/fields/System.State", value = doneState }]);
        await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string item, object[] patch)
    {
        var url = $"https://dev.azure.com/{Uri.EscapeDataString(organization)}/{Uri.EscapeDataString(project)}/_apis/wit/workitems/{item}?api-version=7.1";
        var r = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(patch), Encoding.UTF8, "application/json-patch+json"),
        };
        r.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + token)));
        return r;
    }
}

/// <summary>Microsoft To Do (Microsoft Graph, a token with Tasks.ReadWrite).</summary>
public sealed class MicrosoftToDoTasks(HttpClient http, string listId, string token) : ITaskSync
{
    public string Name => "Microsoft To Do";

    public async Task<string> PushAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        using var request = Request(HttpMethod.Post, "",
            new
            {
                title = todo.Title,
                body = new { content = TaskTrackers.Body(todo), contentType = "text" },
                importance = todo.Priority.StartsWith("P0", StringComparison.Ordinal) ? "high" : "normal",
                dueDateTime = todo.Due is { } d ? new { dateTime = d.ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture), timeZone = "UTC" } : null,
            });
        var task = await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
        return "todo:" + task["id"]!.GetValue<string>();
    }

    public async Task UpdateStatusAsync(Todo todo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var id = TaskTrackers.Id(todo.ExternalId ?? "", "todo");
        using var request = Request(HttpMethod.Patch, "/" + Uri.EscapeDataString(id), new { status = todo.Status == TodoStatus.Open ? "notStarted" : "completed" });
        await TaskTrackers.SendAsync(http, request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string suffix, object body)
    {
        var r = new HttpRequestMessage(method, $"https://graph.microsoft.com/v1.0/me/todo/lists/{Uri.EscapeDataString(listId)}/tasks{suffix}")
        {
            Content = JsonContent.Create(body),
        };
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return r;
    }
}
