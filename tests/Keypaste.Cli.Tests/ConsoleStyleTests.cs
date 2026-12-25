using Keypaste.Cli.Styling;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// Colour reaches a terminal and nothing else: a pipe, a file, a build log and an opted-out terminal
/// all get exactly the plain text.
/// </summary>
/// <remarks>
/// Asserted against the real <see cref="SystemConsoleStyle"/> with a fake terminal, rather than the
/// harness fake, which writes plain text so every other test in this suite can match substrings.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class ConsoleStyleTests : IDisposable
{
    internal const string Escape = "\u001b";

    private readonly StringWriter _stdout = new();
    private readonly StringWriter _stderr = new();

    public void Dispose()
    {
        _stdout.Dispose();
        _stderr.Dispose();
    }

    private SystemConsoleStyle Style(
        bool outputRedirected = false,
        bool errorRedirected = false,
        FakeTerminal? terminal = null,
        params (string Name, string Value)[] environment)
    {
        var values = environment.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);

        return new SystemConsoleStyle(
            new FakeEnvironment(values),
            _stdout,
            outputRedirected,
            _stderr,
            errorRedirected,
            terminal ?? new FakeTerminal());
    }

    [Fact]
    public void Paint_IsPlain_WhenRedirected()
    {
        var style = Style(outputRedirected: true, errorRedirected: true);

        Assert.Equal("text", style.Paint(_stdout, Tone.Accent, "text"));
        Assert.Equal("text", style.Paint(_stderr, Tone.Danger, "text"));

        style.Alarm(_stderr, "danger");
        Assert.Equal("danger" + Environment.NewLine, _stderr.ToString());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("anything")]
    public void Paint_IsPlain_WithNO_COLOR(string value)
    {
        var style = Style(environment: ("NO_COLOR", value));

        Assert.Equal("text", style.Paint(_stderr, Tone.Success, "text"));
        Assert.False(style.IsTerminal(_stderr));
    }

    [Fact]
    public void Paint_IsPlain_WithTERMDumb()
    {
        var style = Style(environment: ("TERM", "dumb"));

        Assert.Equal("text", style.Paint(_stdout, Tone.Muted, "text"));

        style.Alarm(_stderr, "danger");
        Assert.DoesNotContain(Escape, _stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The convention is that <c>NO_COLOR</c> must be set and non-empty; an empty value opts nothing out.</summary>
    [Fact]
    public void AnEmptyNO_COLOR_IsNotAnOptOut() =>
        Assert.StartsWith(Escape, Style(environment: ("NO_COLOR", string.Empty)).Paint(_stderr, Tone.Success, "text"), StringComparison.Ordinal);

    [Theory]
    [InlineData("truecolor")]
    [InlineData("24bit")]
    public void Paint_Truecolor_WithCOLORTERM(string colorterm)
    {
        var style = Style(environment: ("COLORTERM", colorterm));

        Assert.Equal("\u001b[38;2;143;184;255mtext" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Accent, "text"));
        Assert.Equal("\u001b[38;2;159;216;176mok" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Success, "ok"));
        Assert.Equal("\u001b[38;2;255;155;155mno" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Danger, "no"));
        Assert.Equal("\u001b[38;2;138;150;168m-" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Muted, "-"));
    }

    [Fact]
    public void Paint_Truecolor_OnATerminalThatTakesItWithoutBeingTold() =>
        Assert.Equal(
            "\u001b[38;2;143;184;255mtext" + SystemConsoleStyle.Reset,
            Style(terminal: new FakeTerminal { Truecolor = true }).Paint(_stdout, Tone.Accent, "text"));

    /// <summary>The tones DESIGN's command-line output adds: warnings amber, labels dim, an agent lilac, each its colour value.</summary>
    [Theory]
    [InlineData((int)Tone.Warn, "232;195;122", 180)]
    [InlineData((int)Tone.Dim, "120;132;149", 102)]
    [InlineData((int)Tone.Agent, "180;166;255", 147)]
    public void The_warn_dim_and_agent_tones_take_their_design_colours(int tone, string rgb, int indexed)
    {
        Assert.Equal($"\u001b[38;2;{rgb}mtext" + SystemConsoleStyle.Reset, Style(environment: ("COLORTERM", "truecolor")).Paint(_stdout, (Tone)tone, "text"));
        Assert.Equal($"\u001b[38;5;{indexed}mtext" + SystemConsoleStyle.Reset, Style().Paint(_stdout, (Tone)tone, "text"));
    }

    /// <summary>A refusal says what is wrong in the danger tone and what to do after it muted, and is plain text off a terminal.</summary>
    [Fact]
    public void A_refusal_is_danger_then_muted_and_plain_when_redirected()
    {
        const string Said = "keypaste set: No value given. Type it at the prompt or pipe it in.";

        Assert.Equal(
            "\u001b[38;5;210mkeypaste set: No value given." + SystemConsoleStyle.Reset + " \u001b[38;5;103mType it at the prompt or pipe it in." + SystemConsoleStyle.Reset,
            ((IConsoleStyle)Style()).Refusal(_stderr, Said));
        Assert.Equal("\u001b[38;5;210mkeypaste get: no item 'x'" + SystemConsoleStyle.Reset, ((IConsoleStyle)Style()).Refusal(_stderr, "keypaste get: no item 'x'"));
        Assert.Equal(Said, ((IConsoleStyle)Style(errorRedirected: true)).Refusal(_stderr, Said));
        Assert.Equal(Said, ((IConsoleStyle)Style(environment: ("NO_COLOR", "1"))).Refusal(_stderr, Said));
    }

    /// <summary>A warning alarm is amber, and yellow through the console colour where escapes are refused.</summary>
    [Fact]
    public void A_warning_alarm_is_amber()
    {
        Style().Alarm(_stderr, "careful", Tone.Warn);
        Assert.Equal("\u001b[38;5;180mcareful" + SystemConsoleStyle.Reset + Environment.NewLine, _stderr.ToString());

        var terminal = new FakeTerminal { Enables = false };
        Style(terminal: terminal).Alarm(_stdout, "careful", Tone.Warn);
        Assert.Equal(("careful", ConsoleColor.Yellow), Assert.Single(terminal.Coloured));
    }

    [Fact]
    public void Paint_256_Otherwise()
    {
        var style = Style(environment: ("TERM", "xterm-256color"));

        Assert.Equal("\u001b[38;5;111mtext" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Accent, "text"));
        Assert.Equal("\u001b[38;5;151mtext" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Success, "text"));
        Assert.Equal("\u001b[38;5;210mtext" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Danger, "text"));
        Assert.Equal("\u001b[38;5;103mtext" + SystemConsoleStyle.Reset, style.Paint(_stdout, Tone.Muted, "text"));

        style.Alarm(_stderr, "danger");
        Assert.Equal("\u001b[38;5;210mdanger" + SystemConsoleStyle.Reset + Environment.NewLine, _stderr.ToString());
    }

    /// <summary>A Windows console that refuses escapes gets plain text, and an alarm keeps the console colour route.</summary>
    [Fact]
    public void WindowsWithoutVT_PaintsPlain_AndAlarmsThroughConsoleColour()
    {
        var terminal = new FakeTerminal { Enables = false, Truecolor = true };
        var style = Style(terminal: terminal);

        Assert.Equal("text", style.Paint(_stderr, Tone.Accent, "text"));
        Assert.False(style.IsTerminal(_stderr));

        style.Alarm(_stderr, "danger");

        Assert.Equal([StandardStream.Output, StandardStream.Error], terminal.Asked);
        Assert.Equal(("danger", ConsoleColor.Red), Assert.Single(terminal.Coloured));
        Assert.Equal("danger" + Environment.NewLine, _stderr.ToString());
    }

    [Fact]
    public void IsTerminal_OnlyForTheUnredirectedStream()
    {
        var terminal = new FakeTerminal();
        var style = Style(outputRedirected: true, terminal: terminal);
        using var elsewhere = new StringWriter();

        Assert.False(style.IsTerminal(_stdout));
        Assert.True(style.IsTerminal(_stderr));
        Assert.False(style.IsTerminal(elsewhere));
        Assert.Equal("text", style.Paint(elsewhere, Tone.Accent, "text"));
        Assert.Equal([StandardStream.Error], terminal.Asked);
    }

    private sealed class FakeTerminal : IVirtualTerminal
    {
        internal bool Enables { get; init; } = true;

        public bool Truecolor { get; init; }

        internal List<StandardStream> Asked { get; } = [];

        internal List<(string Text, ConsoleColor Colour)> Coloured { get; } = [];

        public bool TryEnable(StandardStream stream)
        {
            Asked.Add(stream);
            return Enables;
        }

        public void WriteLine(TextWriter writer, string text, ConsoleColor colour)
        {
            Coloured.Add((text, colour));
            writer.WriteLine(text);
        }
    }
}
