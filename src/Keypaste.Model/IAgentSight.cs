namespace Keypaste.Model;

/// <summary>What one agent may name of the open vault. Whoever holds the vault asks this, however what an agent sees is decided.</summary>
public interface IAgentSight
{
    /// <summary>How much of an entry the agent may name.</summary>
    /// <param name="name">The real, unsanitized name.</param>
    /// <param name="tags">The entry's own tags.</param>
    /// <returns>The reach.</returns>
    ExposureReach Reach(EntryName name, IEnumerable<string> tags);

    /// <summary>Whether the agent may name one field of an entry.</summary>
    /// <param name="name">The real, unsanitized name.</param>
    /// <param name="tags">The entry's own tags.</param>
    /// <param name="field">The field's name.</param>
    /// <returns><see langword="true"/> when it may.</returns>
    bool Permits(EntryName name, IEnumerable<string> tags, string field);

    /// <summary>An entry's tags without those of a project or environment the agent doesn't find, which it is told nothing of.</summary>
    /// <param name="name">The real, unsanitized name.</param>
    /// <param name="tags">The entry's own tags.</param>
    /// <returns>The tags.</returns>
    IReadOnlyList<string> Shown(EntryName name, IReadOnlyList<string> tags) => tags;
}
