namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A row of the sidebar that goes somewhere: one of the vault in view's places, or Favorites or Shared with me across the open vaults.</summary>
/// <param name="Vault">The vault whose place it is, or null for Favorites and Shared with me.</param>
/// <param name="Place">What it lists.</param>
/// <param name="Count">The number at its right, or empty.</param>
internal sealed record PlaceRow(VaultSection? Vault, ItemPlace Place, string Count)
{
    internal string Title => ItemPlaces.Title(Place);

    internal string Icon => ItemPlaces.Icon(Place);

    /// <summary>Whether it is drawn at the sidebar's top level rather than under a vault.</summary>
    internal bool IsTop => Vault is null;

    /// <summary>The row's automation id, which no language changes: Place&lt;place&gt; under a vault, All&lt;place&gt; above them.</summary>
    internal string AutomationId => $"{(IsTop ? "All" : "Place")}{Place}";

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => Count.Length > 0 ? $"{Title}, {Count}" : Title;
}
