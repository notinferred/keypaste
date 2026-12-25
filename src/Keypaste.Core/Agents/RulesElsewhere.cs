using Keypaste.Core.Home;
using Keypaste.Core.Recent;

namespace Keypaste.Core.Agents;

/// <summary>
/// The other vaults' agent rules in a home, looked through when a vault has none at its own path, since rules go by the vault's path and
/// its file may have been moved or copied.
/// </summary>
/// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
internal sealed class RulesElsewhere(string? home)
{
    // More files than anyone's vaults make is another program's doing, and is not read through at every request.
    private const int _most = 256;

    /// <summary>Every rules file in the home but one, and each next one beside them; none when there are too many or they can't be listed.</summary>
    /// <param name="own">The file left out.</param>
    internal IReadOnlyList<string> Files(string own)
    {
        try
        {
            var directory = new DirectoryInfo(KeypasteHome.AgentsDirectory(home));
            List<string> files = !directory.Exists ? [] :
            [
                .. directory.EnumerateFiles("*.toml*")
                    .Where(file => KeyOf(file.Name) is { } key && KeyOf(Path.GetFileName(own)) != key)
                    .Select(file => file.FullName)
                    .Take(_most + 1),
            ];
            return files.Count > _most ? [] : files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether the vault a rules file is for is certainly gone from its path, so the open one is that vault, moved, and no copy of it. The
    /// path has to be one this computer remembers, on the volume keypaste's own home is on, in a folder that is there and holds something:
    /// a path on a drive that isn't connected proves nothing, nor does the empty folder such a drive leaves.
    /// </summary>
    /// <param name="file">The rules file.</param>
    internal bool IsVaultGone(string file)
    {
        var resolved = KeypasteHome.Resolve(home);

        try
        {
            return RecentVaults.Load(KeypasteHome.RecentPath(home)).Select(recent => recent.Path)
                    .FirstOrDefault(path => string.Equals(VaultIdentity.Of(resolved, path).Key, KeyOf(Path.GetFileName(file)), StringComparison.Ordinal)) is { } vault
                && Path.GetDirectoryName(Path.GetFullPath(vault)) is { } folder
                && VolumeOf(folder) is { } volume
                && string.Equals(volume, VolumeOf(resolved), PathIdentity.Comparison)
                && !Path.Exists(vault)
                && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The vault's key a rules file is named by, or null for another file.</summary>
    private static string? KeyOf(string name) =>
        name.Length > VaultIdentity.KeyLength && name[VaultIdentity.KeyLength..] is ".toml" or ".toml.next" && name.Take(VaultIdentity.KeyLength).All(char.IsAsciiHexDigitLower)
            ? name[..VaultIdentity.KeyLength]
            : null;

    private static string? VolumeOf(string path)
    {
        var folder = WithSeparator(PathIdentity.Canonical(path));
        return DriveInfo.GetDrives().Select(drive => WithSeparator(drive.Name))
            .Where(root => folder.StartsWith(root, PathIdentity.Comparison))
            .MaxBy(root => root.Length);
    }

    private static string WithSeparator(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
}
