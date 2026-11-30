using System.Runtime.Versioning;
using Keypaste.App.Session;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;

namespace Keypaste.App.ViewModels;

/// <summary>
/// One project's directory and command on this machine, and the Run and Open terminal that start
/// the platform's terminal there with the project's set.
/// </summary>
/// <remarks>
/// <para>
/// Every launch goes through <see cref="AppVaultSession.Environments"/>. A Run or an Open terminal pressed
/// here is the person's answer, since no other program can press a button in keypaste's window, so it
/// starts with no card and is recorded as <c>pressed</c>. A launch of a protected stage, which is
/// asked live, shows the card, which is the resolver's confirmation: it sees names, never values, and
/// the set is read again after the person answers. A lock while the card is up withdraws it, and a
/// lock before the resolver commits starts nothing.
/// </para>
/// <para>
/// The released set is held only for the call that starts the terminal. The mapping saved to
/// <c>projects.json</c> holds a directory and a command and nothing else.
/// </para>
/// <para>
/// On macOS the set never reaches Terminal: the run Terminal starts presents the launch pass the
/// press or the card earned to the app's launch endpoint, which answers whether or not agents can
/// reach the vault. On Windows and Linux the app's authority writes the same History line before the
/// terminal starts, and a Run whose line cannot be written starts nothing.
/// </para>
/// </remarks>
internal sealed partial class ProjectLaunchViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan _openerWait = TimeSpan.FromSeconds(10);

    private readonly AppVaultSession _session;
    private readonly string _project;
    private readonly IVaultFilePicker? _picker;
    private readonly ProjectLaunching _launching;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly CancellationTokenSource _withdrawn = new();

    private TaskCompletionSource<bool>? _answer;

    internal ProjectLaunchViewModel(
        AppVaultSession session,
        string project,
        IVaultFilePicker? picker,
        ProjectLaunching launching,
        Action<string?> report,
        Action<string?, ToastTone> announce)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(launching);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(announce);

        _session = session;
        _project = project;
        _picker = picker;
        _launching = launching;
        _report = report;
        _announce = announce;

        ChooseDirectoryCommand = new AsyncRelayCommand(ChooseDirectoryAsync, () => _picker is not null);
        RunProjectCommand = new AsyncRelayCommand(() => LaunchAsync(run: true), CanLaunch);
        RunOrSetUpCommand = new AsyncRelayCommand(RunOrSetUpAsync, () => IsSupported && !IsConfirming);
        OpenTerminalCommand = new AsyncRelayCommand(() => LaunchAsync(run: false), CanLaunch);
        ConfirmLaunchCommand = new RelayCommand(() => _answer?.TrySetResult(true), () => IsConfirming);
        CancelLaunchCommand = new RelayCommand(() => _answer?.TrySetResult(false), () => IsConfirming);

        if (ProjectMappings.TryLoad(MappingsPath, out var mappings)
            && _session.VaultPath is { } vault
            && ProjectMappings.Find(mappings, vault, project) is { } mapping)
        {
            Mapping = mapping;
            Directory = mapping.Directory;
            Command = mapping.Command ?? string.Empty;
        }
    }

    /// <summary>The directory the project runs in, as typed or chosen.</summary>
    [ObservableProperty]
    internal partial string Directory { get; set; } = string.Empty;

    /// <summary>The command, as a person would type it in that directory.</summary>
    [ObservableProperty]
    internal partial string Command { get; set; } = string.Empty;

    /// <summary>What leaving would lose: a directory or command that differs from the saved one, or null.</summary>
    internal string? UnsavedDraft =>
        Directory.Trim() == (Mapping?.Directory ?? string.Empty) && Command.Trim() == (Mapping?.Command ?? string.Empty)
            ? null
            : "this project's directory and command";

    /// <summary>The saved mapping Run and Open terminal use, or null until one is saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapped))]
    [NotifyCanExecuteChangedFor(nameof(RunProjectCommand), nameof(OpenTerminalCommand))]
    internal partial ProjectMapping? Mapping { get; private set; }

    internal bool IsMapped => Mapping is not null;

    /// <summary>The profile Run and Open terminal start with; the project card sets it.</summary>
    internal string Profile { get; set; } = EnvProfileNames.Default;

    /// <summary>Whether this platform has a terminal the app can open.</summary>
    internal bool IsSupported => _launching.Terminal.IsSupported;

    /// <summary>Why this copy of the app opens no terminal, or null when it opens one.</summary>
    internal string? UnsupportedReason => _launching.Terminal.UnsupportedReason;

    /// <summary>A launch waiting on the person's answer.</summary>
    internal bool IsConfirming => _answer is not null;

    /// <summary>What the card asks.</summary>
    [ObservableProperty]
    internal partial string ConfirmTitle { get; private set; } = string.Empty;

    /// <summary>Exactly what starts: the command for Run, the terminal for Open terminal.</summary>
    [ObservableProperty]
    internal partial string ConfirmStarts { get; private set; } = string.Empty;

    /// <summary>The directory it starts in.</summary>
    [ObservableProperty]
    internal partial string ConfirmDirectory { get; private set; } = string.Empty;

    /// <summary>The names of the variables it gets, never their values.</summary>
    [ObservableProperty]
    internal partial string ConfirmKeys { get; private set; } = string.Empty;

    /// <summary>The entries the values come from, each once.</summary>
    [ObservableProperty]
    internal partial string ConfirmSources { get; private set; } = string.Empty;

    /// <summary>How the last start went, for a test to find the child it started.</summary>
    internal ChildResult? LastStart { get; private set; }

    internal AsyncRelayCommand ChooseDirectoryCommand { get; }

    internal AsyncRelayCommand RunProjectCommand { get; }

    /// <summary>Run…: runs the saved command, or, with none saved yet, opens the form that saves one.</summary>
    internal AsyncRelayCommand RunOrSetUpCommand { get; }

    /// <summary>Whether the form for the directory and command is open.</summary>
    [ObservableProperty]
    internal partial bool IsSettingUp { get; private set; }

    internal AsyncRelayCommand OpenTerminalCommand { get; }

    internal RelayCommand ConfirmLaunchCommand { get; }

    internal RelayCommand CancelLaunchCommand { get; }

    private string MappingsPath => KeypasteHome.ProjectsPath(_session.Home);

    /// <summary>Withdraws a waiting confirmation, which starts nothing.</summary>
    public void Dispose()
    {
        _withdrawn.Cancel();
        _answer?.TrySetResult(false);
        _withdrawn.Dispose();
    }

    private bool CanLaunch() => IsMapped && IsSupported && !IsConfirming;

    private Task RunOrSetUpAsync()
    {
        if (IsMapped)
        {
            return LaunchAsync(run: true);
        }

        IsSettingUp = true;
        return Task.CompletedTask;
    }

    /// <summary>Opens the form for the directory and command.</summary>
    [RelayCommand]
    private void SetUp() => IsSettingUp = true;

    /// <summary>Closes the form, putting back what is saved.</summary>
    [RelayCommand]
    private void CancelSetUp()
    {
        Directory = Mapping?.Directory ?? string.Empty;
        Command = Mapping?.Command ?? string.Empty;
        IsSettingUp = false;
        _report(null);
    }

    private async Task ChooseDirectoryAsync()
    {
        if (_picker is not null && await _picker.PickFolderAsync().ConfigureAwait(true) is { } picked)
        {
            Directory = picked;
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (_session.VaultPath is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var directory = Directory.Trim();
        var command = Command.Trim();

        if (!ProjectMappings.IsUsable(directory, command, out var invalid))
        {
            _report(invalid);
            return;
        }

        if (!System.IO.Directory.Exists(directory))
        {
            _report($"There is no directory at {directory}. Choose one that exists.");
            return;
        }

        // A file that could not be read is left as it is rather than replaced by this one mapping.
        if (!ProjectMappings.TryLoad(MappingsPath, out var mappings))
        {
            _report($"{MappingsPath} could not be read, so it was left as it is. Fix or delete it, then save again.");
            return;
        }

        // The folder's stage and the rest of what it was saved with stay.
        var mapping = (ProjectMappings.Find(mappings, vault, _project) ?? new ProjectMapping(vault, _project, directory)) with { Directory = directory, Command = command };

        if (!ProjectMappings.Save(MappingsPath, ProjectMappings.Put(mappings, mapping)))
        {
            _report($"{MappingsPath} could not be written. Check that you can write to it, then save again.");
            return;
        }

        Mapping = mapping;
        Directory = directory;
        Command = command;
        IsSettingUp = false;
        _report(null);
        _announce("Saved. Run starts the command in a terminal there.", ToastTone.Success);
    }

    /// <summary>Resolves, asking first for a protected stage, and only on a released set starts the terminal.</summary>
    /// <param name="run">True to run the command, false for a prompt.</param>
    internal async Task LaunchAsync(bool run)
    {
        _report(null);

        if (Mapping is not { } mapping)
        {
            _report("Save a directory and a command first.");
            return;
        }

        await LaunchAsync(mapping, run, again: false).ConfigureAwait(true);
    }

    /// <summary>Runs once more a command a Run started, in its directory with its stage, as Run again in the Dock or tray menu does.</summary>
    /// <param name="last">The run, as Run started it.</param>
    /// <remarks>Nobody sees this screen's card, so a protected stage, whose run is asked live, starts nothing and says to run it from its project.</remarks>
    internal Task RunAgainAsync(ProjectRun last)
    {
        ArgumentNullException.ThrowIfNull(last);

        _report(null);
        Profile = last.Profile;
        return LaunchAsync(new ProjectMapping(last.Vault, last.Project, last.Directory, last.Command), run: true, again: true);
    }

    private async Task LaunchAsync(ProjectMapping mapping, bool run, bool again)
    {
        if (OperatingSystem.IsMacOS() && _launching.Terminal.Platform == TerminalPlatform.MacOS)
        {
            await OpenTerminalAsync(mapping, run, again).ConfigureAwait(true);
            return;
        }

        if (!_launching.Terminal.TryPlan(mapping.Directory, run ? mapping.Command : null, out var target, out var refusal))
        {
            _report($"Nothing was started: {refusal}. Correct that, then run it again.");
            return;
        }

        if (_launching.Authority is not { } authority)
        {
            _report("Nothing was started: a Run from the app writes a History line, and nothing in this app records one now. Lock and unlock the vault, then run it again.");
            return;
        }

        // A Run's line is written before it starts, so it is not confirmed while the log will not open (T-6).
        if (authority.AuditFailure is { } unopened)
        {
            _report(Shown($"Nothing was started: a Run from the app writes a History line, and {unopened.TrimEnd('.')}. Check that the audit log can be written, then run it again."));
            return;
        }

        // The line names the session the Run is started in, which must still be the live one once the set is read again.
        var lifetime = _session.Lifetime?.Id;
        string? unrecordable = null;
        var pressed = false;
        var unaskable = false;
        EnvResolved resolved;

        // A set its History line could not name is refused before anyone is asked, as on macOS.
        ValueTask<bool> ConfirmAsync(EnvPreview preview, CancellationToken token)
        {
            unrecordable = SessionAuthority.Unrecordable(preview);

            switch (unrecordable is null ? Asking(preview, again) : Ask.Refused)
            {
                case Ask.Pressed:
                    pressed = true;
                    return ValueTask.FromResult(true);
                case Ask.Card:
                    return AskAsync(preview, run ? mapping.Command ?? string.Empty : target!.FileName, target!.WorkingDirectory ?? string.Empty, run, token);
                default:
                    unaskable = unrecordable is null;
                    return ValueTask.FromResult(false);
            }
        }

        try
        {
            resolved = await _session.Environments
                .ResolveAsync(_project, Profile, keys: null, ConfirmAsync, _withdrawn.Token)
                .ConfigureAwait(true);
        }
        finally
        {
            EndConfirmation();
        }

        if (unrecordable is not null)
        {
            _report(Shown($"Nothing was started: {Source(resolved.Profile)}'s variables come from more items than one History line can name, and a Run from the app writes one. Copy the run command instead."));
            return;
        }

        if (unaskable)
        {
            _report(Protected(resolved.Profile));
            return;
        }

        if (resolved.Outcome != EnvOutcome.Resolved)
        {
            _report(Refused(resolved));
            return;
        }

        if (lifetime is null || !authority.RecordRun(resolved, lifetime, pressed, opensTerminal: !run))
        {
            _report("Nothing was started: its History line could not be written. Check that the audit log can be written, then run it again.");
            return;
        }

        var result = EnvLaunch.Start(resolved, target!, _launching.Parent(), _launching.Launcher);
        LastStart = result;

        if (result.Outcome == ChildOutcome.Started)
        {
            Remember(mapping, resolved, run);
            _announce(
                run ? $"Started {mapping.Command} in a terminal in {mapping.Directory}." : $"Opened a terminal in {mapping.Directory}.",
                ToastTone.Success);
        }
        else
        {
            _report($"Nothing was started: {result.Error}. Correct that, then run it again.");
        }
    }

    /// <summary>
    /// Hands Terminal the run the person pressed, or confirmed on its card: the window's <c>keypaste run --session</c>
    /// presents the launch pass this issues, and the owner releases the set to it unasked.
    /// </summary>
    /// <remarks>
    /// The set is resolved only so the pass names what the resolver read, and the card is the resolver's; it goes no
    /// further. Once the set is released the launch is the person's, whatever the screen does next, as on Windows and
    /// Linux; a lock ends the unlock holding the pass, so a request it leaves behind starts nothing.
    /// </remarks>
    [SupportedOSPlatform("macos")]
    private async Task OpenTerminalAsync(ProjectMapping mapping, bool run, bool again)
    {
        if (!_launching.Terminal.TryPlanThroughSession(mapping.Directory, run ? mapping.Command : null, _launching.Parent(), out var plan, out var refusal))
        {
            _report(Shown($"Nothing was started: {refusal}. Correct that, then run it again."));
            return;
        }

        if (_session.VaultPath is not { } vault || _session.Lifetime?.Id is not { } lifetime)
        {
            _report("The vault was locked, so nothing was started. Unlock it, then run it again.");
            return;
        }

        // The owner's rule reads the request and not the set, which the card has yet to show.
        if (TerminalLaunch.ClaimProblem(new LaunchClaim(_project, Profile, plan.Directory, plan.Arguments, new EnvPreview(_project, []))) is { } unhandable)
        {
            _report(Shown($"Nothing was started: {unhandable}. Copy the run command instead."));
            return;
        }

        if (_launching.Requests is not { } requests)
        {
            _report("Nothing was started: macOS named no private temporary folder to hand the run to Terminal through. Copy the run command instead.");
            return;
        }

        if (_launching.Authority is not { } authority || authority.LaunchFailure is not null)
        {
            _report(Unserved(_launching.Authority));
            return;
        }

        // The owner refuses a request it cannot record (T-6), so a Run is not started while the log will not open.
        if (authority.AuditFailure is { } unopened)
        {
            _report(Shown($"Nothing was started: a Run from the app writes a History line, and {unopened.TrimEnd('.')}. Check that the audit log can be written, then run it again."));
            return;
        }

        string? unrecordable = null;
        var pressed = false;
        var unaskable = false;
        EnvResolved resolved;

        // The owner refuses unasked a set its History line could not name, so nobody is asked about one.
        ValueTask<bool> ConfirmAsync(EnvPreview preview, CancellationToken token)
        {
            unrecordable = SessionAuthority.Unrecordable(preview);

            switch (unrecordable is null ? Asking(preview, again) : Ask.Refused)
            {
                case Ask.Pressed:
                    pressed = true;
                    return ValueTask.FromResult(true);
                case Ask.Card:
                    return AskAsync(preview, run ? mapping.Command ?? string.Empty : TerminalOpen.ShownName, plan.Directory, run, token);
                default:
                    unaskable = unrecordable is null;
                    return ValueTask.FromResult(false);
            }
        }

        try
        {
            resolved = await _session.Environments
                .ResolveAsync(_project, Profile, keys: null, ConfirmAsync, _withdrawn.Token)
                .ConfigureAwait(true);
        }
        finally
        {
            EndConfirmation();
        }

        if (unrecordable is not null)
        {
            _report(Shown($"Nothing was started: {Source(resolved.Profile)}'s variables come from more items than one History line can name, and a Run from the app writes one. Copy the run command instead."));
            return;
        }

        if (unaskable)
        {
            _report(Protected(resolved.Profile));
            return;
        }

        if (resolved.Outcome != EnvOutcome.Resolved)
        {
            _report(Refused(resolved));
            return;
        }

        if (!SessionAuthority.Sendable(resolved))
        {
            _report(Shown($"Nothing was started: {Source(resolved.Profile)}'s variables are too large for keypaste to hand to Terminal. Copy the run command instead."));
            return;
        }

        // The set read again after the press or the card, which the resolver held to the first read's environment, names, items and protection.
        var claim = new LaunchClaim(_project, resolved.Profile, plan.Directory, plan.Arguments, resolved.Preview) { Pressed = pressed, OpensTerminal = !run };

        if (authority.IssueLaunch(claim, lifetime) is not { } issued)
        {
            _report(Unserved(authority));
            return;
        }

        var request = new TerminalRequest(issued.Pass, _session.Home, vault, issued.Endpoint, Path.GetTempPath(), _project, resolved.Profile, plan.Directory, plan.Command);

        if (!requests.TryWrite(request, out var path, out refusal))
        {
            authority.WithdrawLaunch(issued.Pass);
            _report(Shown($"Nothing was started: {refusal}. Correct that, then run it again."));
            return;
        }

        var opened = await Task.Run(() => _launching.Opener(plan, _openerWait)).ConfigureAwait(true);

        if (!opened.Succeeded)
        {
            requests.Withdraw(path);
            authority.WithdrawLaunch(issued.Pass);
            _report(Shown($"Nothing was started: Terminal did not open: {OpenerFailure(plan.Opener, opened)}. Copy the run command instead."));
            return;
        }

        Remember(mapping, resolved, run);
        _announce(
            run ? $"Started {mapping.Command} in a terminal in {mapping.Directory}." : $"Opened a terminal in {mapping.Directory}.",
            ToastTone.Success);
    }

    /// <summary>How a launch of <paramref name="preview"/>'s set is answered: a Run or an Open terminal by its press, unless the set is protected and asked live, on the card, which Run again cannot show.</summary>
    private static Ask Asking(EnvPreview preview, bool again) =>
        !preview.RequiresLiveApproval ? Ask.Pressed
        : again ? Ask.Refused
        : Ask.Card;

    private enum Ask
    {
        Pressed,
        Card,
        Refused,
    }

    /// <summary>Tells Run again what a Run started, on the stage the set was read from, and whether that set is asked live.</summary>
    private void Remember(ProjectMapping mapping, EnvResolved resolved, bool run)
    {
        if (run)
        {
            _launching.Started?.Invoke(new ProjectRun(mapping.Vault, _project, resolved.Profile, mapping.Directory, mapping.Command ?? string.Empty) { Protected = resolved.RequiresLiveApproval });
        }
    }

    private string Protected(string profile) =>
        $"Nothing was started: {Source(profile)} is protected, so its Run asks you first. Open the project and press Run there.";

    private async ValueTask<bool> AskAsync(EnvPreview preview, string starts, string directory, bool run, CancellationToken token)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var withdrawn = token.Register(() => answer.TrySetCanceled(token));

        ConfirmTitle = run
            ? $"Run this in a terminal with {Count(preview.Keys.Count)} from {Source(preview.Profile)}?"
            : $"Open a terminal with {Count(preview.Keys.Count)} from {Source(preview.Profile)}?";
        ConfirmStarts = DisplayTextSanitizer.Sanitize(starts, ProjectMappings.MaximumCommandLength).Text;
        ConfirmDirectory = Shown(directory);
        ConfirmKeys = preview.Keys.Count == 0 ? "(none)" : string.Join(", ", preview.Keys.Select(key => EntryNameSanitizer.Sanitize(key).Text));
        ConfirmSources = preview.Sources.Count == 0
            ? string.Empty
            : "From " + string.Join(", ", preview.Sources.Select(source => source.Entry).Distinct().Select(ApprovalPrompt.Shown));

        _answer = answer;
        OnPropertyChanged(nameof(IsConfirming));
        RunProjectCommand.NotifyCanExecuteChanged();
        RunOrSetUpCommand.NotifyCanExecuteChanged();
        OpenTerminalCommand.NotifyCanExecuteChanged();
        ConfirmLaunchCommand.NotifyCanExecuteChanged();
        CancelLaunchCommand.NotifyCanExecuteChanged();

        return await answer.Task.ConfigureAwait(true);
    }

    private void EndConfirmation()
    {
        _answer = null;
        ConfirmTitle = string.Empty;
        ConfirmStarts = string.Empty;
        ConfirmDirectory = string.Empty;
        ConfirmKeys = string.Empty;
        ConfirmSources = string.Empty;
        OnPropertyChanged(nameof(IsConfirming));
        RunProjectCommand.NotifyCanExecuteChanged();
        RunOrSetUpCommand.NotifyCanExecuteChanged();
        OpenTerminalCommand.NotifyCanExecuteChanged();
        ConfirmLaunchCommand.NotifyCanExecuteChanged();
        CancelLaunchCommand.NotifyCanExecuteChanged();
    }

    private static string Refused(EnvResolved resolved) => resolved.Outcome switch
    {
        EnvOutcome.Declined => "Nothing was started.",
        EnvOutcome.Locked => "The vault was locked, so nothing was started. Unlock it, then run it again.",
        EnvOutcome.Unusable => Shown(
            $"{resolved.Project}/{resolved.Profile} cannot be used, so nothing was started: " +
            string.Join("; ", resolved.Problems.Select(problem => $"{problem.Key} {problem.Reason}")) +
            ". Fix or remove them, then try again."),
        _ => Shown($"Nothing was started: {resolved.Refusal}. Correct that, then run it again."),
    };

    /// <summary>Why the run Terminal would start could not ask this app for the set.</summary>
    /// <remarks>A launch endpoint that answers yet issues no pass means the card's unlock ended.</remarks>
    private static string Unserved(AppAuthority? authority) => authority switch
    {
        null => Unreachable("nothing in this app answers Terminal"),
        { LaunchFailure: { } failure } => Unreachable(failure),
        _ => "The vault was locked, so nothing was started. Unlock it, then run it again.",
    };

    private static string Unreachable(string reason) =>
        Shown($"Nothing was started: Terminal gets the variables from this app, and {reason}. Copy the run command instead.");

    private static string OpenerFailure(string opener, ProcessResult opened) =>
        !opened.ToolFound ? $"{opener} could not be started"
        : opened.StandardError.Trim() is { Length: > 0 } said ? said
        : Invariant($"{opener} exited with {opened.ExitCode}");

    /// <summary>The project and, for any profile but the default, the profile, as the confirmation names them.</summary>
    private string Source(string profile) => string.Equals(profile, EnvProfileNames.Default, StringComparison.Ordinal)
        ? Shown(_project)
        : $"{Shown(_project)} ({Shown(profile)})";

    private static string Count(int keys) => keys == 1 ? "1 variable" : Invariant($"{keys} variables");

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text, 2048).Text;
}
