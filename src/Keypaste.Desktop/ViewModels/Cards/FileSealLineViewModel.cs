using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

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
