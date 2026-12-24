using System.Runtime.InteropServices;
using Keypaste.Cli.Clipboard;
using Keypaste.Cli.Execution;
using Keypaste.Cli.Prompting;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Import;
using Keypaste.Core.Install;
using Keypaste.Core.Launch;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Online;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Keypaste.Core.Updates;

namespace Keypaste.Cli;

/// <summary>
/// Everything a command needs from the outside world.
/// </summary>
/// <remarks>
/// Every field is a seam so the whole CLI runs in-process in tests: no real console, no real
/// clipboard, no real environment variables, and no test that waits out the clipboard clear.
/// </remarks>
internal sealed class CliContext
{
    /// <summary>Data output. Nothing but data ever goes here.</summary>
    internal required TextWriter Stdout { get; init; }

    /// <summary>Prompts, diagnostics, and errors.</summary>
    internal required TextWriter Stderr { get; init; }

    /// <summary>Reads passwords and other input.</summary>
    internal required ISecretPrompt Prompt { get; init; }

    /// <summary>The system clipboard.</summary>
    internal required IClipboard Clipboard { get; init; }

    /// <summary>How the clipboard is cleared after a copy.</summary>
    internal required IClipboardClearStrategy ClipboardClear { get; init; }

    /// <summary>Waits, then clears the last copy off <see cref="Clipboard"/>.</summary>
    /// <returns><see cref="ExitCode.InternalError"/> when the copy may still be there, which stderr then says.</returns>
    internal int ClearCopyAfter(string verb, TimeSpan delay)
    {
        if (ClipboardClear.ClearAfter(Clipboard, delay, Stderr) is not { } failure)
        {
            return ExitCode.Success;
        }

        Refuse($"keypaste {verb}: could not clear the clipboard: {failure}. The copy may still be on it; copy something else to replace it.");
        return ExitCode.InternalError;
    }

    /// <summary>Environment variable access.</summary>
    internal required IEnvironmentProbe Environment { get; init; }

    /// <summary>How <c>run</c> starts, supervises and reaps a child process.</summary>
    internal required IProcessLauncher ProcessLauncher { get; init; }

    /// <summary>
    /// Runs a short-lived external tool and captures what it said.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="ProcessLauncher"/>, which exists to hand a child a set of secrets
    /// and then supervise it. This one runs a tool that is not ours, waits, and reads the result —
    /// and its <c>ToolFound</c> is how <c>setup</c> tells "this client is not installed" from
    /// "this client failed", which are answered very differently.
    /// </remarks>
    internal required IProcessRunner ProcessRunner { get; init; }

    /// <summary>How output is coloured and marked on a terminal, and left plain everywhere else.</summary>
    internal required IConsoleStyle ConsoleStyle { get; init; }

    /// <summary>Writes a refusal or error to stderr in the danger tone, what to do after it muted.</summary>
    internal void Refuse(string line) => Stderr.WriteLine(ConsoleStyle.Refusal(Stderr, line));

    /// <summary>Whether stdout reaches a terminal rather than a pipe or a file, whether or not it is coloured.</summary>
    internal bool StdoutIsTerminal { get; init; }

    /// <summary>Whether stderr reaches a terminal, which the shell hook needs to show what it waits for.</summary>
    internal bool StderrIsTerminal { get; init; }

    /// <summary>What vaults are created with and called weak against: <see cref="KeyDerivationPolicy.Production"/> outside tests.</summary>
    internal required KeyDerivationPolicy KeyDerivation { get; init; }

    /// <summary>What time it is, for the commands that take a relative span.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The directory the command was started in, where the nearest <c>.env.keypaste</c> is looked for.</summary>
    internal string WorkingDirectory { get; init; } = System.Environment.CurrentDirectory;

    /// <summary>The running <c>keypaste</c>, which <c>setup</c> registers as the bridge.</summary>
    internal string? ProcessPath { get; init; } = System.Environment.ProcessPath;

    /// <summary>The AppImage this <c>keypaste</c> runs from, whose link <c>setup</c> registers instead; null outside one.</summary>
    internal Func<McpAppImage?> AppImage { get; init; } = () => null;

    /// <summary>The key under <c>HKCU</c> under which <c>browser</c> reads and writes the browsers' keys on Windows, which a test moves to its own.</summary>
    internal string HostRegistryRoot { get; init; } = HostPlaces.DefaultRegistryRoot;

    /// <summary>The link a terminal finds <c>keypaste</c> through, or null where keypaste writes none; none unless the real program's context names it.</summary>
    internal Func<ICliLink?> TerminalLink { get; init; } = () => null;

    /// <summary>The entry that starts the app at login, or null where there is no per-user mechanism; none unless the real program's context names it.</summary>
    internal Func<ILoginItem?> LoginItem { get; init; } = () => null;

    /// <summary>The handler for <c>keypaste:</c> links on Linux, or null elsewhere; none unless the real program's context names it.</summary>
    internal Func<XdgLinkHandler?> LinkHandler { get; init; } = () => null;

    /// <summary>The applications menu's entry a bare AppImage wrote on Linux, or null elsewhere; none unless the real program's context names it.</summary>
    internal Func<XdgMenuEntry?> MenuEntry { get; init; } = () => null;

    /// <summary>keypaste's Windows Hello key, reached through the app installed beside this <c>keypaste</c> on Windows; none unless the real program's context names it.</summary>
    internal Func<IWindowsHelloKey?> WindowsHelloKey { get; init; } = () => null;

    /// <summary>The Touch ID keys a crash left, reached through the app this <c>keypaste</c> is inside on a Mac; none unless the real program's context names them.</summary>
    internal Func<ITouchIdKeys?> TouchIdKeys { get; init; } = () => null;

    /// <summary>What starts the app installed with this <c>keypaste</c> for a terminal's request that finds keypaste closed, in a home; none unless the real program's context names it.</summary>
    internal Func<string, Core.Ownership.ClosedApp?> ClosedApp { get; init; } = _ => null;

    /// <summary>The readers <c>import</c> asks about a file that is not a KeePass database.</summary>
    internal IReadOnlyList<IExportReader> ExportReaders { get; init; } = ExportImport.Readers;

    /// <summary>What carries <c>share</c>'s and <c>account</c>'s requests in place of the internet; null outside a test.</summary>
#pragma warning disable RS0030 // The transport to keypaste's services, whose far end tests replace.
    internal HttpMessageHandler? ShareTransport { get; init; }

    /// <summary>A transport to keypaste's services, for the caller to dispose.</summary>
    internal HttpMessageHandler NewServiceTransport() => ShareTransport is { } given ? Internet.Over(given) : ShareClient.CreateTransport(Internet);
#pragma warning restore RS0030

    /// <summary>How this copy was installed, which <c>update</c> names; a test gives its own.</summary>
    internal Func<InstallRoute> InstallRoute { get; init; } = () => Core.Install.InstallRoute.ForThisProcess(KeypasteProgram.Cli);

    /// <summary>What removes keypaste itself, by how it was installed, or null when keypaste can't; none unless the real program's context names it, so no test removes a program.</summary>
    internal Func<InstallRoute, AppRemoval?> AppRemoval { get; init; } = _ => null;

    /// <summary>The running version <c>update</c> reports and compares; a test gives one it cannot read.</summary>
    internal string RunningVersion { get; init; } = CoreInfo.Version;

    /// <summary>The command's way to the internet, which Offline mode in this home's settings closes.</summary>
    internal InternetAccess Internet => InternetAccess.ForHome(Environment.Get(KeypasteHome.EnvironmentVariable));

    /// <summary>What <c>update</c> asks for the latest release; null for dl.keypaste.com's feed.</summary>
    internal Func<string, InternetAccess, CancellationToken, Task<UpdateFeed?>>? AskLatestRelease { get; init; }

    /// <summary>Runs the action on Ctrl+C in place of ending the process, until the returned registration is disposed; tests press it themselves.</summary>
    internal Func<Action, IDisposable> OnInterrupt { get; init; } = TrapInterrupt;

    private static IDisposable TrapInterrupt(Action interrupted)
    {
        try
        {
            return PosixSignalRegistration.Create(PosixSignal.SIGINT, signal =>
            {
                signal.Cancel = true;
                interrupted();
            });
        }
        catch (PlatformNotSupportedException)
        {
            // Without the trap, Ctrl+C ends the process as it always did.
            return new CancellationTokenSource();
        }
    }

    /// <summary>Builds the context the real program uses.</summary>
    /// <remarks>
    /// Prompts are wired to <paramref name="stderr"/>, not <paramref name="stdout"/>. That is the
    /// whole reason <c>keypaste get x --reveal | tr -d '\n'</c> is safe to write, and a test asserts
    /// this wiring rather than trusting the convention.
    /// </remarks>
    internal static CliContext CreateDefault(TextWriter stdout, TextWriter stderr)
    {
        var environment = new SystemEnvironmentProbe();
        var processRunner = new SystemProcessRunner();

        return new CliContext
        {
            Stdout = stdout,
            Stderr = stderr,
            Prompt = new ConsoleSecretPrompt(stderr),
            Clipboard = SystemClipboard.ForThisComputer(environment),
            ClipboardClear = new BlockingClearStrategy(TimeProvider.System),
            Environment = environment,
            ProcessLauncher = new SystemProcessLauncher(),
            ProcessRunner = processRunner,
            ConsoleStyle = new SystemConsoleStyle(environment, stdout, stderr),
            StdoutIsTerminal = !Console.IsOutputRedirected,
            StderrIsTerminal = !Console.IsErrorRedirected,
            AppImage = McpAppImage.ForThisProcess,
            TerminalLink = CliLinks.ForThisProcess,
            LoginItem = LoginItems.ForThisProcess,
            LinkHandler = XdgLinkHandler.ForThisProcess,
            MenuEntry = XdgMenuEntry.ForRemoval,
            WindowsHelloKey = () => WindowsHelloKeyThroughApp.ForThisProcess(processRunner),
            TouchIdKeys = () => TouchIdKeysThroughApp.ForThisProcess(processRunner),
            ClosedApp = Core.Ownership.ClosedApp.ForThisProcess,
            AppRemoval = route => Core.Removal.AppRemoval.ForThisProcess(route, KeypasteProgram.Cli),
            KeyDerivation = KeyDerivationPolicy.Production,
        };
    }
}
