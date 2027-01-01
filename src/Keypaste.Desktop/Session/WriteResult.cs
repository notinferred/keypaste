using Keypaste.Core;

namespace Keypaste.Desktop.Session;

/// <summary>What happened when an edit was written through <see cref="AppVaultSession.Write{T}"/>.</summary>
internal enum WriteOutcome
{
    /// <summary>The edit changed the vault and the file holds it.</summary>
    Saved = 0,

    /// <summary>The edit said it changed nothing, so nothing was saved; <see cref="WriteResult{T}.Value"/> says why.</summary>
    NothingToSave = 1,

    /// <summary>No vault was open, or the one the edit began on closed before it finished. Nothing was written.</summary>
    Locked = 2,

    /// <summary>Another program saved the file since this session read it, so nothing was written.</summary>
    ChangedOnDisk = 3,

    /// <summary>The core refused the edit or the save; <see cref="WriteResult{T}.Reason"/> says why.</summary>
    Failed = 4,
}

/// <summary>The result of <see cref="AppVaultSession.Write{T}"/>.</summary>
/// <typeparam name="T">What the edit returns.</typeparam>
/// <param name="Outcome">What happened.</param>
/// <param name="Value">What the edit returned, or the default when it never returned.</param>
/// <param name="Reason">The core's message, when <paramref name="Outcome"/> is <see cref="WriteOutcome.Failed"/>.</param>
internal sealed record WriteResult<T>(WriteOutcome Outcome, T? Value = default, string? Reason = null)
{
    /// <summary>
    /// Whether another program's save, which refused this edit's save, has since been merged with the open vault without the
    /// edit, so the vault matches its file again and the edit can simply be made again.
    /// </summary>
    internal bool Merged { get; init; }

    /// <summary>Whether another program's save refused this edit's, and its format can't be read here, so neither a reload nor another try helps until <see cref="Reason"/>'s advice is taken.</summary>
    internal bool FileCantBeRead { get; init; }

    /// <summary>Whether the window offers Reload after a save another program's save refused; otherwise keypaste takes that save in by itself.</summary>
    internal bool OffersReload { get; init; } = true;

    /// <summary>What the edit or its save threw, whose type tells a screen what kind of refusal it was; null otherwise.</summary>
    internal VaultException? Refusal { get; init; }

    /// <summary>Why the write failed, as the end of a sentence that says what was not done; null when nothing said.</summary>
    internal string? Why => (Refusal as VaultNotSavedException)?.Why ?? Reason?.TrimEnd('.');

    /// <summary>What a screen says when the write did not go through, or null when it did.</summary>
    /// <param name="redo">What to do again once the vault is reloaded, as the screen words it, such as "delete this again".</param>
    internal string? Problem(string redo) => Outcome switch
    {
        WriteOutcome.Locked => "The vault is locked. Unlock it, then try again.",
        WriteOutcome.ChangedOnDisk when Merged => $"Another program saved this vault meanwhile, and keypaste has merged its save. Now {redo}.",
        WriteOutcome.ChangedOnDisk when !OffersReload => $"Another program saved this vault, and keypaste hasn't taken that in yet. It tries again by itself. Then {redo}.",
        WriteOutcome.ChangedOnDisk => $"Something else changed this vault since you opened it. Reload to see it, then {redo}.",
        WriteOutcome.Failed => Reason,
        _ => null,
    };
}
