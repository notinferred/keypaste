using System.CommandLine;
using System.CommandLine.Parsing;
using Keypaste.Cli.Commands;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli;

/// <summary>
/// The CLI's real entry point. Takes its output streams as parameters so the whole
/// surface is testable in-process, without spawning a child process or mutating the
/// process-global <see cref="Console"/> writers.
/// </summary>
/// <remarks>
/// Output contract, fixed here so every later command inherits it: data goes to stdout,
/// everything else — prompts, progress, errors — to stderr. Exit codes distinguish the
/// failures a script would actually branch on.
/// </remarks>
internal static class CliApp
{
    internal const int ExitSuccess = 0;
    internal const int ExitUsageError = 1;
    internal const int ExitInternalError = 2;

    /// <summary>The vault or entry named does not exist.</summary>
    internal const int ExitNotFound = 3;

    /// <summary>The master password was wrong, or none was supplied.</summary>
    internal const int ExitAuthFailed = 4;

    /// <summary>
    /// The audit log is not the file keypaste wrote.
    /// </summary>
    /// <remarks>
    /// Its own code because none of the others fits and because a script has to be able to branch on
    /// it: a tampered log is not a usage error, not a missing file, and not an internal failure, and
    /// conflating it with any of them would make "did anything touch my audit trail" unanswerable
    /// from a shell.
    /// </remarks>
    internal const int ExitTamperDetected = 5;

    /// <summary>
    /// <c>setup</c> found AI clients and every one refused, or could not be started or reached.
    /// </summary>
    /// <remarks>Its own code so a script can tell it from finding none, which is <see cref="ExitNotFound"/>.</remarks>
    internal const int ExitClientsRefused = 6;

    /// <summary><c>doctor</c> found something that needs fixing; a note alone does not count.</summary>
    internal const int ExitNeedsFixing = 7;

    /// <summary>A person said no, in the app's prompt or at a terminal's question, or a rule they set refused it, so nothing was done.</summary>
    /// <remarks>Its own code so a script can tell a refusal from a usage error and from a failure, and need not retry one.</remarks>
    internal const int ExitRefused = 8;

    /// <summary>
    /// The command <c>run</c> was given exists but could not be executed. The shell convention,
    /// used because scripts already branch on it.
    /// </summary>
    internal const int ExitCommandNotExecutable = 126;

    /// <summary>Ctrl+C stopped the command. The shell convention, 128 and SIGINT's 2, used because scripts already branch on it.</summary>
    internal const int ExitInterrupted = 130;

    /// <summary>There is no such command. The shell convention, used because scripts already branch on it.</summary>
    internal const int ExitCommandNotFound = 127;

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        return Run(args, CliContext.CreateDefault(stdout, stderr));
    }

    internal static int Run(string[] args, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);

        switch (args)
        {
            case [] when context.StdoutIsTerminal:
                return StatusCommand.Execute(context);

            case []:
                WriteUsage(context.Stderr, context.ConsoleStyle);
                return ExitUsageError;

            case ["version" or "--version", ..]:
                context.Stdout.WriteLine(CoreInfo.Version);
                return ExitSuccess;

            case ["help" or "--help" or "-h", ..]:
                WriteUsage(context.Stdout, context.ConsoleStyle);
                return ExitSuccess;

            // `keypaste project help` asks for a group's help, as `keypaste help` asks for the top level's.
            case [var group, "help"] when _root.Subcommands.Any(verb => verb.Name == group && verb.Subcommands.Count > 0):
                WriteHelp(context.Stdout, Parse([group]), context.ConsoleStyle);
                return ExitSuccess;

            // The removed spellings are refused before anything parses, their help included.
            case [..] when ReservedNames.Of(args) is { } reserved:
                context.Stderr.WriteLine(reserved.Said);
                return ExitUsageError;
        }

        var line = Parse(args);

        if (line.CommandResult.Command == _root)
        {
            context.Stderr.WriteLine($"keypaste: unknown command '{args[0]}'");
            WriteUsage(context.Stderr, context.ConsoleStyle);
            return ExitUsageError;
        }

        if (Syntax.Problem(line, args) is { } problem)
        {
            var path = Syntax.Path(line);
            context.Stderr.WriteLine($"{path}: {problem}{OperandHint(line, problem)}");
            context.Stderr.WriteLine($"see {path} --help");
            return ExitUsageError;
        }

        if (line.GetValue(Syntax.Help))
        {
            WriteHelp(context.Stdout, line, context.ConsoleStyle);
            return ExitSuccess;
        }

        if (line.CommandResult.Command is not CliVerb verb)
        {
            WriteHelp(context.Stderr, line, context.ConsoleStyle);
            return ExitUsageError;
        }

        NoteRenamedFlags(line, context);
        return verb.Run(line, context);
    }

    /// <summary>
    /// Each renamed flag and the one that replaced it. A renamed flag keeps working through 1.x, saying its new name once on standard
    /// error, so a script written against it keeps running while its author learns the new one.
    /// </summary>
    private static readonly (Option Former, Option Now)[] _renamedFlags =
    [
        (CliOptions.FormerProfile, CliOptions.Stage),
        (ProjectListCommand.FormerProfiles, ProjectListCommand.StagesOnly),
        (ShareCommand.FormerPrint, ShareCommand.Reveal),
        (ProjectExportCommand.FormerDotenv, ProjectExportCommand.Reveal),
        (ProjectExportCommand.FormerForce, CliOptions.Yes),
    ];

    /// <summary>Says on standard error, once each, which renamed flags the line used and what they are called now, in the spelling used.</summary>
    private static void NoteRenamedFlags(ParseResult line, CliContext context)
    {
        foreach (var (former, now) in _renamedFlags)
        {
            if (line.GetResult(former) is OptionResult { Implicit: false, IdentifierToken.Value: var used })
            {
                var replacement = used == former.Name ? now.Name : now.Aliases.FirstOrDefault() ?? now.Name;
                context.Stderr.WriteLine($"{Syntax.Path(line)}: {used} is now {replacement}");
            }
        }
    }

    /// <summary>
    /// How to give an operand that the parser reads as an unknown option, such as a share id, which is random base64url
    /// and can start with <c>--</c>; a verb whose tail follows <c>--</c> reads it differently, so it gets none.
    /// </summary>
    private static string OperandHint(ParseResult line, string problem) =>
        problem.StartsWith("unknown option '", StringComparison.Ordinal) && line.CommandResult.Command is Verb { Tail: null, Arguments.Count: > 0 }
            ? "; to give an argument that starts with --, put it last, after --"
            : string.Empty;

    /// <summary>Parses a whole command line, its verb first, without running anything.</summary>
    internal static ParseResult Parse(string[] args) => _root.Parse(args, Syntax.Parsing);

    /// <summary>A verb's help: its name amber and its headings grey on a terminal, plain anywhere else.</summary>
    internal static void WriteHelp(TextWriter writer, ParseResult line, IConsoleStyle style) =>
        Syntax.WriteHelp(writer, line, text => style.Paint(writer, Tone.Accent, text), text => style.Paint(writer, Tone.Muted, text));

    /// <summary>The verbs, grouped as a person looks for them, in the order they are printed.</summary>
    /// <remarks>
    /// <c>keypaste mcp</c>, the bridge, is none of them: an AI tool starts it, <see cref="Program.StartsBridge"/> sends it
    /// there before this class is reached, <c>keypaste mcp --help</c> explains it, and <c>setup</c>'s help names it.
    /// <c>update</c> and <c>uninstall</c> are none of them either: the help names them beneath the flags, beside <c>version</c>.
    /// </remarks>
    private static readonly (string Heading, Command[] Verbs)[] _groups =
    [
        ("ITEMS",
        [
            GetCommand.Command, ShowCommand.Command, SetCommand.Command, RemoveCommand.Command, ListCommand.Command,
            GenerateCommand.Command, ShareCommand.Command,
        ]),
        ("PROJECTS", [RunCommand.Command, ProjectCommand.Command, HookCommand.Command, HookCommand.Stage]),
        ("AGENTS",
        [
            SetupCommand.Command, AgentsCommand.Command, DoctorCommand.Command, LogCommand.Command,
        ]),
        ("VAULT",
        [
            ImportCommand.Command, AccountCommand.Command, BrowserCommand.Command, LockCommand.Command, InitCommand.Command,
            UseCommand.Command, AccessCommand.Command,
        ]),
    ];

    private static readonly Command _root = Root();

    private static Command Root()
    {
        var root = new Command("keypaste") { Syntax.Help };

        foreach (var verb in _groups.SelectMany(group => group.Verbs))
        {
            root.Subcommands.Add(verb);
        }

        // Listed beside version rather than in a group, as none of them acts on what the groups hold.
        root.Subcommands.Add(UpdateCommand.Command);
        root.Subcommands.Add(UninstallCommand.Command);

        return root;
    }

    /// <summary>The top-level help: verbs amber and headings grey on a terminal, plain anywhere else.</summary>
    internal static void WriteUsage(TextWriter writer, IConsoleStyle style)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(style);

        var column = _groups.SelectMany(group => group.Verbs).Max(verb => verb.Name.Length) + 2;
        string Muted(string text) => style.Paint(writer, Tone.Muted, text);

        writer.WriteLine($"keypaste {CoreInfo.Version}{Muted($" {style.Glyph(writer, Mark.Dot)} a simple, local password manager on your KeePass file")}");
        writer.WriteLine();
        writer.WriteLine(Muted("USAGE"));
        writer.WriteLine("  keypaste <command> [flags]");

        foreach (var (heading, verbs) in _groups)
        {
            writer.WriteLine();
            writer.WriteLine(Muted(heading));

            foreach (var verb in verbs)
            {
                var summary = (verb.Description ?? "").Split('\n')[0];
                writer.WriteLine($"  {style.Paint(writer, Tone.Accent, verb.Name)}{new string(' ', column - verb.Name.Length)}{summary}");
            }
        }

        writer.WriteLine();
        writer.WriteLine(Muted("FLAGS"));
        writer.WriteLine($"  --vault <path>    which vault to use, or set {VaultLocator.EnvironmentVariable}");
        writer.WriteLine($"  --keyfile <path>  the key file it needs too, or set {VaultLocator.KeyfileEnvironmentVariable}");
        writer.WriteLine("  --json            machine-readable output from every command a script reads");
        writer.WriteLine("  -h, --help        help for any command");
        writer.WriteLine();
        writer.WriteLine("  version prints the version, and update says how to update this copy.");
        writer.WriteLine("  uninstall removes what keypaste added to this computer.");
        writer.WriteLine();
        writer.WriteLine(Muted("EXIT CODES"));
        writer.WriteLine("  0 ok  1 usage  2 error  3 not found  4 wrong password  5 audit log tampered");
        writer.WriteLine("  6 every AI tool refused (setup)  7 something to fix (doctor)");
        writer.WriteLine("  8 refused: you or a rule you set said no");
        writer.WriteLine("  126 run's command cannot run  127 run's command was not found  130 Ctrl+C");
        writer.WriteLine("  once a `run` command starts, its exit code is keypaste's own.");
        writer.WriteLine();
        writer.WriteLine("passwords are never echoed. Press Escape at a prompt to cancel.");
    }
}
