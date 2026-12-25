using Avalonia.Controls;
using Keypaste.Core.Linking;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Shell;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>Settings and the CLI: linking the keypaste a terminal runs, and replacing another program only once the person confirms.</summary>
[Trait("Level", "UI")]
public sealed class CliLinkSettingsTests
{
    private const string _backup = FakeCliLink.Location + ".keypaste-backup";

    private readonly SaidNotices _said = new();

    [Fact]
    public void Without_a_link_the_row_is_not_offered()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path));

        Assert.False(screen.CliLinkSupported);
        Assert.False(screen.OffersCliLink);
        Assert.False(screen.OffersCliReplace);
        Assert.False(screen.LinkCliCommand.CanExecute(null));
        Assert.False(screen.BeginReplaceCliCommand.CanExecute(null));
        Assert.Equal(string.Empty, screen.CliLinkText);
    }

    [Fact]
    public async Task Link_links_once_and_then_reads_this_copy()
    {
        var link = FakeCliLink.At(CliLinkState.Absent);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        Assert.True(screen.CliLinkSupported);
        Assert.StartsWith($"Link this app's keypaste at {FakeCliLink.Location} so a terminal can run it.", screen.CliLinkText, StringComparison.Ordinal);
        Assert.True(screen.OffersCliLink);
        Assert.False(screen.OffersCliReplace);

        await screen.LinkCliCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.Equal(0, link.Replaces);
        Assert.Equal($"A terminal runs this app's keypaste from {FakeCliLink.Location}.", screen.CliLinkText);
        Assert.False(screen.OffersCliLink);
        Assert.False(screen.LinkCliCommand.CanExecute(null));
        Assert.Contains(FakeCliLink.Location, _said.Last, StringComparison.Ordinal);
    }

    /// <summary>The shell hook's line runs keypaste, so while a terminal finds none the row offers Link first and shows the line once linked.</summary>
    [Fact]
    public async Task The_shell_hook_row_offers_Link_first_while_a_terminal_finds_no_keypaste()
    {
        var link = FakeCliLink.At(CliLinkState.Absent);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        Assert.True(screen.ShellHookNeedsLink);
        Assert.False(screen.CopyShellHookCommand.CanExecute(null));
        Assert.Contains("Link the keypaste command", screen.ShellHookStatus, StringComparison.Ordinal);
        Assert.DoesNotContain(screen.ShellHookText, screen.ShellHookStatus, StringComparison.Ordinal);

        await screen.LinkCliCommand.PressAsync();

        Assert.False(screen.ShellHookNeedsLink);
        Assert.True(screen.CopyShellHookCommand.CanExecute(null));
        Assert.Equal(screen.ShellHookText, screen.ShellHookStatus);
    }

    [Fact]
    public void The_shell_hook_row_shows_its_line_where_a_terminal_already_finds_keypaste()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var linked = Screen(home, session, FakeCliLink.At(CliLinkState.ThisCopy));
        using var earlier = Screen(home, session, FakeCliLink.At(CliLinkState.Absent, earlierCopy: "/opt/homebrew/bin/keypaste"));
        using var installed = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path));

        foreach (var screen in new[] { linked, earlier, installed })
        {
            Assert.False(screen.ShellHookNeedsLink);
            Assert.Equal(screen.ShellHookText, screen.ShellHookStatus);
        }
    }

    /// <summary>Homebrew's cask links the app's own keypaste, so Settings says where a terminal runs it and offers no link of its own.</summary>
    [Fact]
    public void A_terminal_that_runs_this_copy_from_Homebrews_link_is_shown_as_linked()
    {
        const string Homebrew = "/opt/homebrew/bin/keypaste";
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, FakeCliLink.At(CliLinkState.Absent, thisCopyAt: Homebrew));

        Assert.Equal($"A terminal runs this app's keypaste from {Homebrew}.", screen.CliLinkText);
        Assert.False(screen.OffersCliLink);
        Assert.False(screen.LinkCliCommand.CanExecute(null));
        Assert.False(screen.ShellHookNeedsLink);
    }

    [Fact]
    public async Task Another_copys_link_is_named_and_Link_points_it_here()
    {
        var link = FakeCliLink.At(CliLinkState.OtherCopy, linkedTo: "/home/person/Applications/keypaste-old.AppImage");
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        Assert.Equal($"{FakeCliLink.Location} runs keypaste from /home/person/Applications/keypaste-old.AppImage.", screen.CliLinkText);
        Assert.True(screen.OffersCliLink);
        Assert.False(screen.OffersCliReplace);

        await screen.LinkCliCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.Equal($"A terminal runs this app's keypaste from {FakeCliLink.Location}.", screen.CliLinkText);
    }

    [Fact]
    public void The_PATH_note_shows_only_while_the_links_directory_is_off_PATH()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var onPath = Screen(home, session, FakeCliLink.At(CliLinkState.ThisCopy));
        using var offPath = Screen(home, session, FakeCliLink.At(CliLinkState.ThisCopy, onPath: false));

        Assert.False(onPath.HasCliLinkNote);
        Assert.True(offPath.HasCliLinkNote);
        Assert.StartsWith($"{Path.GetDirectoryName(FakeCliLink.Location)} is not on PATH yet.", offPath.CliLinkNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keypaste_a_terminal_may_find_first_is_named_and_the_link_is_never_reported_as_what_a_terminal_runs()
    {
        const string MacLink = "/usr/local/bin/keypaste";
        const string Earlier = "/Users/person/.local/bin/keypaste";
        var note = $"A terminal may run {Earlier} instead, if its folder comes before {Path.GetDirectoryName(MacLink)} on PATH. " +
            "Move or delete it so a terminal runs this app's keypaste.";
        var link = FakeCliLink.At(CliLinkState.Absent, location: MacLink, earlierCopy: Earlier);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        Assert.StartsWith($"Link this app's keypaste at {MacLink} so a terminal can run it.", screen.CliLinkText, StringComparison.Ordinal);
        Assert.Equal(note, screen.CliLinkNote);
        Assert.True(screen.OffersCliLink);

        await screen.LinkCliCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.Equal($"{MacLink} runs this app's keypaste.", screen.CliLinkText);
        Assert.Equal(note, screen.CliLinkNote);
        Assert.True(screen.HasCliLinkNote);
        Assert.False(screen.OffersCliLink);
    }

    [Fact]
    public void A_foreign_file_is_named_and_offered_Replace_never_Link()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var file = Screen(home, session, FakeCliLink.At(CliLinkState.Foreign));
        using var symlink = Screen(home, session, FakeCliLink.At(CliLinkState.Foreign, linkedTo: "/opt/other/bin/keypaste"));

        Assert.Equal($"{FakeCliLink.Location} is another program, not this app's keypaste.", file.CliLinkText);
        Assert.Equal($"{FakeCliLink.Location} is another program, not this app's keypaste. It links to /opt/other/bin/keypaste.", symlink.CliLinkText);

        foreach (var screen in new[] { file, symlink })
        {
            Assert.True(screen.OffersCliReplace);
            Assert.True(screen.BeginReplaceCliCommand.CanExecute(null));
            Assert.False(screen.OffersCliLink);
            Assert.False(screen.LinkCliCommand.CanExecute(null));
            Assert.False(screen.HasCliLinkNote);
        }
    }

    [Fact]
    public Task Replace_puts_Cancel_first() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, FakeCliLink.At(CliLinkState.Foreign));
        var window = new Window { Content = new SettingsView { DataContext = screen } };
        window.Show();

        screen.BeginReplaceCliCommand.Press();
        WindowInput.Drain();

        ConfirmationButtons.AssertCancelComesFirst(window);
        window.Close();
    });

    [Fact]
    public void Replace_only_asks_and_Cancel_closes_the_question_changing_nothing()
    {
        var link = FakeCliLink.At(CliLinkState.Foreign);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        screen.BeginReplaceCliCommand.Press();

        Assert.True(screen.IsConfirmingCliReplace);
        Assert.StartsWith(
            $"Replace {FakeCliLink.Location} with this app's keypaste? The file there now is kept as {_backup}.",
            screen.CliReplacePrompt,
            StringComparison.Ordinal);
        Assert.False(screen.BeginReplaceCliCommand.CanExecute(null));
        Assert.Equal(0, link.Replaces);
        Assert.Equal(0, link.Links);

        screen.CancelReplaceCliCommand.Press();

        Assert.False(screen.IsConfirmingCliReplace);
        Assert.False(screen.ConfirmReplaceCliCommand.CanExecute(null));
        Assert.True(screen.OffersCliReplace);
        Assert.Equal(0, link.Replaces);
        Assert.Equal(0, link.Links);
        Assert.Empty(_said.All);
    }

    [Fact]
    public async Task A_confirmed_Replace_replaces_once_and_names_where_the_old_file_is()
    {
        var link = FakeCliLink.At(CliLinkState.Foreign);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        Assert.False(screen.ConfirmReplaceCliCommand.CanExecute(null));
        screen.BeginReplaceCliCommand.Press();
        await screen.ConfirmReplaceCliCommand.PressAsync();

        Assert.Equal(1, link.Replaces);
        Assert.Equal(0, link.Links);
        Assert.False(screen.IsConfirmingCliReplace);
        Assert.Equal($"{FakeCliLink.Location} now runs this app's keypaste; the old file is {_backup}.", _said.Last);
        Assert.Equal($"A terminal runs this app's keypaste from {FakeCliLink.Location}.", screen.CliLinkText);
        Assert.False(screen.OffersCliReplace);
    }

    [Fact]
    public void A_taken_backup_offers_no_Replace_and_says_why()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, FakeCliLink.At(CliLinkState.Foreign, backupExists: true));

        Assert.False(screen.OffersCliReplace);
        Assert.False(screen.BeginReplaceCliCommand.CanExecute(null));
        Assert.False(screen.OffersCliLink);
        Assert.Equal(
            $"{_backup} already exists, so keypaste replaces nothing. Move or delete it to replace {FakeCliLink.Location}.",
            screen.CliLinkNote);
    }

    [Theory]
    [InlineData(CliLinkState.Absent)]
    [InlineData(CliLinkState.Foreign)]
    public void A_translocated_copy_offers_neither_and_says_why(CliLinkState state)
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, FakeCliLink.At(state, translocated: true));

        Assert.False(screen.OffersCliLink);
        Assert.False(screen.OffersCliReplace);
        Assert.False(screen.LinkCliCommand.CanExecute(null));
        Assert.False(screen.BeginReplaceCliCommand.CanExecute(null));
        Assert.StartsWith("This copy runs from the disk image or from a temporary copy macOS made,", screen.CliLinkNote, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CliLinkOutcome.Cancelled, null, null, "Nothing was linked.")]
    [InlineData(CliLinkOutcome.Refused, CliLinkRefusal.NotKeypaste, null, FakeCliLink.Location + " changed before keypaste linked it, so it was left as it is.")]
    [InlineData(CliLinkOutcome.Refused, CliLinkRefusal.BackupExists, null, _backup + " already exists, so keypaste replaces nothing. Move or delete it to replace " + FakeCliLink.Location + ".")]
    [InlineData(CliLinkOutcome.Failed, null, "No space left on device", "keypaste could not link " + FakeCliLink.Location + ": No space left on device. Correct that, then link again.")]
    public async Task A_link_that_did_not_happen_says_so_and_leaves_the_row(CliLinkOutcome outcome, CliLinkRefusal? refusal, string? reason, string message)
    {
        var link = FakeCliLink.At(CliLinkState.Absent, answer: new CliLinkResult(outcome, refusal, reason));
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        await screen.LinkCliCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.Equal(message, _said.Last);
        Assert.StartsWith("Link this app's keypaste at", screen.CliLinkText, StringComparison.Ordinal);
        Assert.True(screen.OffersCliLink);
        Assert.True(screen.LinkCliCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(CliLinkOutcome.Cancelled, null, "Nothing was linked.")]
    [InlineData(CliLinkOutcome.Refused, CliLinkRefusal.BackupExists, _backup + " already exists, so keypaste replaces nothing. Move or delete it to replace " + FakeCliLink.Location + ".")]
    public async Task A_replacement_that_did_not_happen_says_so_and_closes_the_question(CliLinkOutcome outcome, CliLinkRefusal? refusal, string message)
    {
        var link = FakeCliLink.At(CliLinkState.Foreign, answer: new CliLinkResult(outcome, refusal));
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        screen.BeginReplaceCliCommand.Press();
        await screen.ConfirmReplaceCliCommand.PressAsync();

        Assert.Equal(1, link.Replaces);
        Assert.Equal(message, _said.Last);
        Assert.False(screen.IsConfirmingCliReplace);
        Assert.True(screen.OffersCliReplace);
    }

    [Fact]
    public async Task A_replacement_under_way_cannot_be_started_again_or_dismissed()
    {
        using var gate = new SemaphoreSlim(0);
        var link = FakeCliLink.At(CliLinkState.Foreign, gate: gate);
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = Screen(home, session, link);

        screen.BeginReplaceCliCommand.Press();
        var first = screen.ConfirmReplaceCliCommand.PressAsync();

        Assert.True(screen.IsCliLinking);
        Assert.False(screen.ConfirmReplaceCliCommand.CanExecute(null));
        Assert.False(screen.CancelReplaceCliCommand.CanExecute(null));
        Assert.True(screen.IsConfirmingCliReplace);

        gate.Release();
        await first;

        Assert.Equal(1, link.Replaces);
        Assert.Equal(0, link.Links);
        Assert.False(screen.IsConfirmingCliReplace);
    }

    private SettingsViewModel Screen(TempHome home, AppVaultSession session, FakeCliLink link) =>
        new(session, home.Path, new DesktopPreferences(home.Path)) { CliLink = link, Toast = _said.Tell };
}
