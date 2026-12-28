using System.Globalization;
using Keypaste.Core.Install;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Linking;

/// <summary>What the program run as root does to <see cref="MacCliLink.DefaultLinkPath"/>.</summary>
internal enum MacLinkChange
{
    /// <summary>Links this copy where nothing, or another copy's link, is.</summary>
    Link,

    /// <summary>Moves what is there to the backup path, then links this copy.</summary>
    Replace,

    /// <summary>Removes a link to any app bundle's <c>keypaste</c>, and nothing else, then puts the backup back where nothing else is.</summary>
    Remove,
}

/// <summary>Links the CLI on macOS as <c>/usr/local/bin/keypaste</c>, a symbolic link to the bundle's own <c>keypaste</c>.</summary>
/// <remarks>
/// <para>
/// <c>/usr/local/bin</c> is on every account's <c>PATH</c> and commonly belongs to root, so the link is made through the system's
/// administrator dialog: <c>osascript</c> runs <see cref="Program"/> as root, and every path reaches it as an argument,
/// never as script text. It needs no Automation permission.
/// </para>
/// <para>
/// The program checks again as root what <see cref="Read"/> saw, because the dialog can stay open for minutes: it never
/// replaces a file keypaste did not link and never overwrites a backup.
/// </para>
/// <para>
/// On an Intel Mac Homebrew keeps its own links in <c>/usr/local/bin</c> and gives the folder to the person, so a removal there
/// runs the same program without the dialog.
/// </para>
/// </remarks>
public sealed class MacCliLink : ICliLink
{
    /// <summary>Where the link is.</summary>
    public const string DefaultLinkPath = "/usr/local/bin/keypaste";

    /// <summary>The program <c>osascript</c> runs as root, given the directory, the target, the link, the backup and the mode.</summary>
    internal const string Program = """
        dir=$1 target=$2 link=$3 backup=$4 mode=$5
        if [ "$mode" = remove ]; then
          if [ -e "$link" ] || [ -L "$link" ]; then
            case "$(/usr/bin/readlink "$link")" in *.app/Contents/MacOS/keypaste) /bin/rm -f "$link" || exit 1 ;; *) exit 4 ;; esac
          fi
          if { [ -e "$backup" ] || [ -L "$backup" ]; } && [ ! -e "$link" ] && [ ! -L "$link" ]; then exec /bin/mv -n "$backup" "$link"; fi
          exit 0
        fi
        /bin/mkdir -p "$dir" || exit 1
        if [ "$mode" = replace ]; then
          if [ -e "$backup" ] || [ -L "$backup" ]; then exit 3; fi
          if [ -e "$link" ] || [ -L "$link" ]; then /bin/mv "$link" "$backup" || exit 1; fi
        elif [ -e "$link" ] || [ -L "$link" ]; then
          case "$(/usr/bin/readlink "$link")" in *.app/Contents/MacOS/keypaste) ;; *) exit 4 ;; esac
        fi
        exec /bin/ln -sfn "$target" "$link"
        """;

    /// <summary>The words the administrator dialog shows when linking.</summary>
    internal const string Prompt = "keypaste is linking its command into /usr/local/bin so a terminal can run it.";

    /// <summary>The words the administrator dialog shows when removing.</summary>
    internal const string RemovalPrompt = "keypaste is removing its command from /usr/local/bin.";

    private const string _osascript = "/usr/bin/osascript";
    private const string _test = "/bin/test";
    private const string _bundled = ".app/Contents/MacOS/keypaste";
    private const string _homebrew = "/opt/homebrew/bin/keypaste";
    private const string _errorMarker = "execution error: ";

    private const string _shellScript =
        "do shell script \"/bin/sh -c \" & quoted form of (item 1 of argv) & \" keypaste-link \" & quoted form of (item 2 of argv)"
        + " & \" \" & quoted form of (item 3 of argv) & \" \" & quoted form of (item 4 of argv)"
        + " & \" \" & quoted form of (item 5 of argv) & \" \" & quoted form of (item 6 of argv)";

    private const int _userCancelled = -128;
    private const int _backupTaken = 3;
    private const int _notKeypaste = 4;

    private static readonly TimeSpan _answerWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _testWindow = TimeSpan.FromSeconds(10);

    // Nothing is written to osascript's input, not even a preamble, which fails the start once osascript has closed it.
    private static readonly Encoding _noPreamble = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _target;
    private readonly IReadOnlyList<string> _earlierPlaces;
    private readonly IProcessRunner _runner;
    private readonly bool _administrator;

    /// <summary>Initializes the link to one bundle's <c>keypaste</c>.</summary>
    /// <param name="target">The bundle's <c>Contents/MacOS/keypaste</c>.</param>
    /// <param name="home">The person's home directory.</param>
    /// <param name="runner">Runs <c>osascript</c> and <c>test</c>.</param>
    public MacCliLink(string target, string home, IProcessRunner runner)
        : this(target, DefaultLinkPath, EarlierPlaces(home), runner, administrator: true)
    {
    }

    internal MacCliLink(string target, string linkPath, IReadOnlyList<string> earlierPlaces, IProcessRunner runner, bool administrator)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentException.ThrowIfNullOrEmpty(linkPath);
        ArgumentNullException.ThrowIfNull(earlierPlaces);
        ArgumentNullException.ThrowIfNull(runner);

        _target = target;
        LinkPath = linkPath;
        BackupPath = linkPath + CliLinks.BackupSuffix;
        _earlierPlaces = earlierPlaces;
        _runner = runner;
        _administrator = administrator;
    }

    /// <inheritdoc/>
    public string LinkPath { get; }

    /// <inheritdoc/>
    public string BackupPath { get; }

    /// <inheritdoc/>
    public CliLinkStatus Read()
    {
        var (state, linkedTo) = Inspect();
        var (earlierCopy, thisCopyAt) = EarlierPlaces();

        return new CliLinkStatus(state, LinkPath, linkedTo, BackupPath, CliLinks.Occupied(BackupPath), DirectoryOnPath: true, RunsFromTemporaryLocation, earlierCopy)
        {
            ThisCopyAt = thisCopyAt,
        };
    }

    /// <inheritdoc/>
    public CliLinkResult Link()
    {
        if (RunsFromTemporaryLocation)
        {
            return Refused(CliLinkRefusal.Translocated);
        }

        return Inspect().State switch
        {
            CliLinkState.Foreign => Refused(CliLinkRefusal.NotKeypaste),
            CliLinkState.ThisCopy => new CliLinkResult(CliLinkOutcome.Linked),
            _ => Ask(MacLinkChange.Link),
        };
    }

    /// <inheritdoc/>
    public CliLinkResult Replace()
    {
        if (RunsFromTemporaryLocation)
        {
            return Refused(CliLinkRefusal.Translocated);
        }

        if (Inspect().State != CliLinkState.Foreign)
        {
            return Link();
        }

        return CliLinks.Occupied(BackupPath) ? Refused(CliLinkRefusal.BackupExists) : Ask(MacLinkChange.Replace);
    }

    /// <inheritdoc/>
    /// <remarks>The program checks again that the link names an app bundle's <c>keypaste</c> before it removes it.</remarks>
    public CliLinkResult Unlink()
    {
        var state = Inspect().State;

        if (state == CliLinkState.Absent)
        {
            return new CliLinkResult(CliLinkOutcome.Removed);
        }

        if (state == CliLinkState.Foreign)
        {
            return Refused(CliLinkRefusal.NotKeypaste);
        }

        var backedUp = CliLinks.Occupied(BackupPath);
        var result = Ask(MacLinkChange.Remove, RemovalAsksForAdministrator);

        return result.Outcome == CliLinkOutcome.Removed && backedUp && !CliLinks.Occupied(BackupPath)
            ? result with { Restored = true }
            : result;
    }

    /// <inheritdoc/>
    /// <remarks>In a sticky folder writing isn't enough: only a file's owner removes it.</remarks>
    public bool RemovalAsksForAdministrator =>
        _administrator && !_runner.Run(_test, ["-w", LinkDirectory, "-a", "!", "-k", LinkDirectory], stdin: null, _noPreamble, _testWindow).Succeeded;

    /// <inheritdoc/>
    /// <returns><see langword="false"/>: the link names the bundle's fixed path, which an upgrade replaces in place.</returns>
    public bool KeepCurrent() => false;

    /// <summary>Where a terminal may find another <c>keypaste</c> before <see cref="DefaultLinkPath"/>, looked at directly rather than by starting a shell.</summary>
    /// <param name="home">The person's home directory.</param>
    /// <returns>
    /// <c>~/.local/bin/keypaste</c>, where docs/install.md installs the CLI, and Homebrew's <c>/opt/homebrew/bin/keypaste</c>: a shell
    /// profile commonly puts either folder before <c>/usr/local/bin</c>.
    /// </returns>
    internal static IReadOnlyList<string> EarlierPlaces(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        return [Path.Combine(home, ".local", "bin", "keypaste"), _homebrew];
    }

    /// <summary>What <c>osascript</c> is given: a fixed script, <see cref="Program"/>, then each path as an argument.</summary>
    /// <param name="target">The bundle's <c>keypaste</c>.</param>
    /// <param name="linkPath">Where the link goes.</param>
    /// <param name="change">What the program does to the link.</param>
    /// <param name="administrator">Whether to run as root behind the dialog.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> Arguments(string target, string linkPath, MacLinkChange change, bool administrator) =>
    [
        "-e", "on run argv",
        "-e", administrator ? _shellScript + Elevated(change == MacLinkChange.Remove ? RemovalPrompt : Prompt) : _shellScript,
        "-e", "end run",
        Program,
        Path.GetDirectoryName(linkPath)!,
        target,
        linkPath,
        linkPath + CliLinks.BackupSuffix,
        change switch
        {
            MacLinkChange.Replace => "replace",
            MacLinkChange.Remove => "remove",
            _ => "link",
        },
    ];

    private string LinkDirectory => Path.GetDirectoryName(LinkPath)!;

    // A link into a mounted disk image or a translocated copy dangles once it is ejected or quits.
    private bool RunsFromTemporaryLocation => MacAppLocation.IsTransient(_target);

    private static CliLinkResult Refused(CliLinkRefusal refusal) => new(CliLinkOutcome.Refused, refusal);

    private static string Elevated(string prompt) => " with prompt \"" + prompt + "\" with administrator privileges";

    // osascript reports a script's error as "<range>: execution error: <message> (<number>)", the number being the program's exit status.
    private static (int? Number, string Message) ScriptError(string standardError)
    {
        var text = standardError.Trim();
        var marker = text.IndexOf(_errorMarker, StringComparison.Ordinal);
        var open = text.LastIndexOf(" (", StringComparison.Ordinal);

        if (marker < 0
            || open < marker + _errorMarker.Length
            || !text.EndsWith(')', StringComparison.Ordinal)
            || !int.TryParse(text.AsSpan(open + 2, text.Length - open - 3), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            return (null, text);
        }

        return (number, text[(marker + _errorMarker.Length)..open]);
    }

    // The first earlier place holding another keypaste, and the first one running this copy.
    private (string? OtherCopy, string? ThisCopy) EarlierPlaces()
    {
        var target = PathIdentity.Canonical(_target);
        string? other = null;
        string? same = null;

        foreach (var place in _earlierPlaces)
        {
            // File.Exists counts a dangling link as a file, so it is asked of what the place finally names.
            var named = PathIdentity.Canonical(place);

            if (!File.Exists(named))
            {
                continue;
            }

            if (string.Equals(named, target, PathIdentity.Comparison))
            {
                same ??= place;
            }
            else
            {
                other ??= place;
            }
        }

        return (other, same);
    }

    private (CliLinkState State, string? LinkedTo) Inspect()
    {
        var linkTarget = new FileInfo(LinkPath).LinkTarget;

        if (linkTarget is null)
        {
            return (File.Exists(LinkPath) || Directory.Exists(LinkPath) ? CliLinkState.Foreign : CliLinkState.Absent, null);
        }

        if (string.Equals(linkTarget, _target, StringComparison.Ordinal))
        {
            return (CliLinkState.ThisCopy, null);
        }

        return (linkTarget.EndsWith(_bundled, StringComparison.Ordinal) ? CliLinkState.OtherCopy : CliLinkState.Foreign, linkTarget);
    }

    private CliLinkResult Ask(MacLinkChange change) => Ask(change, _administrator);

    private CliLinkResult Ask(MacLinkChange change, bool administrator)
    {
        var result = _runner.Run(_osascript, Arguments(_target, LinkPath, change, administrator), stdin: null, _noPreamble, _answerWindow);

        if (result.Succeeded)
        {
            return (change, Inspect().State) switch
            {
                (MacLinkChange.Remove, CliLinkState.Absent or CliLinkState.Foreign) => new CliLinkResult(CliLinkOutcome.Removed),
                (MacLinkChange.Remove, _) => new CliLinkResult(CliLinkOutcome.Failed, Reason: "the link was not removed"),
                (_, CliLinkState.ThisCopy) => new CliLinkResult(change == MacLinkChange.Replace ? CliLinkOutcome.Replaced : CliLinkOutcome.Linked),
                _ => new CliLinkResult(CliLinkOutcome.Failed, Reason: "the link was not made"),
            };
        }

        if (!result.ToolFound)
        {
            return new CliLinkResult(CliLinkOutcome.Failed, Reason: $"{_osascript} was not found");
        }

        var (number, message) = ScriptError(result.StandardError);

        return number switch
        {
            _userCancelled => new CliLinkResult(CliLinkOutcome.Cancelled),
            _backupTaken => Refused(CliLinkRefusal.BackupExists),
            _notKeypaste => Refused(CliLinkRefusal.NotKeypaste),
            _ => new CliLinkResult(CliLinkOutcome.Failed, Reason: message.Length > 0 ? message : Invariant($"{_osascript} exited with {result.ExitCode}")),
        };
    }
}
