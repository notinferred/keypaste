using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Keypaste.Core.Linking;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>
/// Settings keeps what is read or copied whole: General's line for a terminal, with its label, and About. About keeps every row's label whole with an update ready, both with Install updates automatically free and
/// held off by Check for updates automatically being off; the reason it is held off is that row's value, as A31 draws it.
/// </summary>
/// <remarks>The mutation it must fail: a label column narrower than the design's 220, which cuts Install updates automatically.</remarks>
[Trait("Level", "UI")]
public sealed class UpdateSettingsLayoutTests
{
    [Fact]
    public Task Every_about_label_stays_whole_with_an_update_ready_and_with_installing_held_off() => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        var preferences = new DesktopPreferences(home.Path);
        using var updater = new QuitIntoUpdateTests.ReadyUpdater();
        using var updates = new AppUpdates(updater, preferences, new ManualClock(AppClock.Start), action => action());
        using var settings = new SettingsViewModel(session, home.Path, preferences, new FakeVaultFilePicker()) { Updates = updates, Section = SettingsSectionChoice.About };
        await updates.CheckNowCommand.ExecuteAsync(null);
        var window = new MainWindow { Width = 1280, Height = 1900 };
        window.FindControl<ContentControl>("Root")!.Content = new SettingsView { DataContext = settings };
        window.Show();
        WindowInput.Drain();

        try
        {
            Assert.Empty(CutLabels(window));
            Assert.False(HeldOffShows(window));

            settings.CheckForUpdates = false;
            WindowInput.Drain();

            Assert.Empty(CutLabels(window));
            Assert.True(HeldOffShows(window));
            Assert.False(window.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle => toggle.Name == "InstallUpdates").IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>The line for a person without an administrator's password is one to read and copy, so neither it nor its label is cut at any width.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task The_terminal_line_and_its_label_are_read_whole(int width) => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var settings = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path), new FakeVaultFilePicker())
        {
            CliLink = FakeCliLink.At(CliLinkState.Absent),
            CliProgram = "/Applications/keypaste.app/Contents/MacOS/keypaste",
        };
        var window = new MainWindow { Width = width, Height = 1900 };
        window.FindControl<ContentControl>("Root")!.Content = new SettingsView { DataContext = settings };
        window.Show();
        WindowInput.Drain();

        try
        {
            var line = window.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "CliPathLine");
            var row = line.FindLogicalAncestorOfType<FieldRow>()!;

            // Only macOS offers the row; its layout is the same on every system.
            row.IsVisible = true;
            WindowInput.Drain();

            Assert.Empty(CutLabels(window));
            Assert.True(row.LabelElement!.TextLayout.TextLines.Count > 1, "the label fitted on one line, so it proves nothing");
            Assert.DoesNotContain(line.TextLayout.TextLines, part => part.HasCollapsed);
            Assert.True(line.TextLayout.WidthIncludingTrailingWhitespace <= line.Bounds.Width + 1, "the line runs past its column");

            foreach (var text in new[] { line, row.LabelElement! })
            {
                var top = text.TranslatePoint(default, row)!.Value.Y;
                Assert.True(top >= 8 && top + text.Bounds.Height <= row.Bounds.Height - 8, $"{text.Name} stands at {top} of {row.Bounds.Height}, too near the row's edge");
            }

            var single = window.GetVisualDescendants().OfType<FieldRow>().Single(other => other.IsEffectivelyVisible && other.Label == Keypaste.Desktop.Resources.Strings.TextSize);
            Assert.Equal(38, single.Bounds.Height, 1.0);
        }
        finally
        {
            window.Close();
        }
    });

    private static bool HeldOffShows(Window window) =>
        window.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "InstallUpdatesNeedsChecks").IsEffectivelyVisible;

    private static List<string> CutLabels(Window window) =>
        [.. window.GetVisualDescendants().OfType<FieldRow>()
            .Where(row => row.IsEffectivelyVisible)
            .SelectMany(row => row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Name == "Label" && text.IsEffectivelyVisible))
            .Where(label => label.TextLayout.TextLines.Any(line => line.HasCollapsed))
            .Select(label => label.Text ?? string.Empty)];
}
