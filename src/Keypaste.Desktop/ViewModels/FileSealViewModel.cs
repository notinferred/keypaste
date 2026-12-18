using System.Globalization;
using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// A changed or unsealed <c>.env.keypaste</c> in front of the person: the file against the copy last verified here, line by line, and
/// Not now or Seal again, answered once. A literal's value starts masked, and its eye shows it.
/// </summary>
internal sealed class FileSealViewModel : PromptViewModel
{
    internal FileSealViewModel(FileSealPrompt prompt, TimeZoneInfo? zone = null)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        HasSeal = prompt.HasSeal;
        Folder = prompt.Folder;
        Project = prompt.Project;
        Lines = [.. prompt.Lines.Select(line => new FileSealLineViewModel(line))];
        SealLine = prompt.SealLine;
        MoreLines = prompt.MoreLines > 0 ? string.Create(CultureInfo.InvariantCulture, $"+ {prompt.MoreLines} more lines") : string.Empty;
        HasAddedLiteral = prompt.AddedLiterals > 0;
        LiteralWarning = prompt.AddedLiterals == 1
            ? "One line now holds a value in the clear: anyone who reads this file or its git history sees it."
            : string.Create(CultureInfo.InvariantCulture, $"{prompt.AddedLiterals} lines now hold a value in the clear: anyone who reads this file or its git history sees them.");
        CanSeal = prompt.CanSeal;
        Rewritten = prompt.Rewritten ?? string.Empty;
        Since = prompt.VerifiedAt is { } at
            ? $"changed since {TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}"
            : "no verified copy on this computer";
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    /// <inheritdoc/>
    protected override string Asks => HasSeal ? "Seal .env.keypaste again?" : "Seal .env.keypaste? It has no seal";

    /// <summary>Whether the file has a seal line, which fails.</summary>
    internal bool HasSeal { get; }

    /// <summary>The heading after <c>.env.keypaste</c>: again, or that it has no seal.</summary>
    internal string TitleTail => HasSeal ? " again?" : "? It has no seal";

    internal string Folder { get; }

    internal string Project { get; }

    /// <summary>When the copy compared against was verified, or that there is none.</summary>
    internal string Since { get; }

    /// <summary>The line under the heading: project and how the file compares.</summary>
    internal string SubLine => $" · {Project} · {Since}";

    internal IReadOnlyList<FileSealLineViewModel> Lines { get; }

    /// <summary>The seal line, shortened, or null without one.</summary>
    internal string? SealLine { get; }

    internal bool ShowsSealLine => SealLine is not null;

    /// <summary>How many lines the comparison left out, or empty.</summary>
    internal string MoreLines { get; }

    /// <summary>Whether an added line holds a value in the clear, which the warning names.</summary>
    internal bool HasAddedLiteral { get; }

    /// <summary>The warning about values in the clear, counted over the whole comparison.</summary>
    internal string LiteralWarning { get; }

    /// <summary>For a file with no project line, what sealing rewrites, since the comparison shows it as it will be sealed; otherwise empty.</summary>
    internal string Rewritten { get; }

    /// <summary>Whether every line was shown whole, so Seal again is offered; otherwise the person is sent to an editor and <c>keypaste project use</c>.</summary>
    internal bool CanSeal { get; }

    /// <inheritdoc/>
    protected override bool CanAllow => CanSeal;

    /// <summary>What sealing does, in one plain line, or why it cannot be done here.</summary>
    internal string Consequence => !CanSeal ? FileSealPrompt.TooLongText : HasSeal
        ? "Until it is sealed again, runs and the shell hook use nothing from it. Seal again makes this the verified copy."
        : "Every line is new to this computer. Until it is sealed, runs and the shell hook use nothing from it. Seal makes this the verified copy.";

    /// <summary>The seal's button.</summary>
    internal string SealLabel => HasSeal ? "Seal again" : "Seal";

    /// <inheritdoc/>
    internal override string Wants => HasSeal ? "wants to seal .env.keypaste again" : "wants to seal .env.keypaste";

    /// <inheritdoc/>
    internal override string Headline => Folder;
}

/// <summary>One line of the comparison: its sign, its text, and a literal's value, masked until the person shows it.</summary>
internal sealed partial class FileSealLineViewModel : ObservableObject
{
    internal FileSealLineViewModel(FileSealLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        Kind = line.Kind;
        Text = line.Text;
        Literal = line.Literal;
        ToggleCommand = new RelayCommand(() => IsShown = !IsShown, () => IsLiteral);
    }

    internal FileSealLineKind Kind { get; }

    /// <summary>The sign in the gutter: − for a line gone, + for a new one, a space for one in both.</summary>
    internal string Sign => Kind switch
    {
        FileSealLineKind.Added => "+",
        FileSealLineKind.Removed => "−",
        _ => " ",
    };

    internal bool IsAdded => Kind == FileSealLineKind.Added;

    internal bool IsRemoved => Kind == FileSealLineKind.Removed;

    internal string Text { get; }

    internal string? Literal { get; }

    internal bool IsLiteral => Literal is not null;

    /// <summary>Whether the literal's value is shown in place of its mask.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownLiteral), nameof(IsMasked), nameof(EyeIcon), nameof(EyeName))]
    internal partial bool IsShown { get; private set; }

    /// <summary>What follows the line's text: a literal's value or a stored value's mask, or nothing for a line with no literal.</summary>
    internal string ShownLiteral => Literal is null ? string.Empty : IsShown ? Literal : Presentation.Mask.Stored;

    /// <summary>Whether a literal is drawn as its mask, in the mask's look.</summary>
    internal bool IsMasked => IsLiteral && !IsShown;

    internal string EyeIcon => IsShown ? "eye-off" : "eye";

    internal string EyeName => IsShown ? "Hide the value" : "Show the value";

    internal RelayCommand ToggleCommand { get; }
}
