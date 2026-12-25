using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What a toast offers to do: its button's words, and what pressing it runs.</summary>
/// <param name="Label">The button's words.</param>
/// <param name="Run">What pressing it does.</param>
internal sealed record ToastAction(string Label, Action Run)
{
    /// <summary>How long the offer stands at least, or null for as long as its words take to read.</summary>
    internal TimeSpan? Stands { get; init; }

    /// <summary>Runs once the offer can no longer be taken, so what it kept to put back is let go.</summary>
    internal Action? Gone { get; init; }

    /// <summary>What takes a change to a project back, offered long enough to read what the notice says of its files.</summary>
    /// <param name="run">What pressing it does.</param>
    /// <returns>The offer.</returns>
    internal static ToastAction Undo(Action run) => new(Strings.Undo, run) { Stands = TimeSpan.FromSeconds(10) };
}
