namespace Keypaste.Core.Projects;

/// <summary>What one environment held of a key when it was read: which environment it was, and every item that held the key there with its value, none of which can be read from it.</summary>
/// <remarks>A name, a type and whether a value shows are left out: changing one replaces nothing a new value would be written over.</remarks>
public sealed record ProjectCellVersion
{
    private static readonly ValueMarks _marks = new();

    /// <summary>What the environment's ID leads to, or null where it has none yet.</summary>
    internal string? Place { get; init; }

    /// <summary>Each item that held the key, with a mark of its value.</summary>
    internal string Holders { get; init; } = string.Empty;

    internal static ProjectCellVersion Of(string? place, IEnumerable<EnvMember> holders) => new()
    {
        Place = place,
        Holders = string.Join(' ', holders.Select(holder => $"{holder.Entry.Uuid}/{_marks.Of(holder.Field)}/{_marks.Of(holder.Value)}/{_marks.Of(holder.Entry.References.GetValueOrDefault(holder.Field)?.Value)}").Order(StringComparer.Ordinal)),
    };

    internal static string? PlaceOf(ProjectPlaces places, string project, string environment) =>
        places.LiveNamed(project) is [var named, ..] && named.LiveStages(environment) is [var stage, ..] ? stage.Key : null;

    /// <summary>Whether this is what is there now; an environment that had no ID can have been given one since.</summary>
    internal bool IsStill(ProjectCellVersion now, ProjectPlaces places) =>
        (Place is null || places.KeyOf(Place) == now.Place) && string.Equals(Holders, now.Holders, StringComparison.Ordinal);

    /// <summary>Nothing of what was held.</summary>
    /// <returns>The words.</returns>
    public override string ToString() => "what a cell held";
}
