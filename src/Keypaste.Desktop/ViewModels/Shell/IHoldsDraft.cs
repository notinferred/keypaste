using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A screen that can hold what the person typed and has not saved.</summary>
internal interface IHoldsDraft
{
    /// <summary>What leaving would lose, as "Discard …?" names it, or null when it would lose nothing typed.</summary>
    string? UnsavedDraft { get; }

    /// <summary>Whether a lock of <paramref name="vault"/> would lose something held here, a value keypaste generated included.</summary>
    bool HoldsUnsavedIn(AppVaultSession vault);
}
