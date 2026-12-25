using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One line of the item preview's Environments card: a project and environment the item is in, and whether agents ask.</summary>
/// <remarks>
/// Names and fixed words, never a value. A variable of the item's that resolving the environment refuses is named
/// with the environment screen's word for why, since nothing of the item is set there until it is put right.
/// Otherwise "approval required" means no agent's settings let it have the item without a person's answer, and the
/// item is simply set there. Nothing is said about approval when this computer's ceilings cannot be read, since every
/// agent request is refused until they can.
/// </remarks>
internal sealed class EnvironmentRow
{
    /// <param name="environment">The project and environment.</param>
    /// <param name="tags">The item's tags, one of which puts it there and is removed from this line.</param>
    internal EnvironmentRow(EntryEnvironment environment, IEnumerable<EntryTagChip> tags)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(tags);

        Label = EntryNameSanitizer.Sanitize($"{environment.Project} · {environment.Environment}").Text;
        Tag = tags.FirstOrDefault(chip => chip.IsProject && chip.Display == Label);
        Project = environment.Project;
        StageName = EntryNameSanitizer.Sanitize(environment.Environment).Text;
        Stage = UseText.ProjectStage(new ProjectMembership(environment.Project, environment.Environment));
        IsProtected = EnvProfileNames.IsProtected(environment.Environment);
        IsUnusable = environment.Problems.Count > 0;
        Status = IsUnusable
            ? string.Join(", ", environment.Problems.Select(problem => $"{EntryNameSanitizer.Sanitize(problem.Key).Text} {Shorten(problem)}"))
            : environment.ApprovalRequired switch
            {
                true => "approval required",
                false => "set",
                null => string.Empty,
            };
    }

    private static string Shorten(EnvProblem problem) => problem switch
    {
        { Reason: "" } => "unusable",
        { Kind: EnvProblemKind.Expired } => "expired",
        { Kind: EnvProblemKind.Placeholder } => "placeholder",
        { Kind: EnvProblemKind.OnSeveralItems } => "on two items",
        _ => DisplayTextSanitizer.Sanitize(problem.Reason).Text,
    };

    /// <summary>The project and environment, as a project tag's chip names them.</summary>
    internal string Label { get; }

    /// <summary>The tag that puts the item here, which the Tags row leaves to this line, or null.</summary>
    internal EntryTagChip? Tag { get; }

    /// <summary>The project and stage as Details' Projects row writes them, "billing › prod".</summary>
    internal string Stage { get; }

    /// <summary>The project's own name, by which the lines of one project come together.</summary>
    internal string Project { get; }

    /// <summary>The stage's name alone, which a line that names its project once links.</summary>
    internal string StageName { get; }

    /// <summary>Opens the stage in Projects.</summary>
    internal System.Windows.Input.ICommand? OpenCommand { get; init; }

    /// <summary>Whether the stage is protected, which Details marks with its tag in place of the status.</summary>
    internal bool IsProtected { get; }

    /// <summary>Whether resolving the environment refuses one of the item's variables.</summary>
    internal bool IsUnusable { get; }

    /// <summary>What the card says beside the environment.</summary>
    internal string Status { get; }

    /// <summary>The line's name for a screen reader.</summary>
    /// <returns>The environment, then what the card says of it.</returns>
    public override string ToString() => Status.Length == 0 ? Label : $"{Label}, {Status}";
}
