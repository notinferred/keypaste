using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Session;

/// <summary>What became of a merge of another program's save with the open vault, for the notice.</summary>
/// <param name="Outcome">What became of it.</param>
/// <param name="Reason">Why there is no merged copy, as Core says it; empty when there is one.</param>
/// <param name="Report">What the merge did, by name and never by value, once it merged.</param>
/// <param name="Carried">The items the open vault had changed that no save had written, which a saved merge wrote; names only.</param>
/// <param name="Recorded">Whether the owner's audit line of a saved merge was written.</param>
/// <param name="At">When it finished.</param>
internal sealed record MergeResult(
    VaultMergeSaveOutcome Outcome,
    string Reason,
    VaultMergeReport? Report,
    IReadOnlyList<EntryName> Carried,
    bool Recorded,
    DateTimeOffset At)
{
    /// <summary>What the merged copy's save could not carry over from the file, as <see cref="VaultMergeSave.LeftBehind"/>.</summary>
    internal VaultLeftBehind? LeftBehind { get; init; }

    /// <summary>Whether the merged copy's save replaced the file without the system flushing its folder, as <see cref="VaultMergeSave.Unflushed"/>.</summary>
    internal bool Unflushed { get; init; }

    /// <summary>The SHA-256 of the file a refusal is about, which stands while the file holds it; null when it could not be read at all.</summary>
    internal byte[]? FileDigest { get; init; }

    /// <summary>Whether the file's bytes are such that what is open may be saved over them, as <see cref="VaultMergeSave.CanBeSavedOver"/>.</summary>
    internal bool CanBeSavedOver { get; init; }

    /// <summary>When the bytes a refusal is about were first refused.</summary>
    internal DateTimeOffset Since { get; init; } = At;

    /// <summary>Whether the same bytes were seen again long enough after <see cref="Since"/> that no program is still writing them.</summary>
    internal bool IsSettled { get; init; }

    /// <summary>Whether the window offers to save what is open over the file.</summary>
    internal bool OffersSaveOver => CanBeSavedOver && IsSettled;

    /// <summary>Whether the merge could not read the file, as while another program holds it, so it is tried again though the file has not changed.</summary>
    internal bool WasNotRead { get; init; }

    /// <summary>What the person is told of a whole file this keypaste can't open or read the format of, which reloading can't help; null otherwise.</summary>
    internal string? CantBeRead => Outcome switch
    {
        VaultMergeSaveOutcome.FormatTooNew => Strings.SavedByANewerKeypaste,
        VaultMergeSaveOutcome.FormatDamaged => OffersSaveOver ? $"{Strings.SavedWithADamagedMark} {Strings.SaveOverKeepsACopy}" : Strings.SavedWithADamagedMark,
        VaultMergeSaveOutcome.CannotBeOpened => $"{Strings.SavedWithUnknownSettings} {Strings.MoveTheFileAway}",
        VaultMergeSaveOutcome.NotEnoughMemory => $"{Strings.SavedWithTooMuchMemory} {Strings.MoveTheFileAway}",
        _ => null,
    };

    /// <summary>Whether the merged copy is in place, so agents are served from it.</summary>
    internal bool Merged => Outcome is VaultMergeSaveOutcome.Saved or VaultMergeSaveOutcome.Updated;

    /// <summary>Whether the merge was refused, leaving the open vault and its file as they were and requests waiting for a reload.</summary>
    internal bool Refused => Outcome is not (VaultMergeSaveOutcome.Saved or VaultMergeSaveOutcome.Updated or VaultMergeSaveOutcome.Unchanged or VaultMergeSaveOutcome.Locked);
}
