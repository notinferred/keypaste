using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Security;

/// <summary>
/// Security lists each finding under its kind (210): a weak password and an expired item each a row, its page naming the login with why it
/// is flagged, Generate shown on the row under the pointer, a press opening the item, and Ignore in the page's header.
/// </summary>
[Trait("Level", "UI")]
public sealed class SecurityRowsTests
{
    private static RenderedShell WeakAndExpired(string prefix) => new(
        prefix,
        vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "maya", Password = "hunter2" });
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Old key", Kind = ItemKind.ApiKey, Password = "Zq8#vT2!pL9@xR4$mN7&wB5^" });
            vault.SetExpiryUnchecked(new EntryName("services", "Old key"), AppClock.Start.AddDays(-1));
        });

    private static async Task<RecommendationsViewModel> ShowSecurity(RenderedShell shell)
    {
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var security = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        shell.Frame();
        return security;
    }

    // Opens a finding from Security's list, as choosing its row does.
    private static void Open(RenderedShell shell, string title)
    {
        var list = shell.Named<ListBox>("PlaceSections");
        list.SelectedItem = list.Items.OfType<PlaceSection>().Single(section => section.Title == title);
        shell.Frame();
    }

    private static Grid LoginOf(RenderedShell shell, string title) =>
        shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<Grid>()
            .First(row => row.Classes.Contains("login-row") && row.DataContext is PasswordRow { Entry: var entry } && entry == title);

    /// <summary>A set type is saved in the vault before this computer's rules are written, so a check that reads between the two is followed by one that reads both.</summary>
    [Fact]
    public Task A_type_set_while_a_check_reads_is_still_found() => HeadlessSession.On(async () =>
    {
        var database = new EntryName("services", "Database");

        // With a second vault the session has a home, where the type an agent goes by is kept.
        using var shell = new RenderedShell("keypaste-security-between-", vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = database.GroupPath, Title = database.Title, Password = RenderedShell.Current });
            vault.SetFields(database, [new FieldWrite("DB_HOST", "db.internal", Protect: false, Type: FieldType.Text, TypeGuessed: true)]);
        }, secondVault: "other");
        shell.LetHaveSecrets("claude-code");
        var security = shell.Shell.Recommendations;
        var ended = 0;
        shell.Session.Saved += (_, _) => ended += RenderedShell.RunUntil(security.Checking, TimeSpan.FromSeconds(30)) ? 1 : 0;

        Assert.Null(shell.Session.ConfirmTypes(database, [("DB_HOST", FieldType.Secret)]));

        Assert.NotEqual(0, ended);
        await security.Checking;
        shell.Settle();
        Assert.Single(security.Sections, section => section.Finding?.Page is GuessedFieldRow { Field: "DB_HOST" });
    });

    /// <summary>A finding's name and its vault share the row's width with only the row's gap between them, and the whole name is in the name's tooltip.</summary>
    [Fact]
    public Task A_findings_name_takes_the_width_up_to_its_vaults() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-security-name-", vault =>
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "a-login-whose-name-is-longer-than-the-list-is-wide", Username = "maya", Password = "hunter2" }), secondVault: "other");
        await ShowSecurity(shell);
        var list = shell.Named<ListBox>("PlaceSections");
        var words = list.GetVisualDescendants().OfType<Grid>().Where(row => row.Classes.Contains("list-row") && row.IsEffectivelyVisible)
            .Select(row => row.Children.OfType<TextBlock>().Where(text => text.IsVisible).ToList()).Single(words => words.Count == 2 && words[0].Text!.StartsWith("a-login", StringComparison.Ordinal));

        Assert.Equal(10, words[1].Bounds.Left - words[0].Bounds.Right, 0.6);
        Assert.Equal(words[0].Text, ToolTip.GetTip(words[0]));
    });

    /// <summary>The hairline over Shared links sets its group apart above its row's fill: choosing Shared links fills its row and leaves the line outside it.</summary>
    [Fact]
    public Task The_line_over_Shared_links_is_outside_its_rows_selection() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-rule-");
        await ShowSecurity(shell);
        var list = shell.Named<ListBox>("PlaceSections");
        var shared = list.Items.OfType<PlaceSection>().Single(section => section.AutomationId == "SectionSharedLinks");

        list.SelectedItem = shared;
        shell.Frame();

        // Shared links opens its own screen in a frame of its own, whose list is drawn anew.
        list = shell.Named<ListBox>("PlaceSections");
        shared = list.Items.OfType<PlaceSection>().Single(section => section.AutomationId == "SectionSharedLinks");
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(shared));
        Assert.True(row.IsSelected);

        // The line is the row's frame's, above the presenter the selection fills, never inside it.
        var rule = row.GetVisualDescendants().OfType<Separator>().Single(line => line.Name == "PART_GroupRule");
        var fill = row.GetVisualDescendants().OfType<ContentPresenter>().First(presenter => presenter.Name == "PART_ContentPresenter");
        Assert.True(rule.IsEffectivelyVisible);
        Assert.DoesNotContain(fill.GetVisualDescendants().OfType<Separator>(), line => line.IsEffectivelyVisible);
        Assert.Equal(1, rule.Bounds.Height);
        Assert.True(fill.TranslatePoint(default, row)!.Value.Y >= rule.TranslatePoint(new Point(0, rule.Bounds.Height), row)!.Value.Y);

        // No other row draws it.
        Assert.All(list.Items.OfType<PlaceSection>().Where(section => !section.StartsGroup).Select(list.ContainerFromItem).OfType<ListBoxItem>(),
            other => Assert.False(other.GetVisualDescendants().OfType<Separator>().Single(line => line.Name == "PART_GroupRule").IsEffectivelyVisible));
    });

    [Fact]
    public Task A_weak_and_an_expired_item_are_findings_under_their_kinds_whose_pages_name_the_login_and_why() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-rows-");
        var security = await ShowSecurity(shell);

        Assert.Equal(
            ["Weak", "Mail", "Expired", "Old key", "Shared links", "Activity log"],
            security.Sections.Select(section => section.Title));
        Assert.True(security.Sections[0].IsHeading);

        foreach (var (title, kind, why) in new[] { ("Mail", "Weak", "Short or predictable enough to be guessed"), ("Old key", "Expired", "Expired") })
        {
            Open(shell, title);
            Assert.Equal(title, shell.Named<TextBlock>("PlaceHeading").Text);
            Assert.Equal(kind, shell.Named<TextBlock>("PlaceSubheading").Text);
            var login = LoginOf(shell, title);
            var icon = Assert.Single(login.GetVisualDescendants().OfType<IconTile>());
            Assert.Equal(title == "Old key" ? "key" : "globe", icon.Icon);
            Assert.Equal(icon.Icon, shell.Named<IconTile>("PlaceTile").Icon);
            Assert.Equal(icon.Icon, security.ChosenSection!.Icon);
            var texts = login.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
            Assert.Contains(texts, text => text.Text == title && text.Name == "FindingLogin");
            Assert.Contains(texts, text => text.Text?.StartsWith(why, StringComparison.Ordinal) == true);
        }
    });

    /// <summary>A login's Generate shows while its row has the pointer or keyboard.</summary>
    [Fact]
    public Task A_logins_Generate_shows_under_the_pointer_and_with_the_keyboard() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-once-");
        await ShowSecurity(shell);
        Open(shell, "Mail");

        var generate = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<Button>().Single(button => button.IsVisible && Equals(button.Content, "Generate"));
        var actions = generate.FindAncestorOfType<HoverActions>()!;
        Assert.Equal(0, actions.Opacity);

        WindowInput.Hover(shell.Window, LoginOf(shell, "Mail").GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Mail"));
        RenderedShell.Drain();

        Assert.Equal(1, actions.Opacity);
        Assert.Equal(1, generate.Opacity);

        WindowInput.Leave(shell.Window);
        Assert.Equal(0, actions.Opacity);
        Assert.True(generate.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        Assert.Equal(1, actions.Opacity);
        Assert.Equal(1, generate.Opacity);
    });

    /// <summary>A finding of two lines keeps 10 between them and its card's edges, while a login's one line keeps the usual row's height.</summary>
    [Fact]
    public Task A_finding_of_several_lines_keeps_clear_of_its_cards_edges() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-security-lines-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "maya", Password = "hunter2" });
            vault.AddEntry(new VaultEntry { Title = "Handbook", Password = "Zq8#vT2!pL9@xR4$mN7&wB5^", Notes = "LINEAR_API_KEY=lin_api_sample0123456789" });
        });
        await ShowSecurity(shell);
        var list = shell.Named<ListBox>("PlaceSections");
        list.SelectedItem = list.Items.OfType<PlaceSection>().Single(section => section.Title.Contains("LINEAR_API_KEY", StringComparison.Ordinal));
        shell.Frame();

        var row = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<FieldRow>().Single(part => part.IsEffectivelyVisible);
        var lines = row.GetVisualDescendants().OfType<StackPanel>().First(part => part.Classes.Contains("finding-lines"));
        var top = lines.TranslatePoint(default, row)!.Value.Y;
        Assert.True(lines.Bounds.Height > 28, "the finding has one line");
        Assert.InRange(top, 10, 12);
        Assert.InRange(row.Bounds.Height - top - lines.Bounds.Height, 10, 12);

        Open(shell, "Mail");
        Assert.Equal(38, LoginOf(shell, "Mail").FindAncestorOfType<FieldRow>()!.Bounds.Height, 1);
    });

    [Fact]
    public Task Pressing_a_findings_login_opens_its_item_in_Items() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-open-");
        await ShowSecurity(shell);
        Open(shell, "Old key");

        shell.Tap(LoginOf(shell, "Old key").GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Old key"));
        RenderedShell.Drain();

        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("Old key", items.Selected?.Title);
        Assert.False(items.Detail!.IsEditing);
    });

    [Fact]
    public Task A_weak_logins_Generate_changes_its_password_in_the_items_edit_with_the_generator_open_and_an_expired_one_does_not_offer_it() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-change-");
        await ShowSecurity(shell);
        Open(shell, "Old key");
        Assert.DoesNotContain(shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Equals(button.Content, "Generate"));
        Open(shell, "Mail");

        var change = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Equals(button.Content, "Generate"));
        Assert.Equal("Change the password of Mail", Avalonia.Automation.AutomationProperties.GetName(change));

        shell.Tap(change);
        RenderedShell.Drain();

        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("Mail", items.Selected?.Title);
        Assert.True(items.Detail!.IsEditing);
        Assert.NotNull(items.Detail.NewPasswordGenerator);
        Assert.True(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);

        items.Detail.GeneratorPopover!.CancelCommand.Execute(null);
        items.Detail.CancelCommand.Execute(null);
        RenderedShell.Drain();
    });

    /// <summary>A finding's header names it, says its kind under it, and offers Ignore, which on a weak password leaves the item out of checks.</summary>
    [Fact]
    public Task A_findings_header_names_it_and_its_kind_and_offers_Ignore() => HeadlessSession.On(async () =>
    {
        using var shell = WeakAndExpired("keypaste-security-header-");
        var security = await ShowSecurity(shell);
        Open(shell, "Old key");

        var heading = shell.Named<TextBlock>("PlaceHeading");
        var kind = shell.Named<TextBlock>("PlaceSubheading");
        var ignore = shell.Named<Button>("IgnoreFinding");

        Assert.Equal(("Old key", "Expired", "Ignore"), (heading.Text, kind.Text, ignore.Content as string));
        Assert.True(InWindow(kind, shell).Top >= InWindow(heading, shell).Bottom, "the kind is not under the heading");
        Assert.True(ignore.IsEffectivelyVisible);

        Open(shell, "Mail");
        Assert.Equal("Leave out of checks", shell.Named<Button>("IgnoreFinding").Content);
        Assert.Equal("Mail", security.Chosen?.Title);
    });

    /// <summary>A finding named by a key or a tag has its heading in the monospace, as its row; one named by an item has not.</summary>
    [Fact]
    public Task A_findings_heading_is_in_the_monospace_when_its_row_is() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            "keypaste-security-heading-",
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "Mail", Password = "hunter2" });
                vault.AddEntry(new VaultEntry { Title = "Server", Password = "Zq8#vT2!pL9@xR4$mN7&wB5^", Notes = "DEPLOY_KEY=one" });
            });
        await ShowSecurity(shell);

        foreach (var (title, machine) in new[] { ("Mail", false), ("DEPLOY_KEY", true) })
        {
            Open(shell, title);
            var heading = shell.Named<TextBlock>("PlaceHeading");
            Assert.Equal(title, heading.Text);
            Assert.Equal(machine, heading.Classes.Contains("mono"));
        }

        // A key nothing recognised has no kind before it, so its name starts where the line under it does.
        var name = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "RecommendationKey");
        var lines = name.FindAncestorOfType<StackPanel>()!.FindAncestorOfType<StackPanel>()!;
        Assert.Equal(InWindow(lines.Children[1], shell).Left, InWindow(name, shell).Left, 0.5);
    });

    private static Rect InWindow(Visual visual, RenderedShell shell) =>
        new Rect(visual.Bounds.Size).TransformToAABB(visual.TransformToVisual(shell.Window)!.Value);
}
