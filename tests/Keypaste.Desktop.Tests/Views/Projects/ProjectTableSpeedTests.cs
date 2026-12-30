using System.Diagnostics;
using Avalonia.Headless;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>How long a person waits for a project's table, timed in a process of its own, as what other tests leave in memory slows it.</summary>
[Trait("Level", "UI")]
[Trait("Needs", "Alone")]
public sealed class ProjectTableSpeedTests(ITestOutputHelper output)
{
    /// <summary>The time a person waits, best of three so a busy machine's pause isn't counted as the app's.</summary>
    [Fact]
    public Task Five_hundred_keys_in_five_environments_open_in_under_a_second() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-table-speed-", vault =>
        {
            ProjectTableSample.Fill(vault);
            ProjectTableSample.FillLarge(vault, "large", 500);
        });
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        List<double> taken = [];

        for (var time = 0; time < 3; time++)
        {
            projects.OpenCommand.Execute(ProjectTableSample.Billing);
            Draw(shell);
            var started = Stopwatch.GetTimestamp();
            projects.OpenCommand.Execute("large");
            Draw(shell);
            taken.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Assert.Equal(500, projects.OpenProject!.Table.Rows.Count);
        }

        output.WriteLine($"500 keys in 5 environments opened in {string.Join(", ", taken.Select(ms => $"{ms:0} ms"))}");

        // Half a second is the goal.
        Assert.True(taken.Min() < 1000, $"it took {string.Join(", ", taken.Select(ms => $"{ms:0} ms"))}");
    });

    /// <summary>
    /// How long a cell takes to open doesn't grow with the number of keys. Both tables are timed in turns on one machine, so its speed counts for
    /// both alike, and by their middle opening of 25: thirteen slow ones would have to fall on one table to move it.
    /// </summary>
    [Fact]
    public Task A_cell_opens_as_fast_with_five_hundred_keys_as_with_forty() => HeadlessSession.On(() =>
    {
        const int rounds = 5;
        const double mostGrowth = 1.3;
        const double longest = 200;

        using var shell = new RenderedShell("keypaste-cell-speed-", vault =>
        {
            ProjectTableSample.FillLarge(vault, "small", 40);
            ProjectTableSample.FillLarge(vault, "large", 500);
        });
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        List<double> small = [];
        List<double> large = [];

        for (var round = 0; round < rounds; round++)
        {
            Time("small", small);
            Time("large", large);
        }

        Assert.Equal((25, 25), (small.Count, large.Count));
        var growth = Middle(large) / Middle(small);
        var said = $"a cell opened in {Middle(large):0} ms with 500 keys and {Middle(small):0} ms with 40, {growth:0.00} times as long; every opening: {Each(large)} / {Each(small)}";
        output.WriteLine(said);
        Assert.True(growth <= mostGrowth, said);
        Assert.True(Middle(large) <= longest, said);

        void Time(string project, List<double> taken)
        {
            projects.OpenCommand.Execute(project);
            Draw(shell);
            var table = projects.OpenProject!.Table;

            foreach (var environment in table.Shown)
            {
                var cell = shell.Window.TableCell(table.Rows[3].Name, environment).Cell!;

                // Memory left from the openings before is cleared here, or its clearing falls on whichever opening comes next.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var started = Stopwatch.GetTimestamp();
                table.BeginEdit(cell);
                Draw(shell);
                taken.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                Assert.Same(cell, table.Editing);
                table.EndEdit();
                Draw(shell);
            }
        }

        static double Middle(List<double> taken) => taken.Order().ElementAt(taken.Count / 2);

        static string Each(List<double> taken) => string.Join(" ", taken.Select(ms => $"{ms:0}"));
    });

    /// <summary>Copying reads the vault once, not once for each key, so a whole environment is copied before a person notices.</summary>
    [Fact]
    public Task Five_hundred_values_are_copied_in_under_a_second() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-speed-", vault => ProjectTableSample.FillLarge(vault, "large", 500));
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute("large");
        var project = projects.OpenProject!;
        Assert.Null(project.Table.CreateAsync("qa").Finish());
        project.BeginCopyValuesCommand.Execute(null);
        var started = Stopwatch.GetTimestamp();
        project.CopyingValues!.ConfirmCommand.Execute(null);
        var taken = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        output.WriteLine($"500 values copied in {taken:0} ms");
        Assert.Equal(500, project.Table.ChangeCount);
        Assert.True(taken < 1000, $"it took {taken:0} ms");
    });

    private static void Draw(RenderedShell shell)
    {
        RenderedShell.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = shell.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
