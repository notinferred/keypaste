using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Each call in the product that opens or creates a vault attaches projects' upkeep to that vault, which the vault no longer runs itself.</summary>
/// <remarks>
/// A vault opened without it reads project records a rename elsewhere left unmatched and offers to undo conversions past their week, and
/// nothing else would notice. Read from the source, comments left out, since the upkeep leaves no mark a test of the open could read. The
/// rule holds per call rather than per file, so an open that attaches cannot cover another in the same file that does not.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class VaultUpkeepSourceRulesTests
{
    // Opens whose vault no person uses and nothing saves, by file and the variable the open assigns.
    private static readonly (string File, string Vault, string Reason)[] _exempt =
    [
        ("Keypaste.Desktop/SelfTest.cs", "vault", "the self-test's check that this build reads a vault at all"),
        ("Keypaste.Desktop/Session/AppVaultSession.cs", "check", "a read-only open that only proves the current password before an access change"),
    ];

    // Methods an opened vault is handed to that attach the upkeep themselves, checked by the second test.
    private static readonly string[] _attachingHandOffs = ["Adopt"];

    [Fact]
    public void Each_vault_open_attaches_projects_upkeep_to_the_vault_it_opened()
    {
        var opens = Files().SelectMany(OpensIn).ToList();

        Assert.NotEmpty(opens);
        Assert.Empty(opens
            .Where(open => !_exempt.Any(exempt => exempt.File == open.File && exempt.Vault == open.Vault))
            .Where(open => !Attaches(open.Vault).IsMatch(open.After))
            .Select(open => $"{open.File}: {open.Vault ?? "an open assigned to no variable"}"));
    }

    [Fact]
    public void Each_exemption_and_hand_off_names_code_that_exists()
    {
        var files = Files().ToList();
        var opens = files.SelectMany(OpensIn).ToList();

        Assert.All(_exempt, exempt => Assert.Contains(opens, open => open.File == exempt.File && open.Vault == exempt.Vault));
        Assert.All(_attachingHandOffs, handOff => Assert.Contains(
            files,
            file => Regex.IsMatch(file.Code, $@"\b{handOff}\(Vault (\w+)[^{{]*\{{\s*ProjectUpkeep\.Attach\(\1\);")));
    }

    /// <summary>Each open in <paramref name="file"/>: the variable it assigns, and the code from the end of its statement to the next open's.</summary>
    private static IEnumerable<Open> OpensIn(Source file)
    {
        var matches = Opens().Matches(file.Code);

        foreach (Match match in matches)
        {
            var start = file.Code.LastIndexOfAny([';', '{', '}'], match.Index) + 1;
            var end = file.Code.IndexOf(';', match.Index);
            var assigned = Assignment().Match(file.Code[start..match.Index]);
            var next = matches.FirstOrDefault(other => other.Index > end)?.Index ?? file.Code.Length;

            yield return new Open(file.Name, assigned.Success ? assigned.Groups[1].Value : null, file.Code[end..next]);
        }
    }

    private static Regex Attaches(string? vault) =>
        new($@"\bProjectUpkeep\.Attach\({vault}\)|\b({string.Join('|', _attachingHandOffs)})\({vault}\b");

    [GeneratedRegex(@"\bVault\.(Open\w*|Create\w*)\(")]
    private static partial Regex Opens();

    [GeneratedRegex(@"(\w+)\s*=(?!=)")]
    private static partial Regex Assignment();

    private static IEnumerable<Source> Files()
    {
        var src = Path.Combine(VendoredWordList.RepoRoot(), "src");

        return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(src, path).Replace('\\', '/'))
            .Where(name => !name.Contains("/obj/", StringComparison.Ordinal) && !name.Contains("/bin/", StringComparison.Ordinal))
            .Where(name => name != "Keypaste.Core/Vault.cs")
            .Select(name => new Source(name, Code(File.ReadAllText(Path.Combine(src, name)))));
    }

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private sealed record Source(string Name, string Code);

    private sealed record Open(string File, string? Vault, string After);
}
