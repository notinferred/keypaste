using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>Settings › About's build and legal rows, and This vault's Location row, which opens the folder the vault is in.</summary>
[Trait("Level", "UI")]
public sealed class AboutRowsTests
{
    [Theory]
    [InlineData("ReadTerms", "Terms of use")]
    [InlineData("ReadPrivacy", "Privacy notice")]
    [InlineData("ReadLicences", "Licences")]
    public Task A_legal_row_opens_its_text_and_Escape_gives_the_keyboard_back(string row, string name) => Shown(SettingsSectionChoice.About, (window, _, _) =>
    {
        var button = Named<Button>(window, row);
        WindowInput.Tap(window, button);

        var reader = Assert.IsType<LegalTextWindow>(Assert.Single(window.OwnedWindows));
        Assert.Equal(name, reader.Title);
        Assert.True(Named<ScrollViewer>(reader, "LegalText").IsFocused);

        WindowInput.Escape(reader);
        Assert.Empty(window.OwnedWindows);
        Assert.True(button.IsFocused);
    });

    /// <summary>The licences are thousands of paragraphs: only those in view are built, and the last is still reached.</summary>
    [Fact]
    public Task The_licences_build_what_is_in_view_and_scroll_to_their_end() => Shown(SettingsSectionChoice.About, (window, _, _) =>
    {
        WindowInput.Tap(window, Named<Button>(window, "ReadLicences"));
        var reader = Assert.IsType<LegalTextWindow>(Assert.Single(window.OwnedWindows));
        Assert.InRange(Paragraphs(reader).Count, 1, 100);
        Assert.Contains(LegalText.Copyright, Paragraphs(reader));

        var text = Named<ScrollViewer>(reader, "LegalText");

        // The panel guesses the height of what it has not built, so the end moves as it is neared.
        for (var i = 0; i < 20 && !Paragraphs(reader).Contains(LegalText.Licences.Blocks[^1].Text); i++)
        {
            text.ScrollToEnd();
            WindowInput.Drain();
        }

        Assert.Contains(LegalText.Licences.Blocks[^1].Text, Paragraphs(reader));
        Assert.InRange(Paragraphs(reader).Count, 1, 100);
        reader.Close();
    });

    /// <summary>A lock takes the screen away, and a text left over the unlock screen would hold the window.</summary>
    [Fact]
    public Task A_text_closes_with_its_screen() => Shown(SettingsSectionChoice.About, (window, _, _) =>
    {
        WindowInput.Tap(window, Named<Button>(window, "ReadPrivacy"));
        Assert.Single(window.OwnedWindows);

        window.Content = null;
        WindowInput.Drain();

        Assert.Empty(window.OwnedWindows);
    });

    [Fact]
    public Task Build_shows_the_commit_the_copy_was_built_from_and_is_left_out_where_none_was_recorded() => Shown(SettingsSectionChoice.About, (window, _, _) =>
    {
        var row = window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == "Build");

        Assert.Equal(CoreInfo.Commit is not null, row.IsEffectivelyVisible);
        Assert.Equal(CoreInfo.Commit, Named<SelectableTextBlock>(window, "BuildCommit").Text);
    });

    [Theory]
    [InlineData(nameof(DesktopSystem.MacOS), "Show in Finder")]
    [InlineData(nameof(DesktopSystem.Windows), "Show in File Explorer")]
    [InlineData(nameof(DesktopSystem.Linux), "Show in folder")]
    public async Task Location_opens_the_vaults_folder_in_the_systems_words(string system, string words)
    {
        var before = DrawnSystem.Current;

        try
        {
            await Shown(SettingsSectionChoice.ThisVault, (window, vault, opened) =>
            {
                DrawnSystem.Current = Enum.Parse<DesktopSystem>(system);
                window.Content = new SettingsView { DataContext = ((Control)window.Content!).DataContext };
                WindowInput.Drain();
                var button = Named<Button>(window, "ShowInFolder");
                Assert.Equal(words, button.Content);

                WindowInput.Tap(window, button);

                Assert.Equal(vault, Assert.Single(opened));
            });
        }
        finally
        {
            DrawnSystem.Current = before;
        }
    }

    /// <summary>The shell asks for the vault's file to be shown, and opens nothing: not the file, which another app would take, nor the folder.</summary>
    [Fact]
    public Task The_shell_shows_the_file_and_opens_nothing() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        var web = new RecordingLauncher();
        using var shell = new ShellViewModel(session, fixture.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), web: web);
        shell.OpenSettings(SettingsSectionChoice.ThisVault);

        await Assert.IsType<SettingsViewModel>(shell.Content).ShowInFolderCommand.ExecuteAsync(null);

        Assert.Empty(web.Opened);
        Assert.Equal(fixture.Path_, Assert.Single(web.Shown));
    });

    private static List<string?> Paragraphs(Window reader) =>
        [.. reader.GetVisualDescendants().OfType<SelectableTextBlock>().Where(block => block.IsVisible).Select(block => block.Text)];

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static Task Shown(PlaceSection section, Action<Window, string, List<string>> body) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        List<string> shown = [];
        Task<bool> Show(string path)
        {
            shown.Add(path);
            return Task.FromResult(true);
        }

        using var settings = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Section = section, ShowFile = Show };
        var window = new Window { Width = 1280, Height = 800, Content = new SettingsView { DataContext = settings } };
        window.Show();
        WindowInput.Drain();

        try
        {
            body(window, fixture.Path_, shown);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class RecordingLauncher : IWebLauncher
    {
        internal List<Uri> Opened { get; } = [];

        internal List<string> Shown { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }

        public Task<bool> ShowFileAsync(string path)
        {
            Shown.Add(path);
            return Task.FromResult(true);
        }
    }
}
