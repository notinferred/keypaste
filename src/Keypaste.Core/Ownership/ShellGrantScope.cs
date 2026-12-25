using Keypaste.Core.Home;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Ownership;

/// <summary>One stage of one vault's project, or every stage of it, as terminals' grants to load it are held.</summary>
/// <remarks>A folder's grant is held under the project ID its file names, which can be any record's of the project; one with no file under the name asked for.</remarks>
public sealed class ShellGrantScope
{
    private readonly string _vault;
    private readonly HashSet<string> _projects;
    private readonly string? _stage;

    private ShellGrantScope(string vault, HashSet<string> projects, string? stage)
    {
        _vault = vault;
        _projects = projects;
        _stage = stage;
    }

    /// <summary>A project's stage, or the whole project, in the open vault.</summary>
    /// <param name="vault">The open vault holding the project.</param>
    /// <param name="identity">That vault's identity.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="stage">The stage, or null for every stage, as deleting the project ends.</param>
    /// <returns>What its grants are held under.</returns>
    public static ShellGrantScope Of(Vault vault, VaultIdentity identity, string project, string? stage)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(project);

        HashSet<string> projects = [project, .. ProjectRecords.Group(ProjectRecords.Read(vault), project).Select(record => record.Id)];
        return new(identity.Key, projects, stage);
    }

    /// <summary>Whether a grant held for this vault, project and stage is one of them.</summary>
    internal bool Covers(string vault, string project, string stage) =>
        string.Equals(_vault, vault, StringComparison.Ordinal) && _projects.Contains(project) && (_stage is null || string.Equals(_stage, stage, StringComparison.Ordinal));
}
