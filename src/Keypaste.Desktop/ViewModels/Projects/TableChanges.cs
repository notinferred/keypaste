namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What is unsaved in a project's table, let go of by one table until that project's table takes it back.</summary>
/// <param name="Project">The project.</param>
/// <param name="Drafts">What was typed, by key and environment.</param>
/// <param name="Made">The keys that are new.</param>
/// <param name="Removed">The keys taken out.</param>
/// <param name="Added">The environments that are new.</param>
internal sealed record TableChanges(string Project, IReadOnlyList<(string Key, string Environment, TableDraft Draft)> Drafts, IReadOnlyList<string> Made, IReadOnlyList<string> Removed, IReadOnlyList<string> Added)
{
    /// <summary>The key still being added, or null.</summary>
    internal NewKeyRow? Adding { get; init; }

    /// <summary>Clears every value typed, once a table has its own copy or none is to take them.</summary>
    internal void Clear()
    {
        Adding?.Dispose();

        foreach (var (_, _, draft) in Drafts)
        {
            draft.Dispose();
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Project;
}
