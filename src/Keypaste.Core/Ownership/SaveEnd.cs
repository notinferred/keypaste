namespace Keypaste.Core.Ownership;

/// <summary>How a save the person allowed for an agent ended, for the owner to tell them; never the value.</summary>
/// <param name="Agent">The agent it was saved for, as its card named it.</param>
/// <param name="Field">The field or variable, sanitized.</param>
/// <param name="Where">The item, or the project and environment, sanitized.</param>
/// <param name="Problem">keypaste's own words for why it was not saved, or null once it was.</param>
/// <param name="Locked">Whether the vault locked before it was saved.</param>
/// <param name="InProject">Whether <paramref name="Where"/> is a project and its environment.</param>
public sealed record SaveEnd(string Agent, string Field, string Where, string? Problem = null, bool Locked = false, bool InProject = false)
{
    /// <summary>The item's folder where another item has its title, sanitized and empty at the top of the vault; null otherwise.</summary>
    public string? Folder { get; init; }

    /// <summary>Whether the saved vault's history lacks what the item was before the save.</summary>
    public bool HistoryDropped { get; init; }

    /// <summary>Whether the vault holds it.</summary>
    public bool Saved => Problem is null;

    /// <summary>What a save the request's end came before says.</summary>
    internal static string Withdrawn(SessionLifetime lifetime, CancellationToken waiting) =>
        !lifetime.IsLive ? "the vault locked first" : waiting.IsCancellationRequested ? $"{lifetime.WithdrawnBecause} first" : "the request ended first";
}
