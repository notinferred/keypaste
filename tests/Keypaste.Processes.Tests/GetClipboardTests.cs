using System.Diagnostics;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The built <c>keypaste get</c> on a real clipboard: it clears its own copy, and leaves whatever another program copied while it waited.
/// </summary>
[Trait("Level", "Integration")]
public sealed class GetClipboardTests : IDisposable
{
    private const string _entry = "clip/key";
    private const string _secret = "sk_live_clip_7f31";
    private const string _theirs = "what the person copied";
    private const string _left = "leaving it alone";
    private const string _cleared = "Clipboard cleared";

    // Long enough for a test to do what it does during the wait, whatever the runner.
    private const string _untilInterrupted = "60";

    private readonly Workspace _workspace = new();
    private ClipboardDesk? _desk;

    public static TheoryData<string> Kinds => ClipboardDesk.Kinds;

    public static TheoryData<string> UnixKinds => ClipboardDesk.UnixKinds;

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_secret_can_be_pasted_twice_and_is_cleared_at_the_deadline(string kind)
    {
        var desk = Desk(kind);
        using var get = Get("8");

        Assert.Equal(_secret, desk.Text());
        Assert.Equal(_secret, desk.Text());

        Assert.Equal(0, get.WaitForExit());
        get.WaitForError(_cleared);
        Assert.Equal("", desk.Text());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_image_copied_during_the_wait_stays(string kind)
    {
        var desk = Desk(kind);
        using var get = Get("8");

        desk.CopyImage();

        Assert.Equal(0, get.WaitForExit());
        get.WaitForError(_left);
        Assert.True(desk.HasImage());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Text_copied_during_the_wait_stays_the_same_text_included(string kind)
    {
        var desk = Desk(kind);

        foreach (var copied in (string[])[_theirs, _secret])
        {
            using var get = Get("8");

            desk.CopyText(copied);

            Assert.Equal(0, get.WaitForExit());
            get.WaitForError(_left);
            Assert.Equal(copied, desk.Text());
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Of_two_at_once_only_the_later_clears(string kind)
    {
        var desk = Desk(kind);

        // Windows has no signal to end the first with, so there it runs to a deadline the second's copy comes well before.
        var signals = !OperatingSystem.IsWindows();
        using var first = Get(signals ? _untilInterrupted : "20");
        using var second = Get(signals ? "20" : "30");

        if (signals)
        {
            WaitUntilItsToolsEnd(first);
            Signal("INT", first, itsToolsToo: true);
        }

        Assert.Equal(0, first.WaitForExit());
        first.WaitForError(_left);
        Assert.Equal(_secret, desk.Text());

        Assert.Equal(0, second.WaitForExit());
        second.WaitForError(_cleared);
        Assert.Equal("", desk.Text());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Without_a_timeout_the_secret_outlives_the_command(string kind)
    {
        var desk = Desk(kind);
        using var get = Start("0");

        Assert.Equal(0, get.WaitForExit());

        Assert.Equal(_secret, desk.Text());
    }

    /// <summary>Ctrl+C and a closing terminal reach every process of the command, the clipboard tool included.</summary>
    [Theory]
    [MemberData(nameof(UnixKinds))]
    public void An_interrupt_clears_the_secret_at_once(string kind)
    {
        var desk = Desk(kind);

        foreach (var signal in (string[])["INT", "HUP", "TERM"])
        {
            using var get = Get(_untilInterrupted);

            Signal(signal, get, itsToolsToo: true);

            Assert.Equal(0, get.WaitForExit());
            get.WaitForError(_cleared);
            Assert.Equal("", desk.Text());
        }
    }

    [Theory]
    [MemberData(nameof(UnixKinds))]
    public void An_interrupt_after_an_image_was_copied_leaves_the_image(string kind)
    {
        var desk = Desk(kind);
        using var get = Get(_untilInterrupted);
        desk.CopyImage();

        WaitUntilItsToolsEnd(get);
        Signal("INT", get, itsToolsToo: true);

        Assert.Equal(0, get.WaitForExit());
        get.WaitForError(_left);
        Assert.True(desk.HasImage());
    }

    /// <summary>The known limit: nothing is left to clear the secret. The next get replaces and clears it.</summary>
    [Theory]
    [MemberData(nameof(UnixKinds))]
    public void A_killed_get_leaves_the_secret_until_the_next_copy(string kind)
    {
        var desk = Desk(kind);
        using var killed = Get(_untilInterrupted);

        Signal("KILL", killed, itsToolsToo: false);
        killed.WaitForExit();
        Assert.Equal(_secret, desk.Text());

        using var next = Get("4");
        Assert.Equal(0, next.WaitForExit());
        Assert.Equal("", desk.Text());
    }

    public void Dispose()
    {
        _desk?.Dispose();
        _workspace.Dispose();
    }

    private ClipboardDesk Desk(string kind)
    {
        _desk = ClipboardDesk.Open(kind);
        foreach (var (name, value) in _desk.Environment)
        {
            _workspace.Also[name] = value;
        }

        _workspace.Add(_entry, _secret);
        return _desk;
    }

    /// <summary>Starts a get and returns once the secret is on the clipboard.</summary>
    private RunningProcess Get(string timeout)
    {
        var get = Start(timeout);
        get.WaitForError("Copied to clipboard");
        return get;
    }

    private RunningProcess Start(string timeout)
    {
        var get = RunningProcess.Start(Built.Keypaste, _workspace.Environment, "get", _entry, "--timeout", timeout, "--vault", _workspace.Vault);
        get.Send(Workspace.Master);
        get.CloseInput();
        return get;
    }

    /// <summary>Waits until the clipboard tool a get keeps has learned from the display that something else was copied, and ended. macOS has none.</summary>
    private static void WaitUntilItsToolsEnd(RunningProcess get) =>
        Eventually.Holds(
            () =>
            {
                using var tools = Process.Start(new ProcessStartInfo("pgrep", ["-P", $"{get.Id}"]) { RedirectStandardOutput = true })!;
                tools.StandardOutput.ReadToEnd();
                tools.WaitForExit();
                return tools.ExitCode == 1;
            },
            RunningProcess.Wait,
            "the clipboard tool never ended after another copy");

    private static void Signal(string signal, RunningProcess get, bool itsToolsToo)
    {
        if (itsToolsToo)
        {
            using var tools = Process.Start("pkill", [$"-{signal}", "-P", $"{get.Id}"]);
            tools.WaitForExit();
        }

        using var kill = Process.Start("/bin/kill", [$"-{signal}", $"{get.Id}"]);
        kill.WaitForExit();
    }
}
