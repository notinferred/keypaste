using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Each file that opens or creates a vault in the product attaches projects' upkeep, which the vault no longer runs itself.</summary>
/// <remarks>
/// A vault opened without it reads project records a rename elsewhere left unmatched and offers to undo conversions past their week, and
/// nothing else would notice. Read from the source, comments left out, since the upkeep leaves no mark a test of the open could read.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class VaultUpkeepSourceRulesTests
{
    // Opens no person uses: the self-test's check that this build reads a vault at all.
    private static readonly string[] _exempt = ["Keypaste.Desktop/SelfTest.cs"];

    [Fact]
    public void Each_file_opening_a_vault_attaches_projects_upkeep()
    {
        var opening = Files().Where(file => Opens().IsMatch(file.Code)).ToList();

        Assert.NotEmpty(opening);
        Assert.Empty(opening.Where(file => !file.Code.Contains("ProjectUpkeep.Attach(", StringComparison.Ordinal)).Select(file => file.Name));
    }

    [GeneratedRegex(@"\bVault\.(Open|OpenReadOnly|Create|CreateWith)\(")]
    private static partial Regex Opens();

    private static IEnumerable<Source> Files()
    {
        var src = Path.Combine(VendoredWordList.RepoRoot(), "src");

        return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(src, path).Replace('\\', '/'))
            .Where(name => !name.Contains("/obj/", StringComparison.Ordinal) && !name.Contains("/bin/", StringComparison.Ordinal))
            .Where(name => name != "Keypaste.Core/Vault.cs" && !_exempt.Contains(name))
            .Select(name => new Source(name, Code(File.ReadAllText(Path.Combine(src, name)))));
    }

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private sealed record Source(string Name, string Code);
}
