namespace Keypaste.Access;

/// <summary>An environment of a project, as a card names it and as a sentence does.</summary>
/// <param name="Project">The project's name.</param>
/// <param name="Environment">The environment's name.</param>
/// <param name="ProjectId">The project's ID.</param>
/// <param name="EnvironmentId">The environment's ID.</param>
public sealed record AskedPlace(string Project, string Environment, string ProjectId, string EnvironmentId)
{
    /// <summary>The place as a request names it.</summary>
    public KeyStage Stage => new(Project, Environment);

    /// <summary>The tags an item made here gets.</summary>
    internal IReadOnlyList<string> Tags => ProjectTag.TryFor(Project, Environment, out var tag, out _) ? [tag] : [];
}
