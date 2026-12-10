using Keypaste.Core.Removal;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app answers <c>keypaste uninstall</c>'s question about the Touch ID keys a crash left without a window, in the exit codes the
/// command reads, with keys that answer as each test decides, so no test reaches the keychain.
/// </summary>
[Trait("Level", "Unit")]
public sealed class TouchIdKeysCommandTests
{
    [Fact]
    public void Without_the_flag_the_app_starts_as_usual()
    {
        var keys = new AnsweringKeys { Held = true };

        Assert.False(TouchIdKeysCommand.TryRun(["--background"], keys, TextWriter.Null, out _));
        Assert.Equal((0, 0), (keys.Reads, keys.Deletes));
    }

    [Theory]
    [InlineData(true, KeyThroughApp.PresentOrGone)]
    [InlineData(false, KeyThroughApp.Absent)]
    public void Read_answers_whether_any_is_there_and_deletes_nothing(bool held, int expected)
    {
        var keys = new AnsweringKeys { Held = held };

        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "read"], keys, TextWriter.Null, out var exitCode));
        Assert.Equal((expected, 1, 0), (exitCode, keys.Reads, keys.Deletes));
    }

    [Fact]
    public void A_read_the_keychain_refused_fails_with_the_reason()
    {
        using var stderr = new StringWriter();

        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "read"], new AnsweringKeys { Unreadable = "the keychain refused, status -25291" }, stderr, out var exitCode));
        Assert.Equal(KeyThroughApp.Failed, exitCode);
        Assert.Equal("the keychain refused, status -25291", stderr.ToString().Trim());
    }

    [Fact]
    public void Delete_deletes_them_and_says_why_when_it_could_not()
    {
        var keys = new AnsweringKeys { Held = true };
        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "delete"], keys, TextWriter.Null, out var deleted));
        Assert.Equal((KeyThroughApp.PresentOrGone, 1), (deleted, keys.Deletes));

        using var stderr = new StringWriter();
        var held = new AnsweringKeys { Held = true, DeleteFails = "the keychain refused, status -25308" };
        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "delete"], held, stderr, out var failed));
        Assert.Equal(KeyThroughApp.Failed, failed);
        Assert.Equal("the keychain refused, status -25308", stderr.ToString().Trim());
    }

    [Fact]
    public void Where_keypaste_makes_no_keys_there_are_none_to_read_or_delete()
    {
        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "read"], keys: null, TextWriter.Null, out var read));
        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "delete"], keys: null, TextWriter.Null, out var deleted));

        Assert.Equal((KeyThroughApp.Absent, KeyThroughApp.PresentOrGone), (read, deleted));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forget")]
    public void Any_other_action_fails_and_touches_nothing(string? action)
    {
        var keys = new AnsweringKeys { Held = true };
        using var stderr = new StringWriter();

        Assert.True(TouchIdKeysCommand.TryRun(action is null ? ["--touch-id-keys"] : ["--touch-id-keys", action], keys, stderr, out var exitCode));
        Assert.Equal((KeyThroughApp.Failed, 0, 0), (exitCode, keys.Reads, keys.Deletes));
        Assert.Equal("--touch-id-keys takes read or delete", stderr.ToString().Trim());
    }

    /// <summary>Keys that answer as the test decided and count what they were asked.</summary>
    private sealed class AnsweringKeys : ITouchIdKeys
    {
        internal bool Held { get; init; }

        internal string? Unreadable { get; init; }

        internal string? DeleteFails { get; init; }

        internal int Reads { get; private set; }

        internal int Deletes { get; private set; }

        public bool Any(out string? reason)
        {
            Reads++;
            reason = Unreadable;
            return Unreadable is null && Held;
        }

        public string? DeleteAll()
        {
            Deletes++;
            return DeleteFails;
        }
    }
}
