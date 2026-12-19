using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One name of a paste as its preview shows it: where it goes, what saving does to it, and which other stages change too. Holds no value.</summary>
/// <param name="Key">The name, as drawn, or the line it is on when it has none.</param>
/// <param name="Change">What saving does, in words.</param>
/// <param name="Also">Which other stages change with it, in words; empty when none.</param>
/// <param name="IsRefused">Whether it is not saved.</param>
internal sealed record EnvPastePreviewRow(string Key, string Change, string Also, bool IsRefused)
{
    internal bool HasAlso => Also.Length > 0;

    /// <summary>The whole reason a refused line is refused, for its tooltip; null for any other.</summary>
    internal string? Tip { get; init; }

    /// <summary>The type the line is given, such as "secret, guessed"; empty when it keeps its own.</summary>
    internal string TypeText { get; init; } = string.Empty;

    /// <summary>The type the line is given, or null when it keeps its own.</summary>
    internal FieldType? Type { get; init; }

    /// <summary>Whether <see cref="Type"/> is keypaste's guess, which its chip says until the person chooses one.</summary>
    internal bool TypeGuessed { get; init; }

    /// <summary>The line's type chip, such as "guessed Secret" or, once chosen, "Secret"; empty when it keeps its own type.</summary>
    internal string TypeChip => (Type ?? TypeMenu?.Options.FirstOrDefault(option => option.IsChosen)?.Type) is { } type
        ? TypeGuessed ? UseText.Guessed(FieldTypeWords.Name(type)) : FieldTypeWords.Name(type)
        : string.Empty;

    /// <summary>What a screen reader hears for the chip, such as "Type of NODE_ENV: guessed Text".</summary>
    internal string TypeSpoken => UseText.TypeOf(Key, TypeChip);

    /// <summary>The grouped type menu the chip opens, on the line's type; null for a line whose type is not chosen here.</summary>
    internal FieldTypeMenu? TypeMenu { get; init; }

    internal bool HasTypeMenu => TypeMenu is not null;

    /// <summary>"Link to Stripe · password": the one other item's field that holds the same value; empty when none does.</summary>
    internal string LinkLabel { get; init; } = string.Empty;

    internal bool HasLink => LinkLabel.Length > 0;

    /// <summary>Whether the line is saved as a reference to that field rather than a copy.</summary>
    internal bool IsLinked { get; init; }

    /// <summary>Links the line to that field, or copies it again; null when nothing holds its value.</summary>
    internal RelayCommand? ToggleLink { get; init; }

    /// <summary>"→ field on acme-api · dev" beside the name: the item, or the project for one of its own items, and the stage its value is written to; empty for a refused line.</summary>
    internal string Destination { get; init; } = string.Empty;

    /// <summary>What a screen reader hears for the name, such as "DATABASE_URL, field on acme-api, stage dev"; the name alone for a refused line.</summary>
    internal string Spoken { get; init; } = string.Empty;

    /// <summary>How a screen of <paramref name="project"/> shows one row of a plan into <paramref name="stage"/>.</summary>
    internal static EnvPastePreviewRow Of(EnvPasteRow row, string project, string stage) => new EnvPastePreviewRow(
        row.Key.Length > 0 ? EntryNameSanitizer.Sanitize(row.Key).Text : UseText.Line(row.Line),
        row.Change switch
        {
            EnvPasteChange.New => Strings.PasteAdds,
            EnvPasteChange.Replaces => Strings.PasteReplaces,
            EnvPasteChange.Unchanged => Strings.PasteUnchanged,
            _ => ShortReason(row),
        },
        AlsoChanges(row.AlsoIn, project),
        row.Change == EnvPasteChange.Refused)
    {
        Tip = row.Change == EnvPasteChange.Refused ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text : null,
        TypeText = TypeOf(row.Type, row.TypeGuessed),
        Type = row.Type,
        TypeGuessed = row.TypeGuessed,
        LinkLabel = row.LinkTo is { } link ? $"Link to {EntryNameSanitizer.Sanitize(link.Entry.Title).Text} · {EntryNameSanitizer.Sanitize(link.Field).Text}" : string.Empty,
        IsLinked = row.IsLinked,
    }.Going(row.Change != EnvPasteChange.Refused ? row.Entry : null, row.IsOwnItem, project, stage);

    /// <summary>How a screen of <paramref name="project"/> shows one key of a variable's write into <paramref name="stage"/>.</summary>
    internal static EnvPastePreviewRow Of(EnvKeyWrite write, string project, string stage) => new EnvPastePreviewRow(
        EntryNameSanitizer.Sanitize(write.Key).Text,
        write.Change switch
        {
            EnvWriteChange.New => Strings.PasteAdds,
            EnvWriteChange.Replaces => Strings.PasteReplaces,
            _ => Strings.PasteUnchanged,
        },
        AlsoChanges(write.AlsoIn, project),
        false)
    {
        TypeText = TypeOf(write.Type, write.TypeGuessed),
    }.Going(write.Entry, write.IsOwnItem, project, stage);

    /// <summary>A type as a line names it, such as "secret, guessed"; empty for none.</summary>
    private static string TypeOf(FieldType? type, bool guessed) =>
        type is { } typed ? FieldTypes.Word(typed) + (guessed ? ", guessed" : string.Empty) : string.Empty;

    /// <summary>This row naming where it goes: <paramref name="entry"/> and <paramref name="stage"/>, or the name alone when nothing is written.</summary>
    /// <remarks>
    /// A project's own items are named by the project, since their titles, such as <c>.env</c>, read as the file being imported; whether
    /// an item is one is the plan's, read from its groups' own names, so a group whose one name is <c>env/&lt;project&gt;</c> is not.
    /// </remarks>
    private EnvPastePreviewRow Going(EntryName? entry, bool ownItem, string project, string stage)
    {
        if (entry is null)
        {
            return this with { Spoken = Key };
        }

        var item = EntryNameSanitizer.Sanitize(ownItem ? project : entry.Title).Text;
        var shownStage = EntryNameSanitizer.Sanitize(stage).Text;
        return this with { Destination = UseText.FieldOn(item, shownStage), Spoken = UseText.SpokenFieldOn(Key, item, shownStage) };
    }

    private static string AlsoChanges(IReadOnlyList<ProjectMembership> also, string project) =>
        also.Count == 0 ? string.Empty : UseText.AlsoChanges([.. also.Select(membership => membership.ShownFrom(project))]);

    /// <summary>A refused line's reason in a few words where the name is what is wrong; the whole reason otherwise.</summary>
    private static string ShortReason(EnvPasteRow row)
    {
        var key = row.Key;

        return key.Length == 0 ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text
            : FieldNameRules.IsStandard(key) ? Strings.PasteStandardName
            : !EnvConvention.IsAnyVariableName(key) ? Strings.PasteReservedPrefix
            : EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text;
    }
}
