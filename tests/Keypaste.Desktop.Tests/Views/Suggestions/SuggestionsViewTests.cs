using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Suggestions;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Suggestions;

/// <summary>Suggestions as drawn: each line's words fit, its buttons are named for it, and the keyboard is never left on a line that went.</summary>
[Trait("Level", "UI")]
public sealed class SuggestionsViewTests
{
    [Fact]
    public Task Each_button_is_named_for_its_line() => OnPage(notes: 3, (fixture, window) =>
    {
        Assert.Equal(
            [
                "Turn on, Unlock with Touch ID", "Hide Unlock with Touch ID",
                "Connect, Fill logins in your browser", "Hide Fill logins in your browser",
                "Connect, Let Claude Code ask for secrets", "Hide Let Claude Code ask for secrets",
                "Import, Bring in your passwords", "Hide Bring in your passwords",
                "Review, Keys left in 3 notes", "Hide Keys left in 3 notes",
            ],
            Rows(window).GetVisualDescendants().OfType<Button>().Select(button => ControlAutomationPeer.CreatePeerForElement(button).GetName()));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Hiding_from_the_keyboard_moves_it_to_the_next_line_then_to_the_sidebars_chosen_place() => OnPage(notes: 0, (fixture, window) =>
    {
        Press(window, 1);
        Assert.Equal("Hide Let Claude Code ask for secrets", Focused(window));

        Press(window, 2);
        Assert.Equal("Hide Let Claude Code ask for secrets", Focused(window));

        Press(window, 1);
        Press(window, 0);

        Assert.Equal(DestinationKind.Entries, fixture.Shell.Current.Kind);
        var held = Assert.IsType<ListBoxItem>(window.FocusManager!.GetFocusedElement());
        Assert.Same(fixture.Shell.SelectedSidebarRow, held.DataContext);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Turning_quick_unlock_on_moves_the_keyboard_to_the_next_lines_button() => OnPage(notes: 3, async (fixture, window) =>
    {
        var turnOn = Button(window, "SuggestionAct", 0);
        turnOn.Focus(NavigationMethod.Tab);

        WindowInput.Enter(window);
        await Eventually.HoldsAsync(
            () =>
            {
                WindowInput.Drain();
                return fixture.Shell.Suggestions.Rows.Count == 4;
            },
            TimeSpan.FromSeconds(10),
            "the line stayed after quick unlock was turned on");

        Assert.Equal("Connect, Fill logins in your browser", Focused(window));
    });

    [Fact]
    public Task The_place_coming_and_going_leaves_the_sidebars_keyboard_where_it_was() => HeadlessSession.On(async () =>
    {
        using var fixture = new SuggestionsFixture(notes: 0, others: 4, keys: new FakeQuickUnlockKeys("Touch ID") { Available = false }, post: UiThread.Post);
        fixture.Computer.ClaudeCode(connected: true);
        using var opened = Open(fixture);
        fixture.Shell.Current = Destinations.Of(DestinationKind.Settings);
        WindowInput.Drain();
        opened.Window.GetVisualDescendants().OfType<ShellView>().Single().FocusChosenRow();
        Assert.Equal("Settings", Place(opened.Window));

        await fixture.LookAsync();
        WindowInput.Drain();
        Assert.Equal(4, fixture.Shell.FootPlaces.Count);
        Assert.Equal("Settings", Place(opened.Window));
        Assert.Equal("Settings", fixture.Shell.SelectedFootPlace?.Title);

        // A screen reader walks the rows as the control holds them, whichever order they are drawn in.
        var foot = opened.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "FootNav");
        Assert.Equal(["Suggestions", "Security", "Agents", "Settings"], foot.GetVisualDescendants().OfType<ListBoxItem>().Select(row => ((NavItem)row.DataContext!).Title));

        fixture.Pair();
        WindowInput.Drain();
        Assert.Equal(3, fixture.Shell.FootPlaces.Count);
        Assert.Equal("Settings", Place(opened.Window));
        Assert.Equal(DestinationKind.Settings, fixture.Shell.Current.Kind);
    });

    /// <summary>A button that opens another page goes with its own, so the keyboard is on the place opened, as it is once the sidebar opens it, or on what the page itself gives it to while narrow.</summary>
    [Theory]
    [InlineData(1100, "Connect, Fill logins in your browser", "Settings")]
    [InlineData(720, "Connect, Fill logins in your browser", "BackToSections")]
    [InlineData(1100, "Review, Keys left in 3 notes", "Security")]
    [InlineData(720, "Review, Keys left in 3 notes", "BackToSections")]
    [InlineData(1100, "Activity log", "Security")]
    public Task A_button_that_opens_a_page_leaves_the_keyboard_on_its_place(int width, string button, string holder) => HeadlessSession.On(async () =>
    {
        using var fixture = new SuggestionsFixture(post: UiThread.Post);
        var fromAgents = button == "Activity log";
        fixture.Computer.ClaudeCode(connected: false);
        await fixture.LookAsync();
        using var opened = Open(fixture, width);
        using var agents = new AgentsSample().WithClaude().WithDeeds();

        if (fromAgents)
        {
            fixture.Shell.AgentsOf = _ => (agents, agents);
            fixture.Shell.OpenAgent(AgentsSample.Claude);
            WindowInput.Drain();
            ((AgentTabsViewModel)opened.Window.GetVisualDescendants().OfType<AgentTabsView>().Single().DataContext!).Chosen = AgentTab.Access;
        }
        else
        {
            fixture.Shell.Current = Destinations.Of(DestinationKind.Suggestions);
        }

        await fixture.Shell.LookingForSuggestions;
        WindowInput.Drain();

        var pressed = opened.Window.GetVisualDescendants().OfType<Button>().Single(one => one.IsEffectivelyVisible && ControlAutomationPeer.CreatePeerForElement(one).GetName() == button);
        Assert.True(pressed.Focus(NavigationMethod.Tab));
        WindowInput.Enter(opened.Window);
        WindowInput.Drain();

        var held = Assert.IsAssignableFrom<Control>(opened.Window.FocusManager!.GetFocusedElement());
        Assert.Equal(holder, Place(opened.Window) ?? held.Name);
        Assert.Contains(":focus-visible", held.Classes);
    });

    private static Task OnPage(int notes, Func<SuggestionsFixture, Window, Task> check) => HeadlessSession.On(async () =>
    {
        using var fixture = new SuggestionsFixture(notes, post: UiThread.Post);
        await fixture.LookAsync();
        using var opened = Open(fixture);
        fixture.Shell.Current = Destinations.Of(DestinationKind.Suggestions);
        await fixture.Shell.LookingForSuggestions;
        WindowInput.Drain();
        await check(fixture, opened.Window);
    });

    private static Opened Open(SuggestionsFixture fixture, int width = 1100)
    {
        var window = new MainWindow { Width = width, Height = 720 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = fixture.Shell };
        window.Show();
        WindowInput.Drain();
        return new Opened(window);
    }

    private sealed record Opened(MainWindow Window) : IDisposable
    {
        public void Dispose() => Window.Close();
    }

    private static ItemsControl Rows(Window window) => window.GetVisualDescendants().OfType<ItemsControl>().Single(rows => rows.Name == "SuggestionRows");

    private static Button Button(Window window, string name, int row) =>
        Rows(window).ContainerFromIndex(row)!.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static void Press(Window window, int row)
    {
        Button(window, "SuggestionHide", row).Focus(NavigationMethod.Tab);
        WindowInput.Enter(window);
        WindowInput.Drain();
    }

    private static string? Place(Window window) =>
        window.FocusManager!.GetFocusedElement() is ListBoxItem { DataContext: NavItem place } ? place.Title : null;

    private static string? Focused(Window window) =>
        window.FocusManager!.GetFocusedElement() is Control control ? ControlAutomationPeer.CreatePeerForElement(control).GetName() : null;
}
