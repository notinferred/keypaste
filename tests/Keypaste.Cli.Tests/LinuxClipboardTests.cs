using System.Text;
using Keypaste.Cli.Clipboard;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// What keypaste asks of the Linux clipboard tools and makes of how they end, with stand-ins for the tools.
/// </summary>
/// <remarks>What the real tools do is Keypaste.Processes.Tests' GetClipboardTests, on Linux.</remarks>
[Trait("Level", "Unit")]
public sealed class LinuxClipboardTests
{
    private const string _secret = "sk_live_the_secret";
    private const string _mayBeThere = "wl-copy: timed out, and the copy may still be on the clipboard; copy something else to replace it";

    private readonly FakeTools _tools = new();
    private readonly Dictionary<string, string> _environment = new() { ["DISPLAY"] = ":0" };

    [Theory]
    [InlineData("wl-copy")]
    [InlineData("xclip")]
    [InlineData("xsel")]
    public void How_the_copys_tool_ends_says_whose_the_clipboard_is(string tool)
    {
        var clipboard = Copied(tool);
        var copy = _tools.Started[0];
        Assert.True(clipboard.IsStillOurs());

        // Something else was copied.
        copy.Exit(0);
        Assert.False(clipboard.IsStillOurs());

        // Ctrl+C, a closed terminal, a lost display.
        foreach (var code in (int[])[130, 129, 1])
        {
            copy.Exit(code);
            Assert.Null(clipboard.IsStillOurs());
        }
    }

    [Theory]
    [InlineData("wl-copy")]
    [InlineData("xclip")]
    [InlineData("xsel")]
    public void The_secret_goes_to_standard_input_and_never_into_an_argument(string tool)
    {
        Copied(tool);

        Assert.Equal(_secret, _tools.Started[0].Input);
        Assert.All(_tools.Started, started => Assert.DoesNotContain(started.Arguments, argument => argument.Contains(_secret, StringComparison.Ordinal)));
    }

    [Fact]
    public void Nothing_reads_what_the_clipboard_holds()
    {
        foreach (var tool in (string[])["wl-copy", "xclip", "xsel"])
        {
            var clipboard = Copied(tool);
            clipboard.IsStillOurs();
            clipboard.TryClear(out _);
        }

        Assert.All(
            _tools.Started,
            started => Assert.True(started.Name == "wl-paste"
                ? started.Arguments is ["--list-types"]
                : !started.Arguments.Any(argument => argument.StartsWith("-o", StringComparison.Ordinal) || argument == "--output")));
    }

    [Fact]
    public void A_copy_left_for_good_is_not_kept_in_the_foreground()
    {
        _tools.Installed.Add("xclip");
        _tools.OnStart = tool => tool.Exit(0);
        var clipboard = Clipboard();

        Assert.Equal(ClipboardStatus.Ok, clipboard.TrySet(_secret, clearedLater: false, out _));

        Assert.DoesNotContain("-quiet", _tools.Started[0].Arguments);
        Assert.Null(clipboard.IsStillOurs());
    }

    [Fact]
    public void A_tool_that_fails_is_a_failed_copy_with_its_own_words()
    {
        _tools.Installed.Add("xclip");
        _tools.Installed.Add("xsel");
        _tools.OnStart = tool => tool.Exit(1, "Error: Can't open display: :0\n");

        Assert.Equal(ClipboardStatus.Failed, Clipboard().TrySet(_secret, clearedLater: true, out var error));

        Assert.Equal("xclip: Error: Can't open display: :0", error);
        Assert.Single(_tools.Started);
    }

    [Fact]
    public void Without_a_display_no_tool_is_started()
    {
        _tools.Installed.Add("xclip");
        _environment.Clear();

        Assert.Equal(ClipboardStatus.NoDisplay, Clipboard().TrySet(_secret, clearedLater: true, out _));

        Assert.Empty(_tools.Started);
    }

    [Fact]
    public void Without_a_tool_the_copy_says_which_it_looked_for()
    {
        Assert.Equal(ClipboardStatus.NoTool, Clipboard().TrySet(_secret, clearedLater: true, out var error));

        Assert.Contains("wl-copy, xclip, xsel", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wl-copy")]
    [InlineData("xclip")]
    [InlineData("xsel")]
    public void A_clear_is_done_once_the_copys_own_tool_has_ended(string tool)
    {
        var clipboard = Copied(tool);
        var copy = _tools.Started[0];
        _tools.OnStart = clearing =>
        {
            Assert.Equal(string.Empty, clearing.Input);
            clearing.Exit(0);
            copy.Exit(0);
        };

        Assert.Equal(ClipboardStatus.Ok, clipboard.TryClear(out _));
    }

    [Fact]
    public void A_clear_the_copy_outlives_has_failed()
    {
        var clipboard = Copied("xclip");
        _tools.OnStart = clearing => clearing.Exit(0);

        Assert.Equal(ClipboardStatus.Failed, clipboard.TryClear(out var error));

        Assert.Contains("still there", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clear_that_hangs_is_ended_and_has_failed()
    {
        var clipboard = Copied("wl-copy");
        _tools.OnStart = null;

        Assert.Equal(ClipboardStatus.Failed, clipboard.TryClear(out var error));

        Assert.Equal("wl-copy: timed out", error);
        Assert.True(_tools.Started[^1].Killed);
    }

    /// <summary>A Wayland copy that waits for a focus it never gets has not landed, whatever is on the clipboard.</summary>
    [Fact]
    public void A_wayland_copy_the_clipboard_does_not_offer_has_failed()
    {
        _tools.Installed.UnionWith(["wl-copy", "wl-paste"]);
        _environment["WAYLAND_DISPLAY"] = "wayland-0";
        _tools.OnStart = tool =>
        {
            if (tool.Name == "wl-paste")
            {
                tool.Says("text/plain\n");
                tool.Exit(0);
            }
        };

        Assert.Equal(ClipboardStatus.Failed, Clipboard().TrySet(_secret, clearedLater: true, out var error));

        Assert.Equal(_mayBeThere, error);
        Assert.True(_tools.Started[0].Killed);
        Assert.DoesNotContain(_tools.Started, tool => tool.Arguments.Contains("--clear"));
    }

    /// <summary>The tool hangs after the clipboard took the secret, so ending it isn't enough: a desktop can keep the text.</summary>
    [Theory]
    [InlineData(true, "wl-copy: timed out")]
    [InlineData(false, _mayBeThere)]
    public void A_copy_that_hangs_with_the_secret_on_the_clipboard_is_cleared_or_said(bool clears, string said)
    {
        _tools.Installed.UnionWith(["wl-copy", "wl-paste"]);
        _environment["WAYLAND_DISPLAY"] = "wayland-0";
        _tools.OnStart = tool =>
        {
            if (tool.Name == "wl-paste")
            {
                Assert.False(_tools.Started[0].Killed);
                tool.Says(string.Join('\n', _tools.Started[0].Arguments));
                tool.Exit(0);
            }
            else if (tool.Arguments.Contains("--clear"))
            {
                Assert.True(_tools.Started[0].Killed);
                tool.Exit(clears ? 0 : 1);
            }
        };

        Assert.Equal(ClipboardStatus.Failed, Clipboard().TrySet(_secret, clearedLater: false, out var error));

        Assert.Equal(said, error);
        Assert.Contains(_tools.Started, tool => tool.Arguments.Contains("--clear"));
    }

    /// <summary>X11 has no way to ask whose text it is without reading it, so what is there is left alone.</summary>
    [Theory]
    [InlineData("xclip", true)]
    [InlineData("xclip", false)]
    [InlineData("xsel", false)]
    public void A_copy_that_hangs_on_X11_is_ended_and_says_it_may_be_there(string tool, bool clearedLater)
    {
        _tools.Installed.Add(tool);

        Assert.Equal(ClipboardStatus.Failed, Clipboard().TrySet(_secret, clearedLater, out var error));

        Assert.Equal($"{tool}: timed out, and the copy may still be on the clipboard; copy something else to replace it", error);
        Assert.True(Assert.Single(_tools.Started).Killed);
    }

    private LinuxClipboard Clipboard() => new(_tools, new FakeEnvironment(_environment), TimeSpan.FromSeconds(1));

    /// <summary>A clipboard the secret was copied to with <paramref name="tool"/>, which now holds it.</summary>
    private LinuxClipboard Copied(string tool)
    {
        _tools.Started.Clear();
        _tools.Installed.Clear();
        _tools.Installed.UnionWith([tool, "wl-paste"]);
        _environment.Remove("WAYLAND_DISPLAY");

        if (tool == "wl-copy")
        {
            _environment["WAYLAND_DISPLAY"] = "wayland-0";
        }

        _tools.OnStart = started =>
        {
            if (started.Name == "xclip")
            {
                started.Says(error: "Waiting for selection requests, Control-C to quit\n");
            }
            else if (started.Name == "wl-paste")
            {
                started.Says(string.Join('\n', _tools.Started[0].Arguments));
                started.Exit(0);
            }
        };

        var clipboard = Clipboard();
        Assert.Equal(ClipboardStatus.Ok, clipboard.TrySet(_secret, clearedLater: true, out _));
        _tools.OnStart = started => started.Exit(0);
        return clipboard;
    }

    private sealed class FakeTools : IClipboardTools
    {
        internal HashSet<string> Installed { get; } = [];

        internal List<FakeTool> Started { get; } = [];

        internal Action<FakeTool>? OnStart { get; set; }

        public IClipboardTool? Start(string tool, IReadOnlyList<string> arguments, string? input)
        {
            if (!Installed.Contains(tool))
            {
                return null;
            }

            var started = new FakeTool(tool, arguments, input);
            Started.Add(started);
            OnStart?.Invoke(started);
            return started;
        }
    }

    private sealed class FakeTool(string name, IReadOnlyList<string> arguments, string? input) : IClipboardTool
    {
        private readonly StringBuilder _output = new();
        private readonly StringBuilder _error = new();

        internal string Name => name;

        internal IReadOnlyList<string> Arguments => arguments;

        internal string? Input => input;

        internal bool Killed { get; private set; }

        public int? ExitCode { get; private set; }

        public string Output => _output.ToString();

        public string Error => _error.ToString();

        public bool WaitForExit(TimeSpan limit)
        {
            if (ExitCode is null)
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(limit.TotalMilliseconds, 50)));
            }

            return ExitCode is not null;
        }

        public void Kill() => (Killed, ExitCode) = (true, 137);

        internal void Says(string output = "", string error = "")
        {
            _output.Append(output);
            _error.Append(error);
        }

        internal void Exit(int code, string error = "")
        {
            Says(error: error);
            ExitCode = code;
        }
    }
}
