using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

/// <summary>Ctrl/Cmd+Return in the search copies the item highlighted in the open dropdown, and nothing at all without one.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class CopyAfterAChoiceTests
{
    private static readonly RawInputModifiers _command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Seed(Vault vault)
    {
        new EnvStore(vault).Set("shopfront", "staging", "SITE_KEY", "made-up");
        vault.AddEntry(new VaultEntry { Title = "shop login", Username = "sam", Password = "unrelated-one", Url = "https://shop.example" });
        vault.AddEntry(new VaultEntry { GroupPath = "shop files", Title = "shop second", Password = "unrelated-two" });
        Assert.True(vault.AddTag(new EntryName("shop files", "shop second"), "shoptag"));
        vault.WriteSmartGroups([new SmartGroup("a1", "shop saved", [new SmartCondition(SmartRule.TagIs, "shoptag")])]);
    }

    /// <summary>The kinds are named in text, as the row chosen is what differs and not the test.</summary>
    [Theory]
    [InlineData("Folder", "shop")]
    [InlineData("SmartGroup", "shop")]
    [InlineData("Project", "shop")]
    [InlineData("Environment", "shop staging")]
    [InlineData("Tag", "shop")]
    [InlineData("Website", "shop")]
    [InlineData("Search", "shop")]
    [InlineData("SaveSearch", "shop")]
    [InlineData("Recent", "")]
    [InlineData("Item", "shop")]
    public Task Nothing_is_copied_once_a_suggestion_was_chosen(string kind, string typed) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-copy-after-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        shell.Window.KeyPressQwerty(PhysicalKey.F, _command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, _command);
        RenderedShell.Drain();
        Assert.True(bar.IsFocused);

        if (kind is "SaveSearch" or "Recent")
        {
            bar.Run("shop");
            shell.Settle();
        }

        if (kind == "Recent")
        {
            bar.Clear();
        }

        bar.Text = typed;

        for (var tries = 0; tries < 24 && bar.Suggestions.FirstOrDefault(row => row.IsActive)?.Kind.ToString() != kind; tries++)
        {
            bar.MoveActive(1);
        }

        Assert.Equal(kind, bar.Suggestions.Single(row => row.IsActive).Kind.ToString());
        await bar.ReturnAsync(command: false);
        await bar.ReturnAsync(command: true);
        shell.Settle();

        Assert.False(shell.Clipboard.Content is "unrelated-one" or "unrelated-two", $"after a {kind} was chosen, {shell.Clipboard.Content} was copied");
        Assert.Null(shell.Clipboard.Content);
    });

    /// <summary>The suggestions of the search a place was chosen from go with it, so ↓ starts from the empty search's own.</summary>
    [Fact]
    public Task A_place_chosen_takes_its_searchs_suggestions_with_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-copy-gone-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        shell.Window.KeyPressQwerty(PhysicalKey.F, _command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, _command);
        RenderedShell.Drain();
        bar.Text = "shop";
        bar.ChooseCommand.Execute(bar.Suggestions.First(row => row.Kind == SuggestionKind.Folder));

        Assert.DoesNotContain(bar.Suggestions, row => row.Kind is SuggestionKind.Item or SuggestionKind.Folder or SuggestionKind.Tag or SuggestionKind.Website or SuggestionKind.Search);
        Assert.False(bar.IsDropdownOpen);
        await bar.ReturnAsync(command: true);
        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task Only_the_item_highlighted_is_copied() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-copy-lit-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        shell.Window.KeyPressQwerty(PhysicalKey.F, _command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, _command);
        RenderedShell.Drain();
        bar.Text = "shop login";
        Assert.DoesNotContain(bar.Suggestions, row => row.IsActive);

        await bar.ReturnAsync(command: true);
        Assert.Null(shell.Clipboard.Content);

        while (bar.Suggestions.FirstOrDefault(row => row.IsActive)?.Text != "shop login")
        {
            bar.MoveActive(1);
        }

        await bar.ReturnAsync(command: true);
        Assert.Equal("unrelated-one", shell.Clipboard.Content);
    });
}
