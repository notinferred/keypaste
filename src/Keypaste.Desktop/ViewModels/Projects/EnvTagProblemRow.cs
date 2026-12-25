using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A tag that starts like a project tag and puts its entry in no project, as <c>keypaste project ls</c> warns of it, with the fix when only its case is wrong.</summary>
/// <param name="Problem">The tag, its entry and why it is ignored.</param>
/// <param name="Open">Shows the item in Items.</param>
/// <param name="Change">Changes the tag to <see cref="Fixed"/>.</param>
/// <param name="Close">Puts the notice away.</param>
internal sealed record EnvTagProblemRow(ProjectTagProblem Problem, RelayCommand Open, AsyncRelayCommand Change, RelayCommand Close)
{
    /// <summary>The same tag in lower case, when that puts the item in an environment, or null.</summary>
    internal static string? FixedOf(ProjectTagProblem problem) => ProjectTag.Read(problem.Tag.ToLowerInvariant()) is { Kind: ProjectTagKind.Member } member ? member.Tag : null;

    internal string? Fixed => FixedOf(Problem);

    internal bool HasFix => Fixed is not null;

    /// <summary>What its one link does: changes the tag where only its case is wrong, else opens the item.</summary>
    internal ICommand Act => HasFix ? Change : Open;

    /// <summary>"Change to prod", or Open item.</summary>
    internal string ActLabel => Fixed is { } tag ? UseText.ChangeTo(EntryNameSanitizer.Sanitize(ProjectTag.Read(tag).Environment!).Text) : Strings.OpenItem;

    internal string Title => EntryNameSanitizer.Sanitize(Problem.Entry.Title).Text;

    /// <summary>The tag, which the sentence draws in the monospace.</summary>
    internal IReadOnlyList<string> MachineNames => [EntryNameSanitizer.Sanitize(Problem.Tag).Text];

    /// <summary>What the notice says: that no environment reads the tag when only its case is wrong, otherwise why the tag is ignored.</summary>
    internal string Sentence => HasFix
        ? UseText.TagIsNotAnEnvironment(Title, EntryNameSanitizer.Sanitize(Problem.Tag).Text)
        : EntryNameSanitizer.SanitizeProse(
            $"{Title} has the tag {Problem.Tag}, which puts it in no project: {Problem.Problem}."
                + (Problem.Protects ? " Every agent request for the item is still asked live." : string.Empty),
            1024).Text;
}
