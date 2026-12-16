using Keypaste.Core.Ipc;
using Keypaste.Core.Linking;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// First run's terminal step on a Mac: one switch, off until the person turns it on, that links <c>/usr/local/bin/keypaste</c> as
/// Settings › General's link does, with macOS asking for an administrator's password; and, for a person without one, the line to add
/// to their own shell's file, which keypaste copies but never writes.
/// </summary>
internal sealed partial class TerminalStepViewModel : ObservableObject
{
    private readonly ICliLink _link;
    private readonly Func<string, Task<bool>>? _copy;

    /// <param name="link">The link Settings › General makes.</param>
    /// <param name="program">This copy's <c>keypaste</c>, whose folder the copied line puts on <c>PATH</c>.</param>
    /// <param name="shell">The shell this person uses, whose syntax the line takes.</param>
    /// <param name="copy">Copies the line, plainly: it holds no value.</param>
    internal TerminalStepViewModel(ICliLink link, string program, ShellKind shell, Func<string, Task<bool>>? copy)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(program);

        _link = link;
        _copy = copy;
        // The program's own folder, its separators kept: Path.GetDirectoryName would rewrite a Mac path's slashes on another system.
        var end = program.LastIndexOfAny(['/', Path.DirectorySeparatorChar]);
        Line = PathLine(end > 0 ? program[..end] : program, shell);
        ProfileFile = ShellHookLine.File(shell);
    }

    /// <summary>The line a person adds to their own shell's file to run this copy's <c>keypaste</c> without an administrator's password.</summary>
    internal string Line { get; }

    /// <summary>The shell's file the line goes in.</summary>
    internal string ProfileFile { get; }

    /// <summary>Where the line goes, said under it.</summary>
    internal string LineNote => UseText.AddThisLineTo(ProfileFile);

    /// <summary>Whether the switch is on: off until the person turns it on, and on once the link is made.</summary>
    [ObservableProperty]
    internal partial bool IsOn { get; set; }

    /// <summary>Whether macOS is asking for an administrator's password, which the switch waits on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitch))]
    internal partial bool IsLinking { get; private set; }

    internal bool CanSwitch => !IsLinking && !_linked;

    /// <summary>What the last link did, or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    private bool _linked;

    // Turning the switch on is the person's ask to link; it turns back off when nothing was linked, so it never claims what isn't there.
    partial void OnIsOnChanged(bool value)
    {
        if (value && !_linked && !IsLinking)
        {
            _ = LinkAsync();
        }
        else if (!value && _linked)
        {
            IsOn = true;
        }
    }

    /// <summary>Links the command, as the switch does; <c>internal</c> so a test can await what the switch starts.</summary>
    internal async Task LinkAsync()
    {
        IsLinking = true;
        CliLinkResult result;

        try
        {
            result = await Task.Run(_link.Link).ConfigureAwait(true);
        }
        finally
        {
            IsLinking = false;
        }

        _linked = result.Outcome is CliLinkOutcome.Linked or CliLinkOutcome.Replaced;
        Message = _linked ? UseText.TerminalNowRunsKeypasteFrom(_link.LinkPath)
            : result.Outcome == CliLinkOutcome.Cancelled ? Strings.NothingWasLinkedCopyTheLine
            : Strings.KeypasteCouldNotLinkCopyTheLine;
        OnPropertyChanged(nameof(CanSwitch));
        IsOn = _linked;
    }

    /// <summary>Copies <see cref="Line"/>.</summary>
    [RelayCommand]
    private async Task CopyLineAsync()
    {
        if (_copy is { } copy)
        {
            await copy(Line).ConfigureAwait(true);
        }
    }

    /// <summary>The line that puts <paramref name="folder"/> at the end of <c>PATH</c>, in <paramref name="shell"/>'s syntax, the folder single-quoted so nothing in it is read as shell.</summary>
    internal static string PathLine(string folder, ShellKind shell)
    {
        var quoted = "'" + folder.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

        return shell switch
        {
            ShellKind.Fish => $"fish_add_path --append {quoted}",
            ShellKind.PowerShell => $"$env:PATH += ':' + '{folder.Replace("'", "''", StringComparison.Ordinal)}'",
            _ => $"export PATH=\"$PATH\":{quoted}",
        };
    }
}
