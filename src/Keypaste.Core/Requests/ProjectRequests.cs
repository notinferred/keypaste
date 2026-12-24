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
/// <param name="Question">What is asked; its project is left out when <see cref="SealedFile"/> names it.</param>
public sealed record ProjectNamesRequest(ProjectQuestion Question)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The folder whose <c>.env.keypaste</c> names the project, or null when the command line named it.</summary>
    public string? Folder { get; init; }

    /// <summary>That file's bytes as read, which the owner verifies, or null.</summary>
    public byte[]? SealedFile { get; init; }

    /// <summary>Whether an AI tool's marker is in the terminal's environment, which only ever makes the owner refuse.</summary>
    public bool UnderAgent { get; init; }
}

/// <summary>An owner's answer to a <see cref="ProjectNamesRequest"/>.</summary>
/// <param name="Reading">The names, or null when it did not answer.</param>
/// <param name="Method"><see cref="AuditMethod.LookedUp"/> for an answer; <see cref="AuditMethod.InvalidRequest"/> when what was asked can't be answered anywhere; any other when the terminal may open the vault itself.</param>
/// <param name="Reason">Why not, in keypaste's own words; otherwise empty.</param>
public sealed record ProjectNamesReply(ProjectReading? Reading, AuditMethod Method, string Reason);

/// <summary>A terminal asking the app with the vault open to link a folder to a project: <c>keypaste project use</c>.</summary>
/// <param name="Folder">The folder.</param>
/// <param name="Project">The project, or null for the one the folder's file names.</param>
public sealed record LinkFolderRequest(string Folder, string? Project)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The bytes of the <c>.env.keypaste</c> the folder holds, or null when it holds none.</summary>
    public byte[]? File { get; init; }
}

/// <summary>What an owner did with a <see cref="LinkFolderRequest"/>.</summary>
/// <param name="Linked">Whether the folder's file is sealed for the project and the person allowed the folder.</param>
/// <param name="Method">How that was decided.</param>
/// <param name="Reason">Why not, or what could not be kept, in keypaste's own words; otherwise empty.</param>
public sealed record LinkFolderReply(bool Linked, AuditMethod Method, string Reason)
{
    /// <summary>The project's name, when linked.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>Whether the person's Yes for the folder is kept on this computer.</summary>
    public bool Allowed { get; init; }

    /// <summary>How many of the file's lines hold a value in the clear.</summary>
    public int Literals { get; init; }

    /// <summary>What sealing rewrote in a file that named no project, or empty.</summary>
    public string Rewrote { get; init; } = string.Empty;
}
