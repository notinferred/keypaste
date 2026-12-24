using System.Diagnostics;
using System.Security.Cryptography;
using Keypaste.Cli.Prompting;

namespace Keypaste.Cli.Clipboard;

/// <summary>
/// The clipboard of a Wayland or X11 session, through <c>wl-copy</c>, <c>xclip</c> or <c>xsel</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A Linux clipboard holds nothing itself.</b> The program that copied keeps the text and gives it to whoever pastes, until
/// another program copies. So a copy that will be cleared keeps its tool in the foreground, and the tool's end is the
/// answer: each of the three exits with 0 when another program takes the clipboard, and with something else when a
/// signal or a lost session ends it. Ctrl+C is such a signal, sent to the tool as well as to keypaste, and it says nothing
/// about who holds the clipboard next: a desktop such as GNOME takes over the text of a program that ended.
/// </para>
/// <para>
/// The tools are found on <c>PATH</c>, since Linux has no fixed place for them, so a program planted there would receive the
/// secret. That is an accepted residual risk.
/// </para>
/// </remarks>
/// <param name="tools">Starts the tools.</param>
/// <param name="environment">Says which session keypaste is in.</param>
/// <param name="limit">How long a tool may take; ten seconds to copy and three to clear unless a test shortens both.</param>
internal sealed class LinuxClipboard(IClipboardTools tools, IEnvironmentProbe environment, TimeSpan? limit = null) : IClipboard
{
    private readonly TimeSpan _copyLimit = limit ?? TimeSpan.FromSeconds(10);
    private readonly TimeSpan _clearLimit = limit ?? TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan _settled = TimeSpan.FromMilliseconds(250);

    private static readonly Tool _wlCopy = new("wl-copy", ["--foreground"], [], ["--clear"]);
    private static readonly Tool _xclip = new("xclip", ["-quiet", "-selection", "clipboard", "-in"], ["-selection", "clipboard", "-in"], ["-selection", "clipboard", "-in"]);
    private static readonly Tool _xsel = new("xsel", ["--nodetach", "--clipboard", "--input"], ["--clipboard", "--input"], ["--clipboard", "--input"]);

    private IClipboardTool? _copy;

    /// <inheritdoc/>
    public ClipboardStatus TrySet(string text, bool clearedLater, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);
        _copy = null;

        // A type only this copy offers, so wl-paste can say it landed; wl-copy itself says nothing in the foreground.
        var type = $"text/x-keypaste-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";

        var status = Start(
            tool => [.. clearedLater ? tool.Hold : tool.Leave, .. tool == _wlCopy ? (string[])["--type", type] : []],
            text,
            out var tool,
            out var started,
            out error);

        if (status != ClipboardStatus.Ok)
        {
            return status;
        }

        if (!clearedLater)
        {
            return started.WaitForExit(_copyLimit) ? Ended(tool, started, out error) : TimedOut(tool, started, type, out error);
        }

        status = Landed(tool, started, type, out error);
        _copy = status == ClipboardStatus.Ok ? started : null;
        return status;
    }

    /// <inheritdoc/>
    public bool? IsStillOurs() => _copy is null ? null : _copy.ExitCode switch
    {
        null => true,
        0 => false,
        _ => null,
    };

    /// <inheritdoc/>
    public ClipboardStatus TryClear(out string error)
    {
        // wl-copy clears by itself; the X11 tools do it by copying nothing, which leaves no owner's text to take over.
        var status = Start(tool => tool.Clear, string.Empty, out var tool, out var started, out error);
        if (status == ClipboardStatus.Ok)
        {
            if (!started.WaitForExit(_clearLimit))
            {
                started.Kill();
                error = $"{tool.Name}: timed out";
                return ClipboardStatus.Failed;
            }

            status = Ended(tool, started, out error);
        }

        // The copy's own tool ends once the clipboard is no longer its, so one still running still holds the secret.
        if (status == ClipboardStatus.Ok && _copy is { } copy && !copy.WaitForExit(_clearLimit))
        {
            error = $"{tool.Name} said it was cleared, but the copy is still there";
            return ClipboardStatus.Failed;
        }

        return status;
    }

    /// <summary>Starts the first tool installed for the session keypaste is in.</summary>
    private ClipboardStatus Start(
        Func<Tool, IReadOnlyList<string>> arguments,
        string input,
        out Tool tool,
        out IClipboardTool started,
        out string error)
    {
        var wayland = !string.IsNullOrEmpty(environment.Get("WAYLAND_DISPLAY"));
        var x11 = !string.IsNullOrEmpty(environment.Get("DISPLAY"));
        (tool, started, error) = (_wlCopy, null!, string.Empty);

        if (!wayland && !x11)
        {
            // On a headless server "install xclip" is wrong advice, so the caller is told there is no display at all.
            error = "no desktop display (neither WAYLAND_DISPLAY nor DISPLAY is set)";
            return ClipboardStatus.NoDisplay;
        }

        // wl-copy first when Wayland is present: XWayland usually leaves DISPLAY set too, and
        // going through xclip on a Wayland session copies into a compatibility selection that
        // native applications do not read.
        Tool[] candidates = [.. wayland ? [_wlCopy] : (Tool[])[], .. x11 ? [_xclip, _xsel] : (Tool[])[]];

        foreach (var candidate in candidates)
        {
            // Only a missing tool moves on to the next one. One that is there and fails is an error to say.
            if (tools.Start(candidate.Name, arguments(candidate), input) is { } running)
            {
                (tool, started) = (candidate, running);
                return ClipboardStatus.Ok;
            }
        }

        error = "no clipboard tool found (looked for wl-copy, xclip, xsel)";
        return ClipboardStatus.NoTool;
    }

    /// <summary>Waits until a tool kept in the foreground holds the clipboard.</summary>
    private ClipboardStatus Landed(Tool tool, IClipboardTool started, string type, out string error)
    {
        var waited = Stopwatch.StartNew();

        while (waited.Elapsed < _copyLimit)
        {
            if (started.WaitForExit(_poll))
            {
                // One that ended already with 0 did copy, and something has been copied since.
                return Ended(tool, started, out error);
            }

            var landed = tool == _xclip
                ? started.Error.Contains("Waiting for", StringComparison.Ordinal)
                : tool == _wlCopy ? Offers(type) ?? waited.Elapsed > _settled : waited.Elapsed > _settled;

            if (landed)
            {
                error = string.Empty;
                return ClipboardStatus.Ok;
            }
        }

        return TimedOut(tool, started, type, out error);
    }

    /// <summary>Ends a copy that took too long, and clears what it put on the clipboard or says that it may be there.</summary>
    private ClipboardStatus TimedOut(Tool tool, IClipboardTool started, string type, out string error)
    {
        // Asked before the kill: a desktop that takes over a dead program's text drops the type that tells whose it was.
        var ours = tool == _wlCopy && Offers(type) is true;
        started.Kill();

        error = ours && TryClear(out _) == ClipboardStatus.Ok
            ? $"{tool.Name}: timed out"
            : $"{tool.Name}: timed out, and the copy may still be on the clipboard; copy something else to replace it";
        return ClipboardStatus.Failed;
    }

    /// <summary>Whether the clipboard offers <paramref name="type"/>, by its list of types, or null without <c>wl-paste</c>.</summary>
    private bool? Offers(string type)
    {
        if (tools.Start("wl-paste", ["--list-types"], input: null) is not { } listing)
        {
            return null;
        }

        if (!listing.WaitForExit(_clearLimit))
        {
            listing.Kill();
            return false;
        }

        return listing.Output.Contains(type, StringComparison.Ordinal);
    }

    /// <summary>What a tool that ended by itself made of its work.</summary>
    private static ClipboardStatus Ended(Tool tool, IClipboardTool started, out string error)
    {
        if (started.ExitCode is 0)
        {
            error = string.Empty;
            return ClipboardStatus.Ok;
        }

        var said = started.Error.Trim();
        error = said.Length == 0 ? $"{tool.Name} exited {started.ExitCode}" : $"{tool.Name}: {said}";
        return ClipboardStatus.Failed;
    }

    /// <summary>A clipboard tool and its arguments.</summary>
    /// <param name="Name">The program.</param>
    /// <param name="Hold">Copies and stays in the foreground until something else is copied.</param>
    /// <param name="Leave">Copies and leaves a process of its own behind.</param>
    /// <param name="Clear">Empties the clipboard.</param>
    private sealed record Tool(string Name, IReadOnlyList<string> Hold, IReadOnlyList<string> Leave, IReadOnlyList<string> Clear);
}
