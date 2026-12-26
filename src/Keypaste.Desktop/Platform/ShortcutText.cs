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

    /// <summary>A menu row's keys: on a Mac its marks run together, as in ⌘⌫; elsewhere it is Avalonia's names for them, joined with a space; a + that is itself the key stays.</summary>
    public static string Menu(KeyGesture? keys) =>
        keys is null ? string.Empty : DrawnSystem.IsMac ? Marks(keys) : NameJoin().Replace(keys.ToString("p", null), " ");

    private static string Marks(KeyGesture keys) => ModifierMarks(keys) + keys.Key switch
    {
        Key.Back => "⌫",
        Key.Enter => ReturnKey,
        _ => new KeyGesture(keys.Key).ToString("p", null),
    };

    private static string ModifierMarks(KeyGesture keys)
    {
        string? Mark(KeyModifiers modifier, string mark) => keys.KeyModifiers.HasFlag(modifier) ? mark : null;
        return string.Concat(Mark(KeyModifiers.Control, "⌃"), Mark(KeyModifiers.Alt, "⌥"), Mark(KeyModifiers.Shift, "⇧"), Mark(KeyModifiers.Meta, "⌘"));
    }

    /// <summary>A menu row's keys as it draws them when the last is a library icon: the marks before it and the icon; null when they are all text.</summary>
    internal static (string Marks, string Icon)? MenuIcon(KeyGesture? keys) => keys switch
    {
        { Key: Key.Enter, KeyModifiers: KeyModifiers.None } => (string.Empty, ReturnIcon),
        { Key: Key.Back } when DrawnSystem.IsMac => (ModifierMarks(keys), BackspaceIcon),
        _ => null,
    };

    [GeneratedRegex(@"(?<=\w)\+(?=.)")]
    private static partial Regex NameJoin();

    /// <summary>The Return key inside a sentence, by the name its keyboard gives it: on a Mac the sign a bundled typeface has.</summary>
    public static string ReturnKey => DrawnSystem.IsMac ? "↩" : "Enter";

    /// <summary>The library icon every button and menu row shows for Return on every system, since neither bundled typeface has the character.</summary>
    public const string ReturnIcon = "return";

    /// <summary>The library icon a Mac's menu row shows for ⌫, whose character in the bundled monospace is wider than its cell and lies over the mark before it.</summary>
    internal const string BackspaceIcon = "backspace";

    /// <summary>How a field that holds the keyboard is edited, after its Reveal and Copy hints.</summary>
    public static string EditHint => $"{Strings.Edit} {Chord("E")}";

    /// <summary>The notice's Undo, with its key.</summary>
    public static string UndoHint => $"{Strings.Undo}, {Chord("Z")}";

    /// <summary>Undo's key alone, as a toast's key hint shows it.</summary>
    public static string UndoKey => Chord("Z");

    public static string CopyUsername => $"{Strings.CopyUsername}, {ShiftChord("C")}";

    public static string CopyOneTimeCode => $"Copy the code, {Chord("T")}; the clipboard clears itself";
}
