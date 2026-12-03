using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Audit;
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

        Assert.Equal(CliApp.ExitUsageError, harness.Run());
        Assert.Empty(harness.Out);
        Assert.Equal(GroupedHelp, harness.Err);
    }

    [Fact]
    public void NoArguments_OnATerminal_PrintsWhereThingsStand_Exit0()
    {
        using var harness = new CliHarness { StdoutIsTerminal = true };

        Assert.Equal(CliApp.ExitSuccess, harness.Run());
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

        Assert.Equal(CliApp.ExitSuccess, harness.Run(asked));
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
        Assert.Contains("  \u001b[38;5;214mtoken" + Styling.SystemConsoleStyle.Reset + "     create scoped", terminal.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("approve", "approve agents' requests in this terminal")]
    [InlineData("clients", "list agents, their rules and what is always allowed, and change them")]
    public void ApproveAndClients_AreVerbsOfTheirOwn(string verb, string usage)
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run(verb, "--help"));
        Assert.StartsWith(usage, harness.Out, StringComparison.Ordinal);
        Assert.Empty(harness.Err);
    }

    /// <summary>
    /// A removed spelling is refused on one line naming the one that replaced it, and runs nothing, its help
    /// included: no password is asked for, nothing is printed, copied, started or written.
    /// </summary>
    [Theory]
    [InlineData("keypaste: keypaste agent is now keypaste approve", "agent")]
    [InlineData("keypaste: keypaste agent is now keypaste approve", "agent", "--help")]
    [InlineData("keypaste: keypaste mcp serve is now keypaste approve", "mcp", "serve")]
    [InlineData("keypaste: keypaste mcp serve is now keypaste approve", "mcp", "serve", "--help")]
    [InlineData("keypaste: keypaste mcp setup is now keypaste setup", "mcp", "setup", "--client", "claude-code")]
    [InlineData("keypaste: keypaste mcp setup is now keypaste setup", "mcp", "setup", "--help")]
    [InlineData("keypaste: keypaste mcp policy is now keypaste clients", "mcp", "policy", "cursor", "--mode", "ask")]
    [InlineData("keypaste: keypaste mcp policy is now keypaste clients", "mcp", "policy", "--help")]
    [InlineData("keypaste get: --show is now --reveal", "get", "solo", "--show")]
    [InlineData("keypaste get: --show is now --reveal", "get", "solo", "--reveal", "--show")]
    [InlineData("keypaste get: --show is now --reveal", "get", "--show", "--help")]
    [InlineData("keypaste: keypaste add is now keypaste set", "add", "solo", "--username", "me")]
    [InlineData("keypaste: keypaste add is now keypaste set", "add", "--help")]
    [InlineData("keypaste: keypaste search is now keypaste ls <text>", "search", "solo")]
    [InlineData("keypaste: keypaste search is now keypaste ls <text>", "search", "--help")]
    [InlineData("keypaste: keypaste rotate is now keypaste set --generate, which changes the vault, not the site", "rotate", "solo")]
    [InlineData("keypaste: keypaste rotate is now keypaste set --generate, which changes the vault, not the site", "rotate", "--help")]
    [InlineData("keypaste: keypaste field ls is now keypaste show", "field", "ls", "solo")]
    [InlineData("keypaste: keypaste field mv was removed; rename the field in the keypaste app", "field", "mv", "solo", "A", "B")]
    [InlineData("keypaste: keypaste field rm is now keypaste rm <item> --field <name>", "field", "rm", "solo", "A")]
    [InlineData("keypaste: keypaste field is now keypaste show and rm --field; rename a field in the keypaste app", "field", "--help")]
    [InlineData("keypaste: keypaste attachment ls is now keypaste show", "attachment", "ls", "solo")]
    [InlineData("keypaste: keypaste attachment add is now keypaste set <item> --attach <file>", "attachment", "add", "solo", "f.txt")]
    [InlineData("keypaste: keypaste attachment replace is now keypaste set <item> --attach <file>", "attachment", "replace", "solo", "f.txt", "f.txt")]
    [InlineData("keypaste: keypaste attachment rm is now keypaste rm <item> --attachment <name>", "attachment", "rm", "solo", "f.txt")]
    [InlineData("keypaste: keypaste attachment save is now keypaste get <item> --attachment <name> -o <file>", "attachment", "save", "solo", "f.txt", "out.txt")]
    [InlineData("keypaste: keypaste attachment is now keypaste show, set --attach, rm --attachment and get --attachment -o", "attachment")]
    [InlineData("keypaste: keypaste mv is not a command; rename an item or a field in the keypaste app", "mv", "solo", "--field", "A", "B")]
    [InlineData("keypaste: keypaste mv is not a command; rename an item or a field in the keypaste app", "mv", "--help")]
    public void ARemovedSpelling_IsRefused_NamingItsReplacement_AndRunsNothing(string refusal, params string[] args)
    {
        using var harness = new CliHarness();
        harness.SeedVault("removed-spelling-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        harness.AssertExit(CliApp.ExitUsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

        Assert.Equal(refusal + Environment.NewLine, harness.Err);
        Assert.Empty(harness.Out);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Equal(0, harness.Clipboard.SetCount);
        Assert.Empty(harness.ProcessRunner.Calls);
        Assert.Empty(harness.ProcessLauncher.Started);
        Assert.False(Directory.Exists(KeypasteHome.AgentsDirectory(harness.Environment[KeypasteHome.EnvironmentVariable])));
    }

    /// <summary>
    /// Every reserved name redirects, its help included, and runs nothing; no live command answers to one, since a
    /// command's name is a permanent ID and a removed one is never given to another.
    /// </summary>
    [Fact]
    public void EveryReservedName_Redirects_AndNoLiveCommandTakesOne()
    {
        using var harness = new CliHarness();
        harness.SeedVault("reserved-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        foreach (var reserved in ReservedNames.All)
        {
            string[] line = reserved.Flag is null ? reserved.Words : [.. reserved.Words, reserved.Flag];

            foreach (var args in new[] { line, [.. line, "--help"] })
            {
                harness.ResetOutput();
                harness.AssertExit(CliApp.ExitUsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

                Assert.Equal(reserved.Said + Environment.NewLine, harness.Err);
                Assert.Empty(harness.Out);
            }

            if (reserved.Flag is null)
            {
                var spelled = $"keypaste {string.Join(' ', reserved.Words)}";
                Assert.NotEqual(spelled, Syntax.Path(CliApp.Parse(reserved.Words)));
            }
        }

        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Equal(0, harness.Clipboard.SetCount);
        Assert.Empty(harness.ProcessRunner.Calls);
        Assert.False(Program.StartsBridge(["mcp", "serve"]));
        Assert.True(Program.StartsBridge(["mcp", "--approver", "x"]));
    }

    /// <summary>
    /// What the parser would otherwise accept is a usage error that runs nothing: an undeclared option an operand
    /// could take, a flag given a value or twice, and a first argument in brackets, which it reads as a directive.
    /// </summary>
    [Theory]
    [InlineData("keypaste get: unknown option '--bogus'", "get", "solo", "--bogus")]
    [InlineData("keypaste get: option '--reveal' does not take a value", "get", "solo", "--reveal=yes")]
    [InlineData("keypaste get: option '--reveal' given more than once", "get", "solo", "--reveal", "--reveal")]
    [InlineData("keypaste get: unknown command '[diagram]'", "[diagram]", "get", "solo")]
    public void WhatTheParserWouldTolerate_IsRefused_AndRunsNothing(string refusal, params string[] args)
    {
        using var harness = new CliHarness();
        harness.SeedVault("tolerated-master", ("solo", "solo-secret"));
        var asked = harness.Prompt.PromptsSeen.Count;

        harness.AssertExit(CliApp.ExitUsageError, harness.Run([.. args, "--vault", harness.VaultPath]));

        Assert.Equal(refusal + Environment.NewLine + "see keypaste get --help" + Environment.NewLine, harness.Err);
        Assert.Empty(harness.Out);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
        Assert.Equal(0, harness.Clipboard.SetCount);
    }

    /// <summary>
    /// An argument starting with <c>@</c> names no response file and one like <c>-pdev</c> is no bundle, so neither adds
    /// an option the person did not type, such as a <c>--reveal</c>.
    /// </summary>
    [Fact]
    public void AnAtSignOrABundle_IsAnArgumentAsWritten()
    {
        using var harness = new CliHarness();
        harness.SeedVault("written-master", ("solo", "solo-secret"));
        var responses = Path.Combine(harness.Directory, "reveal.rsp");
        File.WriteAllText(responses, "--reveal");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("get", "solo", "@" + responses, "--vault", harness.VaultPath));
        Assert.Empty(harness.Out);
        Assert.Contains("only totp may follow", harness.Err, StringComparison.Ordinal);

        var bundled = CliApp.Parse(["run", "-pdev", "--", "true"]);
        Assert.Equal(["-pdev"], Commands.RunCommand.Projects(bundled));
        Assert.Null(bundled.GetValue(CliOptions.Profile));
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

        Assert.Equal(24, verbs.Count);
        Assert.DoesNotContain("mcp", verbs);
        Assert.True(Program.StartsBridge(["mcp"]));
        Assert.True(Program.StartsBridge(["mcp", "--help"]));

        foreach (var verb in verbs)
        {
            Assert.False(Program.StartsBridge([verb, "--help"]), verb);

            using var harness = new CliHarness();

            Assert.Equal(CliApp.ExitSuccess, harness.Run(verb, "--help"));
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
            "  run       run a command with a project's values in its environment",
            "  env       list, set, import, export and compare a project's variables",
            "  hook      load a folder's project values into your terminal",
            "  stage     switch the stage loaded in this terminal",
            "",
            "AGENTS",
            "  setup     connect AI tools by registering the bridge, `keypaste mcp`, for them",
            "  approve   approve agents' requests in this terminal",
            "  clients   list agents, their rules and what is always allowed, and change them",
            "  doctor    check the vault, the AI tools and the app, and say what to fix",
            "  token     create scoped, inject-only tokens",
            "  log       show the audit log",
            "",
            "VAULT",
            "  import    copy in an export or a KeePass database, or edit it in place",
            "  account   sign in to the free account share links need",
            "  browser   turn keypaste on or off as each browser's extension host",
            "  lock      lock now and pause all agents",
            "  init      create a new vault",
            "  use       choose the vault used when no --vault is given",
            "  access    change the master password or key file",
            "",
            "FLAGS",
            $"  --vault <path>    which vault to use, or set {VaultLocator.EnvironmentVariable}",
            $"  --keyfile <path>  the key file it needs too, or set {VaultLocator.KeyfileEnvironmentVariable}",
            "  --json            machine-readable output from ls, show, env ls, log, doctor,",
            "                    token ls, share ls, clients, browser",
            "  -h, --help        help for any command",
            "",
            "  version prints the version.",
            "",
            "EXIT CODES",
            "  0 ok  1 usage  2 error  3 not found  4 wrong password  5 audit log tampered",
            "  once a `run` command starts, its exit code is keypaste's own.",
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

        Assert.Equal(CliApp.ExitUsageError, exitCode);
        Assert.Empty(stdout.ToString());
        Assert.Contains("nope", stderr.ToString(), StringComparison.Ordinal);
    }
}
