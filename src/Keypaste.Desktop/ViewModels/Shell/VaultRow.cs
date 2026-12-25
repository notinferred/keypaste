using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A vault as the sidebar's heading and the vault menu name it: its title and whether it is locked.</summary>
/// <param name="Vault">The vault.</param>
/// <param name="IsExpanded">Whether its places show.</param>
/// <param name="IsLocked">Whether it is locked, which hides its places.</param>
/// <param name="SaveMark">"merging" while another program's save is merged, "unsaved" while its file lacks a change made here, or empty.</param>
internal sealed record VaultRow(VaultSection Vault, bool IsExpanded, bool IsLocked, string SaveMark = "")
{
    internal string Title => Vault.Title;

    internal string State => (IsLocked ? Strings.Locked : Strings.Unlocked).ToLowerInvariant();

    /// <summary>Whether it is the vault in view, which the vault menu ticks; set by the shell.</summary>
    internal bool IsInView { get; init; }

    public override string ToString() => string.Join(", ", new[] { Title, IsLocked ? "locked" : string.Empty, SaveMark }.Where(part => part.Length > 0));
}
