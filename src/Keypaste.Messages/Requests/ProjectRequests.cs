namespace Keypaste.Messages.Requests;

/// <summary>What a person's terminal asks of a vault's projects: the list of them, one of them, or how one's stages differ.</summary>
/// <param name="Project">The project, or null for every project.</param>
/// <param name="Compares">Whether its stages are compared instead of listed with their variables.</param>
public sealed record ProjectQuestion(string? Project, bool Compares = false)
{
    /// <summary>The two stages compared, or null for the first stage with every other.</summary>
    public (string A, string B)? Stages { get; init; }
}

/// <summary>One variable an item gives a stage, by name.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Item">The item, without its UUID.</param>
/// <param name="Key">The variable's name.</param>
public sealed record ProjectKey(string Stage, EntryName Item, string Key);

/// <summary>How two stages of a project differ. Holds no value.</summary>
/// <param name="A">The first stage.</param>
/// <param name="B">The second stage.</param>
/// <param name="Lines">Every difference; none when both hold the same usable keys and share no value.</param>
public sealed record StageComparison(string A, string B, IReadOnlyList<EnvDiffLine> Lines);

/// <summary>
/// The answer to a <see cref="ProjectQuestion"/>. Names only, never a value.
/// </summary>
/// <param name="Projects">Every project, or the one asked about; empty when the vault has none by that name.</param>
public sealed record ProjectReading(IReadOnlyList<ProjectListing> Projects)
{
    /// <summary>What the person should know of the vault's tags and records, each one sanitized sentence.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The variables each item gives each stage, for one project that is listed.</summary>
    public IReadOnlyList<ProjectKey> Keys { get; init; } = [];

    /// <summary>The stages compared; empty when the project has one stage, or not the ones asked about.</summary>
    public IReadOnlyList<StageComparison> Comparisons { get; init; } = [];
}
