using Keypaste.Core;

namespace Keypaste.Desktop.Presentation;

/// <summary>One of an entry's own tags, as a chip the item pane draws and Edit can remove.</summary>
/// <remarks>
/// Each is drawn as written. A tag that starts <c>env:</c> and breaks the grammar is flagged, with the reason as its tip; a
/// screen reader hears a project's tag as its project and environment, and whether it protects.
/// </remarks>
internal sealed class EntryTagChip
{
    internal EntryTagChip(string tag, Action<EntryTagChip>? remove = null)
    {
        ArgumentNullException.ThrowIfNull(tag);

        Tag = tag;

        var read = ProjectTag.Read(tag);
        IsProject = read.Kind == ProjectTagKind.Member;
        IsMalformed = read.Kind == ProjectTagKind.Malformed;
        IsProtected = read.Protects;
        Written = EntryNameSanitizer.Sanitize(tag).Text;
        Display = IsProject ? EntryNameSanitizer.Sanitize($"{read.Project} · {read.Environment}").Text : Written;
        Tip = IsMalformed
            ? $"{Written} puts this item in no project: {read.Problem}"
            : IsProject ? Written : null;

        RemoveCommand = remove is null ? null : new RelayCommand(() => remove(this));
    }

    /// <summary>The tag as the entry holds it. Addresses the tag on removal.</summary>
    internal string Tag { get; }

    /// <summary>The tag as the item holds it, made safe to show, as the item pane's Tags row draws it.</summary>
    internal string Written { get; }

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

    /// <summary>What a screen reader says once the tag is removed in Edit.</summary>
    internal string RemovedSpoken => $"Removed the tag {Display}";

    /// <summary>What a screen reader says once Undo brings the tag back.</summary>
    internal string RestoredSpoken => $"Brought back the tag {Display}";

    /// <summary>What a screen reader says for the chip, whether it protects and the warning in words.</summary>
    internal string Spoken => string.Join(", ", new[] { Display, IsProtected ? "protected" : string.Empty, IsMalformed ? "malformed" : string.Empty }.Where(part => part.Length > 0));

    /// <summary>The × on the chip in Edit; null on the item pane at rest, where a tag only shows.</summary>
    internal RelayCommand? RemoveCommand { get; }
}
