using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Approval;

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
}

/// <summary>The one place that says what a request's agent may name.</summary>
internal static class AgentSight
{
    /// <summary>Reads what a request's agent may name, by the patterns its bridge was started with.</summary>
    /// <param name="patterns">The patterns.</param>
    /// <param name="sight">What it may name, or null.</param>
    /// <param name="problem">Why a pattern can't be used, otherwise empty.</param>
    /// <returns>Whether every pattern can be used; without that the request is refused.</returns>
    internal static bool TryRead(IReadOnlyList<string> patterns, [NotNullWhen(true)] out IAgentSight? sight, out string problem)
    {
        var isRead = EntryExposure.TryCreate(patterns, out var exposure, out var error);
        (sight, problem) = (exposure, error ?? string.Empty);
        return isRead;
    }
}
