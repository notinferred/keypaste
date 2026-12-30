using Avalonia.Input;

namespace Keypaste.Desktop.Controls;

/// <summary>An entry in one of the app's menus.</summary>
internal abstract record AppMenuEntry
{
    /// <summary>The library drawing beside the entry in a menu the app draws.</summary>
    internal string? Icon { get; init; }
}

/// <summary>The line between two groups of a menu's commands.</summary>
internal sealed record AppMenuSeparator : AppMenuEntry;

/// <summary>What the commands under it act on, such as a field's name, at a context menu's head.</summary>
internal sealed record AppMenuHeading(string Header) : AppMenuEntry;

/// <summary>A submenu whose entries are read each time it opens, as Open recent's are.</summary>
internal sealed record AppSubmenu(string Header, Func<IReadOnlyList<AppMenuEntry>> Entries) : AppMenuEntry;

/// <summary>One menu of the menu bar, or of the menu button on Windows and Linux.</summary>
internal sealed record AppMenuGroup(string Header, IReadOnlyList<AppMenuEntry> Entries);

/// <summary>One command of the menus and the window's chords.</summary>
/// <param name="Header">What its menu item says.</param>
/// <param name="Keys">The chords that run it on this platform; its menu item shows the first.</param>
/// <param name="CanRun">Whether it can run now; its menu item is off otherwise.</param>
/// <param name="Run">What it does.</param>
internal sealed record AppCommand(string Header, IReadOnlyList<KeyGesture> Keys, Func<bool> CanRun, Action Run) : AppMenuEntry
{
    /// <summary>Whether choosing this command removes something, even if it asks first.</summary>
    internal bool IsDestructive { get; init; }

    /// <summary>Whether a chord runs it, where that differs from <see cref="CanRun"/>: the text commands leave a field's own keys to the field.</summary>
    internal Func<bool>? ChordCanRun { get; init; }

    /// <summary>Whether holding its chord down runs it once, since each repeat would change the vault again.</summary>
    internal bool OncePerPress { get; init; }

    /// <summary>Whether it waits because the generator is in front, whose keys are its own.</summary>
    internal Func<bool>? Waits { get; set; }

    /// <summary>The chord its menu item shows, if any.</summary>
    internal KeyGesture? Shown => Keys.Count > 0 ? Keys[0] : null;

    /// <summary>What its menu item says now, where that follows a state; <see cref="Header"/> otherwise.</summary>
    internal Func<string>? Says { get; init; }

    internal string HeaderNow => Says?.Invoke() ?? Header;

    /// <summary>Whether its menu item shows now, where that follows a state; always otherwise.</summary>
    internal Func<bool>? Shows { get; init; }

    internal bool IsShown => Shows?.Invoke() ?? true;

    /// <summary>What its menu item's tooltip shows now, such as the reference it copies; none otherwise.</summary>
    internal Func<string?>? Tip { get; init; }

    /// <summary>Raised when <see cref="Says"/> would answer differently, for the menu item drawn from it.</summary>
    internal event Action? Reworded;

    internal void Reword() => Reworded?.Invoke();

    /// <summary>What its menu item's tooltip shows now, or null for none.</summary>
    internal string? TipNow => Tip?.Invoke();

    /// <summary>Whether a chord of <paramref name="key"/> with exactly <paramref name="modifiers"/> runs it now.</summary>
    internal bool RunsOnChord(Key key, KeyModifiers modifiers) =>
        Keys.Any(chord => chord.Key == key && chord.KeyModifiers == modifiers) && (ChordCanRun ?? CanRun)() && !IsWaiting;

    /// <summary>A command for its menu item, on exactly while it can run.</summary>
    internal RelayCommand MenuCommand() => new(Run, () => CanRun() && !IsWaiting);

    private bool IsWaiting => Waits?.Invoke() == true;
}
