using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Cli.Tests;

[Trait("Level", "Integration")]
public sealed class CliAppTests
{
    [Fact]
    public void NoArguments_WithStdoutRedirected_PrintsHelpToStderr_Exit1()
    {
        using var harness = new CliHarness();

        Assert.Equal(ExitCode.UsageError, harness.Run());
        Assert.Empty(harness.Out);
        Assert.Equal(GroupedHelp, harness.Err);
    }

    [Fact]
    public void NoArguments_OnATerminal_PrintsWhereThingsStand_Exit0()
    {
        using var harness = new CliHarness { StdoutIsTerminal = true };

        Assert.Equal(ExitCode.Success, harness.Run());
        Assert.StartsWith($"keypaste {CoreInfo.Version}{Environment.NewLine}  vault     ", harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("USAGE", harness.Out, StringComparison.Ordinal);
        Assert.Empty(harness.Err);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("help")]
    [InlineData("-h")]
    public void Help_GoesToStdout_AndExitsZero(string asked)
    {
        using var harness = new CliHarness();

        Assert.Equal(ExitCode.Success, harness.Run(asked));
        Assert.Equal(GroupedHelp, harness.Out);
        Assert.Empty(harness.Err);
    }

    [Fact]
    public void Help_IsExactlyTheGroupedText()
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);

        CliApp.WriteUsage(writer, new FakeConsoleStyle());

        Assert.Equal(GroupedHelp, writer.ToString());
    }

    [Fact]
    public void Help_FitsEightyColumns()
    {
        foreach (var line in GroupedHelp.Split(Environment.NewLine))
        {
            Assert.True(line.Length <= 80, $"{line.Length} columns: {line}");
        }
    }

    [Fact]
    public void Help_HasNoEscapes_WhenRedirected()
    {
        using var redirected = new StringWriter(CultureInfo.InvariantCulture);
        using var terminal = new StringWriter(CultureInfo.InvariantCulture);
        var environment = new FakeEnvironment(new Dictionary<string, string>(StringComparer.Ordinal));

        CliApp.WriteUsage(redirected, new Styling.SystemConsoleStyle(environment, redirected, true, TextWriter.Null, true, new Styling.UnixVirtualTerminal()));
        CliApp.WriteUsage(terminal, new Styling.SystemConsoleStyle(environment, terminal, false, TextWriter.Null, true, new Styling.UnixVirtualTerminal()));

        Assert.Equal(GroupedHelp, redirected.ToString());
        Assert.DoesNotContain(ConsoleStyleTests.Escape, redirected.ToString(), StringComparison.Ordinal);
        Assert.Contains("  \u001b[38;5;111mlog" + Styling.SystemConsoleStyle.Reset + "       show the audit log", terminal.ToString(), StringComparison.Ordinal);
        Assert.Contains("\u001b[38;5;102mITEMS" + Styling.SystemConsoleStyle.Reset, terminal.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Agents_IsAVerbOfItsOwn()
    {
        using var harness = new CliHarness();

        Assert.Equal(ExitCode.Success, harness.Run("agents", "--help"));
        Assert.StartsWith("disconnect an agent, or start a vault's agent rules over", harness.Out, StringComparison.Ordinal);
        Assert.Empty(harness.Err);
    }

    /// <summary>
    /// What each removed spelling points to. A command's name is a permanent ID, so a spelling stays here for good:
    /// a new reserved name adds its row, and none is ever taken out but for <c>run</c>'s two flags, which left with <c>run</c>.
    /// </summary>
    private static readonly Dictionary<string, string> _redirectTargets = new(StringComparer.Ordinal)
    {
        ["approve"] = "was removed; the keypaste app answers agents; open it",
        ["agent"] = "was removed; the keypaste app answers agents; open it",
        ["mcp serve"] = "was removed; the keypaste app answers agents; open it",
        ["mcp setup"] = "keypaste setup",
        ["mcp policy"] = "was removed; set what agents get in the keypaste app's Agents",
        ["clients"] = "keypaste agents",
        ["agents ls"] = "was removed; set what agents get in the keypaste app's Agents",
        ["agents set"] = "was removed; set what agents get in the keypaste app's Agents",
        ["agents forget"] = "was removed; set what agents get in the keypaste app's Agents",
        ["setup --label"] = "was removed in 1.0.1; setup names each agent after its AI tool",
        ["setup --expose"] = "was removed in 1.0.1; set what agents get in the keypaste app's Agents instead",
        ["get --show"] = "--reveal",
        ["add"] = "keypaste set",
        ["search"] = "keypaste ls",
        ["rotate"] = "keypaste set --generate",
        ["field ls"] = "keypaste show",
        ["field mv"] = "the keypaste app",
        ["field rm"] = "keypaste rm <item> --field",
        ["field"] = "keypaste show",
        ["attachment ls"] = "keypaste show",
        ["attachment add"] = "keypaste set <item> --attach",
        ["attachment replace"] = "keypaste set <item> --attach",
        ["attachment rm"] = "keypaste rm <item> --attachment",
        ["attachment save"] = "keypaste get <item> --attachment",
        ["attachment"] = "keypaste show",
        ["mv"] = "the keypaste app",
        ["env pull"] = "keypaste project import",
        ["env ls"] = "keypaste project ls, or project show <project>",
        ["env set"] = "keypaste project set",
        ["env rm"] = "keypaste project rm",
        ["env export"] = "keypaste project export",
        ["env diff"] = "keypaste project diff",
        ["env tag"] = "keypaste project tag",
        ["env untag"] = "keypaste project untag",
        ["env"] = "keypaste project",
        ["token"] = "removed in 1.0.1; to run in CI, see Run in CI in keypaste's docs",
        ["account delete"] = "was removed; to delete your account, email contact@keypaste.com from its address",
    };

    private static string Spelling(ReservedName reserved) =>
        string.Join(' ', reserved.Flag is null ? reserved.Words : [.. reserved.Words, reserved.Flag]);

    public static TheoryData<string> ReservedSpellings() => [.. ReservedNames.All.Select(Spelling)];

    /// <summary>
    /// A removed spelling, bare, with an operand or asking for help, is refused on one line naming what replaced it,
    /// and runs nothing: no password is asked for, nothing is printed, copied, started or written. No live command
    /// answers to it.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReservedSpellings))]
    public void ARemovedSpelling_IsRefused_NamingItsReplacement_AndRunsNothing(string spelling)
    {
        Assert.True(_redirectTargets.TryGetValue(spelling, out var target), $"'{spelling}' is reserved but names no target in {nameof(_redirectTargets)}");
        var reserved = ReservedNames.All.Single(name => Spelling(name) == spelling);
        var removed = reserved.Flag ?? $"keypaste {spelling}";
        string[] flag = reserved.Flag is null ? [] : [reserved.Flag];
        using var harness = new CliHarness();
        harness.SeedVault("removed-spelling-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        string[][] lines = [[.. reserved.Words, .. flag], [.. reserved.Words, "solo", .. flag], [.. reserved.Words, .. flag, "--help"]];

        foreach (var args in lines)
        {
            harness.ResetOutput();
            harness.AssertExit(ExitCode.UsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

            var line = Assert.Single(harness.Err.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains(removed, line, StringComparison.Ordinal);
            Assert.Contains(target, line[(line.IndexOf(removed, StringComparison.Ordinal) + removed.Length)..], StringComparison.Ordinal);
            Assert.Empty(harness.Out);
        }

        if (reserved.Flag is null)
        {
            Assert.NotEqual(removed, Syntax.Path(CliApp.Parse(reserved.Words)));
        }

        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Equal(0, harness.Clipboard.SetCount);
        Assert.Empty(harness.ProcessRunner.Calls);
        Assert.False(Directory.Exists(KeypasteHome.AgentsDirectory(harness.Environment[KeypasteHome.EnvironmentVariable])));
    }

    /// <summary>
    /// Scoped tokens and bundles were removed in 1.0.1: every <c>token</c> subcommand
    /// answers that it was removed and runs nothing.
    /// </summary>
    [Theory]
    [InlineData("keypaste token: removed in 1.0.1", "token", "create", "ci", "--scope", "read:acme/dev/*")]
    [InlineData("keypaste token: removed in 1.0.1", "token", "ls", "--json")]
    [InlineData("keypaste token: removed in 1.0.1", "token", "bundle", "ci", "-o", "ci.kpb")]
    public void ScopedTokensAndBundles_AnswerThatTheyWereRemoved_AndRunNothing(string said, params string[] args)
    {
        using var harness = new CliHarness();
        harness.SeedVault("removed-token-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        harness.AssertExit(ExitCode.UsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

        Assert.Contains(said, Assert.Single(harness.Err.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
    }

    /// <summary>A command keypaste no longer has is an unknown one, whatever follows it, and touches nothing.</summary>
    [Theory]
    [InlineData("keypaste: unknown command 'run'", "run", "acme", "--", "npm", "run", "dev")]
    [InlineData("keypaste: unknown command 'run'", "run", "--token=kpt_abcd_SECRETISH", "acme", "--", "deploy")]
    [InlineData("keypaste: unknown command 'hook'", "hook", "zsh")]
    [InlineData("keypaste init: unexpected argument 'hook'", "hook", "init", "zsh")]
    [InlineData("keypaste: unknown command 'stage'", "stage", "prod")]
    [InlineData("keypaste project: unknown subcommand 'use'", "project", "use", "acme")]
    public void AnUnknownCommand_IsRefused_AndRunsNothing(string said, params string[] args)
    {
        using var harness = new CliHarness();
        harness.SeedVault("unknown-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        harness.AssertExit(ExitCode.UsageError, harness.Run(args));

        Assert.StartsWith(said, harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETISH", harness.Out + harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Out);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    /// <summary>
    /// A reserved name redirects forever, so every spelling ever reserved still is, and the bridge's old spelling
    /// starts no bridge.
    /// </summary>
    [Fact]
    public void EveryRemovedSpelling_StaysReserved()
    {
        Assert.Empty(_redirectTargets.Keys.Except(ReservedNames.All.Select(Spelling), StringComparer.Ordinal));
        Assert.False(Program.StartsBridge(["mcp", "serve"]));
        Assert.True(Program.StartsBridge(["mcp", "--approver", "x"]));
    }

    /// <summary>
    /// What the parser would otherwise accept is a usage error that runs nothing: an undeclared option an operand
    /// could take, a flag given a value or twice, and a first argument in brackets, which it reads as a directive.
    /// </summary>
    [Theory]
    [InlineData("keypaste get: unknown option '--bogus'; to give an argument that starts with --, put it last, after --", "get", "solo", "--bogus")]
    [InlineData("keypaste get: option '--reveal' does not take a value", "get", "solo", "--reveal=yes")]
    [InlineData("keypaste get: option '--reveal' given more than once", "get", "solo", "--reveal", "--reveal")]
    [InlineData("keypaste get: unknown command '[diagram]'", "[diagram]", "get", "solo")]
    public void WhatTheParserWouldTolerate_IsRefused_AndRunsNothing(string refusal, params string[] args)
    {
        using var harness = new CliHarness();
        harness.SeedVault("tolerated-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        harness.AssertExit(ExitCode.UsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

        Assert.Equal(refusal + Environment.NewLine + "see keypaste get --help" + Environment.NewLine, harness.Err);
        Assert.Empty(harness.Out);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Equal(0, harness.Clipboard.SetCount);
    }

    /// <summary>
    /// An argument starting with <c>@</c> names no response file and one like <c>-sdev</c> is no bundle, so neither adds
    /// an option the person did not type, such as a <c>--reveal</c>.
    /// </summary>
    [Fact]
    public void AnAtSignOrABundle_IsAnArgumentAsWritten()
    {
        using var harness = new CliHarness();
        harness.SeedVault("written-master", ("solo", "solo-secret"));
        var responses = Path.Combine(harness.Directory, "reveal.rsp");
        File.WriteAllText(responses, "--reveal");

        harness.AssertExit(ExitCode.UsageError, harness.Run("get", "solo", "@" + responses, "--vault", harness.VaultPath));
        Assert.Empty(harness.Out);
        Assert.Contains("only totp may follow", harness.Err, StringComparison.Ordinal);

        var bundled = CliApp.Parse(["project", "ls", "-sdev"]);
        Assert.Null(bundled.GetValue(CliOptions.Stage));
    }

    /// <summary>
    /// Every verb the help lists runs its own help, and <c>mcp</c>, which the help leaves out since an AI tool starts it,
    /// still starts the bridge, its help included.
    /// </summary>
    [Fact]
    public void EveryVerbInHelp_Dispatches()
    {
        var verbs = GroupedHelp
            .Split(Environment.NewLine)
            .SkipWhile(line => line != "ITEMS")
            .TakeWhile(line => line != "FLAGS")
            .Where(line => line.StartsWith("  ", StringComparison.Ordinal))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
            .ToList();

        Assert.Equal(19, verbs.Count);
        Assert.DoesNotContain("mcp", verbs);
        Assert.True(Program.StartsBridge(["mcp"]));
        Assert.True(Program.StartsBridge(["mcp", "--help"]));

        // update is named beside version, outside the groups.
        foreach (var verb in verbs.Append("update"))
        {
            Assert.False(Program.StartsBridge([verb, "--help"]), verb);

            using var harness = new CliHarness();

            Assert.Equal(ExitCode.Success, harness.Run(verb, "--help"));
            Assert.DoesNotContain("unknown command", harness.Err, StringComparison.Ordinal);
            Assert.NotEmpty(harness.Out);
        }
    }

    private static string GroupedHelp => string.Join(
        Environment.NewLine,
        [
            $"keypaste {CoreInfo.Version} · a simple, local password manager on your KeePass file",
            "",
            "USAGE",
            "  keypaste <command> [flags]",
            "",
            "ITEMS",
            "  get       copy an item's password or another field, or print it with --reveal",
            "  show      show an item's fields, attachments and tags; secrets with --reveal",
            "  set       create an item, or change its password or any other part",
            "  rm        remove an item, or one of its fields or attachments",
            "  ls        list groups and items, or find items with text",
            "  generate  print a password, or a passphrase with --words; it is not stored",
            "  share     share an item or one of its fields by an encrypted, expiring link",
            "",
            "PROJECTS",
            "  project   list, show, set, import, export and compare a project's variables",
            "",
            "AGENTS",
            "  setup     connect AI tools by registering the bridge, `keypaste mcp`, for them",
            "  agents    disconnect an agent, or start a vault's agent rules over",
            "  doctor    check the vault, the AI tools and the app, and say what to fix",
            "  log       show the audit log",
            "",
            "VAULT",
            "  import    copy in an export or a KeePass database, or edit it in place",
            "  account   sign in to the free account share links need",
            "  browser   turn keypaste on or off as each browser's extension host",
            "  lock      lock now and pause all agents",
            "  init      create a new vault",
            "  use       choose the vault used when no --vault is given",
            "  unlock-methods  change the master password or key file",
            "",
            "FLAGS",
            $"  --vault <path>    which vault to use, or set {VaultLocator.EnvironmentVariable}",
            $"  --keyfile <path>  the key file it needs too, or set {VaultLocator.KeyfileEnvironmentVariable}",
            "  --json            machine-readable output from every command a script reads",
            "  -h, --help        help for any command",
            "",
            "  version prints the version, and update says how to update this copy.",
            "  uninstall removes what keypaste added to this computer.",
            "",
            "EXIT CODES",
            "  0 ok  1 usage  2 error  3 not found  4 wrong password  5 audit log tampered",
            "  6 every AI tool refused (setup)  7 something to fix (doctor)",
            "  8 refused: you or a rule you set said no",
            "  9 only AI tools it names still hold keypaste (uninstall)",
            "  130 Ctrl+C",
            "",
            "passwords are never echoed. Press Escape at a prompt to cancel.",
            "",
        ]);

    [Fact]
    public void UnknownCommand_WritesToStderr_AndIsAUsageError()
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);

        var exitCode = CliApp.Run(["nope"], stdout, stderr);

        Assert.Equal(ExitCode.UsageError, exitCode);
        Assert.Empty(stdout.ToString());
        Assert.Contains("nope", stderr.ToString(), StringComparison.Ordinal);
    }
}
