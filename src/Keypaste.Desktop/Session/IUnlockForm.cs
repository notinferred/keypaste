using System.ComponentModel;
using Keypaste.Core.Ownership;

namespace Keypaste.Desktop.Session;

/// <summary>A locked vault's unlock form, as the requests waiting for its unlock list themselves on it and put its field to sleep.</summary>
internal interface IUnlockForm : INotifyPropertyChanged
{
    /// <summary>The vault the form opens, or null while it names none; a change raises <see cref="INotifyPropertyChanged.PropertyChanged"/>.</summary>
    string? SelectedPath { get; }

    /// <summary>Whether the form was disposed, as a vault's form in the list's room is once the vault opens or the person leaves it.</summary>
    bool IsDisposed { get; }

    /// <summary>Raised once the person's press of Unlock wakes the form.</summary>
    event EventHandler? Woken;

    /// <summary>Lists the requests among <paramref name="waiting"/> that wait for the form's vault, each with its time left at <paramref name="now"/>.</summary>
    /// <param name="waiting">Every request waiting, for any vault.</param>
    /// <param name="now">What time it is.</param>
    void ShowWaiting(IReadOnlyList<UnlockWait> waiting, DateTimeOffset now);

    /// <summary>Puts the field and the quick unlock to sleep, unless the person has begun typing or something is under way.</summary>
    void Sleep();

    /// <summary>Asks Windows Hello or Touch ID at once where the form leads with it, for an act of the person's own; never for an agent's or a terminal's request (THREATS.md T-7).</summary>
    void AskQuickUnlockAtOnce();
}
