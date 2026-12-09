using Keypaste.Core.Removal;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app answers <c>keypaste uninstall</c>'s question about keypaste's Windows Hello key without a window, in the exit codes
/// the command reads, with a key that answers as each test decides, so no test reaches Windows Hello.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WindowsHelloKeyCommandTests
{
    [Fact]
    public void Without_the_flag_the_app_starts_as_usual()
    {
        var key = new AnsweringKey(new(WindowsHelloKeyPresence.Present));

        Assert.False(WindowsHelloKeyCommand.TryRun(["--background"], key, TextWriter.Null, out _));
        Assert.Equal((0, 0), (key.Reads, key.Deletes));
    }

    [Theory]
    [InlineData(WindowsHelloKeyPresence.Present, KeyThroughApp.PresentOrGone)]
    [InlineData(WindowsHelloKeyPresence.Absent, KeyThroughApp.Absent)]
    public void Read_answers_whether_the_key_is_there_and_deletes_nothing(WindowsHelloKeyPresence presence, int expected)
    {
        var key = new AnsweringKey(new(presence));

        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "read"], key, TextWriter.Null, out var exitCode));
        Assert.Equal((expected, 1, 0), (exitCode, key.Reads, key.Deletes));
    }

    [Fact]
    public void A_read_Windows_did_not_answer_fails_with_the_reason()
    {
        using var stderr = new StringWriter();

        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "read"], new AnsweringKey(new(WindowsHelloKeyPresence.Unknown, "Windows Hello answered UnknownError")), stderr, out var exitCode));
        Assert.Equal(KeyThroughApp.Failed, exitCode);
        Assert.Equal("Windows Hello answered UnknownError", stderr.ToString().Trim());
    }

    [Fact]
    public void Delete_deletes_the_key_and_says_why_when_it_could_not()
    {
        var key = new AnsweringKey(new(WindowsHelloKeyPresence.Present));
        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "delete"], key, TextWriter.Null, out var deleted));
        Assert.Equal((KeyThroughApp.PresentOrGone, 1), (deleted, key.Deletes));

        using var stderr = new StringWriter();
        var held = new AnsweringKey(new(WindowsHelloKeyPresence.Present)) { DeleteFails = "Windows Hello still holds it" };
        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "delete"], held, stderr, out var failed));
        Assert.Equal(KeyThroughApp.Failed, failed);
        Assert.Equal("Windows Hello still holds it", stderr.ToString().Trim());
    }

    [Fact]
    public void Where_keypaste_makes_no_key_there_is_none_to_read_or_delete()
    {
        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "read"], key: null, TextWriter.Null, out var read));
        Assert.True(WindowsHelloKeyCommand.TryRun(["--windows-hello-key", "delete"], key: null, TextWriter.Null, out var deleted));

        Assert.Equal((KeyThroughApp.Absent, KeyThroughApp.PresentOrGone), (read, deleted));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forget")]
    public void Any_other_action_fails_and_touches_nothing(string? action)
    {
        var key = new AnsweringKey(new(WindowsHelloKeyPresence.Present));
        using var stderr = new StringWriter();

        Assert.True(WindowsHelloKeyCommand.TryRun(action is null ? ["--windows-hello-key"] : ["--windows-hello-key", action], key, stderr, out var exitCode));
        Assert.Equal((KeyThroughApp.Failed, 0, 0), (exitCode, key.Reads, key.Deletes));
        Assert.Equal("--windows-hello-key takes read or delete", stderr.ToString().Trim());
    }

    /// <summary>A key that gives one reading and counts what it was asked.</summary>
    private sealed class AnsweringKey(WindowsHelloKeyReading reading) : IWindowsHelloKey
    {
        internal string? DeleteFails { get; init; }

        internal int Reads { get; private set; }

        internal int Deletes { get; private set; }

        public WindowsHelloKeyReading Read()
        {
            Reads++;
            return reading;
        }

        public string? Delete()
        {
            Deletes++;
            return DeleteFails;
        }
    }
}
