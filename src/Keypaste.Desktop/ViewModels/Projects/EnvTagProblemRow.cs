using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A tag that starts like a project tag and puts its entry in no project, as <c>keypaste project ls</c> warns of it, with the fix when only its case is wrong.</summary>
/// <param name="Problem">The tag, its entry and why it is ignored.</param>
/// <param name="Open">Shows the item in Items.</param>
/// <param name="Change">Asks to change the tag to <see cref="Fixed"/>.</param>
internal sealed record EnvTagProblemRow(ProjectTagProblem Problem, RelayCommand Open, RelayCommand Change)
{
    /// <summary>The same tag in lower case, when that puts the item in a stage, or null.</summary>
    internal string? Fixed => ProjectTag.Read(Problem.Tag.ToLowerInvariant()) is { Kind: ProjectTagKind.Member } member ? member.Tag : null;

    internal bool HasFix => Fixed is not null;

    /// <summary>The stage the fixed tag names, as its button says it.</summary>
    internal string FixLabel => Fixed is { } tag ? UseText.ChangeTo(EntryNameSanitizer.Sanitize(ProjectTag.Read(tag).Environment!).Text) : string.Empty;

    internal string Title => EntryNameSanitizer.Sanitize(Problem.Entry.Title).Text;

    /// <summary>What the notice says: the tag's wrong stage when only its case is wrong, otherwise why the tag is ignored.</summary>
    internal string Sentence => HasFix
        ? UseText.TagIsNotAStage(Title, EntryNameSanitizer.Sanitize(Problem.Tag.Split(':')[^1]).Text)
        : EntryNameSanitizer.SanitizeProse(
            $"{Title} has the tag {Problem.Tag}, which puts it in no project: {Problem.Problem}."
                + (Problem.Protects ? " Every agent request for the item is still asked live." : string.Empty),
            1024).Text;
}
