using System.Globalization;
using System.Text;
using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A vault as the sidebar's heading, the icon rail's tile and the vault menu name it: its title and whether it is locked.</summary>
/// <param name="Vault">The vault.</param>
/// <param name="IsExpanded">Whether its places show.</param>
/// <param name="IsLocked">Whether it is locked, which hides its places.</param>
/// <param name="SaveMark">"merging" while another program's save is merged, "unsaved" while its file lacks a change made here, or empty.</param>
internal sealed record VaultRow(VaultSection Vault, bool IsExpanded, bool IsLocked, string SaveMark = "")
{
    internal string Title => Vault.Title;

    /// <summary>What the icon rail's tile draws for the vault, or empty where its name draws nothing, which the tile shows an icon for.</summary>
    internal string Initial => Title == EntryNameSanitizer.Placeholder ? string.Empty : InitialOf(Title);

    internal bool HasInitial => Initial.Length > 0;

    /// <summary>The first whole character of <paramref name="name"/> a person sees, with the accents or emoji parts drawn as one with it, or empty.</summary>
    internal static string InitialOf(string name)
    {
        var characters = StringInfo.GetTextElementEnumerator(name);

        while (characters.MoveNext())
        {
            if (characters.GetTextElement() is var character && character.EnumerateRunes().Any(IsDrawn))
            {
                return character;
            }
        }

        return string.Empty;
    }

    // The code points named are letters and a symbol by category, but draw blank: the Hangul fillers and the empty braille pattern.
    private static bool IsDrawn(Rune rune) =>
        rune.Value is not (0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800)
        && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse
            or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark);

    internal string State => (IsLocked ? Strings.Locked : Strings.Unlocked).ToLowerInvariant();

    /// <summary>Whether it is the vault in view, which the vault menu ticks; set by the shell.</summary>
    internal bool IsInView { get; init; }

    public override string ToString() => string.Join(", ", new[] { Title, IsLocked ? "locked" : string.Empty, SaveMark }.Where(part => part.Length > 0));
}
