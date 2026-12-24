using System.Globalization;
using System.Text;
using Keypaste.Cli.Clipboard;
using Keypaste.Cli.Prompting;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Import;
using Keypaste.Core.Install;
using Keypaste.Core.Launch;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Core.Updates;
using Microsoft.Win32;

namespace Keypaste.Cli.Tests;

/// <summary>
/// Runs the CLI in-process against fakes: no real console, clipboard, environment, or waiting.
/// </summary>
internal sealed class CliHarness : IDisposable
{
    /// <summary>What a verb asks first when it opens a vault, written out here so the wording stays pinned.</summary>
    internal const string MasterPasswordPrompt = "› Master password: ";

    internal CliHarness()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("keypaste-cli-tests-").FullName;
        VaultPath = Path.Combine(Directory, "vault.kdbx");

        // A verb that claims the vault writes under keypaste's home, which must never be the real one.
        Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(Directory, ".keypaste");

        // The profile setup reads AI tools' files under, so it is this directory, whose .keypaste is the default home.
        Environment["HOME"] = Directory;
        Environment["USERPROFILE"] = Directory;
        Environment["APPDATA"] = Directory;
    }

    internal string Directory { get; }

    /// <summary>Holds the vault as the app with it open does, listening nowhere.</summary>
    internal VaultClaim HoldAsTheApp()
    {
        Xunit.Assert.True(VaultClaim.TryAcquire(KeypasteHome.Resolve(Environment[KeypasteHome.EnvironmentVariable]), VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);
        return claim;
    }

    internal string VaultPath { get; }

    /// <summary>The key under <c>HKCU</c> that <c>browser</c> writes under on Windows, this harness's own and removed with it.</summary>
    internal string HostRegistryRoot { get; } = $@"Software\keypaste-tests\{Guid.NewGuid():n}";

    internal StringWriter Stdout { get; } = new(CultureInfo.InvariantCulture);

    internal StringWriter Stderr { get; } = new(CultureInfo.InvariantCulture);

    internal FakeSecretPrompt Prompt { get; } = new();

    /// <summary>What reads input instead of <see cref="Prompt"/>, for a test that pipes bytes through the real one.</summary>
    internal ISecretPrompt? Input { get; set; }

    internal FakeClipboard Clipboard { get; } = new();

    internal FakeClearStrategy ClearStrategy { get; } = new();

    internal Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

    internal string Out => Stdout.ToString();

    internal string Err => Stderr.ToString();

    internal FakeProcessLauncher ProcessLauncher { get; } = new();

    internal FakeProcessRunner ProcessRunner { get; } = new();

    /// <summary>What runs programs instead, for a test that watches one run.</summary>
    internal IProcessRunner? Runner { get; set; }

    internal FakeConsoleStyle ConsoleStyle { get; } = new();

    internal FakeClock Clock { get; } = new();

    /// <summary>The directory commands run in, where the nearest <c>.env.keypaste</c> is looked for.</summary>
    internal string WorkingDirectory { get; set; } = System.Environment.CurrentDirectory;

    /// <summary>The running keypaste that <c>setup</c> registers; by default one in <see cref="Directory"/>.</summary>
    internal string? ProcessPath { get; set; }

    /// <summary>The AppImage <c>setup</c> runs from; by default none.</summary>
    internal McpAppImage? AppImage { get; set; }

    /// <summary>The terminal link <c>uninstall</c> removes; none unless a test names one, so no test reaches the real one.</summary>
    internal ICliLink? TerminalLink { get; set; }

    /// <summary>What <c>uninstall</c> removes keypaste itself with; none unless a test names one, so no test removes a program.</summary>
    internal AppRemoval? AppRemoval { get; set; }

    /// <summary>The login entry <c>uninstall</c> removes; none unless a test names one, so no test reaches the real one.</summary>
    internal ILoginItem? LoginItem { get; set; }

    /// <summary>The handler for <c>keypaste:</c> links <c>uninstall</c> removes; none unless a test names one, so no test reaches the real one.</summary>
    internal XdgLinkHandler? LinkHandler { get; set; }

    /// <summary>The applications menu's entry <c>uninstall</c> removes; none unless a test names one, so no test reaches the real one.</summary>
    internal XdgMenuEntry? MenuEntry { get; set; }

    /// <summary>keypaste's Windows Hello key <c>uninstall</c> deletes; none unless a test names one, so no test reaches Windows Hello.</summary>
    internal IWindowsHelloKey? WindowsHelloKey { get; set; }

    /// <summary>The Touch ID keys <c>uninstall</c> deletes; none unless a test names them, so no test reaches the keychain.</summary>
    internal ITouchIdKeys? TouchIdKeys { get; set; }

    /// <summary>Whether stdout is to be taken for a terminal; by default it is redirected.</summary>
    internal bool StdoutIsTerminal { get; set; }

    /// <summary>Whether the verb is told stderr reaches a terminal.</summary>
    internal bool StderrIsTerminal { get; set; }

    /// <summary>The readers <c>import</c> asks about a file that is not a KeePass database; by default the shipped ones.</summary>
    internal IReadOnlyList<IExportReader> ExportReaders { get; set; } = ExportImport.Readers;

    /// <summary>How the copy under test was installed, which <c>update</c> and <c>uninstall</c> name.</summary>
    internal InstallRoute Route { get; set; } = new(InstalledBy.Archive, null, null);

    /// <summary>The running version <c>update</c> reports; the build's own unless a test gives one.</summary>
    internal string RunningVersion { get; set; } = CoreInfo.Version;

    /// <summary>The feed <c>update</c> reads; none answers unless a test serves one, so no test reaches dl.keypaste.com.</summary>
    internal UpdateFeed? LatestRelease { get; set; }

    /// <summary>The desktop app installed beside the command under test, which a terminal's request may start; none, as a command installed alone, unless a test gives one.</summary>
    internal IAppStarter? App { get; set; }

    internal int Run(params string[] args) => CliApp.Run(args, NewContext());

    /// <summary>The context <see cref="Run"/> uses, for tests that call below the verb layer.</summary>
    /// <param name="stderr">Where its errors go instead of <see cref="Stderr"/>, for a verb a test runs on another thread.</param>
    /// <param name="shareTransport">What carries <c>share</c>'s requests, for a test that serves them itself.</param>
    internal CliContext NewContext(TextWriter? stderr = null, HttpMessageHandler? shareTransport = null) => new()
    {
        Stdout = Stdout,
        Stderr = stderr ?? Stderr,
        KeyDerivation = CheapKeyDerivation.Policy,
        Prompt = Input ?? Prompt,
        Clipboard = Clipboard,
        ClipboardClear = ClearStrategy,
        Environment = new FakeEnvironment(Environment),
        ProcessLauncher = ProcessLauncher,
        ProcessRunner = Runner ?? ProcessRunner,
        ConsoleStyle = ConsoleStyle,
        Clock = Clock,
        WorkingDirectory = WorkingDirectory,
        ProcessPath = ProcessPath ?? Path.Combine(Directory, CliProgram.ExecutableName),
        AppImage = () => AppImage,
        AppRemoval = _ => AppRemoval,
        TerminalLink = () => TerminalLink,
        LoginItem = () => LoginItem,
        LinkHandler = () => LinkHandler,
        MenuEntry = () => MenuEntry,
        WindowsHelloKey = () => WindowsHelloKey,
        TouchIdKeys = () => TouchIdKeys,
        ClosedApp = home => App is { } app ? new ClosedApp(app, home, TimeProvider.System) : null,
        StdoutIsTerminal = StdoutIsTerminal,
        StderrIsTerminal = StderrIsTerminal,
        ExportReaders = ExportReaders,
        ShareTransport = shareTransport,
        HostRegistryRoot = HostRegistryRoot,
        InstallRoute = () => Route,
        RunningVersion = RunningVersion,
        AskLatestRelease = (_, _, _) => Task.FromResult(LatestRelease),
        OnInterrupt = interrupted =>
        {
            Interrupt = interrupted;
            return new CancellationTokenSource();
        },
    };

    /// <summary>Presses Ctrl+C for the verb that trapped it last, or null before one has.</summary>
    internal Action? Interrupt { get; private set; }

    /// <summary>Creates a vault with one entry per supplied spec, via the CLI itself.</summary>
    /// <remarks>
    /// Every step is checked. A seeding failure that goes unnoticed here surfaces much later as an
    /// unrelated assertion — "expected 0, got 3" in a test about clipboard timeouts — and sends
    /// whoever reads it looking in entirely the wrong place.
    /// </remarks>
    internal void SeedVault(string masterPassword, params (string Path, string Password)[] entries)
    {
        Prompt.Interactive = false;
        Prompt.Enqueue(masterPassword, masterPassword);
        Check(Run("init", VaultPath) == ExitCode.Success, "SeedVault: init failed");

        foreach (var (path, password) in entries)
        {
            Prompt.Enqueue(masterPassword, password);
            Check(Run("set", path, "--vault", VaultPath) == ExitCode.Success, $"SeedVault: set {path} failed");
        }

        ResetOutput();
    }

    /// <summary>Forgets what was written to stdout and stderr, for a test that runs several lines on one harness.</summary>
    internal void ResetOutput()
    {
        Stdout.GetStringBuilder().Clear();
        Stderr.GetStringBuilder().Clear();
    }

    /// <summary>Asserts an exit code, quoting stderr when it does not match.</summary>
    /// <remarks>
    /// <c>Assert.Equal(0, exit)</c> reports "expected 0, actual 2" and nothing else, while the one
    /// line explaining why sits unread in <see cref="Err"/>.
    /// </remarks>
    internal void AssertExit(int expected, int actual) =>
        Check(expected == actual, $"expected exit {expected}, got {actual}");

    private void Check(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException(
                $"{what}.{System.Environment.NewLine}stderr:{System.Environment.NewLine}{Err}");
        }
    }

    public void Dispose()
    {
        Stdout.Dispose();
        Stderr.Dispose();

        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(HostRegistryRoot, throwOnMissingSubKey: false);
        }

        System.IO.Directory.Delete(Directory, recursive: true);
    }
}

/// <summary>A scripted prompt. Records what it was asked and hands back queued answers.</summary>
internal sealed class FakeSecretPrompt : ISecretPrompt
{
    private readonly Queue<string> _answers = new();

    public bool IsInteractive { get; set; }

    internal bool Interactive { get => IsInteractive; set => IsInteractive = value; }

    /// <summary>The end of the prompt at which several lines are pasted, or null for none.</summary>
    internal string? PastesLinesAt { get; set; }

    /// <summary>Every prompt string the CLI passed in, in order.</summary>
    internal List<string> PromptsSeen { get; } = [];

    /// <summary>Buffers handed out, kept so a test can assert they were zeroed afterwards.</summary>
    internal List<SecretBuffer> IssuedSecrets { get; } = [];

    /// <summary>Prompt strings for which <see cref="ReadSecret"/> — not ReadLine — was used.</summary>
    internal List<string> SecretPrompts { get; } = [];

    /// <summary>
    /// Runs before each answer is handed back, with the prompt that asked for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The only seam that lands <em>inside</em> a running command. A command's prompts for entry
    /// fields happen between <c>Vault.Open</c> and <c>vault.Save</c>, so this is where a test can be
    /// a second writer — which is the whole scenario <c>VaultChangedOnDiskException</c> exists for
    /// and is otherwise unreachable from a CLI whose commands open and save within milliseconds.
    /// </para>
    /// <para>
    /// It fires from <see cref="ReadLine"/> as well as <see cref="ReadSecret"/>, because the
    /// confirmations are where a person is standing still: <c>env pull</c> asks whether to import
    /// and then whether to delete the file it read, and the seconds spent answering either one are
    /// seconds in which that file can be edited. This is a prompt seam and not
    /// a filesystem one — <c>File.Delete</c> is still the real thing, which is the half of the delete-source rule
    /// that matters.
    /// </para>
    /// </remarks>
    internal Action<string>? OnPrompt { get; set; }

    internal void Enqueue(params string[] answers)
    {
        foreach (var answer in answers)
        {
            _answers.Enqueue(answer);
        }
    }

    public SecretBuffer? ReadSecretUntilWithdrawn(string prompt, CancellationToken cancellationToken) => ReadSecret(prompt);

    public SecretBuffer? ReadNewSecret(string prompt, out SecretProblem problem)
    {
        var read = ReadSecret(prompt);
        problem = PastesLinesAt is { } at && prompt.EndsWith(at, StringComparison.Ordinal) ? SecretProblem.SeveralLines : SecretProblem.None;

        if (problem == SecretProblem.None)
        {
            return read;
        }

        read?.Dispose();
        return null;
    }

    public SecretBuffer? ReadSecret(string prompt)
    {
        PromptsSeen.Add(prompt);
        SecretPrompts.Add(prompt);
        OnPrompt?.Invoke(prompt);

        if (_answers.Count == 0)
        {
            return null;
        }

        var buffer = new SecretBuffer();
        buffer.Append(_answers.Dequeue());
        IssuedSecrets.Add(buffer);
        return buffer;
    }

    /// <summary>Drops what a run refused before it read, since each run of the command has an input of its own.</summary>
    internal void Forget() => _answers.Clear();

    public bool HoldsMore() => _answers.Count > 0;

    public string? ReadLine(string prompt)
    {
        PromptsSeen.Add(prompt);
        OnPrompt?.Invoke(prompt);

        return _answers.Count == 0 ? null : _answers.Dequeue();
    }
}

/// <summary>An in-memory clipboard that knows whose copy it holds and counts what happened to it.</summary>
internal sealed class FakeClipboard : IClipboard
{
    private bool _ours;

    internal string? Content { get; private set; }

    internal int SetCount { get; private set; }

    internal int ClearCount { get; private set; }

    /// <summary>Whether the last copy was made to be cleared, or null before one.</summary>
    internal bool? ClearedLater { get; private set; }

    /// <summary>Forced failure mode, for the headless and missing-tool paths.</summary>
    internal ClipboardStatus SetStatus { get; set; } = ClipboardStatus.Ok;

    /// <summary>Whether the system refuses to say whose copy the clipboard holds.</summary>
    internal bool CannotSay { get; set; }

    /// <summary>How many of the next clears the system refuses, as while another program holds the clipboard.</summary>
    internal int RefusedClears { get; set; }

    /// <summary>Runs as the system refuses a clear, so a test can copy something between two tries.</summary>
    internal Action? OnRefusedClear { get; set; }

    public ClipboardStatus TrySet(string text, bool clearedLater, out string error)
    {
        error = SetStatus == ClipboardStatus.Ok ? string.Empty : "no clipboard tool found";
        if (SetStatus != ClipboardStatus.Ok)
        {
            return SetStatus;
        }

        (Content, _ours, ClearedLater) = (text, true, clearedLater);
        SetCount++;
        return ClipboardStatus.Ok;
    }

    public bool? IsStillOurs() => CannotSay ? null : _ours;

    public ClipboardStatus TryClear(out string error)
    {
        if (RefusedClears > 0)
        {
            RefusedClears--;
            OnRefusedClear?.Invoke();
            error = "another program is holding the clipboard";
            return ClipboardStatus.Failed;
        }

        error = string.Empty;
        (Content, _ours) = (null, false);
        ClearCount++;
        return ClipboardStatus.Ok;
    }

    /// <summary>Simulates the user copying something else.</summary>
    internal void ReplaceExternally(string text) => (Content, _ours) = (text, false);
}

/// <summary>Records the clear request and performs it immediately, so no test waits.</summary>
internal sealed class FakeClearStrategy : IClipboardClearStrategy
{
    internal TimeSpan? RequestedDelay { get; private set; }

    internal bool Cleared { get; private set; }

    /// <summary>Runs during the simulated wait, so a test can change the clipboard underneath.</summary>
    internal Action? DuringWait { get; set; }

    public string? ClearAfter(IClipboard clipboard, TimeSpan delay, TextWriter status)
    {
        RequestedDelay = delay;
        DuringWait?.Invoke();

        // Decides by ClipboardClear.Should, as BlockingClearStrategy does, so command-level tests see its behaviour without a clock.
        if (!Core.Clipboard.ClipboardClear.Should(clipboard.IsStillOurs()))
        {
            status.WriteLine("Clipboard changed since the copy; leaving it alone.");
            return null;
        }

        if (clipboard.TryClear(out var error) != ClipboardStatus.Ok)
        {
            return error;
        }

        Cleared = true;
        status.WriteLine("Clipboard cleared.");
        return null;
    }
}

/// <summary>Records what was shouted, and writes it plainly.</summary>
/// <remarks>
/// Plain on purpose. Every assertion in this suite looks for substrings in
/// <see cref="CliHarness.Err"/>, and a fake that emitted real escape sequences would break them all
/// while proving nothing — whether the escapes are correct is
/// <c>ConsoleStyleTests</c>'s job, against the real implementation.
/// </remarks>
internal sealed class FakeConsoleStyle : IConsoleStyle
{
    /// <summary>Every line passed to <see cref="Alarm"/>, in order.</summary>
    internal List<string> Alarms { get; } = [];

    /// <summary>The tone of each line in <see cref="Alarms"/>, in order.</summary>
    internal List<Tone> AlarmTones { get; } = [];

    /// <summary>Whether stderr is to be taken for an interactive terminal.</summary>
    internal bool Terminal { get; set; }

    public bool IsTerminal(TextWriter writer) => Terminal;

    public void Alarm(TextWriter writer, string text, Tone tone = Tone.Danger)
    {
        Alarms.Add(text);
        AlarmTones.Add(tone);
        writer.WriteLine(text);
    }
}

/// <summary>A clock a test can move, for the commands that take a relative span.</summary>
internal sealed class FakeClock : TimeProvider
{
    /// <summary>What time it is. Fixed by default, so a filter's boundary is assertable.</summary>
    internal DateTimeOffset Now { get; set; } = new(2026, 7, 26, 15, 0, 0, TimeSpan.Zero);

    /// <summary>The time zone of the computer this clock is on: the runner's, unless a test names one.</summary>
    internal TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <summary>The clock whose timers fire only as a test moves it, or null for real ones.</summary>
    internal TimeProvider? Timers { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        Timers?.CreateTimer(callback, state, dueTime, period) ?? base.CreateTimer(callback, state, dueTime, period);
}

internal sealed class FakeEnvironment(Dictionary<string, string> values) : IEnvironmentProbe
{
    public string? Get(string name) => values.TryGetValue(name, out var value) ? value : null;

    public IReadOnlyDictionary<string, string> All() => new Dictionary<string, string>(values, EnvironmentMerge.Comparer);
}

/// <summary>
/// Records what would have been started, and hands back whatever the test wants to happen.
/// </summary>
/// <remarks>
/// It writes nothing at all, so anything appearing in the harness's output came from keypaste
/// itself — which is what makes the hygiene sweep over <c>run</c> mean something.
/// </remarks>
internal sealed class FakeProcessLauncher : IProcessLauncher
{
    /// <summary>Every child that was started, in order.</summary>
    internal List<ChildStart> Started { get; } = [];

    /// <summary>What <see cref="Run"/> reports back.</summary>
    internal ChildResult Result { get; set; } = new(ChildOutcome.Exited, 0, string.Empty);

    /// <summary>Runs at the moment the child would start, for assertions about ordering.</summary>
    internal Action? OnRun { get; set; }

    /// <summary>The environment the last child would have been given.</summary>
    /// <remarks>
    /// Throws rather than returning an empty dictionary when no child was started. The empty
    /// version turned "the run failed before reaching the launcher" into
    /// <c>KeyNotFoundException: 'UNRELATED' was not present</c>, which reads like a merge bug and
    /// is not one.
    /// </remarks>
    internal IReadOnlyDictionary<string, string> Environment => Started.Count == 0
        ? throw new InvalidOperationException("no child was ever started; the run failed before that")
        : Started[^1].Environment;

    public ChildResult Run(ChildStart start)
    {
        Started.Add(start);
        OnRun?.Invoke();
        return Result;
    }
}

/// <summary>
/// Stands in for the external tools <c>setup</c> calls, and records every call.
/// </summary>
/// <remarks>
/// The point of this fake is that no test ever runs a real <c>claude</c> or <c>codex</c>, so no
/// test can reach the developer's own client configuration. That is not a tidiness concern: a
/// suite that wired keypaste into the machine running it would be discovered by someone wondering
/// why their editor had grown an MCP server.
/// </remarks>
internal sealed class FakeProcessRunner : IProcessRunner
{
    /// <summary>The programs this machine is pretending to have, by the path setup found them at.</summary>
    internal HashSet<string> Installed { get; } = new(StringComparer.Ordinal);

    /// <summary>Programs that exist but fail every call, with this on stderr.</summary>
    internal Dictionary<string, string> Refuses { get; } = new(StringComparer.Ordinal);

    /// <summary>What a program prints on stdout for every call it answers, such as the version a keypaste's <c>--version</c> prints.</summary>
    internal Dictionary<string, string> Says { get; } = new(StringComparer.Ordinal);

    /// <summary>Every invocation, in order, as <c>executable arg arg</c>.</summary>
    internal List<string> Calls { get; } = [];

    /// <inheritdoc/>
    public ProcessResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        string? stdin,
        Encoding stdinEncoding,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        Calls.Add(arguments.Count == 0 ? fileName : fileName + " " + string.Join(' ', arguments));

        if (!Installed.Contains(fileName))
        {
            return new ProcessResult(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
        }

        return Refuses.TryGetValue(fileName, out var complaint)
            ? new ProcessResult(ToolFound: true, ExitCode: 1, string.Empty, complaint)
            : new ProcessResult(ToolFound: true, ExitCode: 0, Says.GetValueOrDefault(fileName, string.Empty), string.Empty);
    }

    /// <summary>The calls that were not the "are you installed" probe.</summary>
    internal IReadOnlyList<string> RealCalls =>
        [.. Calls.Where(call => !call.EndsWith(" --version", StringComparison.Ordinal))];
}
