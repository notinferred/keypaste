using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>One remembered vault, as the unlock screen shows it.</summary>
/// <remarks>
/// The list shows <see cref="Name"/> and puts <see cref="Path"/> in a tooltip, because a screenshot
/// should not publish somebody's directory layout.
/// </remarks>
internal sealed class RecentVaultItem(string path, bool exists)
{
    internal string Path { get; } = path;

    internal string Name { get; } = DisplayTextSanitizer.Sanitize(System.IO.Path.GetFileName(path)).Text;

    /// <summary>The vault's name, its file's without the extension, as a sidebar row names a vault.</summary>
    internal string Title { get; } = DisplayTextSanitizer.Sanitize(System.IO.Path.GetFileNameWithoutExtension(path)).Text;

    internal string Location { get; } = DisplayTextSanitizer.Escaped(path);

    /// <summary>What picks the vault's tile's hue: its name.</summary>
    internal Guid Hue { get; } = VaultHue.Of(System.IO.Path.GetFileNameWithoutExtension(path));

    /// <summary>Whether the file is still where it was.</summary>
    /// <remarks>
    /// A missing vault is shown greyed rather than dropped. Silently removing it hides a moved file
    /// and reads as data loss.
    /// </remarks>
    internal bool Exists { get; } = exists;

    public override string ToString() => Name;
}
