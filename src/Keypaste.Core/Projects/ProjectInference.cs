using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Projects;

/// <summary>Which project a directory belongs to, from the mappings in <c>projects.json</c>.</summary>
/// <remarks>
/// The mapping a person saved decides, never a file in the directory: a cloned repository can hold
/// any file it likes, and cannot write this machine's <c>projects.json</c> (THREATS.md T-31).
/// </remarks>
public static class ProjectInference
{
    /// <summary>Why no project was inferred when no mapping covers the directory.</summary>
    public const string NotMapped = "this directory is not mapped to an environment";

    /// <summary>The mapping of a directory or its nearest mapped ancestor, for one vault.</summary>
    /// <param name="mappings">The mappings.</param>
    /// <param name="vaultPath">The vault in use; mappings of other vaults are ignored.</param>
    /// <param name="directory">The directory, as a full path.</param>
    /// <param name="mapping">The mapping, with its project and stage, when this returns true.</param>
    /// <param name="error">Why none, in words a front end prefixes with its own verb.</param>
    /// <returns>Whether exactly one project is mapped there.</returns>
    public static bool TryInfer(
        IReadOnlyList<ProjectMapping> mappings,
        string vaultPath,
        string directory,
        [NotNullWhen(true)] out ProjectMapping? mapping,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(vaultPath);
        ArgumentNullException.ThrowIfNull(directory);

        mapping = null;

        var here = Normal(directory);

        var candidates = mappings
            .Where(candidate => PathIdentity.SameFile(candidate.Vault, vaultPath))
            .Select(candidate => (Mapping: candidate, Directory: Normal(candidate.Directory)))
            .Where(candidate => Contains(candidate.Directory, here))
            .ToList();

        if (candidates.Count == 0)
        {
            error = NotMapped;
            return false;
        }

        var nearest = candidates.Max(candidate => candidate.Directory.Length);
        var closest = candidates.Where(candidate => candidate.Directory.Length == nearest).Select(candidate => candidate.Mapping).ToList();
        var projects = closest
            .Select(candidate => candidate.Project)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        if (projects.Count > 1)
        {
            error = $"this directory is mapped to more than one environment ({string.Join(", ", projects)}); name one";
            return false;
        }

        mapping = closest[0];
        error = string.Empty;
        return true;
    }

    // Links resolved on both sides: a shell reports its directory resolved (macOS's /tmp is /private/tmp), while a mapping keeps the path the person chose.
    private static string Normal(string directory) => PathIdentity.Canonical(directory);

    private static bool Contains(string ancestor, string directory)
    {
        if (string.Equals(ancestor, directory, PathIdentity.Comparison))
        {
            return true;
        }

        var prefix = Path.EndsInDirectorySeparator(ancestor) ? ancestor : ancestor + Path.DirectorySeparatorChar;
        return directory.StartsWith(prefix, PathIdentity.Comparison);
    }
}
