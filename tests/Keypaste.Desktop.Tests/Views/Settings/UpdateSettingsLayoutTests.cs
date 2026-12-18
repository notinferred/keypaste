using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>
/// Settings › About keeps every row's label whole with an update ready, both with Install updates automatically free and
/// held off by Check for updates automatically being off; the reason it is held off gets a row of its own.
/// </summary>
/// <remarks>The mutation it must fail: a value in a switch's row, which narrows its label to the label column and cuts it.</remarks>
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

    private static bool HeldOffShows(Window window) =>
        window.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "InstallUpdatesNeedsChecks").FindLogicalAncestorOfType<FieldRow>()!.IsVisible;

    private static List<string> CutLabels(Window window) =>
        [.. window.GetVisualDescendants().OfType<FieldRow>()
            .Where(row => row.IsEffectivelyVisible)
            .SelectMany(row => row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Name == "Label" && text.IsEffectivelyVisible))
            .Where(label => label.TextLayout.TextLines.Any(line => line.HasCollapsed))
            .Select(label => label.Text ?? string.Empty)];
}
