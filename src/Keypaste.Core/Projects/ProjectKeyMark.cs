namespace Keypaste.Core.Projects;

/// <summary>What a project's record says of one key: whether the person marked it "not secret", and each time the mark was taken off.</summary>
/// <remarks>
/// Taking the mark off leaves an ID, and marking the key again names every such ID it saw. A mark holds only while it has seen them all, so
/// joining two copies' marks in any order never brings back one that either copy took off.
/// </remarks>
/// <param name="Key">The key.</param>
/// <param name="Off">The ID of each time the mark was taken off.</param>
/// <param name="Seen">The IDs in <paramref name="Off"/> the mark was made after, or null for a key with no mark.</param>
internal sealed record ProjectKeyMark(string Key, IReadOnlyList<string> Off, IReadOnlyList<string>? Seen)
{
    /// <summary>Whether the person says the key's values are not secret.</summary>
    internal bool IsNotSecret => Seen is { } seen && Off.All(id => seen.Contains(id, StringComparer.Ordinal));

    /// <summary>The mark as the person made it just now.</summary>
    internal ProjectKeyMark Marked() => this with { Seen = Off };

    /// <summary>The mark as it is taken off, under a new ID.</summary>
    internal ProjectKeyMark TakenOff(string id) => new(Key, [.. Off, id], null);

    /// <summary>One mark from two copies' of one key.</summary>
    internal ProjectKeyMark With(ProjectKeyMark other) => new(
        Key,
        Joined(Off, other.Off),
        Seen is null || other.Seen is null ? Seen ?? other.Seen : Joined(Seen, other.Seen));

    /// <summary>Each key's mark once, from any number of copies, in the order of the keys' names.</summary>
    internal static IReadOnlyList<ProjectKeyMark> Join(IEnumerable<ProjectKeyMark> marks) =>
        [.. marks.GroupBy(mark => mark.Key, StringComparer.Ordinal).Select(same => same.Aggregate((one, other) => one.With(other))).OrderBy(mark => mark.Key, StringComparer.Ordinal)];

    private static List<string> Joined(IReadOnlyList<string> one, IReadOnlyList<string> other) => [.. one.Union(other, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
