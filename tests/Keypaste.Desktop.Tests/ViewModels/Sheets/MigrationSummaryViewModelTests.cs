using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.Views.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Sheets;

/// <summary>
/// The migration summary (screen 3A): one group per outcome, each folder a row with its project or reason at the end,
/// a folder that loaded another stage told how to pick it again, and Done its only answer besides Open Projects.
/// </summary>
[Trait("Level", "UI")]
public sealed class MigrationSummaryViewModelTests
{
    private static readonly string _home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The summary screen 3A shows: three folders sealed, one now loading dev, two left alone and one waiting.</summary>
    internal static MigrationSummaryViewModel Picked() => new("Personal", new ProjectsJsonMigrationResult(
        [
            new MigratedFolder(Code("myapp"), "myapp", null, false, false, false),
            new MigratedFolder(Code("api"), "api", null, true, false, false),
            new MigratedFolder(Code("site"), "site", null, false, false, true),
            new MigratedFolder(Code("billing"), "billing", "staging", false, false, false),
        ],
        [
            new LeftFolder(Code("legacy"), "legacy", "its file names project legacy-old", false),
            new LeftFolder(Code("tools"), "tools", "its file holds item references", false),
        ],
        [new WaitingFolder(Path.Combine(_home, "work", "infra"), "infra", Path.Combine(_home, "Work.kdbx"))],
        Renamed: true));

    [Fact]
    public void Each_outcome_is_a_group_with_its_count_and_each_row_says_its_project_or_why()
    {
        var summary = Picked();

        Assert.Equal("keypaste 1.0.1 moved Personal's project folders from this computer's list into each folder's .env.keypaste.", summary.Line);
        Assert.Equal("Sealed and allowed · 3", summary.SealedHeading);
        Assert.Equal(
            [new MigrationSummaryRow(Shown("code", "myapp"), "myapp", null), new MigrationSummaryRow(Shown("code", "api"), "api · header added", null), new MigrationSummaryRow(Shown("code", "site"), "site · didn't load on its own", null)],
            summary.Sealed);
        Assert.Equal("Now loads dev · 1", summary.NowDevHeading);
        Assert.Equal(new MigrationSummaryRow(Shown("code", "billing"), "billing", "It loaded staging. In that folder, keypaste stage staging picks it again.", "keypaste stage staging"), Assert.Single(summary.NowDev));
        Assert.Equal("Left alone · 2", summary.LeftHeading);
        Assert.Equal(["its file names project legacy-old", "its file holds item references"], summary.Left.Select(row => row.End));
        Assert.Equal(new MigrationSummaryRow(Shown("work", "infra"), "vault Work · sealed when you unlock it", null), Assert.Single(summary.Waiting));
        Assert.Equal("The old list stays as projects.json.1.0.0 until the next release.", summary.KeptNote);
    }

    [Fact]
    public void An_adopted_file_whose_references_named_another_stage_is_under_now_loads_dev_naming_that_stage()
    {
        var summary = new MigrationSummaryViewModel("Personal", new ProjectsJsonMigrationResult([new MigratedFolder(Code("billing"), "billing", "staging", true, true, false)], [], [], Renamed: false));

        Assert.Empty(summary.Sealed);
        var row = Assert.Single(summary.NowDev);
        Assert.StartsWith("billing · header added", row.End, StringComparison.Ordinal);
        Assert.Equal("It loaded staging. In that folder, keypaste stage staging picks it again.", row.Helper);
    }

    [Fact]
    public void A_group_with_no_folder_is_not_shown_and_the_kept_list_is_named_only_once_renamed()
    {
        var summary = new MigrationSummaryViewModel("Personal", new ProjectsJsonMigrationResult([new MigratedFolder(Code("myapp"), "myapp", null, false, false, false)], [], [], Renamed: false));

        Assert.True(summary.HasSealed);
        Assert.False(summary.HasNowDev || summary.HasLeft || summary.HasWaiting || summary.HasKeptNote);
    }

    [Fact]
    public Task The_window_shows_the_groups_and_Done_closes_it_while_Open_Projects_opens_Projects() =>
        HeadlessSession.On(() =>
        {
            var opened = 0;
            var window = new MigrationSummaryWindow(Picked(), () => opened++);
            window.Show();
            window.CaptureRenderedFrame();

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
            Assert.Contains("Project folders now link by a sealed file", texts);
            Assert.Contains("Now loads dev · 1", texts);
            Assert.Contains(Shown("code", "billing"), texts);
            Assert.Contains("vault Work · sealed when you unlock it", texts);
            var marks = window.GetVisualDescendants().OfType<KpIcon>().Where(icon => icon.IsEffectivelyVisible && icon.Classes.Contains("migration-mark"));
            Assert.Equal(["check", "check", "check", "alert-triangle"], marks.Select(icon => icon.Icon));
            Assert.Equal(["Open Projects", "Done"], window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).Select(button => button.Content as string));

            Press(window.FindControl<Button>("MigrationOpenProjects")!);
            Assert.Equal(1, opened);
            Assert.False(window.IsVisible);

            var again = new MigrationSummaryWindow(Picked(), null);
            again.Show();
            Assert.False(again.FindControl<Button>("MigrationOpenProjects")!.IsVisible);
            Press(again.FindControl<Button>("MigrationDone")!);
            Assert.False(again.IsVisible);
        });

    private static void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static string Code(string name) => Path.Combine(_home, "code", name);

    private static string Shown(string parent, string name) => Path.Combine("~", parent, name);
}
