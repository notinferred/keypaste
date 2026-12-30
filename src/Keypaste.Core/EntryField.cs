
namespace Keypaste.Core;

/// <summary>One custom field of an entry, named and never valued.</summary>
/// <param name="Name">The field's name, as the file holds it.</param>
/// <param name="IsProtected">Whether KeePass protects it in memory and in the file's inner stream.</param>
/// <param name="IsReadOnly">
/// Whether keypaste leaves it to KeePassXC: its name is one <see cref="FieldNameRules.IsWritable"/>
/// refuses, such as <c>otp</c>.
/// </param>
public sealed record EntryField(string Name, bool IsProtected, bool IsReadOnly)
{
    /// <summary>The type stored for it, or null when none is; <see cref="FieldDisplay.ShownAs"/> says how it shows either way.</summary>
    public FieldType? Type { get; init; }

    /// <summary>Whether keypaste guessed <see cref="Type"/> and the person has not yet confirmed it.</summary>
    public bool IsTypeGuessed { get; init; }

    /// <summary>Whether it is a <see cref="KnownPlainFields"/> name that is hidden only as a value of its project is, so an address built in the same item still fills it in.</summary>
    internal bool FillsThoughHidden { get; init; }

    /// <summary>Whether the person hid this note on screen; it says nothing of what an agent, a command or a browser gets.</summary>
    public bool IsMarkedHidden { get; init; }

    /// <summary>Whether a later version of keypaste keeps which notes are hidden in a form this one can't read, so every note is hidden and that can't be changed here.</summary>
    public bool IsHideKeptByNewer { get; init; }
}
