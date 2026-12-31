namespace Keypaste.Model;

/// <summary>
/// The IDs keypaste gives a project, its stages and its variables, so a reference and an agent's rule keep finding them after a rename:
/// random, but for those the upgrade from an earlier format calculates, so two copies upgraded apart give one project one ID.
/// </summary>
public static class ProjectIds
{
    /// <summary>How many characters keypaste writes in an ID.</summary>
    public const int Length = 8;

    // Lowercase letters and digits without l, o, 0 and 1, which read alike: 32 symbols, so 8 of them are 40 random bits.
    internal const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>Whether a text can be an ID: 6 to 16 lowercase ASCII letters and digits, so a later release may write longer ones.</summary>
    /// <param name="id">The text.</param>
    /// <returns>True for a well-formed ID.</returns>
    public static bool IsValid(string? id) =>
        id is { Length: >= 6 and <= 16 } && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9'));

    /// <summary>The ID the upgrade gives a project, from what every copy of the vault holds alike. Its inputs never change, or copies upgraded apart would disagree.</summary>
    /// <param name="root">The root group's UUID, as hex.</param>
    /// <param name="oldest">The UUID, as hex, of the oldest item tagged into the project.</param>
    /// <param name="project">The project's name.</param>
    /// <returns>The ID.</returns>
    internal static string Calculated(string root, string oldest, string project) =>
        Calculated($"{root.ToLowerInvariant()}\n{oldest.ToLowerInvariant()}\n{project}");

    /// <summary>The ID the upgrade gives a stage.</summary>
    /// <param name="project">The project's calculated ID.</param>
    /// <param name="stage">The stage's name.</param>
    /// <returns>The ID.</returns>
    internal static string CalculatedStage(string project, string stage) => Calculated($"{project}\n{stage}");

    /// <summary>The ID a merge takes a key's mark off with when the two copies share no version to compare, the same whichever copy merges the other.</summary>
    /// <param name="key">The key.</param>
    /// <param name="seen">The IDs the mark was made after.</param>
    /// <returns>The ID.</returns>
    internal static string CalculatedMark(string key, IEnumerable<string> seen) => Calculated($"mark\n{key}\n{string.Join(',', seen)}");

    // The first 40 bits of the hash, 5 to a character, most significant first.
    private static string Calculated(string of)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"keypaste id 1\n{of}"));
        var bits = (((ulong)hash[0]) << 32) | (((ulong)hash[1]) << 24) | (((ulong)hash[2]) << 16) | (((ulong)hash[3]) << 8) | hash[4];
        return string.Create(Length, bits, static (id, value) =>
        {
            for (var at = id.Length - 1; at >= 0; at--)
            {
                id[at] = Alphabet[(int)(value & 31)];
                value >>= 5;
            }
        });
    }
}
