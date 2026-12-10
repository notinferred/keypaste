using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>The tour as drawn: an ordinary modal dialog that takes the keyboard and keeps it, is named for a screen reader by its step and title, and shows whole in the smallest window and at the largest zoom.</summary>
[Trait("Level", "UI")]
public sealed class TourViewTests
{
    private static readonly string[] _buttons = ["SkipTour", "TourBack", "TourNext"];

    [Fact]
    public Task The_tour_takes_the_keyboard_on_Next_keeps_it_inside_and_pages_and_skips_by_keys() => HeadlessSession.On(() =>
    {
        using var shell = Touring("keypaste-tour-keys-");

        Assert.Equal("TourNext", Focused(shell)?.Name);
        Press(shell, PhysicalKey.Enter);
        Assert.Equal(1, shell.Shell.Tour!.Index);

        List<string> visited = [];
        for (var press = 0; press < 6; press++)
        {
            Press(shell, PhysicalKey.Tab);
            visited.Add(Focused(shell)?.Name ?? "nothing");
        }

        Assert.True(visited.All(name => _buttons.Contains(name)), $"Tab left the tour: {string.Join(", ", visited)}");
        Assert.Equal(_buttons.ToHashSet(), visited.ToHashSet());

        shell.Named<Button>("TourBack").Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Space);
        Assert.Equal(0, shell.Shell.Tour!.Index);
        Assert.False(shell.Named<Button>("TourBack").IsEffectivelyVisible, "the first card offers Back");

        Press(shell, PhysicalKey.Escape);
        Assert.False(shell.Shell.HasTour, "Escape left the tour up");
        Assert.Equal(Strings.TourSkipped, Assert.Single(shell.Shell.Toasts.Shown).Message);
    });

    [Fact]
    public Task The_menus_are_off_while_the_tour_is_up_and_Done_ends_it_from_the_last_card() => HeadlessSession.On(() =>
    {
        using var shell = Touring("keypaste-tour-done-");
        var help = shell.Commands.Menus.SelectMany(menu => menu.Entries).OfType<AppCommand>().Single(command => command.Header == Strings.TakeTheTour);

        Assert.False(help.CanRun(), "Help › Take the tour could run under the tour");

        for (var card = 1; card < TourViewModel.Cards.Count; card++)
        {
            Press(shell, PhysicalKey.Enter);
        }

        Assert.Equal(Strings.Done, shell.Named<Button>("TourNext").Content);
        Press(shell, PhysicalKey.Enter);

        Assert.False(shell.Shell.HasTour, "Done left the tour up");
        Assert.Equal(Strings.TourDone, Assert.Single(shell.Shell.Toasts.Shown).Message);
        Assert.True(help.CanRun());
    });

    [Fact]
    public Task A_dialog_already_up_keeps_the_window_and_the_tour_follows_once_it_closes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tour-waits-", vault => vault.CreateGroup(string.Empty, "Work", out _));
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.DeleteFolder(shell.Shell.SidebarRows.OfType<FolderRow>().Single());
        RenderedShell.Drain();

        shell.Shell.ShowTour();
        Assert.False(shell.Shell.HasTour, "the tour covered a dialog that was up first");

        shell.Tap(shell.Named<Button>("CancelFolder"));

        Assert.True(shell.Shell.HasTour, "the tour did not follow once the dialog closed");
        Assert.Equal("TourNext", Focused(shell)?.Name);
    });

    [Fact]
    public Task An_agents_prompt_keeps_the_window_and_the_tour_shows_and_counts_as_seen_only_once_it_ends() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        var screen = new SharedPromptScreen(clock);
        var channel = new WindowApprovalChannel(clock, TimeSpan.FromSeconds(45), screen: screen);
        using var authority = new AppAuthority(session, approverOverride: null, () => channel, screen: screen);
        using var shell = new ShellViewModel(session, fixture.Home, authority, clipboard: new FakeClipboard(), clock: clock);
        using var withdraw = new CancellationTokenSource();
        var answer = channel.AskAsync(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploying", "work laptop"), withdraw.Token);
        Assert.True(authority.IsAsking, "the agent's request is not up, so this test proves nothing");
        var seen = 0;

        shell.ShowTour(() => seen++);
        clock.Advance(TimeSpan.FromSeconds(3));
        RenderedShell.Drain();

        Assert.False(shell.HasTour, "the tour covered an agent's prompt");
        Assert.Equal(0, seen);

        await withdraw.CancelAsync();
        await answer;
        RenderedShell.Drain();
        Assert.False(authority.IsAsking);
        clock.Advance(TimeSpan.FromSeconds(1));
        RenderedShell.Drain();

        Assert.True(shell.HasTour, "the tour did not show once the prompt ended");
        Assert.Equal(1, seen);
    });

    [Fact]
    public Task New_item_keeps_the_window_and_the_tour_follows_once_it_closes() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, null, clipboard: new FakeClipboard(), clock: clock)
        {
            Current = Destinations.Of(DestinationKind.Entries),
        };
        var items = shell.EntriesInView!;
        items.BeginAddCommand.Execute(null);
        Assert.True(shell.HasSheet, "New item did not open, so this test proves nothing");

        shell.ShowTour();
        clock.Advance(TimeSpan.FromSeconds(3));
        RenderedShell.Drain();
        Assert.False(shell.HasTour, "the tour covered New item");

        items.CancelAddCommand.Execute(null);
        Assert.False(shell.HasSheet);
        clock.Advance(TimeSpan.FromSeconds(1));
        RenderedShell.Drain();

        Assert.True(shell.HasTour, "the tour did not follow once New item closed");
    });

    [Fact]
    public Task The_search_shortcut_does_nothing_while_the_tour_is_up() => HeadlessSession.On(() =>
    {
        using var shell = Touring("keypaste-tour-search-");

        shell.Commands.StartSearch(handsBack: true);
        RenderedShell.Drain();

        Assert.True(shell.Shell.HasTour);
        Assert.False(shell.Shell.SearchBar.IsDropdownOpen, "the search opened under the tour");
        Assert.Equal("TourNext", Focused(shell)?.Name);
    });

    [Fact]
    public Task A_screen_reader_hears_each_cards_step_and_title_and_nothing_of_its_picture() => HeadlessSession.On(() =>
    {
        using var shell = Touring("keypaste-tour-heard-");
        var dialog = shell.Named<Border>("TourDialog");

        Assert.Equal($"1 of 4, {Strings.TourItemTitle}", AutomationProperties.GetName(dialog));
        Press(shell, PhysicalKey.Enter);
        Assert.Equal($"2 of 4, {Strings.TourProjectTitle}", AutomationProperties.GetName(dialog));

        var drawn = shell.Named<Border>("TourPicture").GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(drawn);
        Assert.All(drawn, control => Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(control)));
        Assert.DoesNotContain(drawn, control => control.Focusable);
        Assert.True(shell.Named<Border>("TourExample").IsEffectivelyVisible, "the picture is not marked as an example");
    });

    [Theory]
    [InlineData(720, 520, 100)]
    [InlineData(1440, 1040, 200)]
    public Task The_card_shows_whole_in_the_smallest_window_at_each_zoom(int width, int height, int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var shell = Touring("keypaste-tour-fits-");
        shell.Window.Width = width;
        shell.Window.Height = height;

        for (var card = 0; card < TourViewModel.Cards.Count; card++)
        {
            shell.Frame();
            var dialog = shell.Named<Border>("TourDialog");
            var drawn = new Rect(dialog.Bounds.Size).TransformToAABB(dialog.TransformToVisual(shell.Window)!.Value);

            Assert.True(
                new Rect(0, 0, width, height).Contains(drawn),
                $"card {card + 1} draws at {drawn} in a {width}×{height} window at {percent}%");

            if (card < TourViewModel.Cards.Count - 1)
            {
                shell.Shell.Tour!.NextCommand.Execute(null);
            }
        }
    });

    private static RenderedShell Touring(string prefix)
    {
        var shell = new RenderedShell(prefix);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.ShowTour();
        RenderedShell.Drain();
        return shell;
    }

    private static Control? Focused(RenderedShell shell) => shell.Window.FocusManager?.GetFocusedElement() as Control;

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
