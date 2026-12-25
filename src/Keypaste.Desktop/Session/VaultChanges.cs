using System.Runtime.CompilerServices;

namespace Keypaste.Desktop.Session;

/// <summary>Whether one session's vault can be changed, as its file last answered, and the commands that start a change of it, which are off while it can't.</summary>
/// <remarks>
/// A form already open keeps its Save, which asks the file again and says why it was refused, so nothing typed is lost. Saving the open copy over
/// a file that is gone or unreadable stays on too, since it may be the only way to keep it. Undo changes the vault, so it goes off; a toast's
/// Undo isn't a command of these, and says why when it is refused. Agents' rules, folders and pairings aren't commands of these either.
/// </remarks>
/// <param name="ask">Asks the file why nothing can be changed now; null when something can, or no vault is open.</param>
internal sealed class VaultChanges(Func<string?> ask)
{
    // Weak, so a row's command goes with its row.
    private readonly ConditionalWeakTable<IRelayCommand, object> _commands = [];
    private volatile string? _readOnlyNote;

    /// <summary>Why nothing can be changed, as a note says it, or null while something can.</summary>
    internal string? ReadOnlyNote => _readOnlyNote;

    internal bool Allowed => _readOnlyNote is null;

    /// <summary>Raised, on whichever thread asked, when the answer changed; whoever shows it calls <see cref="Refresh"/> on the interface's thread.</summary>
    internal event EventHandler? Changed;

    /// <summary>Asks the file again, since it can be marked and unmarked while the vault is open.</summary>
    internal void Look()
    {
        var now = ask();

        if (now != _readOnlyNote)
        {
            _readOnlyNote = now;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Has every command still in use say again whether it can run.</summary>
    internal void Refresh()
    {
        foreach (var (command, _) in _commands)
        {
            command.NotifyCanExecuteChanged();
        }
    }

    internal RelayCommand Command(Action change, Func<bool>? canRun = null) =>
        Follow(new RelayCommand(change, () => Allowed && canRun?.Invoke() != false));

    internal RelayCommand<T> Command<T>(Action<T?> change, Predicate<T?>? canRun = null) =>
        Follow(new RelayCommand<T>(change, given => Allowed && canRun?.Invoke(given) != false));

    internal AsyncRelayCommand Command(Func<Task> change, Func<bool>? canRun = null) =>
        Follow(new AsyncRelayCommand(change, () => Allowed && canRun?.Invoke() != false));

    internal AsyncRelayCommand<T> Command<T>(Func<T?, Task> change, Predicate<T?>? canRun = null) =>
        Follow(new AsyncRelayCommand<T>(change, given => Allowed && canRun?.Invoke(given) != false));

    /// <summary>Follows a command whose own condition asks <see cref="Allowed"/>.</summary>
    internal T Follow<T>(T command)
        where T : IRelayCommand
    {
        _commands.TryAdd(command, command);
        return command;
    }
}
