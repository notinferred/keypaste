using System.Text.Json;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The app's Agents screen and cards as <c>tests/Keypaste.AppDriver desk</c> draws them, answered as a person answers them and on a clock
/// that moves only when the test says so.
/// </summary>
internal sealed class AgentDeskApp : IDisposable
{
    private readonly RunningProcess _desk;
    private int _said;

    private AgentDeskApp(RunningProcess desk) => _desk = desk;

    internal static AgentDeskApp Open(AgentHome home)
    {
        var environment = home.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        environment["KEYPASTE_DRIVER_KEYPASTE"] = Built.Keypaste;
        var app = new AgentDeskApp(RunningProcess.Start(Built.AppDriver, environment, "desk", home.Vault));
        Assert.Equal("serving", app.Next());
        return app;
    }

    /// <summary>Everything the app printed, to show a value never reached the screen.</summary>
    internal string Transcript => string.Join('\n', _desk.Output.Concat(_desk.Error));

    /// <summary>Does one thing a person does, and returns what the windows then say, a line for each block of text.</summary>
    internal string Do(string act)
    {
        _desk.Send(act);
        var said = Next();
        Assert.False(said.StartsWith("refused ", StringComparison.Ordinal), $"'{act.Split(' ')[0]}' was {said}\n{string.Join('\n', _desk.Error)}");
        return said;
    }

    /// <summary>Waits until a card asks <paramref name="question"/>, and returns every line it shows.</summary>
    internal string[] Card(string question) => Lines("card", lines => lines.Contains(question), $"a card asking '{question}'");

    /// <summary>Waits until a card asks <paramref name="question"/>, and holds it to showing <paramref name="lines"/> and nothing else.</summary>
    internal void Card(string question, params string[] lines) => Shows([question, .. lines], Card(question), "the card");

    /// <summary>Waits until the notice of a save shows, and holds it to showing <paramref name="lines"/> and nothing else.</summary>
    internal void Saved(params string[] lines) => Shows(lines, Lines("saved", shown => shown.Length > 0, "a notice that a key was saved"), "the notice");

    private static void Shows(string[] expected, string[] shown, string what) =>
        Assert.True(
            expected.Order(StringComparer.Ordinal).SequenceEqual(shown.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            $"{what} should show:\n{string.Join('\n', expected)}\nand shows:\n{string.Join('\n', shown)}");

    /// <summary>Waits until no card is up.</summary>
    internal void NoCard() => Lines("card", lines => lines.Length == 0, "no card");

    /// <summary>Waits until <paramref name="count"/> requests are in the waiting list, and returns a line for each.</summary>
    internal string[] Waiting(int count) => Lines("waiting", lines => lines.Length == count, $"{count} requests in the waiting list");

    /// <summary>Waits until Agents lists a row that says <paramref name="text"/>, and returns every row; Agents is read again every two seconds of the app's clock.</summary>
    internal string[] Agents(string text)
    {
        string[] rows = [];

        for (var reading = 0; reading < 10; reading++)
        {
            Do("clock 2");
            rows = Do("agents").Split('\n', StringSplitOptions.RemoveEmptyEntries);

            if (rows.Any(row => row.Contains(text, StringComparison.Ordinal)))
            {
                return rows;
            }

            TestContext.Current.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(200));
        }

        Assert.Fail($"Agents never listed '{text}'; it lists:\n{string.Join('\n', rows)}");
        return rows;
    }

    private string[] Lines(string act, Func<string[], bool> holds, string wanted)
    {
        string[] lines = [];
        Core.Tests.Eventually.Holds(
            () => holds(lines = Do(act).Split('\n', StringSplitOptions.RemoveEmptyEntries)),
            RunningProcess.Wait,
            () => $"the app never showed {wanted}; it shows:\n{string.Join('\n', lines)}\nand printed:\n{string.Join('\n', _desk.Error)}");
        return lines;
    }

    private string Next() => JsonElement.Parse(_desk.WaitForOutput("^\"", ++_said)).GetString()!;

    public void Dispose()
    {
        _desk.CloseInput();
        _desk.WaitForExit();
        _desk.Dispose();
    }
}
