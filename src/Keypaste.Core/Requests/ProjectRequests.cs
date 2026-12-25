using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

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
/// The answer to a <see cref="ProjectQuestion"/>, read the same way from a vault the command opened and from one the keypaste app has open.
/// Names only, never a value.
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

/// <summary>A terminal asking the app with the vault open for the names in its projects: <c>keypaste project ls</c>, <c>show</c> and <c>diff</c>.</summary>
/// <param name="Question">What is asked.</param>
public sealed record ProjectNamesRequest(ProjectQuestion Question)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether an AI tool's marker is in the terminal's environment, which only ever makes the owner refuse.</summary>
    public bool UnderAgent { get; init; }
}

/// <summary>An owner's answer to a <see cref="ProjectNamesRequest"/>.</summary>
/// <param name="Reading">The names, or null when it did not answer.</param>
/// <param name="Method"><see cref="AuditMethod.LookedUp"/> for an answer; <see cref="AuditMethod.InvalidRequest"/> when what was asked can't be answered anywhere; any other when the terminal may open the vault itself.</param>
/// <param name="Reason">Why not, in keypaste's own words; otherwise empty.</param>
public sealed record ProjectNamesReply(ProjectReading? Reading, AuditMethod Method, string Reason);
