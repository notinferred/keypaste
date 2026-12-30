namespace Keypaste.Model;

/// <summary>One environment of a project, as a listing shows it.</summary>
/// <param name="Name">The environment's name.</param>
/// <param name="IsProtected">Whether every release through a session is asked about live (<see cref="EnvProfileNames.IsProtected"/>).</param>
/// <param name="Members">The entries whose own tag puts them in it, in ordinal order of path.</param>
public sealed record ProjectEnvironment(string Name, bool IsProtected, IReadOnlyList<EntryName> Members)
{
    /// <summary>Each item of <see cref="Members"/> with its UUID, for a person's screen, so two of one name are both listed and each is reached as itself.</summary>
    public IReadOnlyList<EntryName> Items { get; init; } = Members;
}

/// <summary>One project: the entries tagged for it.</summary>
/// <param name="Name">The project's name.</param>
/// <param name="Environments">Its environments, <c>dev</c> first and protected ones last.</param>
public sealed record ProjectListing(string Name, IReadOnlyList<ProjectEnvironment> Environments);

/// <summary>One environment an entry's own tags put it in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
public sealed record ProjectMembership(string Project, string Environment)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Project}/{Environment}";
}
