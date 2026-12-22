using System.Text.RegularExpressions;
using Avalonia.Input;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Every shortcut the app writes, in the way of the system it draws itself for (<see cref="DrawnSystem"/>): macOS's marks run together, as in
/// ⇧⌘C, and Windows and Linux take the keys' names with a space between, as in Ctrl Shift C.
/// </summary>
internal static partial class ShortcutText
{
    /// <summary>A chord as the copy writes it, such as ⌘L or Ctrl L.</summary>
    public static string Chord(string key) => DrawnSystem.IsMac ? $"⌘{key}" : $"Ctrl {key}";

    /// <summary>A chord with Shift too, such as ⇧⌘C or Ctrl Shift C.</summary>
    public static string ShiftChord(string key) => DrawnSystem.IsMac ? $"⇧⌘{key}" : $"Ctrl Shift {key}";

    /// <summary>A chord that reaches keypaste from any app, such as ⌃⌥⇧⌘K on a Mac and Ctrl Alt Shift K elsewhere; its system is the one that takes it.</summary>
    internal static string Global(GlobalChord chord, bool mac)
    {
        ArgumentNullException.ThrowIfNull(chord);

        string?[] parts =
        [
            Named(ChordModifiers.Control, "⌃", "Ctrl"),
            Named(ChordModifiers.Alt, "⌥", "Alt"),
            Named(ChordModifiers.Shift, "⇧", "Shift"),
            Named(ChordModifiers.Command, "⌘", null),
            chord.Key == ChordKey.K ? "K" : "Space",
        ];

        return string.Join(mac ? string.Empty : " ", parts.Where(part => part is not null));

        string? Named(ChordModifiers modifier, string mark, string? name) => !chord.Modifiers.HasFlag(modifier) ? null : mac ? mark : name;
    }

    /// <summary>A menu row's keys: Avalonia's names for them, joined with a space on Windows and Linux; a + that is itself the key stays.</summary>
    public static string Menu(KeyGesture? keys)
    {
        var written = keys?.ToString("p", null) ?? string.Empty;
        return DrawnSystem.IsMac ? written : NameJoin().Replace(written, " ");
    }

    [GeneratedRegex(@"(?<=\w)\+(?=.)")]
    private static partial Regex NameJoin();

    /// <summary>The Return key, by the name its keyboard gives it.</summary>
    public static string ReturnKey => DrawnSystem.IsMac ? "↩" : "Enter";

    /// <summary>How a field that holds the keyboard is edited, after its Reveal and Copy hints.</summary>
    public static string EditHint => $"{Strings.Edit} {Chord("E")}";

    /// <summary>The notice's Undo, with its key.</summary>
    public static string UndoHint => $"{Strings.Undo}, {Chord("Z")}";

    /// <summary>Undo's key alone, as a toast's key hint shows it.</summary>
    public static string UndoKey => Chord("Z");

    public static string CopyUsername => $"{Strings.CopyUsername}, {ShiftChord("C")}";

    public static string CopyOneTimeCode => $"Copy the code, {Chord("T")}; the clipboard clears itself";

    public static string IdleLock =>
        $"Counted from the last key or click. A machine that sleeps for longer than this wakes locked. {Chord("L")} locks now.";

    public static string Paste => $"Type it or press {Chord("V")} to paste.";
}
