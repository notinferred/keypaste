using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

/// <summary>
/// Search from the keyboard (A13 to A15): the filter's rows take Tab in reading order, each named by its label, then Save search and
/// Search; the saved search editor's Name, each condition's rule, value and ×, Add condition, Cancel and Save, each named; and the menu's
/// rows say their words, a recent search's × named for what it does and no stop of its own, as the arrows choose the rows.
/// </summary>
[Trait("Level", "UI")]
public sealed class SearchKeyboardTests
{
    [Fact]
    public Task The_filter_takes_Tab_in_reading_order_each_field_named_by_its_label() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-keys-filter-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Tap(shell.Named<TextBox>("TitleSearch"));
        shell.Tap(shell.Named<Button>("FilterButton"));
        RenderedShell.Drain();

        Assert.Equal("Title", Spoken(Focused(shell)));
        Assert.Equal(
            ["Username", "Website", "Tag", "Keywords", "Changed", "One-time code", "Add more options", "Save search", "Search", "Title"],
            Walk(shell, 10));
    });

    [Fact]
    public Task The_saved_search_editor_takes_Tab_through_its_name_its_conditions_and_its_buttons() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-keys-editor-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.BeginSmartGroup(shell.Shell.VaultInView, null, SmartGroups.New("env", [new SmartCondition(SmartRule.SearchFinds, "env")]));
        RenderedShell.Drain();
        shell.Named<TextBox>("SmartGroupName").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        Assert.Equal(
            ["Condition", "Value", "Remove condition", "Add condition", "Cancel", "Save", "Name"],
            Walk(shell, 7));
    });

    [Fact]
    public Task A_menu_row_says_its_words_and_a_recent_searchs_forget_button_is_named_and_no_stop() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-keys-menu-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        ((ISearchBarHost)shell.Shell).RememberSearch("stripe");
        shell.Named<TextBox>("TitleSearch").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        var rows = shell.Window.GetVisualDescendants().OfType<Border>().Where(row => row.Classes.Contains("search-row") && row.IsEffectivelyVisible).ToList();
        Assert.Contains(rows, row => Spoken(row) == "stripe");
        var forget = shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "SuggestionAction" && button.IsEffectivelyVisible);
        Assert.Equal(Resources.Strings.RemoveFromRecentSearches, Spoken(forget));
        Assert.False(forget.Focusable, "a recent search's × takes a Tab stop the arrows already give its row");
    });

    private static List<string?> Walk(RenderedShell shell, int steps)
    {
        List<string?> names = [];

        for (var step = 0; step < steps; step++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
            names.Add(Spoken(Focused(shell)));
        }

        return names;
    }

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
