namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A variable whose link gives no value: why, and what its row offers to put it right.</summary>
/// <param name="Words">"Missing: Sentry › DSN was deleted".</param>
/// <param name="Link">Opens the picker that links the variable to another field.</param>
internal sealed record BrokenLink(string Words, RelayCommand Link)
{
    /// <summary>What a screen reader calls Link: "Link SENTRY_DSN to a field".</summary>
    internal required string LinkName { get; init; }

    /// <summary>Puts the item the link led to back from Trash; null when Trash doesn't hold it.</summary>
    internal IAsyncRelayCommand? Restore { get; init; }

    internal bool CanRestore => Restore is not null;

    /// <summary>"Restore Sentry".</summary>
    internal string RestoreLabel { get; init; } = string.Empty;
}
