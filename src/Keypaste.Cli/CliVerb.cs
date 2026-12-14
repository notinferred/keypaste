using System.CommandLine;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Infrastructure;

namespace Keypaste.Cli;

/// <summary>A verb <see cref="CliApp"/> runs once its line has parsed: the tree is declared once and parsing invokes nothing.</summary>
/// <param name="name">The word that names it.</param>
/// <param name="description">Its summary, the line the top-level help shows, then any overview after a blank line.</param>
/// <param name="run">What it does with its parsed line.</param>
/// <param name="tail">What its usage ends with past the flags, collected after the line's first <c>--</c>.</param>
internal sealed class CliVerb(string name, string description, Func<ParseResult, CliContext, int> run, string? tail = null)
    : Verb(name, description, tail)
{
    internal int Run(ParseResult line, CliContext context) => run(line, context);
}

/// <summary>The options most verbs share, declared once.</summary>
internal static class CliOptions
{
    internal static Option<string> Vault { get; } =
        Syntax.Value("--vault", "path", $"which vault to use, or set {VaultLocator.EnvironmentVariable}");

    internal static Option<string> Keyfile { get; } =
        Syntax.Value("--keyfile", "path", $"the key file it needs too, or set {VaultLocator.KeyfileEnvironmentVariable}");

    internal static Option<bool> Json { get; } = Syntax.Flag("--json", "machine-readable output");

    internal static Option<string> Approver { get; } =
        Syntax.Value("--approver", "name", $"the approver to reach, or set {ApproverEndpoint.EnvironmentVariable}");

    internal static Option<string> Stage { get; } =
        Syntax.Value("--stage", "stage", $"the stage, {EnvProfileNames.Default} by default", "-s");

    /// <summary><see cref="Stage"/>'s name before 1.0.1, still taken through 1.x with a notice, and left out of help.</summary>
    internal static Option<string> FormerProfile { get; } = new("--profile", "-p") { HelpName = "stage", Hidden = true };

    /// <summary>The stage options a verb takes: <see cref="Stage"/>, and its former name.</summary>
    internal static Option[] Stages { get; } = [Stage, FormerProfile];

    internal static Option<bool> Yes { get; } = Syntax.Flag("--yes", "go ahead without asking, which a piped run must say");

    /// <summary>Which log <c>log</c> and <c>log verify</c> read.</summary>
    internal static Option<string> AuditLog { get; } = Syntax.Value(
        "--audit-log",
        "path",
        $"which log to read, ~/{KeypasteHome.DirectoryName}/{KeypasteHome.AuditFileName} unless {KeypasteHome.EnvironmentVariable} moves it");

    internal static Option<string> Entry { get; } =
        Syntax.Value("--entry", "item", "the item to write a new variable on, rather than its own item");
}

/// <summary>A flag that was renamed: the old spelling stays hidden and keeps working through 1.x, saying once on stderr what replaced it, so a script written against it does not break.</summary>
/// <param name="Now">The flag as it is spelled now.</param>
/// <param name="Old">The old spelling, hidden from help.</param>
internal sealed record RenamedFlag(Option<string> Now, Option<string> Old)
{
    /// <summary>A renamed flag.</summary>
    /// <param name="now">The flag as it is spelled now.</param>
    /// <param name="old">The old spelling, such as <c>--client</c>.</param>
    internal RenamedFlag(Option<string> now, string old)
        : this(now, new Option<string>(old) { Hidden = true })
    {
    }

    /// <summary>The value given under either spelling, the new one winning, with the notice when only the old one was used.</summary>
    /// <param name="line">The parsed line.</param>
    /// <param name="verb">The command, as <c>keypaste setup</c>.</param>
    /// <param name="stderr">Where the notice goes.</param>
    /// <returns>The value, or null when neither was given.</returns>
    internal string? Value(ParseResult line, string verb, TextWriter stderr)
    {
        if (line.GetValue(Now) is { } value)
        {
            return value;
        }

        if (line.GetValue(Old) is not { } old)
        {
            return null;
        }

        stderr.WriteLine($"{verb}: {Old.Name} is now {Now.Name}; {Old.Name} keeps working until keypaste 2.0");
        return old;
    }
}
