using System.Text;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Xunit;

namespace Keypaste.Core.Tests.Removal;

/// <summary>
/// <c>keypaste uninstall</c> asks the app of the Mac bundle it is inside about the Touch ID keys a crash left, and reads only the
/// app's exit code and reason, with a runner that answers as each test decides, so no test starts the app or reaches the keychain.
/// </summary>
[Trait("Level", "Unit")]
public sealed class TouchIdKeysThroughAppTests
{
    // A name alone, so the reason reads the same wherever the tests run.
    private const string _app = "keypaste-app";

    [Fact]
    public void Only_a_command_inside_a_bundle_with_the_app_reaches_the_keys()
    {
        var macOs = Path.Combine(Path.GetTempPath(), "keypaste.app", "Contents", "MacOS");
        var app = Path.Combine(Path.GetFullPath(macOs), "keypaste-app");

        Assert.Equal(app, TouchIdKeysThroughApp.Beside(macOs, new AnsweringApp(0), path => path == app)?.App);
        Assert.Null(TouchIdKeysThroughApp.Beside(macOs, new AnsweringApp(0), _ => false));
        Assert.Null(TouchIdKeysThroughApp.Beside(Path.Combine(Path.GetTempPath(), "bin"), new AnsweringApp(0), _ => true));
    }

    [Theory]
    [InlineData(KeyThroughApp.PresentOrGone, true)]
    [InlineData(KeyThroughApp.Absent, false)]
    public void Reading_asks_the_app_with_its_flag_and_reads_its_exit_code(int exitCode, bool expected)
    {
        var runner = new AnsweringApp(exitCode);

        Assert.Equal(expected, new TouchIdKeysThroughApp(_app, runner).Any(out var reason));
        Assert.Null(reason);
        Assert.Equal(_app, runner.Program);
        Assert.Equal(["--touch-id-keys", "read"], runner.Arguments);
    }

    [Theory]
    [InlineData(false, -1, "", _app + " could not be started")]
    [InlineData(true, -1, "timed out", "keypaste-app did not answer in time")]
    [InlineData(true, KeyThroughApp.Failed, "the keychain refused, status -25291\n", "the keychain refused, status -25291")]
    [InlineData(true, 134, "", "keypaste-app exited 134")]
    [InlineData(true, 1, "", "keypaste-app exited 1")]
    public void An_app_that_did_not_start_or_answer_reads_as_unchecked_and_deletes_nothing(bool found, int exitCode, string said, string reason)
    {
        var keys = new TouchIdKeysThroughApp(_app, new AnsweringApp(exitCode, said, found));

        Assert.False(keys.Any(out var unread));
        Assert.Equal(reason, unread);
        Assert.Equal(reason, keys.DeleteAll());
    }

    [Fact]
    public void Deleting_asks_the_app_and_is_done_only_when_it_says_none_is_left()
    {
        var runner = new AnsweringApp(KeyThroughApp.PresentOrGone);

        Assert.Null(new TouchIdKeysThroughApp(_app, runner).DeleteAll());
        Assert.Equal(["--touch-id-keys", "delete"], runner.Arguments);

        Assert.Equal("the keychain refused, status -25308", new TouchIdKeysThroughApp(_app, new AnsweringApp(KeyThroughApp.Failed, "the keychain refused, status -25308")).DeleteAll());
    }

    /// <summary>An app that answers every start with one exit code and reason, and records what it was started with.</summary>
    private sealed class AnsweringApp(int exitCode, string said = "", bool found = true) : IProcessRunner
    {
        internal string? Program { get; private set; }

        internal string[] Arguments { get; private set; } = [];

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Program = fileName;
            Arguments = [.. arguments];
            return new ProcessResult(found, exitCode, string.Empty, said);
        }
    }
}
