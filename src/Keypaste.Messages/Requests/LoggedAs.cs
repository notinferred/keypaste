namespace Keypaste.Messages.Requests;

/// <summary>What the person's own log says where the reply tells the program less, such as why nothing was found; never on the wire.</summary>
/// <param name="Method">How it was decided.</param>
/// <param name="Reason">keypaste's own words, which may name what the program can't find.</param>
internal sealed record LoggedAs(AuditMethod Method, string Reason)
{
    /// <summary>Each item it is about, as <see cref="EntryName.Shown"/> writes it.</summary>
    internal IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>The UUID as hex of each item it is about.</summary>
    internal IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>What settled it, or null where nothing the person or keypaste set did, as for what isn't there.</summary>
    internal AuditDecider? Decided { get; init; }
}
