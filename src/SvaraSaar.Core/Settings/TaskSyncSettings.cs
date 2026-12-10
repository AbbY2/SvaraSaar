namespace SvaraSaar.Core.Settings;

public enum TaskTarget
{
    None,
    GitHub,
    Jira,
    AzureDevOps,
    MicrosoftToDo,
}

/// <summary>
/// Where "Send to …" pushes to-dos. The access token (GitHub or Azure DevOps personal access token, Jira API token,
/// Microsoft Graph token) is kept in the encrypted secret store as "tasks-token", never in settings.json.
/// </summary>
public sealed record TaskSyncSettings
{
    public TaskTarget Target { get; init; } = TaskTarget.None;

    /// <summary>GitHub: "owner/repo".</summary>
    public string GitHubRepo { get; init; } = "";

    /// <summary>Jira Cloud: site URL (https://yourteam.atlassian.net), project key and the account email.</summary>
    public string JiraSite { get; init; } = "";

    public string JiraProject { get; init; } = "";

    public string JiraEmail { get; init; } = "";

    /// <summary>Azure DevOps: organization, project, and the state that means done in its process (Done, Closed).</summary>
    public string AdoOrganization { get; init; } = "";

    public string AdoProject { get; init; } = "";

    public string AdoDoneState { get; init; } = "Done";

    /// <summary>Microsoft To Do: the list id (from Graph: GET /me/todo/lists).</summary>
    public string ToDoListId { get; init; } = "";
}
