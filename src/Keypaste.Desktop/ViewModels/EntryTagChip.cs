using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One of an entry's own tags, or a new item's, as a chip the pane or the form draws and can remove.</summary>
/// <remarks>
/// A project tag reads as its project and environment, with a shield when the environment is
/// protected; a tag that starts <c>env:</c> and breaks the grammar is drawn as written, flagged, with
/// the reason as its tip, and still carries the shield when it protects.
/// </remarks>
internal sealed class EntryTagChip
{
    internal EntryTagChip(string tag, Action<EntryTagChip> remove)
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(remove);

        Tag = tag;

        var read = ProjectTag.Read(tag);
        IsProject = read.Kind == ProjectTagKind.Member;
        IsMalformed = read.Kind == ProjectTagKind.Malformed;
        IsProtected = read.Protects;
        Display = EntryNameSanitizer.Sanitize(IsProject ? $"{read.Project} · {read.Environment}" : tag).Text;
        Tip = IsMalformed
            ? $"{EntryNameSanitizer.Sanitize(tag).Text} puts this item in no project: {read.Problem}"
            : IsProject ? EntryNameSanitizer.Sanitize(tag).Text : null;

        RemoveCommand = new RelayCommand(() => remove(this));
    }

    /// <summary>The tag as the entry holds it. Addresses the tag on removal.</summary>
    internal string Tag { get; }

    /// <summary>The tag as the item holds it, made safe to show, as the item pane's Tags row draws it.</summary>
    internal string Written => EntryNameSanitizer.Sanitize(Tag).Text;

    /// <summary>Whether the tag is a project's, <c>env:…</c>, which reads as a machine name in the monospace.</summary>
    internal bool IsEnvTag => IsProject || IsMalformed;

    /// <summary>What the chip says.</summary>
    internal string Display { get; }

    internal bool IsProject { get; }

    internal bool IsMalformed { get; }

    /// <summary>Whether this tag makes every agent request for the entry ask.</summary>
    internal bool IsProtected { get; }

    /// <summary>The chip's tip: the tag as written, and for a malformed one why it is ignored; null for an ordinary tag.</summary>
    internal string? Tip { get; }

    /// <summary>What the remove button is called. Names the tag.</summary>
    internal string RemoveLabel => $"Remove the tag {Display}";

    /// <summary>What a screen reader says for the chip, the shield and the warning in words.</summary>
    internal string Spoken => string.Join(", ", new[] { Display, IsProtected ? "protected" : string.Empty, IsMalformed ? "malformed" : string.Empty }.Where(part => part.Length > 0));

    internal RelayCommand RemoveCommand { get; }
}
