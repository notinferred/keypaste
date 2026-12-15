namespace Keypaste.Cli.Styling;

/// <summary>The tones of DESIGN's command-line output, each named for its colour value.</summary>
internal enum Tone { Muted = 0, Accent = 1, Success = 2, Danger = 3, Warn = 4, Dim = 5, Agent = 6 }

internal enum Mark { Done = 0, Prompt = 1, Dot = 2 }

/// <summary>How keypaste colours and marks what it prints, in DESIGN's command-line tones: blue for what to act on, green for done, red for refused, amber for warnings, lilac for an agent, grey for the rest.</summary>
/// <remarks>
/// The only place keypaste decides colour. Every member takes the writer, because only the stream
/// that reaches a terminal is ever coloured, and a caller must not have to know which that is.
/// </remarks>
internal interface IConsoleStyle
{
    /// <summary>Writes one line loudly in its tone, danger unless named, or plainly when the terminal cannot show it.</summary>
    void Alarm(TextWriter writer, string text, Tone tone = Tone.Danger);

    /// <summary>The text in its tone's colour on a terminal that shows colour, else unchanged.</summary>
    string Paint(TextWriter writer, Tone tone, string text) => text;

    /// <summary>A refusal or error: its first sentence, what is wrong, in danger, and the rest, what to do, muted.</summary>
    string Refusal(TextWriter writer, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var end = text.IndexOf(". ", StringComparison.Ordinal);

        return end < 0
            ? Paint(writer, Tone.Danger, text)
            : Paint(writer, Tone.Danger, text[..(end + 1)]) + " " + Paint(writer, Tone.Muted, text[(end + 2)..]);
    }

    /// <summary>✓, › or ·, or ok, &gt; or - where the writer's encoding cannot carry them.</summary>
    string Glyph(TextWriter writer, Mark mark) => ConsoleMarks.For(writer, mark);

    /// <summary>Whether the writer reaches an interactive terminal.</summary>
    bool IsTerminal(TextWriter writer) => false;
}
