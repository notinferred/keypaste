using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Work handed to the window from a timer or another thread goes through <c>UiThread</c>: <c>Dispatcher.UIThread</c>, read while no app is
/// set up, makes its reader the window's thread, and every screen test after it fails to start.
/// </summary>
/// <remarks>A view or a control that posts from its own events is on that thread already, so those folders are held to their timers alone.</remarks>
[Trait("Level", "Rules")]
public sealed partial class WindowThreadSourceRulesTests
{
    /// <summary>Reading either gives the thread away, whatever is then called on it.</summary>
    [GeneratedRegex(@"\bDispatcher\s*\.\s*(UIThread|CurrentDispatcher)\b")]
    private static partial Regex Reads();

    /// <summary>A clock's or a system's timer that is started with anything but a direct call of <c>UiThread</c>, which is the one form that is seen to be safe.</summary>
    [GeneratedRegex(@"(\bCreateTimer|\bnew\s+(System\.Threading\.)?Timer)\s*\((?!\s*(static\s+)?(\w+|\(\s*\w+\s*\))\s*=>\s*UiThread\s*\.\s*\w+\()")]
    private static partial Regex TimersOfTheirOwn();

    [GeneratedRegex(@"(?<!:)//.*")]
    private static partial Regex Comments();

    /// <summary>The mutation that must fail it: <c>action => Dispatcher.UIThread.Post(action)</c> handed to a view model.</summary>
    [Fact]
    public void Nothing_outside_the_views_and_controls_reads_the_windows_thread_itself() =>
        Assert.DoesNotContain(Sources(), file => !IsDrawn(file) && ReadsIt(File.ReadAllText(file)));

    /// <summary>The mutation that must fail it: <c>CreateTimer(_ => Dispatcher.UIThread.Post(...))</c> in a control.</summary>
    [Fact]
    public void A_views_or_controls_timer_calls_the_window_through_UiThread_alone() =>
        Assert.DoesNotContain(Sources(), file => IsDrawn(file) && TimesItself(File.ReadAllText(file)));

    [Theory]
    [InlineData("new Shell(action => Dispatcher.UIThread.Post(action));")]
    [InlineData("await Dispatcher.UIThread.InvokeAsync(Clear, DispatcherPriority.Send);")]
    [InlineData("Dispatcher.UIThread.Invoke(Clear);")]
    [InlineData("var window = Dispatcher.UIThread;")]
    [InlineData("Avalonia.Threading.Dispatcher\n    .UIThread\n    .Post(Clear);")]
    [InlineData("Dispatcher.CurrentDispatcher.Post(Clear);")]
    public void Each_way_to_read_the_windows_thread_is_found(string code) => Assert.True(ReadsIt(code));

    [Theory]
    [InlineData("UiThread.Post(Clear);")]
    [InlineData("Application.Current?.Dispatcher.Post(Clear);")]
    [InlineData("/// <c>Dispatcher.UIThread</c>, read while no app is set up")]
    public void What_reads_the_running_app_or_only_names_the_thread_is_not(string code) => Assert.False(ReadsIt(code));

    [Theory]
    [InlineData("clock.CreateTimer(_ => Dispatcher.UIThread.Post(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer(\n    _ => Dispatcher.UIThread.Post(() => Hide()), null, after, after);")]
    [InlineData("clock.CreateTimer(static _ => Dispatcher.UIThread.Post(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer((_) => Dispatcher.UIThread.Post(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer(_ => Dispatcher.UIThread.InvokeAsync(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer(_ => Dispatcher.CurrentDispatcher.Post(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer(_ => { _ticks++; Dispatcher.UIThread.Post(Hide); }, null, after, after);")]
    [InlineData("clock.CreateTimer(OnTick, null, after, after);")]
    [InlineData("new Timer(OnTick, null, after, after);")]
    [InlineData("new System.Threading.Timer(_ => Dispatcher.UIThread.Post(Hide), null, after, after);")]
    public void Each_timer_that_could_read_the_windows_thread_is_found(string code) => Assert.True(TimesItself(code));

    [Theory]
    [InlineData("clock.CreateTimer(_ => UiThread.Post(Hide), null, after, after);")]
    [InlineData("clock.CreateTimer(\n    static _ => UiThread.PostAfterInput(() => Hide()), null, after, after);")]
    public void A_timer_that_calls_UiThread_is_not(string code) => Assert.False(TimesItself(code));

    private static bool ReadsIt(string code) => Reads().IsMatch(Comments().Replace(code, string.Empty));

    private static bool TimesItself(string code) => TimersOfTheirOwn().IsMatch(Comments().Replace(code, string.Empty));

    private static bool IsDrawn(string file) =>
        Path.GetRelativePath(App(), file).Split(Path.DirectorySeparatorChar)[0] is "Views" or "Controls";

    private static List<string> Sources()
    {
        var sources = new DirectoryInfo(App()).EnumerateDirectories()
            .Where(folder => folder.Name is not ("bin" or "obj"))
            .SelectMany(folder => folder.EnumerateFiles("*.cs", SearchOption.AllDirectories))
            .Concat(new DirectoryInfo(App()).EnumerateFiles("*.cs"))
            .Select(file => file.FullName)
            .ToList();
        Assert.Contains(sources, file => Path.GetFileName(file) == "UiThread.cs");
        return sources;
    }

    private static string App() => Path.Combine(RepoRoot(), "src", "Keypaste.Desktop");

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Could not locate keypaste.app.slnx above '{AppContext.BaseDirectory}'.");
    }
}
