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
    [GeneratedRegex(@"\bDispatcher\s*\.UIThread\s*\.Post\b")]
    private static partial Regex Posts();

    [GeneratedRegex(@"CreateTimer\(\s*\w+\s*=>\s*\{?\s*Dispatcher\s*\.UIThread\b")]
    private static partial Regex PostsFromATimer();

    /// <summary>The mutation that must fail it: <c>action => Dispatcher.UIThread.Post(action)</c> handed to a view model.</summary>
    [Fact]
    public void Nothing_outside_the_views_and_controls_posts_to_the_window_itself() =>
        Assert.DoesNotContain(Sources(), file => !IsDrawn(file) && Posts().IsMatch(File.ReadAllText(file)));

    /// <summary>The mutation that must fail it: <c>CreateTimer(_ => Dispatcher.UIThread.Post(...))</c> in a control.</summary>
    [Fact]
    public void No_timer_posts_to_the_window_itself() =>
        Assert.DoesNotContain(Sources(), file => PostsFromATimer().IsMatch(File.ReadAllText(file)));

    [Theory]
    [InlineData("new Shell(action => Dispatcher.UIThread.Post(action));", true, false)]
    [InlineData("clock.CreateTimer(\n    _ => Dispatcher.UIThread.Post(() => Hide()), null, after, after);", true, true)]
    [InlineData("clock.CreateTimer(_ => UiThread.Post(Hide), null, after, after);", false, false)]
    public void The_rules_find_the_direct_call(string code, bool posts, bool fromATimer)
    {
        Assert.Equal(posts, Posts().IsMatch(code));
        Assert.Equal(fromATimer, PostsFromATimer().IsMatch(code));
    }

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
