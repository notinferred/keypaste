using Keypaste.Core;
using Keypaste.Core.Home;

namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>A database KeePassXC last opened, as the first run offers it: its name, with the path in a tooltip.</summary>
internal sealed class KeePassXcDatabaseItem(string path)
{
    internal string Path { get; } = path;

    internal string Name { get; } = DisplayTextSanitizer.Sanitize(System.IO.Path.GetFileName(path)).Text;

    /// <summary>The database's name in words, its file's without the extension.</summary>
    internal string Title { get; } = DisplayTextSanitizer.Sanitize(System.IO.Path.GetFileNameWithoutExtension(path)).Text;

    internal string Location { get; } = DisplayTextSanitizer.Escaped(path);

    /// <summary>The folder it is in, the home folder written as ~, under its name.</summary>
    internal string Folder { get; } = System.IO.Path.GetDirectoryName(path) is { } folder ? DisplayTextSanitizer.Sanitize(HomeFolder.Shorten(folder)).Text : string.Empty;

    /// <summary>What picks the database's tile's hue: its name, as the vault's once it is listed here.</summary>
    internal Guid Hue { get; } = VaultHue.Of(System.IO.Path.GetFileNameWithoutExtension(path));

    internal string AutomationId => $"KeePassXc:{Title}";

    public override string ToString() => Name;
}
