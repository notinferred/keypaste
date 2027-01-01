using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A form of Items that holds what was typed for one vault: New item, or an item's Edit.</summary>
internal interface IItemForm : IDisposable
{
    /// <summary>The vault the form saves in.</summary>
    AppVaultSession SavesIn { get; }

    /// <summary>What closing the form would lose, as "Discard …?" names it; null when nothing typed would be, or while it is being saved.</summary>
    string? UnsavedChanges { get; }

    /// <summary>Whether the form holds something for its vault that no save is writing, a value keypaste generated included, which <see cref="UnsavedChanges"/> leaves out.</summary>
    bool HoldsUnsaved { get; }

    /// <summary>Whether a lock of <paramref name="vault"/> would lose something the form holds.</summary>
    bool HoldsUnsavedIn(AppVaultSession vault) => HoldsUnsaved && ReferenceEquals(SavesIn, vault);

    /// <summary>What a save under way holds, named as <see cref="UnsavedChanges"/> names it; null while nothing is being saved.</summary>
    string? ChangesBeingSaved { get; }

    /// <summary>Whether what the form holds is being written.</summary>
    bool IsWriting { get; }

    /// <summary>Ends once the write under way has landed or failed and the form shows which; ended already while nothing is written.</summary>
    Task WriteEnded { get; }

    /// <summary>The unlock the form was opened under has ended, so the vault it was for is locked or was opened again since.</summary>
    bool IsLockedOut { get; }

    /// <summary>What closing the form now loses, as the notice after the unlock tells it, a save still under way included until it lands; null while it would lose nothing.</summary>
    DroppedEdit? DraftIfClosed { get; }

    /// <summary>Whether the form goes on while another vault locks: its own is still the one it was opened under, and something would be lost or is being saved.</summary>
    bool OutlivesAnotherVaultsLock => !IsLockedOut && (IsWriting || UnsavedChanges is not null);

    /// <summary>Takes the form off the screen while it is being saved, holding what was typed until the save answers.</summary>
    /// <param name="say">Where a failed save says why while the form is off the screen.</param>
    /// <param name="saveEnded">Told whether the save landed, before anything else is said or shown.</param>
    void WaitOffScreen(Action<string, ToastTone> say, Action<bool> saveEnded);
}
