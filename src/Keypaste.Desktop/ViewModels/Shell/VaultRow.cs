using System.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A vault as the sidebar's heading and the vault menu name it: its title, whether it is locked, and its count.</summary>
/// <param name="Vault">The vault.</param>
/// <param name="IsExpanded">Whether its places show.</param>
/// <param name="IsLocked">Whether it is locked, which hides its places.</param>
/// <param name="SaveMark">"merging" while another program's save is merged, "unsaved" while its file lacks a change made here, or empty.</param>
internal sealed record VaultRow(VaultSection Vault, bool IsExpanded, bool IsLocked, string SaveMark = "")
{
    internal bool HasSaveMark => SaveMark.Length > 0;

    internal string Title => Vault.Title;

    /// <summary>Whether its chevron shows: a locked vault has no places to fold.</summary>
    internal bool IsExpandable => !IsLocked;

    internal string Chevron => IsExpanded ? "chevron-down" : "chevron-right";

    internal string FoldLabel => $"{(IsExpanded ? "Hide" : "Show")} {Title}'s places";

    /// <summary>What the vault menu says at the row's end: its count and that it is unlocked, or that it is locked.</summary>
    internal string State => IsLocked ? Strings.Locked.ToLowerInvariant() : $"{Vault.CountOf(ItemPlace.All).ToString(CultureInfo.InvariantCulture)} · {Strings.Unlocked.ToLowerInvariant()}";

    /// <summary>Whether it is the vault in view, which the vault menu ticks; set by the shell.</summary>
    internal bool IsInView { get; init; }

    public override string ToString() => string.Join(", ", new[] { Title, IsLocked ? "locked" : string.Empty, SaveMark }.Where(part => part.Length > 0));
}
