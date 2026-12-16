using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The CLI's help, and what <c>keypaste</c> alone prints on a terminal, say item, environment,
/// allowance, what an agent can see, KeePass database, AI tool, one-time code and Always allow, never the words those replaced.
/// </summary>
/// <remarks>
/// Command and subcommand names, flags, file names, environment variables, <c>kp://</c> references
/// and backticked names keep their spelling, since a person types them, so they are taken out
/// before looking.
/// </remarks>
[Trait("Level", "Integration")]
public sealed partial class PlainWordsTests
{
    private static readonly string[][] _subcommands =
    [
        ["project", "ls"], ["project", "set"], ["project", "rm"], ["project", "import"], ["project", "export"], ["project", "diff"], ["project", "tag"], ["project", "untag"],
        ["log", "verify"],
        ["share", "ls"], ["share", "revoke"],
        ["browser", "on"], ["browser", "off"],
    ];

    [GeneratedRegex(@"\b(grants?|granted|entry|entries|exposure|exposed|expose|sessions?|kdbx|stdio|profiles?|clients?|(?-i:T?OTP\b)|2fa\b|kept answers?)", RegexOptions.IgnoreCase)]
    private static partial Regex Retired();

    [GeneratedRegex(@"`[^`]*`|--[a-z][a-z-]*|\bkeypaste [a-z]+(?: (?:revoke|verify))?|\bclients(?= {2,})|(?<=share ls, )clients(?=, browser\r?\n)|\b[a-z]+(?:_[a-z]+)+\b|\b[\w-]+\.(?:toml|jsonl?|kdbx)\b|\bKEYPASTE_[A-Z_]+\b|kp://\S*")]
    private static partial Regex Interface();

    [Fact]
    public void EveryHelp_HoldsNoneOfTheRetiredWords()
    {
        var said = new List<(string Where, string Text)> { ("keypaste --help", Help("--help")), ("keypaste on a terminal", Status()) };

        foreach (var verb in Verbs().Where(verb => !Program.StartsBridge([verb, "--help"])))
        {
            said.Add(($"keypaste {verb} --help", Help(verb, "--help")));
        }

        foreach (var command in _subcommands)
        {
            said.Add(($"keypaste {string.Join(' ', command)} --help", Help([.. command, "--help"])));
        }

        Assert.All(said, item => Assert.NotEmpty(item.Text.Trim()));
        Assert.Empty(Offending(said));
    }

    private static string Help(params string[] args)
    {
        using var harness = new CliHarness();

        harness.Run(args);

        return harness.Out + harness.Err;
    }

    private static string Status()
    {
        using var harness = new CliHarness { StdoutIsTerminal = true };

        harness.Run();

        return harness.Out + harness.Err;
    }

    private static IEnumerable<string> Verbs() => Help("--help")
        .Split(Environment.NewLine)
        .SkipWhile(line => line != "ITEMS")
        .TakeWhile(line => line != "FLAGS")
        .Where(line => line.StartsWith("  ", StringComparison.Ordinal))
        .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);

    private static List<string> Offending(IEnumerable<(string Where, string Text)> said) =>
        [.. said.SelectMany(item => Retired()
            .Matches(Interface().Replace(item.Text, " "))
            .Select(match => $"{item.Where}: '{match.Value}' in {item.Text}"))];
}
