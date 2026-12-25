using Keypaste.Core.Home;

namespace Keypaste.Core.Upgrades;

/// <summary>The changes of old <c>.env</c> items whose notice was dismissed on this computer, by the UUIDs of the records that hold them. The records stay in the vault.</summary>
public static class DismissedEnvChanges
{
    /// <summary>The largest file read, in bytes. A larger one dismisses nothing, and the next dismissal replaces it.</summary>
    public const int MaximumBytes = 1024 * 1024;

    /// <summary>The changes a person has not dismissed here. A file that can't be read dismisses none.</summary>
    /// <param name="differences">The vault's (<see cref="Vault.EnvDifferences"/>).</param>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>Those to tell of.</returns>
    public static IReadOnlyList<EnvDifference> Without(IReadOnlyList<EnvDifference> differences, string? home)
    {
        ArgumentNullException.ThrowIfNull(differences);

        // One record is enough: another copy's record of the same change can arrive later.
        return differences.Count > 0 && Read(home) is { } dismissed ? [.. differences.Where(difference => !difference.Records.Any(dismissed.Contains))] : differences;
    }

    /// <summary>Dismisses changes on this computer.</summary>
    /// <param name="records">The records that hold them (<see cref="EnvDifference.Records"/>).</param>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>Whether it was kept; a file that can't be read is not replaced.</returns>
    public static bool Dismiss(IReadOnlyList<string> records, string? home)
    {
        ArgumentNullException.ThrowIfNull(records);

        if (Read(home) is not { } dismissed)
        {
            return false;
        }

        dismissed.UnionWith(records);

        try
        {
            HomeFiles.Replace(KeypasteHome.DismissedEnvChangesPath(home), Encoding.ASCII.GetBytes(string.Join('\n', dismissed) + "\n"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static HashSet<string>? Read(string? home)
    {
        var path = KeypasteHome.DismissedEnvChangesPath(home);

        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= MaximumBytes } ? [.. File.ReadAllLines(path).Where(line => line.Length > 0)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
