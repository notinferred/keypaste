using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A <c>.env.keypaste</c> keypaste finds by itself enters only through its seal (T-31): no discovery path, in the CLI, the hook or the
/// owner, hands a found file to a reader that parses its lines unverified, and the seal's own type reads its lines only after the MAC
/// holds. Read from the source, since what a path calls is a property of its text.
/// </summary>
[Trait("Level", "Rules")]
public sealed class SealOnlyEntryRulesTests
{
    /// <summary>The readers that parse a file's lines without checking a seal.</summary>
    private static readonly string[] _unverified = ["EnvReferenceFile.TryParse", "NamedEnvFile", "DotEnv.TryParse", "VerifiedEnvFile.TryBody"];

    [Fact]
    public void The_hook_and_the_owner_never_parse_a_folders_file_unverified() =>
        Assert.Empty(Violations(Hook()).Concat(Violations(Owner())));

    /// <summary>A project verb with no project named takes it from the nearest file only through its seal, as run does.</summary>
    [Fact]
    public void The_project_verbs_never_parse_a_folders_file_unverified() =>
        Assert.Empty(RunViolations(Source("src/Keypaste.Cli/Commands/ProjectCommand.cs")));

    /// <summary>
    /// Everything in run's choice after discovery reads a found file only through its seal: a file with its project line removed once
    /// fell through to 1.0.0's projects.json and was read unsealed, literals and all.
    /// </summary>
    [Fact]
    public void Runs_discovery_and_everything_after_it_and_its_vault_path_read_only_the_seal()
    {
        var run = Source("src/Keypaste.Cli/Commands/RunCommand.cs");

        Assert.Empty(RunViolations(Between(run, "EnvFileDiscovery.Find(", "/// <summary>The person's home folder, where finding a folder's file stops")));
        Assert.Empty(RunViolations(Between(run, "private static (int Exit, EnvResolved? Loaded) FromFolder(", "/// <summary>Every project the line names")));
    }

    [Fact]
    public void Only_a_file_the_person_names_is_read_unverified_in_run()
    {
        var run = Source("src/Keypaste.Cli/Commands/RunCommand.cs");
        var named = run.IndexOf("NamedEnvFile.TryRead(", StringComparison.Ordinal);

        Assert.True(named > run.IndexOf("if (envFile is not null)", StringComparison.Ordinal), "NamedEnvFile is read only under --env-file");
        Assert.True(named < run.IndexOf("EnvFileDiscovery.Find(", StringComparison.Ordinal), "NamedEnvFile is read before, never inside, discovery");
        Assert.Equal(1, Occurrences(run, "NamedEnvFile.TryRead("));
    }

    [Fact]
    public void The_seal_reads_a_files_lines_only_after_its_mac_holds()
    {
        var seal = Source("src/Keypaste.Core/Projects/SealedEnvFile.cs");

        Assert.DoesNotContain(_unverified, reader => seal.Contains(reader, StringComparison.Ordinal));
        Assert.True(
            seal.IndexOf("VerifiedEnvFile.TryRead(", StringComparison.Ordinal) > seal.IndexOf("EnvSeal.Holds(", StringComparison.Ordinal),
            "SealedEnvFile hands its lines to VerifiedEnvFile only after EnvSeal.Holds");
    }

    [Fact]
    public void Each_rule_finds_its_mutation()
    {
        Assert.NotEmpty(RunViolations("if (!TryRead(discovered, EnvReferenceFile.FileName, context, out var document, out exit))"));
        Assert.NotEmpty(RunViolations("return TryStaged(document, EnvReferenceFile.FileName, context, out set, out exit);"));
        Assert.Empty(RunViolations("if (!EnvFileDiscovery.TryRead(found, out var bytes, out var readProblem))"));
        Assert.NotEmpty(Violations(Hook() + "\nEnvReferenceFile.TryParse(bytes, out var document);"));
        Assert.NotEmpty(Violations(Owner() + "\nNamedEnvFile.TryRead(bytes, out _, out _);"));
        Assert.Empty(Violations("// EnvReferenceFile.TryParse(bytes, out var document);"));
    }

    private static IEnumerable<string> Violations(string text) =>
        _unverified.Where(reader => Code(text).Contains(reader, StringComparison.Ordinal));

    /// <summary>What <see cref="Violations"/> finds, and run's own unverified paths: its reference-file reader, called unqualified, and the set a parsed file makes.</summary>
    private static IEnumerable<string> RunViolations(string text) =>
        Violations(text)
            .Concat(System.Text.RegularExpressions.Regex.Matches(Code(text), @"(?<![\w.])TryRead\(").Select(match => match.Value))
            .Concat(new[] { "TryStaged(", "IsDiscoverableFor(" }.Where(call => Code(text).Contains(call, StringComparison.Ordinal)));

    private static string Hook() => Source("src/Keypaste.Cli/Commands/HookCommand.cs");

    private static string Owner() =>
        string.Join('\n', Directory.GetFiles(Path.Combine(VendoredWordList.RepoRoot(), "src", "Keypaste.Core", "Ownership"), "SessionAuthority*.cs").Select(File.ReadAllText));

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, $"expected '{start}' before '{end}'");
        return text[from..to];
    }

    private static int Occurrences(string text, string what) => (text.Length - text.Replace(what, string.Empty, StringComparison.Ordinal).Length) / what.Length;

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string Source(string relative) =>
        File.ReadAllText(Path.Combine([VendoredWordList.RepoRoot(), .. relative.Split('/')]));
}
