using System.Text;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Xunit;

namespace Keypaste.Core.Tests.Removal;

/// <summary>
/// <c>keypaste uninstall</c> asks the app installed beside it about keypaste's Windows Hello key, and reads only the app's
/// exit code and reason, with a runner that answers as each test decides, so no test starts the app or reaches Windows Hello.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WindowsHelloKeyThroughAppTests
{
    // A name alone, so the reason reads the same where the tests run as on Windows.
    private const string _app = "keypaste-app.exe";

    [Fact]
    public void Only_a_command_with_the_app_beside_it_reaches_the_key()
    {
        var folder = Path.Combine(Path.GetTempPath(), "keypaste");
        var app = Path.Combine(Path.GetFullPath(folder), "keypaste-app.exe");

        Assert.Equal(app, WindowsHelloKeyThroughApp.Beside(folder, new AnsweringApp(0), path => path == app)?.App);
        Assert.Null(WindowsHelloKeyThroughApp.Beside(folder, new AnsweringApp(0), _ => false));
    }

    [Theory]
    [InlineData(KeyThroughApp.PresentOrGone, WindowsHelloKeyPresence.Present)]
    [InlineData(KeyThroughApp.Absent, WindowsHelloKeyPresence.Absent)]
    public void Reading_asks_the_app_with_its_flag_and_reads_its_exit_code(int exitCode, WindowsHelloKeyPresence expected)
    {
        var runner = new AnsweringApp(exitCode);

        var reading = new WindowsHelloKeyThroughApp(_app, runner).Read();

        Assert.Equal(new WindowsHelloKeyReading(expected), reading);
        Assert.Equal(_app, runner.Program);
        Assert.Equal(["--windows-hello-key", "read"], runner.Arguments);
    }

    [Fact]
    public void A_read_the_app_could_not_answer_is_unknown_with_the_apps_reason()
    {
        var reading = new WindowsHelloKeyThroughApp(_app, new AnsweringApp(KeyThroughApp.Failed, "Windows Hello answered UnknownError\r\n")).Read();

        Assert.Equal(new WindowsHelloKeyReading(WindowsHelloKeyPresence.Unknown, "Windows Hello answered UnknownError"), reading);
    }

    [Theory]
    [InlineData(false, -1, "", _app + " could not be started")]
    [InlineData(true, -1, "timed out", "keypaste-app.exe did not answer in time")]
    [InlineData(true, 134, "", "keypaste-app.exe exited 134")]
    [InlineData(true, 1, "", "keypaste-app.exe exited 1")]
    [InlineData(true, -532462766, "", "keypaste-app.exe exited -532462766")]
    [InlineData(true, KeyThroughApp.Failed, "  ", "keypaste-app.exe exited 2")]
    public void An_app_that_did_not_start_or_answer_leaves_the_key_unknown_and_undeleted(bool found, int exitCode, string said, string reason)
    {
        var key = new WindowsHelloKeyThroughApp(_app, new AnsweringApp(exitCode, said, found));

        Assert.Equal(new WindowsHelloKeyReading(WindowsHelloKeyPresence.Unknown, reason), key.Read());
        Assert.Equal(reason, key.Delete());
    }

    [Fact]
    public void Deleting_asks_the_app_and_is_done_only_when_it_says_the_key_is_gone()
    {
        var runner = new AnsweringApp(KeyThroughApp.PresentOrGone);

        Assert.Null(new WindowsHelloKeyThroughApp(_app, runner).Delete());
        Assert.Equal(["--windows-hello-key", "delete"], runner.Arguments);

        Assert.Equal("Windows Hello still holds it", new WindowsHelloKeyThroughApp(_app, new AnsweringApp(KeyThroughApp.Failed, "Windows Hello still holds it")).Delete());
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
