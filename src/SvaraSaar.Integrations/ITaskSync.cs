using SvaraSaar.Core.Model;

namespace SvaraSaar.Integrations;

/// <summary>
/// Pushes to-dos to an external tracker (Microsoft To Do, Jira, Azure DevOps, GitHub Issues) and
/// returns the tracker's id, which is stored in <see cref="Todo.ExternalId"/>. Planned for v1.
/// </summary>
public interface ITaskSync
{
    string Name { get; }

    Task<string> PushAsync(Todo todo, CancellationToken cancellationToken);

    Task UpdateStatusAsync(Todo todo, CancellationToken cancellationToken);
}
