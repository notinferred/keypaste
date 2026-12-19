using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Security;

/// <summary>Security lists each flagged item as Items lists it, a tile, its title and why it is flagged, and a press opens it; a weak password can be changed from its row.</summary>
[Trait("Level", "UI")]
public sealed class SecurityRowsTests
{
    private static RenderedShell WeakAndExpired(string prefix) => new(
        prefix,
        vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "maya", Password = "hunter2" });
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Old key", Password = "Zq8#vT2!pL9@xR4$mN7&wB5^" });
            vault.SetExpiryUnchecked(new EntryName("services", "Old key"), AppClock.Start.AddDays(-1));
        });

    private static async Task<RecommendationsViewModel> ShowSecurity(RenderedShell shell)
    {
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var security = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        shell.Frame();
        return security;
    }

    private static Grid RowOf(RenderedShell shell, string title) =>
        shell.Named<ItemsControl>("PasswordGroups").GetVisualDescendants().OfType<Grid>()
            .First(row => row.Classes.Contains("opens-item") && row.DataContext is PasswordRow { Entry: var entry } && entry == title);

    [Fact]
    public Task A_weak_and_an_expired_item_are_two_line_item_rows_with_a_tile_and_why_they_are_flagged() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-rows-");
        await ShowSecurity(shell);

        foreach (var (title, why) in new[] { ("Mail", "Short or predictable enough to be guessed"), ("Old key", "Expired") })
        {
            var row = RowOf(shell, title);
            var tile = Assert.Single(row.GetVisualDescendants().OfType<Monogram>());
            Assert.Equal(30, tile.Size);
            var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
            Assert.Contains(texts, text => text.Text == title && text.Classes.Contains("row-title"));
            Assert.Contains(texts, text => text.Text?.StartsWith(why, StringComparison.Ordinal) == true && text.Classes.Contains("caption"));
            Assert.Contains(row.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "chevron-right" && icon.IsEffectivelyVisible);
        }
    });

    /// <summary>A row's actions show on the row under the pointer, so the screen says each action once rather than on every row (Q.19, D.6).</summary>
    [Fact]
    public Task A_rows_actions_show_only_on_the_row_under_the_pointer() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-once-");
        await ShowSecurity(shell);

        static List<Button> Actions(Grid row) =>
            [.. row.GetVisualDescendants().OfType<Button>().Where(button => button.IsVisible && button.Command is not null)];

        Assert.All(Actions(RowOf(shell, "Mail")).Concat(Actions(RowOf(shell, "Old key"))), button => Assert.Equal(0, button.Opacity));

        WindowInput.Hover(shell.Window, RowOf(shell, "Mail").GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Mail"));
        RenderedShell.Drain();

        Assert.NotEmpty(Actions(RowOf(shell, "Mail")));
        Assert.All(Actions(RowOf(shell, "Mail")), button => Assert.Equal(1, button.Opacity));
        Assert.All(Actions(RowOf(shell, "Old key")), button => Assert.Equal(0, button.Opacity));
    });

    [Fact]
    public Task Pressing_a_flagged_row_opens_its_item_in_Items() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-open-");
        await ShowSecurity(shell);

        shell.Tap(RowOf(shell, "Old key").GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Old key"));
        RenderedShell.Drain();

        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("Old key", items.Selected?.Title);
        Assert.False(items.Detail!.IsEditing);
    });

    [Fact]
    public Task A_weak_row_changes_its_password_in_the_items_edit_with_the_generator_open_and_an_expired_one_does_not_offer_it() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-change-");
        await ShowSecurity(shell);

        Assert.DoesNotContain(RowOf(shell, "Old key").GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Equals(button.Content, "Change password…"));
        var change = RowOf(shell, "Mail").GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Equals(button.Content, "Change password…"));
        Assert.Equal("Change the password of Mail", Avalonia.Automation.AutomationProperties.GetName(change));

        shell.Tap(change);
        RenderedShell.Drain();

        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("Mail", items.Selected?.Title);
        Assert.True(items.Detail!.IsEditing);
        Assert.NotNull(items.Detail.NewPasswordGenerator);
        Assert.True(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);

        items.Detail.GeneratorPopover!.CancelCommand.Execute(null);
        items.Detail.RestoreCommand.Execute(null);
        RenderedShell.Drain();
    });

    [Fact]
    public Task Findings_header_says_what_the_page_checks_and_Learn_more_sits_under_it() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-learn-");
        await ShowSecurity(shell);

        var heading = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Classes.Contains("place-title"));
        var intro = shell.Named<TextBlock>("PlaceSubheading");
        var learnMore = shell.Named<Button>("LearnMoreRecommendations");

        Assert.Equal("Findings", heading.Text);
        Assert.Equal("Checked on this computer. Nothing changes until you choose.", intro.Text);
        Assert.True(InWindow(intro, shell).Top >= InWindow(heading, shell).Bottom, "the line is not under the heading");
        Assert.Equal(InWindow(heading, shell).Left, InWindow(intro, shell).Left, 0);
        Assert.True(InWindow(learnMore, shell).Top >= InWindow(intro, shell).Bottom, "Learn more is not under the line");
    });

    private static Rect InWindow(Visual visual, RenderedShell shell) =>
        new Rect(visual.Bounds.Size).TransformToAABB(visual.TransformToVisual(shell.Window)!.Value);
}
